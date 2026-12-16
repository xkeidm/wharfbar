using System.Reflection;
using System.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WharfBar.Views;
using Xunit;

namespace WharfBar.Tests;

/// <summary>
/// Calendar day cells animate the button's own per-cell ScaleTransform. The template's Grid used to
/// carry a ScaleTransform that WPF freezes as part of the sealed shared template, so the first hover
/// threw InvalidOperationException and crashed the app.
/// </summary>
public class ClockPanelDayCellTests
{
    [Fact]
    public void DayCellHoverAndPress_AnimateTheCellsOwnUnfrozenTransform()
    {
        RunSta(() =>
        {
            var flyout = new ClockPanelFlyout();
            var showMonth = typeof(ClockPanelFlyout).GetMethod(
                "ShowMonth", BindingFlags.NonPublic | BindingFlags.Instance)!;
            showMonth.Invoke(flyout, new object[] { new DateTime(2026, 12, 1), false });

            Button day = flyout.CalendarDays.Children.OfType<Button>().First();
            var scale = Assert.IsType<ScaleTransform>(day.RenderTransform);
            Assert.False(scale.IsFrozen);
            day.ApplyTemplate();

            var hover = typeof(ClockPanelFlyout).GetMethod(
                "AnimateDayHover", BindingFlags.NonPublic | BindingFlags.Static)!;
            var press = typeof(ClockPanelFlyout).GetMethod(
                "AnimateDayPress", BindingFlags.NonPublic | BindingFlags.Static)!;

            hover.Invoke(null, new object[] { day, true });
            hover.Invoke(null, new object[] { day, false });
            press.Invoke(null, new object[] { day });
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
