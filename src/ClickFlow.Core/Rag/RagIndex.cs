using ClickFlow.Core.Search;

namespace ClickFlow.Core.Rag;

/// <summary>
/// 中英文混合分词：中文按连续汉字的二元组（bigram）切分，英文/数字按单词切分（转小写），
/// 过滤常见疑问词与停用词。二元组不依赖词典，对任意中文查询都稳定生效。
/// </summary>
public static class RagTokenizer
{
    private static readonly HashSet<string> StopTerms = new(StringComparer.Ordinal)
    {
        // 中文疑问词 / 虚词（二元组与常见单字）
        "什么", "怎么", "怎样", "如何", "为什么", "为何", "哪些", "哪个", "哪里", "是否", "可以", "能否",
        "请问", "多少", "几个", "一下", "我们", "我的", "这个", "那个", "以及", "关于", "介绍", "告诉",
        "说明", "帮我", "帮忙", "总结", "概括", "什么", "有没", "没有", "是多", "不是",
        "的", "了", "吗", "呢", "啊", "吧", "是", "在", "和", "有", "与", "及", "或", "把", "被",
        "对", "中", "里", "我", "你", "他", "她", "它", "这", "那", "之", "其", "并", "而", "但",
        "也", "都", "就", "很", "还", "又", "将", "为", "以", "于", "个", "些",
        // 英文停用词
        "the", "a", "an", "of", "to", "in", "on", "for", "and", "or", "is", "are", "was", "were",
        "be", "been", "what", "how", "why", "which", "who", "when", "where", "does", "do", "did",
        "can", "could", "should", "would", "please", "about", "with", "from", "that", "this", "it",
        "as", "at", "by", "we", "you", "i", "my", "our", "your", "me", "not", "no", "if", "then"
    };

    public static bool IsCjk(char c) =>
        (c >= 0x4E00 && c <= 0x9FFF) || (c >= 0x3400 && c <= 0x4DBF) || (c >= 0xF900 && c <= 0xFAFF);

    /// <summary>把文本切成检索词列表（保留重复以统计词频）。</summary>
    public static List<string> Tokenize(string? text, bool forQuery = false)
    {
        var tokens = new List<string>();
        if (string.IsNullOrEmpty(text)) return tokens;

        int i = 0, n = text.Length;
        while (i < n)
        {
            char c = text[i];
            if (IsCjk(c))
            {
                int start = i;
                while (i < n && IsCjk(text[i])) i++;
                int len = i - start;
                if (len == 1)
                {
                    string single = text.Substring(start, 1);
                    if (!StopTerms.Contains(single)) tokens.Add(single);
                }
                else
                {
                    for (int p = start; p < i - 1; p++)
                    {
                        string bigram = text.Substring(p, 2);
                        if (!StopTerms.Contains(bigram)) tokens.Add(bigram);
                    }
                }
            }
            else if (char.IsLetterOrDigit(c) || c == '_')
            {
                int start = i;
                while (i < n && (char.IsLetterOrDigit(text[i]) || text[i] == '_') && !IsCjk(text[i])) i++;
                string word = text[start..i].ToLowerInvariant();
                if (word.Length > 0 && !StopTerms.Contains(word)) tokens.Add(word);
            }
            else
            {
                i++;
            }
        }
        return tokens;
    }
}

/// <summary>
/// 知识库检索索引：对所有文档片段建立倒排表并用 BM25 打分（纯内存、离线可用）。
/// 构建完成后只读，可安全地跨线程查询。
/// </summary>
public sealed class RagIndex
{
    private readonly record struct Posting(int Chunk, int Tf);

    private const double K1 = 1.5;
    private const double B = 0.75;

    public static readonly RagIndex Empty = new(
        Array.Empty<RagChunk>(), new Dictionary<string, List<Posting>>(), Array.Empty<int>(), 0, 0, 0);

    private readonly Dictionary<string, List<Posting>> _postings;
    private readonly int[] _chunkLengths;
    private readonly double _avgLength;

    private RagIndex(IReadOnlyList<RagChunk> chunks, Dictionary<string, List<Posting>> postings,
        int[] chunkLengths, double avgLength, int documentCount, int totalChars)
    {
        Chunks = chunks;
        _postings = postings;
        _chunkLengths = chunkLengths;
        _avgLength = avgLength;
        DocumentCount = documentCount;
        TotalChars = totalChars;
    }

    public IReadOnlyList<RagChunk> Chunks { get; }
    public int ChunkCount => Chunks.Count;
    public int DocumentCount { get; }
    public int TotalChars { get; }
    public bool IsEmpty => Chunks.Count == 0;

    /// <summary>从全文索引快照构建知识库片段索引；sectionsProvider 提供每个文档的正文区块位置。</summary>
    public static RagIndex Build(SearchSnapshot? snapshot, Func<IndexedDocument, IReadOnlyList<DocumentSection>?>? sectionsProvider = null,
        CancellationToken ct = default)
    {
        if (snapshot == null || snapshot.Documents.Count == 0) return Empty;

        var chunks = new List<RagChunk>();
        var docPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int totalChars = 0;

        foreach (var doc in snapshot.Documents)
        {
            ct.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(doc.Text)) continue;
            IReadOnlyList<DocumentSection>? sections = null;
            try { sections = sectionsProvider?.Invoke(doc); }
            catch { sections = null; }
            var docChunks = TextChunker.SplitDocument(doc, sections);
            if (docChunks.Count == 0) continue;
            chunks.AddRange(docChunks);
            docPaths.Add(doc.Entry.Path);
            totalChars += doc.Text.Length;
        }
        if (chunks.Count == 0) return Empty;

        var postings = new Dictionary<string, List<Posting>>(StringComparer.Ordinal);
        var lengths = new int[chunks.Count];
        long tokenTotal = 0;

        for (int idx = 0; idx < chunks.Count; idx++)
        {
            ct.ThrowIfCancellationRequested();
            var tokens = RagTokenizer.Tokenize(chunks[idx].Text);
            lengths[idx] = tokens.Count;
            tokenTotal += tokens.Count;
            if (tokens.Count == 0) continue;

            var tf = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string token in tokens)
                tf[token] = tf.GetValueOrDefault(token) + 1;

            foreach (var (token, count) in tf)
            {
                if (!postings.TryGetValue(token, out var list))
                {
                    list = new List<Posting>();
                    postings[token] = list;
                }
                list.Add(new Posting(idx, count));
            }
        }

        double avg = lengths.Length == 0 ? 1 : Math.Max(1e-6, tokenTotal / (double)lengths.Length);
        return new RagIndex(chunks, postings, lengths, avg, docPaths.Count, totalChars);
    }

    /// <summary>BM25 关键词检索，返回按相关性降序排列的片段。</summary>
    public IReadOnlyList<RetrievedChunk> SearchKeyword(string? query, int limit = 8)
    {
        var result = new List<RetrievedChunk>();
        if (Chunks.Count == 0 || limit <= 0) return result;
        string trimmed = (query ?? "").Trim();
        if (trimmed.Length == 0) return result;

        var queryTokens = RagTokenizer.Tokenize(trimmed, forQuery: true).Distinct(StringComparer.Ordinal).ToList();
        if (queryTokens.Count == 0) return result;

        int n = Chunks.Count;
        var scores = new Dictionary<int, double>();

        foreach (string token in queryTokens)
        {
            if (!_postings.TryGetValue(token, out var list) || list.Count == 0) continue;
            double idf = Math.Log(1.0 + (n - list.Count + 0.5) / (list.Count + 0.5));
            if (idf <= 0) continue;
            foreach (var posting in list)
            {
                double dl = _chunkLengths[posting.Chunk];
                double denom = posting.Tf + K1 * (1 - B + B * dl / _avgLength);
                double score = idf * (posting.Tf * (K1 + 1)) / denom;
                scores[posting.Chunk] = scores.GetValueOrDefault(posting.Chunk) + score;
            }
        }

        // 单字查询（例如「水」）无法组成二元组，退化为子串扫描
        if (scores.Count == 0 && queryTokens.Count == 1 && queryTokens[0].Length == 1 && RagTokenizer.IsCjk(queryTokens[0][0]))
        {
            char ch = queryTokens[0][0];
            for (int idx = 0; idx < Chunks.Count; idx++)
            {
                int count = CountChar(Chunks[idx].Text, ch);
                if (count > 0) scores[idx] = 1.0 + Math.Min(count, 10) * 0.2;
            }
        }
        if (scores.Count == 0) return result;

        // 额外加权：完整短语出现、文件名命中
        bool checkPhrase = trimmed.Length is >= 2 and <= 24
                           && !trimmed.Any(c => char.IsWhiteSpace(c) || c is '?' or '？' or '。' or '，' or '！' or '!' or '；');
        foreach (int idx in scores.Keys.ToList())
        {
            var chunk = Chunks[idx];
            double bonus = 0;
            if (chunk.DocName.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
            {
                bonus += 1.5;
            }
            else
            {
                foreach (string token in queryTokens)
                {
                    if (token.Length >= 2 && chunk.DocName.Contains(token, StringComparison.OrdinalIgnoreCase))
                    {
                        bonus += 0.4;
                        break;
                    }
                }
            }
            if (checkPhrase && chunk.Text.Contains(trimmed, StringComparison.OrdinalIgnoreCase)) bonus += 1.2;
            if (bonus > 0) scores[idx] += bonus;
        }

        int rank = 0;
        foreach (var kv in scores.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Take(limit))
        {
            result.Add(new RetrievedChunk
            {
                Chunk = Chunks[kv.Key],
                Score = Math.Round(kv.Value, 4),
                MatchKind = RagMatchKind.Keyword,
                KeywordRank = rank++
            });
        }
        return result;
    }

    private static int CountChar(string text, char ch)
    {
        int count = 0;
        foreach (char c in text)
            if (c == ch) count++;
        return count;
    }
}
