using GlassDock.Models;
using GlassDock.Services;
using Xunit;

namespace GlassDock.Tests;

public sealed class TriggerLogicTests
{
    [Fact]
    public void SingleKey_TriggersOncePerPress_IgnoresAutoRepeat()
    {
        var eval = new TriggerEvaluator();
        eval.UpdateConfig(new TriggerConfig
        {
            TriggerType = ActiveTriggerType.SingleKey,
            VirtualKeyCode = 0x78 // F9
        });

        Assert.True(eval.ProcessKeyEvent(0x78, true, false, false, false, false, 100));
        // Auto-repeat keydown while held must NOT re-trigger
        Assert.False(eval.ProcessKeyEvent(0x78, true, false, false, false, false, 150));
        Assert.False(eval.ProcessKeyEvent(0x78, false, false, false, false, false, 200));
        // Fresh press triggers again
        Assert.True(eval.ProcessKeyEvent(0x78, true, false, false, false, false, 300));
    }

    [Fact]
    public void KeyCombo_RequiresExactModifiers()
    {
        var eval = new TriggerEvaluator();
        eval.UpdateConfig(new TriggerConfig
        {
            TriggerType = ActiveTriggerType.KeyCombo,
            VirtualKeyCode = 0x20, // Space
            RequireCtrl = true,
            RequireAlt = true,
            RequireShift = false,
            RequireWin = false
        });

        // Missing Ctrl
        Assert.False(eval.ProcessKeyEvent(0x20, true, false, true, false, false, 100));
        eval.ProcessKeyEvent(0x20, false, false, true, false, false, 120);

        // Extra Shift
        Assert.False(eval.ProcessKeyEvent(0x20, true, true, true, true, false, 200));
        eval.ProcessKeyEvent(0x20, false, true, true, true, false, 220);

        // Exact Ctrl+Alt+Space
        Assert.True(eval.ProcessKeyEvent(0x20, true, true, true, false, false, 300));
    }

    [Fact]
    public void KeyDoubleTap_TriggersWithinInterval_AndRejectsSlowOrInterruptedTaps()
    {
        var eval = new TriggerEvaluator();
        eval.UpdateConfig(new TriggerConfig
        {
            TriggerType = ActiveTriggerType.KeyDoubleTap,
            VirtualKeyCode = 0xA0, // Left Shift
            DoubleTapIntervalMs = 350
        });

        // Slow double-tap (500ms apart) -> should NOT trigger
        Assert.False(eval.ProcessKeyEvent(0xA0, true, false, false, false, false, 1000));
        Assert.False(eval.ProcessKeyEvent(0xA0, false, false, false, false, false, 1050));
        Assert.False(eval.ProcessKeyEvent(0xA0, true, false, false, false, false, 1500));
        Assert.False(eval.ProcessKeyEvent(0xA0, false, false, false, false, false, 1550));

        // Interrupted by another key ('A' = 0x41) -> should NOT trigger
        Assert.False(eval.ProcessKeyEvent(0xA0, true, false, false, false, false, 2000));
        Assert.False(eval.ProcessKeyEvent(0xA0, false, false, false, false, false, 2040));
        Assert.False(eval.ProcessKeyEvent(0x41, true, false, false, false, false, 2080));
        Assert.False(eval.ProcessKeyEvent(0x41, false, false, false, false, false, 2100));
        Assert.False(eval.ProcessKeyEvent(0xA0, true, false, false, false, false, 2150));
        Assert.False(eval.ProcessKeyEvent(0xA0, false, false, false, false, false, 2190));

        // Valid quick double-tap (200ms apart) -> triggers!
        Assert.False(eval.ProcessKeyEvent(0xA0, true, false, false, false, false, 3000));
        // Auto-repeat while holding first press does not count as second tap
        Assert.False(eval.ProcessKeyEvent(0xA0, true, false, false, false, false, 3050));
        Assert.False(eval.ProcessKeyEvent(0xA0, false, false, false, false, false, 3080));
        Assert.True(eval.ProcessKeyEvent(0xA0, true, false, false, false, false, 3200));
    }

    [Fact]
    public void MouseMultiClick_FiresOnConfiguredCountWithinWindow()
    {
        var eval = new TriggerEvaluator();
        eval.UpdateConfig(new TriggerConfig
        {
            TriggerType = ActiveTriggerType.MouseMultiClick,
            MouseButton = MouseTriggerButton.Middle,
            MouseClickCount = 3,
            MouseClickIntervalMs = 500
        });

        // Wrong button ignored
        Assert.False(eval.ProcessMouseDown(MouseTriggerButton.Right, 100));

        // 3 rapid middle clicks within 300ms
        Assert.False(eval.ProcessMouseDown(MouseTriggerButton.Middle, 1000));
        Assert.False(eval.ProcessMouseDown(MouseTriggerButton.Middle, 1150));
        Assert.True(eval.ProcessMouseDown(MouseTriggerButton.Middle, 1300));

        // Next click starts a fresh sequence
        Assert.False(eval.ProcessMouseDown(MouseTriggerButton.Middle, 1400));
    }

    [Fact]
    public void DisabledEvaluator_NeverTriggersInGameMode()
    {
        var eval = new TriggerEvaluator { IsEnabled = false };
        eval.UpdateConfig(new TriggerConfig
        {
            TriggerType = ActiveTriggerType.SingleKey,
            VirtualKeyCode = 0x78
        });
        eval.IsEnabled = false;

        Assert.False(eval.ProcessKeyEvent(0x78, true, false, false, false, false, 100));

        eval.UpdateConfig(new TriggerConfig
        {
            TriggerType = ActiveTriggerType.MouseMultiClick,
            MouseButton = MouseTriggerButton.Middle,
            MouseClickCount = 2
        });
        eval.IsEnabled = false;

        Assert.False(eval.ProcessMouseDown(MouseTriggerButton.Middle, 100));
        Assert.False(eval.ProcessMouseDown(MouseTriggerButton.Middle, 150));
    }
}
