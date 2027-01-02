using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace ClickFlow.Core.Search;

/// <summary>
/// 全文索引的磁盘存储：<c>index.json</c> 保存元数据，<c>content</c> 目录保存每个文档提取出的正文。
/// 所有写入均为「临时文件 + 原子替换」，避免中途退出留下半截文件。
/// </summary>
public sealed class SearchIndexStore
{
    // 版本 2：新增正文区块位置（<hash>.sections.json）；旧版索引在启动后会整体重新解析一次以补齐位置
    private const int FormatVersion = 2;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private sealed class SectionDto
    {
        [System.Text.Json.Serialization.JsonPropertyName("s")] public int S { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("l")] public int L { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("t")] public string T { get; set; } = "";
        [System.Text.Json.Serialization.JsonPropertyName("k")] public int K { get; set; }
    }

    private sealed class IndexFile
    {
        public int Version { get; set; } = FormatVersion;
        public List<SearchIndexEntry> Entries { get; set; } = new();
    }

    public SearchIndexStore(string directory)
    {
        Directory = Path.GetFullPath(directory);
    }

    public string Directory { get; }

    public string IndexFilePath => Path.Combine(Directory, "index.json");

    public string ContentDirectory => Path.Combine(Directory, "content");

    /// <summary>正文区块位置目录（每个正文文件对应一个 &lt;hash&gt;.json）。</summary>
    public string SectionsDirectory => Path.Combine(Directory, "sections");

    /// <summary>文档路径对应的内容文件名（路径小写后取 SHA-1，同名文件不会冲突）。</summary>
    public string ContentFileNameFor(string documentPath)
    {
        string key = Path.GetFullPath(documentPath).ToLowerInvariant();
        byte[] hash = SHA1.HashData(Encoding.UTF8.GetBytes(key));
        return Convert.ToHexString(hash).ToLowerInvariant() + ".txt";
    }

    public bool HasContent(string? contentFile)
    {
        if (string.IsNullOrWhiteSpace(contentFile)) return false;
        return File.Exists(ContentPath(contentFile));
    }

    /// <summary>加载索引元数据；文件缺失、损坏或版本不符时返回空列表。</summary>
    public List<SearchIndexEntry> LoadIndex()
    {
        try
        {
            if (!File.Exists(IndexFilePath)) return new List<SearchIndexEntry>();
            string json = File.ReadAllText(IndexFilePath, Encoding.UTF8);
            var file = JsonSerializer.Deserialize<IndexFile>(json, JsonOptions);
            if (file == null || file.Version != FormatVersion || file.Entries == null)
                return new List<SearchIndexEntry>();

            return file.Entries
                .Where(e => e != null && !string.IsNullOrWhiteSpace(e.Path))
                .ToList();
        }
        catch
        {
            return new List<SearchIndexEntry>();
        }
    }

    /// <summary>保存索引元数据（原子替换）；失败时抛出异常，由调用方决定是否忽略。</summary>
    public void SaveIndex(IEnumerable<SearchIndexEntry> entries)
    {
        System.IO.Directory.CreateDirectory(Directory);
        var file = new IndexFile { Entries = entries.ToList() };
        string json = JsonSerializer.Serialize(file, JsonOptions);
        WriteAtomic(IndexFilePath, json);
    }

    /// <summary>写入文档正文并返回内容文件名。</summary>
    public string WriteContent(string documentPath, string text)
    {
        System.IO.Directory.CreateDirectory(ContentDirectory);
        string fileName = ContentFileNameFor(documentPath);
        WriteAtomic(Path.Combine(ContentDirectory, fileName), text);
        return fileName;
    }

    /// <summary>正文对应的区块位置文件名（保存在 sections 目录，与正文文件同名不同扩展名）。</summary>
    public string SectionsFileNameFor(string contentFile)
    {
        string name = Path.GetFileName(contentFile);
        int dot = name.LastIndexOf('.');
        string stem = dot > 0 ? name[..dot] : name;
        return stem + ".json";
    }

    /// <summary>保存文档的正文区块位置（原子写入）；失败时抛出异常，由调用方决定是否忽略。</summary>
    public void WriteSections(string contentFile, IReadOnlyList<DocumentSection>? sections)
    {
        if (sections == null || sections.Count == 0) return;
        System.IO.Directory.CreateDirectory(SectionsDirectory);
        string path = Path.Combine(SectionsDirectory, SectionsFileNameFor(contentFile));
        var dto = new List<SectionDto>(sections.Count);
        foreach (var section in sections)
            dto.Add(new SectionDto { S = section.Start, L = section.Length, T = section.Label ?? "", K = (int)section.Kind });
        WriteAtomic(path, JsonSerializer.Serialize(dto, JsonOptions));
    }

    /// <summary>读取文档的正文区块位置；文件不存在或损坏时返回 null。</summary>
    public List<DocumentSection>? ReadSections(string? contentFile)
    {
        if (string.IsNullOrWhiteSpace(contentFile)) return null;
        try
        {
            string path = Path.Combine(SectionsDirectory, SectionsFileNameFor(contentFile));
            if (!File.Exists(path)) return null;
            var dto = JsonSerializer.Deserialize<List<SectionDto>>(File.ReadAllText(path, Encoding.UTF8), JsonOptions);
            if (dto == null) return null;
            var result = new List<DocumentSection>(dto.Count);
            foreach (var item in dto)
            {
                if (item == null || item.S < 0 || item.L < 0) continue;
                result.Add(new DocumentSection(item.S, item.L, item.T ?? "", item.K == (int)DocumentSectionKind.Line ? DocumentSectionKind.Line : DocumentSectionKind.Block));
            }
            return result;
        }
        catch
        {
            return null;
        }
    }

    public string? ReadContent(string? contentFile)
    {
        if (string.IsNullOrWhiteSpace(contentFile)) return null;
        string path = ContentPath(contentFile);
        try
        {
            return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8) : null;
        }
        catch
        {
            return null;
        }
    }

    public void DeleteContent(string? contentFile)
    {
        if (string.IsNullOrWhiteSpace(contentFile)) return;
        try
        {
            string path = ContentPath(contentFile);
            if (File.Exists(path)) File.Delete(path);
            string sections = Path.Combine(SectionsDirectory, SectionsFileNameFor(contentFile));
            if (File.Exists(sections)) File.Delete(sections);
        }
        catch
        {
            // 忽略清理失败
        }
    }

    public void ClearContent()
    {
        try
        {
            if (System.IO.Directory.Exists(ContentDirectory))
                System.IO.Directory.Delete(ContentDirectory, recursive: true);
            if (System.IO.Directory.Exists(SectionsDirectory))
                System.IO.Directory.Delete(SectionsDirectory, recursive: true);
        }
        catch
        {
            // 忽略清理失败
        }
    }

    /// <summary>删除内容目录（以及区块位置目录）中不再被索引引用的文件。</summary>
    public void PruneContent(IEnumerable<string> keepContentFiles)
    {
        try
        {
            var keepContent = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var keepSections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in keepContentFiles)
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                keepContent.Add(name);
                keepSections.Add(SectionsFileNameFor(name));
            }
            if (System.IO.Directory.Exists(ContentDirectory))
            {
                foreach (string file in System.IO.Directory.EnumerateFiles(ContentDirectory))
                {
                    if (keepContent.Contains(Path.GetFileName(file))) continue;
                    try { File.Delete(file); } catch { }
                }
            }
            if (System.IO.Directory.Exists(SectionsDirectory))
            {
                foreach (string file in System.IO.Directory.EnumerateFiles(SectionsDirectory))
                {
                    if (keepSections.Contains(Path.GetFileName(file))) continue;
                    try { File.Delete(file); } catch { }
                }
            }
        }
        catch
        {
            // 忽略清理失败
        }
    }

    private string ContentPath(string contentFile) =>
        Path.Combine(ContentDirectory, Path.GetFileName(contentFile));

    private static void WriteAtomic(string targetPath, string content)
    {
        string tempPath = targetPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllText(tempPath, content, new UTF8Encoding(false));
            File.Move(tempPath, targetPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch
            {
                // 忽略临时文件清理异常
            }
        }
    }
}
