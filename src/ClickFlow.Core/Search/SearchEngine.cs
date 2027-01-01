using System.Text;

namespace ClickFlow.Core.Search;

/// <summary>查询解析：空白分隔多个关键词（同时命中），双引号/中文引号包住的短语作为一个整体。</summary>
public static class SearchQuery
{
    public const int MaxTerms = 8;
    public const int MaxTermLength = 100;

    public static List<string> Parse(string? query)
    {
        var terms = new List<string>();
        if (string.IsNullOrWhiteSpace(query)) return terms;

        var sb = new StringBuilder();
        bool inQuote = false;

        void Flush()
        {
            string term = sb.ToString().Trim();
            sb.Clear();
            if (term.Length == 0) return;
            if (term.Length > MaxTermLength) term = term[..MaxTermLength];
            if (terms.Count >= MaxTerms) return;
            if (terms.Any(t => string.Equals(t, term, StringComparison.OrdinalIgnoreCase))) return;
            terms.Add(term);
        }

        foreach (char c in query)
        {
            if (c == '"')
            {
                if (inQuote) { inQuote = false; Flush(); }
                else
                {
                    if (sb.Length > 0) Flush();
                    inQuote = true;
                }
                continue;
            }
            if (c == '\u201C') // 中文左引号 “
            {
                if (!inQuote)
                {
                    if (sb.Length > 0) Flush();
                    inQuote = true;
                    continue;
                }
            }
            if (c == '\u201D') // 中文右引号 ”
            {
                if (inQuote) { inQuote = false; Flush(); continue; }
            }
            if (char.IsWhiteSpace(c) && !inQuote)
            {
                if (sb.Length > 0) Flush();
                continue;
            }
            sb.Append(c);
        }
        if (sb.Length > 0) Flush();
        return terms;
    }
}

public sealed class SearchOutcome
{
    public IReadOnlyList<string> Terms { get; init; } = Array.Empty<string>();
    public IReadOnlyList<SearchHit> Hits { get; init; } = Array.Empty<SearchHit>();

    /// <summary>全部命中的文档数（可能大于 Hits.Count，超出上限时只返回前 MaxHits 条）。</summary>
    public int TotalMatched { get; init; }

    public bool Truncated => TotalMatched > Hits.Count;
}

/// <summary>在索引快照中做纯内存全文检索：多关键词 AND、不区分大小写、支持中文子串，并生成高亮摘要。</summary>
public static class SearchEngine
{
    public const int MaxHits = 500;
    private const int SnippetBefore = 40;
    private const int SnippetAfter = 110;

    public static SearchOutcome Search(SearchSnapshot? snapshot, string? query, int maxHits = MaxHits)
    {
        var terms = SearchQuery.Parse(query);
        if (terms.Count == 0 || snapshot == null || snapshot.Documents.Count == 0)
            return new SearchOutcome { Terms = terms };

        var matched = new List<SearchHit>();
        foreach (var doc in snapshot.Documents)
        {
            int total = 0;
            bool allTermsMatched = true;
            foreach (string term in terms)
            {
                int count = CountOccurrences(doc.Text, term);
                bool nameHas = doc.Name.Contains(term, StringComparison.OrdinalIgnoreCase);
                if (count == 0 && !nameHas)
                {
                    allTermsMatched = false;
                    break;
                }
                total += count;
            }
            if (!allTermsMatched) continue;

            var (snippet, segments) = BuildSnippet(doc.Text, terms);
            matched.Add(new SearchHit
            {
                Document = doc,
                MatchCount = total,
                MatchedInFileNameOnly = total == 0,
                SnippetText = snippet,
                Segments = segments
            });
        }

        matched.Sort(static (a, b) =>
        {
            int c = b.MatchCount.CompareTo(a.MatchCount);
            if (c != 0) return c;
            c = b.Document.Entry.LastWriteUtcTicks.CompareTo(a.Document.Entry.LastWriteUtcTicks);
            if (c != 0) return c;
            return string.Compare(a.Document.Name, b.Document.Name, StringComparison.OrdinalIgnoreCase);
        });

        int limit = maxHits <= 0 ? MaxHits : maxHits;
        var hits = matched.Count > limit ? matched.GetRange(0, limit) : matched;
        return new SearchOutcome { Terms = terms, Hits = hits, TotalMatched = matched.Count };
    }

    private static int CountOccurrences(string text, string term)
    {
        if (text.Length == 0 || term.Length == 0) return 0;
        int count = 0, pos = 0;
        while (pos <= text.Length - term.Length)
        {
            int index = text.IndexOf(term, pos, StringComparison.OrdinalIgnoreCase);
            if (index < 0) break;
            count++;
            pos = index + term.Length;
        }
        return count;
    }

    private static (string Text, IReadOnlyList<SnippetSegment> Segments) BuildSnippet(string text, IReadOnlyList<string> terms)
    {
        if (text.Length == 0) return ("", Array.Empty<SnippetSegment>());

        int firstPos = -1, firstLen = 0;
        foreach (string term in terms)
        {
            int index = text.IndexOf(term, StringComparison.OrdinalIgnoreCase);
            if (index >= 0 && (firstPos < 0 || index < firstPos))
            {
                firstPos = index;
                firstLen = term.Length;
            }
        }
        if (firstPos < 0) return ("", Array.Empty<SnippetSegment>());

        int start = Math.Max(0, firstPos - SnippetBefore);
        int end = Math.Min(text.Length, firstPos + firstLen + SnippetAfter);
        // 不把代理对切两半
        if (start > 0 && start < text.Length && char.IsLowSurrogate(text[start])) start++;
        if (end < text.Length && end > 0 && char.IsLowSurrogate(text[end])) end++;

        string window = text[start..end];
        var ranges = new List<(int Start, int End)>();
        foreach (string term in terms)
        {
            int pos = 0;
            while (pos <= window.Length - term.Length)
            {
                int index = window.IndexOf(term, pos, StringComparison.OrdinalIgnoreCase);
                if (index < 0) break;
                ranges.Add((index, index + term.Length));
                pos = index + term.Length;
            }
        }
        ranges.Sort(static (a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : a.End.CompareTo(b.End));

        var segments = new List<SnippetSegment>();
        if (start > 0) segments.Add(new SnippetSegment("…", false));
        int cursor = 0;
        foreach (var (rangeStart, rangeEnd) in ranges)
        {
            if (rangeStart < cursor) continue; // 与前一个匹配重叠时保留先出现的
            if (rangeStart > cursor)
                segments.Add(new SnippetSegment(window[cursor..rangeStart], false));
            segments.Add(new SnippetSegment(window[rangeStart..rangeEnd], true));
            cursor = rangeEnd;
        }
        if (cursor < window.Length)
            segments.Add(new SnippetSegment(window[cursor..], false));
        if (end < text.Length) segments.Add(new SnippetSegment("…", false));

        var sb = new StringBuilder();
        foreach (var segment in segments) sb.Append(segment.Text);
        return (sb.ToString(), segments);
    }
}
