using WharfBeing.Native;
using Xunit;

namespace WharfBeing.Tests;

/// <summary>
/// Integration with WharfBar: the shell's own windows are chrome, not application time. The tracker
/// must not record "WharfBar" as an app the user spent hours in.
/// </summary>
public class ForegroundShellTests
{
    private static ForegroundInfo Info(string processName)
        => new(
            Hwnd: new IntPtr(1),
            ProcessId: 42,
            ProcessName: processName,
            ExePath: @"C:\Users\x\AppData\Local\WharfBar\WharfBar.exe",
            WindowTitle: "WharfBar",
            ClassName: "HwndWrapper");

    [Theory]
    [InlineData("WharfBar")]
    [InlineData("wharfbar")]
    [InlineData("WHARFBAR")]
    public void WharfBarProcess_IsRecognizedAsTheShell(string processName)
        => Assert.True(Info(processName).IsWharfBarShell);

    [Theory]
    [InlineData("")]
    [InlineData("WharfBarBeing")]
    [InlineData("explorer")]
    [InlineData("Code")]
    public void OtherProcesses_AreNotTheShell(string processName)
        => Assert.False(Info(processName).IsWharfBarShell);
}
