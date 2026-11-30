using System.Windows;

namespace WharfBeing;

/// <summary>
/// Custom entry point: acquires the single-instance mutex and owns the WPF lifetime, so the
/// app can stay alive in the tray with no window open.
/// </summary>
internal static class Program
{
    [STAThread]
    internal static void Main()
    {
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
