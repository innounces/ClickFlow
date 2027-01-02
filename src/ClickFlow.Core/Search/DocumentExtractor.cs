using System.IO;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using UglyToad.PdfPig;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace ClickFlow.Core.Search;

/// <summary>
/// 从受支持的文档中提取纯文本（PDF / docx / xlsx / pptx / Markdown / 纯文本）。
/// 旧版 .doc / .xls / .ppt 通过注入的 <see cref="LegacyTextExtractor"/> 委托处理。
/// 输出统一为单行空白归一化文本，并按 <see cref="SearchDocumentTypes.MaxCharsPerDocument"/> 截断。
/// 同时记录正文区块位置（页 / 幻灯片 / 工作表 / 章节 / 行号）供知识库问答标注出处。
/// </summary>
public static class DocumentExtractor
{
    /// <summary>纯文本按行记录位置时的最大行区块数，超出后剩余内容并入最后一个区块。</summary>
    private const int MaxPlainTextSections = 50_000;

    static DocumentExtractor()
    {
        // 纯文本可能是 GBK/GB18030 编码，需要注册代码页提供程序
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static readonly Lazy<Encoding> Gb18030 = new(() => Encoding.GetEncoding("GB18030"), isThreadSafe: true);

    /// <summary>提取文档正文；不会抛出异常（取消异常除外），失败原因放在 Error 中。</summary>
    public static DocumentExtractResult Extract(string path, LegacyTextExtractor? legacyExtractor = null, CancellationToken ct = default)
    {
        if (!SearchDocumentTypes.TryGetKind(path, out var kind))
            return DocumentExtractResult.Failed("不支持的文件类型");

        try
        {
            long fileSize;
            try
            {
                fileSize = new FileInfo(path).Length;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return DocumentExtractResult.Failed("无法读取文件：" + ex.Message);
            }

            if (fileSize == 0) return DocumentExtractResult.NoText();
            if (fileSize > SearchDocumentTypes.MaxFileBytes)
                return DocumentExtractResult.Failed($"文件超过 {SearchDocumentTypes.MaxFileBytes / (1024 * 1024)} MB，已跳过");

            if (SearchDocumentTypes.IsLegacy(kind))
            {
                if (legacyExtractor == null)
                    return DocumentExtractResult.Failed("未检测到 Microsoft Office，无法解析旧版 Office 格式（.doc / .xls / .ppt）");

                LegacyExtractionResult legacy;
                try
                {
                    legacy = legacyExtractor(path, Path.GetExtension(path));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return DocumentExtractResult.Failed("旧版 Office 解析失败：" + Shorten(ex.Message));
                }

                if (!legacy.Success) return DocumentExtractResult.Failed(Shorten(legacy.Error ?? "旧版 Office 解析失败"));
                return BuildResult(new List<(string Label, string Raw)> { ("", legacy.Text ?? "") });
            }

            List<(string Label, string Raw)> parts;
            switch (kind)
            {
                case SearchDocKind.Pdf:
                    parts = ExtractPdfParts(path, ct);
                    break;
                case SearchDocKind.Word:
                    parts = ExtractDocxParts(path, ct);
                    break;
                case SearchDocKind.Excel:
                    parts = ExtractXlsxParts(path, ct);
                    break;
                case SearchDocKind.PowerPoint:
                    parts = ExtractPptxParts(path, ct);
                    break;
                case SearchDocKind.Markdown:
                    parts = ExtractMarkdownParts(DecodeText(File.ReadAllBytes(path)));
                    break;
                case SearchDocKind.Text:
                    parts = ExtractPlainTextParts(DecodeText(File.ReadAllBytes(path)));
                    break;
                default:
                    parts = new List<(string, string)>();
                    break;
            }

            return BuildResult(parts, lineSections: kind == SearchDocKind.Text);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return DocumentExtractResult.Failed(Shorten(ex.Message));
        }
    }

    /// <summary>
    /// 把若干原始文本区块归一化并拼接成最终正文，同时记录每个区块在正文中的偏移。
    /// 结果与「先把所有区块拼起来再整体归一化」完全一致（区块之间以单个空格分隔）。
    /// </summary>
    private static DocumentExtractResult BuildResult(List<(string Label, string Raw)> parts, bool lineSections = false)
    {
        int max = SearchDocumentTypes.MaxCharsPerDocument;
        var sb = new StringBuilder();
        var sections = new List<DocumentSection>();
        var kind = lineSections ? DocumentSectionKind.Line : DocumentSectionKind.Block;

        foreach (var (label, raw) in parts)
        {
            if (string.IsNullOrEmpty(raw)) continue;
            string norm = NormalizeText(raw);
            if (norm.Length == 0) continue;

            if (sb.Length > 0)
            {
                if (sb.Length >= max) break;
                sb.Append(' ');
                if (sb.Length >= max) break;
            }

            int remaining = max - sb.Length;
            if (remaining <= 0) break;
            string piece = norm.Length > remaining ? norm[..remaining] : norm;
            int start = sb.Length;
            sb.Append(piece);
            sections.Add(new DocumentSection(start, piece.Length, label ?? "", kind));
            if (piece.Length < norm.Length) break;
        }

        return DocumentExtractResult.Ok(sb.ToString(), sections);
    }

    /// <summary>空白归一化：把连续空白/控制字符折叠为单个空格，去掉零宽字符与 BOM，限制最大长度。</summary>
    public static string NormalizeText(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return "";
        int max = SearchDocumentTypes.MaxCharsPerDocument;
        var sb = new StringBuilder(Math.Min(raw.Length, max + 1));
        bool pendingSpace = false;
        foreach (char c in raw)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c) || c == '\uFEFF' || c == '\u200B' || c == '\u200C' || c == '\u200D')
            {
                if (sb.Length > 0) pendingSpace = true;
                continue;
            }
            if (pendingSpace)
            {
                if (sb.Length >= max) break;
                sb.Append(' ');
                pendingSpace = false;
            }
            if (sb.Length >= max) break;
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static string Shorten(string? message)
    {
        string text = (message ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
        if (text.Length == 0) return "解析失败";
        return text.Length > 180 ? text[..180] + "…" : text;
    }

    private static string ShortenLabel(string? text, int maxChars)
    {
        string clean = NormalizeText(text);
        return clean.Length > maxChars ? clean[..maxChars] + "…" : clean;
    }

    // ===================== PDF =====================

    private static List<(string Label, string Raw)> ExtractPdfParts(string path, CancellationToken ct)
    {
        var parts = new List<(string Label, string Raw)>();
        using var document = PdfDocument.Open(path);
        int pageIndex = 0;
        long total = 0;
        long limit = SearchDocumentTypes.MaxCharsPerDocument * 2L;
        foreach (var page in document.GetPages())
        {
            ct.ThrowIfCancellationRequested();
            if (++pageIndex > SearchDocumentTypes.MaxPdfPages) break;
            string text;
            try
            {
                text = page.Text ?? "";
            }
            catch (Exception)
            {
                continue; // 单页解析失败时跳过该页
            }
            if (text.Length == 0) continue;
            parts.Add(($"第 {pageIndex} 页", text));
            total += text.Length + 1;
            if (total > limit) break;
        }
        return parts;
    }

    // ===================== Word (.docx) =====================

    private static List<(string Label, string Raw)> ExtractDocxParts(string path, CancellationToken ct)
    {
        var parts = new List<(string Label, string Raw)>();
        using var doc = WordprocessingDocument.Open(path, false);
        var main = doc.MainDocumentPart;
        if (main?.Document?.Body == null) return parts;

        AppendWordPart(main.Document.Body, parts, ct, detectHeadings: true, defaultLabel: "正文");
        foreach (var header in main.HeaderParts)
        {
            ct.ThrowIfCancellationRequested();
            AppendWordPart(header.Header, parts, ct, detectHeadings: false, defaultLabel: "页眉");
        }
        foreach (var footer in main.FooterParts)
        {
            ct.ThrowIfCancellationRequested();
            AppendWordPart(footer.Footer, parts, ct, detectHeadings: false, defaultLabel: "页脚");
        }
        return parts;
    }

    private static void AppendWordPart(OpenXmlElement? root, List<(string Label, string Raw)> parts, CancellationToken ct,
        bool detectHeadings, string defaultLabel)
    {
        if (root == null) return;
        long max = SearchDocumentTypes.MaxCharsPerDocument * 2L;
        long total = 0;
        string currentLabel = defaultLabel;
        var buffer = new StringBuilder();

        void Flush()
        {
            if (buffer.Length == 0) return;
            parts.Add((currentLabel, buffer.ToString()));
            buffer.Clear();
        }

        foreach (var paragraph in root.Descendants<W.Paragraph>())
        {
            ct.ThrowIfCancellationRequested();
            if (total > max) break;
            string text = paragraph.InnerText;
            if (text.Length == 0) continue;
            if (detectHeadings && TryGetHeadingLabel(paragraph, text, out string headingLabel))
            {
                Flush();
                currentLabel = headingLabel;
            }
            buffer.Append(text).Append(' ');
            total += text.Length + 1;
        }
        Flush();
    }

    private static bool TryGetHeadingLabel(W.Paragraph paragraph, string text, out string label)
    {
        label = "";
        var pPr = paragraph.ParagraphProperties;
        if (pPr == null) return false;

        bool isHeading = false;
        int? outline = pPr.OutlineLevel?.Val?.Value;
        if (outline is >= 0 and <= 8) isHeading = true;
        string? styleId = pPr.ParagraphStyleId?.Val?.Value;
        if (!string.IsNullOrEmpty(styleId) &&
            (styleId.StartsWith("Heading", StringComparison.OrdinalIgnoreCase)
             || styleId.StartsWith("标题", StringComparison.Ordinal)
             || styleId.Equals("Title", StringComparison.OrdinalIgnoreCase)))
        {
            isHeading = true;
        }
        if (!isHeading) return false;

        string clean = ShortenLabel(text, 40);
        if (clean.Length == 0) return false;
        label = $"章节「{clean}」";
        return true;
    }

    // ===================== Excel (.xlsx / .xlsm) =====================

    private static List<(string Label, string Raw)> ExtractXlsxParts(string path, CancellationToken ct)
    {
        var parts = new List<(string Label, string Raw)>();
        using var doc = SpreadsheetDocument.Open(path, false);
        var workbookPart = doc.WorkbookPart;
        if (workbookPart == null) return parts;

        long max = SearchDocumentTypes.MaxCharsPerDocument * 2L;
        long total = 0;

        var sharedStrings = new List<string>();
        var table = workbookPart.SharedStringTablePart?.SharedStringTable;
        if (table != null)
        {
            foreach (var item in table.Elements<SharedStringItem>())
                sharedStrings.Add(item.InnerText);
        }

        var sheetNames = new Dictionary<WorksheetPart, string>();
        try
        {
            var sheets = workbookPart.Workbook?.Sheets;
            if (sheets != null)
            {
                foreach (var sheet in sheets.Elements<Sheet>())
                {
                    string? relId = sheet.Id?.Value;
                    string? name = sheet.Name?.Value;
                    if (string.IsNullOrEmpty(relId) || string.IsNullOrEmpty(name)) continue;
                    try
                    {
                        if (workbookPart.GetPartById(relId) is WorksheetPart wsPart)
                            sheetNames[wsPart] = name;
                    }
                    catch
                    {
                        // 忽略无法关联的工作表
                    }
                }
            }
        }
        catch
        {
            // 忽略工作表名称读取失败，回退为序号
        }

        int index = 0;
        foreach (var sheetPart in workbookPart.WorksheetParts)
        {
            ct.ThrowIfCancellationRequested();
            index++;
            var sheetData = sheetPart.Worksheet?.GetFirstChild<SheetData>();
            if (sheetData == null) continue;

            var buffer = new StringBuilder();
            foreach (var row in sheetData.Elements<Row>())
            {
                ct.ThrowIfCancellationRequested();
                if (total + buffer.Length > max) break;
                foreach (var cell in row.Elements<Cell>())
                {
                    string? value = ReadCellText(cell, sharedStrings);
                    if (string.IsNullOrEmpty(value)) continue;
                    buffer.Append(value).Append(' ');
                }
            }
            if (buffer.Length == 0) continue;

            string label = sheetNames.TryGetValue(sheetPart, out string? sheetName) && !string.IsNullOrWhiteSpace(sheetName)
                ? $"工作表「{ShortenLabel(sheetName, 30)}」"
                : $"工作表 {index}";
            parts.Add((label, buffer.ToString()));
            total += buffer.Length;
            if (total > max) break;
        }
        return parts;
    }

    private static string? ReadCellText(Cell cell, List<string> sharedStrings)
    {
        var type = cell.DataType?.Value;
        if (type == CellValues.SharedString)
        {
            if (int.TryParse(cell.CellValue?.Text, out int index) && index >= 0 && index < sharedStrings.Count)
                return sharedStrings[index];
            return null;
        }
        if (type == CellValues.InlineString)
            return cell.InlineString?.InnerText;
        if (type == CellValues.Boolean)
            return cell.CellValue?.Text == "1" ? "TRUE" : "FALSE";
        return cell.CellValue?.Text;
    }

    // ===================== PowerPoint (.pptx / .ppsx) =====================

    private static List<(string Label, string Raw)> ExtractPptxParts(string path, CancellationToken ct)
    {
        var parts = new List<(string Label, string Raw)>();
        using var doc = PresentationDocument.Open(path, false);
        var presentationPart = doc.PresentationPart;
        if (presentationPart == null) return parts;

        long max = SearchDocumentTypes.MaxCharsPerDocument * 2L;
        long total = 0;

        // 幻灯片在包内的部件顺序不一定等于放映顺序，按 SlideIdList 计算页码
        var slideNumbers = new Dictionary<SlidePart, int>();
        try
        {
            var slideIdList = presentationPart.Presentation?.SlideIdList;
            if (slideIdList != null)
            {
                int number = 0;
                foreach (var slideId in slideIdList.Elements<P.SlideId>())
                {
                    number++;
                    string? relId = slideId.RelationshipId?.Value;
                    if (string.IsNullOrEmpty(relId)) continue;
                    try
                    {
                        if (presentationPart.GetPartById(relId) is SlidePart sp)
                            slideNumbers[sp] = number;
                    }
                    catch
                    {
                        // 忽略无法关联的幻灯片
                    }
                }
            }
        }
        catch
        {
            // 忽略幻灯片顺序读取失败，回退为枚举序号
        }

        int fallback = 0;
        foreach (var slidePart in presentationPart.SlideParts)
        {
            ct.ThrowIfCancellationRequested();
            fallback++;
            if (total > max) break;
            int number = slideNumbers.TryGetValue(slidePart, out int n) ? n : fallback;

            var buffer = new StringBuilder();
            AppendDrawingPart(slidePart.Slide, buffer, ct);
            if (buffer.Length > 0)
            {
                parts.Add(($"幻灯片 {number}", buffer.ToString()));
                total += buffer.Length + 1;
            }

            if (slidePart.NotesSlidePart?.NotesSlide is { } notes)
            {
                var notesBuffer = new StringBuilder();
                AppendDrawingPart(notes, notesBuffer, ct);
                if (notesBuffer.Length > 0)
                {
                    parts.Add(($"幻灯片 {number} · 备注", notesBuffer.ToString()));
                    total += notesBuffer.Length + 1;
                }
            }
        }
        return parts;
    }

    private static void AppendDrawingPart(OpenXmlElement? root, StringBuilder sb, CancellationToken ct)
    {
        if (root == null) return;
        int max = SearchDocumentTypes.MaxCharsPerDocument * 2;
        foreach (var paragraph in root.Descendants<A.Paragraph>())
        {
            ct.ThrowIfCancellationRequested();
            if (sb.Length > max) return;
            string text = paragraph.InnerText;
            if (text.Length == 0) continue;
            sb.Append(text).Append(' ');
        }
    }

    /// <summary>去掉常见 Markdown 标记（标题 #、引用 &gt;、列表符号、强调 * / ~、行内代码 `、链接 URL、代码围栏），只保留可读文字。</summary>
    public static string CleanMarkdown(string markdown)
    {
        var lines = CleanMarkdownLines(markdown);
        return string.Join('\n', lines.Select(l => l.Text));
    }

    private static List<(string Text, string? Heading)> CleanMarkdownLines(string markdown)
    {
        var lines = new List<(string Text, string? Heading)>();
        if (string.IsNullOrEmpty(markdown)) return lines;

        foreach (string rawLine in markdown.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("~~~", StringComparison.Ordinal))
                continue; // 代码围栏行只保留其中的代码内容

            // 标题 #
            bool isHeading = false;
            int i = 0;
            while (i < line.Length && line[i] == '#') i++;
            if (i is > 0 and <= 6 && (i == line.Length || line[i] == ' ' || line[i] == '\t'))
            {
                line = line[i..].TrimStart();
                isHeading = true;
            }

            // 引用 >
            while (line.Length > 0 && line[0] == '>')
                line = line[1..].TrimStart();

            // 无序列表 - * +
            if (line.Length > 2 && (line[0] == '-' || line[0] == '*' || line[0] == '+') && (line[1] == ' ' || line[1] == '\t'))
                line = line[2..].TrimStart();

            // 有序列表 1. / 1)
            int digits = 0;
            while (digits < line.Length && char.IsAsciiDigit(line[digits])) digits++;
            if (digits is > 0 and <= 4 && digits + 1 < line.Length && (line[digits] == '.' || line[digits] == ')') && (line[digits + 1] == ' ' || line[digits + 1] == '\t'))
                line = line[(digits + 2)..].TrimStart();

            line = StripMarkdownInline(line);
            if (line.Length == 0) continue;
            lines.Add((line, isHeading ? ShortenLabel(line, 40) : null));
        }
        return lines;
    }

    private static List<(string Label, string Raw)> ExtractMarkdownParts(string markdown)
    {
        var parts = new List<(string Label, string Raw)>();
        var lines = CleanMarkdownLines(markdown);
        string currentLabel = "正文";
        var buffer = new StringBuilder();

        void Flush()
        {
            if (buffer.Length == 0) return;
            parts.Add((currentLabel, buffer.ToString()));
            buffer.Clear();
        }

        foreach (var (text, heading) in lines)
        {
            if (heading != null)
            {
                Flush();
                currentLabel = heading.Length > 0 ? $"章节「{heading}」" : "";
            }
            buffer.Append(text).Append(' ');
        }
        Flush();
        return parts;
    }

    private static string StripMarkdownInline(string line)
    {
        if (line.IndexOfAny(new[] { '[', '!', '*', '`', '~' }) < 0) return line;
        var sb = new StringBuilder(line.Length);
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '!' && i + 1 < line.Length && line[i + 1] == '[')
                continue; // 图片前缀 !，保留后面的 [alt](url) 处理
            if (c == '[')
            {
                int close = line.IndexOf(']', i + 1);
                if (close > i && close + 1 < line.Length && line[close + 1] == '(')
                {
                    int endParen = line.IndexOf(')', close + 2);
                    if (endParen > close)
                    {
                        sb.Append(line, i + 1, close - i - 1); // 只保留链接/图片的文字部分
                        i = endParen;
                        continue;
                    }
                }
            }
            if (c is '*' or '`' or '~') continue;
            sb.Append(c);
        }
        return sb.ToString();
    }

    // ===================== 纯文本 / Markdown =====================

    /// <summary>纯文本按原始行拆成区块（记录行号），超过上限后其余行并入最后一个区块。</summary>
    private static List<(string Label, string Raw)> ExtractPlainTextParts(string text)
    {
        var parts = new List<(string Label, string Raw)>();
        if (text.Length == 0) return parts;

        string[] lines = text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (parts.Count >= MaxPlainTextSections)
            {
                // 超出区块上限：把后续行合并到最后一个区块，正文内容不丢失
                var last = parts[^1];
                parts[^1] = (last.Label, last.Raw + " " + line);
                continue;
            }
            parts.Add(($"第 {i + 1} 行", line));
        }
        return parts;
    }

    /// <summary>按 BOM → UTF-8（严格）→ GB18030 的顺序解码字节。</summary>
    public static string DecodeText(byte[] bytes)
    {
        if (bytes.Length == 0) return "";
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);

        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Gb18030.Value.GetString(bytes);
        }
    }
}
