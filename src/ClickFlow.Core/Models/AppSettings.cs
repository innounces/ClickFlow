using System.Text.Json.Serialization;

namespace ClickFlow.Core.Models;

public sealed class HotkeySettings
{
    public const int FirstFunctionKey = 0x70; // F1
    public const int LastFunctionKey = 0x7B;  // F12

    public int ClickerToggle { get; set; } = 0x75;   // F6
    public int RecordToggle { get; set; } = 0x76;    // F7
    public int PlaybackToggle { get; set; } = 0x77;  // F8
    public int PauseResume { get; set; } = 0x78;     // F9

    [JsonIgnore]
    public IEnumerable<int> AllKeys
    {
        get
        {
            yield return ClickerToggle;
            yield return RecordToggle;
            yield return PlaybackToggle;
            yield return PauseResume;
        }
    }

    public static HotkeySettings Defaults() => new();

    public List<string> Validate()
    {
        var errors = new List<string>();
        if (!IsFunctionKey(ClickerToggle)) errors.Add("连点启停快捷键必须是 F1–F12");
        if (!IsFunctionKey(RecordToggle)) errors.Add("录制启停快捷键必须是 F1–F12");
        if (!IsFunctionKey(PlaybackToggle)) errors.Add("回放启停快捷键必须是 F1–F12");
        if (!IsFunctionKey(PauseResume)) errors.Add("暂停/继续快捷键必须是 F1–F12");

        var keys = AllKeys.ToList();
        if (keys.Distinct().Count() != keys.Count)
            errors.Add("四个全局快捷键不能重复");

        return errors;
    }

    public HotkeySettings Clone() => new()
    {
        ClickerToggle = ClickerToggle,
        RecordToggle = RecordToggle,
        PlaybackToggle = PlaybackToggle,
        PauseResume = PauseResume
    };

    public static bool IsFunctionKey(int vk) => vk >= FirstFunctionKey && vk <= LastFunctionKey;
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

    public HotkeySettings Hotkeys { get; set; } = new();
    public bool MinimizeOnStart { get; set; } = true;
    public bool ShowHud { get; set; } = true;

    /// <summary>最近使用的录制文件，索引 0 为最新。</summary>
    public List<RecentMacroEntry> RecentFiles { get; set; } = new();

    public static AppSettings Defaults() => new();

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
        if (Hotkeys.Validate().Count > 0)
            Hotkeys = HotkeySettings.Defaults();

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
            .ToList()
    };
}

public static class HotkeyNames
{
    public static string ForVirtualKey(int vk)
    {
        if (HotkeySettings.IsFunctionKey(vk))
            return "F" + (vk - 0x6F);
        return $"0x{vk:X2}";
    }
}
