using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using ClickFlow.Core.Models;

namespace ClickFlow.Core.Rag;

/// <summary>把模型回答里的 [n] 引用标记解析为文本片段与引用编号集合；无效编号按普通文本保留。</summary>
public static class CitationParser
{
    private static readonly Regex CitationRegex = new(@"[\[［](\d+(?:\s*[,，、]\s*\d+)*)[\]］]", RegexOptions.Compiled);

    public static (IReadOnlyList<AnswerSegment> Segments, IReadOnlySet<int> Cited) Parse(string? answer, int sourceCount)
    {
        var segments = new List<AnswerSegment>();
        var cited = new SortedSet<int>();
        string text = answer ?? "";
        if (text.Length == 0) return (segments, cited);

        var plain = new StringBuilder();
        int cursor = 0;

        void FlushPlain()
        {
            if (plain.Length == 0) return;
            segments.Add(new AnswerSegment(plain.ToString(), null));
            plain.Clear();
        }

        foreach (Match match in CitationRegex.Matches(text))
        {
            var numbers = ParseNumbers(match.Groups[1].Value, sourceCount);
            if (numbers.Count == 0) continue; // 无效引用保持原样

            if (match.Index > cursor) plain.Append(text, cursor, match.Index - cursor);
            foreach (int number in numbers)
            {
                FlushPlain();
                segments.Add(new AnswerSegment($"[{number}]", number));
                cited.Add(number);
            }
            cursor = match.Index + match.Length;
        }
        if (cursor < text.Length) plain.Append(text, cursor, text.Length - cursor);
        FlushPlain();
        return (segments, cited);
    }

    private static List<int> ParseNumbers(string group, int sourceCount)
    {
        var result = new List<int>();
        if (sourceCount <= 0) return result;
        foreach (string part in group.Split(new[] { ',', '，', '、' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(part.Trim(), out int n)) return new List<int>();
            if (n < 1 || n > sourceCount) return new List<int>(); // 任一编号无效则整个标记按原文保留
            if (!result.Contains(n)) result.Add(n);
        }
        return result;
    }
}

/// <summary>
/// 知识库问答编排：混合检索（BM25 + 可选语义向量，RRF 融合）→ 组织带编号的资料片段 → 调用对话模型生成回答 → 解析引用出处。
/// 未配置对话模型或模型调用失败时仍返回检索到的片段与出处，保证「给出处」始终可用。
/// </summary>
public sealed class RagService
{
    public const int MaxContextChars = 6000;

    public const string SystemPrompt = """
你是 ClickFlow 本地知识库的问答助手。你只能依据用户消息中提供的「资料片段」回答问题，不要使用资料之外的知识，也不要编造事实。
回答要求：
1. 用简洁、直接的中文回答（除非用户用其他语言提问）。
2. 凡是从资料中得出的事实或结论，必须在句末标注对应的来源编号，例如 [1] 或 [2][5]；编号只能使用资料片段前面给出的编号，不得编造不存在的编号。
3. 如果资料不足以回答问题，请明确说明「资料中没有找到足够的信息」，并说明还缺少什么，不要猜测。
4. 可以综合多个片段作答，但不要为了凑数引用与问题无关的片段。
5. 直接输出回答正文，不要重复这些要求。
""";

    private volatile RagIndex _index = RagIndex.Empty;
    private volatile RagVectorIndex? _vectors;

    public RagIndex Index => _index;
    public RagVectorIndex? Vectors => _vectors;

    public void SetIndex(RagIndex? index, RagVectorIndex? vectors)
    {
        _index = index ?? RagIndex.Empty;
        _vectors = vectors;
    }

    /// <summary>将检索结果整理成带编号的出处列表，并按上下文预算截断。</summary>
    public static List<RagSource> BuildSources(IReadOnlyList<RetrievedChunk> items, int maxContextChars = MaxContextChars)
    {
        var sources = new List<RagSource>();
        if (items == null || items.Count == 0) return sources;
        int used = 0;
        foreach (var item in items)
        {
            string text = item.Chunk.Text ?? "";
            if (sources.Count > 0 && used + text.Length > maxContextChars) break;
            sources.Add(new RagSource
            {
                Number = sources.Count + 1,
                Chunk = item.Chunk,
                MatchKind = item.MatchKind,
                Score = item.Score,
                Similarity = item.Similarity,
                KeywordRank = item.KeywordRank,
                SemanticRank = item.SemanticRank
            });
            used += text.Length;
        }
        return sources;
    }

    /// <summary>混合检索：关键词 BM25 与可选的语义向量结果用 RRF 融合；没有查询向量时仅关键词检索。</summary>
    public RagRetrieval Retrieve(string? question, float[]? queryVector, int topK)
    {
        var index = _index;
        var vectors = _vectors;
        string q = (question ?? "").Trim();
        if (index.IsEmpty || q.Length == 0) return new RagRetrieval();

        int k = Math.Clamp(topK <= 0 ? RagSettings.DefaultTopK : topK, RagSettings.MinTopK, RagSettings.MaxTopK);
        int pool = Math.Max(k * 4, 24);

        var keyword = index.SearchKeyword(q, pool);
        IReadOnlyList<VectorSearchHit> semantic = Array.Empty<VectorSearchHit>();
        if (queryVector != null && queryVector.Length > 0 && vectors != null && vectors.VectorizedChunks > 0)
            semantic = vectors.Search(queryVector, pool);

        if (semantic.Count == 0)
        {
            return new RagRetrieval { Items = keyword.Take(k).ToList(), Mode = "关键词检索" };
        }
        if (keyword.Count == 0)
        {
            var semanticOnly = semantic.Take(k).Select((hit, rank) => new RetrievedChunk
            {
                Chunk = hit.Chunk,
                Score = Math.Round(hit.Similarity, 4),
                MatchKind = RagMatchKind.Semantic,
                SemanticRank = rank,
                Similarity = hit.Similarity
            }).ToList();
            return new RagRetrieval { Items = semanticOnly, Mode = "语义检索" };
        }

        // Reciprocal Rank Fusion：两路排名分别贡献权重 / (60 + 名次)
        const double keywordWeight = 1.0;
        const double semanticWeight = 0.9;
        const double rrfK = 60.0;
        var merged = new Dictionary<string, FusionItem>(StringComparer.Ordinal);

        for (int rank = 0; rank < keyword.Count; rank++)
        {
            var item = keyword[rank];
            string key = item.Chunk.Id;
            if (!merged.TryGetValue(key, out var fusion))
            {
                fusion = new FusionItem(item.Chunk);
                merged[key] = fusion;
            }
            fusion.KeywordRank = rank;
            fusion.Score += keywordWeight / (rrfK + rank + 1);
        }
        for (int rank = 0; rank < semantic.Count; rank++)
        {
            var hit = semantic[rank];
            string key = hit.Chunk.Id;
            if (!merged.TryGetValue(key, out var fusion))
            {
                fusion = new FusionItem(hit.Chunk);
                merged[key] = fusion;
            }
            fusion.SemanticRank = rank;
            fusion.Similarity = hit.Similarity;
            fusion.Score += semanticWeight / (rrfK + rank + 1);
        }

        var ordered = merged.Values
            .OrderByDescending(f => f.Score)
            .ThenBy(f => Math.Min(f.KeywordRank < 0 ? int.MaxValue : f.KeywordRank, f.SemanticRank < 0 ? int.MaxValue : f.SemanticRank))
            .ThenBy(f => f.Chunk.Id, StringComparer.Ordinal)
            .Take(k)
            .Select(f => new RetrievedChunk
            {
                Chunk = f.Chunk,
                Score = Math.Round(f.Score, 6),
                MatchKind = f.KeywordRank >= 0 && f.SemanticRank >= 0
                    ? RagMatchKind.Hybrid
                    : (f.KeywordRank >= 0 ? RagMatchKind.Keyword : RagMatchKind.Semantic),
                KeywordRank = f.KeywordRank,
                SemanticRank = f.SemanticRank,
                Similarity = f.Similarity
            }).ToList();

        return new RagRetrieval { Items = ordered, Mode = "混合检索（关键词 + 语义）" };
    }

    /// <summary>构造发送给对话模型的用户消息（带编号的资料片段 + 问题）。</summary>
    public static string BuildUserPrompt(string question, IReadOnlyList<RagSource> sources)
    {
        var sb = new StringBuilder();
        sb.AppendLine("【资料片段】");
        foreach (var source in sources)
        {
            sb.Append('[').Append(source.Number).Append("] 来源：").Append(source.DocName);
            if (!string.IsNullOrWhiteSpace(source.Location)) sb.Append('（').Append(source.Location).Append('）');
            sb.AppendLine();
            sb.Append("内容：").AppendLine(source.Chunk.Text);
            sb.AppendLine();
        }
        sb.AppendLine("【问题】");
        sb.Append(question.Trim());
        return sb.ToString();
    }

    /// <summary>只做检索、不调用模型（用于检索预览或没有对话模型时）。</summary>
    public RagAskResult RetrieveOnly(string? question, float[]? queryVector = null, int topK = RagSettings.DefaultTopK)
    {
        var sw = Stopwatch.StartNew();
        string q = (question ?? "").Trim();
        var retrieval = Retrieve(q, queryVector, topK);
        sw.Stop();
        if (retrieval.Items.Count == 0)
        {
            return new RagAskResult
            {
                Kind = RagAnswerKind.NoResults, Question = q, RetrievalMode = retrieval.Mode, ElapsedMs = sw.ElapsedMilliseconds
            };
        }
        return new RagAskResult
        {
            Kind = RagAnswerKind.SearchOnly,
            Question = q,
            Sources = BuildSources(retrieval.Items, MaxContextChars),
            RetrievalMode = retrieval.Mode,
            ElapsedMs = sw.ElapsedMilliseconds
        };
    }

    /// <summary>
    /// 完整问答流程：语义查询向量（可选）→ 混合检索 → 组织资料片段 → 流式生成回答 → 解析引用。
    /// 用户取消时抛出 <see cref="OperationCanceledException"/>（调用方可保留已生成的部分文本）。
    /// </summary>
    public async Task<RagAskResult> AskAsync(string? question, RagSettings settings, IRagChatClient chat, IRagEmbeddingClient embeddings,
        Action<string>? onDelta = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(chat);
        ArgumentNullException.ThrowIfNull(embeddings);

        var sw = Stopwatch.StartNew();
        string q = (question ?? "").Trim();
        if (q.Length == 0)
            return new RagAskResult { Kind = RagAnswerKind.NoResults, ElapsedMs = sw.ElapsedMilliseconds };

        string? warning = null;
        float[]? queryVector = null;
        var vectors = _vectors;
        if (settings.HasEmbeddingModel && vectors != null && vectors.VectorizedChunks > 0)
        {
            try
            {
                var embedded = await embeddings.EmbedAsync(settings, new[] { q }, ct).ConfigureAwait(false);
                if (embedded.Length > 0 && embedded[0] != null && embedded[0].Length > 0) queryVector = embedded[0];
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                warning = "语义检索不可用，已回退为关键词检索：" + ex.Message;
            }
        }

        var retrieval = Retrieve(q, queryVector, settings.TopK);
        if (retrieval.Items.Count == 0)
        {
            return new RagAskResult
            {
                Kind = RagAnswerKind.NoResults,
                Question = q,
                RetrievalMode = retrieval.Mode,
                ElapsedMs = sw.ElapsedMilliseconds,
                Warning = warning
            };
        }

        var sources = BuildSources(retrieval.Items, MaxContextChars);
        if (!settings.HasChatModel)
        {
            sw.Stop();
            return new RagAskResult
            {
                Kind = RagAnswerKind.SearchOnly,
                Question = q,
                Sources = sources,
                RetrievalMode = retrieval.Mode,
                ElapsedMs = sw.ElapsedMilliseconds,
                Warning = warning
            };
        }

        var messages = new[]
        {
            new RagChatMessage("system", SystemPrompt),
            new RagChatMessage("user", BuildUserPrompt(q, sources))
        };

        string answer;
        try
        {
            answer = await chat.CompleteAsync(settings, messages, onDelta, ct).ConfigureAwait(false) ?? "";
        }
        catch (RagApiException ex)
        {
            sw.Stop();
            return new RagAskResult
            {
                Kind = RagAnswerKind.SearchOnly,
                Question = q,
                Sources = sources,
                RetrievalMode = retrieval.Mode,
                Model = settings.ChatModel,
                ElapsedMs = sw.ElapsedMilliseconds,
                Warning = warning,
                Error = ex.Message
            };
        }

        sw.Stop();
        var (segments, cited) = CitationParser.Parse(answer, sources.Count);
        foreach (var source in sources) source.Cited = cited.Contains(source.Number);

        return new RagAskResult
        {
            Kind = RagAnswerKind.Answered,
            Question = q,
            AnswerText = answer,
            Segments = segments,
            Sources = sources,
            RetrievalMode = retrieval.Mode,
            Model = settings.ChatModel,
            ElapsedMs = sw.ElapsedMilliseconds,
            Warning = warning
        };
    }

    private sealed class FusionItem
    {
        public FusionItem(RagChunk chunk) { Chunk = chunk; }
        public RagChunk Chunk { get; }
        public int KeywordRank { get; set; } = -1;
        public int SemanticRank { get; set; } = -1;
        public double Similarity { get; set; }
        public double Score { get; set; }
    }
}
