using System.IO;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using UglyToad.PdfPig;
using A = DocumentFormat.OpenXml.Drawing;
using W = DocumentFormat.OpenXml.Wordprocessing;

namespace ClickFlow.Core.Search;

/// <summary>
/// 从受支持的文档中提取纯文本（PDF / docx / xlsx / pptx / Markdown / 纯文本）。
/// 旧版 .doc / .xls / .ppt 通过注入的 <see cref="LegacyTextExtractor"/> 委托处理。
/// 输出统一为单行空白归一化文本，并按 <see cref="SearchDocumentTypes.MaxCharsPerDocument"/> 截断。
/// </summary>
public static class DocumentExtractor
{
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
                return DocumentExtractResult.Ok(NormalizeText(legacy.Text));
            }

            string raw = kind switch
            {
                SearchDocKind.Pdf => ExtractPdf(path, ct),
                SearchDocKind.Word => ExtractDocx(path, ct),
                SearchDocKind.Excel => ExtractXlsx(path, ct),
                SearchDocKind.PowerPoint => ExtractPptx(path, ct),
                SearchDocKind.Markdown => CleanMarkdown(DecodeText(File.ReadAllBytes(path))),
                SearchDocKind.Text => DecodeText(File.ReadAllBytes(path)),
                _ => ""
            };

            return DocumentExtractResult.Ok(NormalizeText(raw));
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

    // ===================== PDF =====================

    private static string ExtractPdf(string path, CancellationToken ct)
    {
        using var document = PdfDocument.Open(path);
        var sb = new StringBuilder();
        int pageIndex = 0;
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
            sb.Append(text).Append(' ');
            if (sb.Length > SearchDocumentTypes.MaxCharsPerDocument * 2) break;
        }
        return sb.ToString();
    }

    // ===================== Word (.docx) =====================

    private static string ExtractDocx(string path, CancellationToken ct)
    {
        using var doc = WordprocessingDocument.Open(path, false);
        var main = doc.MainDocumentPart;
        if (main?.Document?.Body == null) return "";

        var sb = new StringBuilder();
        AppendWordPart(main.Document.Body, sb, ct);
        foreach (var header in main.HeaderParts)
        {
            ct.ThrowIfCancellationRequested();
            AppendWordPart(header.Header, sb, ct);
        }
        foreach (var footer in main.FooterParts)
        {
            ct.ThrowIfCancellationRequested();
            AppendWordPart(footer.Footer, sb, ct);
        }
        return sb.ToString();
    }

    private static void AppendWordPart(OpenXmlElement? root, StringBuilder sb, CancellationToken ct)
    {
        if (root == null) return;
        int max = SearchDocumentTypes.MaxCharsPerDocument * 2;
        foreach (var paragraph in root.Descendants<W.Paragraph>())
        {
            ct.ThrowIfCancellationRequested();
            if (sb.Length > max) return;
            string text = paragraph.InnerText;
            if (text.Length == 0) continue;
            sb.Append(text).Append(' ');
        }
    }

    // ===================== Excel (.xlsx / .xlsm) =====================

    private static string ExtractXlsx(string path, CancellationToken ct)
    {
        using var doc = SpreadsheetDocument.Open(path, false);
        var workbookPart = doc.WorkbookPart;
        if (workbookPart == null) return "";

        var sb = new StringBuilder();
        int max = SearchDocumentTypes.MaxCharsPerDocument * 2;

        var sharedStrings = new List<string>();
        var table = workbookPart.SharedStringTablePart?.SharedStringTable;
        if (table != null)
        {
            foreach (var item in table.Elements<SharedStringItem>())
                sharedStrings.Add(item.InnerText);
        }

        foreach (var sheetPart in workbookPart.WorksheetParts)
        {
            ct.ThrowIfCancellationRequested();
            var sheetData = sheetPart.Worksheet?.GetFirstChild<SheetData>();
            if (sheetData == null) continue;

            foreach (var row in sheetData.Elements<Row>())
            {
                ct.ThrowIfCancellationRequested();
                if (sb.Length > max) return sb.ToString();
                foreach (var cell in row.Elements<Cell>())
                {
                    string? value = ReadCellText(cell, sharedStrings);
                    if (string.IsNullOrEmpty(value)) continue;
                    sb.Append(value).Append(' ');
                }
            }
        }
        return sb.ToString();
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

    private static string ExtractPptx(string path, CancellationToken ct)
    {
        using var doc = PresentationDocument.Open(path, false);
        var presentationPart = doc.PresentationPart;
        if (presentationPart == null) return "";

        var sb = new StringBuilder();
        int max = SearchDocumentTypes.MaxCharsPerDocument * 2;

        foreach (var slidePart in presentationPart.SlideParts)
        {
            ct.ThrowIfCancellationRequested();
            if (sb.Length > max) break;
            AppendDrawingPart(slidePart.Slide, sb, ct);
            if (slidePart.NotesSlidePart?.NotesSlide is { } notes)
                AppendDrawingPart(notes, sb, ct);
        }
        return sb.ToString();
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
        if (string.IsNullOrEmpty(markdown)) return "";
        var sb = new StringBuilder(markdown.Length);
        foreach (string rawLine in markdown.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("```", StringComparison.Ordinal) || line.StartsWith("~~~", StringComparison.Ordinal))
                continue; // 代码围栏行只保留其中的代码内容

            // 标题 #
            int i = 0;
            while (i < line.Length && line[i] == '#') i++;
            if (i is > 0 and <= 6 && (i == line.Length || line[i] == ' ' || line[i] == '\t'))
                line = line[i..].TrimStart();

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
            sb.Append(line).Append('\n');
        }
        return sb.ToString();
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
