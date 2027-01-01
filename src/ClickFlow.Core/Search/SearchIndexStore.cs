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
    private const int FormatVersion = 1;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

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
        }
        catch
        {
            // 忽略清理失败
        }
    }

    /// <summary>删除内容目录中不再被索引引用的文件。</summary>
    public void PruneContent(IEnumerable<string> keepContentFiles)
    {
        try
        {
            if (!System.IO.Directory.Exists(ContentDirectory)) return;
            var keep = new HashSet<string>(keepContentFiles, StringComparer.OrdinalIgnoreCase);
            foreach (string file in System.IO.Directory.EnumerateFiles(ContentDirectory))
            {
                if (!keep.Contains(Path.GetFileName(file)))
                {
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
