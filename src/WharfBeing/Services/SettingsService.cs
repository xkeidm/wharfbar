using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using WharfBeing.Models;

namespace WharfBeing.Services;

/// <summary>Owns settings.json: load with defaults, atomic save, and a change notification.</summary>
internal sealed class SettingsService
{
    private readonly object _gate = new();
    private readonly JsonSerializerOptions _json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _path;
    private SettingsModel _current;

    /// <param name="path">Optional settings file path; tests pass a temp file.</param>
    internal SettingsService(string? path = null)
    {
        _path = path ?? AppPaths.SettingsPath;
        _current = Load();
    }

    internal SettingsModel Current
    {
        get
        {
            lock (_gate)
            {
                return _current;
            }
        }
    }

    /// <summary>Raised after a save; UI pages re-read <see cref="Current"/>.</summary>
    internal event EventHandler? Changed;

    private SettingsModel Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                string text = File.ReadAllText(_path);
                SettingsModel? loaded = JsonSerializer.Deserialize<SettingsModel>(text, _json);
                if (loaded is not null)
                {
                    Normalize(loaded);
                    return loaded;
                }
            }
        }
        catch (Exception ex)
        {
            CrashLog.Write("settings-load", ex);
            TryBackupCorrupt();
        }

        var fresh = new SettingsModel();
        Normalize(fresh);
        return fresh;
    }

    private void TryBackupCorrupt()
    {
        try
        {
            if (File.Exists(_path))
            {
                File.Copy(_path, _path + ".broken", overwrite: true);
            }
        }
        catch
        {
            // Best effort only.
        }
    }

    private static void Normalize(SettingsModel settings)
    {
        settings.SchemaVersion = SettingsModel.CurrentSchemaVersion;
        settings.IdleThresholdSeconds = Math.Clamp(settings.IdleThresholdSeconds, 15, 900);
        settings.RetentionDays = Math.Clamp(settings.RetentionDays, 7, 3650);
        settings.DailyGoalMinutes = Math.Clamp(settings.DailyGoalMinutes, 0, 1440);
        settings.BreakIntervalMinutes = Math.Clamp(settings.BreakIntervalMinutes, 10, 240);
        settings.FirstDayOfWeek = settings.FirstDayOfWeek is >= 1 and <= 7 ? settings.FirstDayOfWeek : 1;
        settings.Limits ??= [];
        settings.ExcludedApps ??= [];
        settings.CategoryOverrides ??= [];
        foreach (LimitRule rule in settings.Limits)
        {
            rule.DailyMinutes = Math.Clamp(rule.DailyMinutes, 1, 1440);
            rule.WarnPercent = Math.Clamp(rule.WarnPercent, 10, 100);
            if (string.IsNullOrWhiteSpace(rule.Id))
            {
                rule.Id = Guid.NewGuid().ToString("N");
            }
        }
    }

    /// <summary>Saves the current model atomically (temp + replace), then notifies listeners.</summary>
    internal void Save()
    {
        SettingsModel snapshot;
        lock (_gate)
        {
            snapshot = _current;
        }

        try
        {
            AppPaths.EnsureCreated();
            string json = JsonSerializer.Serialize(snapshot, _json);
            string temp = _path + ".tmp";
            File.WriteAllText(temp, json);
            File.Move(temp, _path, overwrite: true);
        }
        catch (Exception ex)
        {
            CrashLog.Write("settings-save", ex);
            return;
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Mutates and saves in one step so callers never forget the save.</summary>
    internal void Update(Action<SettingsModel> mutate)
    {
        lock (_gate)
        {
            mutate(_current);
            Normalize(_current);
        }

        Save();
    }
}
