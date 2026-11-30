using System.IO;
using System.Text;

namespace WharfBeing.Services;

/// <summary>Canonical local paths. Everything lives in a per-user folder; nothing is written next to the exe.</summary>
internal static class AppPaths
{
    internal static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "WharfBeing");

    internal static string DatabasePath => Path.Combine(DataDirectory, "usage.db");

    internal static string SettingsPath => Path.Combine(DataDirectory, "settings.json");

    /// <summary>Live read-only summary consumed by WharfBar's top-bar indicator (schema v1).</summary>
    internal static string SummaryPath => Path.Combine(DataDirectory, "summary.json");

    internal static string LogDirectory => Path.Combine(DataDirectory, "logs");

    internal static void EnsureCreated()
    {
        _ = Directory.CreateDirectory(DataDirectory);
        _ = Directory.CreateDirectory(LogDirectory);
    }
}

/// <summary>
/// Minimal crash log for support: late-bound file writes, never throws, and never blocks the app
/// from exiting. The usage database is independent, so a crash cannot corrupt recorded time.
/// </summary>
internal static class CrashLog
{
    private static readonly object Gate = new();
    private static bool _installed;

    internal static void Install()
    {
        if (_installed)
        {
            return;
        }

        _installed = true;
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Write("unhandled", e.ExceptionObject as Exception);
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher)
        {
            dispatcher.UnhandledException += (_, e) => Write("dispatcher", e.Exception);
        }

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Write("task", e.Exception);
            e.SetObserved();
        };
    }

    internal static void WriteLine(string message) => Write("message", null, message);

    internal static void Write(string context, Exception? exception, string? message = null)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.LogDirectory);
                string file = Path.Combine(AppPaths.LogDirectory, $"crash-{DateTime.Now:yyyyMMdd}.log");
                var sb = new StringBuilder();
                sb.Append("================================================================================\n");
                sb.Append(DateTime.Now.ToString("O")).Append("  [").Append(context).Append("]\n");
                if (exception is not null)
                {
                    sb.Append(exception).Append('\n');
                }
                else
                {
                    sb.Append(message ?? string.Empty).Append('\n');
                }

                File.AppendAllText(file, sb.ToString());
            }
        }
        catch
        {
            // Logging must never become the failure.
        }
    }
}
