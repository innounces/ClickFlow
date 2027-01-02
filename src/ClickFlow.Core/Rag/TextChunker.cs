using ClickFlow.Core.Search;

namespace ClickFlow.Core.Rag;

/// <summary>
/// 把归一化后的文档正文切分为适合检索与引用的片段：按句子边界贪心合并，目标约 420 字，
/// 相邻片段保留约 70 字的句子级重叠；超长句在逗号/空格处硬切。
/// 每个片段记录在原文中的偏移并解析出所在位置（页 / 幻灯片 / 工作表 / 章节 / 行号）。
/// </summary>
public static class TextChunker
{
    public const int TargetChars = 420;
    public const int MaxChars = 480;
    public const int OverlapChars = 70;
    public const int MinChars = 2;

    public static List<RagChunk> SplitDocument(IndexedDocument doc, IReadOnlyList<DocumentSection>? sections = null)
    {
        ArgumentNullException.ThrowIfNull(doc);
        return ChunkText(doc.Entry.Path, doc.Name, doc.Folder, doc.Text, sections);
    }

    public static List<RagChunk> ChunkText(string docPath, string docName, string folder, string text,
        IReadOnlyList<DocumentSection>? sections = null)
    {
        var chunks = new List<RagChunk>();
        if (string.IsNullOrWhiteSpace(text)) return chunks;

        string docKey = RagHash.Short(docPath.ToLowerInvariant());
        int index = 0;

        // 结构化区块（页 / 幻灯片 / 工作表 / 章节）：在每个区块内部独立切分，片段不跨页、不跨章节，
        // 这样每个片段的出处位置就是其所在区块本身。纯文本的逐行区块（Line）仍按整篇切分后取主要重叠行。
        bool structural = sections != null && sections.Count > 0
                          && sections.All(s => s.Kind == DocumentSectionKind.Block);
        if (structural)
        {
            foreach (var section in sections!)
            {
                int secStart = Math.Clamp(section.Start, 0, text.Length);
                int secEnd = Math.Clamp(section.End, secStart, text.Length);
                if (secEnd <= secStart) continue;
                foreach (var (start, end) in ChunkRange(text, secStart, secEnd))
                    AddChunk(chunks, ref index, docKey, docPath, docName, folder, text, start, end, section.Label ?? "");
            }
            return chunks;
        }

        foreach (var (start, end) in ChunkRange(text, 0, text.Length))
            AddChunk(chunks, ref index, docKey, docPath, docName, folder, text, start, end, ResolveLocation(sections, start, end));
        return chunks;
    }

    private static void AddChunk(List<RagChunk> chunks, ref int index, string docKey, string docPath, string docName, string folder,
        string text, int start, int end, string location)
    {
        if (end - start < MinChars) return;
        string chunkText = text[start..end];
        if (string.IsNullOrWhiteSpace(chunkText)) return;
        // 只有标题、没有任何正文的章节片段（例如紧跟在文档大标题后的空章节）不参与检索与引用
        if (IsHeadingOnlyChunk(chunkText, location)) return;
        chunks.Add(new RagChunk
        {
            Id = $"{docKey}:{index}",
            Index = index,
            DocPath = docPath,
            DocName = docName,
            Folder = folder,
            Text = chunkText,
            Start = start,
            End = end,
            Location = location ?? "",
            ContentHash = RagHash.Short(chunkText)
        });
        index++;
    }

    private static bool IsHeadingOnlyChunk(string chunkText, string? location)
    {
        const string prefix = "章节「";
        const string suffix = "」";
        if (string.IsNullOrEmpty(location) || !location.StartsWith(prefix, StringComparison.Ordinal) || !location.EndsWith(suffix, StringComparison.Ordinal))
            return false;
        string heading = location[prefix.Length..^suffix.Length].Trim();
        if (heading.Length == 0) return false;
        string trimmed = chunkText.Trim();
        if (heading.EndsWith('…'))
        {
            // 超长标题在标签里被截断为 40 字 + …，片段正文可能正好是完整标题
            string head = heading[..^1];
            return trimmed.StartsWith(head, StringComparison.Ordinal) && trimmed.Length <= heading.Length + 20;
        }
        return string.Equals(trimmed, heading, StringComparison.Ordinal);
    }

    /// <summary>切分正文中的一个区间（整篇或单个区块），返回按句子边界合并、带重叠的片段起止偏移。</summary>
    private static List<(int Start, int End)> ChunkRange(string text, int rangeStart, int rangeEnd)
    {
        if (rangeEnd <= rangeStart) return new List<(int, int)>();
        string slice = rangeStart == 0 && rangeEnd == text.Length ? text : text[rangeStart..rangeEnd];
        var sentences = SplitSentences(slice);
        var ranges = Assemble(sentences);
        if (rangeStart == 0) return ranges;
        var shifted = new List<(int Start, int End)>(ranges.Count);
        foreach (var (start, end) in ranges) shifted.Add((start + rangeStart, end + rangeStart));
        return shifted;
    }

    private static List<(int Start, int End)> Assemble(List<(int Start, int End)> sentences)
    {
        var chunks = new List<(int Start, int End)>();
        int i = 0;
        while (i < sentences.Count)
        {
            int start = sentences[i].Start;
            int j = i;
            int end = sentences[j].End;

            while (j + 1 < sentences.Count)
            {
                int nextEnd = sentences[j + 1].End;
                if (nextEnd - start > TargetChars || nextEnd - start > MaxChars) break;
                j++;
                end = nextEnd;
            }

            chunks.Add((start, end));
            if (j >= sentences.Count - 1) break;

            // 下一片段从重叠窗口内最早的句子开始，既保留上下文又保证前进
            int k = j;
            while (k - 1 > i && end - sentences[k - 1].Start <= OverlapChars) k--;
            if (k <= i) k = i + 1;
            i = k;
        }
        return chunks;
    }

    /// <summary>按句末标点切句并去掉首尾空白；超长句切成不超过 TargetChars 的若干段。</summary>
    private static List<(int Start, int End)> SplitSentences(string text)
    {
        var result = new List<(int Start, int End)>();
        int n = text.Length;
        int segStart = 0;
        int i = 0;

        while (i < n)
        {
            char c = text[i];
            bool boundary = c is '。' or '！' or '？' or '!' or '?' or '；' or ';' or '\n';
            if (!boundary && c == '.' && i > 0 && (char.IsLetterOrDigit(text[i - 1]) || text[i - 1] == ')')
                && (i + 1 >= n || char.IsWhiteSpace(text[i + 1])))
            {
                boundary = true; // 英文句点：后面是空白或结尾才算句末，避免切开 3.14 / example.com
            }

            if (!boundary)
            {
                i++;
                continue;
            }

            int e = i + 1;
            while (e < n && text[e] is '”' or '’' or '」' or '』' or '）' or ')' or '】' or ']') e++;
            AddSentence(text, segStart, e, result);
            segStart = e;
            i = e;
        }
        if (segStart < n) AddSentence(text, segStart, n, result);
        return result;
    }

    private static void AddSentence(string text, int start, int end, List<(int Start, int End)> result)
    {
        int s = start, e = end;
        while (s < e && char.IsWhiteSpace(text[s])) s++;
        while (e > s && char.IsWhiteSpace(text[e - 1])) e--;
        if (e <= s) return;

        if (e - s <= TargetChars)
        {
            result.Add((s, e));
            return;
        }

        // 超长句：尽量在逗号、顿号、冒号或空格处断开
        int pos = s;
        while (pos < e)
        {
            int limit = Math.Min(pos + TargetChars, e);
            int cut = limit;
            if (limit < e)
            {
                int min = pos + TargetChars * 2 / 3;
                for (int k = limit; k > min; k--)
                {
                    char ch = text[k - 1];
                    if (ch is '，' or ',' or '、' or '：' or ':' or ' ' or '；' or ';')
                    {
                        cut = k;
                        break;
                    }
                }
            }
            int cs = pos, ce = cut;
            while (cs < ce && char.IsWhiteSpace(text[cs])) cs++;
            while (ce > cs && char.IsWhiteSpace(text[ce - 1])) ce--;
            if (ce > cs) result.Add((cs, ce));
            pos = cut;
        }
    }

    /// <summary>
    /// 解析片段的主要出处位置：片段跨页/跨章节时取与片段重叠字数最多的区块（而不是简单取起点所在区块），
    /// 这样带少量上页结尾内容的片段仍归属到内容主体所在的页 / 章节。
    /// </summary>
    private static string ResolveLocation(IReadOnlyList<DocumentSection>? sections, int start, int end)
    {
        if (sections == null || sections.Count == 0) return "";

        // 二分查找第一个 End > start 的区块
        int lo = 0, hi = sections.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (sections[mid].End <= start) lo = mid + 1;
            else hi = mid;
        }

        string bestLabel = "";
        int bestOverlap = 0;
        for (int i = lo; i < sections.Count; i++)
        {
            var section = sections[i];
            if (section.Start >= end) break;
            int overlapStart = Math.Max(start, section.Start);
            int overlapEnd = Math.Min(end, section.End);
            int overlap = overlapEnd - overlapStart;
            if (overlap <= 0) continue;
            if (overlap > bestOverlap)
            {
                bestOverlap = overlap;
                bestLabel = section.Label ?? "";
            }
        }
        return bestLabel;
    }
}
