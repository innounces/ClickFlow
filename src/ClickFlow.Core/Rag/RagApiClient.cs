using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ClickFlow.Core.Models;

namespace ClickFlow.Core.Rag;

/// <summary>
/// OpenAI 兼容接口客户端：POST {base}/chat/completions（支持 SSE 流式输出）与 POST {base}/embeddings。
/// 适用于 DeepSeek、OpenAI、Ollama、LM Studio 等兼容服务；所有失败都转换为带中文原因的 <see cref="RagApiException"/>。
/// </summary>
public sealed class RagApiClient : IRagChatClient, IRagEmbeddingClient
{
    private const int ChatTimeoutMs = 300_000;
    private const int EmbedTimeoutMs = 120_000;

    private static readonly HttpClient SharedHttp = CreateSharedHttpClient();
    private static readonly JsonSerializerOptions JsonOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly HttpClient _http;

    public RagApiClient(HttpClient? httpClient = null)
    {
        _http = httpClient ?? SharedHttp;
    }

    private static HttpClient CreateSharedHttpClient() => new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        ConnectTimeout = TimeSpan.FromSeconds(20)
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    /// <summary>把基础地址解析为具体端点；基础地址没有路径时自动补 /v1（如 https://api.deepseek.com → /v1/chat/completions）。</summary>
    public static Uri BuildEndpoint(string baseUrl, string suffix)
    {
        string normalized = RagSettings.NormalizeBaseUrl(baseUrl)
                            ?? throw new RagApiException("API 地址格式不正确，应为 http:// 或 https:// 开头的完整地址");
        var baseUri = new Uri(normalized);
        string path = baseUri.AbsolutePath.TrimEnd('/');
        if (path.Length == 0) path = "/v1";
        return new Uri($"{baseUri.Scheme}://{baseUri.Authority}{path}/{suffix.TrimStart('/')}");
    }

    /// <inheritdoc />
    public async Task<string> CompleteAsync(RagSettings settings, IReadOnlyList<RagChatMessage> messages, Action<string>? onDelta, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(messages);
        string model = (settings.ChatModel ?? "").Trim();
        if (model.Length == 0) throw new RagApiException("未配置对话模型");

        Uri endpoint = BuildEndpoint(settings.ApiBaseUrl, "chat/completions");
        var payload = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["messages"] = messages.Select(m => new Dictionary<string, string> { ["role"] = m.Role, ["content"] = m.Content }).ToArray(),
            ["stream"] = true
        };
        if (!LooksLikeReasoningModel(model)) payload["temperature"] = 0.2;

        using var request = CreateJsonRequest(endpoint, settings, payload);
        request.Headers.Accept.ParseAdd("text/event-stream");
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(ChatTimeoutMs);

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RagApiException($"请求超时（{ChatTimeoutMs / 1000} 秒），请检查网络或模型服务状态");
        }
        catch (HttpRequestException ex)
        {
            throw new RagApiException("无法连接模型服务：" + DescribeHttpError(ex));
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode) throw await ReadErrorAsync(response, ct).ConfigureAwait(false);

            string? mediaType = response.Content.Headers.ContentType?.MediaType;
            bool streaming = mediaType != null && mediaType.Contains("event-stream", StringComparison.OrdinalIgnoreCase);

            if (!streaming)
            {
                // 少数兼容服务忽略 stream=true，直接返回完整 JSON
                string body;
                try
                {
                    body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    throw new RagApiException("读取模型响应超时");
                }
                string content = ExtractFullContent(body);
                if (content.Length > 0) onDelta?.Invoke(content);
                return content;
            }

            var sb = new StringBuilder();
            try
            {
                using var stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                while (true)
                {
                    string? line = await reader.ReadLineAsync(timeoutCts.Token).ConfigureAwait(false);
                    if (line == null) break;
                    if (line.Length == 0 || line[0] == ':') continue;
                    if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
                    string data = line[5..].Trim();
                    if (data.Length == 0) continue;
                    if (data == "[DONE]") break;
                    string? delta = ExtractDeltaContent(data);
                    if (!string.IsNullOrEmpty(delta))
                    {
                        sb.Append(delta);
                        onDelta?.Invoke(delta);
                    }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new RagApiException("读取模型流式响应超时");
            }
            catch (IOException ex)
            {
                throw new RagApiException("读取模型流式响应中断：" + ex.Message);
            }
            return sb.ToString();
        }
    }

    /// <inheritdoc />
    public async Task<float[][]> EmbedAsync(RagSettings settings, IReadOnlyList<string> inputs, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(inputs);
        if (inputs.Count == 0) return Array.Empty<float[]>();
        string model = (settings.EmbeddingModel ?? "").Trim();
        if (model.Length == 0) throw new RagApiException("未配置向量模型");

        Uri endpoint = BuildEndpoint(settings.ApiBaseUrl, "embeddings");
        var payload = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["input"] = inputs.ToArray()
        };

        using var request = CreateJsonRequest(endpoint, settings, payload);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(EmbedTimeoutMs);

        HttpResponseMessage response;
        try
        {
            response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new RagApiException($"向量接口请求超时（{EmbedTimeoutMs / 1000} 秒）");
        }
        catch (HttpRequestException ex)
        {
            throw new RagApiException("无法连接向量服务：" + DescribeHttpError(ex));
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode) throw await ReadErrorAsync(response, ct).ConfigureAwait(false);

            string body;
            try
            {
                body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new RagApiException("读取向量响应超时");
            }

            try
            {
                using var doc = JsonDocument.Parse(body);
                if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
                    throw new RagApiException("向量接口响应格式不正确：缺少 data 数组");

                var result = new float[inputs.Count][];
                int order = 0;
                foreach (var item in data.EnumerateArray())
                {
                    int index = order++;
                    if (item.ValueKind == JsonValueKind.Object &&
                        item.TryGetProperty("index", out var idx) && idx.ValueKind == JsonValueKind.Number &&
                        idx.TryGetInt32(out int parsed))
                    {
                        index = parsed;
                    }
                    if (index < 0 || index >= inputs.Count)
                        throw new RagApiException("向量接口返回的 index 超出请求范围");
                    if (!item.TryGetProperty("embedding", out var embedding) || embedding.ValueKind != JsonValueKind.Array)
                        throw new RagApiException("向量接口响应缺少 embedding 数据");

                    int dim = embedding.GetArrayLength();
                    if (dim == 0) throw new RagApiException("向量接口返回了空的向量");
                    var vector = new float[dim];
                    int i = 0;
                    foreach (var value in embedding.EnumerateArray())
                    {
                        if (value.ValueKind != JsonValueKind.Number || !value.TryGetSingle(out float f))
                            throw new RagApiException("向量接口返回了非数值的向量元素");
                        vector[i++] = f;
                    }
                    result[index] = vector;
                }

                for (int i = 0; i < result.Length; i++)
                    if (result[i] == null) throw new RagApiException($"向量接口返回的数据不完整（缺少第 {i + 1} 条）");
                return result;
            }
            catch (JsonException)
            {
                throw new RagApiException("向量接口响应不是合法的 JSON");
            }
        }
    }

    /// <summary>测试对话模型连通性：发送一句简短问候并返回模型输出。</summary>
    public Task<string> TestChatAsync(RagSettings settings, CancellationToken ct = default)
        => CompleteAsync(settings, new[] { new RagChatMessage("user", "请只回复四个字：连接成功") }, null, ct);

    /// <summary>测试向量模型连通性：返回向量维度。</summary>
    public async Task<int> TestEmbeddingAsync(RagSettings settings, CancellationToken ct = default)
    {
        var vectors = await EmbedAsync(settings, new[] { "连接测试" }, ct).ConfigureAwait(false);
        return vectors.Length > 0 ? vectors[0].Length : 0;
    }

    private static HttpRequestMessage CreateJsonRequest(Uri endpoint, RagSettings settings, object payload)
    {
        string json = JsonSerializer.Serialize(payload, JsonOptions);
        var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        string key = (settings.ApiKey ?? "").Trim();
        if (key.Length > 0) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        return request;
    }

    /// <summary>o 系列与 GPT-5 等推理模型不接受 temperature 参数，请求时省略。</summary>
    private static bool LooksLikeReasoningModel(string model)
    {
        string m = model.Trim().ToLowerInvariant();
        return m.StartsWith("o1", StringComparison.Ordinal) || m.StartsWith("o3", StringComparison.Ordinal)
               || m.StartsWith("o4", StringComparison.Ordinal) || m.StartsWith("gpt-5", StringComparison.Ordinal);
    }

    private static string? ExtractDeltaContent(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                return null;
            var first = choices[0];
            if (first.ValueKind != JsonValueKind.Object) return null;
            if (first.TryGetProperty("delta", out var delta) && delta.ValueKind == JsonValueKind.Object)
                return ReadContentProperty(delta);
            if (first.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
                return ReadContentProperty(message);
            if (first.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                return text.GetString();
            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string ExtractFullContent(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return "";
            if (!root.TryGetProperty("choices", out var choices) || choices.ValueKind != JsonValueKind.Array || choices.GetArrayLength() == 0)
                return "";
            var first = choices[0];
            if (first.ValueKind != JsonValueKind.Object) return "";
            if (first.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.Object)
                return ReadContentProperty(message) ?? "";
            if (first.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                return text.GetString() ?? "";
            return "";
        }
        catch (JsonException)
        {
            return "";
        }
    }

    private static string? ReadContentProperty(JsonElement element)
    {
        if (!element.TryGetProperty("content", out var content)) return null;
        if (content.ValueKind == JsonValueKind.String) return content.GetString();
        if (content.ValueKind == JsonValueKind.Array)
        {
            // 多模态响应：拼接 {type: text, text: ...} 片段
            var sb = new StringBuilder();
            foreach (var part in content.EnumerateArray())
            {
                if (part.ValueKind == JsonValueKind.Object && part.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String)
                    sb.Append(t.GetString());
            }
            return sb.ToString();
        }
        return null;
    }

    private static async Task<RagApiException> ReadErrorAsync(HttpResponseMessage response, CancellationToken ct)
    {
        string body = "";
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(10_000);
            body = await response.Content.ReadAsStringAsync(cts.Token).ConfigureAwait(false);
        }
        catch
        {
            // 读取错误详情失败时只用状态码提示
        }

        int code = (int)response.StatusCode;
        string detail = ExtractErrorMessage(body);
        string prefix = code switch
        {
            401 or 403 => "API Key 无效或没有访问权限",
            404 => "接口地址或模型不存在",
            429 => "请求过于频繁或额度不足",
            400 => "请求被模型服务拒绝",
            >= 500 => "模型服务暂时不可用",
            _ => "模型服务返回错误"
        };
        string message = $"{prefix}（HTTP {code}）";
        if (detail.Length > 0) message += "：" + detail;
        return new RagApiException(message, code);
    }

    private static string ExtractErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return "";
        string trimmed = body.Trim();
        if (trimmed.StartsWith('<')) return ""; // HTML 错误页不直接展示
        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                if (root.TryGetProperty("error", out var error))
                {
                    if (error.ValueKind == JsonValueKind.String) return Truncate(error.GetString() ?? "", 180);
                    if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.String)
                        return Truncate(msg.GetString() ?? "", 180);
                }
                if (root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
                    return Truncate(message.GetString() ?? "", 180);
            }
        }
        catch (JsonException)
        {
            // 非 JSON 文本
        }
        return Truncate(trimmed.Replace('\r', ' ').Replace('\n', ' '), 120);
    }

    private static string DescribeHttpError(HttpRequestException ex)
    {
        string detail = (ex.InnerException?.Message ?? ex.Message).Replace('\r', ' ').Replace('\n', ' ').Trim();
        detail = detail.TrimEnd('。', '.', '；', ';', ' ');
        return Truncate(detail, 160) + "；请检查 API 地址、网络或代理设置";
    }

    private static string Truncate(string text, int max)
    {
        text = text.Trim();
        return text.Length > max ? text[..max] + "…" : text;
    }
}
