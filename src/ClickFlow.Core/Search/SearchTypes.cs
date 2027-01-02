using System.IO;
using System.Text.Json.Serialization;

namespace ClickFlow.Core.Search;

/// <summary>可建立全文索引的文档类型。</summary>
public enum SearchDocKind
{
    Pdf,
    Word,
    WordLegacy,
    Excel,
    ExcelLegacy,
    PowerPoint,
    PowerPointLegacy,
    Markdown,
    Text
}

public enum SearchExtractStatus
{
    Ok,
    NoText,
    Failed
}

/// <summary>正文区块的粒度：Block 为页 / 幻灯片 / 工作表 / 章节等结构区块，Line 为纯文本的逐行区块。</summary>
public enum DocumentSectionKind
{
    Block = 0,
    Line = 1
}

/// <summary>
/// 文档正文中的一个位置区块（PDF 页、幻灯片、工作表、章节、文本行等），Start/Length 指向提取后正文中的区间。
/// 供知识库问答标注出处位置使用；同一文档的区块按 Start 升序排列、互不重叠。
/// </summary>
public sealed record DocumentSection(int Start, int Length, string Label, DocumentSectionKind Kind = DocumentSectionKind.Block)
{
    public int End => Start + Length;
}

/// <summary>单个文档的正文提取结果。Text 已做空白归一化。</summary>
public sealed class DocumentExtractResult
{
    public SearchExtractStatus Status { get; init; }
    public string Text { get; init; } = "";
    public string? Error { get; init; }

    /// <summary>正文区块位置信息（可能有缺失或为空，例如旧版 Office 文档）。</summary>
    public IReadOnlyList<DocumentSection> Sections { get; init; } = Array.Empty<DocumentSection>();

    public static DocumentExtractResult Ok(string text, IReadOnlyList<DocumentSection>? sections = null) => text.Length == 0
        ? NoText()
        : new DocumentExtractResult
        {
            Status = SearchExtractStatus.Ok,
            Text = text,
            Sections = sections ?? Array.Empty<DocumentSection>()
        };

    public static DocumentExtractResult NoText() => new() { Status = SearchExtractStatus.NoText };

    public static DocumentExtractResult Failed(string error) => new() { Status = SearchExtractStatus.Failed, Error = error };
}

/// <summary>旧版二进制 Office（.doc / .xls / .ppt）正文提取结果。</summary>
public readonly record struct LegacyExtractionResult(bool Success, string? Text, string? Error);

/// <summary>旧版 Office 提取委托：成功时返回包含完整文本的 result，失败时 Success=false 并给出原因。</summary>
public delegate LegacyExtractionResult LegacyTextExtractor(string path, string extension);

/// <summary>支持的扩展名、体积与长度上限。</summary>
public static class SearchDocumentTypes
{
    public const long MaxFileBytes = 64L * 1024 * 1024;
    public const int MaxCharsPerDocument = 1_000_000;
    public const int MaxPdfPages = 400;

    private static readonly Dictionary<string, SearchDocKind> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = SearchDocKind.Pdf,
        [".docx"] = SearchDocKind.Word,
        [".doc"] = SearchDocKind.WordLegacy,
        [".xlsx"] = SearchDocKind.Excel,
        [".xlsm"] = SearchDocKind.Excel,
        [".xls"] = SearchDocKind.ExcelLegacy,
        [".pptx"] = SearchDocKind.PowerPoint,
        [".ppsx"] = SearchDocKind.PowerPoint,
        [".ppt"] = SearchDocKind.PowerPointLegacy,
        [".md"] = SearchDocKind.Markdown,
        [".markdown"] = SearchDocKind.Markdown,
        [".txt"] = SearchDocKind.Text,
        [".log"] = SearchDocKind.Text,
        [".csv"] = SearchDocKind.Text
    };

    public static IReadOnlyCollection<string> SupportedExtensions => Kinds.Keys;

    public static bool TryGetKind(string path, out SearchDocKind kind)
    {
        string ext = Path.GetExtension(path) ?? "";
        return Kinds.TryGetValue(ext, out kind);
    }

    public static bool IsLegacy(SearchDocKind kind) =>
        kind is SearchDocKind.WordLegacy or SearchDocKind.ExcelLegacy or SearchDocKind.PowerPointLegacy;

    /// <summary>旧版格式需要依赖本机 Office 的子进程提取器。</summary>
    public static bool NeedsLegacyExtractor(string path) =>
        TryGetKind(path, out var kind) && IsLegacy(kind);
}

public enum SearchIndexStatus
{
    Ok,
    NoText,
    Failed
}

/// <summary>索引里单个文件的元数据。ContentFile 为内容目录下的文件名（仅 Ok 时有效）。</summary>
public sealed class SearchIndexEntry
{
    public string Path { get; set; } = "";
    public long Size { get; set; }
    public long LastWriteUtcTicks { get; set; }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public SearchIndexStatus Status { get; set; }

    public string? Error { get; set; }
    public int CharCount { get; set; }
    public string ContentFile { get; set; } = "";
}

/// <summary>已加载进内存、可被检索的文档（正文 + 元数据）。</summary>
public sealed class IndexedDocument
{
    public required SearchIndexEntry Entry { get; init; }
    public required string Text { get; init; }
    public required string Name { get; init; }
    public required string Folder { get; init; }
}

/// <summary>某一时刻的只读检索快照，索引更新完成后整体替换。</summary>
public sealed class SearchSnapshot
{
    public static readonly SearchSnapshot Empty = new(Array.Empty<IndexedDocument>(), 0, 0);

    public SearchSnapshot(IReadOnlyList<IndexedDocument> documents, int noTextCount, int failedCount)
    {
        Documents = documents;
        NoTextCount = noTextCount;
        FailedCount = failedCount;
    }

    public IReadOnlyList<IndexedDocument> Documents { get; }
    public int NoTextCount { get; }
    public int FailedCount { get; }
}

/// <summary>摘要中的一段文字；IsMatch=true 表示命中关键词，界面高亮显示。</summary>
public readonly record struct SnippetSegment(string Text, bool IsMatch);

public sealed class SearchHit
{
    public required IndexedDocument Document { get; init; }
    public int MatchCount { get; init; }
    public bool MatchedInFileNameOnly { get; init; }
    public string SnippetText { get; init; } = "";
    public IReadOnlyList<SnippetSegment> Segments { get; init; } = Array.Empty<SnippetSegment>();
}

/// <summary>索引刷新进度（后台线程回调，已限频）。</summary>
public sealed class SearchIndexProgress
{
    public bool Scanning { get; init; }
    public int FilesFound { get; init; }
    public int ToExtract { get; init; }
    public int Extracted { get; init; }
    public string? CurrentFile { get; init; }
}
