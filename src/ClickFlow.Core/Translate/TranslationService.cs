using System.Text;
using ClickFlow.Core.Models;
using ClickFlow.Core.Rag;

namespace ClickFlow.Core.Translate;

/// <summary>
/// 学术文献翻译：组织系统提示词（术语、公式、引用编号与排版约束）并调用对话模型。
/// 模型服务复用 OpenAI 兼容的 <see cref="IRagChatClient"/> 与 <see cref="RagSettings"/>。
/// </summary>
public sealed class TranslationService
{
    /// <summary>
    /// 判断文本是否更像单个单词 / 术语 / 短词组（而不是句子或段落）：长度短、没有句末标点与换行。
    /// 用于自动切换为更简洁的术语查询提示词，适合划词翻译时查询单词与短语。
    /// </summary>
    public static bool LooksLikeTerm(string? text)
    {
        string t = (text ?? "").Trim();
        if (t.Length == 0 || t.Length > 40) return false;
        if (t.IndexOf('\n') >= 0 || t.IndexOf('\r') >= 0) return false;
        if (t.IndexOfAny(new[] { '.', '!', '?', '。', '！', '？', '；', ';' }) >= 0) return false;

        if (LanguageDetector.LooksLikeChinese(t))
        {
            int cjk = 0;
            foreach (char c in t) if (LanguageDetector.IsCjk(c)) cjk++;
            if (cjk == 0 || cjk > 10) return false;
            if (t.IndexOfAny(new[] { '，', ',', '：', ':', '、' }) >= 0) return false;
            return true;
        }

        int words = t.Split(new[] { ' ', '\t', '-', '/', '（', '）', '(', ')' }, StringSplitOptions.RemoveEmptyEntries).Length;
        return words is >= 1 and <= 4 && t.Length <= 36;
    }

    /// <summary>构建系统提示词：普通文本使用学术文献翻译提示；单词 / 术语使用简洁的术语翻译提示。</summary>
    public static string BuildSystemPrompt(TranslateDirection direction, string? domain, bool termLookup = false)
    {
        string field = (domain ?? "").Trim();
        if (termLookup) return BuildTermPrompt(direction, field);
        return BuildPassagePrompt(direction, field);
    }

    private static string BuildTermPrompt(TranslateDirection direction, string field)
    {
        var sb = new StringBuilder();
        if (direction != TranslateDirection.ZhToEn)
        {
            sb.Append("""
你是专业的学术术语翻译助手。用户会给出英文单词、短语或专业术语（通常来自科研文献），请给出准确、常用的简体中文译名。请严格遵守：
1. 只输出译文，不要解释、不要举例、不要添加任何说明或原文。
2. 优先给出该领域最通行的中文译名；常见多义词用「；」分隔最多 3 个义项，并可用「（领域）」简短标注使用场景，例如「注意力；关注（心理学）」。
3. 通用缩写（如 CNN、BERT）或没有通行译名的术语保留英文原文。
4. 不要输出引号、序号或 Markdown 格式。
""");
            if (field.Length > 0)
                sb.Append("\n5. 该术语来自「").Append(field).Append("」领域，请优先采用该领域的规范译名。");
        }
        else
        {
            sb.Append("""
你是专业的学术术语翻译助手。用户会给出中文词语、短语或专业术语（通常来自科研文献），请给出准确、常用的英文术语表达。请严格遵守：
1. 只输出译文，不要解释、不要举例、不要添加任何说明或原文。
2. 优先给出国际通用的英文术语；常见多义表达用「; 」分隔最多 3 个义项，并可用「(field)」简短标注使用场景。
3. 没有通行英文译名的中文特有概念可以音译或意译。
4. 不要输出引号、序号或 Markdown 格式。
""");
            if (field.Length > 0)
                sb.Append("\n5. 该术语来自「").Append(field).Append("」领域，请优先采用该领域的国际通用术语。");
        }
        return sb.ToString();
    }

    private static string BuildPassagePrompt(TranslateDirection direction, string field)
    {
        var sb = new StringBuilder();
        if (direction != TranslateDirection.ZhToEn)
        {
            sb.Append("""
你是专业的学术文献翻译助手，负责把英文科研文献准确翻译成简体中文。请严格遵守：
1. 忠实完整：逐句翻译原文，不增删、不概括、不解释，只输出译文。
2. 学术表达：使用规范、通顺的中文学术书面语，避免生硬直译与口语化表达。
3. 术语处理：专业术语采用该领域通行的中文译名，首次出现时在中文译名后括注英文原词，例如「注意力机制（attention mechanism）」；通用缩写（如 CNN、Transformer、BERT）以及没有通行译名的术语保留英文原文。
4. 保持原样：数学公式、变量与符号、数字与单位、图表编号（如 Fig. 2、Table 1、Eq. (3)）、参考文献引用标记（如 [1]、(Smith et al., 2020)）以及换行与分点结构一律保留，不翻译、不改写、不重新编号。
5. 只输出译文正文，不要添加标题、说明、注释或 Markdown 代码围栏。
""");
            if (field.Length > 0)
                sb.Append("\n6. 本文献属于「").Append(field).Append("」领域，请优先采用该领域的规范术语与惯用表达。");
        }
        else
        {
            sb.Append("""
你是专业的学术文献翻译助手，负责把中文科研内容准确翻译成学术英语，达到英文期刊可读的表达水平。请严格遵守：
1. 忠实完整：完整传达原文信息与逻辑关系，不增删、不概括、不解释，只输出译文。
2. 学术英语：使用自然、简洁、符合英文学术写作习惯的表达，避免中式英语与逐字硬译。
3. 术语处理：专业术语使用国际通用的英文标准表达；中文特有概念可音译或意译，必要时在括号内保留中文原词；缩写首次出现时给出全称。
4. 保持原样：数学公式、变量与符号、数字与单位、图表编号、参考文献引用标记（如 [1]、（张三，2024））以及换行与分点结构一律保留，不翻译、不改写、不重新编号。
5. 只输出译文正文，不要添加标题、说明、注释或 Markdown 代码围栏。
""");
            if (field.Length > 0)
                sb.Append("\n6. 本文属于「").Append(field).Append("」领域，请优先采用该领域的国际通用术语与表达习惯。");
        }
        return sb.ToString();
    }

    public static string BuildUserPrompt(string text, TranslateDirection direction, bool termLookup = false)
    {
        string body = (text ?? "").Trim();
        if (termLookup)
        {
            return direction == TranslateDirection.ZhToEn
                ? "请给出以下中文术语的英文表达：\n\n" + body
                : "请给出以下英文术语的中文译名：\n\n" + body;
        }
        return direction == TranslateDirection.ZhToEn
            ? "请将以下中文内容翻译为学术英语：\n\n" + body
            : "请将以下英文文献内容翻译为简体中文：\n\n" + body;
    }

    /// <summary>
    /// 清理模型输出的偶发包装：首尾空白、Markdown 代码围栏、「译文：」前缀、整段被成对引号包裹。
    /// 不改变译文正文内容与换行结构。
    /// </summary>
    public static string PostProcess(string? raw)
    {
        string text = (raw ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (text.Length == 0) return "";

        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            int firstLine = text.IndexOf('\n');
            int lastFence = text.LastIndexOf("```", StringComparison.Ordinal);
            if (firstLine > 0 && lastFence > firstLine) text = text[(firstLine + 1)..lastFence].Trim();
            else if (firstLine > 0) text = text[(firstLine + 1)..].Trim();
        }

        foreach (string prefix in new[] { "译文：", "译文:", "翻译：", "翻译:", "中文翻译：", "英文翻译：", "Translation:", "Translation：" })
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                text = text[prefix.Length..].TrimStart();
                break;
            }
        }

        return StripWrappingQuotes(text).Trim();
    }

    private static string StripWrappingQuotes(string text)
    {
        if (text.Length < 3) return text;
        (char Open, char Close)[] pairs = { ('"', '"'), ('“', '”'), ('「', '」'), ('『', '』'), ('《', '》') };
        foreach (var (open, close) in pairs)
        {
            if (text[0] != open || text[^1] != close) continue;
            string inner = text[1..^1];
            if (inner.IndexOf(close) < 0 && inner.IndexOf(open) < 0) return inner.Trim();
        }
        return text;
    }

    /// <summary>
    /// 翻译一段文本并返回清理后的译文。模型未配置时抛出带中文原因的 <see cref="RagApiException"/>；
    /// 用户取消时抛出 <see cref="OperationCanceledException"/>（调用方可保留已流出的片段）。
    /// </summary>
    public async Task<string> TranslateAsync(string? text, TranslateDirection direction, RagSettings model, string? domain,
        IRagChatClient chat, Action<string>? onDelta = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(chat);
        string source = (text ?? "").Trim();
        if (source.Length == 0) return "";
        ct.ThrowIfCancellationRequested();
        if (!model.HasChatModel)
            throw new RagApiException("尚未配置翻译模型，请先在「模型设置」中填写接口地址、API Key 与对话模型");

        var resolved = LanguageDetector.Resolve(direction, source);
        bool termLookup = LooksLikeTerm(source);
        var messages = new[]
        {
            new RagChatMessage("system", BuildSystemPrompt(resolved, domain, termLookup)),
            new RagChatMessage("user", BuildUserPrompt(source, resolved, termLookup))
        };
        string raw = await chat.CompleteAsync(model, messages, onDelta, ct).ConfigureAwait(false) ?? "";
        return PostProcess(raw);
    }
}
