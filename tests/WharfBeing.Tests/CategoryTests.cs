using System.IO;
using WharfBeing.Models;
using WharfBeing.Services;
using Xunit;

namespace WharfBeing.Tests;

public sealed class CategoryTests : IDisposable
{
    private readonly string _settingsPath = Path.Combine(Path.GetTempPath(), $"wharfbeing-settings-{Guid.NewGuid():N}.json");

    public void Dispose()
    {
        if (File.Exists(_settingsPath))
        {
            File.Delete(_settingsPath);
        }
    }

    [Theory]
    [InlineData(@"C:\Program Files\Google\Chrome\Application\chrome.exe", "chrome", AppCategory.Browser)]
    [InlineData(@"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", "msedge", AppCategory.Browser)]
    [InlineData(@"C:\Users\me\AppData\Local\Programs\Microsoft VS Code\Code.exe", "Code", AppCategory.Development)]
    [InlineData(@"C:\Program Files\Microsoft Office\root\Office16\WINWORD.EXE", "WINWORD", AppCategory.Productivity)]
    [InlineData(@"C:\Program Files (x86)\Steam\steam.exe", "steam", AppCategory.Gaming)]
    [InlineData(@"C:\Users\me\AppData\Local\Discord\Update.exe", "Discord", AppCategory.Social)]
    [InlineData(@"C:\Users\me\AppData\Roaming\Spotify\Spotify.exe", "Spotify", AppCategory.Entertainment)]
    [InlineData(@"C:\Windows\explorer.exe", "explorer", AppCategory.System)]
    [InlineData(@"C:\Windows\System32\notepad.exe", "notepad", AppCategory.Other)]
    public void AutoDetect_maps_known_apps(string path, string process, AppCategory expected)
        => Assert.Equal(expected, CategoryCatalog.AutoDetect(path, process));

    [Fact]
    public void AutoDetect_is_case_insensitive()
        => Assert.Equal(AppCategory.Browser, CategoryCatalog.AutoDetect(null, "CHROME"));

    [Fact]
    public void User_override_wins_over_auto_detection()
    {
        var settings = new SettingsService(_settingsPath);
        var catalog = new CategoryCatalog(settings);
        const string appKey = "exe:c:\\test\\something.exe";

        Assert.Equal(AppCategory.Other, catalog.Resolve(appKey, "Something", null, AppCategory.Other));

        catalog.SetOverride(appKey, AppCategory.Reading);
        Assert.Equal(AppCategory.Reading, catalog.Resolve(appKey, "Something", appKey, AppCategory.Browser));

        catalog.ClearOverride(appKey);
        Assert.Equal(AppCategory.Other, catalog.Resolve(appKey, "Something", null, AppCategory.Other));
    }

    [Fact]
    public void Every_category_has_name_symbol_and_colour()
    {
        foreach (AppCategory category in CategoryInfo.All)
        {
            Assert.False(string.IsNullOrWhiteSpace(CategoryInfo.Name(category)));
            Assert.False(string.IsNullOrWhiteSpace(CategoryInfo.Symbol(category)));
            Assert.True(CategoryInfo.Brush(category).IsFrozen);
            Assert.True(CategoryInfo.SoftBrush(category).IsFrozen);
        }
    }
}
