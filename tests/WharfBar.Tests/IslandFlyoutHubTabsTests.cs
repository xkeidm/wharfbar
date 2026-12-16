using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using WharfBar.Services;
using WharfBar.Views;
using Xunit;

namespace WharfBar.Tests;

/// <summary>
/// When the shelf and color picker tabs are wired into the hub, the tag→body match is verified
/// through a pure helper: <c>IslandFlyout.TabIdForBody</c> produces the id stored in the body Tag for each tab.
/// </summary>
public class IslandFlyoutHubTabsTests
{
    [Fact]
    public void TabIdForBody_ShelfId_MatchesTag()
    {
        Assert.Equal("shelf", IslandFlyout.TabIdForBody(IslandHubTab.Shelf));
    }

    [Fact]
    public void TabIdForBody_ColorPickerId_MatchesTag()
    {
        Assert.Equal("colorpicker", IslandFlyout.TabIdForBody(IslandHubTab.ColorPicker));
    }

    [Fact]
    public void TabIdForBody_CameraId_MatchesTag()
    {
        Assert.Equal("camera", IslandFlyout.TabIdForBody(IslandHubTab.Camera));
    }

    [Fact]
    public void TabIdForBody_PrompterId_MatchesTag()
    {
        Assert.Equal("prompter", IslandFlyout.TabIdForBody(IslandHubTab.Prompter));
    }

    /// <summary>
    /// The music body's clipboard-history affordance is primary-only (docs: "The clipboard
    /// affordance on the music body (primary only)"). It used to stay collapsed everywhere because
    /// nothing ever set its Visibility.
    /// </summary>
    [Fact]
    public void ClipboardAffordance_IsVisibleOnThePrimarySurface_Only()
    {
        RunSta(() =>
        {
            var flyout = new IslandFlyout();

            flyout.SetClipboardChrome(available: true);
            flyout.PresentHub(IslandHubTab.Music, focus: false, crossfade: false);
            Assert.Equal(Visibility.Visible, flyout.ClipboardAffordance.Visibility);

            flyout.SetClipboardChrome(available: false);
            flyout.PresentHub(IslandHubTab.Music, focus: false, crossfade: false);
            Assert.Equal(Visibility.Collapsed, flyout.ClipboardAffordance.Visibility);
        });
    }

    /// <summary>
    /// Both open-panel layouts host the *same* tab buttons: segmented (default, 480 DIP panel) and
    /// rail (560 DIP panel, tabs on the left). The buttons are re-parented, never duplicated, so
    /// the click handlers and the tab visibility flags keep working in either layout.
    /// </summary>
    [Fact]
    public void ApplyHubLayout_MovesTheSameTabButtonsBetweenTheTwoHosts()
    {
        RunSta(() =>
        {
            var flyout = new IslandFlyout();

            flyout.ApplyHubLayout(IslandHubLayout.Rail);
            Assert.Equal(IslandHubLayout.Rail, flyout.HubLayout);
            Assert.Equal(Visibility.Visible, flyout.RailHost.Visibility);
            Assert.Equal(Visibility.Collapsed, flyout.SegmentedHost.Visibility);
            Assert.Same(flyout.RailTabs, flyout.TabClipboard.Parent);
            Assert.Same(flyout.RailTabs, flyout.TabBeing.Parent);
            Assert.Equal(560d, flyout.FlyoutRoot.Width, 3);

            flyout.ApplyHubLayout(IslandHubLayout.Segmented);
            Assert.Equal(IslandHubLayout.Segmented, flyout.HubLayout);
            Assert.Equal(Visibility.Visible, flyout.SegmentedHost.Visibility);
            Assert.Equal(Visibility.Collapsed, flyout.RailHost.Visibility);
            Assert.Same(flyout.HubTabs, flyout.TabClipboard.Parent);
            Assert.Same(flyout.HubTabs, flyout.TabBeing.Parent);
            Assert.Equal(480d, flyout.FlyoutRoot.Width, 3);
        });
    }

    /// <summary>
    /// The rail plate stretches with the body (the hub row is <c>*</c>), so every visible tab owns
    /// one equal (star) row and the icons spread over the plate's height. A plain stack kept the
    /// icons at the top and left the bottom of the rail empty whenever the body was taller than
    /// the eight 32 DIP tabs (reported with the music body open).
    /// </summary>
    [Fact]
    public void ApplyHubLayout_Rail_GivesEveryVisibleTabAnEqualStarRow()
    {
        RunSta(() =>
        {
            var flyout = new IslandFlyout();
            flyout.SetClipboardChrome(available: true);
            flyout.ApplyHubLayout(IslandHubLayout.Rail);

            Button[] tabs =
            [
                flyout.TabClipboard,
                flyout.TabWallpaper,
                flyout.TabMusic,
                flyout.TabShelf,
                flyout.TabPrompter,
                flyout.TabCamera,
                flyout.TabColor,
                flyout.TabBeing,
            ];

            Assert.Equal(
                tabs.Count(t => t.Visibility == Visibility.Visible),
                flyout.RailTabs.RowDefinitions.Count);
            Assert.All(
                flyout.RailTabs.RowDefinitions,
                row => Assert.Equal(new GridLength(1, GridUnitType.Star), row.Height));

            int expectedRow = 0;
            foreach (Button tab in tabs)
            {
                if (tab.Visibility != Visibility.Visible)
                {
                    continue;
                }

                Assert.Equal(expectedRow, Grid.GetRow(tab));
                expectedRow++;
            }

            // A soft tab switched off while the panel is in rail mode rebuilds the row set too, so
            // the remaining icons keep sharing the plate instead of leaving the freed row behind.
            int before = flyout.RailTabs.RowDefinitions.Count;
            flyout.SetColorPickerTabVisible(false);
            Assert.Equal(Visibility.Collapsed, flyout.TabColor.Visibility);
            Assert.Equal(before - 1, flyout.RailTabs.RowDefinitions.Count);
        });
    }

    [Fact]
    public void SetDetached_SwitchesThePanelSilhouette()
    {
        RunSta(() =>
        {
            var flyout = new IslandFlyout();
            Assert.False(flyout.IsDetached);
            flyout.SetDetached(true);
            Assert.True(flyout.IsDetached);
            flyout.SetDetached(false);
            Assert.False(flyout.IsDetached);
        });
    }

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                error = ex;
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
        if (error is not null)
        {
            throw new Xunit.Sdk.XunitException(error.ToString());
        }
    }
}
