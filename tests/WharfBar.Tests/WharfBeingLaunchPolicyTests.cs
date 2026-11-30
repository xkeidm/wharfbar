using System;
using System.IO;
using WharfBar.Models;
using Xunit;

namespace WharfBar.Tests;

/// <summary>
/// Pure launch/open policy for the WharfBeing app that ships beside WharfBar:
/// candidate precedence (config override → co-located → observed → standard install) and the
/// "raise the running window vs start the exe" decision, plus the shell auto-start rule.
/// </summary>
public class WharfBeingLaunchPolicyTests
{
    private const string Base = @"C:\apps\WharfBar";
    private const string Configured = @"C:\dev\WharfBeing\bin\WharfBeing.exe";
    private const string Observed = @"C:\observed\WharfBeing.exe";
    private const string LocalAppData = @"C:\Users\me\AppData\Local";
    private const string ProgramFiles = @"C:\Program Files";
    private const string ProgramFilesX86 = @"C:\Program Files (x86)";

    [Fact]
    public void CandidatePaths_OrdersTheCoLocatedAppBeforeObservedAndStandardLocations()
    {
        var paths = WharfBeingLaunchPolicy.CandidatePaths(
            Configured,
            Base,
            Observed,
            LocalAppData,
            ProgramFiles,
            ProgramFilesX86);

        Assert.Equal(
            [
                Configured,
                Path.Combine(Base, "WharfBeing", "WharfBeing.exe"),
                Path.Combine(Base, "WharfBeing.exe"),
                Observed,
                Path.Combine(LocalAppData, "WharfBeing", "WharfBeing.exe"),
                Path.Combine(LocalAppData, "Programs", "WharfBeing", "WharfBeing.exe"),
                Path.Combine(ProgramFiles, "WharfBeing", "WharfBeing.exe"),
                Path.Combine(ProgramFilesX86, "WharfBeing", "WharfBeing.exe"),
            ],
            paths);
    }

    [Fact]
    public void CandidatePaths_SkipsBlankCandidates()
    {
        var paths = WharfBeingLaunchPolicy.CandidatePaths(
            "   ",
            Base,
            observedExePath: null,
            localAppData: null,
            programFiles: null,
            programFilesX86: null);

        Assert.Equal(
            [
                Path.Combine(Base, "WharfBeing", "WharfBeing.exe"),
                Path.Combine(Base, "WharfBeing.exe"),
            ],
            paths);
    }

    [Fact]
    public void CandidatePaths_WithoutABaseDirectory_HasNoCoLocatedEntries()
    {
        var paths = WharfBeingLaunchPolicy.CandidatePaths(
            configuredPath: null,
            baseDirectory: "",
            observedExePath: null,
            localAppData: LocalAppData,
            programFiles: null,
            programFilesX86: null);

        Assert.DoesNotContain(paths, path => path.StartsWith(Base, StringComparison.OrdinalIgnoreCase));
        Assert.Equal([Path.Combine(LocalAppData, "WharfBeing", "WharfBeing.exe"),
            Path.Combine(LocalAppData, "Programs", "WharfBeing", "WharfBeing.exe")], paths);
    }

    [Fact]
    public void ResolveFirstExisting_UsesTheFirstExistingCandidate()
    {
        var paths = WharfBeingLaunchPolicy.CandidatePaths(
            Configured,
            Base,
            Observed,
            LocalAppData,
            ProgramFiles,
            ProgramFilesX86);
        string coLocated = Path.Combine(Base, "WharfBeing", "WharfBeing.exe");

        // Configured path is missing: the bundled app beside WharfBar wins over the installed one.
        string? resolved = WharfBeingLaunchPolicy.ResolveFirstExisting(
            paths,
            path => string.Equals(path, coLocated, StringComparison.OrdinalIgnoreCase)
                || string.Equals(
                    path,
                    Path.Combine(ProgramFiles, "WharfBeing", "WharfBeing.exe"),
                    StringComparison.OrdinalIgnoreCase));

        Assert.Equal(coLocated, resolved);
    }

    [Fact]
    public void ResolveFirstExisting_ReturnsNull_WhenNothingExists()
    {
        var paths = WharfBeingLaunchPolicy.CandidatePaths(Configured, Base, null, null, null, null);
        Assert.Null(WharfBeingLaunchPolicy.ResolveFirstExisting(paths, _ => false));
    }

    [Fact]
    public void Decide_RaisesTheRunningWindow_InsteadOfStartingASecondProcess()
    {
        var handle = new IntPtr(0x1234);
        WharfBeingLaunchPlan plan = WharfBeingLaunchPolicy.Decide(
            isRunning: true,
            windowHandle: handle,
            resolvedExecutablePath: Configured);

        Assert.Equal(WharfBeingLaunchAction.BringToFront, plan.Action);
        Assert.Equal(handle, plan.MainWindowHandle);
        Assert.Null(plan.ExecutablePath);
        Assert.True(plan.CanExecute);
    }

    [Fact]
    public void Decide_StartsTheExe_WhenRunningWithoutAWindow()
    {
        // Running in the tray / no main window: a second call starts the exe and the tracker's own
        // single-instance guard shows the existing shell.
        WharfBeingLaunchPlan plan = WharfBeingLaunchPolicy.Decide(
            isRunning: true,
            windowHandle: IntPtr.Zero,
            resolvedExecutablePath: Configured);

        Assert.Equal(WharfBeingLaunchAction.Start, plan.Action);
        Assert.Equal(Configured, plan.ExecutablePath);
    }

    [Fact]
    public void Decide_StartsTheExe_WhenNotRunning()
    {
        WharfBeingLaunchPlan plan = WharfBeingLaunchPolicy.Decide(
            isRunning: false,
            windowHandle: IntPtr.Zero,
            resolvedExecutablePath: Configured);

        Assert.Equal(WharfBeingLaunchAction.Start, plan.Action);
        Assert.Equal(Configured, plan.ExecutablePath);
    }

    [Fact]
    public void Decide_DoesNothing_WhenNeitherAWindowNorAnExeIsAvailable()
    {
        WharfBeingLaunchPlan plan = WharfBeingLaunchPolicy.Decide(
            isRunning: true,
            windowHandle: IntPtr.Zero,
            resolvedExecutablePath: null);

        Assert.Equal(WharfBeingLaunchAction.None, plan.Action);
        Assert.False(plan.CanExecute);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void CanOpen_IsTrue_WhenAWindowOrAnExeExists(bool running, bool pathAvailable)
    {
        Assert.True(WharfBeingLaunchPolicy.CanOpen(
            running,
            running ? new IntPtr(0x10) : IntPtr.Zero,
            pathAvailable ? Configured : null));
    }

    [Fact]
    public void CanOpen_IsFalse_WhenNothingCanBeDone()
        => Assert.False(WharfBeingLaunchPolicy.CanOpen(false, IntPtr.Zero, null));

    [Fact]
    public void ShouldAutoStart_RequiresEnabledNotRunningAndAResolvedExe()
    {
        Assert.True(WharfBeingLaunchPolicy.ShouldAutoStart(true, isRunning: false, Configured));
        Assert.False(WharfBeingLaunchPolicy.ShouldAutoStart(false, isRunning: false, Configured));
        Assert.False(WharfBeingLaunchPolicy.ShouldAutoStart(true, isRunning: true, Configured));
        Assert.False(WharfBeingLaunchPolicy.ShouldAutoStart(true, isRunning: false, resolvedExecutablePath: null));
        Assert.False(WharfBeingLaunchPolicy.ShouldAutoStart(true, isRunning: false, "  "));
    }

    [Fact]
    public void AutoStart_StartsTheTrackerMinimized_SoShellBootDoesNotPopItsWindow()
    {
        // WharfBeing understands --minimized (tray + tracker running). A shell boot must use it;
        // a user-initiated open passes no arguments so the window is actually shown.
        Assert.Contains("--minimized", WharfBeingLaunchPolicy.AutoStartArguments);
        Assert.Equal(["--minimized"], WharfBeingLaunchPolicy.AutoStartArguments);
    }
}
