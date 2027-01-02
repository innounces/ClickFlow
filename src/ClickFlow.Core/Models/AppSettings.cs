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
        Rag = (Rag ?? new RagSettings()).Clone()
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
