using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using ClickFlow.Core.Models;
using ClickFlow.Core.Rag;
using ClickFlow.Core.Search;
using ClickFlow.Core.Utilities;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using S = DocumentFormat.OpenXml.Spreadsheet;
using W = DocumentFormat.OpenXml.Wordprocessing;
using static ClickFlow.Tests.TestRunner;

namespace ClickFlow.Tests;

internal static partial class Program
{
    // ===================== 文档位置区块 =====================

    private static void TestRagDocumentSections()
    {
        string dir = Path.Combine(Path.GetTempPath(), "clickflow-rag-sections-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            // 纯文本：逐行区块
            string txt = Path.Combine(dir, "笔记.txt");
            File.WriteAllText(txt, "第一行内容\n第二行内容\n第三行内容", new UTF8Encoding(false));
            var r = DocumentExtractor.Extract(txt);
            Assert.Equal("第一行内容 第二行内容 第三行内容", r.Text, "txt 正文");
            Assert.Equal(3, r.Sections.Count, "txt 区块数");
            Assert.Equal("第 2 行", r.Sections[1].Label, "txt 行号标签");
            Assert.Equal("第二行内容", Slice(r.Text, r.Sections[1]), "txt 区块切片");
            Assert.Equal("第 3 行", r.Sections[2].Label, "txt 第三行");
            Assert.Equal(DocumentSectionKind.Line, r.Sections[0].Kind, "txt 区块为逐行类型");

            // Markdown：按标题分节
            string md = Path.Combine(dir, "方案.md");
            File.WriteAllText(md, "# 项目背景\n这是背景介绍。\n## 研究方法\n采用问卷与访谈。", new UTF8Encoding(false));
            r = DocumentExtractor.Extract(md);
            Assert.Equal("项目背景 这是背景介绍。 研究方法 采用问卷与访谈。", r.Text, "md 正文");
            Assert.Equal(2, r.Sections.Count, "md 章节数");
            Assert.Equal("章节「项目背景」", r.Sections[0].Label, "md 第一章");
            Assert.Equal("章节「研究方法」", r.Sections[1].Label, "md 第二章");
            Assert.Equal(DocumentSectionKind.Block, r.Sections[0].Kind, "md 章节为结构区块类型");
            Assert.Equal("项目背景 这是背景介绍。", Slice(r.Text, r.Sections[0]), "md 第一章切片");
            Assert.Equal("研究方法 采用问卷与访谈。", Slice(r.Text, r.Sections[1]), "md 第二章切片");

            // docx：按标题样式分节
            string docx = Path.Combine(dir, "报告.docx");
            using (var doc = WordprocessingDocument.Create(docx, WordprocessingDocumentType.Document))
            {
                var main = doc.AddMainDocumentPart();
                main.Document = new W.Document(new W.Body(
                    new W.Paragraph(new W.ParagraphProperties(new W.ParagraphStyleId { Val = "Heading1" }), new W.Run(new W.Text("项目概述"))),
                    new W.Paragraph(new W.Run(new W.Text("本项目研究智能花盆。"))),
                    new W.Paragraph(new W.ParagraphProperties(new W.ParagraphStyleId { Val = "Heading2" }), new W.Run(new W.Text("预算"))),
                    new W.Paragraph(new W.Run(new W.Text("总预算为 5000 元。")))));
                main.Document.Save();
            }
            r = DocumentExtractor.Extract(docx);
            Assert.Equal("项目概述 本项目研究智能花盆。 预算 总预算为 5000 元。", r.Text, "docx 正文");
            Assert.Equal(2, r.Sections.Count, "docx 章节数: " + string.Join("|", r.Sections.Select(s => s.Label)));
            Assert.Equal("章节「项目概述」", r.Sections[0].Label, "docx 第一章");
            Assert.Equal("章节「预算」", r.Sections[1].Label, "docx 第二章");
            Assert.Equal("项目概述 本项目研究智能花盆。", Slice(r.Text, r.Sections[0]), "docx 第一章切片");
            Assert.Equal("预算 总预算为 5000 元。", Slice(r.Text, r.Sections[1]), "docx 第二章切片");

            // xlsx：按工作表分节
            string xlsx = Path.Combine(dir, "预算.xlsx");
            using (var doc = SpreadsheetDocument.Create(xlsx, SpreadsheetDocumentType.Workbook))
            {
                var wbPart = doc.AddWorkbookPart();
                wbPart.Workbook = new S.Workbook();
                var wsPart = wbPart.AddNewPart<WorksheetPart>();
                var sheetData = new S.SheetData();
                wsPart.Worksheet = new S.Worksheet(sheetData);
                var sstPart = wbPart.AddNewPart<SharedStringTablePart>();
                sstPart.SharedStringTable = new S.SharedStringTable(new S.SharedStringItem(new S.Text("季度预算表")));
                sstPart.SharedStringTable.Save();
                var sheets = wbPart.Workbook.AppendChild(new S.Sheets());
                sheets.Append(new S.Sheet { Id = wbPart.GetIdOfPart(wsPart), SheetId = 1U, Name = "预算" });
                var row = new S.Row();
                row.Append(new S.Cell { CellReference = "A1", DataType = S.CellValues.SharedString, CellValue = new S.CellValue("0") });
                row.Append(new S.Cell { CellReference = "B1", CellValue = new S.CellValue("2027") });
                sheetData.Append(row);
                wsPart.Worksheet.Save();
                wbPart.Workbook.Save();
            }
            r = DocumentExtractor.Extract(xlsx);
            Assert.Equal("季度预算表 2027", r.Text, "xlsx 正文");
            Assert.Equal(1, r.Sections.Count, "xlsx 区块数");
            Assert.Equal("工作表「预算」", r.Sections[0].Label, "xlsx 工作表名");
            Assert.Equal(r.Text, Slice(r.Text, r.Sections[0]), "xlsx 区块切片");

            // pptx：幻灯片页码
            string pptx = Path.Combine(dir, "路线图.pptx");
            CreateMinimalPptx(pptx, "产品路线图与发布计划");
            r = DocumentExtractor.Extract(pptx);
            Assert.True(r.Text.Contains("产品路线图与发布计划"), "pptx 正文");
            Assert.Equal(1, r.Sections.Count, "pptx 区块数");
            Assert.Equal("幻灯片 1", r.Sections[0].Label, "pptx 幻灯片标签");
            Assert.Equal(r.Text, Slice(r.Text, r.Sections[0]), "pptx 区块切片");

            // pdf：页码
            string pdf = Path.Combine(dir, "sample.pdf");
            CreateSamplePdf(pdf, "ClickFlow PDF full text sample 2027");
            r = DocumentExtractor.Extract(pdf);
            Assert.Equal(1, r.Sections.Count, "pdf 区块数");
            Assert.Equal("第 1 页", r.Sections[0].Label, "pdf 页码标签");
            Assert.Equal(r.Text, Slice(r.Text, r.Sections[0]), "pdf 区块切片");

            // 旧版 Office 委托：单区块无标签
            string legacy = Path.Combine(dir, "旧合同.doc");
            File.WriteAllText(legacy, "placeholder");
            r = DocumentExtractor.Extract(legacy, (p, e) => new LegacyExtractionResult(true, "旧版合同正文 甲方乙方", null));
            Assert.Equal(1, r.Sections.Count, "旧版文档单区块");
            Assert.Equal("", r.Sections[0].Label, "旧版文档无位置标签");
            Assert.Equal("旧版合同正文 甲方乙方", r.Text, "旧版文档正文");

            // 索引存储：位置文件与正文同步清理
            var store = new SearchIndexStore(Path.Combine(dir, "index"));
            var mdResult = DocumentExtractor.Extract(md);
            string contentFile = store.WriteContent(md, mdResult.Text);
            store.WriteSections(contentFile, mdResult.Sections);
            var loaded = store.ReadSections(contentFile);
            Assert.True(loaded != null && loaded.Count == 2, "位置文件写入并读回");
            Assert.Equal("章节「项目背景」", loaded![0].Label, "读回位置标签");
            Assert.Equal(mdResult.Sections[1].Start, loaded[1].Start, "读回位置偏移");

            string other = store.WriteContent(txt, "保留的正文");
            store.WriteSections(other, new List<DocumentSection> { new(0, 5, "第 1 行") });
            store.PruneContent(new[] { contentFile });
            Assert.True(store.ReadSections(other) == null && store.ReadContent(other) == null, "孤立文档的正文与位置文件被清理");
            Assert.True(store.ReadSections(contentFile) != null, "仍被引用的位置文件保留");
            store.DeleteContent(contentFile);
            Assert.True(store.ReadSections(contentFile) == null, "删除正文时一并删除位置文件");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static string Slice(string text, DocumentSection section) => text.Substring(section.Start, section.Length);

    // ===================== 文本切分 =====================

    private static void TestRagTextChunker()
    {
        var sb = new StringBuilder();
        for (int i = 1; i <= 40; i++)
            sb.Append($"第{i}句说明智能花盆的土壤湿度监测与自动浇水策略，并记录传感器数据。");
        string text = sb.ToString();
        int mid = text.Length / 2;

        // 无位置区块：整篇按句子切分，相邻片段有重叠、完整覆盖
        var chunks = TextChunker.ChunkText(@"C:\docs\长文档.txt", "长文档.txt", @"C:\docs", text);
        Assert.True(chunks.Count >= 3, $"长文档应切分为多个片段，实际 {chunks.Count}");
        Assert.Equal(0, chunks[0].Start, "首片段从正文开头开始");
        Assert.Equal(text.Length, chunks[^1].End, "末片段覆盖到正文结尾");

        for (int i = 0; i < chunks.Count; i++)
        {
            var c = chunks[i];
            Assert.Equal(i, c.Index, "片段序号连续");
            Assert.True(c.End - c.Start <= TextChunker.MaxChars, $"片段长度 {c.End - c.Start} 超过上限");
            Assert.Equal(text[c.Start..c.End], c.Text, "片段正文与偏移一致");
            Assert.Equal("", c.Location, "无位置信息时标签为空");
            Assert.Equal(16, c.ContentHash.Length, "内容指纹长度");
            Assert.True(c.End > c.Start, "片段非空");
            if (i > 0)
            {
                var prev = chunks[i - 1];
                Assert.True(c.Start > prev.Start, "片段起点应递增");
                Assert.True(c.Start < prev.End, "相邻片段应有重叠上下文");
                Assert.True(c.Start <= prev.End, "片段之间不应遗漏正文");
            }
        }

        var again = TextChunker.ChunkText(@"C:\docs\长文档.txt", "长文档.txt", @"C:\docs", text);
        Assert.Equal(string.Join(",", chunks.Select(c => c.ContentHash)), string.Join(",", again.Select(c => c.ContentHash)), "相同输入切分结果稳定");

        var changed = TextChunker.ChunkText(@"C:\docs\长文档.txt", "长文档.txt", @"C:\docs", text.Replace("第1句", "第零句改写"));
        Assert.True(changed[0].ContentHash != chunks[0].ContentHash, "内容变化后指纹变化");

        // 结构化区块（页）：片段不跨页，出处就是所在页
        var pages = new List<DocumentSection>
        {
            new(0, mid, "第 1 页"),
            new(mid, text.Length - mid, "第 2 页")
        };
        var paged = TextChunker.ChunkText(@"C:\docs\长文档.txt", "长文档.txt", @"C:\docs", text, pages);
        Assert.True(paged.Count >= 4, $"按页切分应至少 4 个片段，实际 {paged.Count}");
        Assert.True(paged.Select(c => c.Index).SequenceEqual(Enumerable.Range(0, paged.Count)), "按区块切分后序号仍连续");
        foreach (var c in paged)
        {
            Assert.Equal(text[c.Start..c.End], c.Text, "分页片段正文与偏移一致");
            Assert.True(c.End - c.Start <= TextChunker.MaxChars, "分页片段长度受限");
            if (c.Location == "第 1 页")
                Assert.True(c.Start >= 0 && c.End <= mid, "第一页的片段不跨到第二页");
            else
            {
                Assert.Equal("第 2 页", c.Location, "分页片段出处位置");
                Assert.True(c.Start >= mid && c.End <= text.Length, "第二页的片段不跨回第一页");
            }
        }
        var page1 = paged.Where(c => c.Location == "第 1 页").ToList();
        var page2 = paged.Where(c => c.Location == "第 2 页").ToList();
        Assert.Equal(0, page1[0].Start, "第一页从页首开始");
        Assert.Equal(mid, page1[^1].End, "第一页覆盖到页尾");
        Assert.Equal(mid, page2[0].Start, "第二页从页首开始");
        Assert.Equal(text.Length, page2[^1].End, "第二页覆盖到页尾");
        Assert.True(page1.Count >= 2 && page1[1].Start < page1[0].End, "同一页内相邻片段保留重叠");
        Assert.True(page2.Count >= 2 && page2[1].Start < page2[0].End, "第二页内同样保留重叠");

        // 逐行区块（Line）：不强制在行边界切分，出处取重叠最多的行
        var lineSections = new List<DocumentSection>
        {
            new(0, mid, "第 1 行", DocumentSectionKind.Line),
            new(mid, text.Length - mid, "第 2 行", DocumentSectionKind.Line)
        };
        var lineChunks = TextChunker.ChunkText(@"C:\docs\长文档.txt", "长文档.txt", @"C:\docs", text, lineSections);
        Assert.Equal(string.Join(",", chunks.Select(c => c.ContentHash)), string.Join(",", lineChunks.Select(c => c.ContentHash)), "逐行区块不改变整篇切分结果");
        Assert.True(lineChunks.Any(c => c.Location == "第 1 行") && lineChunks.Any(c => c.Location == "第 2 行"), "逐行区块按主要重叠行定位");

        // 只有标题、没有正文的章节不生成片段（避免出处里出现只有标题的空片段）
        const string headingOnlyText = "项目验收标准 验收指标 土壤湿度监测误差不超过 3%。";
        var headingOnlySections = new List<DocumentSection>
        {
            new(0, "项目验收标准".Length, "章节「项目验收标准」"),
            new("项目验收标准 ".Length, headingOnlyText.Length - "项目验收标准 ".Length, "章节「验收指标」")
        };
        var infoChunks = TextChunker.ChunkText(@"C:\docs\标准.md", "标准.md", @"C:\docs", headingOnlyText, headingOnlySections);
        Assert.Equal(1, infoChunks.Count, "仅标题章节被跳过，只保留有正文的章节");
        Assert.Equal("章节「验收指标」", infoChunks[0].Location, "保留章节的出处");
        Assert.True(infoChunks[0].Text.StartsWith("验收指标 土壤湿度监测误差"), "保留章节的正文");

        // 单个长章节：章节内部仍分片，片段共享章节出处
        var oneSection = new List<DocumentSection> { new(0, text.Length, "章节「说明」") };
        var sectionChunks = TextChunker.ChunkText(@"C:\docs\长文档.txt", "长文档.txt", @"C:\docs", text, oneSection);
        Assert.True(sectionChunks.Count >= 3 && sectionChunks.All(c => c.Location == "章节「说明」"), "长章节内部切分并共享章节出处");
        Assert.Equal(0, sectionChunks[0].Start, "长章节首片段从章节开头开始");
        Assert.Equal(text.Length, sectionChunks[^1].End, "长章节末片段覆盖到章节结尾");
        Assert.True(sectionChunks[1].Start < sectionChunks[0].End, "长章节内相邻片段保留重叠");

        // 短文档：单片段
        var tiny = TextChunker.ChunkText(@"C:\a.txt", "a.txt", @"C:\", "短文本。");
        Assert.Equal(1, tiny.Count, "短文本单片段");
        Assert.Equal("短文本。", tiny[0].Text, "短文本内容");
        Assert.Equal("", tiny[0].Location, "无位置信息时标签为空");

        // 无标点长句：硬切且长度受限
        string longSentence = new string('甲', 1000) + "。";
        var hard = TextChunker.ChunkText(@"C:\b.txt", "b.txt", @"C:\", longSentence);
        Assert.True(hard.Count >= 3, "超长句应硬切为多段");
        Assert.Equal(longSentence, string.Concat(hard.Select(c => c.Text)), "硬切后正文不丢失");
        Assert.True(hard.All(c => c.Text.Length <= TextChunker.MaxChars), "硬切片段长度受限");

        // 英文句子边界
        const string en = "First sentence here. Second sentence follows! Third question?";
        var enChunks = TextChunker.ChunkText(@"C:\c.txt", "c.txt", @"C:\", en);
        Assert.Equal(1, enChunks.Count, "短英文单片段");
        Assert.Equal(en, enChunks[0].Text, "英文片段内容");

        // 逗号处优先断开超长句
        string commas = string.Join("，", Enumerable.Repeat(new string('乙', 60), 12)) + "。";
        var commaChunks = TextChunker.ChunkText(@"C:\d.txt", "d.txt", @"C:\", commas);
        Assert.True(commaChunks.Count >= 2, "超长逗号句应切开");
        Assert.True(commaChunks.All(c => c.Text.EndsWith('，') || c.Text.EndsWith('。')), "尽量在标点后断开");
        Assert.Equal(0, TextChunker.ChunkText(@"C:\e.txt", "e.txt", @"C:\", "   ").Count, "空白文本无片段");
    }

    // ===================== BM25 检索 =====================

    private static void TestRagBm25Index()
    {
        var docs = new List<IndexedDocument>
        {
            MakeDoc(@"C:\docs\智能花盆说明书.txt", "智能花盆使用说明：当土壤湿度低于阈值 30% 时，控制器启动自动浇水泵，每次浇水 200 毫升。"),
            MakeDoc(@"C:\docs\开题报告.md", "本课题研究基于 ESP32 与 MQTT 的智能花盆监测系统，通过土壤湿度传感器采集数据并上传云端，用户可在手机上查看。"),
            MakeDoc(@"C:\docs\预算表.txt", "硬件预算：ESP32 开发板 2 块，土壤湿度传感器 5 个，合计 500 元。")
        };
        var snapshot = new SearchSnapshot(docs, 0, 0);
        var sectionMap = new Dictionary<string, IReadOnlyList<DocumentSection>>
        {
            [docs[0].Entry.Path] = new List<DocumentSection> { new(0, docs[0].Text.Length, "第 2 页") }
        };
        var index = RagIndex.Build(snapshot, d => sectionMap.TryGetValue(d.Entry.Path, out var s) ? s : null);
        Assert.Equal(3, index.DocumentCount, "文档数");
        Assert.True(index.ChunkCount >= 3, "片段数");
        Assert.True(index.TotalChars > 100, "总字数");
        Assert.False(index.IsEmpty, "非空索引");

        var hit = index.SearchKeyword("自动浇水 泵", 5);
        Assert.True(hit.Count > 0, "关键词命中");
        Assert.Equal("智能花盆说明书.txt", hit[0].Chunk.DocName, "自动浇水最相关");
        Assert.Equal("第 2 页", hit[0].Chunk.Location, "命中片段带出处位置");
        Assert.Equal(RagMatchKind.Keyword, hit[0].MatchKind, "关键词匹配类型");
        Assert.Equal(0, hit[0].KeywordRank, "关键词名次");
        Assert.True(hit[0].Score > 0, "BM25 得分");

        hit = index.SearchKeyword("ESP32 预算", 5);
        Assert.Equal("预算表.txt", hit[0].Chunk.DocName, "ESP32 与预算同时命中的文档排第一");

        hit = index.SearchKeyword("mqtt", 5);
        Assert.Equal(1, hit.Count, "英文大小写不敏感");
        Assert.Equal("开题报告.md", hit[0].Chunk.DocName, "英文关键词命中");

        hit = index.SearchKeyword("泵", 5);
        Assert.True(hit.Count >= 1 && hit[0].Chunk.DocName == "智能花盆说明书.txt", "单字查询退化为子串扫描");

        hit = index.SearchKeyword("智能花盆的土壤湿度阈值是多少？", 5);
        Assert.True(hit.Count > 0, "自然语言问句可命中");
        Assert.Equal("智能花盆说明书.txt", hit[0].Chunk.DocName, "含阈值描述的文档排第一");
        Assert.True(hit.Any(h => h.Chunk.DocName == "预算表.txt"), "同主题的弱相关文档也被召回");

        Assert.Equal(0, index.SearchKeyword("量子比特退相干", 5).Count, "无关问题无命中");
        Assert.Equal(0, index.SearchKeyword("   ", 5).Count, "空查询无命中");
        Assert.Equal(1, index.SearchKeyword("智能花盆", 1).Count, "limit 生效");
        var limited = index.SearchKeyword("土壤湿度", 2);
        Assert.Equal(2, limited.Count, "topK 截断");
        Assert.Equal(2, limited.Select(h => h.Chunk.Id).Distinct().Count(), "结果片段不重复");

        // 位置信息提供者异常时仍可建立索引，只是缺少出处标签
        var noSections = RagIndex.Build(snapshot, _ => throw new InvalidOperationException("boom"));
        Assert.True(noSections.ChunkCount >= 3, "位置信息异常不影响索引");
        Assert.Equal("", noSections.SearchKeyword("自动浇水", 1)[0].Chunk.Location, "无位置标签");

        Assert.True(RagIndex.Build(null).IsEmpty, "空快照构建空索引");
        Assert.Equal(0, RagIndex.Empty.SearchKeyword("任意", 3).Count, "空索引无命中");
        Assert.True(RagIndex.Build(new SearchSnapshot(new List<IndexedDocument> { MakeDoc(@"C:\x.txt", "") }, 0, 0)).IsEmpty, "空文档不产生片段");
    }

    // ===================== 向量缓存、融合与回退 =====================

    private static void TestRagVectorAndFusion()
    {
        string dir = Path.Combine(Path.GetTempPath(), "clickflow-rag-vector-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var docA = MakeDoc(@"C:\docs\浇水说明.txt", "本设备通过水泵给花盆补水，保持基质湿润。");
            var docB = MakeDoc(@"C:\docs\差旅制度.txt", "员工出差住宿报销标准为每晚 500 元，超标部分自理。");
            var index = RagIndex.Build(new SearchSnapshot(new[] { docA, docB }, 0, 0));
            Assert.True(index.ChunkCount >= 2, "两篇文档至少两个片段");

            var vectorIndex = new RagVectorIndex(dir, "http://127.0.0.1:11434/v1", "mock-embed");
            vectorIndex.SetChunks(index.Chunks);
            Assert.Equal(index.ChunkCount, vectorIndex.TotalChunks, "片段总数");
            Assert.Equal(index.ChunkCount, vectorIndex.MissingChunks, "初始全部待向量化");
            Assert.Equal(0, vectorIndex.VectorizedChunks, "初始无向量");

            var progress = new List<RagBuildProgress>();
            int embedCalls = 0;
            var built = vectorIndex.BuildMissingAsync(
                (inputs, ct) =>
                {
                    embedCalls++;
                    return Task.FromResult(inputs.Select(EmbedTextForTest).ToArray());
                },
                new SyncProgress<RagBuildProgress>(progress.Add),
                batchSize: 1).GetAwaiter().GetResult();
            Assert.Equal(index.ChunkCount, built, "向量化片段数");
            Assert.Equal(index.ChunkCount, embedCalls, "按批调用向量接口");
            Assert.Equal(index.ChunkCount, vectorIndex.VectorizedChunks, "全部已向量化");
            Assert.Equal(0, vectorIndex.MissingChunks, "无缺失片段");
            Assert.Equal(3, vectorIndex.Dimension, "向量维度");
            Assert.True(progress.Count >= 2 && progress[^1].Done == index.ChunkCount && progress[^1].Total == index.ChunkCount, "进度汇报完整");
            Assert.True(Directory.Exists(vectorIndex.StorageDirectory), "向量缓存目录存在");
            Assert.Equal(2, Directory.GetFiles(vectorIndex.StorageDirectory, "*.bin").Length, "每个文档一个向量缓存文件");

            // 二次构建：不需要再调用向量接口
            int secondCalls = 0;
            var second = vectorIndex.BuildMissingAsync((inputs, ct) => { secondCalls++; return Task.FromResult(inputs.Select(EmbedTextForTest).ToArray()); }).GetAwaiter().GetResult();
            Assert.Equal(0, second, "无缺失时不再向量化");
            Assert.Equal(0, secondCalls, "无缺失时不调用向量接口");

            // 重新加载缓存（地址末尾斜杠不影响目录），模型名不同则不混用
            var reloaded = new RagVectorIndex(dir, "http://127.0.0.1:11434/v1/", "mock-embed");
            reloaded.SetChunks(index.Chunks);
            Assert.Equal(index.ChunkCount, reloaded.VectorizedChunks, "从磁盘恢复全部向量");
            var otherModel = new RagVectorIndex(dir, "http://127.0.0.1:11434/v1", "other-model");
            otherModel.SetChunks(index.Chunks);
            Assert.Equal(0, otherModel.VectorizedChunks, "不同模型不共用向量缓存");

            var hits = vectorIndex.Search(new float[] { 1, 0, 0 }, 5);
            Assert.Equal(1, hits.Count, "语义检索过滤掉与问题无关的片段");
            Assert.Equal("浇水说明.txt", hits[0].Chunk.DocName, "语义最相近的片段排第一");
            Assert.InRange(hits[0].Similarity, 0.999, 1.001, "归一化余弦相似度");
            var otherHits = vectorIndex.Search(new float[] { 0, 1, 0 }, 5);
            Assert.Equal(1, otherHits.Count, "查询另一个方向只命中差旅文档");
            Assert.Equal("差旅制度.txt", otherHits[0].Chunk.DocName, "另一方向命中对应文档");
            Assert.Equal(0, vectorIndex.Search(new float[] { 0, 0, 1 }, 5).Count, "与所有片段都无关的查询返回空（不硬凑片段）");
            Assert.Equal(0, vectorIndex.Search(new float[] { 1, 0 }, 5).Count, "维度不一致返回空");
            Assert.Equal(0, vectorIndex.Search(null, 5).Count, "空查询向量返回空");
            Assert.Equal(0, vectorIndex.Search(new float[] { 1, 0, 0 }, 5, minSimilarity: 2.0f).Count, "低于阈值时返回空");

            // 混合检索：仅语义命中 / 关键词 + 语义融合
            var service = new RagService();
            service.SetIndex(index, vectorIndex);

            var semanticOnly = service.Retrieve("怎样给盆栽灌溉", new float[] { 1, 0, 0 }, 3);
            Assert.Equal("语义检索", semanticOnly.Mode, "关键词无命中时仅语义检索");
            Assert.Equal("浇水说明.txt", semanticOnly.Items[0].Chunk.DocName, "语义检索找到浇水说明");
            Assert.Equal(RagMatchKind.Semantic, semanticOnly.Items[0].MatchKind, "语义匹配类型");

            var hybrid = service.Retrieve("花盆 报销", new float[] { 1, 0, 0 }, 3);
            Assert.Equal("混合检索（关键词 + 语义）", hybrid.Mode, "两路均有结果时融合");
            Assert.Equal("浇水说明.txt", hybrid.Items[0].Chunk.DocName, "关键词与语义共同支持的结果排第一");
            Assert.Equal(RagMatchKind.Hybrid, hybrid.Items[0].MatchKind, "融合匹配类型");
            Assert.True(hybrid.Items.Any(i => i.Chunk.DocName == "差旅制度.txt"), "关键词命中的另一篇也在结果中");

            var keywordOnly = service.Retrieve("报销标准", null, 3);
            Assert.Equal("关键词检索", keywordOnly.Mode, "无查询向量时仅关键词");
            Assert.Equal("差旅制度.txt", keywordOnly.Items[0].Chunk.DocName, "关键词检索结果");

            // 缓存文件损坏：按不存在处理，不抛异常
            foreach (string file in Directory.GetFiles(vectorIndex.StorageDirectory)) File.WriteAllText(file, "broken");
            var corrupted = new RagVectorIndex(dir, "http://127.0.0.1:11434/v1", "mock-embed");
            corrupted.SetChunks(index.Chunks);
            Assert.Equal(0, corrupted.VectorizedChunks, "损坏缓存被忽略");

            // 已有 2 维索引后，新增片段返回 3 维向量：应报维度不一致且不写入
            var dimensionIndex = new RagVectorIndex(dir, "http://127.0.0.1:11434/v1", "dim-test");
            dimensionIndex.SetChunks(index.Chunks);
            dimensionIndex.BuildMissingAsync((inputs, ct) => Task.FromResult(inputs.Select(_ => new float[] { 1, 0 }).ToArray()), batchSize: 4).GetAwaiter().GetResult();
            Assert.Equal(2, dimensionIndex.Dimension, "既有索引维度");
            var extendedChunks = index.Chunks.Concat(new[]
            {
                new RagChunk
                {
                    Id = "extra:0", Index = 0, DocPath = @"C:\docs\extra.txt", DocName = "extra.txt", Folder = @"C:\docs",
                    Text = "额外新增的片段内容", Start = 0, End = 9, Location = "", ContentHash = "extra-hash-1234"
                }
            }).ToList();
            dimensionIndex.SetChunks(extendedChunks);
            Assert.Equal(1, dimensionIndex.MissingChunks, "新增片段待向量化");
            bool threw = false;
            try
            {
                dimensionIndex.BuildMissingAsync((inputs, ct) => Task.FromResult(inputs.Select(_ => new float[] { 1, 0, 0 }).ToArray())).GetAwaiter().GetResult();
            }
            catch (RagApiException ex)
            {
                threw = ex.Message.Contains("维度");
            }
            Assert.True(threw, "维度不一致抛出明确错误");
            Assert.Equal(1, dimensionIndex.MissingChunks, "维度不一致的片段不写入内存索引");

            var emptyVector = new RagVectorIndex(dir, "http://127.0.0.1:11434/v1", "empty");
            emptyVector.SetChunks(Array.Empty<RagChunk>());
            Assert.Equal(0, emptyVector.BuildMissingAsync((inputs, ct) => Task.FromResult(inputs.Select(EmbedTextForTest).ToArray())).GetAwaiter().GetResult(), "空片段集无需构建");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static float[] EmbedTextForTest(string text)
    {
        if (text.Contains("水泵") || text.Contains("花盆") || text.Contains("补水") || text.Contains("盆栽")
            || text.Contains("灌溉") || text.Contains("浇水") || text.Contains("基质"))
            return new float[] { 1, 0, 0 };
        if (text.Contains("报销") || text.Contains("差旅") || text.Contains("出差"))
            return new float[] { 0, 1, 0 };
        return new float[] { 0, 0, 1 };
    }

    // ===================== 带引用的问答流程（假模型） =====================

    private static void TestRagAskWithCitations()
    {
        string vectorDir = Path.Combine(Path.GetTempPath(), "clickflow-rag-ask-" + Guid.NewGuid().ToString("N"));
        try
        {
            var doc1 = MakeDoc(@"C:\docs\智能花盆说明书.txt", "智能花盆使用说明：当土壤湿度低于阈值 30% 时，控制器启动自动浇水泵，每次浇水 200 毫升。");
            var doc2 = MakeDoc(@"C:\docs\差旅制度.txt", "员工出差住宿报销标准为每晚 500 元，超标部分自理。");
            var sections = new Dictionary<string, IReadOnlyList<DocumentSection>>
            {
                [doc1.Entry.Path] = new List<DocumentSection> { new(0, doc1.Text.Length, "第 2 页") },
                [doc2.Entry.Path] = new List<DocumentSection> { new(0, doc2.Text.Length, "章节「报销标准」") }
            };
            var index = RagIndex.Build(new SearchSnapshot(new[] { doc1, doc2 }, 0, 0), d => sections.GetValueOrDefault(d.Entry.Path));
            var service = new RagService();
            service.SetIndex(index, null);

            string fullAnswer = "根据资料，土壤湿度低于 30% 时自动浇水 [1]。另外 [9] 是编造的。";
            var chat = new StubChatClient((settings, messages, onDelta, ct) =>
            {
                onDelta?.Invoke("根据资料，");
                onDelta?.Invoke("土壤湿度低于 30% 时自动浇水 [1]。");
                onDelta?.Invoke("另外 [9] 是编造的。");
                return Task.FromResult(fullAnswer);
            });
            var embed = new StubEmbedClient(_ => throw new InvalidOperationException("未配置向量模型时不应调用"));
            var settings = new RagSettings { ApiBaseUrl = "https://api.example.com/v1", ApiKey = "sk-test", ChatModel = "fake-chat", TopK = 3 };

            var deltas = new List<string>();
            var result = service.AskAsync("智能花盆什么时候自动浇水？", settings, chat, embed, deltas.Add, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(RagAnswerKind.Answered, result.Kind, "已生成回答");
            Assert.Equal("fake-chat", result.Model, "使用的模型名");
            Assert.True(result.Error == null && result.Warning == null, "无错误/警告");
            Assert.Equal(fullAnswer, result.AnswerText, "回答正文");
            Assert.Equal(fullAnswer, string.Concat(deltas), "流式片段拼接等于完整回答");
            Assert.Equal(fullAnswer, string.Concat(result.Segments.Select(s => s.Text)), "引用片段拼回回答");

            var refs = result.Segments.Where(s => s.Citation != null).ToList();
            Assert.Equal(1, refs.Count, "只有一个有效引用编号");
            Assert.Equal(1, refs[0].Citation!.Value, "引用指向第 1 个出处");
            Assert.Equal("[1]", refs[0].Text, "引用片段文本");
            Assert.True(result.Segments.Any(s => s.Citation == null && s.Text.Contains("[9]")), "无效编号按普通文本保留");

            Assert.True(result.Sources.Count >= 1, "返回出处列表");
            Assert.Equal(1, result.Sources[0].Number, "出处编号从 1 开始");
            Assert.True(result.Sources[0].Cited, "出处被引用标记");
            Assert.Equal("智能花盆说明书.txt", result.Sources[0].DocName, "出处文件名");
            Assert.Equal("第 2 页", result.Sources[0].Location, "出处位置");
            Assert.Equal(@"C:\docs\智能花盆说明书.txt", result.Sources[0].DocPath, "出处完整路径");
            Assert.Equal("关键词检索", result.RetrievalMode, "检索模式");
            Assert.True(result.Sources.All(s => !ReferenceEquals(s.Chunk, null) && s.Number >= 1), "出处结构完整");

            Assert.Equal(1, chat.Calls.Count, "调用一次对话模型");
            var messages = chat.Calls[0];
            Assert.Equal(2, messages.Count, "系统消息 + 用户消息");
            Assert.Equal("system", messages[0].Role, "系统消息角色");
            Assert.True(messages[0].Content.Contains("只能依据") && messages[0].Content.Contains("[1]"), "系统提示要求仅依据资料并标注编号");
            Assert.Equal("user", messages[1].Role, "用户消息角色");
            Assert.True(messages[1].Content.Contains("[1] 来源：智能花盆说明书.txt（第 2 页）"), "提示包含带编号与位置的出处: " + messages[1].Content);
            Assert.True(messages[1].Content.Contains("【问题】") && messages[1].Content.Contains("智能花盆什么时候自动浇水？"), "提示包含问题");

            // 未配置模型 → 仅检索仍给出处，不调用模型
            var searchOnly = service.AskAsync("土壤湿度 自动浇水", new RagSettings(), chat, embed, null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(RagAnswerKind.SearchOnly, searchOnly.Kind, "未配置模型为仅检索");
            Assert.Equal(1, chat.Calls.Count, "未配置模型不调用对话模型");
            Assert.True(searchOnly.Sources.Count >= 1, "仅检索也返回出处");
            Assert.Equal("智能花盆说明书.txt", searchOnly.Sources[0].DocName, "仅检索首条出处");
            Assert.Equal("", searchOnly.AnswerText, "仅检索无回答正文");
            Assert.True(searchOnly.Error == null, "仅检索不是错误");

            // 无关问题 → 无结果
            var nothing = service.AskAsync("量子计算机超导量子比特的退相干时间", settings, chat, embed, null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(RagAnswerKind.NoResults, nothing.Kind, "无关问题无结果");
            Assert.Equal(0, nothing.Sources.Count, "无结果时没有出处");
            Assert.Equal(1, chat.Calls.Count, "无结果时不调用模型");

            // 模型调用失败 → 保留出处并给出错误原因
            var failingChat = new StubChatClient((s, m, d, ct) => throw new RagApiException("API Key 无效或没有访问权限（HTTP 401）", 401));
            var failed = service.AskAsync("土壤湿度低于多少会浇水？", settings, failingChat, embed, null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(RagAnswerKind.SearchOnly, failed.Kind, "模型失败降级为仅检索");
            Assert.True(failed.Error != null && failed.Error.Contains("401"), "错误原因透传");
            Assert.True(failed.Sources.Count >= 1 && failed.Sources[0].DocName == "智能花盆说明书.txt", "模型失败仍返回出处");

            // 配置了向量模型但向量接口失败 → 回退关键词检索并给出警告，仍正常回答
            var vectorIndex = new RagVectorIndex(vectorDir, "https://api.example.com/v1", "fake-embed");
            vectorIndex.SetChunks(index.Chunks);
            vectorIndex.BuildMissingAsync((inputs, ct) => Task.FromResult(inputs.Select(EmbedTextForTest).ToArray())).GetAwaiter().GetResult();
            var vectorService = new RagService();
            vectorService.SetIndex(index, vectorIndex);
            var vectorSettings = new RagSettings { ApiBaseUrl = "https://api.example.com/v1", ApiKey = "sk-test", ChatModel = "fake-chat", EmbeddingModel = "fake-embed", TopK = 3 };
            var fallbackEmbed = new StubEmbedClient(_ => throw new RagApiException("向量服务不可用（HTTP 503）", 503));
            var fallbackChat = new StubChatClient((s, m, d, ct) => { d?.Invoke("自动浇水 [1]"); return Task.FromResult("自动浇水 [1]"); });
            var fallback = vectorService.AskAsync("智能花盆什么时候自动浇水？", vectorSettings, fallbackChat, fallbackEmbed, null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(RagAnswerKind.Answered, fallback.Kind, "向量失败仍可回答");
            Assert.True(fallback.Warning != null && fallback.Warning.Contains("回退"), "带语义回退警告");
            Assert.Equal("关键词检索", fallback.RetrievalMode, "回退后为关键词检索");

            // 向量正常 → 混合检索
            var okEmbed = new StubEmbedClient(inputs => inputs.Select(_ => new float[] { 1, 0, 0 }).ToArray());
            var hybrid = vectorService.AskAsync("自动浇水 泵", vectorSettings, fallbackChat, okEmbed, null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal("混合检索（关键词 + 语义）", hybrid.RetrievalMode, "启用向量后为混合检索");
            Assert.Equal(RagAnswerKind.Answered, hybrid.Kind, "混合检索正常回答");

            // 取消：向上抛出取消异常，已流出的片段由界面保留
            using var cts = new CancellationTokenSource();
            var cancellingChat = new StubChatClient((s, m, d, ct) =>
            {
                d?.Invoke("部分回答");
                cts.Cancel();
                ct.ThrowIfCancellationRequested();
                return Task.FromResult("x");
            });
            bool cancelled = false;
            try
            {
                service.AskAsync("自动浇水", settings, cancellingChat, embed, null, cts.Token).GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            Assert.True(cancelled, "取消时抛出 OperationCanceledException");

            // 引用解析细节
            var (segs, cited) = CitationParser.Parse("甲[1][2]乙[3]丙", 2);
            Assert.Equal(2, cited.Count, "有效引用编号集合");
            Assert.False(cited.Contains(3), "越界编号不计入引用");
            Assert.Equal("甲[1][2]乙[3]丙", string.Concat(segs.Select(s => s.Text)), "无效编号保留原文");
            Assert.Equal(2, segs.Count(s => s.Citation != null), "两个有效引用片段");

            (segs, cited) = CitationParser.Parse("合并引用[1，2]与全角［2］", 2);
            Assert.Equal(2, cited.Count, "合并引用与全角括号");
            Assert.Equal(3, segs.Count(s => s.Citation != null), "合并引用拆成两个可点击编号");
            Assert.Equal(0, CitationParser.Parse("", 3).Segments.Count, "空回答无片段");
            Assert.Equal(0, CitationParser.Parse("没有引用", 3).Cited.Count, "无引用时集合为空");
            Assert.Equal("没有引用", string.Concat(CitationParser.Parse("没有引用", 3).Segments.Select(s => s.Text)), "纯文本回答原样返回");
            Assert.Equal(0, CitationParser.Parse("编号[1]", 0).Cited.Count, "无出处时任何编号均无效");
        }
        finally
        {
            try { Directory.Delete(vectorDir, true); } catch { }
        }
    }

    // ===================== 设置、地址与端点 =====================

    private static void TestRagSettingsAndEndpoints()
    {
        var empty = new RagSettings();
        Assert.Equal(6, empty.TopK, "默认引用片段数");
        Assert.False(empty.HasChatModel || empty.HasEmbeddingModel || empty.IsConfigured, "默认未配置");
        Assert.Equal(0, empty.Validate().Count, "全部留空为合法的仅检索模式");
        Assert.Equal(0, empty.Clone().Validate().Count, "克隆设置有效");

        Assert.Equal("https://api.deepseek.com", RagSettings.NormalizeBaseUrl("  https://api.deepseek.com/  "), "去掉末尾斜杠与空白");
        Assert.Equal("https://api.deepseek.com/v1", RagSettings.NormalizeBaseUrl("https://api.deepseek.com/v1/chat/completions"), "剥离 chat/completions 后缀");
        Assert.Equal("http://localhost:11434/v1", RagSettings.NormalizeBaseUrl("http://localhost:11434/v1/embeddings"), "剥离 embeddings 后缀");
        Assert.Equal("https://example.com/openai/v1", RagSettings.NormalizeBaseUrl("https://example.com/openai/v1?x=1#frag"), "保留自定义路径并去掉查询串");
        Assert.True(RagSettings.NormalizeBaseUrl("ftp://example.com") == null, "拒绝非 http/https");
        Assert.True(RagSettings.NormalizeBaseUrl("not a url") == null, "拒绝非法地址");
        Assert.True(RagSettings.NormalizeBaseUrl("") == null, "空地址为 null");
        Assert.Equal("https://api.deepseek.com/v1", RagSettings.NormalizeBaseUrl("https://api.deepseek.com/v1/"), "保留 /v1");

        Assert.True(RagSettings.IsLoopbackUrl("http://localhost:11434/v1"), "localhost 为回环");
        Assert.True(RagSettings.IsLoopbackUrl("http://127.0.0.1:8080/v1"), "127.0.0.1 为回环");
        Assert.True(RagSettings.IsLoopbackUrl("http://[::1]:11434/v1"), "IPv6 回环");
        Assert.False(RagSettings.IsLoopbackUrl("https://api.openai.com/v1"), "远程地址不是回环");

        var remoteNoKey = new RagSettings { ApiBaseUrl = "https://api.deepseek.com/v1", ChatModel = "deepseek-chat" };
        Assert.False(remoteNoKey.HasChatModel, "远程服务缺少 Key 时不可用");
        var remoteErrors = remoteNoKey.Validate();
        Assert.True(remoteErrors.Any(e => e.Contains("API Key")), "远程服务缺 Key 校验失败: " + string.Join("；", remoteErrors));

        var remote = new RagSettings { ApiBaseUrl = "https://api.deepseek.com/v1/", ApiKey = " sk-test ", ChatModel = " deepseek-chat ", EmbeddingModel = " text-embedding ", TopK = 8 };
        Assert.Equal(0, remote.Validate().Count, "远程配置合法");
        Assert.True(remote.HasChatModel && remote.HasEmbeddingModel && remote.IsConfigured, "远程配置可用");
        remote.TopK = 99;
        remote.Normalize();
        Assert.Equal("https://api.deepseek.com/v1", remote.ApiBaseUrl, "规范化地址");
        Assert.Equal("sk-test", remote.ApiKey, "规范化 Key");
        Assert.Equal("deepseek-chat", remote.ChatModel, "规范化对话模型");
        Assert.Equal(RagSettings.MaxTopK, remote.TopK, "TopK 上限截断");
        remote.TopK = 0;
        remote.Normalize();
        Assert.Equal(RagSettings.MinTopK, remote.TopK, "TopK 下限截断");

        var local = new RagSettings { ApiBaseUrl = "http://localhost:11434/v1", ChatModel = "qwen2.5:7b" };
        Assert.True(local.HasChatModel, "本机服务可无 Key");
        Assert.Equal(0, local.Validate().Count, "本机服务配置合法");
        Assert.False(local.HasEmbeddingModel, "未填向量模型则不启用语义检索");

        var modelWithoutBase = new RagSettings { ChatModel = "deepseek-chat" };
        Assert.True(modelWithoutBase.Validate().Any(e => e.Contains("API 地址")), "填了模型但缺地址应报错");
        var baseWithoutModel = new RagSettings { ApiBaseUrl = "https://api.example.com/v1", ApiKey = "k" };
        Assert.True(baseWithoutModel.Validate().Any(e => e.Contains("对话模型或向量模型")), "填了地址但缺模型应报错");
        var badUrl = new RagSettings { ApiBaseUrl = "://bad", ChatModel = "m" };
        Assert.True(badUrl.Validate().Any(e => e.Contains("格式不正确")), "非法地址应报错");
        var badTopK = new RagSettings { ApiBaseUrl = "http://localhost:11434/v1", ChatModel = "m", TopK = 0 };
        Assert.True(badTopK.Validate().Any(e => e.Contains("引用片段数")), "TopK 越界应报错");

        // 端点解析
        Assert.Equal("https://api.deepseek.com/v1/chat/completions", RagApiClient.BuildEndpoint("https://api.deepseek.com", "chat/completions").ToString(), "无路径地址自动补 /v1");
        Assert.Equal("https://api.deepseek.com/v1/embeddings", RagApiClient.BuildEndpoint("https://api.deepseek.com/v1/", "embeddings").ToString(), "带 /v1 的地址");
        Assert.Equal("https://example.com/openai/v1/chat/completions", RagApiClient.BuildEndpoint("https://example.com/openai/v1", "chat/completions").ToString(), "自定义路径保持不变");
        Assert.Equal("http://localhost:11434/v1/chat/completions", RagApiClient.BuildEndpoint("http://localhost:11434/v1/chat/completions", "chat/completions").ToString(), "粘贴完整端点也可用");
        Assert.Throws<RagApiException>(() => RagApiClient.BuildEndpoint("not-a-url", "chat/completions"), "非法地址无法构造端点");

        // 设置持久化与旧配置兼容
        string dir = Path.Combine(Path.GetTempPath(), "clickflow-rag-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "settings.json");
            var settings = new AppSettings();
            settings.Rag = new RagSettings { ApiBaseUrl = "https://api.deepseek.com/v1/", ApiKey = "sk-test", ChatModel = "deepseek-chat", EmbeddingModel = "bge-m3", TopK = 8 };
            SettingsStore.Save(settings, path);
            var loaded = SettingsStore.Load(path);
            Assert.Equal("https://api.deepseek.com/v1", loaded.Rag.ApiBaseUrl, "设置往返保留并规范化地址");
            Assert.Equal("sk-test", loaded.Rag.ApiKey, "设置往返保留 Key");
            Assert.Equal("deepseek-chat", loaded.Rag.ChatModel, "设置往返保留对话模型");
            Assert.Equal("bge-m3", loaded.Rag.EmbeddingModel, "设置往返保留向量模型");
            Assert.Equal(8, loaded.Rag.TopK, "设置往返保留 TopK");
            Assert.True(loaded.Rag.HasChatModel && loaded.Rag.HasEmbeddingModel, "加载后可用");

            var clone = settings.Clone();
            clone.Rag.ChatModel = "changed";
            Assert.Equal("deepseek-chat", settings.Rag.ChatModel, "克隆修改不影响原设置");

            File.WriteAllText(path, """{"MinimizeOnStart":true,"SearchFolders":[]}""");
            var legacy = SettingsStore.Load(path);
            Assert.Equal("", legacy.Rag.ApiBaseUrl, "旧版设置缺少 Rag 字段时使用默认值");
            Assert.Equal(RagSettings.DefaultTopK, legacy.Rag.TopK, "旧版设置默认 TopK");
            Assert.False(legacy.Rag.IsConfigured, "旧版设置默认未配置模型");

            File.WriteAllText(path, """{"Rag":{"ApiBaseUrl":"http://localhost:11434/v1","ChatModel":" qwen ","TopK":999}}""");
            var clamped = SettingsStore.Load(path);
            Assert.Equal("qwen", clamped.Rag.ChatModel, "加载时清洗模型名");
            Assert.Equal(RagSettings.MaxTopK, clamped.Rag.TopK, "加载时限制 TopK");

            // 数据目录解析与环境变量覆盖
            Assert.Equal(Path.Combine(Path.GetFullPath(dir), "ClickFlow", "rag-index"), AppPaths.ResolveRagDataDirectory(dir), "RAG 数据目录解析");
            string? oldData = Environment.GetEnvironmentVariable("CLICKFLOW_DATA_DIR");
            string? oldSettings = Environment.GetEnvironmentVariable("CLICKFLOW_SETTINGS_PATH");
            try
            {
                Environment.SetEnvironmentVariable("CLICKFLOW_DATA_DIR", Path.Combine(dir, "data-root"));
                Environment.SetEnvironmentVariable("CLICKFLOW_SETTINGS_PATH", Path.Combine(dir, "isolated.json"));
                Assert.Equal(Path.Combine(Path.GetFullPath(dir), "data-root", "search-index"), AppPaths.SearchIndexDirectory, "数据目录覆盖全文索引位置");
                Assert.Equal(Path.Combine(Path.GetFullPath(dir), "data-root", "rag-index"), AppPaths.RagDataDirectory, "数据目录覆盖 RAG 数据位置");
                Assert.Equal(Path.Combine(Path.GetFullPath(dir), "isolated.json"), SettingsStore.DefaultPath, "设置路径覆盖");
            }
            finally
            {
                Environment.SetEnvironmentVariable("CLICKFLOW_DATA_DIR", oldData);
                Environment.SetEnvironmentVariable("CLICKFLOW_SETTINGS_PATH", oldSettings);
            }
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // ===================== 本地模拟服务端上的 HTTP 客户端 =====================

    private static void TestRagApiClient()
    {
        var client = new RagApiClient();

        // 1. SSE 流式对话：逐段回调，忽略 reasoning_content，检查请求头与请求体
        using (var server = new MiniHttpServer(_ => (200, "text/event-stream",
                   "data: {\"choices\":[{\"delta\":{\"role\":\"assistant\"}}]}\n\n" +
                   "data: {\"choices\":[{\"delta\":{\"content\":\"根据资料，\"}}]}\n\n" +
                   "data: {\"choices\":[{\"delta\":{\"reasoning_content\":\"内部思考\"}}]}\n\n" +
                   "data: {\"choices\":[{\"delta\":{\"content\":\"自动浇水 [1]。\"}}]}\n\n" +
                   "data: [DONE]\n\n")))
        {
            var settings = new RagSettings { ApiBaseUrl = $"http://127.0.0.1:{server.Port}/v1", ApiKey = "sk-test", ChatModel = "mock-chat" };
            var deltas = new List<string>();
            string answer = client.CompleteAsync(settings, new[]
            {
                new RagChatMessage("system", "你是助手"),
                new RagChatMessage("user", "问题")
            }, deltas.Add, CancellationToken.None).GetAwaiter().GetResult();

            Assert.Equal("根据资料，自动浇水 [1]。", answer, "流式拼接完整回答");
            Assert.Equal(2, deltas.Count, "逐段回调两次（忽略推理内容）");
            Assert.Equal("根据资料，", deltas[0], "首段增量");
            Assert.Equal("自动浇水 [1]。", deltas[1], "次段增量");

            var req = server.Requests.Single();
            Assert.Equal("POST", req.Method, "请求方法");
            Assert.Equal("/v1/chat/completions", req.Path, "请求路径");
            Assert.Equal("Bearer sk-test", req.Headers["Authorization"], "Bearer 鉴权头");
            Assert.True(req.Headers["Accept"].Contains("text/event-stream"), "接受 SSE");
            using var body = JsonDocument.Parse(req.Body);
            Assert.Equal("mock-chat", body.RootElement.GetProperty("model").GetString(), "请求模型");
            Assert.True(body.RootElement.GetProperty("stream").GetBoolean(), "开启流式");
            Assert.Equal(2, body.RootElement.GetProperty("messages").GetArrayLength(), "消息数量");
            Assert.True(body.RootElement.TryGetProperty("temperature", out _), "普通模型带 temperature");
        }

        // 2. 非流式 JSON 回退 + 基础地址不带 /v1 时自动补全
        using (var server = new MiniHttpServer(req => req.Path == "/v1/chat/completions"
                   ? (200, "application/json", "{\"choices\":[{\"message\":{\"content\":\"完整回答 [1]\"}}]}")
                   : (404, "application/json", "{\"error\":{\"message\":\"not found\"}}")))
        {
            var settings = new RagSettings { ApiBaseUrl = $"http://127.0.0.1:{server.Port}", ChatModel = "mock-chat" };
            var deltas = new List<string>();
            string answer = client.CompleteAsync(settings, new[] { new RagChatMessage("user", "问题") }, deltas.Add, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal("完整回答 [1]", answer, "非流式完整回答");
            Assert.Equal(1, deltas.Count, "非流式一次性回调");
            Assert.Equal("/v1/chat/completions", server.Requests.Single().Path, "无路径地址补 /v1");
            Assert.False(server.Requests.Single().Headers.ContainsKey("Authorization"), "本机服务无 Key 时不带鉴权头");
        }

        // 3. 向量接口：按 index 还原顺序，校验输入与模型
        using (var server = new MiniHttpServer(req =>
               {
                   int count = 0;
                   try
                   {
                       using var doc = JsonDocument.Parse(req.Body);
                       count = doc.RootElement.GetProperty("input").GetArrayLength();
                   }
                   catch { /* 保持 0 */ }
                   // 故意倒序返回并带 index，验证按 index 还原
                   var items = Enumerable.Range(0, count).Reverse()
                       .Select(i => $"{{\"index\":{i},\"embedding\":[{i * 2 + 1},{i * 2 + 2}]}}");
                   return (200, "application/json", "{\"data\":[" + string.Join(",", items) + "]}");
               }))
        {
            var settings = new RagSettings { ApiBaseUrl = $"http://127.0.0.1:{server.Port}/v1", ApiKey = "sk-test", EmbeddingModel = "mock-embed" };
            var vectors = client.EmbedAsync(settings, new[] { "第一段", "第二段" }, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(2, vectors.Length, "向量数量");
            Assert.Equal(1f, vectors[0][0], "按 index 还原第 1 条");
            Assert.Equal(2f, vectors[0][1], "第 1 条第二维");
            Assert.Equal(3f, vectors[1][0], "按 index 还原第 2 条");
            Assert.Equal(4f, vectors[1][1], "第 2 条第二维");

            var req = server.Requests.Single();
            Assert.Equal("/v1/embeddings", req.Path, "向量端点路径");
            using var body = JsonDocument.Parse(req.Body);
            Assert.Equal("mock-embed", body.RootElement.GetProperty("model").GetString(), "向量模型");
            Assert.Equal(2, body.RootElement.GetProperty("input").GetArrayLength(), "批量输入");

            Assert.Equal(2, client.TestEmbeddingAsync(settings, CancellationToken.None).GetAwaiter().GetResult(), "测试向量连接返回维度");
            Assert.Equal(0, client.EmbedAsync(settings, Array.Empty<string>(), CancellationToken.None).GetAwaiter().GetResult().Length, "空输入不请求");
        }

        // 4. 错误映射：401 / 404 / 400
        using (var server = new MiniHttpServer(_ => (401, "application/json", "{\"error\":{\"message\":\"invalid api key\"}}")))
        {
            var settings = new RagSettings { ApiBaseUrl = $"http://127.0.0.1:{server.Port}/v1", ApiKey = "bad", ChatModel = "mock-chat" };
            var ex = Assert.Throws<RagApiException>(() => client.CompleteAsync(settings, new[] { new RagChatMessage("user", "hi") }, null, CancellationToken.None).GetAwaiter().GetResult(), "401 抛出异常");
            Assert.Equal(401, ex.StatusCode, "401 状态码");
            Assert.True(ex.Message.Contains("API Key 无效") && ex.Message.Contains("invalid api key"), "401 中文提示: " + ex.Message);
        }
        using (var server = new MiniHttpServer(_ => (404, "application/json", "{\"error\":{\"message\":\"model not found\"}}")))
        {
            var settings = new RagSettings { ApiBaseUrl = $"http://127.0.0.1:{server.Port}/v1", ApiKey = "k", EmbeddingModel = "no-such-model" };
            var ex = Assert.Throws<RagApiException>(() => client.EmbedAsync(settings, new[] { "文本" }, CancellationToken.None).GetAwaiter().GetResult(), "404 抛出异常");
            Assert.Equal(404, ex.StatusCode, "404 状态码");
            Assert.True(ex.Message.Contains("接口地址或模型不存在") && ex.Message.Contains("model not found"), "404 中文提示: " + ex.Message);
        }
        using (var server = new MiniHttpServer(_ => (400, "application/json", "{\"error\":{\"message\":\"temperature is not supported\"}}")))
        {
            var settings = new RagSettings { ApiBaseUrl = $"http://127.0.0.1:{server.Port}/v1", ApiKey = "k", ChatModel = "mock-chat" };
            var ex = Assert.Throws<RagApiException>(() => client.CompleteAsync(settings, new[] { new RagChatMessage("user", "hi") }, null, CancellationToken.None).GetAwaiter().GetResult(), "400 抛出异常");
            Assert.True(ex.Message.Contains("请求被模型服务拒绝") && ex.Message.Contains("temperature"), "400 透传服务端原因: " + ex.Message);
        }
        using (var server = new MiniHttpServer(_ => (500, "text/html", "<html>bad gateway</html>")))
        {
            var settings = new RagSettings { ApiBaseUrl = $"http://127.0.0.1:{server.Port}/v1", ApiKey = "k", ChatModel = "mock-chat" };
            var ex = Assert.Throws<RagApiException>(() => client.CompleteAsync(settings, new[] { new RagChatMessage("user", "hi") }, null, CancellationToken.None).GetAwaiter().GetResult(), "500 抛出异常");
            Assert.True(ex.Message.Contains("模型服务暂时不可用") && !ex.Message.Contains("<html>"), "5xx 提示且不展示 HTML: " + ex.Message);
        }

        // 5. 无法连接与非法地址提示
        int unusedPort;
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            unusedPort = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
        }
        var unreachable = new RagSettings { ApiBaseUrl = $"http://127.0.0.1:{unusedPort}/v1", ChatModel = "mock-chat" };
        var connectEx = Assert.Throws<RagApiException>(() => client.CompleteAsync(unreachable, new[] { new RagChatMessage("user", "hi") }, null, CancellationToken.None).GetAwaiter().GetResult(), "连接失败抛出异常");
        Assert.True(connectEx.Message.Contains("无法连接模型服务"), "无法连接提示: " + connectEx.Message);
        var badAddress = new RagSettings { ApiBaseUrl = "not-a-url", ChatModel = "mock-chat" };
        Assert.Throws<RagApiException>(() => client.CompleteAsync(badAddress, new[] { new RagChatMessage("user", "hi") }, null, CancellationToken.None).GetAwaiter().GetResult(), "非法地址抛出异常");

        // 6. 测试连接：Prompt 简短并返回模型输出
        using (var server = new MiniHttpServer(_ => (200, "application/json", "{\"choices\":[{\"message\":{\"content\":\"连接成功\"}}]}")))
        {
            var settings = new RagSettings { ApiBaseUrl = $"http://127.0.0.1:{server.Port}/v1", ChatModel = "mock-chat" };
            string reply = client.TestChatAsync(settings, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal("连接成功", reply, "测试对话返回内容");
        }

        // 7. 取消：流式读取过程中取消应抛出 OperationCanceledException
        using (var server = new MiniHttpServer(_ => (200, "text/event-stream", "data: {\"choices\":[{\"delta\":{\"content\":\"片段\"}}]}\n\n")))
        {
            var settings = new RagSettings { ApiBaseUrl = $"http://127.0.0.1:{server.Port}/v1", ChatModel = "mock-chat" };
            using var cts = new CancellationTokenSource();
            var ex = Assert.Throws<OperationCanceledException>(() =>
            {
                client.CompleteAsync(settings, new[] { new RagChatMessage("user", "hi") }, _ => cts.Cancel(), cts.Token).GetAwaiter().GetResult();
            }, "取消应抛出 OperationCanceledException");
            Assert.True(ex.CancellationToken.IsCancellationRequested || cts.IsCancellationRequested, "取消令牌已触发");
        }
    }

    // ===================== 从全文索引到问答的端到端（核心层） =====================

    private static void TestRagEndToEndFromIndex()
    {
        string root = Path.Combine(Path.GetTempPath(), "clickflow-rag-e2e-" + Guid.NewGuid().ToString("N"));
        string docsDir = Path.Combine(root, "docs");
        string indexDir = Path.Combine(root, "index");
        Directory.CreateDirectory(docsDir);
        try
        {
            string mdPath = Path.Combine(docsDir, "智能花盆方案.md");
            var md = new StringBuilder();
            md.AppendLine("# 智能花盆方案");
            md.AppendLine();
            for (int i = 0; i < 18; i++)
                md.AppendLine("系统通过土壤湿度传感器采集数据，当土壤湿度低于阈值 30% 时自动浇水，保持基质湿润。");
            md.AppendLine();
            md.AppendLine("## 预算");
            md.AppendLine();
            for (int i = 0; i < 18; i++)
                md.AppendLine("硬件预算合计 500 元，其中开发板与传感器各占一半，超出部分需要重新审批。");
            md.AppendLine();
            md.AppendLine("## 进度安排");
            md.AppendLine();
            for (int i = 0; i < 18; i++)
                md.AppendLine("第一阶段完成硬件打样，第二阶段完成手机端数据看板，第三阶段进行现场测试。");
            File.WriteAllText(mdPath, md.ToString(), new UTF8Encoding(false));

            string txtPath = Path.Combine(docsDir, "差旅制度.txt");
            File.WriteAllText(txtPath, "报销标准\n员工出差住宿报销标准为每晚 500 元，超标部分自理。", new UTF8Encoding(false));

            var folders = new List<string> { docsDir };
            var store = new SearchIndexStore(indexDir);
            var indexer = new SearchIndexer(store, () => folders);
            var snapshot = indexer.RefreshAsync(rebuild: true).GetAwaiter().GetResult();
            Assert.Equal(2, snapshot.Documents.Count, "全文索引文档数");

            var ragIndex = RagIndex.Build(snapshot, doc => store.ReadSections(doc.Entry.ContentFile));
            Assert.Equal(2, ragIndex.DocumentCount, "知识库文档数");
            Assert.True(ragIndex.ChunkCount >= 4, "长文档被切分为多个片段");

            var watering = ragIndex.Chunks.First(c => c.Text.Contains("自动浇水"));
            Assert.Equal("章节「智能花盆方案」", watering.Location, "浇水内容定位到章节");
            var budget = ragIndex.Chunks.First(c => c.Text.Contains("硬件预算合计"));
            Assert.Equal("章节「预算」", budget.Location, "预算内容定位到对应章节");
            var trip = ragIndex.Chunks.First(c => c.DocName == "差旅制度.txt");
            Assert.True(trip.Text.StartsWith("报销标准 员工"), "纯文本片段包含两行内容");
            Assert.Equal("第 2 行", trip.Location, "纯文本按主要重叠行定位（正文主体在第 2 行）");
            Assert.Equal(mdPath, watering.DocPath, "片段保留完整路径");

            var service = new RagService();
            service.SetIndex(ragIndex, null);
            var chat = new StubChatClient((s, m, d, ct) =>
            {
                d?.Invoke("当土壤湿度低于阈值 30% 时系统会自动浇水 [1]。");
                return Task.FromResult("当土壤湿度低于阈值 30% 时系统会自动浇水 [1]。");
            });
            var settings = new RagSettings { ApiBaseUrl = "https://api.example.com/v1", ApiKey = "k", ChatModel = "m", TopK = 4 };
            var result = service.AskAsync("智能花盆什么时候自动浇水？", settings, chat, new StubEmbedClient(_ => throw new Exception("不应调用")), null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(RagAnswerKind.Answered, result.Kind, "端到端回答");
            Assert.Equal("智能花盆方案.md", result.Sources[0].DocName, "出处文件");
            Assert.Equal("章节「智能花盆方案」", result.Sources[0].Location, "出处位置");
            Assert.True(result.Sources[0].Cited, "出处被引用");
            Assert.Equal(mdPath, result.Sources[0].DocPath, "出处路径");
            Assert.True(chat.Calls[0][1].Content.Contains("来源：智能花盆方案.md（章节「智能花盆方案」）"), "提示包含文件名与章节位置");

            // 预算问题命中预算章节
            var budgetResult = service.AskAsync("硬件预算合计多少钱？", settings,
                new StubChatClient((s, m, d, ct) => Task.FromResult("硬件预算合计 500 元 [1]。")),
                new StubEmbedClient(_ => throw new Exception("不应调用")), null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal(RagAnswerKind.Answered, budgetResult.Kind, "预算问题回答");
            Assert.True(budgetResult.Sources.Any(s => s.Location == "章节「预算」"), "预算问题出处定位到预算章节");

            // 纯文本行号出处
            var tripResult = service.AskAsync("出差住宿报销标准是多少？", settings,
                new StubChatClient((s, m, d, ct) => Task.FromResult("每晚 500 元 [1]。")),
                new StubEmbedClient(_ => throw new Exception("不应调用")), null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.Equal("差旅制度.txt", tripResult.Sources[0].DocName, "差旅问题出处文件");
            Assert.Equal("第 2 行", tripResult.Sources[0].Location, "差旅问题出处行号");

            // 文档修改后重建：内容变化、片段指纹变化、旧内容不再命中
            File.WriteAllText(txtPath, "报销标准\n员工出差住宿报销标准调整为每晚 800 元。", new UTF8Encoding(false));
            snapshot = indexer.RefreshAsync().GetAwaiter().GetResult();
            var ragIndex2 = RagIndex.Build(snapshot, doc => store.ReadSections(doc.Entry.ContentFile));
            var trip2 = ragIndex2.Chunks.First(c => c.DocName == "差旅制度.txt");
            Assert.True(trip2.Text.Contains("800 元") && !trip2.Text.Contains("500 元"), "增量刷新后片段内容更新");
            Assert.True(trip2.ContentHash != trip.ContentHash, "内容变化后片段指纹变化");
            var service2 = new RagService();
            service2.SetIndex(ragIndex2, null);
            var updated = service2.AskAsync("出差住宿报销标准是多少？", settings,
                new StubChatClient((s, m, d, ct) => Task.FromResult("每晚 800 元 [1]。")),
                new StubEmbedClient(_ => throw new Exception("不应调用")), null, CancellationToken.None).GetAwaiter().GetResult();
            Assert.True(updated.Sources[0].Chunk.Text.Contains("800 元"), "重建后出处正文为新内容");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    // ===================== 测试辅助 =====================

    private static IndexedDocument MakeDoc(string path, string text) => new()
    {
        Entry = new SearchIndexEntry
        {
            Path = path,
            Size = text.Length,
            LastWriteUtcTicks = 1,
            Status = SearchIndexStatus.Ok,
            CharCount = text.Length,
            ContentFile = "x.txt"
        },
        Text = text,
        Name = Path.GetFileName(path),
        Folder = Path.GetDirectoryName(path) ?? ""
    };

    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _action;
        public SyncProgress(Action<T> action) { _action = action; }
        public void Report(T value) => _action(value);
    }

    private sealed class StubChatClient : IRagChatClient
    {
        private readonly Func<RagSettings, IReadOnlyList<RagChatMessage>, Action<string>?, CancellationToken, Task<string>> _handler;
        public StubChatClient(Func<RagSettings, IReadOnlyList<RagChatMessage>, Action<string>?, CancellationToken, Task<string>> handler) { _handler = handler; }
        public List<IReadOnlyList<RagChatMessage>> Calls { get; } = new();
        public Task<string> CompleteAsync(RagSettings settings, IReadOnlyList<RagChatMessage> messages, Action<string>? onDelta, CancellationToken ct)
        {
            Calls.Add(messages);
            return _handler(settings, messages, onDelta, ct);
        }
    }

    private sealed class StubEmbedClient : IRagEmbeddingClient
    {
        private readonly Func<IReadOnlyList<string>, float[][]> _handler;
        public StubEmbedClient(Func<IReadOnlyList<string>, float[][]> handler) { _handler = handler; }
        public Task<float[][]> EmbedAsync(RagSettings settings, IReadOnlyList<string> inputs, CancellationToken ct)
            => Task.FromResult(_handler(inputs));
    }

    private sealed record RecordedRequest(string Method, string Path, Dictionary<string, string> Headers, string Body);

    /// <summary>极简本地 HTTP 服务端（TcpListener），用于验证 OpenAI 兼容客户端的真实网络行为。</summary>
    private sealed class MiniHttpServer : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly Func<RecordedRequest, (int Status, string ContentType, string Body)> _handler;
        private readonly CancellationTokenSource _cts = new();
        private readonly Task _loop;
        public List<RecordedRequest> Requests { get; } = new();
        public int Port { get; }

        public MiniHttpServer(Func<RecordedRequest, (int Status, string ContentType, string Body)> handler)
        {
            _handler = handler;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _loop = Task.Run(AcceptLoop);
        }

        private async Task AcceptLoop()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false);
                }
                catch
                {
                    break;
                }
                _ = Task.Run(() => HandleClient(client));
            }
        }

        private async Task HandleClient(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();
                    var headerBytes = new List<byte>(512);
                    var single = new byte[1];
                    while (true)
                    {
                        int n = await stream.ReadAsync(single.AsMemory(0, 1)).ConfigureAwait(false);
                        if (n == 0) return;
                        headerBytes.Add(single[0]);
                        int count = headerBytes.Count;
                        if (count >= 4 && headerBytes[count - 4] == (byte)'\r' && headerBytes[count - 3] == (byte)'\n'
                            && headerBytes[count - 2] == (byte)'\r' && headerBytes[count - 1] == (byte)'\n') break;
                    }
                    string headerText = Encoding.ASCII.GetString(headerBytes.ToArray());
                    var lines = headerText.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
                    var requestLine = lines[0].Split(' ');
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (string line in lines.Skip(1))
                    {
                        int idx = line.IndexOf(':');
                        if (idx > 0) headers[line[..idx].Trim()] = line[(idx + 1)..].Trim();
                    }
                    int contentLength = headers.TryGetValue("Content-Length", out string? cl) && int.TryParse(cl, out int len) ? len : 0;
                    var bodyBytes = new byte[contentLength];
                    int readTotal = 0;
                    while (readTotal < contentLength)
                    {
                        int n = await stream.ReadAsync(bodyBytes.AsMemory(readTotal, contentLength - readTotal)).ConfigureAwait(false);
                        if (n <= 0) break;
                        readTotal += n;
                    }
                    var recorded = new RecordedRequest(requestLine[0], requestLine[1], headers, Encoding.UTF8.GetString(bodyBytes, 0, readTotal));
                    lock (Requests) Requests.Add(recorded);

                    var (status, contentType, body) = _handler(recorded);
                    byte[] payload = Encoding.UTF8.GetBytes(body);
                    string responseHead = $"HTTP/1.1 {status} {(status == 200 ? "OK" : "Error")}\r\n" +
                                          $"Content-Type: {contentType}; charset=utf-8\r\n" +
                                          $"Content-Length: {payload.Length}\r\nConnection: close\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(responseHead)).ConfigureAwait(false);
                    await stream.WriteAsync(payload).ConfigureAwait(false);
                    await stream.FlushAsync().ConfigureAwait(false);
                    try { client.Client.Shutdown(SocketShutdown.Send); } catch { }
                }
                catch
                {
                    // 测试服务端忽略单个连接的异常
                }
            }
        }

        public void Dispose()
        {
            _cts.Cancel();
            try { _listener.Stop(); } catch { }
            try { _loop.Wait(500); } catch { }
            _cts.Dispose();
        }
    }
}
