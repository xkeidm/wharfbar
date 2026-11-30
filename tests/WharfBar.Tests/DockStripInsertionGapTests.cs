using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using WharfBar.Models;
using WharfBar.Services;
using WharfBar.Views;
using WharfBar.Views.Controls;
using Xunit;

namespace WharfBar.Tests;

/// <summary>
/// The live insertion gap the pointer-tracked reorder shows: one icon slot opens at the target
/// index (neighbors shift) and the plate width follows, so the gap is never clipped.
/// </summary>
public class DockStripInsertionGapTests
{
    private static readonly double IconSize = DockPlateMetrics.ButtonSize(24d);
    private static readonly double GapDip = DockPlateMetrics.GapDip;

    [Fact]
    public void ShowInsertionGap_OpensOneIconSlotAndShiftsTheNeighbors()
    {
        Run(() =>
        {
            DockStrip strip = BuildStrip(out DockItemCell first, out DockItemCell second);
            double resting = strip.LiveWidth;

            strip.ShowInsertionGap(1);
            Layout(strip);

            Assert.Equal(1, strip.InsertionGapIndex);
            Assert.Equal(1d, strip.InsertionGap, 3);
            Assert.Equal(resting + IconSize + GapDip, strip.LiveWidth, 3);
            Assert.Equal(0d, VisualTreeHelper.GetOffset(first).X, 3);
            Assert.Equal(2d * (IconSize + GapDip), VisualTreeHelper.GetOffset(second).X, 3);
        });
    }

    [Fact]
    public void MoveInsertionGap_MovesTheShiftToTheNewIndex()
    {
        Run(() =>
        {
            DockStrip strip = BuildStrip(out DockItemCell first, out DockItemCell second);
            strip.ShowInsertionGap(0);
            Layout(strip);

            strip.MoveInsertionGap(1);
            Layout(strip);

            Assert.Equal(1, strip.InsertionGapIndex);
            Assert.Equal(0d, VisualTreeHelper.GetOffset(first).X, 3);
            Assert.Equal(2d * (IconSize + GapDip), VisualTreeHelper.GetOffset(second).X, 3);
        });
    }

    [Fact]
    public void HideInsertionGap_ClosesTheSlotAgain()
    {
        Run(() =>
        {
            DockStrip strip = BuildStrip(out _, out _);
            double resting = strip.LiveWidth;
            strip.ShowInsertionGap(1);
            Layout(strip);

            strip.HideInsertionGap();
            Layout(strip);

            Assert.Equal(-1, strip.InsertionGapIndex);
            Assert.Equal(0d, strip.InsertionGap, 3);
            Assert.Equal(resting, strip.LiveWidth, 3);
        });
    }

    [Fact]
    public void ShowInsertionGap_ClampsPastTheLastSlot()
    {
        Run(() =>
        {
            DockStrip strip = BuildStrip(out _, out _);

            strip.ShowInsertionGap(99);

            Assert.Equal(2, strip.InsertionGapIndex);
        });
    }

    private static DockStrip BuildStrip(out DockItemCell first, out DockItemCell second)
    {
        var strip = new DockStrip { MotionEnabled = false };
        strip.SetRows(
        [
            Item(@"C:\Apps\A.exe"),
            Item(@"C:\Apps\B.exe"),
        ]);
        first = strip.Cells[0];
        second = strip.Cells[1];
        Layout(strip);
        return strip;
    }

    private static void Layout(DockStrip strip)
    {
        strip.Measure(new Size(1024d, 128d));
        strip.Arrange(new Rect(0d, 0d, 1024d, 128d));
        strip.UpdateLayout();
    }

    private static DockItemViewModel Item(string path) =>
        DockItemViewModel.ForItem(
            new DockAppItem(
                path,
                path,
                string.Empty,
                "App",
                IsPinned: true,
                IsRunning: false,
                IntPtr.Zero,
                DockSection.Pinned,
                string.Empty),
            null!);

    private static void Run(Action body)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                body();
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
                    // The control ctor may not have started a dispatcher.
                }
            }
        });

        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        if (error is not null)
        {
            throw new Xunit.Sdk.XunitException(error.ToString());
        }
    }
}
