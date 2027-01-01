using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using ClickFlow.Core.Search;

namespace ClickFlow.App.Controls;

/// <summary>按摘要片段渲染文本，命中的关键词用强调色 + 浅底色加粗显示。</summary>
public sealed class HighlightTextBlock : TextBlock
{
    private static readonly Brush NormalBrush = Freeze("#475569");
    private static readonly Brush MatchForeground = Freeze("#2943E0");
    private static readonly Brush MatchBackground = Freeze("#E3EAFF");

    public static readonly DependencyProperty SegmentsProperty = DependencyProperty.Register(
        nameof(Segments),
        typeof(IReadOnlyList<SnippetSegment>),
        typeof(HighlightTextBlock),
        new PropertyMetadata(null, OnSegmentsChanged));

    public IReadOnlyList<SnippetSegment>? Segments
    {
        get => (IReadOnlyList<SnippetSegment>?)GetValue(SegmentsProperty);
        set => SetValue(SegmentsProperty, value);
    }

    private static void OnSegmentsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var block = (HighlightTextBlock)d;
        block.Inlines.Clear();
        if (e.NewValue is not IReadOnlyList<SnippetSegment> segments) return;

        foreach (var segment in segments)
        {
            if (segment.Text.Length == 0) continue;
            var run = new Run(segment.Text);
            if (segment.IsMatch)
            {
                run.Foreground = MatchForeground;
                run.Background = MatchBackground;
                run.FontWeight = FontWeights.SemiBold;
            }
            else
            {
                run.Foreground = NormalBrush;
            }
            block.Inlines.Add(run);
        }
    }

    private static Brush Freeze(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }
}
