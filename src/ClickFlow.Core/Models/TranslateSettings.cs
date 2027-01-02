using System.Text.Json.Serialization;

namespace ClickFlow.Core.Models;

/// <summary>翻译方向。Auto 表示按原文语言自动判断：中文译为英文，其余译为中文。</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum TranslateDirection
{
    Auto,
    EnToZh,
    ZhToEn
}

/// <summary>
/// 中英互译的偏好设置。接口地址、密钥与对话模型复用 <see cref="RagSettings"/> 中配置的模型服务，
/// 这里只保存翻译方向、专业领域提示与是否缓存译文。
/// </summary>
public sealed class TranslateSettings
{
    public const int MaxDomainChars = 60;

    public TranslateDirection Direction { get; set; } = TranslateDirection.Auto;

    /// <summary>可选的专业领域 / 术语参考，例如「机器学习」；会写入系统提示词以约束术语与风格。</summary>
    public string Domain { get; set; } = "";

    /// <summary>是否把译文缓存到本机（重新打开文献或再次翻译相同内容时无需重复调用模型）。</summary>
    public bool UseCache { get; set; } = true;

    /// <summary>
    /// 是否把译文保存到本机译文库（可检索的 Markdown 文件）并自动把译文库加入「全文搜索」的搜索范围。默认开启。
    /// </summary>
    public bool SaveToLibrary { get; set; } = true;

    public TranslateSettings Clone() => new()
    {
        Direction = Direction,
        Domain = Domain,
        UseCache = UseCache,
        SaveToLibrary = SaveToLibrary
    };

    public void Normalize()
    {
        if (!Enum.IsDefined(Direction)) Direction = TranslateDirection.Auto;
        Domain = (Domain ?? "").Trim();
        if (Domain.Length > MaxDomainChars) Domain = Domain[..MaxDomainChars];
    }
}
