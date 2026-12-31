using System.Windows;
using System.Windows.Input;
using GlassDock.Models;
using GlassDock.Native;

namespace GlassDock.UI.Dialogs;

public partial class HotkeyCaptureDialog : Window
{
    private readonly ActiveTriggerType _mode;

    public int CapturedVirtualKey { get; private set; }
    public bool CapturedCtrl { get; private set; }
    public bool CapturedAlt { get; private set; }
    public bool CapturedShift { get; private set; }
    public bool CapturedWin { get; private set; }

    public HotkeyCaptureDialog(ActiveTriggerType mode)
    {
        InitializeComponent();
        _mode = mode;

        InstructionText.Text = mode switch
        {
            ActiveTriggerType.SingleKey => "请按下用于【单次按键唤出】的目标按键（如 F9、CapsLock、RightCtrl 等）：",
            ActiveTriggerType.KeyCombo => "请同时按下【组合键】（至少包含一个修饰键 Ctrl/Alt/Shift + 一个主键）：",
            ActiveTriggerType.KeyDoubleTap => "请按下用于【双击按键唤出】的目标按键（支持 LeftShift / LeftCtrl / LeftAlt 或任意键）：",
            _ => "请按下目标按键："
        };

        SourceInitialized += (_, _) => WindowBackdropHelper.ApplyModernSettingsBackdrop(this);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None)
        {
            DialogResult = false;
            Close();
            return;
        }

        int vk = KeyInterop.VirtualKeyFromKey(key);
        if (vk <= 0) return;

        bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
        bool alt = (Keyboard.Modifiers & ModifierKeys.Alt) != 0;
        bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        bool win = (Keyboard.Modifiers & ModifierKeys.Windows) != 0;

        if (_mode == ActiveTriggerType.KeyCombo)
        {
            if (TriggerConfig.IsModifierKey(vk))
            {
                CapturedKeyText.Text = FormatPreview(ctrl, alt, shift, win, "...");
                ConfirmButton.IsEnabled = false;
                return;
            }

            if (!ctrl && !alt && !shift && !win)
            {
                HintSubText.Text = "组合键请至少按住 Ctrl / Alt / Shift / Win 中的一个修饰键";
                ConfirmButton.IsEnabled = false;
                return;
            }

            CapturedVirtualKey = vk;
            CapturedCtrl = ctrl;
            CapturedAlt = alt;
            CapturedShift = shift;
            CapturedWin = win;
            CapturedKeyText.Text = FormatPreview(ctrl, alt, shift, win, TriggerConfig.GetVirtualKeyName(vk));
            HintSubText.Text = "已捕获组合键，点击确定保存";
            ConfirmButton.IsEnabled = true;
            return;
        }

        // SingleKey or KeyDoubleTap: accept any key including LeftShift/RightCtrl/etc.
        CapturedVirtualKey = vk;
        CapturedCtrl = false;
        CapturedAlt = false;
        CapturedShift = false;
        CapturedWin = false;
        CapturedKeyText.Text = TriggerConfig.GetVirtualKeyName(vk);
        HintSubText.Text = _mode == ActiveTriggerType.KeyDoubleTap
            ? $"已捕获：双击 {TriggerConfig.GetVirtualKeyName(vk)}"
            : $"已捕获：单按 {TriggerConfig.GetVirtualKeyName(vk)}";
        ConfirmButton.IsEnabled = true;
    }

    private static string FormatPreview(bool ctrl, bool alt, bool shift, bool win, string keyName)
    {
        var parts = new List<string>();
        if (ctrl) parts.Add("Ctrl");
        if (alt) parts.Add("Alt");
        if (shift) parts.Add("Shift");
        if (win) parts.Add("Win");
        parts.Add(keyName);
        return string.Join(" + ", parts);
    }

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
