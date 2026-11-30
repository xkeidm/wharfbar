using WharfBar.Services;
using Xunit;

namespace WharfBar.Tests;

public class DockHoverCardTests
{
    private const string Untitled = "Untitled window";

    [Fact]
    public void Compose_SingleWindow_ShowsOnlyTheAppHeader()
    {
        DockHoverCardModel model = DockHoverCardModel.Compose(
            "File Explorer",
            [Window(1, "Downloads")],
            Untitled);

        Assert.Equal("File Explorer", model.AppTitle);
        Assert.Single(model.Rows);
        Assert.False(model.ShowsWindowList);
        Assert.Equal((IntPtr)1, model.SingleWindow);
    }

    [Fact]
    public void Compose_TwoWindows_ShowsTheTitledList()
    {
        DockHoverCardModel model = DockHoverCardModel.Compose(
            "File Explorer",
            [Window(1, "Downloads"), Window(2, "Documents")],
            Untitled);

        Assert.True(model.ShowsWindowList);
        Assert.Equal(IntPtr.Zero, model.SingleWindow);
        Assert.Equal(["Downloads", "Documents"], model.Rows.Select(static row => row.Title));
    }

    [Fact]
    public void Compose_KeepsThePickerOrder_OpenBeforeMinimized()
    {
        // DockWindowPicker already orders open windows first; the model must not reorder them.
        DockHoverCardModel model = DockHoverCardModel.Compose(
            "App",
            [Window(1, "open one"), Window(2, "open two"), Window(3, "minimized one")],
            Untitled);

        Assert.Equal(
            [(IntPtr)1, (IntPtr)2, (IntPtr)3],
            model.Rows.Select(static row => row.Handle));
    }

    [Fact]
    public void Compose_EmptyTitle_FallsBackToTheUntitledCopy()
    {
        DockHoverCardModel model = DockHoverCardModel.Compose(
            "App",
            [Window(1, string.Empty), Window(2, "   ")],
            Untitled);

        Assert.All(model.Rows, static row => Assert.Equal(Untitled, row.Title));
    }

    [Fact]
    public void Compose_EmptyAppTitle_FallsBackToTheUntitledCopy()
    {
        DockHoverCardModel model = DockHoverCardModel.Compose(
            "   ",
            [Window(1, "only")],
            Untitled);

        Assert.Equal(Untitled, model.AppTitle);
    }

    [Fact]
    public void Compose_CapsTheRowsAtThePickerLimit()
    {
        List<AppWindowInfo> windows = [];
        for (int i = 1; i <= DockWindowPicker.MaxWindows + 4; i++)
        {
            windows.Add(Window(i, "window " + i));
        }

        DockHoverCardModel model = DockHoverCardModel.Compose("App", windows, Untitled);

        Assert.Equal(DockWindowPicker.MaxWindows, model.Rows.Count);
        Assert.Equal(DockWindowPicker.MaxWindows, model.Rows[^1].Handle.ToInt32());
    }

    [Fact]
    public void Compose_NoWindows_IsAnEmptyCard()
    {
        DockHoverCardModel model = DockHoverCardModel.Compose("App", [], Untitled);

        Assert.Empty(model.Rows);
        Assert.False(model.ShowsWindowList);
        Assert.Equal(IntPtr.Zero, model.SingleWindow);
        Assert.Equal("App", model.AppTitle);
    }

    private static AppWindowInfo Window(int handle, string title) =>
        new((IntPtr)handle, title, 42, IsMinimized: false);
}
