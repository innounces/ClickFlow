using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ClickFlow.Core.Models;

namespace ClickFlow.Core.Serialization;

public sealed class MacroFormatException : Exception
{
    public MacroFormatException(string message, Exception? inner = null) : base(message, inner) { }
}

public static class MacroSerializer
{
    public const string FormatId = "clickflow.macro";
    public const int CurrentVersion = 1;
    public const int MaxEvents = 2_000_000;
    public const long MaxFileBytes = 256L * 1024 * 1024;
    public const int MaxNameLength = 120;

    private static readonly JsonSerializerOptions CompactOptions = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static string Serialize(MacroRecording macro)
    {
        ArgumentNullException.ThrowIfNull(macro);
        if (macro.Events == null || macro.Events.Count == 0)
            throw new MacroFormatException("没有可保存的录制事件");
        if (macro.Events.Count > MaxEvents)
            throw new MacroFormatException($"事件数量超过上限（{MaxEvents:N0}）");

        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream, new JsonWriterOptions
        {
            Indented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }))
        {
            writer.WriteStartObject();
            writer.WriteString("format", FormatId);
            writer.WriteNumber("version", CurrentVersion);
            writer.WriteString("name", NormalizeName(macro.Name));
            writer.WriteString("createdAt", macro.CreatedAtUtc.ToUniversalTime().ToString("O"));
            writer.WriteNumber("durationMs", Math.Round(macro.DurationMs, 3));

            writer.WritePropertyName("screen");
            writer.WriteStartObject();
            writer.WriteNumber("x", macro.Screen.X);
            writer.WriteNumber("y", macro.Screen.Y);
            writer.WriteNumber("width", macro.Screen.Width);
            writer.WriteNumber("height", macro.Screen.Height);
            writer.WriteNumber("virtualX", macro.VirtualScreen.X);
            writer.WriteNumber("virtualY", macro.VirtualScreen.Y);
            writer.WriteNumber("virtualWidth", macro.VirtualScreen.Width);
            writer.WriteNumber("virtualHeight", macro.VirtualScreen.Height);
            writer.WriteEndObject();

            writer.WritePropertyName("events");
            writer.WriteStartArray();
            foreach (var ev in macro.Events)
            {
                string compact = SerializeEventCompact(ev);
                writer.WriteRawValue(compact, skipInputValidation: true);
            }
            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public static void Save(MacroRecording macro, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string json = Serialize(macro);
        string fullPath = Path.GetFullPath(path);
        string? directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        string tempPath = fullPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            File.WriteAllText(tempPath, json, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }
            catch
            {
                // 清理临时文件失败不影响主流程
            }
        }
    }

    public static MacroRecording Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var info = new FileInfo(path);
        if (!info.Exists)
            throw new MacroFormatException("录制文件不存在");
        if (info.Length == 0)
            throw new MacroFormatException("录制文件为空");
        if (info.Length > MaxFileBytes)
            throw new MacroFormatException($"录制文件过大（超过 {MaxFileBytes / 1024 / 1024} MB）");

        string json = File.ReadAllText(path, Encoding.UTF8);
        return Parse(json);
    }

    public static MacroRecording Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
            throw new MacroFormatException("录制文件为空");

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = false,
                CommentHandling = JsonCommentHandling.Disallow
            });
        }
        catch (JsonException ex)
        {
            throw new MacroFormatException("录制文件不是有效的 JSON 格式：" + ex.Message, ex);
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                throw new MacroFormatException("录制文件格式错误：根节点应为对象");

            if (!root.TryGetProperty("format", out var formatEl) || formatEl.ValueKind != JsonValueKind.String ||
                formatEl.GetString() != FormatId)
                throw new MacroFormatException("不是有效的 ClickFlow 录制文件（缺少 format 标识）");

            if (!root.TryGetProperty("version", out var versionEl) || versionEl.ValueKind != JsonValueKind.Number ||
                !versionEl.TryGetInt32(out int version))
                throw new MacroFormatException("录制文件缺少有效的版本号");

            if (version > CurrentVersion)
                throw new MacroFormatException($"录制文件版本为 v{version}，高于当前支持的 v{CurrentVersion}，请升级 ClickFlow");
            if (version < 1)
                throw new MacroFormatException("录制文件版本号无效");

            string name = "未命名录制";
            if (root.TryGetProperty("name", out var nameEl) && nameEl.ValueKind == JsonValueKind.String)
                name = NormalizeName(nameEl.GetString());

            DateTime createdAtUtc = DateTime.UtcNow;
            if (root.TryGetProperty("createdAt", out var createdEl) && createdEl.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(createdEl.GetString(), System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var created))
                createdAtUtc = created.UtcDateTime;

            var screen = new ScreenRect(0, 0, 1920, 1080);
            var virtualScreen = screen;
            if (root.TryGetProperty("screen", out var screenEl) && screenEl.ValueKind == JsonValueKind.Object)
            {
                int sw = GetIntOr(screenEl, "width", 1920);
                int sh = GetIntOr(screenEl, "height", 1080);
                if (sw > 0 && sh > 0 && sw <= 100_000 && sh <= 100_000)
                    screen = new ScreenRect(GetIntOr(screenEl, "x", 0), GetIntOr(screenEl, "y", 0), sw, sh);

                int vw = GetIntOr(screenEl, "virtualWidth", screen.Width);
                int vh = GetIntOr(screenEl, "virtualHeight", screen.Height);
                if (vw > 0 && vh > 0 && vw <= 100_000 && vh <= 100_000)
                    virtualScreen = new ScreenRect(GetIntOr(screenEl, "virtualX", screen.X), GetIntOr(screenEl, "virtualY", screen.Y), vw, vh);
            }

            if (!root.TryGetProperty("events", out var eventsEl) || eventsEl.ValueKind != JsonValueKind.Array)
                throw new MacroFormatException("录制文件缺少 events 事件列表");

            int count = eventsEl.GetArrayLength();
            if (count == 0)
                throw new MacroFormatException("录制文件中没有可回放的事件");
            if (count > MaxEvents)
                throw new MacroFormatException($"事件数量超过上限（{MaxEvents:N0}）");

            var events = new List<MacroEvent>(count);
            double lastT = 0;
            int index = 0;

            foreach (var item in eventsEl.EnumerateArray())
            {
                index++;
                if (item.ValueKind != JsonValueKind.Object)
                    throw new MacroFormatException($"第 {index} 个事件格式错误：应为对象");

                if (!item.TryGetProperty("t", out var tEl) || tEl.ValueKind != JsonValueKind.Number ||
                    !tEl.TryGetDouble(out double rawT) || double.IsNaN(rawT) || double.IsInfinity(rawT))
                    throw new MacroFormatException($"第 {index} 个事件缺少有效的时间戳 t");

                if (rawT < -0.001)
                    throw new MacroFormatException($"第 {index} 个事件的时间戳不能为负数");
                if (rawT + 0.001 < lastT)
                    throw new MacroFormatException($"第 {index} 个事件的时间戳早于前一个事件（事件必须按时间顺序排列）");

                double t = Math.Max(lastT, Math.Round(Math.Max(0, rawT), 3));
                lastT = t;

                if (!item.TryGetProperty("type", out var typeEl) || typeEl.ValueKind != JsonValueKind.String)
                    throw new MacroFormatException($"第 {index} 个事件缺少 type 字段");

                string? type = typeEl.GetString();
                var ev = new MacroEvent { TimeMs = t };

                switch (type)
                {
                    case "move":
                        ev.Type = MacroEventType.MouseMove;
                        ev.X = RequireCoordinate(item, "x", index);
                        ev.Y = RequireCoordinate(item, "y", index);
                        break;

                    case "down":
                    case "up":
                        ev.Type = type == "down" ? MacroEventType.MouseDown : MacroEventType.MouseUp;
                        ev.X = RequireCoordinate(item, "x", index);
                        ev.Y = RequireCoordinate(item, "y", index);
                        if (!item.TryGetProperty("button", out var btnEl) || btnEl.ValueKind != JsonValueKind.String ||
                            !MouseButtonNames.TryParse(btnEl.GetString(), out var button))
                            throw new MacroFormatException($"第 {index} 个事件的鼠标按键无效（应为 left/right/middle/x1/x2）");
                        ev.Button = button;
                        break;

                    case "wheel":
                        ev.Type = MacroEventType.MouseWheel;
                        ev.X = RequireCoordinate(item, "x", index);
                        ev.Y = RequireCoordinate(item, "y", index);
                        if (!item.TryGetProperty("delta", out var deltaEl) || deltaEl.ValueKind != JsonValueKind.Number ||
                            !deltaEl.TryGetInt32(out int delta) || Math.Abs(delta) > 100_000)
                            throw new MacroFormatException($"第 {index} 个事件的滚轮增量 delta 无效");
                        ev.WheelDelta = delta;
                        if (item.TryGetProperty("horizontal", out var hEl) && hEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            ev.Horizontal = hEl.GetBoolean();
                        break;

                    case "keyDown":
                    case "keyUp":
                        ev.Type = type == "keyDown" ? MacroEventType.KeyDown : MacroEventType.KeyUp;
                        if (!item.TryGetProperty("vk", out var vkEl) || vkEl.ValueKind != JsonValueKind.Number ||
                            !vkEl.TryGetInt32(out int vk) || vk < 1 || vk > 255)
                            throw new MacroFormatException($"第 {index} 个事件的虚拟键码 vk 无效");
                        if (!item.TryGetProperty("scan", out var scanEl) || scanEl.ValueKind != JsonValueKind.Number ||
                            !scanEl.TryGetInt32(out int scan) || scan < 0 || scan > 255)
                            throw new MacroFormatException($"第 {index} 个事件的扫描码 scan 无效");
                        ev.VirtualKey = vk;
                        ev.ScanCode = scan;
                        if (item.TryGetProperty("ext", out var extEl) && extEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                            ev.Extended = extEl.GetBoolean();
                        break;

                    default:
                        throw new MacroFormatException($"第 {index} 个事件的类型未知：{type}");
                }

                events.Add(ev);
            }

            return new MacroRecording
            {
                Name = name,
                CreatedAtUtc = createdAtUtc,
                DurationMs = events[^1].TimeMs,
                Screen = screen,
                VirtualScreen = virtualScreen,
                Events = events
            };
        }
    }

    private static string SerializeEventCompact(MacroEvent ev)
    {
        double t = Math.Round(ev.TimeMs, 3);
        object payload = ev.Type switch
        {
            MacroEventType.MouseMove => new { t, type = "move", x = ev.X, y = ev.Y },
            MacroEventType.MouseDown => new { t, type = "down", button = MouseButtonNames.ToJson(ev.Button), x = ev.X, y = ev.Y },
            MacroEventType.MouseUp => new { t, type = "up", button = MouseButtonNames.ToJson(ev.Button), x = ev.X, y = ev.Y },
            MacroEventType.MouseWheel => new { t, type = "wheel", x = ev.X, y = ev.Y, delta = ev.WheelDelta, horizontal = ev.Horizontal },
            MacroEventType.KeyDown => new { t, type = "keyDown", vk = ev.VirtualKey, scan = ev.ScanCode, ext = ev.Extended },
            MacroEventType.KeyUp => new { t, type = "keyUp", vk = ev.VirtualKey, scan = ev.ScanCode, ext = ev.Extended },
            _ => throw new MacroFormatException($"不支持的事件类型：{ev.Type}")
        };
        return JsonSerializer.Serialize(payload, CompactOptions);
    }

    private static string NormalizeName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "未命名录制";
        string trimmed = name.Trim();
        return trimmed.Length > MaxNameLength ? trimmed[..MaxNameLength] : trimmed;
    }

    private static int GetIntOr(JsonElement obj, string name, int fallback)
    {
        if (obj.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out int value))
            return value;
        return fallback;
    }

    private static int RequireCoordinate(JsonElement obj, string name, int index)
    {
        if (!obj.TryGetProperty(name, out var el) || el.ValueKind != JsonValueKind.Number || !el.TryGetInt32(out int value))
            throw new MacroFormatException($"第 {index} 个事件缺少有效的坐标 {name}");
        if (value < -100_000 || value > 100_000)
            throw new MacroFormatException($"第 {index} 个事件的坐标 {name} 超出有效范围");
        return value;
    }
}
