using System;
using System.IO;
using WharfBar.Models;
using WharfBar.Services;
using Xunit;

namespace WharfBar.Tests;

/// <summary>
/// The WharfBeing integration adds one soft config field (<c>topBar.wharfBeingPath</c>) and a
/// catalog v7 bump; neither changes <c>schemaVersion</c> (still 2). A hand-edited or missing field
/// must load without resetting the rest of the config.
/// </summary>
public class WharfBeingConfigTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "wharfbar-wharfbeing-config-" + Guid.NewGuid().ToString("N"));

    private string ConfigFile => Path.Combine(_root, "config.json");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
    }

    private AppConfig Load()
    {
        var service = new ConfigService(_root);
        return service.LoadOrCreate();
    }

    [Fact]
    public void CreateDefault_HasNoPath_AndTheV7Catalog()
    {
        AppConfig config = ConfigService.CreateDefault();

        Assert.Equal(string.Empty, config.TopBar.WharfBeingPath);
        Assert.Equal(7, config.TopBar.StatusCatalogVersion);
        Assert.Equal(AppConfig.CurrentSchemaVersion, config.SchemaVersion);
        Assert.Contains(TopBarStatusItemIds.WharfBeing, config.TopBar.StatusItems);
    }

    [Fact]
    public void SaveLoad_PreservesThePath_WithoutASchemaBump()
    {
        var service = new ConfigService(_root);
        AppConfig config = ConfigService.CreateDefault();
        config.TopBar.WharfBeingPath = @"C:\builds\WharfBeing\bin\WharfBeing.exe";
        service.Save(config);

        AppConfig loaded = new ConfigService(_root).LoadOrCreate();

        Assert.Equal(@"C:\builds\WharfBeing\bin\WharfBeing.exe", loaded.TopBar.WharfBeingPath);
        Assert.Equal(AppConfig.CurrentSchemaVersion, loaded.SchemaVersion);
    }

    [Fact]
    public void Save_TrimsThePath()
    {
        var service = new ConfigService(_root);
        AppConfig config = ConfigService.CreateDefault();
        config.TopBar.WharfBeingPath = "  C:\\tool\\WharfBeing.exe  ";
        service.Save(config);

        Assert.Equal("C:\\tool\\WharfBeing.exe", service.Current.TopBar.WharfBeingPath);
    }

    [Fact]
    public void OldConfigWithoutThePath_LoadsAndGetsAnEmptyField()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(ConfigFile, """
            {
              "schemaVersion": 2,
              "onboardingCompleted": true,
              "topBar": {
                "statusCatalogVersion": 6,
                "statusItems": ["dateTime","network","battery"]
              }
            }
            """);

        AppConfig config = Load();

        Assert.Equal(string.Empty, config.TopBar.WharfBeingPath);
        Assert.Contains(TopBarStatusItemIds.WharfBeing, config.TopBar.StatusItems);
        Assert.Equal(7, config.TopBar.StatusCatalogVersion);

        // The migration is persisted, so the next launch does not re-run it.
        AppConfig reloaded = Load();
        Assert.Equal(
            [
                TopBarStatusItemIds.DateTime,
                TopBarStatusItemIds.Network,
                TopBarStatusItemIds.WharfBeing,
                TopBarStatusItemIds.Battery,
            ],
            reloaded.TopBar.StatusItems);
    }

    [Fact]
    public void CreateDefault_TurnsOnAutoStartAndTheIslandTab()
    {
        AppConfig config = ConfigService.CreateDefault();

        Assert.True(config.TopBar.WharfBeingAutoStart);
        Assert.True(config.Island.WharfBeingTab);
        Assert.Equal(AppConfig.CurrentSchemaVersion, config.SchemaVersion);
    }

    [Fact]
    public void OldConfigWithoutTheNewSoftFlags_LoadsTheDefaults()
    {
        // A config written before this round has neither field; both must read as on (not silently
        // switched off) and the schemaVersion must not change.
        Directory.CreateDirectory(_root);
        File.WriteAllText(ConfigFile, """
            {
              "schemaVersion": 2,
              "onboardingCompleted": true,
              "topBar": {
                "statusCatalogVersion": 7,
                "statusItems": ["dateTime","network","wharfBeing","battery"]
              },
              "island": { "enabled": true }
            }
            """);

        AppConfig config = Load();

        Assert.True(config.TopBar.WharfBeingAutoStart);
        Assert.True(config.Island.WharfBeingTab);
        Assert.Equal(2, config.SchemaVersion);
    }

    [Fact]
    public void SaveLoad_PreservesTheSoftFlags_WithoutASchemaBump()
    {
        var service = new ConfigService(_root);
        AppConfig config = ConfigService.CreateDefault();
        config.TopBar.WharfBeingAutoStart = false;
        config.Island.WharfBeingTab = false;
        config.Island.HubTab = IslandConfig.HubTabBeing;
        service.Save(config);

        AppConfig loaded = new ConfigService(_root).LoadOrCreate();

        Assert.False(loaded.TopBar.WharfBeingAutoStart);
        Assert.False(loaded.Island.WharfBeingTab);
        Assert.Equal(IslandConfig.HubTabBeing, loaded.Island.HubTab);
        Assert.Equal(2, loaded.SchemaVersion);
    }

    [Fact]
    public void HubTabBeing_NormalizesThroughTheConfigService()
    {
        var service = new ConfigService(_root);
        AppConfig config = ConfigService.CreateDefault();
        config.Island.HubTab = " Being ";
        service.Save(config);

        Assert.Equal(IslandConfig.HubTabBeing, service.Current.Island.HubTab);
    }
}
