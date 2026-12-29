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

public sealed class AppSettings
{
    public HotkeySettings Hotkeys { get; set; } = new();
    public bool MinimizeOnStart { get; set; } = true;
    public bool ShowHud { get; set; } = true;

    public static AppSettings Defaults() => new();

    public void Normalize()
    {
        Hotkeys ??= new HotkeySettings();
        if (Hotkeys.Validate().Count > 0)
            Hotkeys = HotkeySettings.Defaults();
    }

    public AppSettings Clone() => new()
    {
        Hotkeys = (Hotkeys ?? new HotkeySettings()).Clone(),
        MinimizeOnStart = MinimizeOnStart,
        ShowHud = ShowHud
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
