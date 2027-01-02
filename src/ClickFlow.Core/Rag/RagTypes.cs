using ClickFlow.Core.Models;

namespace ClickFlow.Core.Rag;

/// <summary>检索命中的匹配方式。</summary>
public enum RagMatchKind
{
    Keyword,
    Semantic,
    Hybrid
}

/// <summary>知识库中的一个文本片段（切分自文档正文），带出处位置与内容指纹。</summary>
public sealed class RagChunk
{
    public required string Id { get; init; }
    public required int Index { get; init; }
    public required string DocPath { get; init; }
    public required string DocName { get; init; }
    public required string Folder { get; init; }
    public required string Text { get; init; }

    /// <summary>片段在文档归一化正文中的起止偏移（End 不含）。</summary>
    public int Start { get; init; }
    public int End { get; init; }

    /// <summary>出处位置标签，例如「第 3 页」「幻灯片 5」「工作表「预算」」「章节「研究方法」」「第 12 行」；未知时为空串。</summary>
    public string Location { get; init; } = "";

    /// <summary>片段正文的 SHA-1 前 16 位十六进制，用于向量缓存复用。</summary>
    public required string ContentHash { get; init; }
}

/// <summary>带分值与匹配方式的检索结果。</summary>
public sealed class RetrievedChunk
{
    public required RagChunk Chunk { get; init; }
    public double Score { get; init; }
    public RagMatchKind MatchKind { get; init; }
    public int KeywordRank { get; init; } = -1;
    public int SemanticRank { get; init; } = -1;
    public double Similarity { get; init; }
}

/// <summary>回答中引用的资料出处（编号与模型回答里的 [n] 对应）。</summary>
public sealed class RagSource
{
    public required int Number { get; init; }
    public required RagChunk Chunk { get; init; }
    public bool Cited { get; set; }
    public RagMatchKind MatchKind { get; init; }
    public double Score { get; init; }
    public double Similarity { get; init; }
    public int KeywordRank { get; init; } = -1;
    public int SemanticRank { get; init; } = -1;

    public string DocPath => Chunk.DocPath;
    public string DocName => Chunk.DocName;
    public string Folder => Chunk.Folder;
    public string Location => Chunk.Location;
    public string Text => Chunk.Text;
}

/// <summary>回答文本片段；Citation 非空表示这是一处可点击的引用编号（值为出处编号）。</summary>
public readonly record struct AnswerSegment(string Text, int? Citation);

public enum RagAnswerKind
{
    /// <summary>已由对话模型生成回答。</summary>
    Answered,
    /// <summary>未配置对话模型或调用失败前仅做检索：返回相关片段，不生成回答。</summary>
    SearchOnly,
    /// <summary>知识库中没有找到与问题相关的片段。</summary>
    NoResults
}

public sealed class RagAskResult
{
    public RagAnswerKind Kind { get; init; }
    public string Question { get; init; } = "";
    public string AnswerText { get; init; } = "";
    public IReadOnlyList<AnswerSegment> Segments { get; init; } = Array.Empty<AnswerSegment>();
    public IReadOnlyList<RagSource> Sources { get; init; } = Array.Empty<RagSource>();
    public string RetrievalMode { get; init; } = "关键词检索";
    public string? Model { get; init; }
    public long ElapsedMs { get; init; }
    public string? Warning { get; init; }

    /// <summary>生成回答失败时的错误原因（此时仍会返回检索到的出处）。</summary>
    public string? Error { get; init; }
}

/// <summary>单条聊天消息。</summary>
public sealed record RagChatMessage(string Role, string Content);

/// <summary>对话模型调用接口（便于测试替换）。</summary>
public interface IRagChatClient
{
    Task<string> CompleteAsync(RagSettings settings, IReadOnlyList<RagChatMessage> messages, Action<string>? onDelta, CancellationToken ct);
}

/// <summary>向量模型调用接口（便于测试替换）。</summary>
public interface IRagEmbeddingClient
{
    Task<float[][]> EmbedAsync(RagSettings settings, IReadOnlyList<string> inputs, CancellationToken ct);
}

/// <summary>模型服务调用失败（消息为可直接展示的中文原因）。</summary>
public sealed class RagApiException : Exception
{
    public RagApiException(string message, int? statusCode = null) : base(message)
    {
        StatusCode = statusCode;
    }

    public int? StatusCode { get; }
}

/// <summary>检索评估用：返回前 N 个片段及匹配信息（供测试与界面展示）。</summary>
public sealed class RagRetrieval
{
    public IReadOnlyList<RetrievedChunk> Items { get; init; } = Array.Empty<RetrievedChunk>();
    public string Mode { get; init; } = "关键词检索";
}
