using System.Text;

namespace GlassDock.Models;

public sealed class TriggerConfig
{
    public ActiveTriggerType TriggerType { get; set; } = ActiveTriggerType.KeyDoubleTap;

    /// <summary>
    /// Win32 Virtual-Key code (default 0xA0 = VK_LSHIFT, or 0x78 = F9, 0x20 = Space).
    /// </summary>
    public int VirtualKeyCode { get; set; } = 0xA0; // VK_LSHIFT

    public bool RequireCtrl { get; set; }
    public bool RequireAlt { get; set; } = true;
    public bool RequireShift { get; set; }
    public bool RequireWin { get; set; }

    public int DoubleTapIntervalMs { get; set; } = 380;

    public MouseTriggerButton MouseButton { get; set; } = MouseTriggerButton.Middle;
    public int MouseClickCount { get; set; } = 2;
    public int MouseClickIntervalMs { get; set; } = 450;

    public TriggerConfig Clone() => new()
    {
        TriggerType = TriggerType,
        VirtualKeyCode = VirtualKeyCode,
        RequireCtrl = RequireCtrl,
        RequireAlt = RequireAlt,
        RequireShift = RequireShift,
        RequireWin = RequireWin,
        DoubleTapIntervalMs = DoubleTapIntervalMs,
        MouseButton = MouseButton,
        MouseClickCount = MouseClickCount,
        MouseClickIntervalMs = MouseClickIntervalMs
    };

    public void Normalize()
    {
        DoubleTapIntervalMs = Math.Clamp(DoubleTapIntervalMs, 150, 1200);
        MouseClickCount = Math.Clamp(MouseClickCount, 2, 5);
        MouseClickIntervalMs = Math.Clamp(MouseClickIntervalMs, 180, 1500);
        if (VirtualKeyCode <= 0 || VirtualKeyCode > 0xFE)
        {
            VirtualKeyCode = 0xA0;
        }
    }

    public string GetDisplayText()
    {
        return TriggerType switch
        {
            ActiveTriggerType.SingleKey => $"单次按键: {GetVirtualKeyName(VirtualKeyCode)}",
            ActiveTriggerType.KeyCombo => $"组合键: {FormatCombo()}",
            ActiveTriggerType.KeyDoubleTap => $"双击按键: {GetVirtualKeyName(VirtualKeyCode)} ({DoubleTapIntervalMs}ms)",
            ActiveTriggerType.MouseMultiClick => $"鼠标连点: {GetMouseButtonName(MouseButton)} × {MouseClickCount} ({MouseClickIntervalMs}ms)",
            _ => "未配置"
        };
    }

    private string FormatCombo()
    {
        var sb = new StringBuilder();
        if (RequireCtrl) sb.Append("Ctrl + ");
        if (RequireAlt) sb.Append("Alt + ");
        if (RequireShift) sb.Append("Shift + ");
        if (RequireWin) sb.Append("Win + ");
        sb.Append(GetVirtualKeyName(VirtualKeyCode));
        return sb.ToString();
    }

    public static string GetMouseButtonName(MouseTriggerButton button) => button switch
    {
        MouseTriggerButton.Middle => "中键",
        MouseTriggerButton.XButton1 => "侧键 1 (后退)",
        MouseTriggerButton.XButton2 => "侧键 2 (前进)",
        MouseTriggerButton.Right => "右键",
        MouseTriggerButton.Left => "左键",
        _ => button.ToString()
    };

    public static string GetVirtualKeyName(int vk) => vk switch
    {
        0x08 => "Backspace",
        0x09 => "Tab",
        0x0D => "Enter",
        0x10 => "Shift",
        0x11 => "Ctrl",
        0x12 => "Alt",
        0x13 => "Pause",
        0x14 => "CapsLock",
        0x1B => "Esc",
        0x20 => "Space",
        0x21 => "PageUp",
        0x22 => "PageDown",
        0x23 => "End",
        0x24 => "Home",
        0x25 => "Left",
        0x26 => "Up",
        0x27 => "Right",
        0x28 => "Down",
        0x2C => "PrintScreen",
        0x2D => "Insert",
        0x2E => "Delete",
        0x5B => "Left Win",
        0x5C => "Right Win",
        0xA0 => "Left Shift",
        0xA1 => "Right Shift",
        0xA2 => "Left Ctrl",
        0xA3 => "Right Ctrl",
        0xA4 => "Left Alt",
        0xA5 => "Right Alt",
        0xC0 => "` (~)",
        0xBD => "-",
        0xBB => "=",
        0xDB => "[",
        0xDD => "]",
        0xDC => "\\",
        0xBA => ";",
        0xDE => "'",
        0xBC => ",",
        0xBE => ".",
        0xBF => "/",
        >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        >= 0x60 and <= 0x69 => $"Num {vk - 0x60}",
        _ => $"VK_0x{vk:X2}"
    };

    public static bool IsModifierKey(int vk) => vk is 0x10 or 0x11 or 0x12 or 0x5B or 0x5C or 0xA0 or 0xA1 or 0xA2 or 0xA3 or 0xA4 or 0xA5;
}
