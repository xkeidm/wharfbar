using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using WharfBar.Models;
using WharfBar.Services;
using WharfBar.Views;
using Xunit;

namespace WharfBar.Tests;

/// <summary>
/// The island hub's 8th tab (<c>being</c>) and its compact body: the tab id/body match, the
/// visibility gate (primary surface + soft <c>island.wharfBeingTab</c>) and the body's empty/data
/// render. The XAML is parsed on an STA thread, so a bad style/resource reference fails here
/// instead of only at window load.
/// </summary>
public sealed class IslandWharfBeingTabTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "wharfbar-being-island-" + Guid.NewGuid().ToString("N"));

    private readonly string _configRoot = Path.Combine(
        Path.GetTempPath(), "wharfbar-being-island-config-" + Guid.NewGuid().ToString("N"));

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

    private void WriteSummary()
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
    }

    [Fact]
    public void TabIdForBody_BeingId_MatchesTheTabTag()
        => Assert.Equal("being", IslandFlyout.TabIdForBody(IslandHubTab.WharfBeing));

    [Fact]
    public void BeingTab_IsHidden_WhenTheSoftSettingIsOff()
    {
        RunSta(() =>
        {
            var flyout = new IslandFlyout();
            flyout.SetClipboardChrome(available: true);

            flyout.SetWharfBeingTabVisible(true);
            Assert.Equal(Visibility.Visible, flyout.TabBeing.Visibility);

            flyout.SetWharfBeingTabVisible(false);
            Assert.Equal(Visibility.Collapsed, flyout.TabBeing.Visibility);

            // The tooltip / automation name keep the product name while the labels are folded.
            Assert.Equal("WharfBeing", flyout.TabBeing.ToolTip);
            Assert.Equal("WharfBeing", System.Windows.Automation.AutomationProperties.GetName(flyout.TabBeing));
        });
    }

    [Fact]
    public void BeingTab_IsPrimarySurfaceOnly_AndHiddenWithTheOtherBodyTabs()
    {
        RunSta(() =>
        {
            var flyout = new IslandFlyout();
            flyout.SetClipboardChrome(available: false);
            flyout.SetWharfBeingTabVisible(true);

            // Secondary bar carries Music only: even with the setting on, the tab stays collapsed.
            Assert.Equal(Visibility.Collapsed, flyout.TabBeing.Visibility);
            Assert.Equal(Visibility.Collapsed, flyout.TabClipboard.Visibility);
        });
    }

    [Fact]
    public void Body_ShowsTheGentleEmptyState_WithoutData()
    {
        RunSta(() =>
        {
            var body = new WharfBeingIslandBody();
            body.OnBodyShown();

            Assert.Equal(Visibility.Collapsed, body.DataPanel.Visibility);
            Assert.Equal(Visibility.Visible, body.EmptyText.Visibility);
            Assert.Equal(Visibility.Collapsed, body.StatusText.Visibility);
            Assert.Equal(Visibility.Collapsed, body.GoalPanel.Visibility);
            Assert.False(body.OpenButton.IsEnabled);
            Assert.Equal("Start WharfBeing", body.OpenButton.Content);
        });
    }

    [Fact]
    public void Body_RendersTheSummary_WhenTheServiceHasData()
    {
        WriteSummary();

        RunSta(() =>
        {
            var config = new ConfigService(_configRoot);
            _ = config.LoadOrCreate();
            using var service = new WharfBeingService(Dispatcher.CurrentDispatcher, config, _root);

            var body = new WharfBeingIslandBody();
            body.Attach(service);
            body.OnBodyShown();

            Assert.Equal(Visibility.Visible, body.DataPanel.Visibility);
            Assert.Equal(Visibility.Collapsed, body.EmptyText.Visibility);
            Assert.Equal(Visibility.Visible, body.StatusText.Visibility);
            // No WharfBeing process runs in a test session: the payload still renders (data outlives
            // the tracker) and the status line says it is off (the pure running/stale rules are
            // covered by WharfBeingIslandStateTests).
            Assert.Equal("WharfBeing is off", body.StatusText.Text);
            Assert.Equal("1h 45m", body.TodayText.Text);
            Assert.Equal(Visibility.Visible, body.GoalPanel.Visibility);
            Assert.Equal("22%", body.GoalPercentText.Text);
            Assert.Contains("8h", body.GoalLabel.Text);
            Assert.Equal("25 min", body.FocusText.Text);
            Assert.Equal("2", body.LimitText.Text);
            Assert.Equal(2, body.TopAppsPanel.Children.Count);

            body.Detach();
        });
    }

    private static void RunSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                // The assertions check the English copy, independent of the machine's UI culture.
                CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
                CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
                action();
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                try
                {
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
                catch (InvalidOperationException)
                {
                }
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)));
        if (failure is not null)
        {
            throw new Xunit.Sdk.XunitException(failure.ToString());
        }
    }
}
