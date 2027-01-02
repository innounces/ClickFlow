using System.Text.Json.Serialization;

namespace ClickFlow.Core.Models;

/// <summary>
/// 知识库问答（RAG）的模型与检索设置。兼容 OpenAI Chat Completions / Embeddings 协议的服务
/// （DeepSeek、OpenAI、Ollama、LM Studio 等），设置仅保存在本机设置文件中。
/// </summary>
public sealed class RagSettings
{
    public const int MinTopK = 1;
    public const int MaxTopK = 12;
    public const int DefaultTopK = 6;

    /// <summary>OpenAI 兼容接口的基础地址，例如 https://api.deepseek.com/v1 或 http://localhost:11434/v1。</summary>
    public string ApiBaseUrl { get; set; } = "";

    /// <summary>接口密钥；本机服务（localhost / 127.0.0.1）可留空。</summary>
    public string ApiKey { get; set; } = "";

    /// <summary>对话模型名，例如 deepseek-chat、gpt-4o-mini、qwen2.5:7b；留空表示不生成回答（仅检索）。</summary>
    public string ChatModel { get; set; } = "";

    /// <summary>可选的向量模型名，例如 text-embedding-3-small、bge-m3、nomic-embed-text；留空表示仅关键词检索。</summary>
    public string EmbeddingModel { get; set; } = "";

    /// <summary>回答时引用的资料片段数量上限。</summary>
    public int TopK { get; set; } = DefaultTopK;

    /// <summary>是否具备调用对话模型的条件（地址与模型已填，远程服务还需要密钥）。</summary>
    [JsonIgnore]
    public bool HasChatModel => NormalizeBaseUrl(ApiBaseUrl) != null
                                && !string.IsNullOrWhiteSpace(ChatModel)
                                && (!string.IsNullOrWhiteSpace(ApiKey) || IsLoopbackUrl(ApiBaseUrl));

    [JsonIgnore]
    public bool HasEmbeddingModel => NormalizeBaseUrl(ApiBaseUrl) != null
                                     && !string.IsNullOrWhiteSpace(EmbeddingModel)
                                     && (!string.IsNullOrWhiteSpace(ApiKey) || IsLoopbackUrl(ApiBaseUrl));

    /// <summary>是否配置了任何模型能力；false 时知识库问答退化为纯检索（仍可给出处）。</summary>
    [JsonIgnore]
    public bool IsConfigured => HasChatModel || HasEmbeddingModel;

    public RagSettings Clone() => new()
    {
        ApiBaseUrl = ApiBaseUrl,
        ApiKey = ApiKey,
        ChatModel = ChatModel,
        EmbeddingModel = EmbeddingModel,
        TopK = TopK
    };

    /// <summary>清洗设置：去除首尾空白、规范化地址、限制 TopK 范围。不会清空非法地址（由 Validate 报错）。</summary>
    public void Normalize()
    {
        ApiKey = (ApiKey ?? "").Trim();
        ChatModel = (ChatModel ?? "").Trim();
        EmbeddingModel = (EmbeddingModel ?? "").Trim();
        string rawUrl = (ApiBaseUrl ?? "").Trim();
        ApiBaseUrl = rawUrl.Length == 0 ? "" : (NormalizeBaseUrl(rawUrl) ?? rawUrl);
        if (TopK < MinTopK) TopK = MinTopK;
        if (TopK > MaxTopK) TopK = MaxTopK;
    }

    /// <summary>校验设置，返回中文错误列表；空列表表示有效（全部留空表示仅使用检索模式）。</summary>
    public List<string> Validate()
    {
        var errors = new List<string>();
        string rawUrl = (ApiBaseUrl ?? "").Trim();
        string chat = (ChatModel ?? "").Trim();
        string embed = (EmbeddingModel ?? "").Trim();
        string key = (ApiKey ?? "").Trim();

        if (rawUrl.Length == 0 && chat.Length == 0 && embed.Length == 0 && key.Length == 0)
            return errors; // 未配置：仅检索模式

        string? normalized = NormalizeBaseUrl(rawUrl);
        if (rawUrl.Length == 0)
            errors.Add("请填写 API 地址（例如 https://api.deepseek.com/v1）");
        else if (normalized == null)
            errors.Add("API 地址格式不正确，应为 http:// 或 https:// 开头的完整地址");

        if (chat.Length == 0 && embed.Length == 0)
            errors.Add("请填写对话模型或向量模型（至少一项）");

        if (normalized != null && !IsLoopbackUrl(normalized) && key.Length == 0)
            errors.Add("远程模型服务需要填写 API Key；使用本机 Ollama 等本地服务时地址填 localhost 可留空");

        if (TopK < MinTopK || TopK > MaxTopK)
            errors.Add($"引用片段数需在 {MinTopK}–{MaxTopK} 之间");

        return errors;
    }

    /// <summary>
    /// 规范化接口基础地址：只接受 http/https 绝对地址；去掉末尾的 /，并剥离用户可能粘贴的
    /// /chat/completions、/embeddings 端点后缀，统一返回基础地址。非法时返回 null。
    /// </summary>
    public static string? NormalizeBaseUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string text = raw.Trim();
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        if (string.IsNullOrWhiteSpace(uri.Host)) return null;

        string path = uri.AbsolutePath.TrimEnd('/');
        const string chatSuffix = "/chat/completions";
        const string embeddingsSuffix = "/embeddings";
        if (path.EndsWith(chatSuffix, StringComparison.OrdinalIgnoreCase))
            path = path[..^chatSuffix.Length];
        else if (path.EndsWith(embeddingsSuffix, StringComparison.OrdinalIgnoreCase))
            path = path[..^embeddingsSuffix.Length];
        path = path.TrimEnd('/');

        var builder = new UriBuilder(uri) { Path = path, Query = "", Fragment = "" };
        if (uri.IsDefaultPort) builder.Port = -1;
        return builder.Uri.GetLeftPart(UriPartial.Authority) + path;
    }

    /// <summary>判断地址是否指向本机回环服务（localhost / 127.x / ::1）。</summary>
    public static bool IsLoopbackUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        string text = raw.Trim();
        if (!text.Contains("://", StringComparison.Ordinal)) text = "http://" + text;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return false;
        if (uri.IsLoopback) return true;
        string host = uri.Host.Trim('[', ']');
        return host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
               || host == "::1"
               || host.StartsWith("127.", StringComparison.Ordinal);
    }
}
