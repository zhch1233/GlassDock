namespace GlassDock.Models;

public enum DockPosition
{
    Bottom = 0,
    Top = 1,
    Left = 2,
    Right = 3
}

public enum AppMode
{
    Work = 0,
    Game = 1
}

public enum SummonMode
{
    EdgeHover = 0,
    ActiveTrigger = 1,
    Both = 2,
    AlwaysVisible = 3
}

public enum ActiveTriggerType
{
    SingleKey = 0,
    KeyCombo = 1,
    KeyDoubleTap = 2,
    MouseMultiClick = 3
}

public enum MouseTriggerButton
{
    Middle = 0,
    XButton1 = 1,
    XButton2 = 2,
    Right = 3,
    Left = 4
}

public enum DockItemKind
{
    Application = 0,
    Folder = 1,
    File = 2,
    Tool = 3,
    WebUrl = 4,
    SystemAction = 5,
    Separator = 6
}

public enum GlassTheme
{
    DarkGlass = 0,
    LightGlass = 1,
    MidnightFrost = 2
}

public enum ForegroundWindowState
{
    DesktopOrNormal = 0,
    BorderlessFullscreen = 1,
    ExclusiveFullscreen = 2
}

public enum DockContentMode
{
    SharedGlobal = 0,
    Custom = 1
}

public enum PresetSwitchInputMode
{
    ManualOnly = 0,
    HotkeyOrMouse = 1,
    DockWheel = 2,
    HotkeyAndDockWheel = 3
}

/// <summary>
/// Where the integrated System Tray Mirror Widget appears on GlassDock.
/// </summary>
public enum DockTrayWidgetPosition
{
    End = 0,
    Start = 1,
    AfterPinned = 2
}
