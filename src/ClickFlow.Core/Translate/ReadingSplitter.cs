using System.Text;
using ClickFlow.Core.Models;

namespace ClickFlow.Core.Translate;

/// <summary>中英文语言粗判与翻译方向解析。</summary>
public static class LanguageDetector
{
    /// <summary>
    /// 判断文本是否以中文为主：统计汉字与拉丁字母数量，汉字数量达到拉丁字母的三分之一即视为中文
    /// （中文学术文本中夹杂英文术语、缩写时仍能正确判断；英文文本里偶有中文按英文处理）。
    /// </summary>
    public static bool LooksLikeChinese(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        int cjk = 0;
        int latin = 0;
        foreach (char c in text)
        {
            if (IsCjk(c)) cjk++;
            else if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')) latin++;
            if (cjk + latin >= 20000) break; // 取足够长的样本即可
        }
        if (cjk == 0) return false;
        if (latin == 0) return true;
        return cjk * 3 >= latin;
    }

    /// <summary>把用户选择的方向解析为实际方向：Auto 时按文本语言判断，空文本默认英译中。</summary>
    public static TranslateDirection Resolve(TranslateDirection requested, string? text)
    {
        if (requested == TranslateDirection.EnToZh || requested == TranslateDirection.ZhToEn) return requested;
        return LooksLikeChinese(text) ? TranslateDirection.ZhToEn : TranslateDirection.EnToZh;
    }

    public static bool IsCjk(char c) =>
        (c >= '\u4E00' && c <= '\u9FFF')     // CJK 统一表意文字
        || (c >= '\u3400' && c <= '\u4DBF')  // 扩展 A
        || (c >= '\uF900' && c <= '\uFAFF'); // 兼容表意文字
}

/// <summary>
/// 翻译文本切分工具：按句末标点断句，并把长文本切分为适合单次调用模型的块（每块不超过上限）。
/// </summary>
public static class ReadingSplitter
{
    public const int DefaultChunkChars = 2400;

    /// <summary>
    /// 按句末标点（. ! ? 。 ！ ？）切句，保留标点与紧随其后的右引号 / 右括号。
    /// 英文句点后会检查下一个非空字符是否像句首（大写字母、数字、汉字或引号 / 左括号），
    /// 并跳过常见缩写（Fig.、Eq.、et al.、e.g.、i.e. 等），避免把句子切碎。
    /// </summary>
    public static List<string> SplitSentences(string? text)
    {
        var result = new List<string>();
        if (string.IsNullOrEmpty(text)) return result;

        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            bool cjkEnd = c == '。' || c == '！' || c == '？';
            bool asciiEnd = c == '.' || c == '!' || c == '?';
            if (!cjkEnd && !asciiEnd) continue;

            int end = i + 1;
            while (end < text.Length && IsClosingOrRepeat(text[end])) end++;

            if (cjkEnd)
            {
                if (end < text.Length && !(LanguageDetector.IsCjk(text[end]) || char.IsLetterOrDigit(text[end]) || IsOpening(text[end])))
                {
                    i = end - 1;
                    continue;
                }
                result.Add(text[start..end]);
                start = end;
                i = end - 1;
                continue;
            }

            // 英文标点：后面必须是空白或结尾，否则视为句内标点（小数、缩写、网址等）
            if (end < text.Length && !char.IsWhiteSpace(text[end]))
            {
                i = end - 1;
                continue;
            }
            int next = end;
            while (next < text.Length && char.IsWhiteSpace(text[next])) next++;
            if (next < text.Length)
            {
                char n = text[next];
                bool looksLikeSentenceStart = char.IsUpper(n) || char.IsDigit(n) || LanguageDetector.IsCjk(n) || IsOpening(n);
                if (!looksLikeSentenceStart)
                {
                    i = end - 1;
                    continue;
                }
                if (c == '.' && IsAbbreviation(text, start, i))
                {
                    i = end - 1;
                    continue;
                }
            }
            result.Add(text[start..end]);
            start = end;
            i = end - 1;
        }
        if (start < text.Length) result.Add(text[start..]);
        return result;
    }

    private static readonly HashSet<string> Abbreviations = new(StringComparer.OrdinalIgnoreCase)
    {
        "fig", "figs", "eq", "eqs", "al", "e.g", "i.e", "etc", "vs", "dr", "prof", "no", "nos",
        "vol", "pp", "p", "ref", "refs", "sec", "tab", "approx", "ca", "cf", "resp", "ed", "eds", "st", "mr", "ms"
    };

    private static bool IsAbbreviation(string text, int sentenceStart, int dotIndex)
    {
        int i = dotIndex - 1;
        // 取句点前由字母与句点组成的词（如 Fig、e.g、i.e）
        int end = i;
        while (i >= sentenceStart && (char.IsLetter(text[i]) || text[i] == '.')) i--;
        if (end <= i) return false;
        string token = text[(i + 1)..(end + 1)];
        if (token.Length == 0) return false;
        if (token.Length == 1 && char.IsUpper(token[0])) return true; // 人名首字母，如 J. Smith
        return Abbreviations.Contains(token);
    }

    private static bool IsClosingOrRepeat(char c) =>
        c == '"' || c == '\'' || c == '”' || c == '’' || c == ')' || c == '）' || c == ']' || c == '】'
        || c == '」' || c == '』' || c == '。' || c == '！' || c == '？' || c == '!' || c == '?';

    private static bool IsOpening(char c) =>
        c == '"' || c == '\'' || c == '“' || c == '‘' || c == '(' || c == '（' || c == '[' || c == '【' || c == '「' || c == '『' || c == '《';

    internal static void AppendJoined(StringBuilder sb, string piece)
    {
        if (piece.Length == 0) return;
        if (sb.Length > 0)
        {
            char prev = sb[^1];
            char next = piece[0];
            // 中文之间不额外插入空格，英文之间补一个空格
            if (!LanguageDetector.IsCjk(prev) && !LanguageDetector.IsCjk(next) && !IsCjkPunctuation(prev) && !IsCjkPunctuation(next))
                sb.Append(' ');
        }
        sb.Append(piece);
    }

    private static bool IsCjkPunctuation(char c) =>
        c == '，' || c == '。' || c == '；' || c == '：' || c == '！' || c == '？' || c == '、' || c == '）' || c == '」' || c == '』' || c == '”';

    /// <summary>把超长句子在空格或常见停顿标点处切成不超过 maxChars 的片段。</summary>
    public static List<string> HardSplit(string? text, int maxChars)
    {
        var result = new List<string>();
        string s = text ?? "";
        int max = Math.Max(20, maxChars);
        int pos = 0;
        while (pos < s.Length)
        {
            int len = Math.Min(max, s.Length - pos);
            if (pos + len < s.Length)
            {
                int cut = -1;
                for (int i = pos + len; i > pos + max / 2; i--)
                {
                    char c = s[i - 1];
                    if (char.IsWhiteSpace(c) || c == ',' || c == '，' || c == ';' || c == '；' || c == '、' || c == ':' || c == '：')
                    {
                        cut = i;
                        break;
                    }
                }
                if (cut > pos) len = cut - pos;
            }
            string part = s.Substring(pos, len).Trim();
            if (part.Length > 0) result.Add(part);
            pos += len;
        }
        return result;
    }

    /// <summary>
    /// 把文本按换行 / 句子边界切分为若干块（每块不超过 maxChars），供翻译时逐块调用模型。
    /// 短文本（只占一行且不超长）返回单个块。
    /// </summary>
    public static List<string> SplitForTranslation(string? text, int maxChars = DefaultChunkChars)
    {
        var chunks = new List<string>();
        string normalized = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        if (normalized.Trim().Length == 0) return chunks;
        int max = Math.Max(200, maxChars);

        var current = new StringBuilder();
        void Flush()
        {
            string s = current.ToString().Trim();
            current.Clear();
            if (s.Length > 0) chunks.Add(s);
        }
        void AddUnit(string unit, string separator)
        {
            unit = unit.Trim();
            if (unit.Length == 0) return;
            if (current.Length > 0 && current.Length + separator.Length + unit.Length > max) Flush();
            if (current.Length > 0) current.Append(separator);
            current.Append(unit);
        }

        foreach (string rawLine in normalized.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0) continue;
            if (line.Length <= max)
            {
                AddUnit(line, "\n");
                continue;
            }
            if (current.Length > 0) Flush();
            foreach (string piece in PackLongLine(line, max)) chunks.Add(piece);
        }
        Flush();
        return chunks;
    }

    private static List<string> PackLongLine(string line, int max)
    {
        var result = new List<string>();
        var sb = new StringBuilder();
        void Flush()
        {
            string s = sb.ToString().Trim();
            sb.Clear();
            if (s.Length > 0) result.Add(s);
        }
        foreach (string sentence in SplitSentences(line))
        {
            string piece = sentence.Trim();
            if (piece.Length == 0) continue;
            var parts = piece.Length > max ? HardSplit(piece, max) : new List<string> { piece };
            foreach (string part in parts)
            {
                if (sb.Length > 0 && sb.Length + 1 + part.Length > max) Flush();
                AppendJoined(sb, part);
            }
        }
        Flush();
        return result;
    }
}
