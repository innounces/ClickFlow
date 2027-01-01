using System.Windows;
using System.Windows.Media;
using ClickFlow.Core.Search;

namespace ClickFlow.App;

/// <summary>全文搜索结果列表的一行（绑定用视图模型）。</summary>
public sealed class SearchResultRow
{
    public string Path { get; init; } = "";
    public string Name { get; init; } = "";
    public string Folder { get; init; } = "";
    public string BadgeText { get; init; } = "";
    public Brush BadgeBackground { get; init; } = Brushes.Transparent;
    public Brush BadgeForeground { get; init; } = Brushes.Black;
    public string MatchText { get; init; } = "";
    public Brush CountBadgeBackground { get; init; } = Brushes.Transparent;
    public Brush CountBadgeForeground { get; init; } = Brushes.Black;
    public IReadOnlyList<SnippetSegment> Segments { get; init; } = Array.Empty<SnippetSegment>();
    public Visibility SnippetVisibility { get; init; }
    public string SnippetTooltip { get; init; } = "";
}

/// <summary>搜索范围卡片里的文件夹条目。</summary>
public sealed class SearchFolderItem
{
    public string Path { get; init; } = "";
    public string DisplayName { get; init; } = "";
}

public static class SearchResultRowFactory
{
    private static readonly Brush PdfBg = Freeze("#FEECEC");
    private static readonly Brush PdfFg = Freeze("#DC2626");
    private static readonly Brush WordBg = Freeze("#E8EEFF");
    private static readonly Brush WordFg = Freeze("#2B4BE0");
    private static readonly Brush ExcelBg = Freeze("#E3F7EE");
    private static readonly Brush ExcelFg = Freeze("#0F8A5F");
    private static readonly Brush PptBg = Freeze("#FFF1E2");
    private static readonly Brush PptFg = Freeze("#C2620A");
    private static readonly Brush MdFg = Freeze("#6D4AE0");
    private static readonly Brush MdBg = Freeze("#F0EBFF");
    private static readonly Brush TextBg = Freeze("#EEF2F7");
    private static readonly Brush TextFg = Freeze("#475569");
    private static readonly Brush CountBg = Freeze("#EEF2FF");
    private static readonly Brush CountFg = Freeze("#3454F5");
    private static readonly Brush NameOnlyBg = Freeze("#F1F5F9");
    private static readonly Brush NameOnlyFg = Freeze("#64748B");

    public static SearchResultRow Create(SearchHit hit)
    {
        var doc = hit.Document;
        string ext = System.IO.Path.GetExtension(doc.Name).TrimStart('.').ToUpperInvariant();
        (string badge, Brush bg, Brush fg) = ext switch
        {
            "PDF" => ("PDF", PdfBg, PdfFg),
            "DOC" or "DOCX" or "DOCM" => ("WORD", WordBg, WordFg),
            "XLS" or "XLSX" or "XLSM" => ("XLS", ExcelBg, ExcelFg),
            "PPT" or "PPTX" or "PPSX" => ("PPT", PptBg, PptFg),
            "MD" or "MARKDOWN" => ("MD", MdBg, MdFg),
            _ => ("TXT", TextBg, TextFg)
        };

        return new SearchResultRow
        {
            Path = doc.Entry.Path,
            Name = doc.Name,
            Folder = doc.Folder,
            BadgeText = badge,
            BadgeBackground = bg,
            BadgeForeground = fg,
            MatchText = hit.MatchedInFileNameOnly ? "文件名命中" : $"命中 {hit.MatchCount:N0} 次",
            CountBadgeBackground = hit.MatchedInFileNameOnly ? NameOnlyBg : CountBg,
            CountBadgeForeground = hit.MatchedInFileNameOnly ? NameOnlyFg : CountFg,
            Segments = hit.Segments,
            SnippetVisibility = hit.Segments.Count > 0 ? Visibility.Visible : Visibility.Collapsed,
            SnippetTooltip = hit.SnippetText
        };
    }

    private static Brush Freeze(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}
