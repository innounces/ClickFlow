using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using ClickFlow.Core.Clicker;
using ClickFlow.Core.Input;
using ClickFlow.Core.Models;
using ClickFlow.Core.Playback;
using ClickFlow.Core.Recording;
using ClickFlow.Core.Search;
using ClickFlow.Core.Serialization;
using ClickFlow.Core.Utilities;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using PdfCore = UglyToad.PdfPig.Core;
using PdfFonts = UglyToad.PdfPig.Fonts.Standard14Fonts;
using PdfWriter = UglyToad.PdfPig.Writer;
using S = DocumentFormat.OpenXml.Spreadsheet;
using W = DocumentFormat.OpenXml.Wordprocessing;
using static ClickFlow.Tests.TestRunner;

namespace ClickFlow.Tests;

internal static partial class Program
{
    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint period);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint period);

    private static int Main()
    {
        timeBeginPeriod(1);
        try
        {
            Console.WriteLine("ClickFlow.Core tests");
            Run("ClickerOptions validation", TestClickerOptionsValidation);
            Run("MacroBuilder timeline & coalescing", TestMacroBuilder);
            Run("MacroSerializer round-trip & validation", TestMacroSerializer);
            Run("SettingsStore & hotkey validation", TestSettings);
            Run("Recent macro files", TestRecentFiles);
            Run("Document extraction (docx/xlsx/pptx/pdf/text)", TestDocumentExtraction);
            Run("Search index, query & snippets", TestSearchIndex);
            Run("Search folder settings", TestSearchFolderSettings);
            Run("RAG document sections & offsets", TestRagDocumentSections);
            Run("RAG text chunker", TestRagTextChunker);
            Run("RAG BM25 index & query", TestRagBm25Index);
            Run("RAG vector cache, fusion & fallback", TestRagVectorAndFusion);
            Run("RAG ask with citations (fake models)", TestRagAskWithCitations);
            Run("RAG settings, endpoints & storage", TestRagSettingsAndEndpoints);
            Run("RAG OpenAI-compatible client (local server)", TestRagApiClient);
            Run("RAG end-to-end from search index", TestRagEndToEndFromIndex);
            Run("Translate language detection & direction", TestTranslateLanguage);
            Run("Translate sentence splitting & chunking", TestTranslateSplitter);
            Run("Translate prompts, post-process & service", TestTranslateService);
            Run("Translate cache (disk & memory)", TestTranslateCache);
            Run("Translate library markdown files", TestTranslationLibrary);
            Run("Translate settings, paths & HTTP client", TestTranslateSettingsAndClient);
            Run("AppPaths recordings directory", TestAppPaths);
            Run("MacroValidator screen bounds", TestMacroValidator);
            Run("ClickerEngine count mode & precision", TestClickerCount);
            Run("ClickerEngine cursor mode", TestClickerCursor);
            Run("ClickerEngine duration mode", TestClickerDuration);
            Run("ClickerEngine pause / resume / stop", TestClickerPauseStop);
            Run("ClickerEngine failure releases button", TestClickerFailure);
            Run("MacroPlayer replay order & speed", TestPlayerOrderAndSpeed);
            Run("MacroPlayer loops & infinite loop", TestPlayerLoops);
            Run("MacroPlayer pause releases held input", TestPlayerPause);
            Run("MacroPlayer stop releases held input", TestPlayerStop);
            Run("MacroPlayer failure cleanup", TestPlayerFailure);
            Run("MacroPlayer loop cadence", TestPlayerCadence);
            return Summary();
        }
        finally
        {
            timeEndPeriod(1);
        }
    }

    private static void TestClickerOptionsValidation()
    {
        var screen = new ScreenRect(0, 0, 1920, 1080);
        Assert.Equal(0, new ClickerOptions().Validate(screen).Count, "默认参数应有效");

        var o = new ClickerOptions { IntervalMs = 0 };
        Assert.True(o.Validate().Count > 0, "间隔 0 应无效");
        o = new ClickerOptions { IntervalMs = 0.5 };
        Assert.True(o.Validate().Count > 0, "间隔 0.5ms 应无效");
        o = new ClickerOptions { LimitMode = ClickerLimitMode.Count, ClickCount = 0 };
        Assert.True(o.Validate().Count > 0, "次数 0 应无效");
        o = new ClickerOptions { LimitMode = ClickerLimitMode.Duration, DurationMs = 50 };
        Assert.True(o.Validate().Count > 0, "时长 50ms 应无效");
        o = new ClickerOptions { LimitMode = ClickerLimitMode.Duration, DurationMs = 100 };
        Assert.Equal(0, o.Validate(screen).Count, "时长 100ms 应有效");
        o = new ClickerOptions { PositionMode = ClickerPositionMode.Fixed, X = 1919, Y = 1079 };
        Assert.Equal(0, o.Validate(screen).Count, "右下角坐标应有效");
        o = new ClickerOptions { PositionMode = ClickerPositionMode.Fixed, X = 1920, Y = 100 };
        Assert.True(o.Validate(screen).Count > 0, "越界 X 应无效");
        o = new ClickerOptions { PositionMode = ClickerPositionMode.Fixed, X = -10, Y = 100 };
        Assert.True(o.Validate(screen).Count > 0, "单屏负坐标应无效");
        var multi = new ScreenRect(-1920, 0, 3840, 1080);
        Assert.Equal(0, o.Validate(multi).Count, "多屏负坐标应有效");
        Assert.True(o.Validate().Count == 0, "不传 screen 时不校验屏幕范围");
    }

    private static void TestMacroBuilder()
    {
        var builder = new MacroBuilder(new ScreenRect(0, 0, 2560, 1600));
        builder.AddMouseMove(500, 100, 1000);
        builder.AddMouseMove(500, 100, 1003);   // 同位置，跳过
        builder.AddMouseMove(510, 110, 1004);   // 距上次移动 4ms < 6ms，跳过
        builder.AddMouseMove(520, 120, 1010);   // 10ms，接受
        builder.AddMouseButton(MouseButtonKind.Left, true, 520, 120, 1015);
        builder.AddKey(0x41, 30, false, true, 1020);
        builder.AddMouseWheel(520, 120, -120, false, 1025);
        builder.AddMouseWheel(520, 120, 0, false, 1026); // delta 0 跳过
        builder.AddKey(0x41, 30, false, false, 1050);

        var events = builder.CopyEventsFrom(0, 100, out int total);
        Assert.Equal(6, total, "事件数量");
        Assert.Equal(0.0, events[0].TimeMs, "首个事件时间应归一化为 0");
        Assert.Equal(MacroEventType.MouseMove, events[0].Type);
        Assert.Equal(520, events[1].X, "第二个移动 X");
        Assert.Equal(10.0, events[1].TimeMs, "第二个移动时间");
        Assert.Equal(MacroEventType.MouseDown, events[2].Type);
        Assert.Equal(15.0, events[2].TimeMs, "按下时间");
        Assert.Equal(MacroEventType.KeyDown, events[3].Type);
        Assert.Equal(MacroEventType.MouseWheel, events[4].Type);
        Assert.Equal(-120, events[4].WheelDelta, "滚轮增量");
        Assert.Equal(MacroEventType.KeyUp, events[5].Type);

        var tail = builder.CopyEventsFrom(3, 2, out _);
        Assert.Equal(2, tail.Count, "增量复制数量");
        Assert.Equal(MacroEventType.KeyDown, tail[0].Type);

        var macro = builder.Complete("测试录制");
        Assert.Equal(50.0, macro.DurationMs, "时长");
        Assert.Equal(6, macro.EventCount, "事件总数");
        Assert.Equal(2560, macro.Screen.Width, "屏幕宽度元数据");
        Assert.Equal("测试录制", macro.Name, "名称");

        // 点击后同位置移动不再重复记录；不同位置移动立即记录（不受 6ms 限流影响）
        builder.AddMouseMove(520, 120, 1060);
        builder.AddMouseMove(600, 200, 1061);
        builder.AddMouseButton(MouseButtonKind.Right, false, 600, 200, 1062);
        var ev2 = builder.CopyEventsFrom(6, 100, out int total2);
        Assert.Equal(8, total2, "点击后的移动数量");
        Assert.Equal(MacroEventType.MouseMove, ev2[0].Type);
        Assert.Equal(600, ev2[0].X, "点击后移动应被接受");
        Assert.Equal(MacroEventType.MouseUp, ev2[1].Type);
        Assert.Equal(MouseButtonKind.Right, ev2[1].Button);

        // 最大事件数保护
        var limited = new MacroBuilder(new ScreenRect(0, 0, 100, 100)) { MaxEvents = 2 };
        limited.AddKey(0x41, 30, false, true, 1);
        limited.AddKey(0x41, 30, false, false, 2);
        limited.AddKey(0x42, 48, false, true, 3);
        Assert.Equal(2, limited.Count, "超限后不应继续添加");
        Assert.True(limited.IsFull, "IsFull 应为 true");
    }

    private static void TestMacroSerializer()
    {
        var macro = new MacroRecording
        {
            Name = "中文录制 · 测试",
            CreatedAtUtc = new DateTime(2026, 12, 29, 6, 30, 0, DateTimeKind.Utc),
            Screen = new ScreenRect(0, 0, 2560, 1600),
            VirtualScreen = new ScreenRect(-1920, 0, 4480, 1600),
            Events = new List<MacroEvent>
            {
                new() { TimeMs = 0, Type = MacroEventType.MouseMove, X = -100, Y = 200 },
                new() { TimeMs = 12.3456, Type = MacroEventType.MouseDown, X = -100, Y = 200, Button = MouseButtonKind.X1 },
                new() { TimeMs = 40, Type = MacroEventType.MouseUp, X = -100, Y = 200, Button = MouseButtonKind.X1 },
                new() { TimeMs = 50.5, Type = MacroEventType.MouseWheel, X = 10, Y = 20, WheelDelta = 240, Horizontal = true },
                new() { TimeMs = 60, Type = MacroEventType.KeyDown, VirtualKey = 0xA2, ScanCode = 0x1D, Extended = false },
                new() { TimeMs = 90, Type = MacroEventType.KeyUp, VirtualKey = 0xA2, ScanCode = 0x1D, Extended = false }
            },
            DurationMs = 90
        };

        string json = MacroSerializer.Serialize(macro);
        Assert.True(json.Contains("\"format\": \"clickflow.macro\""), "应包含 format 标识");
        Assert.True(json.Contains("中文录制 · 测试"), "中文名称不应被转义");
        Assert.True(json.Contains("\"type\":\"keyDown\""), "应包含键盘事件");
        Assert.True(json.Contains("\"t\":12.346"), "时间应保留 3 位小数");

        var parsed = MacroSerializer.Parse(json);
        Assert.Equal(macro.Name, parsed.Name, "名称");
        Assert.Equal(macro.Events.Count, parsed.Events.Count, "事件数");
        Assert.Equal(90.0, parsed.DurationMs, "时长");
        Assert.Equal(new ScreenRect(-1920, 0, 4480, 1600), parsed.VirtualScreen, "虚拟屏幕");
        Assert.Equal(MouseButtonKind.X1, parsed.Events[1].Button, "侧键");
        Assert.Equal(12.346, parsed.Events[1].TimeMs, "时间精度");
        Assert.True(parsed.Events[3].Horizontal, "横向滚轮");
        Assert.Equal(240, parsed.Events[3].WheelDelta, "滚轮增量");
        Assert.Equal(0xA2, parsed.Events[4].VirtualKey, "虚拟键");
        Assert.Equal(0x1D, parsed.Events[4].ScanCode, "扫描码");

        // 声明时长与事件不一致时，以最后一个事件时间为准
        string mismatch = json.Replace("\"durationMs\": 90", "\"durationMs\": 99999");
        Assert.Equal(90.0, MacroSerializer.Parse(mismatch).DurationMs, "时长应以事件为准");

        // 文件保存/读取
        string dir = Path.Combine(Path.GetTempPath(), "clickflow-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "roundtrip.clickflow.json");
            MacroSerializer.Save(macro, path);
            var loaded = MacroSerializer.Load(path);
            Assert.Equal(6, loaded.EventCount, "文件读取事件数");
            Assert.Equal("中文录制 · 测试", loaded.Name, "文件读取名称");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }

        const string valid = """
        {"format":"clickflow.macro","version":1,"name":"t","events":[
          {"t":0,"type":"move","x":10,"y":20},
          {"t":5.5,"type":"down","button":"left","x":10,"y":20},
          {"t":9,"type":"up","button":"left","x":10,"y":20},
          {"t":12,"type":"wheel","x":10,"y":20,"delta":-120,"horizontal":true},
          {"t":20,"type":"keyDown","vk":65,"scan":30,"ext":false},
          {"t":30,"type":"keyUp","vk":65,"scan":30,"ext":false}
        ]}
        """;
        var ok = MacroSerializer.Parse(valid);
        Assert.Equal(30.0, ok.DurationMs, "有效 JSON 时长");
        Assert.Equal(6, ok.EventCount, "有效 JSON 事件数");

        Assert.Throws<MacroFormatException>(() => MacroSerializer.Parse(""), "空字符串");
        Assert.Throws<MacroFormatException>(() => MacroSerializer.Parse("{ not json"), "非法 JSON");
        Assert.Throws<MacroFormatException>(() => MacroSerializer.Parse("[]"), "根节点非对象");
        Assert.Throws<MacroFormatException>(() => MacroSerializer.Parse(valid.Replace("clickflow.macro", "other.macro")), "错误 format");
        Assert.Throws<MacroFormatException>(() => MacroSerializer.Parse(valid.Replace("\"version\":1", "\"version\":2")), "更高版本");
        Assert.Throws<MacroFormatException>(() => MacroSerializer.Parse(valid.Replace("\"t\":9", "\"t\":4")), "时间倒序");
        Assert.Throws<MacroFormatException>(() => MacroSerializer.Parse(valid.Replace("\"t\":-3", "\"t\":3").Replace("\"t\":0", "\"t\":-3")), "负时间戳");
        Assert.Throws<MacroFormatException>(() => MacroSerializer.Parse(valid.Replace("\"type\":\"move\"", "\"type\":\"teleport\"")), "未知类型");
        Assert.Throws<MacroFormatException>(() => MacroSerializer.Parse(valid.Replace("\"button\":\"left\"", "\"button\":\"thumb\"")), "无效按键");
        Assert.Throws<MacroFormatException>(() => MacroSerializer.Parse(valid.Replace(",\"x\":10,\"y\":20", "")), "缺少坐标");
        Assert.Throws<MacroFormatException>(() => MacroSerializer.Parse(valid.Replace("\"vk\":65", "\"vk\":999")), "无效虚拟键");
        Assert.Throws<MacroFormatException>(() => MacroSerializer.Parse("""{"format":"clickflow.macro","version":1,"events":[]}"""), "空事件列表");
        Assert.Throws<MacroFormatException>(() => MacroSerializer.Parse("""{"format":"clickflow.macro","version":1,"events":{}}"""), "events 非数组");
        Assert.Throws<MacroFormatException>(() => MacroSerializer.Parse(valid.Replace("\"t\":5.5", "\"t\":\"abc\"")), "时间戳非数字");
    }

    private static void TestSettings()
    {
        var defaults = HotkeySettings.Defaults();
        Assert.Equal(0, defaults.Validate().Count, "默认快捷键应有效");
        Assert.Equal("F6", HotkeyNames.ForVirtualKey(defaults.ClickerToggle), "F6 名称");
        Assert.Equal("F12", HotkeyNames.ForVirtualKey(0x7B), "F12 名称");
        Assert.Equal("F10", HotkeyNames.ForVirtualKey(defaults.TranslateSelection), "划词翻译默认 F10");
        Assert.Equal(0x79, defaults.TranslateSelection, "划词翻译默认虚拟键");

        var dup = new HotkeySettings { ClickerToggle = 0x76, RecordToggle = 0x76 };
        Assert.True(dup.Validate().Count > 0, "重复快捷键应无效");
        var bad = new HotkeySettings { PauseResume = 0x11 };
        Assert.True(bad.Validate().Count > 0, "纯修饰键不能作为主键");
        var badTranslate = new HotkeySettings { TranslateSelection = 0x1B };
        Assert.True(badTranslate.Validate().Count > 0, "Esc 不能作为主键");
        var dupTranslate = new HotkeySettings { ClickerToggle = 0x79 };
        Assert.True(dupTranslate.Validate().Count > 0, "划词翻译与其它快捷键重复应无效");

        // 任意按键与 Ctrl / Alt / Shift 组合都可以绑定，不再限于 F1–F12
        var custom = new HotkeySettings();
        custom.SetBinding(HotkeyKind.ClickerToggle, new HotkeyBinding(0x41, HotkeyModifiers.Control | HotkeyModifiers.Shift)); // Ctrl+Shift+A
        custom.SetBinding(HotkeyKind.TranslateSelection, new HotkeyBinding(0xC0, HotkeyModifiers.Control)); // Ctrl+`
        Assert.Equal(0, custom.Validate().Count, "字母 / 符号键与修饰键组合应有效: " + string.Join(";", custom.Validate()));
        Assert.Equal(new HotkeyBinding(0x41, HotkeyModifiers.Control | HotkeyModifiers.Shift), custom.GetBinding(HotkeyKind.ClickerToggle), "读取绑定");
        Assert.Equal("Ctrl+Shift+A", HotkeyNames.Describe(custom.GetBinding(HotkeyKind.ClickerToggle)), "组合键显示名");
        Assert.Equal("Ctrl+`", HotkeyNames.Describe(custom.GetBinding(HotkeyKind.TranslateSelection)), "符号键显示名");
        Assert.Equal("5", HotkeyNames.ForVirtualKey(0x35), "数字键名称");
        Assert.Equal("Num7", HotkeyNames.ForVirtualKey(0x67), "小键盘名称");
        Assert.Equal("Space", HotkeyNames.ForVirtualKey(0x20), "空格键名称");
        Assert.True(HotkeyNames.NeedsModifierWarning(0x41, HotkeyModifiers.None), "单个普通按键应提示会拦截输入");
        Assert.False(HotkeyNames.NeedsModifierWarning(0x41, HotkeyModifiers.Control), "带修饰键不提示");
        Assert.False(HotkeyNames.NeedsModifierWarning(0x76, HotkeyModifiers.None), "单个功能键不提示");

        // 同一主键配不同修饰键可以同时绑定；同主键同修饰键才是冲突
        var combos = new HotkeySettings();
        combos.SetBinding(HotkeyKind.ClickerToggle, new HotkeyBinding(0x54, HotkeyModifiers.Control)); // Ctrl+T
        combos.SetBinding(HotkeyKind.RecordToggle, new HotkeyBinding(0x54, HotkeyModifiers.Control | HotkeyModifiers.Shift)); // Ctrl+Shift+T
        combos.SetBinding(HotkeyKind.PlaybackToggle, new HotkeyBinding(0x54, HotkeyModifiers.None)); // T
        Assert.Equal(0, combos.Validate().Count, "主键相同但修饰键不同不冲突");
        var comboDup = new HotkeySettings { RecordToggle = 0x75, RecordToggleModifiers = (int)HotkeyModifiers.Control, ClickerToggle = 0x75, ClickerToggleModifiers = (int)HotkeyModifiers.Control };
        Assert.True(comboDup.Validate().Count > 0, "相同主键与修饰键重复应无效");
        Assert.True(comboDup.Clone().GetBinding(HotkeyKind.RecordToggle).Modifiers == HotkeyModifiers.Control, "克隆保留修饰键");
        Assert.False(HotkeySettings.IsBindableKey(0x11), "Ctrl 不可绑定");
        Assert.False(HotkeySettings.IsBindableKey(0x5B), "Win 不可绑定");
        Assert.False(HotkeySettings.IsBindableKey(0x1B), "Esc 不可绑定");
        Assert.False(HotkeySettings.IsBindableKey(0x02), "鼠标右键不可绑定");
        Assert.True(HotkeySettings.IsBindableKey(0x41), "字母键可绑定");
        Assert.True(HotkeySettings.IsBindableKey(0x25), "方向键可绑定");

        var settings = new AppSettings
        {
            Hotkeys = new HotkeySettings
            {
                ClickerToggle = 0x70, RecordToggle = 0x71, PlaybackToggle = 0x72, PauseResume = 0x73,
                ClickerToggleModifiers = (int)(HotkeyModifiers.Control | HotkeyModifiers.Alt)
            },
            MinimizeOnStart = false,
            ShowHud = false
        };
        string dir = Path.Combine(Path.GetTempPath(), "clickflow-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "settings.json");
            SettingsStore.Save(settings, path);
            var loaded = SettingsStore.Load(path);
            Assert.Equal(0x70, loaded.Hotkeys.ClickerToggle, "连点快捷键");
            Assert.Equal(0x73, loaded.Hotkeys.PauseResume, "暂停快捷键");
            Assert.Equal(new HotkeyBinding(0x70, HotkeyModifiers.Control | HotkeyModifiers.Alt), loaded.Hotkeys.GetBinding(HotkeyKind.ClickerToggle), "修饰键组合随设置保存与加载");
            Assert.Equal(0, loaded.Hotkeys.Validate().Count, "加载后的任意键绑定有效");
            Assert.False(loaded.MinimizeOnStart, "MinimizeOnStart");
            Assert.False(loaded.ShowHud, "ShowHud");

            File.WriteAllText(path, "{ broken");
            var fallback = SettingsStore.Load(path);
            Assert.Equal(0x75, fallback.Hotkeys.ClickerToggle, "损坏配置应回退默认值");

            File.WriteAllText(path, """{"Hotkeys":{"ClickerToggle":70,"RecordToggle":70,"PlaybackToggle":72,"PauseResume":73}}""");
            var normalized = SettingsStore.Load(path);
            Assert.Equal(0x75, normalized.Hotkeys.ClickerToggle, "非法重复快捷键应回退默认值");
            Assert.Equal(0x79, normalized.Hotkeys.TranslateSelection, "前四个快捷键回退后划词翻译仍为 F10");

            // 旧版配置（没有 TranslateSelection）中用户已把 F10 分配给其他功能：保留用户按键，划词翻译自动换一个空闲功能键
            File.WriteAllText(path, """{"Hotkeys":{"ClickerToggle":112,"RecordToggle":113,"PlaybackToggle":114,"PauseResume":121}}""");
            var legacyF10 = SettingsStore.Load(path);
            Assert.Equal(0x70, legacyF10.Hotkeys.ClickerToggle, "旧配置连点快捷键保留");
            Assert.Equal(121, legacyF10.Hotkeys.PauseResume, "旧配置暂停键 F10 保留");
            Assert.Equal(0x7A, legacyF10.Hotkeys.TranslateSelection, "划词翻译自动改用空闲的 F11");
            Assert.Equal(0, legacyF10.Hotkeys.Validate().Count, "迁移后的快捷键全部有效且不重复");

            // 划词翻译本身配置非法：只修复它，不影响前四个快捷键
            File.WriteAllText(path, """{"Hotkeys":{"ClickerToggle":112,"RecordToggle":113,"PlaybackToggle":114,"PauseResume":115,"TranslateSelection":17}}""");
            var invalidTranslate = SettingsStore.Load(path);
            Assert.Equal(0x70, invalidTranslate.Hotkeys.ClickerToggle, "非法划词键不重置用户其它快捷键");
            Assert.Equal(0x79, invalidTranslate.Hotkeys.TranslateSelection, "非法划词键（修饰键）回退为 F10");
            Assert.Equal(0, invalidTranslate.Hotkeys.Validate().Count, "修复后快捷键有效");

            // 用户显式设置的合法划词快捷键（含非功能键组合）保持不变
            File.WriteAllText(path, """{"Hotkeys":{"ClickerToggle":112,"RecordToggle":113,"PlaybackToggle":114,"PauseResume":115,"TranslateSelection":123}}""");
            var customTranslate = SettingsStore.Load(path);
            Assert.Equal(123, customTranslate.Hotkeys.TranslateSelection, "自定义划词键 F12 保留");

            File.WriteAllText(path, """{"Hotkeys":{"ClickerToggle":84,"ClickerToggleModifiers":3,"RecordToggle":85,"PlaybackToggle":86,"PauseResume":87,"TranslateSelection":67,"TranslateSelectionModifiers":2}}""");
            var combosLoaded = SettingsStore.Load(path);
            Assert.Equal(new HotkeyBinding(0x54, HotkeyModifiers.Control | HotkeyModifiers.Alt), combosLoaded.Hotkeys.GetBinding(HotkeyKind.ClickerToggle), "加载组合键 Ctrl+Alt+T");
            Assert.Equal(new HotkeyBinding(0x43, HotkeyModifiers.Alt), combosLoaded.Hotkeys.GetBinding(HotkeyKind.TranslateSelection), "加载组合键 Alt+C");
            Assert.Equal("Ctrl+Alt+T", HotkeyNames.Describe(combosLoaded.Hotkeys.GetBinding(HotkeyKind.ClickerToggle)), "组合键描述");
            Assert.Equal(0, combosLoaded.Hotkeys.Validate().Count, "组合键配置有效");

            // 旧版 JSON 没有修饰键字段：按无修饰键加载，不影响原有单键绑定
            File.WriteAllText(path, """{"Hotkeys":{"ClickerToggle":65,"RecordToggle":66,"PlaybackToggle":67,"PauseResume":68,"TranslateSelection":70}}""");
            var letters = SettingsStore.Load(path);
            Assert.Equal(new HotkeyBinding(0x41, HotkeyModifiers.None), letters.Hotkeys.GetBinding(HotkeyKind.ClickerToggle), "旧格式字母主键按无修饰键加载");
            Assert.Equal("A", HotkeyNames.ForVirtualKey(letters.Hotkeys.ClickerToggle), "字母键显示名");
            Assert.Equal(0, letters.Hotkeys.Validate().Count, "字母单键配置有效");

            var missing = SettingsStore.Load(Path.Combine(dir, "missing.json"));
            Assert.Equal(0, missing.Hotkeys.Validate().Count, "缺失文件返回默认设置");
            Assert.Equal("F10", HotkeyNames.ForVirtualKey(missing.Hotkeys.TranslateSelection), "默认设置划词键为 F10");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void TestRecentFiles()
    {
        var fresh = AppSettings.Defaults();
        Assert.Equal(0, fresh.RecentFiles.Count, "默认最近文件为空");

        fresh.TouchRecentMacro(@"C:\macros\a.clickflow.json", "宏 A");
        fresh.TouchRecentMacro(@"C:\macros\b.clickflow.json", "");
        fresh.TouchRecentMacro(@"C:\macros\c.clickflow.json", "  宏 C  ");
        Assert.Equal(3, fresh.RecentFiles.Count, "最近文件数量");
        Assert.Equal(@"C:\macros\c.clickflow.json", fresh.RecentFiles[0].Path, "最新文件排最前");
        Assert.Equal("宏 C", fresh.RecentFiles[0].Name, "名称去除首尾空白");
        Assert.Equal("b.clickflow.json", fresh.RecentFiles[1].Name, "空名称回退为文件名");

        fresh.TouchRecentMacro(@"c:\MACROS\A.clickflow.json", "宏 A 改名");
        Assert.Equal(3, fresh.RecentFiles.Count, "重复路径不新增条目");
        Assert.Equal(@"c:\MACROS\A.clickflow.json", fresh.RecentFiles[0].Path, "重复路径移到最前");
        Assert.Equal("宏 A 改名", fresh.RecentFiles[0].Name, "重复路径使用新名称");

        for (int i = 0; i < 12; i++)
            fresh.TouchRecentMacro($@"C:\macros\many-{i}.clickflow.json", $"宏 {i}");
        Assert.Equal(AppSettings.MaxRecentFiles, fresh.RecentFiles.Count, "最近文件数量上限");
        Assert.Equal(@"C:\macros\many-11.clickflow.json", fresh.RecentFiles[0].Path, "封顶后最新文件保留");
        Assert.Equal(@"C:\macros\many-4.clickflow.json", fresh.RecentFiles[^1].Path, "封顶后最早文件被丢弃");

        Assert.True(fresh.RemoveRecentMacro(@"C:\MACROS\MANY-5.clickflow.json"), "按路径忽略大小写移除");
        Assert.False(fresh.RemoveRecentMacro(@"C:\macros\missing.clickflow.json"), "移除不存在的条目返回 false");
        Assert.Equal(AppSettings.MaxRecentFiles - 1, fresh.RecentFiles.Count, "移除后数量减少");

        fresh.TouchRecentMacro("   ", "空路径");
        Assert.Equal(AppSettings.MaxRecentFiles - 1, fresh.RecentFiles.Count, "空路径被忽略");

        var clone = fresh.Clone();
        clone.TouchRecentMacro(@"C:\macros\clone-only.clickflow.json", "克隆");
        Assert.Equal(AppSettings.MaxRecentFiles - 1, fresh.RecentFiles.Count, "克隆修改不影响原对象");
        Assert.Equal(@"C:\macros\clone-only.clickflow.json", clone.RecentFiles[0].Path, "克隆包含最近文件");
        Assert.True(!ReferenceEquals(fresh.RecentFiles[0], clone.RecentFiles[0]), "克隆条目为独立对象");

        string dir = Path.Combine(Path.GetTempPath(), "clickflow-recent-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "settings.json");
            var settings = new AppSettings();
            settings.TouchRecentMacro(@"C:\macros\x.clickflow.json", "宏 X");
            settings.TouchRecentMacro(@"C:\macros\y.clickflow.json", "宏 Y");
            SettingsStore.Save(settings, path);
            var loaded = SettingsStore.Load(path);
            Assert.Equal(2, loaded.RecentFiles.Count, "设置往返保留最近文件");
            Assert.Equal("宏 Y", loaded.RecentFiles[0].Name, "设置往返保留顺序与名称");

            File.WriteAllText(path, """
                {"RecentFiles":[null,{"Path":"  ","Name":"空"},{"Path":"C:\\m\\a.json","Name":""},{"Path":"C:\\m\\A.json","Name":"重复"},{"Path":"C:\\m\\b.json","Name":"B"},{"Path":"C:\\m\\c.json"},{"Path":"C:\\m\\d.json"},{"Path":"C:\\m\\e.json"},{"Path":"C:\\m\\f.json"},{"Path":"C:\\m\\g.json"},{"Path":"C:\\m\\h.json"},{"Path":"C:\\m\\i.json"},{"Path":"C:\\m\\j.json"}]}
                """);
            var cleaned = SettingsStore.Load(path);
            Assert.Equal(AppSettings.MaxRecentFiles, cleaned.RecentFiles.Count, "加载时去重并封顶");
            Assert.Equal(@"C:\m\a.json", cleaned.RecentFiles[0].Path, "重复路径保留首个");
            Assert.Equal("a.json", cleaned.RecentFiles[0].Name, "缺失名称回退为文件名");

            File.WriteAllText(path, """{"Hotkeys":{"ClickerToggle":112,"RecordToggle":113,"PlaybackToggle":114,"PauseResume":115}}""");
            var legacy = SettingsStore.Load(path);
            Assert.Equal(0, legacy.RecentFiles.Count, "旧版设置缺少最近文件字段时为空列表");
            Assert.Equal(0x70, legacy.Hotkeys.ClickerToggle, "旧版设置快捷键仍有效");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void CreateSamplePdf(string path, string text)
    {
        var builder = new PdfWriter.PdfDocumentBuilder();
        var page = builder.AddPage(595, 842);
        var font = builder.AddStandard14Font(PdfFonts.Standard14Font.Helvetica);
        page.AddText(text, 12, new PdfCore.PdfPoint(50, 700), font);
        File.WriteAllBytes(path, builder.Build());
    }

    private static void CreateMinimalPptx(string path, string text)
    {
        if (File.Exists(path)) File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);

        void Add(string name, string xml)
        {
            var entry = zip.CreateEntry(name);
            using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
            writer.Write(xml);
        }

        Add("[Content_Types].xml", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/ppt/presentation.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.presentation.main+xml"/><Override PartName="/ppt/slides/slide1.xml" ContentType="application/vnd.openxmlformats-officedocument.presentationml.slide+xml"/></Types>""");
        Add("_rels/.rels", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="ppt/presentation.xml"/></Relationships>""");
        Add("ppt/presentation.xml", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><p:presentation xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><p:sldIdLst><p:sldId id="256" r:id="rId1"/></p:sldIdLst><p:sldSz cx="12192000" cy="6858000"/><p:notesSz cx="6858000" cy="9144000"/></p:presentation>""");
        Add("ppt/_rels/presentation.xml.rels", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/slide" Target="slides/slide1.xml"/></Relationships>""");
        Add("ppt/slides/slide1.xml", """<?xml version="1.0" encoding="UTF-8" standalone="yes"?><p:sld xmlns:p="http://schemas.openxmlformats.org/presentationml/2006/main" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main"><p:cSld><p:spTree><p:nvGrpSpPr><p:cNvPr id="1" name=""/><p:cNvGrpSpPr/><p:nvPr/></p:nvGrpSpPr><p:grpSpPr/><p:sp><p:nvSpPr><p:cNvPr id="2" name="标题"/><p:cNvSpPr/><p:nvPr/></p:nvSpPr><p:spPr/><p:txBody><a:bodyPr/><a:lstStyle/><a:p><a:r><a:t>""" + text + """</a:t></a:r></a:p></p:txBody></p:sp></p:spTree></p:cSld></p:sld>""");
    }

    private static void TestDocumentExtraction()
    {
        string dir = Path.Combine(Path.GetTempPath(), "clickflow-extract-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string docx = Path.Combine(dir, "报告.docx");
            using (var doc = WordprocessingDocument.Create(docx, WordprocessingDocumentType.Document))
            {
                var main = doc.AddMainDocumentPart();
                main.Document = new W.Document(new W.Body(
                    new W.Paragraph(new W.Run(new W.Text("项目")), new W.Run(new W.Text("验收")), new W.Run(new W.Text("报告"))),
                    new W.Paragraph(new W.Run(new W.Text("交付清单与预算表")))));
                main.Document.Save();
            }
            var r = DocumentExtractor.Extract(docx);
            Assert.Equal(SearchExtractStatus.Ok, r.Status, "docx 状态");
            Assert.True(r.Text.Contains("项目验收报告"), "docx 段落内 run 连续拼接: " + r.Text);
            Assert.True(r.Text.Contains("交付清单与预算表"), "docx 段落文字");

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
            Assert.Equal(SearchExtractStatus.Ok, r.Status, "xlsx 状态 " + r.Error);
            Assert.True(r.Text.Contains("季度预算表") && r.Text.Contains("2027"), "xlsx 共享字符串与数值: " + r.Text);

            string pptx = Path.Combine(dir, "路线图.pptx");
            CreateMinimalPptx(pptx, "产品路线图与发布计划");
            r = DocumentExtractor.Extract(pptx);
            Assert.Equal(SearchExtractStatus.Ok, r.Status, "pptx 状态 " + r.Error);
            Assert.True(r.Text.Contains("产品路线图与发布计划"), "pptx 幻灯片文字: " + r.Text);

            string pdf = Path.Combine(dir, "sample.pdf");
            CreateSamplePdf(pdf, "ClickFlow PDF full text sample 2027");
            r = DocumentExtractor.Extract(pdf);
            Assert.Equal(SearchExtractStatus.Ok, r.Status, "pdf 状态 " + r.Error);
            Assert.True(r.Text.Contains("ClickFlow PDF full text sample"), "pdf 文本: " + r.Text);

            string md = Path.Combine(dir, "笔记.md");
            File.WriteAllText(md, "# 标题\n\n本季度  目标：\n完成全文搜索。", new UTF8Encoding(false));
            r = DocumentExtractor.Extract(md);
            Assert.Equal(SearchExtractStatus.Ok, r.Status, "md 状态");
            Assert.Equal("标题 本季度 目标： 完成全文搜索。", r.Text, "空白归一化");

            string gbk = Path.Combine(dir, "国标.txt");
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            File.WriteAllBytes(gbk, Encoding.GetEncoding("GB18030").GetBytes("国标编码文本测试"));
            r = DocumentExtractor.Extract(gbk);
            Assert.Equal("国标编码文本测试", r.Text, "GBK 文本自动识别");

            string empty = Path.Combine(dir, "empty.txt");
            File.WriteAllText(empty, "");
            Assert.Equal(SearchExtractStatus.NoText, DocumentExtractor.Extract(empty).Status, "空文件 NoText");

            string blank = Path.Combine(dir, "blank.md");
            File.WriteAllText(blank, "   \n\t  ");
            Assert.Equal(SearchExtractStatus.NoText, DocumentExtractor.Extract(blank).Status, "纯空白 NoText");

            string badDocx = Path.Combine(dir, "broken.docx");
            File.WriteAllText(badDocx, "not a zip");
            r = DocumentExtractor.Extract(badDocx);
            Assert.Equal(SearchExtractStatus.Failed, r.Status, "损坏 docx 失败");
            Assert.True(!string.IsNullOrWhiteSpace(r.Error), "损坏 docx 带错误信息");

            string legacy = Path.Combine(dir, "旧合同.doc");
            File.WriteAllText(legacy, "legacy placeholder");
            r = DocumentExtractor.Extract(legacy);
            Assert.Equal(SearchExtractStatus.Failed, r.Status, "无旧版提取器时失败");
            Assert.True(r.Error != null && r.Error.Contains("Office"), "旧版格式错误提示");
            r = DocumentExtractor.Extract(legacy, (path, ext) => new LegacyExtractionResult(true, "旧版合同正文 甲方乙方", null));
            Assert.Equal(SearchExtractStatus.Ok, r.Status, "注入旧版提取器成功");
            Assert.True(r.Text.Contains("旧版合同正文"), "旧版提取文本");
            r = DocumentExtractor.Extract(legacy, (path, ext) => new LegacyExtractionResult(true, "   ", null));
            Assert.Equal(SearchExtractStatus.NoText, r.Status, "旧版提取空白视为 NoText");
            r = DocumentExtractor.Extract(legacy, (path, ext) => new LegacyExtractionResult(false, null, "未安装 Word"));
            Assert.Equal(SearchExtractStatus.Failed, r.Status, "旧版提取失败");
            Assert.Equal("未安装 Word", r.Error, "旧版失败原因");

            Assert.False(SearchDocumentTypes.TryGetKind("a.exe", out _), "不支持的扩展名");

            string longText = Path.Combine(dir, "long.txt");
            File.WriteAllText(longText, new string('字', SearchDocumentTypes.MaxCharsPerDocument + 500));
            r = DocumentExtractor.Extract(longText);
            Assert.Equal(SearchDocumentTypes.MaxCharsPerDocument, r.Text.Length, "超长文档截断");

            Assert.Equal("a b c d", DocumentExtractor.NormalizeText("a\u0000b\u200Bc\u3000d"), "控制字符与零宽字符归一化");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void TestSearchIndex()
    {
        string root = Path.Combine(Path.GetTempPath(), "clickflow-search-tests-" + Guid.NewGuid().ToString("N"));
        string docsDir = Path.Combine(root, "docs");
        string subDir = Path.Combine(docsDir, "sub");
        string otherDir = Path.Combine(root, "other");
        string storeDir = Path.Combine(root, "index");
        Directory.CreateDirectory(subDir);
        Directory.CreateDirectory(otherDir);
        try
        {
            File.WriteAllText(Path.Combine(docsDir, "a.txt"), "ClickFlow 项目验收报告：本次交付包含连点器与录制回放功能。", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(subDir, "b.md"), "# 季度计划\n\n本季度完成 **全文搜索** 功能，并补充 PDF 解析。另见 ClickFlow 发布说明。", new UTF8Encoding(false));
            CreateSamplePdf(Path.Combine(docsDir, "c.pdf"), "ClickFlow pdf body sample");
            File.WriteAllText(Path.Combine(docsDir, "legacy.doc"), "placeholder");
            File.WriteAllText(Path.Combine(docsDir, "empty.txt"), "");
            File.WriteAllText(Path.Combine(docsDir, "broken.docx"), "not a zip file");
            File.WriteAllText(Path.Combine(docsDir, "ignored.bin"), "ClickFlow 不应被索引");
            File.WriteAllText(Path.Combine(docsDir, "报告模板.txt"), "这里没有那个词。", new UTF8Encoding(false));
            File.WriteAllText(Path.Combine(otherDir, "d.txt"), "独立目录里的文档，包含协同办公。", new UTF8Encoding(false));

            var folders = new List<string> { docsDir, otherDir };
            var store = new SearchIndexStore(storeDir);
            var legacy = new LegacyTextExtractor((path, ext) => Path.GetFileName(path) == "legacy.doc"
                ? new LegacyExtractionResult(true, "旧版合同：甲方与乙方约定验收标准 ClickFlow", null)
                : new LegacyExtractionResult(false, null, "未知旧版文件"));
            var indexer = new SearchIndexer(store, () => folders, legacy);

            var progress = new List<SearchIndexProgress>();
            var snapshot = indexer.RefreshAsync(rebuild: true, p => progress.Add(p)).GetAwaiter().GetResult();
            Assert.Equal(6, snapshot.Documents.Count, "索引文档数");
            Assert.Equal(1, snapshot.NoTextCount, "无文字文档数");
            Assert.Equal(1, snapshot.FailedCount, "解析失败数");
            Assert.Equal(6, indexer.CurrentSnapshot.Documents.Count, "当前快照");
            Assert.True(progress.Count >= 2 && progress[0].Scanning, "进度事件包含扫描阶段");
            Assert.True(progress.Any(p => p.ToExtract == 8), "首次需解析 8 个文件");
            Assert.False(progress.Any(p => p.CurrentFile != null && p.CurrentFile.EndsWith("ignored.bin")), "不支持的扩展名不解析");

            SearchOutcome Q(string q) => SearchEngine.Search(snapshot, q);

            var hit = Q("ClickFlow");
            Assert.Equal(4, hit.TotalMatched, "ClickFlow 命中 4 个文档");
            Assert.Equal(0, Q("不存在词").TotalMatched, "无结果");

            hit = Q("clickflow 验收");
            Assert.Equal(2, hit.TotalMatched, "多关键词 AND 且不区分大小写");
            Assert.True(hit.Hits.All(h => h.Document.Name is "a.txt" or "legacy.doc"), "AND 命中集合");

            hit = Q("全文搜索");
            Assert.Equal(1, hit.TotalMatched, "中文子串命中");
            var seg = hit.Hits[0].Segments;
            Assert.True(seg.Any(s => s.IsMatch && s.Text == "全文搜索"), "摘要高亮片段");
            Assert.Equal(string.Concat(seg.Select(s => s.Text)), hit.Hits[0].SnippetText, "片段拼回摘要");

            Assert.Equal(0, Q("\"季度 功能\"").TotalMatched, "引号短语不相邻不命中");
            Assert.Equal(1, Q("季度 功能").TotalMatched, "非短语多词分别命中");
            Assert.Equal(1, Q("\"本季度完成\"").TotalMatched, "引号短语连续命中");

            hit = Q("模板");
            Assert.Equal(1, hit.TotalMatched, "文件名命中");
            Assert.True(hit.Hits[0].MatchedInFileNameOnly, "文件名命中标记");
            Assert.Equal(0, hit.Hits[0].MatchCount, "文件名命中内容次数为 0");
            Assert.Equal(0, hit.Hits[0].Segments.Count, "文件名命中的文档摘要为空");

            hit = Q("办公");
            Assert.Equal(1, hit.TotalMatched, "第二目录文档命中");
            Assert.Equal("d.txt", hit.Hits[0].Document.Name, "命中文档名");
            Assert.Equal(otherDir, hit.Hits[0].Document.Folder, "文档所在目录");

            string longDoc = Path.Combine(otherDir, "long.txt");
            File.WriteAllText(longDoc, new string('甲', 300) + "关键目标" + new string('乙', 300), new UTF8Encoding(false));
            snapshot = indexer.RefreshAsync().GetAwaiter().GetResult();
            hit = SearchEngine.Search(snapshot, "关键目标");
            Assert.Equal(1, hit.TotalMatched, "长文档命中");
            var longHit = hit.Hits[0];
            Assert.Equal("…", longHit.Segments[0].Text, "开头省略号");
            Assert.Equal("…", longHit.Segments[^1].Text, "结尾省略号");
            Assert.True(longHit.Segments.Any(s => s.IsMatch && s.Text == "关键目标"), "长文档高亮");
            Assert.InRange(longHit.SnippetText.Length, 100, 156, "摘要长度受窗口限制");

            var limited = SearchEngine.Search(snapshot, "ClickFlow", maxHits: 2);
            Assert.Equal(2, limited.Hits.Count, "maxHits 限制条数");
            Assert.Equal(4, limited.TotalMatched, "TotalMatched 不受 maxHits 影响");
            Assert.True(limited.Truncated, "Truncated 标记");

            var terms = SearchQuery.Parse("  ClickFlow   \"季度 计划\"  clickflow “中文 短语” ");
            Assert.Equal(3, terms.Count, "查询解析去重与短语");
            Assert.Equal("ClickFlow", terms[0], "首个关键词");
            Assert.Equal("季度 计划", terms[1], "英文引号短语保留空格");
            Assert.Equal("中文 短语", terms[2], "中文引号短语");
            Assert.Equal(0, SearchQuery.Parse("   ").Count, "空查询");
            Assert.Equal(0, SearchQuery.Parse("\"\"").Count, "空短语忽略");

            File.WriteAllText(Path.Combine(docsDir, "a.txt"), "ClickFlow 项目验收报告：新增增量更新标记。", new UTF8Encoding(false));
            File.Delete(Path.Combine(docsDir, "c.pdf"));
            File.WriteAllText(Path.Combine(otherDir, "new.txt"), "新增文件 增量更新标记", new UTF8Encoding(false));
            var progress2 = new List<SearchIndexProgress>();
            snapshot = indexer.RefreshAsync(rebuild: false, p => progress2.Add(p)).GetAwaiter().GetResult();
            var extractEvents = progress2.Where(p => !p.Scanning).ToList();
            Assert.True(extractEvents.Count > 0 && extractEvents.All(p => p.ToExtract == 2), "增量只解析变化的 2 个文件");
            Assert.Equal(7, snapshot.Documents.Count, "增量后文档数");
            Assert.Equal(0, SearchEngine.Search(snapshot, "pdf body").TotalMatched, "删除文件的旧内容不再命中");
            Assert.Equal(2, SearchEngine.Search(snapshot, "增量更新标记").TotalMatched, "修改与新增文件均可搜");
            Assert.Equal(0, SearchEngine.Search(snapshot, "交付包含连点器").TotalMatched, "修改前的旧内容不再命中");

            var progress3 = new List<SearchIndexProgress>();
            snapshot = indexer.RefreshAsync(false, p => progress3.Add(p)).GetAwaiter().GetResult();
            Assert.True(progress3.Where(p => !p.Scanning).All(p => p.ToExtract == 0), "无变化时不重新解析");

            folders.Remove(otherDir);
            snapshot = indexer.RefreshAsync().GetAwaiter().GetResult();
            Assert.Equal(0, SearchEngine.Search(snapshot, "协同办公").TotalMatched, "移除目录后不再命中");
            Assert.Equal(0, SearchEngine.Search(snapshot, "新增文件").TotalMatched, "移除目录内的新增文件也不再命中");
            Assert.Equal(4, snapshot.Documents.Count, "移除目录后剩余文档数");
            int contentFiles = Directory.GetFiles(store.ContentDirectory).Length;
            Assert.Equal(4, contentFiles, "孤立内容文件被清理");

            File.WriteAllText(store.IndexFilePath, "{ broken");
            var store2 = new SearchIndexStore(storeDir);
            var indexer2 = new SearchIndexer(store2, () => folders, legacy);
            var snapshot2 = indexer2.RefreshAsync().GetAwaiter().GetResult();
            Assert.Equal(4, snapshot2.Documents.Count, "索引文件损坏后重新解析");
            Assert.Equal(1, snapshot2.NoTextCount, "重建后 NoText 数");
            Assert.Equal(1, snapshot2.FailedCount, "重建后 Failed 数");

            var progress4 = new List<SearchIndexProgress>();
            snapshot2 = indexer2.RefreshAsync(rebuild: true, p => progress4.Add(p)).GetAwaiter().GetResult();
            Assert.Equal(4, snapshot2.Documents.Count, "全量重建文档数");
            Assert.True(progress4.Any(p => p.ToExtract == 6), "全量重建时解析全部 6 个文件");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static void TestSearchFolderSettings()
    {
        var settings = new AppSettings();
        Assert.Equal(0, settings.SearchFolders.Count, "默认搜索目录为空");
        Assert.False(settings.SearchFoldersInitialized, "默认未初始化标记");

        Assert.True(settings.AddSearchFolder(@"C:\Docs\"), "添加搜索目录");
        Assert.False(settings.AddSearchFolder(@"c:\docs"), "重复目录（忽略大小写与末尾分隔符）");
        Assert.True(settings.AddSearchFolder(@"D:\Work\项目\"), "添加第二个目录");
        Assert.Equal(@"C:\Docs", settings.SearchFolders[0], "目录规范化");
        Assert.Equal(@"D:\Work\项目", settings.SearchFolders[1], "第二个目录规范化");
        Assert.False(settings.AddSearchFolder("   "), "空白目录被忽略");

        var clone = settings.Clone();
        clone.SearchFoldersInitialized = true;
        clone.AddSearchFolder(@"E:\Extra");
        Assert.Equal(2, settings.SearchFolders.Count, "克隆修改不影响原对象");
        Assert.Equal(3, clone.SearchFolders.Count, "克隆包含搜索目录");
        Assert.False(settings.SearchFoldersInitialized, "克隆标记独立");

        Assert.True(settings.RemoveSearchFolder(@"c:/docs"), "移除目录忽略大小写与分隔符");
        Assert.False(settings.RemoveSearchFolder(@"C:\Docs"), "重复移除返回 false");
        Assert.Equal(1, settings.SearchFolders.Count, "移除后数量");
        Assert.Equal("D:\\Work\\项目", settings.SearchFolders[0], "剩余目录");

        // 连字符上限
        var many = new AppSettings();
        for (int i = 0; i < AppSettings.MaxSearchFolders + 5; i++)
            many.AddSearchFolder($@"C:\dir-{i}");
        Assert.Equal(AppSettings.MaxSearchFolders, many.SearchFolders.Count, "搜索目录数量上限");
        Assert.False(many.AddSearchFolder(@"C:\overflow"), "超过上限拒绝添加");

        string dir = Path.Combine(Path.GetTempPath(), "clickflow-search-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string path = Path.Combine(dir, "settings.json");
            settings.SearchFoldersInitialized = true;
            SettingsStore.Save(settings, path);
            var loaded = SettingsStore.Load(path);
            Assert.True(loaded.SearchFoldersInitialized, "设置往返保留初始化标记");
            Assert.Equal(1, loaded.SearchFolders.Count, "设置往返保留搜索目录");
            Assert.Equal("D:\\Work\\项目", loaded.SearchFolders[0], "设置往返目录路径");

            File.WriteAllText(path, """{"SearchFolders":[null,"  ","C:\\Docs\\","c:\\docs","D:\\X\\","bad\u0000path"],"SearchFoldersInitialized":true}""");
            var cleaned = SettingsStore.Load(path);
            Assert.Equal(2, cleaned.SearchFolders.Count, "加载时清洗重复与非法目录");
            Assert.Equal(@"C:\Docs", cleaned.SearchFolders[0], "清洗后保留首个规范化目录");
            Assert.True(cleaned.SearchFoldersInitialized, "清洗不影响初始化标记");

            File.WriteAllText(path, """{"MinimizeOnStart":true}""");
            var legacy = SettingsStore.Load(path);
            Assert.Equal(0, legacy.SearchFolders.Count, "旧版设置缺少搜索目录字段时为空");
            Assert.False(legacy.SearchFoldersInitialized, "旧版设置未初始化");

            string indexDir = AppPaths.ResolveSearchIndexDirectory(dir);
            Assert.Equal(Path.Combine(Path.GetFullPath(dir), "ClickFlow", "search-index"), indexDir, "索引目录解析");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static void TestAppPaths()
    {
        string root = Path.Combine(Path.GetTempPath(), "clickflow-paths-" + Guid.NewGuid().ToString("N"));
        try
        {
            // 发布版：exe 所在目录下的 recordings
            string dist = Path.Combine(root, "dist", "ClickFlow-win-x64");
            Directory.CreateDirectory(dist);
            Assert.Equal(Path.Combine(dist, "recordings"), AppPaths.ResolveRecordingsDirectory(dist), "发布目录");

            // 源码调试输出（bin/Debug）：使用构建输出目录下的 recordings，不再指向仓库根目录
            string devOut = Path.Combine(root, "src", "ClickFlow.App", "bin", "Debug", "net8.0-windows");
            Directory.CreateDirectory(devOut);
            Assert.Equal(Path.Combine(devOut, "recordings"), AppPaths.ResolveRecordingsDirectory(devOut), "Debug 输出目录");
            Assert.False(Directory.Exists(Path.Combine(root, "recordings")), "不应在仓库根目录创建 recordings");

            // 任意目录（如 bin/Release）：始终使用自身目录下的 recordings
            string devRelease = Path.Combine(root, "src", "ClickFlow.App", "bin", "Release", "net8.0-windows", "win-x64");
            Directory.CreateDirectory(devRelease);
            Assert.Equal(Path.Combine(devRelease, "recordings"), AppPaths.ResolveRecordingsDirectory(devRelease), "Release 输出目录");

            // 带末尾分隔符的目录同样规范化处理
            Assert.Equal(Path.Combine(dist, "recordings"), AppPaths.ResolveRecordingsDirectory(dist + Path.DirectorySeparatorChar), "末尾分隔符");

            // 默认目录不存在时自动创建
            string created = AppPaths.EnsureRecordingsDirectory();
            Assert.True(Directory.Exists(created), "默认 recordings 目录应存在");
            Assert.True(created.EndsWith("recordings", StringComparison.OrdinalIgnoreCase), "默认目录名应为 recordings");

            // 展示路径：位于默认目录内显示为 recordings\文件名
            string inside = Path.Combine(created, "demo.clickflow.json");
            Assert.Equal(Path.Combine("recordings", "demo.clickflow.json"), AppPaths.GetDisplayPath(inside), "默认目录内显示短路径");
            Assert.Equal(Path.Combine(root, "elsewhere.json"), AppPaths.GetDisplayPath(Path.Combine(root, "elsewhere.json")), "其他目录显示完整路径");
        }
        finally
        {
            try { Directory.Delete(root, true); } catch { }
        }
    }

    private static void TestMacroValidator()
    {
        var macro = new MacroRecording
        {
            Events = new List<MacroEvent>
            {
                new() { TimeMs = 0, Type = MacroEventType.MouseMove, X = 10, Y = 10 },
                new() { TimeMs = 1, Type = MacroEventType.KeyDown, VirtualKey = 65 },
                new() { TimeMs = 2, Type = MacroEventType.MouseDown, X = 3000, Y = 10, Button = MouseButtonKind.Left }
            }
        };
        var screen = new ScreenRect(0, 0, 2560, 1600);
        Assert.True(MacroValidator.TryFindOutOfScreenEvent(macro, screen, out int idx, out var bad), "应检测到越界事件");
        Assert.Equal(2, idx, "越界事件索引");
        Assert.Equal(3000, bad!.X, "越界 X");
        Assert.True(MacroValidator.ValidateForScreen(macro, screen) != null, "应返回错误描述");
        macro.Events.RemoveAt(2);
        Assert.False(MacroValidator.TryFindOutOfScreenEvent(macro, screen, out _, out _), "全部在屏幕内不应报错");
        Assert.True(MacroValidator.ValidateForScreen(macro, screen) == null, "屏幕内校验通过");
        var multi = new ScreenRect(-1920, 0, 4480, 1600);
        macro.Events.Add(new MacroEvent { TimeMs = 3, Type = MacroEventType.MouseUp, X = -100, Y = 10, Button = MouseButtonKind.Left });
        Assert.False(MacroValidator.TryFindOutOfScreenEvent(macro, multi, out _, out _), "多屏负坐标应有效");
    }

    private static void TestClickerCount()
    {
        var fake = new FakeInputSimulator();
        var engine = new ClickerEngine(fake);
        ClickerSummary? summary = null;
        using var done = new ManualResetEventSlim(false);
        engine.Finished += s => { summary = s; done.Set(); };

        engine.Start(new ClickerOptions
        {
            Button = MouseButtonKind.Right,
            PositionMode = ClickerPositionMode.Fixed,
            X = 123,
            Y = 456,
            IntervalMs = 20,
            LimitMode = ClickerLimitMode.Count,
            ClickCount = 25
        });
        Assert.True(done.Wait(5000), "连点应在 5 秒内完成");
        Assert.Equal(RunStopReason.Completed, summary!.Reason, "完成原因");
        Assert.Equal(25, summary.Clicks, "点击次数");
        Assert.Equal(RunState.Idle, engine.State, "结束后状态");

        var actions = fake.Actions;
        Assert.Equal(25 * 3, actions.Count, "每次点击应有 MoveTo/down/up 三个动作");
        for (int i = 0; i < 25; i++)
        {
            Assert.Equal(InputOp.MoveTo, actions[i * 3].Op, "动作顺序 MoveTo");
            Assert.Equal(123, actions[i * 3].X, "X 坐标");
            Assert.Equal(456, actions[i * 3].Y, "Y 坐标");
            Assert.Equal(InputOp.ButtonDown, actions[i * 3 + 1].Op, "动作顺序 down");
            Assert.Equal(MouseButtonKind.Right, actions[i * 3 + 1].Button, "右键");
            Assert.Equal(InputOp.ButtonUp, actions[i * 3 + 2].Op, "动作顺序 up");
        }

        var downs = fake.ActionsOf(InputOp.ButtonDown).Select(a => a.TimeMs).ToList();
        var intervals = new List<double>();
        for (int i = 1; i < downs.Count; i++) intervals.Add(downs[i] - downs[i - 1]);
        double mean = intervals.Average();
        double total = downs[^1] - downs[0];
        Assert.InRange(mean, 18.0, 22.0, "平均点击间隔");
        Assert.InRange(total, 460, 540, "25 次点击总时长（24 × 20ms = 480ms）");
        Assert.True(intervals.Max() < 45, $"最大间隔过大：{intervals.Max():0.0}ms");
    }

    private static void TestClickerCursor()
    {
        var fake = new FakeInputSimulator { Cursor = (777, 333) };
        var engine = new ClickerEngine(fake);
        ClickerSummary? summary = null;
        using var done = new ManualResetEventSlim(false);
        engine.Finished += s => { summary = s; done.Set(); };

        engine.Start(new ClickerOptions
        {
            PositionMode = ClickerPositionMode.Cursor,
            X = 1, Y = 1, // 光标模式应忽略固定坐标
            IntervalMs = 5,
            LimitMode = ClickerLimitMode.Count,
            ClickCount = 3
        });
        Assert.True(done.Wait(3000), "应完成");
        Assert.Equal(RunStopReason.Completed, summary!.Reason, "完成原因");
        Assert.Equal(3, summary.Clicks, "点击次数");
        Assert.True(fake.ActionsOf(InputOp.MoveTo).All(a => a.X == 777 && a.Y == 333), "应点击启动时的鼠标位置");
        Assert.True(fake.MoveCount >= 3, "应移动到光标位置");
    }

    private static void TestClickerDuration()
    {
        var fake = new FakeInputSimulator();
        var engine = new ClickerEngine(fake);
        ClickerSummary? summary = null;
        using var done = new ManualResetEventSlim(false);
        engine.Finished += s => { summary = s; done.Set(); };

        var sw = Stopwatch.StartNew();
        engine.Start(new ClickerOptions
        {
            PositionMode = ClickerPositionMode.Fixed,
            X = 10,
            Y = 20,
            IntervalMs = 40,
            LimitMode = ClickerLimitMode.Duration,
            DurationMs = 220
        });
        Assert.True(done.Wait(3000), "应按时长结束");
        sw.Stop();
        // 计划点击时刻：0, 40, 80, 120, 160, 200（6 次）；220ms 结束
        Assert.Equal(RunStopReason.Completed, summary!.Reason, "完成原因");
        Assert.Equal(6, summary.Clicks, "时长模式点击次数");
        Assert.InRange(summary.ElapsedMs, 200, 320, "时长模式活跃耗时");
        Assert.InRange(sw.ElapsedMilliseconds, 195, 500, "墙钟耗时");

        // 间隔大于时长时只点击一次，并持续到时长结束
        var fake2 = new FakeInputSimulator();
        var engine2 = new ClickerEngine(fake2);
        ClickerSummary? s2 = null;
        using var done2 = new ManualResetEventSlim(false);
        engine2.Finished += s => { s2 = s; done2.Set(); };
        engine2.Start(new ClickerOptions { IntervalMs = 500, LimitMode = ClickerLimitMode.Duration, DurationMs = 150 });
        Assert.True(done2.Wait(2000), "应完成");
        Assert.Equal(1, s2!.Clicks, "间隔大于时长只点一次");
        Assert.InRange(s2.ElapsedMs, 130, 260, "应持续到时长结束");
    }

    private static void TestClickerPauseStop()
    {
        // 暂停期间不点击，暂停时间不计入时长
        var fake = new FakeInputSimulator();
        var engine = new ClickerEngine(fake);
        ClickerSummary? summary = null;
        using var done = new ManualResetEventSlim(false);
        engine.Finished += s => { summary = s; done.Set(); };

        engine.Start(new ClickerOptions { IntervalMs = 25, LimitMode = ClickerLimitMode.Count, ClickCount = 8 });
        Assert.True(Assert.WaitUntil(() => engine.ClicksCompleted >= 2, 1000), "应开始点击");
        engine.Pause();
        Assert.Equal(RunState.Paused, engine.State, "状态应为暂停");
        int atPause = engine.ClicksCompleted;
        double elapsedAtPause = engine.ElapsedMs;
        Thread.Sleep(160);
        Assert.Equal(atPause, engine.ClicksCompleted, "暂停期间不应继续点击");
        Assert.InRange(engine.ElapsedMs - elapsedAtPause, 0, 5, "暂停期间活跃时间不应增长");
        engine.Resume();
        Assert.Equal(RunState.Running, engine.State, "恢复后状态");
        Assert.True(done.Wait(3000), "恢复后应完成");
        Assert.Equal(RunStopReason.Completed, summary!.Reason, "完成原因");
        Assert.Equal(8, summary.Clicks, "恢复后总次数");
        Assert.True(summary.ElapsedMs < 350, $"暂停时间不应计入活跃耗时（实际 {summary.ElapsedMs:0}ms）");

        // 暂停时停止
        var fake2 = new FakeInputSimulator();
        var engine2 = new ClickerEngine(fake2);
        ClickerSummary? s2 = null;
        using var done2 = new ManualResetEventSlim(false);
        engine2.Finished += s => { s2 = s; done2.Set(); };
        engine2.Start(new ClickerOptions { IntervalMs = 20, LimitMode = ClickerLimitMode.Count, ClickCount = 1000 });
        Assert.True(Assert.WaitUntil(() => engine2.ClicksCompleted >= 2, 1000), "应开始点击");
        engine2.Pause();
        Thread.Sleep(30);
        var sw = Stopwatch.StartNew();
        engine2.Stop();
        sw.Stop();
        Assert.True(done2.Wait(1000), "暂停状态下停止应立即结束");
        Assert.Equal(RunStopReason.Stopped, s2!.Reason, "停止原因");
        Assert.True(sw.ElapsedMilliseconds < 500, "Stop 应迅速返回");
        Assert.Equal(RunState.Idle, engine2.State, "停止后状态");
        int stoppedAt = engine2.ClicksCompleted;
        Thread.Sleep(80);
        Assert.Equal(stoppedAt, engine2.ClicksCompleted, "停止后不应再点击");
        Assert.True(stoppedAt < 1000, "未跑完即停止");

        // 长间隔等待中快速中断
        var fake3 = new FakeInputSimulator();
        var engine3 = new ClickerEngine(fake3);
        using var done3 = new ManualResetEventSlim(false);
        engine3.Finished += _ => done3.Set();
        engine3.Start(new ClickerOptions { IntervalMs = 5000, LimitMode = ClickerLimitMode.Count, ClickCount = 10 });
        Assert.True(Assert.WaitUntil(() => engine3.ClicksCompleted >= 1, 1000), "首击应立即发生");
        var sw3 = Stopwatch.StartNew();
        engine3.Stop();
        sw3.Stop();
        Assert.True(done3.Wait(500), "等待中停止应快速结束");
        Assert.True(sw3.ElapsedMilliseconds < 300, $"长间隔中停止延迟过大（{sw3.ElapsedMilliseconds}ms）");

        // 重复启动保护
        var fake4 = new FakeInputSimulator();
        var engine4 = new ClickerEngine(fake4);
        using var done4 = new ManualResetEventSlim(false);
        engine4.Finished += _ => done4.Set();
        engine4.Start(new ClickerOptions { IntervalMs = 50, LimitMode = ClickerLimitMode.Count, ClickCount = 5 });
        Assert.Throws<InvalidOperationException>(() => engine4.Start(new ClickerOptions()), "运行中重复启动");
        done4.Wait(2000);
    }

    private static void TestClickerFailure()
    {
        var fake = new FakeInputSimulator();
        fake.FailOnceOn(InputOp.ButtonUp);
        var engine = new ClickerEngine(fake);
        ClickerSummary? summary = null;
        using var done = new ManualResetEventSlim(false);
        engine.Finished += s => { summary = s; done.Set(); };
        engine.Start(new ClickerOptions { IntervalMs = 10, LimitMode = ClickerLimitMode.Count, ClickCount = 5 });
        Assert.True(done.Wait(2000), "异常后应结束");
        Assert.Equal(RunStopReason.Failed, summary!.Reason, "失败原因");
        Assert.True(!string.IsNullOrEmpty(summary.ErrorMessage), "应包含错误信息");
        Assert.Equal(0, summary.Clicks, "失败的那次点击不计入完成数");
        // down 成功但 up 失败后，finally 会补发 up 释放按键
        var ups = fake.ActionsOf(InputOp.ButtonUp);
        Assert.Equal(1, ups.Count, "清理时应补发一次 up");
        Assert.Equal(RunState.Idle, engine.State, "异常后应回到空闲");
    }

    private static MacroRecording BuildPlayerMacro()
    {
        return new MacroRecording
        {
            Name = "player-test",
            DurationMs = 200,
            Events = new List<MacroEvent>
            {
                new() { TimeMs = 0, Type = MacroEventType.MouseMove, X = 100, Y = 100 },
                new() { TimeMs = 20, Type = MacroEventType.MouseDown, X = 100, Y = 100, Button = MouseButtonKind.Left },
                new() { TimeMs = 50, Type = MacroEventType.MouseUp, X = 110, Y = 105, Button = MouseButtonKind.Left },
                new() { TimeMs = 80, Type = MacroEventType.KeyDown, VirtualKey = 65, ScanCode = 30, Extended = false },
                new() { TimeMs = 110, Type = MacroEventType.KeyUp, VirtualKey = 65, ScanCode = 30, Extended = false },
                new() { TimeMs = 140, Type = MacroEventType.MouseWheel, X = 110, Y = 105, WheelDelta = -120, Horizontal = false },
                new() { TimeMs = 170, Type = MacroEventType.KeyDown, VirtualKey = 0x0D, ScanCode = 0x1C, Extended = false },
                new() { TimeMs = 200, Type = MacroEventType.KeyUp, VirtualKey = 0x0D, ScanCode = 0x1C, Extended = false }
            }
        };
    }

    private static void TestPlayerOrderAndSpeed()
    {
        var macro = BuildPlayerMacro();

        foreach (double speed in new[] { 1.0, 2.0, 0.5 })
        {
            var fake = new FakeInputSimulator();
            var player = new MacroPlayer(fake);
            PlaybackSummary? summary = null;
            using var done = new ManualResetEventSlim(false);
            player.Finished += s => { summary = s; done.Set(); };

            player.Start(macro, new PlaybackOptions { Speed = speed, LoopCount = 1 });
            Assert.True(done.Wait(4000), $"速度 {speed} 回放应在 4 秒内完成");
            Assert.Equal(PlaybackStopReason.Completed, summary!.Reason, "完成原因");
            Assert.Equal(1, summary.LoopsCompleted, "完成轮数");
            Assert.Equal(macro.Events.Count, summary.EventsPlayed, "注入事件数");
            Assert.InRange(summary.ElapsedMs, 200 / speed - 30, 200 / speed + 90, $"速度 {speed} 的回放总时长");

            var actions = fake.Actions;
            var ops = actions.Select(a => a.Op).ToList();
            var expected = new[]
            {
                InputOp.MoveTo, InputOp.MoveTo, InputOp.ButtonDown, InputOp.MoveTo, InputOp.ButtonUp,
                InputOp.KeyDown, InputOp.KeyUp, InputOp.MoveTo, InputOp.Wheel, InputOp.KeyDown, InputOp.KeyUp
            };
            Assert.Equal(string.Join(",", expected), string.Join(",", ops), $"速度 {speed} 的注入顺序");
            Assert.Equal(110, actions[3].X, "抬起鼠标前应移动到抬起坐标");
            Assert.Equal(105, actions[3].Y, "抬起鼠标前应移动到抬起坐标 Y");
            Assert.Equal(65, actions[5].VirtualKey, "键 A");
            Assert.Equal(30, actions[5].ScanCode, "扫描码 A");
            Assert.Equal(-120, actions[8].Delta, "滚轮增量");

            // 关键间隔检查：按下到抬起 30ms，A 键按下到抬起 30ms
            double downUp = actions[4].TimeMs - actions[2].TimeMs;
            double keyGap = actions[6].TimeMs - actions[5].TimeMs;
            Assert.InRange(downUp, 30 / speed - 8, 30 / speed + 25, $"速度 {speed} 按下到抬起间隔");
            Assert.InRange(keyGap, 30 / speed - 8, 30 / speed + 25, $"速度 {speed} 按键持续间隔");
        }
    }

    private static void TestPlayerLoops()
    {
        var macro = new MacroRecording
        {
            Name = "loops",
            DurationMs = 60,
            Events = new List<MacroEvent>
            {
                new() { TimeMs = 0, Type = MacroEventType.MouseMove, X = 10, Y = 10 },
                new() { TimeMs = 60, Type = MacroEventType.MouseMove, X = 20, Y = 20 }
            }
        };

        var fake = new FakeInputSimulator();
        var player = new MacroPlayer(fake);
        PlaybackSummary? summary = null;
        using var done = new ManualResetEventSlim(false);
        player.Finished += s => { summary = s; done.Set(); };
        player.Start(macro, new PlaybackOptions { Speed = 1.0, LoopCount = 4 });
        Assert.True(done.Wait(3000), "4 轮应在 3 秒内完成");
        Assert.Equal(PlaybackStopReason.Completed, summary!.Reason, "完成原因");
        Assert.Equal(4, summary.LoopsCompleted, "完成 4 轮");
        Assert.Equal(8, summary.EventsPlayed, "事件注入总数");
        Assert.InRange(summary.ElapsedMs, 230, 330, "4 轮 × 60ms 约 240ms");
        var moves = fake.ActionsOf(InputOp.MoveTo);
        Assert.Equal(8, moves.Count, "移动次数");
        Assert.Equal(10, moves[0].X, "第 1 轮起点");
        Assert.Equal(10, moves[2].X, "第 2 轮起点");
        Assert.Equal(10, moves[6].X, "第 4 轮起点");
        Assert.InRange(moves[2].TimeMs - moves[0].TimeMs, 52, 85, "轮间隔");

        // 极短宏：使用 20ms 最小循环周期，避免瞬间连发
        var tiny = new MacroRecording
        {
            DurationMs = 0,
            Events = new List<MacroEvent> { new() { TimeMs = 0, Type = MacroEventType.MouseMove, X = 1, Y = 1 } }
        };
        var fake2 = new FakeInputSimulator();
        var player2 = new MacroPlayer(fake2);
        PlaybackSummary? s2 = null;
        using var done2 = new ManualResetEventSlim(false);
        player2.Finished += s => { s2 = s; done2.Set(); };
        player2.Start(tiny, new PlaybackOptions { LoopCount = 5 });
        Assert.True(done2.Wait(2000), "极短宏应完成");
        Assert.Equal(5, s2!.LoopsCompleted, "极短宏轮数");
        Assert.InRange(s2.ElapsedMs, 70, 250, "极短宏 5 轮约 80ms");

        // 无限循环直到手动停止
        var fake3 = new FakeInputSimulator();
        var player3 = new MacroPlayer(fake3);
        PlaybackSummary? s3 = null;
        using var done3 = new ManualResetEventSlim(false);
        player3.Finished += s => { s3 = s; done3.Set(); };
        player3.Start(macro, new PlaybackOptions { Speed = 2.0, InfiniteLoop = true });
        Assert.True(Assert.WaitUntil(() => player3.LoopsCompleted >= 5, 2000), "无限循环应持续执行");
        var sw = Stopwatch.StartNew();
        player3.Stop();
        sw.Stop();
        Assert.True(done3.Wait(1000), "无限循环应可停止");
        Assert.Equal(PlaybackStopReason.Stopped, s3!.Reason, "无限循环停止原因");
        Assert.True(s3.LoopsCompleted >= 5, "至少完成 5 轮");
        Assert.True(sw.ElapsedMilliseconds < 400, "无限循环停止响应应迅速");
    }

    private static void TestPlayerPause()
    {
        var macro = new MacroRecording
        {
            Name = "pause",
            DurationMs = 150,
            Events = new List<MacroEvent>
            {
                new() { TimeMs = 0, Type = MacroEventType.MouseMove, X = 5, Y = 5 },
                new() { TimeMs = 30, Type = MacroEventType.KeyDown, VirtualKey = 0x11, ScanCode = 0x1D },
                new() { TimeMs = 150, Type = MacroEventType.KeyUp, VirtualKey = 0x11, ScanCode = 0x1D }
            }
        };
        var fake = new FakeInputSimulator();
        var player = new MacroPlayer(fake);
        PlaybackSummary? summary = null;
        using var done = new ManualResetEventSlim(false);
        player.Finished += s => { summary = s; done.Set(); };

        player.Start(macro, new PlaybackOptions());
        Assert.True(Assert.WaitUntil(() => player.EventsPlayed >= 2, 1000), "应执行到 keyDown");
        player.Pause();
        Assert.Equal(RunState.Paused, player.State, "应进入暂停");
        // 暂停时应自动释放仍按下的 Ctrl
        var afterPause = fake.Actions;
        Assert.True(afterPause.Any(a => a.Op == InputOp.KeyUp && a.VirtualKey == 0x11), "暂停时应释放按下的按键");
        int playedAtPause = player.EventsPlayed;
        double elapsedAtPause = player.ElapsedMs;
        Thread.Sleep(150);
        Assert.Equal(playedAtPause, player.EventsPlayed, "暂停期间不应继续注入");
        Assert.InRange(player.ElapsedMs - elapsedAtPause, 0, 5, "暂停期间活跃时间不应增长");

        player.Resume();
        Assert.True(done.Wait(2000), "恢复后应完成");
        Assert.Equal(PlaybackStopReason.Completed, summary!.Reason, "完成原因");
        Assert.Equal(3, summary.EventsPlayed, "事件数");
        Assert.InRange(summary.ElapsedMs, 110, 260, "活跃耗时不含暂停时间");
        Assert.Equal(2, fake.ActionsOf(InputOp.KeyUp).Count(a => a.VirtualKey == 0x11), "暂停释放一次 + 正常抬起一次");

        // 暂停中停止
        var fake2 = new FakeInputSimulator();
        var player2 = new MacroPlayer(fake2);
        PlaybackSummary? s2 = null;
        using var done2 = new ManualResetEventSlim(false);
        player2.Finished += s => { s2 = s; done2.Set(); };
        player2.Start(macro, new PlaybackOptions());
        Assert.True(Assert.WaitUntil(() => player2.EventsPlayed >= 1, 1000), "应开始");
        player2.Pause();
        var sw = Stopwatch.StartNew();
        player2.Stop();
        sw.Stop();
        Assert.True(done2.Wait(500), "暂停中停止应结束");
        Assert.Equal(PlaybackStopReason.Stopped, s2!.Reason, "停止原因");
        Assert.True(sw.ElapsedMilliseconds < 300, "Stop 应快速返回");
    }

    private static void TestPlayerStop()
    {
        var macro = new MacroRecording
        {
            Name = "stop",
            DurationMs = 500,
            Events = new List<MacroEvent>
            {
                new() { TimeMs = 0, Type = MacroEventType.MouseDown, X = 50, Y = 60, Button = MouseButtonKind.Left },
                new() { TimeMs = 500, Type = MacroEventType.MouseUp, X = 50, Y = 60, Button = MouseButtonKind.Left }
            }
        };
        var fake = new FakeInputSimulator();
        var player = new MacroPlayer(fake);
        PlaybackSummary? summary = null;
        using var done = new ManualResetEventSlim(false);
        player.Finished += s => { summary = s; done.Set(); };
        player.Start(macro, new PlaybackOptions());
        Assert.True(Assert.WaitUntil(() => player.EventsPlayed >= 1, 1000), "应执行 mouseDown");
        Thread.Sleep(40);
        var sw = Stopwatch.StartNew();
        player.Stop();
        sw.Stop();
        Assert.True(done.Wait(1000), "应停止");
        Assert.Equal(PlaybackStopReason.Stopped, summary!.Reason, "停止原因");
        Assert.True(sw.ElapsedMilliseconds < 300, $"停止响应过慢（{sw.ElapsedMilliseconds}ms）");
        Assert.InRange(summary.ElapsedMs, 0, 300, "停止后活跃耗时");
        var ups = fake.ActionsOf(InputOp.ButtonUp);
        Assert.Equal(1, ups.Count, "停止时应释放鼠标左键");
        Assert.Equal(1, summary.EventsPlayed, "后续事件不应执行");
    }

    private static void TestPlayerFailure()
    {
        var macro = new MacroRecording
        {
            Name = "fail",
            DurationMs = 80,
            Events = new List<MacroEvent>
            {
                new() { TimeMs = 0, Type = MacroEventType.KeyDown, VirtualKey = 0x10, ScanCode = 0x2A },
                new() { TimeMs = 20, Type = MacroEventType.MouseDown, X = 5, Y = 5, Button = MouseButtonKind.Left },
                new() { TimeMs = 40, Type = MacroEventType.MouseUp, X = 5, Y = 5, Button = MouseButtonKind.Left },
                new() { TimeMs = 80, Type = MacroEventType.KeyUp, VirtualKey = 0x10, ScanCode = 0x2A }
            }
        };
        var fake = new FakeInputSimulator();
        fake.FailOnceOn(InputOp.ButtonUp); // 第一次 mouseUp 注入失败，随后清理重试成功
        var player = new MacroPlayer(fake);
        PlaybackSummary? summary = null;
        using var done = new ManualResetEventSlim(false);
        player.Finished += s => { summary = s; done.Set(); };
        player.Start(macro, new PlaybackOptions());
        Assert.True(done.Wait(2000), "异常后应结束");
        Assert.Equal(PlaybackStopReason.Failed, summary!.Reason, "失败原因");
        Assert.True(!string.IsNullOrEmpty(summary.ErrorMessage), "应包含错误信息");
        Assert.Equal(RunState.Idle, player.State, "失败后应回到空闲");
        var actions = fake.Actions;
        Assert.True(actions.Any(a => a.Op == InputOp.KeyUp && a.VirtualKey == 0x10), "失败后应释放 Shift");
        Assert.Equal(1, actions.Count(a => a.Op == InputOp.ButtonUp), "失败后清理补发一次 up（失败的那次不会记录）");

        // 注入被系统拦截（持续失败）时也应报告错误并尝试释放
        var fake2 = new FakeInputSimulator();
        fake2.AlwaysFailOn(InputOp.KeyDown);
        var player2 = new MacroPlayer(fake2);
        PlaybackSummary? s2 = null;
        using var done2 = new ManualResetEventSlim(false);
        player2.Finished += s => { s2 = s; done2.Set(); };
        player2.Start(macro, new PlaybackOptions());
        Assert.True(done2.Wait(2000), "持续失败应结束");
        Assert.Equal(PlaybackStopReason.Failed, s2!.Reason, "持续失败原因");
        Assert.Equal(RunState.Idle, player2.State, "持续失败后空闲");
    }

    private static void TestPlayerCadence()
    {
        // 10 轮 × 80ms，检查每轮起点是否稳定在 80ms 附近，且无显著累积漂移
        var events = new List<MacroEvent>();
        for (int i = 0; i <= 8; i++)
            events.Add(new MacroEvent { TimeMs = i * 10, Type = MacroEventType.MouseMove, X = i, Y = i });
        var macro = new MacroRecording { Name = "cadence", DurationMs = 80, Events = events };

        var fake = new FakeInputSimulator();
        var player = new MacroPlayer(fake);
        PlaybackSummary? summary = null;
        using var done = new ManualResetEventSlim(false);
        player.Finished += s => { summary = s; done.Set(); };
        player.Start(macro, new PlaybackOptions { LoopCount = 10, Speed = 1.0 });
        Assert.True(done.Wait(4000), "应完成 10 轮");
        Assert.Equal(PlaybackStopReason.Completed, summary!.Reason, "完成原因");
        var moves = fake.ActionsOf(InputOp.MoveTo);
        Assert.Equal(90, moves.Count, "总事件数");
        var loopStarts = Enumerable.Range(0, 10).Select(i => moves[i * 9].TimeMs).ToList();
        var intervals = new List<double>();
        for (int i = 1; i < loopStarts.Count; i++) intervals.Add(loopStarts[i] - loopStarts[i - 1]);
        Assert.InRange(intervals.Average(), 76, 84, "平均循环周期");
        double drift = (loopStarts[^1] - loopStarts[0]) - 9 * 80;
        Assert.InRange(drift, -30, 40, "循环累积漂移");
        Assert.True(intervals.Max() < 110, $"最大循环间隔过大：{intervals.Max():0.0}ms");
        Assert.InRange(summary.ElapsedMs, 700, 900, "10 轮总时长约 800ms");
    }
}
