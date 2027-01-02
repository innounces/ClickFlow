using System.Security.Cryptography;
using System.Text;
using ClickFlow.Core.Models;

namespace ClickFlow.Core.Translate;

/// <summary>一次翻译（文本翻译或句子 / 段落的划词翻译）的译文库文档（原文 + 译文 + 方向 / 模型信息）。</summary>
public sealed class TextTranslationDocument
{
    public TranslateDirection Direction { get; init; } = TranslateDirection.EnToZh;
    public string Model { get; init; } = "";
    public DateTime UpdatedAt { get; init; } = DateTime.Now;
    public required string SourceText { get; init; }
    public required string Translation { get; init; }
}

/// <summary>
/// 译文库：把文本翻译与句子 / 段落的划词译文保存为 UTF-8 Markdown 文件，供「全文搜索」与知识库问答索引。
/// 按「原文 + 方向」生成固定文件名（同一内容重复翻译时覆盖更新，不产生重复文件）。
/// 所有写入均为临时文件 + 原子替换；写入失败时返回空路径，不抛出异常。
/// </summary>
public sealed class TranslationLibrary
{
    private readonly string _directory;

    public TranslationLibrary(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) throw new ArgumentException("译文库目录不能为空", nameof(directory));
        _directory = Path.GetFullPath(directory);
    }

    public string DirectoryPath => _directory;

    // ===================== 文件命名 =====================

    /// <summary>文本译文文件名：译文-文本-{原文首行片段}-{原文与方向哈希8}.md。</summary>
    public string GetTextFileName(string? sourceText, TranslateDirection direction)
    {
        string source = (sourceText ?? "").Trim();
        string titleSource = FirstLine(source, 18);
        string slug = SafeFileName(titleSource, 18, "文本");
        return $"译文-文本-{slug}-{ShortHash(((int)direction) + "\n" + source)}.md";
    }

    public string GetTextPath(string? sourceText, TranslateDirection direction) => Path.Combine(_directory, GetTextFileName(sourceText, direction));

    // ===================== 写入 =====================

    /// <summary>保存（覆盖）文本译文文件；原文或译文为空时不写入并返回空串。</summary>
    public string SaveText(TextTranslationDocument? document)
    {
        if (document == null) return "";
        string source = (document.SourceText ?? "").Trim();
        string translation = (document.Translation ?? "").Trim();
        if (source.Length == 0 || translation.Length == 0) return "";
        string markdown = BuildTextMarkdown(document, source, translation);
        string path = GetTextPath(source, document.Direction);
        return TryWriteAtomic(path, markdown) ? path : "";
    }

    // ===================== Markdown 内容 =====================

    private static string BuildTextMarkdown(TextTranslationDocument document, string source, string translation)
    {
        var sb = new StringBuilder();
        string title = FirstLine(source, 40);
        if (title.Length == 0) title = "文本翻译";
        sb.Append("# 译文：").Append(title).Append('\n').Append('\n');
        sb.Append("- 翻译方向：").Append(DescribeDirection(document.Direction)).Append('\n');
        sb.Append("- 翻译模型：").Append(string.IsNullOrWhiteSpace(document.Model) ? "未记录" : document.Model.Trim()).Append('\n');
        sb.Append("- 更新时间：").Append(document.UpdatedAt.ToString("yyyy-MM-dd HH:mm:ss")).Append('\n');
        sb.Append('\n');
        sb.Append("> 本文件由 ClickFlow「中英互译」的文本翻译或划词翻译（句子 / 段落）自动生成，同一原文重复翻译会更新本文件。\n\n");
        sb.Append("**原文**\n\n").Append(source).Append("\n\n");
        sb.Append("**译文**\n\n").Append(translation).Append('\n');
        return sb.ToString();
    }

    public static string DescribeDirection(TranslateDirection direction) => direction switch
    {
        TranslateDirection.EnToZh => "英 → 中",
        TranslateDirection.ZhToEn => "中 → 英",
        _ => "自动识别（按段落判断语言）"
    };

    // ===================== 工具 =====================

    private bool TryWriteAtomic(string path, string content)
    {
        string? temp = null;
        try
        {
            Directory.CreateDirectory(_directory);
            temp = path + "." + Guid.NewGuid().ToString("N")[..6] + ".tmp";
            File.WriteAllText(temp, content, new UTF8Encoding(false));
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch
        {
            try
            {
                if (temp != null && File.Exists(temp)) File.Delete(temp);
            }
            catch
            {
                // 忽略临时文件清理失败
            }
            return false;
        }
    }

    private static string FirstLine(string? text, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        foreach (string line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            string trimmed = line.Trim();
            if (trimmed.Length == 0) continue;
            return trimmed.Length > maxChars ? trimmed[..maxChars] : trimmed;
        }
        return "";
    }

    /// <summary>把任意文本转为安全的文件名片段：空白与非法字符折叠为 -，去掉首尾连字符 / 点，超长截断。</summary>
    public static string SafeFileName(string? text, int maxLength, string fallback = "未命名")
    {
        if (string.IsNullOrWhiteSpace(text)) return fallback;
        int max = Math.Max(1, maxLength);
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(text.Length);
        foreach (char c in text.Trim())
        {
            bool bad = char.IsWhiteSpace(c) || char.IsControl(c) || Array.IndexOf(invalid, c) >= 0
                       || c == '/' || c == '\\' || c == ':' || c == '*' || c == '?' || c == '"' || c == '<' || c == '>' || c == '|';
            if (bad)
            {
                if (sb.Length > 0 && sb[^1] != '-') sb.Append('-');
                continue;
            }
            sb.Append(c);
        }
        string result = sb.ToString().Trim('-', '.', ' ');
        if (result.Length > max) result = result[..max].TrimEnd('-', '.', ' ');
        return result.Length == 0 ? fallback : result;
    }

    private static string ShortHash(string text)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(hash.AsSpan(0, 4)).ToLowerInvariant();
    }
}
