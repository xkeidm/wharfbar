using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using WharfBar.Services;
using WharfBar.Views;
using Xunit;

namespace WharfBar.Tests;

/// <summary>
/// Offline UI smoke test for the WharfBeing flyout: the XAML is parsed on an STA thread (a BAML
/// problem such as a bad style/resource reference only fails at window load) and both the empty and
/// the data state render. No Application/shell startup is required.
/// </summary>
public sealed class WharfBeingFlyoutTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "wharfbar-being-flyout-" + Guid.NewGuid().ToString("N"));

    private readonly string _configRoot = Path.Combine(
        Path.GetTempPath(), "wharfbar-being-flyout-config-" + Guid.NewGuid().ToString("N"));

    private string SummaryPath => Path.Combine(_root, "WharfBeing", "summary.json");

    public void Dispose()
    {
        TryDelete(_root);
        TryDelete(_configRoot);
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                // The assertions below check the English copy, independent of the test machine's UI
                // culture (the app normally applies config.language at startup; tests do not).
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void Flyout_LoadsAndShowsTheEmptyState_WithoutData()
    {
        RunSta(() =>
        {
            var flyout = new WharfBeingFlyout();
            flyout.OnFlyoutOpened();

            Assert.Equal(Visibility.Visible, flyout.EmptyText.Visibility);
            Assert.Equal(Visibility.Collapsed, flyout.DataPanel.Visibility);
            Assert.False(string.IsNullOrWhiteSpace(flyout.StatusText.Text));
        });
    }

    [Fact]
    public void Flyout_RendersTheSummary_WhenTheServiceHasData()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SummaryPath)!);
        File.WriteAllText(SummaryPath, $$"""
            {
              "schemaVersion": 1,
              "updatedUtc": "{{DateTimeOffset.UtcNow.AddMinutes(-1):yyyy-MM-dd'T'HH:mm:ss'Z'}}",
              "todaySeconds": 6300,
              "goalMinutes": 480,
              "focusMinutesToday": 25,
              "limitHitCount": 2,
              "trackingEnabled": true,
              "topApps": [
                {"name":"Visual Studio Code","seconds":3601},
                {"name":"Zen","seconds":902}
              ]
            }
            """);

        RunSta(() =>
        {
            var config = new ConfigService(_configRoot);
            _ = config.LoadOrCreate();
            using var service = new WharfBeingService(Dispatcher.CurrentDispatcher, config, _root);

            var flyout = new WharfBeingFlyout();
            flyout.Attach(service);
            flyout.OnFlyoutOpened();

            Assert.Equal(Visibility.Visible, flyout.DataPanel.Visibility);
            Assert.Equal(Visibility.Collapsed, flyout.EmptyText.Visibility);
            Assert.Equal("1h 45m", flyout.TodayText.Text);
            Assert.Contains("8h", flyout.GoalLabel.Text);
            Assert.Equal("22%", flyout.GoalPercentText.Text);
            Assert.Equal("25 min", flyout.FocusText.Text);
            Assert.Equal("2", flyout.LimitText.Text);
            Assert.Equal(2, flyout.TopAppsPanel.Children.Count);
            flyout.Detach();
        });
    }
}
