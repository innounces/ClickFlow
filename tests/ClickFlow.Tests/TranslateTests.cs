using System.Text;
using ClickFlow.Core.Models;
using ClickFlow.Core.Rag;
using ClickFlow.Core.Search;
using ClickFlow.Core.Translate;
using ClickFlow.Core.Utilities;
using static ClickFlow.Tests.TestRunner;

namespace ClickFlow.Tests;

internal static partial class Program
{
    // ===================== 语言识别与方向 =====================

    private static void TestTranslateLanguage()
    {
        Assert.True(LanguageDetector.LooksLikeChinese("本文提出了一种基于注意力机制的模型。"), "中文句子应判为中文");
        Assert.True(LanguageDetector.LooksLikeChinese("本文提出了一种基于 Transformer 的模型，在 ImageNet 上达到 90% 准确率。"), "夹杂英文术语的中文仍判为中文");
        Assert.False(LanguageDetector.LooksLikeChinese("We propose a Transformer model for image classification."), "英文句子应判为英文");
        Assert.False(LanguageDetector.LooksLikeChinese("The proposed 注意力 mechanism is simple."), "英文中偶有中文仍判为英文");
        Assert.False(LanguageDetector.LooksLikeChinese(""), "空文本不是中文");
        Assert.False(LanguageDetector.LooksLikeChinese("   "), "空白不是中文");
        Assert.False(LanguageDetector.LooksLikeChinese(null), "null 不是中文");
        Assert.False(LanguageDetector.LooksLikeChinese("12345"), "纯数字不是中文");

        Assert.Equal(TranslateDirection.EnToZh, LanguageDetector.Resolve(TranslateDirection.Auto, "Deep learning."), "Auto + 英文 → 英译中");
        Assert.Equal(TranslateDirection.ZhToEn, LanguageDetector.Resolve(TranslateDirection.Auto, "深度学习改变了研究范式。"), "Auto + 中文 → 中译英");
        Assert.Equal(TranslateDirection.EnToZh, LanguageDetector.Resolve(TranslateDirection.Auto, ""), "Auto + 空文本默认英译中");
        Assert.Equal(TranslateDirection.EnToZh, LanguageDetector.Resolve(TranslateDirection.EnToZh, "中文内容也强制英译中"), "显式方向优先（英译中）");
        Assert.Equal(TranslateDirection.ZhToEn, LanguageDetector.Resolve(TranslateDirection.ZhToEn, "English text forced to English"), "显式方向优先（中译英）");
    }

    // ===================== 断句与分块 =====================

    private static void TestTranslateSplitter()
    {
        var enSentences = ReadingSplitter.SplitSentences(
            "Attention is all you need. The model uses self-attention [1] (Vaswani et al., 2017). Fig. 2 shows the architecture. Accuracy reaches 95.6% on the benchmark. Is it robust? Yes!");
        Assert.Equal(6, enSentences.Count, "英文断句数量: " + string.Join("|", enSentences));
        Assert.True(enSentences[1].Contains("(Vaswani et al., 2017)."), "引用标记与 et al. 不被切开: " + enSentences[1]);
        Assert.True(enSentences[2].Contains("Fig. 2 shows"), "Fig. 2 不被切开: " + enSentences[2]);
        Assert.True(enSentences[3].Contains("95.6%"), "小数不被切开: " + enSentences[3]);

        var initials = ReadingSplitter.SplitSentences("J. Smith proposed the method. It works well.");
        Assert.Equal(2, initials.Count, "人名首字母缩写不切句: " + string.Join("|", initials));
        Assert.True(initials[0].Contains("J. Smith"), "保留人名首字母");

        var zhSentences = ReadingSplitter.SplitSentences("本文提出一种新方法。实验表明该方法有效！是否可行？是的。");
        Assert.Equal(4, zhSentences.Count, "中文断句数量: " + string.Join("|", zhSentences));
        Assert.Equal("本文提出一种新方法。", zhSentences[0], "中文首句");
        Assert.Equal("是的。", zhSentences[3], "中文末句");

        var quoted = ReadingSplitter.SplitSentences("He said \"it works.\" Then we tested it.");
        Assert.Equal(2, quoted.Count, "引号内句号后接右引号与空格应断句: " + string.Join("|", quoted));
        Assert.True(quoted[0].EndsWith("\"") || quoted[0].EndsWith("\"."), "右引号归属前句: " + quoted[0]);

        // 超长无标点文本硬切（长文本分块时使用）
        string longRun = new string('甲', 500) + "。";
        var hard = ReadingSplitter.HardSplit(longRun, 120);
        Assert.True(hard.Count >= 4, "超长文本硬切为多段");
        Assert.True(hard.All(p => p.Length <= 120), "硬切后每段不超限");
        Assert.Equal(longRun, string.Concat(hard), "硬切不丢字");

        // 文本翻译分块：每块不超上限、内容不丢失、短文本单块
        var longText = new StringBuilder();
        for (int i = 1; i <= 4; i++)
        {
            longText.AppendLine();
            longText.AppendLine($"Paragraph {i}. " + string.Join(" ", Enumerable.Repeat("This sentence discusses the experimental results of the proposed approach.", 6)));
        }
        string source = longText.ToString().Trim();
        var chunks = ReadingSplitter.SplitForTranslation(source, 500);
        Assert.True(chunks.Count >= 2, $"长文本应切分为多块，实际 {chunks.Count}");
        Assert.True(chunks.All(c => c.Length <= 500), "每块长度不超过上限");
        Assert.Equal(StripSpaces(source), StripSpaces(string.Concat(chunks)), "分块不丢失内容");

        var single = ReadingSplitter.SplitForTranslation("  Hello world.\n\n  ", 500);
        Assert.Equal(1, single.Count, "短文本单块");
        Assert.Equal("Hello world.", single[0], "单块内容为去空白原文");
        Assert.Equal(0, ReadingSplitter.SplitForTranslation("   \n  ").Count, "空白文本无分块");

        // 极长单行分块
        string oneLine = string.Join(" ", Enumerable.Repeat("Long sentence without line breaks to verify chunk packing.", 40));
        var packed = ReadingSplitter.SplitForTranslation(oneLine, 400);
        Assert.True(packed.Count >= 3, "超长单行应分块");
        Assert.True(packed.All(c => c.Length <= 400), "超长单行每块受限");
        Assert.Equal(StripSpaces(oneLine), StripSpaces(string.Concat(packed)), "超长单行分块不丢内容");
    }

    private static string StripSpaces(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
            if (!char.IsWhiteSpace(c)) sb.Append(c);
        return sb.ToString();
    }

    // ===================== 提示词、输出清理与翻译服务 =====================

    private static void TestTranslateService()
    {
        string zhPrompt = TranslationService.BuildSystemPrompt(TranslateDirection.EnToZh, "机器学习");
        Assert.True(zhPrompt.Contains("简体中文") && zhPrompt.Contains("学术"), "英译中提示要求学术中文");
        Assert.True(zhPrompt.Contains("公式") && zhPrompt.Contains("[1]") && zhPrompt.Contains("Fig. 2"), "提示保留公式与引用标记");
        Assert.True(zhPrompt.Contains("机器学习"), "提示包含专业领域");
        Assert.True(zhPrompt.Contains("attention mechanism"), "提示要求术语括注原文");

        string enPrompt = TranslationService.BuildSystemPrompt(TranslateDirection.ZhToEn, "");
        Assert.True(enPrompt.Contains("学术英语"), "中译英提示要求学术英语");
        Assert.False(enPrompt.Contains("领域"), "未填领域时不附加领域约束");
        Assert.True(TranslationService.BuildSystemPrompt(TranslateDirection.ZhToEn, "  分子生物学  ").Contains("分子生物学"), "中译英提示包含领域");

        Assert.True(TranslationService.BuildUserPrompt("Hello world.", TranslateDirection.EnToZh).Contains("简体中文"), "英译中用户提示");
        Assert.True(TranslationService.BuildUserPrompt("你好。", TranslateDirection.ZhToEn).Contains("学术英语"), "中译英用户提示");

        // 单词 / 术语识别与术语提示词（划词翻译查单词、短语时自动切换）
        Assert.True(TranslationService.LooksLikeTerm("self-attention"), "连字符术语按术语处理");
        Assert.True(TranslationService.LooksLikeTerm("retrieval augmented generation"), "短术语短语按术语处理");
        Assert.True(TranslationService.LooksLikeTerm("  Attention  "), "单个英文单词按术语处理");
        Assert.True(TranslationService.LooksLikeTerm("注意力机制"), "中文术语按术语处理");
        Assert.True(TranslationService.LooksLikeTerm("检索增强生成"), "中文词组按术语处理");
        Assert.False(TranslationService.LooksLikeTerm("Attention is all you need."), "带句号的完整句子按段落处理");
        Assert.False(TranslationService.LooksLikeTerm("本文提出了一种新方法。"), "带句号的中文句子按段落处理");
        Assert.False(TranslationService.LooksLikeTerm("本文提出了一种基于注意力机制的端到端模型，并在多个数据集上验证了有效性，实验结果表明该方法显著优于基线方法"),
            "较长的中文段落按段落处理");
        Assert.False(TranslationService.LooksLikeTerm("This paper proposes a novel retrieval-augmented generation framework for scientific literature."), "英文长句按段落处理");
        Assert.False(TranslationService.LooksLikeTerm(""), "空文本不是术语");
        Assert.False(TranslationService.LooksLikeTerm("self-attention\nmechanism"), "含换行按段落处理");

        string termPromptZh = TranslationService.BuildSystemPrompt(TranslateDirection.EnToZh, "机器学习", termLookup: true);
        Assert.True(termPromptZh.Contains("术语") && termPromptZh.Contains("只输出译文") && termPromptZh.Contains("机器学习"), "英译中术语提示词");
        Assert.False(termPromptZh.Contains("Fig. 2"), "术语提示词不包含段落保留公式等长要求");
        string termPromptEn = TranslationService.BuildSystemPrompt(TranslateDirection.ZhToEn, "", termLookup: true);
        Assert.True(termPromptEn.Contains("术语") && termPromptEn.Contains("英文术语"), "中译英术语提示词");
        Assert.True(TranslationService.BuildUserPrompt("self-attention", TranslateDirection.EnToZh, termLookup: true).Contains("术语"), "术语用户提示（英译中）");
        Assert.True(TranslationService.BuildUserPrompt("注意力机制", TranslateDirection.ZhToEn, termLookup: true).Contains("术语"), "术语用户提示（中译英）");

        // 输出清理
        Assert.Equal("你好，世界。", TranslationService.PostProcess("  你好，世界。  "), "去除首尾空白");
        Assert.Equal("你好，世界。", TranslationService.PostProcess("```markdown\n你好，世界。\n```"), "去掉 Markdown 代码围栏");
        Assert.Equal("Hello world.", TranslationService.PostProcess("译文： Hello world."), "去掉译文前缀");
        Assert.Equal("Good morning.", TranslationService.PostProcess("\"Good morning.\""), "去掉整段包裹引号");
        Assert.Equal("注意力机制", TranslationService.PostProcess("「注意力机制」"), "去掉整段包裹书名号 / 引号");
        Assert.Equal("\"A\" and \"B\"", TranslationService.PostProcess("\"A\" and \"B\""), "内部含引号时不误删");
        Assert.Equal("", TranslationService.PostProcess("   "), "空白输出为空");
        Assert.Equal("", TranslationService.PostProcess(null), "null 输出为空");
        Assert.Equal("第一行\n第二行", TranslationService.PostProcess("译文:\r\n第一行\r\n第二行"), "保留换行结构");

        // 服务调用（假模型）：拼接消息、流式回调、清理结果
        var stub = new StubChatClient((settings, messages, onDelta, ct) =>
        {
            onDelta?.Invoke("```\n");
            onDelta?.Invoke("你好，世界。");
            onDelta?.Invoke("\n```");
            return Task.FromResult("```\n你好，世界。\n```");
        });
        var model = new RagSettings { ApiBaseUrl = "https://api.example.com/v1", ApiKey = "sk-test", ChatModel = "fake-chat" };
        var service = new TranslationService();
        var deltas = new List<string>();
        string result = service.TranslateAsync("Hello world.", TranslateDirection.Auto, model, "计算机科学", stub, deltas.Add, CancellationToken.None)
            .GetAwaiter().GetResult();
        Assert.Equal("你好，世界。", result, "清理后的最终译文");
        Assert.Equal("```\n你好，世界。\n```", string.Concat(deltas), "流式片段原样透传");
        Assert.Equal(1, stub.Calls.Count, "调用一次对话模型");
        var messages = stub.Calls[0];
        Assert.Equal(2, messages.Count, "系统 + 用户消息");
        Assert.Equal("system", messages[0].Role, "系统消息角色");
        Assert.Equal("user", messages[1].Role, "用户消息角色");
        Assert.True(messages[0].Content.Contains("简体中文") && messages[0].Content.Contains("计算机科学"), "Auto + 英文按英译中并带领域");
        Assert.True(messages[1].Content.Contains("Hello world."), "用户消息包含原文");
        Assert.Equal("fake-chat", model.ChatModel, "使用配置的模型");

        // Auto + 中文 → 中译英
        var stubZh = new StubChatClient((s, m, d, ct) => Task.FromResult("Deep learning."));
        string en = service.TranslateAsync("深度学习。", TranslateDirection.Auto, model, "", stubZh, null, CancellationToken.None).GetAwaiter().GetResult();
        Assert.Equal("Deep learning.", en, "中译英结果");
        Assert.True(stubZh.Calls[0][0].Content.Contains("学术英语"), "Auto + 中文按中译英");
        Assert.True(stubZh.Calls[0][1].Content.Contains("深度学习。"), "用户消息包含中文原文");

        // 服务对单词自动使用术语提示词、对完整句子使用段落提示词
        var termStub = new StubChatClient((s, m, d, ct) => Task.FromResult("自注意力"));
        string termResult = service.TranslateAsync("self-attention", TranslateDirection.Auto, model, "机器学习", termStub, null, CancellationToken.None)
            .GetAwaiter().GetResult();
        Assert.Equal("自注意力", termResult, "术语翻译结果");
        Assert.True(termStub.Calls[0][0].Content.Contains("学术术语翻译助手"), "单词使用术语系统提示词");
        Assert.True(termStub.Calls[0][0].Content.Contains("机器学习"), "术语提示词包含领域");
        Assert.True(termStub.Calls[0][1].Content.Contains("术语"), "单词使用术语用户提示词");

        var passageStub = new StubChatClient((s, m, d, ct) => Task.FromResult("注意力就是你所需要的一切。"));
        string passageResult = service.TranslateAsync("Attention is all you need.", TranslateDirection.Auto, model, "", passageStub, null, CancellationToken.None)
            .GetAwaiter().GetResult();
        Assert.Equal("注意力就是你所需要的一切。", passageResult, "段落翻译结果");
        Assert.True(passageStub.Calls[0][0].Content.Contains("学术文献翻译助手"), "完整句子使用段落系统提示词");
        Assert.True(passageStub.Calls[0][1].Content.Contains("英文文献内容"), "完整句子使用段落用户提示词");

        // 空输入不调用模型
        int callsBefore = stub.Calls.Count;
        Assert.Equal("", service.TranslateAsync("   ", TranslateDirection.Auto, model, "", stub, null, CancellationToken.None).GetAwaiter().GetResult(), "空文本返回空");
        Assert.Equal(callsBefore, stub.Calls.Count, "空文本不调用模型");

        // 未配置模型 → 明确的中文异常
        var noModel = new RagSettings();
        var ex = Assert.Throws<RagApiException>(
            () => service.TranslateAsync("Hello", TranslateDirection.Auto, noModel, "", stub, null, CancellationToken.None).GetAwaiter().GetResult(),
            "未配置模型应抛出异常");
        Assert.True(ex.Message.Contains("翻译模型"), "未配置模型错误提示: " + ex.Message);

        // 远端缺少 API Key 也不可用
        var remoteNoKey = new RagSettings { ApiBaseUrl = "https://api.example.com/v1", ChatModel = "fake-chat" };
        Assert.Throws<RagApiException>(
            () => service.TranslateAsync("Hello", TranslateDirection.Auto, remoteNoKey, "", stub, null, CancellationToken.None).GetAwaiter().GetResult(),
            "缺少 API Key 时抛出异常");

        // 取消向上传递
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(
            () => service.TranslateAsync("Hello", TranslateDirection.Auto, model, "", stub, null, cts.Token).GetAwaiter().GetResult(),
            "已取消的令牌抛出 OperationCanceledException");
    }

    // ===================== 译文缓存 =====================

    private static void TestTranslateCache()
    {
        string dir = Path.Combine(Path.GetTempPath(), "clickflow-translate-cache-" + Guid.NewGuid().ToString("N"));
        try
        {
            string key = TranslationCache.MakeKey("deepseek-chat", TranslateDirection.EnToZh, "机器学习", "Hello world.");
            Assert.Equal(32, key.Length, "缓存键长度");
            Assert.True(key.All(c => (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f')), "缓存键为小写十六进制");
            Assert.Equal(key, TranslationCache.MakeKey("deepseek-chat", TranslateDirection.EnToZh, " 机器学习 ", "Hello world."), "模型 / 领域首尾空白不影响缓存键");
            Assert.True(key != TranslationCache.MakeKey("other-model", TranslateDirection.EnToZh, "机器学习", "Hello world."), "模型不同缓存键不同");
            Assert.True(key != TranslationCache.MakeKey("deepseek-chat", TranslateDirection.ZhToEn, "机器学习", "Hello world."), "方向不同缓存键不同");
            Assert.True(key != TranslationCache.MakeKey("deepseek-chat", TranslateDirection.EnToZh, "生物学", "Hello world."), "领域不同缓存键不同");
            Assert.True(key != TranslationCache.MakeKey("deepseek-chat", TranslateDirection.EnToZh, "机器学习", "Hello world!"), "原文不同缓存键不同");

            var cache = new TranslationCache(dir);
            Assert.False(cache.TryGet(key, out string missing) && missing.Length > 0, "初始未命中");
            Assert.Equal("", missing, "未命中返回空串");

            cache.Set(key, "  你好，世界。  ");
            Assert.True(cache.TryGet(key, out string hit), "写入后命中");
            Assert.Equal("你好，世界。", hit, "缓存译文去除首尾空白");
            Assert.Equal(1, cache.CountOnDisk(), "磁盘条目数");

            // 新实例从磁盘恢复
            var reloaded = new TranslationCache(dir);
            Assert.True(reloaded.TryGet(key, out string fromDisk) && fromDisk == "你好，世界。", "重新加载后从磁盘命中");

            // 空译文不写入；非法键被忽略
            string emptyKey = TranslationCache.MakeKey("m", TranslateDirection.Auto, "", "empty");
            cache.Set(emptyKey, "   ");
            Assert.False(cache.TryGet(emptyKey, out _), "空译文不缓存");
            cache.Set("../escape", "坏键");
            Assert.False(cache.TryGet("../escape", out _), "非法键被拒绝");
            cache.Set(null, "坏键");
            Assert.Equal(1, reloaded.CountOnDisk(), "磁盘文件数不受非法键影响");

            // 损坏（空白）文件按未命中处理
            string file = Path.Combine(dir, key + ".txt");
            File.WriteAllText(file, "   ");
            var corrupted = new TranslationCache(dir);
            Assert.False(corrupted.TryGet(key, out _), "空白缓存文件视为未命中");

            // 清空
            corrupted.Set(key, "重建");
            Assert.Equal(1, corrupted.CountOnDisk(), "清空前有 1 条");
            corrupted.Clear();
            Assert.Equal(0, corrupted.CountOnDisk(), "清空后磁盘为空");
            Assert.False(corrupted.TryGet(key, out _), "清空后内存也不再命中");
            Assert.Equal(0, Directory.Exists(dir) ? Directory.GetFiles(dir).Length : 0, "清空后目录无文件");

            // 超出上限时清理最旧条目
            var limited = new TranslationCache(dir, maxEntries: 100);
            for (int i = 0; i < 106; i++)
                limited.Set(TranslationCache.MakeKey("m", TranslateDirection.EnToZh, "", "text-" + i), "译文-" + i);
            Assert.True(limited.CountOnDisk() <= 100, $"超出上限后应清理旧条目，实际 {limited.CountOnDisk()}");
            Assert.True(limited.TryGet(TranslationCache.MakeKey("m", TranslateDirection.EnToZh, "", "text-105"), out _), "最新条目保留");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // ===================== 译文库（可被全文搜索索引的 Markdown） =====================

    private static void TestTranslationLibrary()
    {
        string dir = Path.Combine(Path.GetTempPath(), "clickflow-translate-library-" + Guid.NewGuid().ToString("N"));
        try
        {
            var lib = new TranslationLibrary(dir);
            string source = "Attention is all you need.\nSecond line.";
            var doc = new TextTranslationDocument
            {
                Direction = TranslateDirection.EnToZh,
                Model = "mock-chat",
                UpdatedAt = new DateTime(2027, 1, 2, 20, 31, 0),
                SourceText = source,
                Translation = "注意力就是你所需要的一切。"
            };

            string path = lib.SaveText(doc);
            Assert.True(path.Length > 0 && File.Exists(path), "保存文本译文");
            Assert.True(path.StartsWith(Path.GetFullPath(dir), StringComparison.OrdinalIgnoreCase), "文件位于译文库目录");
            Assert.True(path.EndsWith(".md", StringComparison.OrdinalIgnoreCase), "译文为 Markdown 文件");
            Assert.True(Path.GetFileName(path).StartsWith("译文-文本-"), "文本译文文件名带前缀");
            Assert.Equal(1, Directory.GetFiles(dir, "*.md").Length, "首次保存生成一个文件");

            string md = File.ReadAllText(path);
            Assert.True(md.Contains("# 译文：Attention is all you need."), "标题取原文首行");
            Assert.True(md.Contains("翻译方向：英 → 中"), "包含翻译方向");
            Assert.True(md.Contains("翻译模型：mock-chat"), "包含翻译模型");
            Assert.True(md.Contains("2027-01-02 20:31:00"), "包含更新时间");
            Assert.True(md.Contains("**原文**") && md.Contains(source), "包含原文");
            Assert.True(md.Contains("**译文**") && md.Contains("注意力就是你所需要的一切。"), "包含译文");

            // 生成的 Markdown 能被全文提取使用（全文搜索与知识库问答的数据来源）
            var extracted = DocumentExtractor.Extract(path);
            Assert.Equal(SearchExtractStatus.Ok, extracted.Status, "生成的译文可被全文提取");
            Assert.True(extracted.Text.Contains("注意力就是你所需要的一切。"), "提取文本包含译文");
            Assert.True(extracted.Text.Contains("Attention is all you need."), "提取文本包含原文");

            // 相同原文与方向重复翻译覆盖同一文件，不产生重复
            string path2 = lib.SaveText(new TextTranslationDocument
            {
                Direction = TranslateDirection.EnToZh,
                Model = "other-model",
                SourceText = "  " + source + "  ",
                Translation = "更新后的译文。"
            });
            Assert.Equal(path, path2, "相同原文与方向映射到同一文件");
            string md2 = File.ReadAllText(path);
            Assert.True(md2.Contains("更新后的译文。") && !md2.Contains("注意力就是你所需要的一切。"), "覆盖为最新译文");
            Assert.True(md2.Contains("other-model"), "更新模型信息");
            Assert.Equal(1, Directory.GetFiles(dir, "*.md").Length, "文本译文更新不产生新文件");
            Assert.Equal(path, lib.GetTextPath("  " + source + "  ", TranslateDirection.EnToZh), "首尾空白不影响文本译文文件名");

            // 方向不同 / 原文不同 → 不同文件
            string zhPath = lib.SaveText(new TextTranslationDocument { Direction = TranslateDirection.ZhToEn, SourceText = source, Translation = "Updated." });
            Assert.True(zhPath.Length > 0 && zhPath != path, "方向不同生成不同文本译文文件");
            string otherText = lib.SaveText(new TextTranslationDocument { Direction = TranslateDirection.EnToZh, SourceText = "Another abstract.", Translation = "另一篇摘要。" });
            Assert.True(otherText.Length > 0 && otherText != path, "原文不同生成不同文本译文文件");

            // 空内容不保存
            Assert.Equal("", lib.SaveText(new TextTranslationDocument { Direction = TranslateDirection.Auto, SourceText = "Only source", Translation = "   " }), "空译文不保存");
            Assert.Equal("", lib.SaveText(new TextTranslationDocument { Direction = TranslateDirection.Auto, SourceText = "  ", Translation = "译文" }), "空原文不保存");
            Assert.Equal("", lib.SaveText(null), "null 文本译文不保存");

            // 清洗函数与方向描述
            Assert.Equal("未命名", TranslationLibrary.SafeFileName(null, 20), "空名回退");
            Assert.Equal("a-b-c", TranslationLibrary.SafeFileName("  a / b : c  ", 20), "非法字符折叠为连字符");
            Assert.Equal("abcdef", TranslationLibrary.SafeFileName("abcdefghij", 6), "超长截断");
            Assert.Equal("英 → 中", TranslationLibrary.DescribeDirection(TranslateDirection.EnToZh), "方向描述（英→中）");
            Assert.Equal("中 → 英", TranslationLibrary.DescribeDirection(TranslateDirection.ZhToEn), "方向描述（中→英）");
            Assert.True(TranslationLibrary.DescribeDirection(TranslateDirection.Auto).Contains("自动识别"), "方向描述（自动）");
            string dirty = lib.GetTextFileName("论文: 标题*?<>|\n第二行", TranslateDirection.ZhToEn);
            Assert.False(dirty.Contains(':') || dirty.Contains('*') || dirty.Contains('?') || dirty.Contains('<') || dirty.Contains('>') || dirty.Contains('|'), "文件名不含非法字符: " + dirty);
            Assert.True(dirty.Contains("论文") && dirty.StartsWith("译文-文本-") && dirty.EndsWith(".md"), "中文原文片段保留在文件名中: " + dirty);

            // 写入失败不抛出异常
            string blocker = Path.Combine(Path.GetTempPath(), "clickflow-lib-blocker-" + Guid.NewGuid().ToString("N"));
            File.WriteAllText(blocker, "x");
            try
            {
                var bad = new TranslationLibrary(blocker);
                Assert.Equal("", bad.SaveText(new TextTranslationDocument { SourceText = "Hello", Translation = "你好" }), "目录不可用时返回空串");
            }
            finally
            {
                try { File.Delete(blocker); } catch { }
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // ===================== 设置、路径与真实 HTTP 客户端 =====================

    private static void TestTranslateSettingsAndClient()
    {
        var defaults = new TranslateSettings();
        Assert.Equal(TranslateDirection.Auto, defaults.Direction, "默认方向自动识别");
        Assert.Equal("", defaults.Domain, "默认无领域");
        Assert.True(defaults.UseCache, "默认启用缓存");
        Assert.True(defaults.SaveToLibrary, "默认把译文保存到译文库并加入全文搜索");

        var normalized = new TranslateSettings { Direction = (TranslateDirection)99, Domain = "  " + new string('领', 90) + "  " };
        normalized.Normalize();
        Assert.Equal(TranslateDirection.Auto, normalized.Direction, "非法方向回退自动");
        Assert.Equal(TranslateSettings.MaxDomainChars, normalized.Domain.Length, "领域提示长度受限");
        Assert.Equal(new string('领', TranslateSettings.MaxDomainChars), normalized.Domain, "领域提示去除首尾空白并截断");

        string dir = Path.Combine(Path.GetTempPath(), "clickflow-translate-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "settings.json");
            var settings = new AppSettings
            {
                Rag = new RagSettings { ApiBaseUrl = "https://api.deepseek.com/v1", ApiKey = "sk-test", ChatModel = "deepseek-chat" },
                Translate = new TranslateSettings { Direction = TranslateDirection.EnToZh, Domain = " 计算机科学 ", UseCache = false, SaveToLibrary = false }
            };
            SettingsStore.Save(settings, path);
            string json = File.ReadAllText(path);
            Assert.True(json.Contains("EnToZh"), "方向以可读字符串保存: " + json);
            var loaded = SettingsStore.Load(path);
            Assert.Equal(TranslateDirection.EnToZh, loaded.Translate.Direction, "设置往返保留方向");
            Assert.Equal("计算机科学", loaded.Translate.Domain, "设置往返保留领域");
            Assert.False(loaded.Translate.UseCache, "设置往返保留缓存开关");
            Assert.False(loaded.Translate.SaveToLibrary, "设置往返保留译文库开关");
            Assert.Equal("deepseek-chat", loaded.Rag.ChatModel, "翻译复用知识库对话模型设置");

            var clone = settings.Clone();
            clone.Translate.Domain = "changed";
            clone.Translate.SaveToLibrary = true;
            Assert.Equal(" 计算机科学 ", settings.Translate.Domain, "克隆修改不影响原设置");
            Assert.False(settings.Translate.SaveToLibrary, "克隆修改译文库开关不影响原设置");

            File.WriteAllText(path, """{"MinimizeOnStart":true}""");
            var legacy = SettingsStore.Load(path);
            Assert.Equal(TranslateDirection.Auto, legacy.Translate.Direction, "旧版设置缺少 Translate 字段时使用默认方向");
            Assert.True(legacy.Translate.UseCache, "旧版设置默认启用缓存");
            Assert.True(legacy.Translate.SaveToLibrary, "旧版设置默认把译文加入全文搜索");

            File.WriteAllText(path, """{"Translate":{"Direction":"ZhToEn","Domain":" 机器学习 ","UseCache":false}}""");
            var parsed = SettingsStore.Load(path);
            Assert.Equal(TranslateDirection.ZhToEn, parsed.Translate.Direction, "加载字符串方向");
            Assert.Equal("机器学习", parsed.Translate.Domain, "加载时清洗领域");
            Assert.False(parsed.Translate.UseCache, "加载缓存开关");
            Assert.True(parsed.Translate.SaveToLibrary, "旧配置缺少 SaveToLibrary 时默认开启译文库");

            Assert.Equal(Path.Combine(Path.GetFullPath(dir), "ClickFlow", "translate-cache"),
                AppPaths.ResolveTranslateCacheDirectory(dir), "译文缓存目录解析");
            Assert.Equal(Path.Combine(Path.GetFullPath(dir), "ClickFlow", "translations"),
                AppPaths.ResolveTranslationLibraryDirectory(dir), "译文库目录解析");

            string? oldData = Environment.GetEnvironmentVariable("CLICKFLOW_DATA_DIR");
            try
            {
                Environment.SetEnvironmentVariable("CLICKFLOW_DATA_DIR", Path.Combine(dir, "data-root"));
                Assert.Equal(Path.Combine(Path.GetFullPath(dir), "data-root", "translate-cache"),
                    AppPaths.TranslateCacheDirectory, "数据目录覆盖译文缓存位置");
                Assert.Equal(Path.Combine(Path.GetFullPath(dir), "data-root", "translations"),
                    AppPaths.TranslationLibraryDirectory, "数据目录覆盖译文库位置");
            }
            finally
            {
                Environment.SetEnvironmentVariable("CLICKFLOW_DATA_DIR", oldData);
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        // 通过真实 OpenAI 兼容客户端调用本地模拟服务：流式翻译 + 请求内容校验
        using (var server = new MiniHttpServer(req => req.Path == "/v1/chat/completions"
                   ? (200, "text/event-stream",
                       "data: {\"choices\":[{\"delta\":{\"content\":\"注意力\"}}]}\n\n" +
                       "data: {\"choices\":[{\"delta\":{\"content\":\"机制\"}}]}\n\n" +
                       "data: {\"choices\":[{\"delta\":{\"content\":\"很重要。\"}}]}\n\n" +
                       "data: [DONE]\n\n")
                   : (404, "application/json", "{\"error\":{\"message\":\"not found\"}}")))
        {
            var model = new RagSettings { ApiBaseUrl = $"http://127.0.0.1:{server.Port}/v1", ChatModel = "mock-chat" };
            Assert.True(model.HasChatModel, "本机模拟服务无需 Key 可用");
            var client = new RagApiClient();
            var service = new TranslationService();
            var deltas = new List<string>();
            string text = service.TranslateAsync("Attention is important.", TranslateDirection.Auto, model, "机器学习", client, deltas.Add, CancellationToken.None)
                .GetAwaiter().GetResult();
            Assert.Equal("注意力机制很重要。", text, "流式翻译拼接结果");
            Assert.Equal(3, deltas.Count, "逐段流式回调");

            var req = server.Requests.Single();
            Assert.Equal("POST", req.Method, "请求方法");
            Assert.Equal("/v1/chat/completions", req.Path, "请求路径");
            using var body = System.Text.Json.JsonDocument.Parse(req.Body);
            var root = body.RootElement;
            Assert.Equal("mock-chat", root.GetProperty("model").GetString(), "请求模型");
            Assert.True(root.GetProperty("stream").GetBoolean(), "开启流式");
            var messages = root.GetProperty("messages");
            Assert.Equal(2, messages.GetArrayLength(), "消息数量");
            string system = messages[0].GetProperty("content").GetString() ?? "";
            string user = messages[1].GetProperty("content").GetString() ?? "";
            Assert.True(system.Contains("简体中文") && system.Contains("机器学习"), "系统提示包含翻译要求与领域");
            Assert.True(user.Contains("Attention is important."), "用户提示包含原文");
        }

        // 服务端错误映射为中文提示（复用 OpenAI 客户端错误处理）
        using (var server = new MiniHttpServer(_ => (401, "application/json", "{\"error\":{\"message\":\"invalid api key\"}}")))
        {
            var model = new RagSettings { ApiBaseUrl = $"http://127.0.0.1:{server.Port}/v1", ApiKey = "bad", ChatModel = "mock-chat" };
            var ex = Assert.Throws<RagApiException>(
                () => new TranslationService().TranslateAsync("Hello", TranslateDirection.Auto, model, "", new RagApiClient(), null, CancellationToken.None).GetAwaiter().GetResult(),
                "401 应抛出异常");
            Assert.True(ex.Message.Contains("API Key 无效"), "401 中文提示: " + ex.Message);
        }
    }
}
