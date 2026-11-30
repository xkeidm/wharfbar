using WharfBar.Native;
using Xunit;

namespace WharfBar.Tests;

public class WindowRestorePolicyTests
{
    // Measured on Windows 11 25H2: a maximized window that is minimized reports
    // showCmd=2 (SW_SHOWMINIMIZED) with flags=2 (WPF_RESTORETOMAXIMIZED); a window
    // minimized from its floating size reports flags=0.
    private const int ShowMinimized = 2;
    private const int ShowMaximized = 3;
    private const int RestoreToMaximized = 0x0002;

    [Fact]
    public void MinimizedFromMaximized_RestoresMaximized()
    {
        Assert.True(WindowRestorePolicy.ShouldRestoreMaximized(RestoreToMaximized, ShowMinimized));
    }

    [Fact]
    public void MinimizedFromNormal_RestoresToFloatingSize()
    {
        Assert.False(WindowRestorePolicy.ShouldRestoreMaximized(0, ShowMinimized));
    }

    [Fact]
    public void PlacementThatStillReportsMaximized_RestoresMaximized()
    {
        // Some applications keep showCmd=SW_SHOWMAXIMIZED while iconic.
        Assert.True(WindowRestorePolicy.ShouldRestoreMaximized(0, ShowMaximized));
    }

    [Fact]
    public void FailedPlacementProbe_FallsBackToTheMaximizedStyle()
    {
        Assert.True(WindowRestorePolicy.ShouldRestoreMaximized(
            placementProbeSucceeded: false,
            placementFlags: 0,
            showCommand: 0,
            isZoomed: true));
        Assert.False(WindowRestorePolicy.ShouldRestoreMaximized(
            placementProbeSucceeded: false,
            placementFlags: 0,
            showCommand: 0,
            isZoomed: false));
    }

    [Fact]
    public void SuccessfulPlacementProbe_IsAuthoritative()
    {
        // A minimized window reports IsZoomed=false on 25H2, so a stale style must not
        // turn a floating window into a maximized one when the placement says otherwise.
        Assert.False(WindowRestorePolicy.ShouldRestoreMaximized(
            placementProbeSucceeded: true,
            placementFlags: 0,
            showCommand: ShowMinimized,
            isZoomed: true));
    }

    [Fact]
    public void UnrelatedPlacementFlags_DoNotRestoreMaximized()
    {
        // WPF_SETMINPOSITION (0x1) / WPF_ASYNCWINDOWPLACEMENT (0x4) must not be mistaken
        // for WPF_RESTORETOMAXIMIZED.
        Assert.False(WindowRestorePolicy.ShouldRestoreMaximized(0x1 | 0x4, ShowMinimized));
    }
}
