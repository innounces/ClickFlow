using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Media;
using ClickFlow.Core.Rag;

namespace ClickFlow.App;

/// <summary>知识库问答「出处」列表里的一张来源卡片（绑定用视图模型）。</summary>
public sealed class RagSourceItem : INotifyPropertyChanged
{
    private static readonly Brush NormalBackground = Freeze("#FBFCFE");
    private static readonly Brush NormalBorder = Freeze("#E7ECF4");
    private static readonly Brush CitedCardBackground = Freeze("#F7F9FF");
    private static readonly Brush CitedCardBorder = Freeze("#C7D4FF");
    private static readonly Brush HighlightBackground = Freeze("#EEF3FF");
    private static readonly Brush HighlightBorder = Freeze("#3B5BFF");
    private static readonly Thickness NormalThickness = new(1);
    private static readonly Thickness HighlightThickness = new(1.5);

    private bool _highlighted;

    public int Number { get; init; }
    public string NumberText => Number.ToString();
    public string DocPath { get; init; } = "";
    public string DocName { get; init; } = "";
    public string Folder { get; init; } = "";
    public string Location { get; init; } = "";
    public Visibility LocationVisibility => string.IsNullOrWhiteSpace(Location) ? Visibility.Collapsed : Visibility.Visible;
    public string Excerpt { get; init; } = "";
    public string BadgeText { get; init; } = "";
    public Brush BadgeBackground { get; init; } = Brushes.Transparent;
    public Brush BadgeForeground { get; init; } = Brushes.Black;
    public string MatchText { get; init; } = "";
    public Brush MatchBackground { get; init; } = Brushes.Transparent;
    public Brush MatchForeground { get; init; } = Brushes.Black;
    public string CitedText { get; init; } = "";
    public Brush CitedBackground { get; init; } = Brushes.Transparent;
    public Brush CitedForeground { get; init; } = Brushes.Black;
    public bool IsCited { get; init; }

    public Brush CardBackground => _highlighted ? HighlightBackground : (IsCited ? CitedCardBackground : NormalBackground);
    public Brush CardBorderBrush => _highlighted ? HighlightBorder : (IsCited ? CitedCardBorder : NormalBorder);
    public Thickness CardBorderThickness => _highlighted ? HighlightThickness : NormalThickness;

    public void SetHighlighted(bool value)
    {
        if (_highlighted == value) return;
        _highlighted = value;
        OnPropertyChanged(nameof(CardBackground));
        OnPropertyChanged(nameof(CardBorderBrush));
        OnPropertyChanged(nameof(CardBorderThickness));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private static Brush Freeze(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}

public static class RagSourceItemFactory
{
    private static readonly Brush PdfBg = Freeze("#FEECEC");
    private static readonly Brush PdfFg = Freeze("#DC2626");
    private static readonly Brush WordBg = Freeze("#E8EEFF");
    private static readonly Brush WordFg = Freeze("#2B4BE0");
    private static readonly Brush ExcelBg = Freeze("#E3F7EE");
    private static readonly Brush ExcelFg = Freeze("#0F8A5F");
    private static readonly Brush PptBg = Freeze("#FFF1E2");
    private static readonly Brush PptFg = Freeze("#C2620A");
    private static readonly Brush MdBg = Freeze("#F0EBFF");
    private static readonly Brush MdFg = Freeze("#6D4AE0");
    private static readonly Brush TextBg = Freeze("#EEF2F7");
    private static readonly Brush TextFg = Freeze("#475569");

    private static readonly Brush KeywordBg = Freeze("#EEF2FF");
    private static readonly Brush KeywordFg = Freeze("#3454F5");
    private static readonly Brush SemanticBg = Freeze("#E6F7F0");
    private static readonly Brush SemanticFg = Freeze("#047857");
    private static readonly Brush HybridBg = Freeze("#F1ECFF");
    private static readonly Brush HybridFg = Freeze("#6D28D9");

    private static readonly Brush CitedBg = Freeze("#E0E9FF");
    private static readonly Brush CitedFg = Freeze("#2943E0");
    private static readonly Brush SearchBg = Freeze("#F1F5F9");
    private static readonly Brush SearchFg = Freeze("#64748B");

    public static RagSourceItem Create(RagSource source)
    {
        string ext = Path.GetExtension(source.DocName).TrimStart('.').ToUpperInvariant();
        (string badge, Brush badgeBg, Brush badgeFg) = ext switch
        {
            "PDF" => ("PDF", PdfBg, PdfFg),
            "DOC" or "DOCX" or "DOCM" => ("WORD", WordBg, WordFg),
            "XLS" or "XLSX" or "XLSM" => ("XLS", ExcelBg, ExcelFg),
            "PPT" or "PPTX" or "PPSX" => ("PPT", PptBg, PptFg),
            "MD" or "MARKDOWN" => ("MD", MdBg, MdFg),
            _ => ("TXT", TextBg, TextFg)
        };

        (string match, Brush matchBg, Brush matchFg) = source.MatchKind switch
        {
            RagMatchKind.Semantic => ("语义匹配", SemanticBg, SemanticFg),
            RagMatchKind.Hybrid => ("关键词 + 语义", HybridBg, HybridFg),
            _ => ("关键词命中", KeywordBg, KeywordFg)
        };

        string excerpt = (source.Text ?? "").Trim();
        return new RagSourceItem
        {
            Number = source.Number,
            DocPath = source.DocPath,
            DocName = source.DocName,
            Folder = source.Folder,
            Location = source.Location ?? "",
            Excerpt = excerpt,
            BadgeText = badge,
            BadgeBackground = badgeBg,
            BadgeForeground = badgeFg,
            MatchText = match,
            MatchBackground = matchBg,
            MatchForeground = matchFg,
            IsCited = source.Cited,
            CitedText = source.Cited ? "已引用" : "检索命中",
            CitedBackground = source.Cited ? CitedBg : SearchBg,
            CitedForeground = source.Cited ? CitedFg : SearchFg
        };
    }

    private static Brush Freeze(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}
