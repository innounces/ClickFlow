using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using ClickFlow.Core.Search;

namespace ClickFlow.App.Native;

/// <summary>
/// 旧版 Office（.doc / .xls / .ppt）正文提取。
/// 主进程通过子进程（ClickFlow.exe --extract-legacy "输入文件" "输出文件"）调用并带超时保护，
/// 避免 Office COM 弹窗、卡死或崩溃影响主程序；子进程内用 STA 线程通过晚绑定调用 Word / Excel / PowerPoint。
/// </summary>
public static class LegacyOfficeExtractor
{
    public const string CommandSwitch = "--extract-legacy";
    private const int ChildTimeoutMs = 45_000;
    private const int ChildWorkerJoinMs = 35_000;
    private const int MaxChars = 2_000_000;

    /// <summary>主进程侧：在独立子进程中解析旧版 Office 文件；任何失败都返回 Success=false 与中文原因。</summary>
    public static LegacyExtractionResult ExtractInChildProcess(string path, string extension)
    {
        string outFile = Path.Combine(Path.GetTempPath(), "clickflow-extract-" + Guid.NewGuid().ToString("N") + ".txt");
        Process? process = null;
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
                return new LegacyExtractionResult(false, null, "无法定位 ClickFlow 程序路径");

            var psi = new ProcessStartInfo
            {
                FileName = exe,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(exe) ?? AppContext.BaseDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            if (string.Equals(Path.GetFileNameWithoutExtension(exe), "dotnet", StringComparison.OrdinalIgnoreCase))
            {
                string? dll = Assembly.GetEntryAssembly()?.Location;
                if (!string.IsNullOrEmpty(dll)) psi.ArgumentList.Add(dll);
            }
            psi.ArgumentList.Add(CommandSwitch);
            psi.ArgumentList.Add(path);
            psi.ArgumentList.Add(outFile);

            process = Process.Start(psi);
            if (process == null)
                return new LegacyExtractionResult(false, null, "无法启动旧版 Office 解析进程");

            if (!process.WaitForExit(ChildTimeoutMs))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return new LegacyExtractionResult(false, null, "旧版 Office 解析超时");
            }
            process.WaitForExit(); // 确保输出流已关闭

            if (!File.Exists(outFile))
                return new LegacyExtractionResult(false, null, "旧版 Office 解析进程异常退出");

            string content = File.ReadAllText(outFile, Encoding.UTF8);
            if (content.StartsWith("OK\n", StringComparison.Ordinal))
                return new LegacyExtractionResult(true, content[3..], null);

            string error = content.StartsWith("ERR\n", StringComparison.Ordinal) ? content[4..].Trim() : "";
            return new LegacyExtractionResult(false, null, error.Length == 0 ? "旧版 Office 解析失败" : error);
        }
        catch (Exception ex)
        {
            return new LegacyExtractionResult(false, null, "旧版 Office 解析失败：" + ex.Message);
        }
        finally
        {
            try { process?.Dispose(); } catch { }
            try { if (File.Exists(outFile)) File.Delete(outFile); } catch { }
        }
    }

    /// <summary>子进程入口：解析文件并把结果写入 outputPath（第一行为 OK 或 ERR，其后为正文或错误信息）。</summary>
    public static int RunChild(string inputPath, string outputPath)
    {
        LegacyExtractionResult workerResult = new(false, null, "旧版 Office 解析失败");
        LegacyExtractionResult result;

        try
        {
            var thread = new Thread(() =>
            {
                try { workerResult = ExtractWithCom(inputPath); }
                catch (Exception ex) { workerResult = new LegacyExtractionResult(false, null, "旧版 Office 解析失败：" + ex.Message); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            result = thread.Join(ChildWorkerJoinMs)
                ? workerResult
                : new LegacyExtractionResult(false, null, "旧版 Office 解析超时");
        }
        catch (Exception ex)
        {
            result = new LegacyExtractionResult(false, null, "旧版 Office 解析失败：" + ex.Message);
        }

        try
        {
            string payload = result.Success
                ? "OK\n" + (result.Text ?? "")
                : "ERR\n" + (result.Error ?? "旧版 Office 解析失败");
            File.WriteAllText(outputPath, payload, new UTF8Encoding(false));
            return result.Success ? 0 : 1;
        }
        catch
        {
            return 2;
        }
    }

    private static LegacyExtractionResult ExtractWithCom(string path)
    {
        if (!File.Exists(path)) return Fail("文件不存在");
        return Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".doc" => ExtractWord(path),
            ".xls" => ExtractExcel(path),
            ".ppt" => ExtractPowerPoint(path),
            _ => Fail("不支持的旧版 Office 格式")
        };
    }

    private static LegacyExtractionResult Fail(string error) => new(false, null, error);

    // ===================== Word (.doc) =====================

    private static LegacyExtractionResult ExtractWord(string path)
    {
        Type? type = Type.GetTypeFromProgID("Word.Application");
        if (type == null) return Fail("未检测到 Microsoft Word，无法解析 .doc 文件");

        dynamic? app = null;
        dynamic? doc = null;
        try
        {
            app = Activator.CreateInstance(type);
            if (app == null) return Fail("无法启动 Word");
            app.Visible = false;
            app.DisplayAlerts = 0; // wdAlertsNone

            dynamic documents = app.Documents;
            // FileName, ConfirmConversions, ReadOnly, AddToRecentFiles, PasswordDocument, PasswordTemplate,
            // Revert, WritePasswordDocument, WritePasswordTemplate, Format, Encoding, Visible,
            // OpenAndRepair, DocumentDirection, NoEncodingDialog, XMLTransform
            doc = documents.Open(path, false, true, false, "", "", false, "", "", Missing.Value, Missing.Value, false, false, Missing.Value, true, Missing.Value);
            string text = doc?.Content?.Text as string ?? "";
            return new LegacyExtractionResult(true, text.Length > MaxChars ? text[..MaxChars] : text, null);
        }
        catch (Exception ex)
        {
            return Fail("Word 解析失败：" + ex.Message);
        }
        finally
        {
            if (doc != null)
            {
                try { doc.Close(0); } catch { }
                Release(doc);
            }
            if (app != null)
            {
                try { app.Quit(0); } catch { }
                Release(app);
            }
            CleanupCom();
        }
    }

    // ===================== Excel (.xls) =====================

    private static LegacyExtractionResult ExtractExcel(string path)
    {
        Type? type = Type.GetTypeFromProgID("Excel.Application");
        if (type == null) return Fail("未检测到 Microsoft Excel，无法解析 .xls 文件");

        dynamic? app = null;
        dynamic? workbook = null;
        try
        {
            app = Activator.CreateInstance(type);
            if (app == null) return Fail("无法启动 Excel");
            app.Visible = false;
            app.DisplayAlerts = false;

            // Filename, UpdateLinks, ReadOnly, Format, Password, WriteResPassword, IgnoreReadOnlyRecommended,
            // Origin, Delimiter, Editable, Notify, Converter, AddToMru, Local, CorruptLoad
            workbook = app.Workbooks.Open(path, 0, true, Missing.Value, "", "", true, Missing.Value, Missing.Value, Missing.Value, false, Missing.Value, false, Missing.Value, 0);

            var sb = new StringBuilder();
            int sheetCount = Convert.ToInt32(workbook.Worksheets.Count);
            for (int i = 1; i <= sheetCount && sb.Length < MaxChars; i++)
            {
                dynamic? sheet = null;
                dynamic? used = null;
                try
                {
                    sheet = workbook.Worksheets[i];
                    used = sheet.UsedRange;
                    object? values = used?.Value2;
                    AppendExcelValues(values, sb);
                }
                catch
                {
                    // 单个工作表读取失败时跳过
                }
                finally
                {
                    if (used != null) { try { Release(used); } catch { } }
                    if (sheet != null) { try { Release(sheet); } catch { } }
                }
            }
            return new LegacyExtractionResult(true, sb.ToString(), null);
        }
        catch (Exception ex)
        {
            return Fail("Excel 解析失败：" + ex.Message);
        }
        finally
        {
            if (workbook != null)
            {
                try { workbook.Close(false); } catch { }
                Release(workbook);
            }
            if (app != null)
            {
                try { app.Quit(); } catch { }
                Release(app);
            }
            CleanupCom();
        }
    }

    private static void AppendExcelValues(object? values, StringBuilder sb)
    {
        if (values == null || values is DBNull) return;
        if (values is Array array)
        {
            foreach (object? value in array)
            {
                AppendExcelValue(value, sb);
                if (sb.Length >= MaxChars) return;
            }
        }
        else
        {
            AppendExcelValue(values, sb);
        }
    }

    private static void AppendExcelValue(object? value, StringBuilder sb)
    {
        if (value == null || value is DBNull) return;
        string text = value is string s ? s : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        text = text.Trim();
        if (text.Length == 0) return;
        sb.Append(text).Append(' ');
        if (sb.Length > MaxChars) sb.Length = MaxChars;
    }

    // ===================== PowerPoint (.ppt) =====================

    private static LegacyExtractionResult ExtractPowerPoint(string path)
    {
        Type? type = Type.GetTypeFromProgID("PowerPoint.Application");
        if (type == null) return Fail("未检测到 Microsoft PowerPoint，无法解析 .ppt 文件");

        dynamic? app = null;
        dynamic? presentation = null;
        try
        {
            app = Activator.CreateInstance(type);
            if (app == null) return Fail("无法启动 PowerPoint");

            // FileName, ReadOnly(msoTrue=-1), Untitled(msoFalse=0), WithWindow(msoFalse=0)
            presentation = app.Presentations.Open(path, -1, 0, 0);

            var sb = new StringBuilder();
            int slideCount = Convert.ToInt32(presentation.Slides.Count);
            for (int i = 1; i <= slideCount && sb.Length < MaxChars; i++)
            {
                dynamic? slide = null;
                try
                {
                    slide = presentation.Slides[i];
                    AppendPptShapes(slide?.Shapes, sb, 0);
                    if (slide != null && sb.Length < MaxChars)
                    {
                        dynamic? notes = null;
                        try
                        {
                            notes = slide!.NotesPage;
                            AppendPptShapes(notes?.Shapes, sb, 0);
                        }
                        catch
                        {
                            // 没有备注页时忽略
                        }
                        finally
                        {
                            if (notes != null) { try { Release(notes); } catch { } }
                        }
                    }
                }
                catch
                {
                    // 单页读取失败时跳过
                }
                finally
                {
                    if (slide != null) { try { Release(slide); } catch { } }
                }
            }
            return new LegacyExtractionResult(true, sb.ToString(), null);
        }
        catch (Exception ex)
        {
            return Fail("PowerPoint 解析失败：" + ex.Message);
        }
        finally
        {
            if (presentation != null)
            {
                try { presentation.Close(); } catch { }
                Release(presentation);
            }
            if (app != null)
            {
                try { app.Quit(); } catch { }
                Release(app);
            }
            CleanupCom();
        }
    }

    private static void AppendPptShapes(dynamic? shapes, StringBuilder sb, int depth)
    {
        if (shapes == null || depth > 4 || sb.Length >= MaxChars) return;
        int count;
        try { count = Convert.ToInt32(shapes!.Count); }
        catch { return; }

        for (int i = 1; i <= count && sb.Length < MaxChars; i++)
        {
            dynamic? shape = null;
            try
            {
                shape = shapes[i];
                if (shape == null) continue;

                if (Convert.ToInt32(shape.HasTextFrame) != 0)
                {
                    string text = shape.TextFrame.TextRange.Text as string ?? "";
                    AppendNormalized(sb, text);
                }

                if (sb.Length < MaxChars && Convert.ToInt32(shape.HasTable) != 0)
                {
                    dynamic? table = shape.Table;
                    try
                    {
                        int rows = Convert.ToInt32(table.Rows.Count);
                        int cols = Convert.ToInt32(table.Columns.Count);
                        for (int r = 1; r <= rows && sb.Length < MaxChars; r++)
                        {
                            for (int c = 1; c <= cols && sb.Length < MaxChars; c++)
                            {
                                dynamic? cell = table.Cell(r, c);
                                try
                                {
                                    string cellText = cell?.Shape?.TextFrame?.TextRange?.Text as string ?? "";
                                    AppendNormalized(sb, cellText);
                                }
                                finally
                                {
                                    if (cell != null) { try { Release(cell); } catch { } }
                                }
                            }
                        }
                    }
                    finally
                    {
                        if (table != null) { try { Release(table); } catch { } }
                    }
                }

                // 组合形状（msoGroup = 6）递归展开
                if (sb.Length < MaxChars && Convert.ToInt32(shape.Type) == 6)
                {
                    dynamic? groupItems = shape.GroupItems;
                    try { AppendPptShapes(groupItems, sb, depth + 1); }
                    finally { if (groupItems != null) { try { Release(groupItems); } catch { } } }
                }
            }
            catch
            {
                // 单个形状读取失败时跳过
            }
            finally
            {
                if (shape != null) { try { Release(shape); } catch { } }
            }
        }
    }

    private static void AppendNormalized(StringBuilder sb, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        sb.Append(text.Replace('\r', ' ').Replace('\n', ' ').Replace('\u000B', ' ').Trim()).Append(' ');
        if (sb.Length > MaxChars) sb.Length = MaxChars;
    }

    private static void Release(object? com)
    {
        if (com == null) return;
        try
        {
            if (Marshal.IsComObject(com)) Marshal.FinalReleaseComObject(com);
        }
        catch
        {
            // 忽略释放异常
        }
    }

    private static void CleanupCom()
    {
        try
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        catch
        {
            // 忽略
        }
    }
}
