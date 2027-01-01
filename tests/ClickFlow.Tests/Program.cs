using System.Diagnostics;
using System.Runtime.InteropServices;
using ClickFlow.Core.Clicker;
using ClickFlow.Core.Input;
using ClickFlow.Core.Models;
using ClickFlow.Core.Playback;
using ClickFlow.Core.Recording;
using ClickFlow.Core.Serialization;
using ClickFlow.Core.Utilities;
using static ClickFlow.Tests.TestRunner;

namespace ClickFlow.Tests;

internal static class Program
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

        var dup = new HotkeySettings { ClickerToggle = 0x76, RecordToggle = 0x76 };
        Assert.True(dup.Validate().Count > 0, "重复快捷键应无效");
        var bad = new HotkeySettings { PauseResume = 0x41 };
        Assert.True(bad.Validate().Count > 0, "非 F1–F12 快捷键应无效");

        var settings = new AppSettings
        {
            Hotkeys = new HotkeySettings { ClickerToggle = 0x70, RecordToggle = 0x71, PlaybackToggle = 0x72, PauseResume = 0x73 },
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
            Assert.False(loaded.MinimizeOnStart, "MinimizeOnStart");
            Assert.False(loaded.ShowHud, "ShowHud");

            File.WriteAllText(path, "{ broken");
            var fallback = SettingsStore.Load(path);
            Assert.Equal(0x75, fallback.Hotkeys.ClickerToggle, "损坏配置应回退默认值");

            File.WriteAllText(path, """{"Hotkeys":{"ClickerToggle":70,"RecordToggle":70,"PlaybackToggle":72,"PauseResume":73}}""");
            var normalized = SettingsStore.Load(path);
            Assert.Equal(0x75, normalized.Hotkeys.ClickerToggle, "非法重复快捷键应回退默认值");

            var missing = SettingsStore.Load(Path.Combine(dir, "missing.json"));
            Assert.Equal(0, missing.Hotkeys.Validate().Count, "缺失文件返回默认设置");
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
