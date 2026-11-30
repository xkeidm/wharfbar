using WharfBar.Native;
using WharfBar.Services;
using Xunit;

namespace WharfBar.Tests;

/// <summary>
/// The fullscreen-foreground exclusion is the only check that can stop a tray read for a whole
/// session, so a false positive is expensive: on 2026-11-27 the desktop (<c>Progman</c>) was read as
/// a fullscreen app, every event-driven refresh was dropped with
/// <c>state-blip skipped: fullscreen foreground on primary (class='Progman' …)</c>, and a Tailscale
/// connection that had just been disabled kept its "Connected" icon. The desktop covers its monitor
/// by construction and is the foreground window whenever no application has focus, so it must never
/// count; a real fullscreen app must still keep the blip from flapping the work area.
/// </summary>
public class TrayFullscreenBlockPolicyTests
{
    private static RECT Box(int left, int top, int right, int bottom)
        => new() { Left = left, Top = top, Right = right, Bottom = bottom };

    private static readonly RECT Primary = Box(0, 0, 1920, 1080);

    [Fact]
    public void ShellDesktopClasses_AreRecognised()
    {
        Assert.True(TrayFullscreenBlockPolicy.IsShellDesktop("Progman"));
        Assert.True(TrayFullscreenBlockPolicy.IsShellDesktop("WorkerW"));
        Assert.False(TrayFullscreenBlockPolicy.IsShellDesktop("Chrome_WidgetWin_1"));
        Assert.False(TrayFullscreenBlockPolicy.IsShellDesktop("progman"));
        Assert.False(TrayFullscreenBlockPolicy.IsShellDesktop(string.Empty));
        Assert.False(TrayFullscreenBlockPolicy.IsShellDesktop(null));
    }

    [Fact]
    public void DesktopCoveringTheMonitor_NeverBlocks()
    {
        // The desktop is "fullscreen" by rectangle and that is exactly the case the log caught.
        RECT desktop = Box(0, 0, 1920, 1080);
        Assert.True(TrayFullscreenBlockPolicy.CoversMonitor(desktop, Primary));

        Assert.False(TrayFullscreenBlockPolicy.BlocksStateBlip(
            shellDesktop: true,
            iconic: false,
            zoomed: false,
            coversMonitor: TrayFullscreenBlockPolicy.CoversMonitor(desktop, Primary)));
    }

    [Fact]
    public void RealFullscreenApp_BlocksTheBlip()
    {
        Assert.True(TrayFullscreenBlockPolicy.BlocksStateBlip(
            shellDesktop: false,
            iconic: false,
            zoomed: false,
            coversMonitor: TrayFullscreenBlockPolicy.CoversMonitor(Box(0, 0, 1920, 1080), Primary)));
    }

    [Fact]
    public void MaximizedFrame_DoesNotBlock()
    {
        // DWM stretches a maximized window a few pixels past its monitor; it is IsZoomed and moves
        // with the work area on purpose, which is what the fullscreen rule exists to avoid.
        Assert.False(TrayFullscreenBlockPolicy.BlocksStateBlip(
            shellDesktop: false,
            iconic: false,
            zoomed: true,
            coversMonitor: TrayFullscreenBlockPolicy.CoversMonitor(Box(-8, -8, 1928, 1088), Primary)));
    }

    [Fact]
    public void MinimizedWindow_DoesNotBlock()
    {
        Assert.False(TrayFullscreenBlockPolicy.BlocksStateBlip(
            shellDesktop: false,
            iconic: true,
            zoomed: false,
            coversMonitor: true));
    }

    [Fact]
    public void WindowSmallerThanTheMonitor_DoesNotBlock()
    {
        // The dock edge strip and the top bar itself sit on the screen without covering it.
        Assert.False(TrayFullscreenBlockPolicy.BlocksStateBlip(
            shellDesktop: false,
            iconic: false,
            zoomed: false,
            coversMonitor: TrayFullscreenBlockPolicy.CoversMonitor(
                Box(0, 1024, 1920, 1080), Primary)));
    }

    [Fact]
    public void CoversMonitor_ToleratesTheDwmStretchButNotAGap()
    {
        // Maximized frames reach a couple of pixels past the monitor edges.
        Assert.True(TrayFullscreenBlockPolicy.CoversMonitor(Box(-2, -2, 1922, 1082), Primary));
        Assert.True(TrayFullscreenBlockPolicy.CoversMonitor(Box(2, 2, 1918, 1078), Primary));

        // A window that leaves a real gap (a snapped half, a taskbar-sized strip) is not fullscreen.
        Assert.False(TrayFullscreenBlockPolicy.CoversMonitor(Box(0, 0, 960, 1080), Primary));
        Assert.False(TrayFullscreenBlockPolicy.CoversMonitor(Box(0, 0, 1920, 1000), Primary));
        Assert.False(TrayFullscreenBlockPolicy.CoversMonitor(Box(0, 0, 1920, 1070), Primary));
    }

    [Fact]
    public void FullscreenOnASecondaryMonitor_DoesNotCoverThePrimary()
    {
        // The blip reflows the primary work area only, so the caller measures against the primary
        // monitor's rcMonitor; a fullscreen app on another monitor cannot match it.
        Assert.False(TrayFullscreenBlockPolicy.CoversMonitor(Box(1920, 0, 3840, 1080), Primary));
    }
}
