using ClickFlow.Core.Models;

namespace ClickFlow.Core.Utilities;

public static class KeyNames
{
    private static readonly Dictionary<int, string> Map = new()
    {
        [0x08] = "Backspace",
        [0x09] = "Tab",
        [0x0D] = "Enter",
        [0x13] = "Pause",
        [0x14] = "CapsLock",
        [0x1B] = "Esc",
        [0x20] = "Space",
        [0x21] = "PageUp",
        [0x22] = "PageDown",
        [0x23] = "End",
        [0x24] = "Home",
        [0x25] = "←",
        [0x26] = "↑",
        [0x27] = "→",
        [0x28] = "↓",
        [0x2C] = "PrintScreen",
        [0x2D] = "Insert",
        [0x2E] = "Delete",
        [0x5B] = "LWin",
        [0x5C] = "RWin",
        [0x5D] = "Menu",
        [0x6A] = "Num *",
        [0x6B] = "Num +",
        [0x6D] = "Num -",
        [0x6E] = "Num .",
        [0x6F] = "Num /",
        [0x90] = "NumLock",
        [0x91] = "ScrollLock",
        [0xA0] = "LShift",
        [0xA1] = "RShift",
        [0xA2] = "LCtrl",
        [0xA3] = "RCtrl",
        [0xA4] = "LAlt",
        [0xA5] = "RAlt",
        [0xBA] = ";",
        [0xBB] = "=",
        [0xBC] = ",",
        [0xBD] = "-",
        [0xBE] = ".",
        [0xBF] = "/",
        [0xC0] = "`",
        [0xDB] = "[",
        [0xDC] = "\\",
        [0xDD] = "]",
        [0xDE] = "'"
    };

    /// <summary>把虚拟键码转换为适合界面展示的按键名称。</summary>
    public static string Describe(int virtualKey, int scanCode = 0, bool extended = false)
    {
        if (virtualKey is >= 0x41 and <= 0x5A)
            return ((char)virtualKey).ToString();
        if (virtualKey is >= 0x30 and <= 0x39)
            return ((char)virtualKey).ToString();
        if (virtualKey is >= 0x60 and <= 0x69)
            return "Num " + (virtualKey - 0x60);
        if (virtualKey is >= 0x70 and <= 0x87)
            return "F" + (virtualKey - 0x6F);
        if (Map.TryGetValue(virtualKey, out var name))
            return name;
        return $"按键 0x{virtualKey:X2}";
    }

    public static string DescribeMouseAction(MacroEvent ev)
    {
        string button = MouseButtonNames.Display(ev.Button);
        return ev.Type == MacroEventType.MouseDown ? $"{button} 按下" : $"{button} 抬起";
    }
}
