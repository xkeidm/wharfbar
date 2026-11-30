using System;
using System.IO;
using System.Windows.Threading;
using WharfBar.Services;
using Xunit;

namespace WharfBar.Tests;

/// <summary>
/// File-side behavior of <see cref="WharfBeingService"/>: stat/read/refresh, the "no data" rule and
/// the launch-path resolution. The summary directory is redirected to a temp root so the machine's
/// real <c>%LOCALAPPDATA%\WharfBeing</c> is never touched.
/// </summary>
public sealed class WharfBeingServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "wharfbar-being-service-" + Guid.NewGuid().ToString("N"));

    private readonly string _configRoot = Path.Combine(
        Path.GetTempPath(), "wharfbar-being-config-" + Guid.NewGuid().ToString("N"));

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

    private static string Json(DateTimeOffset updatedUtc, int todaySeconds = 8172) => $$"""
        {
          "schemaVersion": 1,
          "updatedUtc": "{{updatedUtc:yyyy-MM-dd'T'HH:mm:ss'Z'}}",
          "todaySeconds": {{todaySeconds}},
          "goalMinutes": 480,
          "focusMinutesToday": 25,
          "limitHitCount": 0,
          "trackingEnabled": true,
          "topApps": [{"name":"Visual Studio Code","seconds":3601}]
        }
        """;

    private void WriteSummary(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SummaryPath)!);
        File.WriteAllText(SummaryPath, json);
        // The poll compares last-write + length; force a distinguishable stamp for same-length edits.
        File.SetLastWriteTimeUtc(SummaryPath, DateTime.UtcNow.AddSeconds(Random.Shared.Next(1, 1000)));
    }

    private WharfBeingService CreateService()
    {
        var config = new ConfigService(_configRoot);
        _ = config.LoadOrCreate();
        return new WharfBeingService(Dispatcher.CurrentDispatcher, config, _root);
    }

    [Fact]
    public void MissingSummary_MeansNoData_AndDoesNotThrow()
    {
        using WharfBeingService service = CreateService();

        Assert.False(service.Snapshot.HasData);
        Assert.False(service.Snapshot.IsStale);
        Assert.Null(service.Snapshot.UpdatedUtc);
        Assert.Equal(0, service.Snapshot.TodaySeconds);
    }

    [Fact]
    public void FreshSummary_IsReadOnConstruction()
    {
        WriteSummary(Json(DateTimeOffset.UtcNow.AddMinutes(-1)));

        using WharfBeingService service = CreateService();

        Assert.True(service.Snapshot.HasData);
        Assert.False(service.Snapshot.IsStale);
        Assert.Equal(8172, service.Snapshot.TodaySeconds);
        Assert.Single(service.Snapshot.TopApps);
        Assert.Equal("Visual Studio Code", service.Snapshot.TopApps[0].Name);
    }

    [Fact]
    public void StaleSummary_IsDataButMarkedStale()
    {
        WriteSummary(Json(DateTimeOffset.UtcNow.AddMinutes(-10)));

        using WharfBeingService service = CreateService();

        Assert.True(service.Snapshot.HasData);
        Assert.True(service.Snapshot.IsStale);
    }

    [Fact]
    public void OlderThan24Hours_MeansNoData()
    {
        WriteSummary(Json(DateTimeOffset.UtcNow.AddHours(-25)));

        using WharfBeingService service = CreateService();

        Assert.False(service.Snapshot.HasData);
    }

    [Fact]
    public void InvalidJson_MeansNoData()
    {
        WriteSummary("{\"schemaVersion\":1,");

        using WharfBeingService service = CreateService();
        Assert.False(service.Snapshot.HasData);

        WriteSummary("{\"schemaVersion\":2,\"updatedUtc\":\"2026-11-26T20:29:00Z\"}");
        service.Refresh();
        Assert.False(service.Snapshot.HasData);
    }

    [Fact]
    public void Refresh_PicksUpNewData_AndRaisesChanged()
    {
        WriteSummary(Json(DateTimeOffset.UtcNow.AddMinutes(-1)));

        using WharfBeingService service = CreateService();
        int changes = 0;
        service.Changed += (_, _) => changes++;

        WriteSummary(Json(DateTimeOffset.UtcNow.AddMinutes(-1), todaySeconds: 9000));
        service.Refresh();

        Assert.Equal(9000, service.Snapshot.TodaySeconds);
        Assert.True(changes >= 1);
    }

    [Fact]
    public void Refresh_WhenTheFileIsGone_MeansNoData()
    {
        WriteSummary(Json(DateTimeOffset.UtcNow.AddMinutes(-1)));

        using WharfBeingService service = CreateService();
        Assert.True(service.Snapshot.HasData);

        File.Delete(SummaryPath);
        service.Refresh();

        Assert.False(service.Snapshot.HasData);
    }

    [Fact]
    public void LaunchPath_UsesTheConfiguredOverride_WhenItExists()
    {
        string fake = Path.Combine(_root, "custom-build", "WharfBeing.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(fake)!);
        File.WriteAllText(fake, "stub");

        var config = new ConfigService(_configRoot);
        var appConfig = ConfigService.CreateDefault();
        appConfig.TopBar.WharfBeingPath = fake;
        config.Save(appConfig);

        using var service = new WharfBeingService(Dispatcher.CurrentDispatcher, config, _root);

        Assert.Equal(fake, service.ResolveLaunchPath());
        Assert.True(service.LaunchPathAvailable);
    }

    [Fact]
    public void LaunchPath_EmptyConfig_SearchesTheLocalAppDataLocation()
    {
        string fake = Path.Combine(_root, "WharfBeing", "WharfBeing.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(fake)!);
        File.WriteAllText(fake, "stub");

        var config = new ConfigService(_configRoot);
        _ = config.LoadOrCreate();

        using var service = new WharfBeingService(Dispatcher.CurrentDispatcher, config, _root);

        Assert.Equal(fake, service.ResolveLaunchPath());
    }
}
