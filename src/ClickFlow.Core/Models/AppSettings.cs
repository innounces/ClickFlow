using System.Text.Json.Serialization;

namespace ClickFlow.Core.Models;

/// <summary>全局快捷键可搭配的修饰键（位标志）。</summary>
[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Control = 1,
    Alt = 2,
    Shift = 4
}

/// <summary>一个全局快捷键绑定：主键虚拟键码 + 修饰键组合；默认无修饰键（单独按键）。</summary>
public readonly record struct HotkeyBinding(int VirtualKey, HotkeyModifiers Modifiers = HotkeyModifiers.None)
{
    public string DisplayName => HotkeyNames.Describe(this);
}

/// <summary>全局快捷键对应的功能。</summary>
public enum HotkeyKind
{
    ClickerToggle,
    RecordToggle,
    PlaybackToggle,
    PauseResume,
    TranslateSelection
}

public sealed class HotkeySettings
{
    public const int FirstFunctionKey = 0x70; // F1
    public const int LastFunctionKey = 0x7B;  // F12
    private const HotkeyModifiers AllModifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift;

    public int ClickerToggle { get; set; } = 0x75;   // F6
    public int RecordToggle { get; set; } = 0x76;    // F7
    public int PlaybackToggle { get; set; } = 0x77;  // F8
    public int PauseResume { get; set; } = 0x78;     // F9
    public int TranslateSelection { get; set; } = 0x79; // F10

    // 修饰键组合（HotkeyModifiers 位标志：1=Ctrl，2=Alt，4=Shift）。旧版设置没有这些字段，默认为 0（单独按键）。
    public int ClickerToggleModifiers { get; set; }
    public int RecordToggleModifiers { get; set; }
    public int PlaybackToggleModifiers { get; set; }
    public int PauseResumeModifiers { get; set; }
    public int TranslateSelectionModifiers { get; set; }

    [JsonIgnore]
    public IEnumerable<int> AllKeys
    {
        get
        {
            yield return ClickerToggle;
            yield return RecordToggle;
            yield return PlaybackToggle;
            yield return PauseResume;
            yield return TranslateSelection;
        }
    }

    public static HotkeySettings Defaults() => new();

    public HotkeyBinding GetBinding(HotkeyKind kind) => kind switch
    {
        HotkeyKind.ClickerToggle => new HotkeyBinding(ClickerToggle, NormalizeModifiers(ClickerToggleModifiers)),
        HotkeyKind.RecordToggle => new HotkeyBinding(RecordToggle, NormalizeModifiers(RecordToggleModifiers)),
        HotkeyKind.PlaybackToggle => new HotkeyBinding(PlaybackToggle, NormalizeModifiers(PlaybackToggleModifiers)),
        HotkeyKind.PauseResume => new HotkeyBinding(PauseResume, NormalizeModifiers(PauseResumeModifiers)),
        HotkeyKind.TranslateSelection => new HotkeyBinding(TranslateSelection, NormalizeModifiers(TranslateSelectionModifiers)),
        _ => new HotkeyBinding(0)
    };

    public void SetBinding(HotkeyKind kind, HotkeyBinding binding)
    {
        int mods = (int)NormalizeModifiers((int)binding.Modifiers);
        switch (kind)
        {
            case HotkeyKind.ClickerToggle:
                ClickerToggle = binding.VirtualKey; ClickerToggleModifiers = mods; break;
            case HotkeyKind.RecordToggle:
                RecordToggle = binding.VirtualKey; RecordToggleModifiers = mods; break;
            case HotkeyKind.PlaybackToggle:
                PlaybackToggle = binding.VirtualKey; PlaybackToggleModifiers = mods; break;
            case HotkeyKind.PauseResume:
                PauseResume = binding.VirtualKey; PauseResumeModifiers = mods; break;
            case HotkeyKind.TranslateSelection:
                TranslateSelection = binding.VirtualKey; TranslateSelectionModifiers = mods; break;
        }
    }

    public List<string> Validate()
    {
        var errors = new List<string>();
        if (!IsBindableKey(ClickerToggle)) errors.Add("连点启停快捷键无效，请重新绑定");
        if (!IsBindableKey(RecordToggle)) errors.Add("录制启停快捷键无效，请重新绑定");
        if (!IsBindableKey(PlaybackToggle)) errors.Add("回放启停快捷键无效，请重新绑定");
        if (!IsBindableKey(PauseResume)) errors.Add("暂停/继续快捷键无效，请重新绑定");
        if (!IsBindableKey(TranslateSelection)) errors.Add("划词翻译快捷键无效，请重新绑定");

        var bindings = Enum.GetValues<HotkeyKind>().Select(GetBinding).ToList();
        if (bindings.Distinct().Count() != bindings.Count)
            errors.Add("全局快捷键不能重复（同一个按键与修饰键组合只能绑定一个功能）");

        return errors;
    }

    public HotkeySettings Clone() => new()
    {
        ClickerToggle = ClickerToggle,
        RecordToggle = RecordToggle,
        PlaybackToggle = PlaybackToggle,
        PauseResume = PauseResume,
        TranslateSelection = TranslateSelection,
        ClickerToggleModifiers = ClickerToggleModifiers,
        RecordToggleModifiers = RecordToggleModifiers,
        PlaybackToggleModifiers = PlaybackToggleModifiers,
        PauseResumeModifiers = PauseResumeModifiers,
        TranslateSelectionModifiers = TranslateSelectionModifiers
    };

    /// <summary>
    /// 修复旧版配置或异常配置：
    /// 1) 单个绑定主键非法（修饰键 / 鼠标键 / Esc / Win 键等）时只把该项恢复默认；
    /// 2) 前四个快捷键之间互相重复时，前四个整体恢复默认；
    /// 3) 「划词翻译」在旧版配置里没有该字段，会取默认 F10；若与已设置的按键冲突，自动改用空闲功能键，不重置用户原有按键。
    /// </summary>
    public void Repair()
    {
        var defaults = Defaults();
        var firstKinds = new[] { HotkeyKind.ClickerToggle, HotkeyKind.RecordToggle, HotkeyKind.PlaybackToggle, HotkeyKind.PauseResume };

        foreach (var kind in firstKinds)
        {
            if (!IsBindableKey(GetBinding(kind).VirtualKey))
                SetBinding(kind, defaults.GetBinding(kind));
        }
        if (!IsBindableKey(GetBinding(HotkeyKind.TranslateSelection).VirtualKey))
            SetBinding(HotkeyKind.TranslateSelection, defaults.GetBinding(HotkeyKind.TranslateSelection));

        var firstBindings = firstKinds.Select(GetBinding).ToList();
        if (firstBindings.Distinct().Count() != firstBindings.Count)
        {
            foreach (var kind in firstKinds) SetBinding(kind, defaults.GetBinding(kind));
        }

        var used = firstKinds.Select(GetBinding).ToHashSet();
        var translate = GetBinding(HotkeyKind.TranslateSelection);
        if (used.Contains(translate))
        {
            foreach (int vk in TranslateFallbackKeys)
            {
                var candidate = new HotkeyBinding(vk, HotkeyModifiers.None);
                if (used.Contains(candidate)) continue;
                SetBinding(HotkeyKind.TranslateSelection, candidate);
                return;
            }
            SetBinding(HotkeyKind.TranslateSelection, defaults.GetBinding(HotkeyKind.TranslateSelection));
        }
    }

    // 划词翻译兜底按键：优先 F10、F11、F12，再退到 F5–F1
    private static readonly int[] TranslateFallbackKeys = { 0x79, 0x7A, 0x7B, 0x74, 0x73, 0x72, 0x71, 0x70 };

    private static HotkeyModifiers NormalizeModifiers(int raw) => (HotkeyModifiers)(raw & (int)AllModifiers);

    public static bool IsFunctionKey(int vk) => vk >= FirstFunctionKey && vk <= LastFunctionKey;

    /// <summary>是否为纯修饰键（Ctrl / Alt / Shift / Win 的左右键）。</summary>
    public static bool IsModifierKey(int vk) =>
        vk is 0x10 or 0x11 or 0x12 or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5 or 0x5B or 0x5C;

    /// <summary>
    /// 可作为全局快捷键主键的虚拟键：排除鼠标按键（0x01–0x06）、纯修饰键、Esc（用于取消）、Win 键与无效值。
    /// 字母、数字、符号、方向键、功能键、小键盘、多媒体键等其它键均允许（可搭配 Ctrl / Alt / Shift）。
    /// </summary>
    public static bool IsBindableKey(int vk)
    {
        if (vk <= 0 || vk >= 0xFF) return false;
        if (IsModifierKey(vk) || vk == 0x1B) return false;
        return vk is < 0x01 or > 0x06;
    }
}

/// <summary>最近打开 / 保存过的录制文件条目。</summary>
public sealed class RecentMacroEntry
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class AppSettings
{
    public const int MaxRecentFiles = 8;
    public const int MaxSearchFolders = 32;

    public HotkeySettings Hotkeys { get; set; } = new();
    public bool MinimizeOnStart { get; set; } = true;
    public bool ShowHud { get; set; } = true;

    /// <summary>最近使用的录制文件，索引 0 为最新。</summary>
    public List<RecentMacroEntry> RecentFiles { get; set; } = new();

    /// <summary>全文搜索的搜索范围（文件夹绝对路径，按用户添加顺序保存）。</summary>
    public List<string> SearchFolders { get; set; } = new();

    /// <summary>是否已经用默认目录（文档 / 桌面 / 下载）初始化过搜索范围；用户清空后不再自动添加。</summary>
    public bool SearchFoldersInitialized { get; set; }

    /// <summary>知识库问答（RAG）的模型与检索设置。</summary>
    public RagSettings Rag { get; set; } = new();

    /// <summary>中英互译的方向、专业领域与译文缓存设置（模型服务复用 <see cref="Rag"/>）。</summary>
    public TranslateSettings Translate { get; set; } = new();

    public static AppSettings Defaults() => new();

    /// <summary>添加搜索文件夹（规范化为绝对路径、去重、限制数量）；返回是否实际添加。</summary>
    public bool AddSearchFolder(string? folder)
    {
        string? normalized = NormalizeFolderPath(folder);
        if (normalized == null) return false;
        SearchFolders ??= new List<string>();
        if (SearchFolders.Count >= MaxSearchFolders) return false;
        if (SearchFolders.Any(f => string.Equals(f, normalized, StringComparison.OrdinalIgnoreCase))) return false;
        SearchFolders.Add(normalized);
        return true;
    }

    /// <summary>移除搜索文件夹；返回是否找到并移除。</summary>
    public bool RemoveSearchFolder(string? folder)
    {
        string? normalized = NormalizeFolderPath(folder);
        if (normalized == null || SearchFolders == null) return false;
        return SearchFolders.RemoveAll(f => string.Equals(f, normalized, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    /// <summary>去掉末尾目录分隔符（驱动器根目录如 D:\ 保留）。</summary>
    public static string? NormalizeFolderPath(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        try
        {
            string full = System.IO.Path.GetFullPath(folder.Trim());
            string root = System.IO.Path.GetPathRoot(full) ?? "";
            if (!string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                full = full.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
            return full.Length == 0 ? null : full;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>把录制文件放到最近列表最前面（按路径去重、数量封顶）。</summary>
    public void TouchRecentMacro(string? path, string? name)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        string trimmedPath = path.Trim();
        string displayName = string.IsNullOrWhiteSpace(name) ? FallbackFileName(trimmedPath) : name.Trim();

        RecentFiles ??= new List<RecentMacroEntry>();
        RecentFiles.RemoveAll(e => e == null || string.Equals(e.Path, trimmedPath, StringComparison.OrdinalIgnoreCase));
        RecentFiles.Insert(0, new RecentMacroEntry { Path = trimmedPath, Name = displayName });
        TrimRecentFiles();
    }

    /// <summary>从最近列表移除指定路径，返回是否确实移除了条目。</summary>
    public bool RemoveRecentMacro(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || RecentFiles == null) return false;
        string trimmedPath = path.Trim();
        return RecentFiles.RemoveAll(e => e == null || string.Equals(e.Path, trimmedPath, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    public void Normalize()
    {
        Hotkeys ??= new HotkeySettings();
        Hotkeys.Repair();

        var cleaned = new List<RecentMacroEntry>();
        if (RecentFiles != null)
        {
            foreach (var entry in RecentFiles)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.Path)) continue;
                string trimmedPath = entry.Path.Trim();
                if (cleaned.Any(e => string.Equals(e.Path, trimmedPath, StringComparison.OrdinalIgnoreCase))) continue;
                string displayName = string.IsNullOrWhiteSpace(entry.Name) ? FallbackFileName(trimmedPath) : entry.Name.Trim();
                cleaned.Add(new RecentMacroEntry { Path = trimmedPath, Name = displayName });
                if (cleaned.Count >= MaxRecentFiles) break;
            }
        }
        RecentFiles = cleaned;

        var folders = new List<string>();
        if (SearchFolders != null)
        {
            foreach (string folder in SearchFolders)
            {
                string? normalized = NormalizeFolderPath(folder);
                if (normalized == null || folders.Contains(normalized, StringComparer.OrdinalIgnoreCase)) continue;
                folders.Add(normalized);
                if (folders.Count >= MaxSearchFolders) break;
            }
        }
        SearchFolders = folders;

        Rag ??= new RagSettings();
        Rag.Normalize();
        Translate ??= new TranslateSettings();
        Translate.Normalize();
    }

    private void TrimRecentFiles()
    {
        if (RecentFiles.Count > MaxRecentFiles)
            RecentFiles.RemoveRange(MaxRecentFiles, RecentFiles.Count - MaxRecentFiles);
    }

    private static string FallbackFileName(string path)
    {
        try
        {
            string fileName = System.IO.Path.GetFileName(path);
            return string.IsNullOrWhiteSpace(fileName) ? path : fileName;
        }
        catch
        {
            return path;
        }
    }

    public AppSettings Clone() => new()
    {
        Hotkeys = (Hotkeys ?? new HotkeySettings()).Clone(),
        MinimizeOnStart = MinimizeOnStart,
        ShowHud = ShowHud,
        RecentFiles = (RecentFiles ?? new List<RecentMacroEntry>())
            .Where(e => e != null)
            .Select(e => new RecentMacroEntry { Path = e.Path, Name = e.Name })
            .ToList(),
        SearchFolders = (SearchFolders ?? new List<string>()).Where(f => !string.IsNullOrWhiteSpace(f)).ToList(),
        SearchFoldersInitialized = SearchFoldersInitialized,
        Rag = (Rag ?? new RagSettings()).Clone(),
        Translate = (Translate ?? new TranslateSettings()).Clone()
    };
}

public static class HotkeyNames
{
    /// <summary>单个虚拟键的显示名（用于无修饰键的绑定，例如 F10、A、Num5）。</summary>
    public static string ForVirtualKey(int vk) => Describe(new HotkeyBinding(vk));

    /// <summary>快捷键显示名：修饰键按 Ctrl+Alt+Shift 顺序加上主键名，例如 Ctrl+Alt+T、F10。</summary>
    public static string Describe(HotkeyBinding binding)
    {
        var parts = new List<string>(4);
        var mods = binding.Modifiers;
        if ((mods & HotkeyModifiers.Control) != 0) parts.Add("Ctrl");
        if ((mods & HotkeyModifiers.Alt) != 0) parts.Add("Alt");
        if ((mods & HotkeyModifiers.Shift) != 0) parts.Add("Shift");
        parts.Add(KeyName(binding.VirtualKey));
        return string.Join("+", parts);
    }

    public static string KeyName(int vk)
    {
        if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F); // F1–F24
        if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString(); // 0–9
        if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString(); // A–Z
        if (vk >= 0x60 && vk <= 0x69) return "Num" + (vk - 0x60);   // 小键盘 0–9
        return vk switch
        {
            0x20 => "Space",
            0x09 => "Tab",
            0x0D => "Enter",
            0x08 => "Backspace",
            0x2E => "Delete",
            0x2D => "Insert",
            0x24 => "Home",
            0x23 => "End",
            0x21 => "PageUp",
            0x22 => "PageDown",
            0x25 => "Left",
            0x26 => "Up",
            0x27 => "Right",
            0x28 => "Down",
            0x2C => "PrintScreen",
            0x13 => "Pause",
            0x91 => "ScrollLock",
            0x90 => "NumLock",
            0x14 => "CapsLock",
            0x6A => "Num*",
            0x6B => "Num+",
            0x6D => "Num-",
            0x6F => "Num/",
            0x6E => "Num.",
            0xBA => ";",
            0xBB => "=",
            0xBC => ",",
            0xBD => "-",
            0xBE => ".",
            0xBF => "/",
            0xC0 => "`",
            0xDB => "[",
            0xDC => "\\",
            0xDD => "]",
            0xDE => "'",
            0xAD => "VolMute",
            0xAE => "VolDown",
            0xAF => "VolUp",
            0xB0 => "MediaNext",
            0xB1 => "MediaPrev",
            0xB2 => "MediaStop",
            0xB3 => "MediaPlay",
            _ => $"0x{vk:X2}"
        };
    }

    /// <summary>未搭配修饰键的普通按键会拦截该键在其它窗口的输入，绑定时给出提醒（F1–F24 除外）。</summary>
    public static bool NeedsModifierWarning(int vk, HotkeyModifiers modifiers) =>
        modifiers == HotkeyModifiers.None && !(vk >= 0x70 && vk <= 0x87);
}
