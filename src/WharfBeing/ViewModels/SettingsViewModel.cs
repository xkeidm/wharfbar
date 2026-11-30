using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WharfBeing.Models;
using WharfBeing.Services;
using Wpf.Ui.Controls;

namespace WharfBeing.ViewModels;

/// <summary>
/// Settings ("Ayarlar") logic. Every preference writes through
/// <see cref="SettingsService.Update"/> the moment it changes — there is no save button — and the
/// side effects (autostart, theme, tracking pause) follow in the same call. Getters always read the
/// live settings model so external changes (title-bar pause, Ctrl+P) show up on refresh.
/// </summary>
public sealed class SettingsViewModel : ObservableObject
{
    private const int ExportMessageSeconds = 8;
    private const int ClearConfirmSeconds = 4;
    private const int ClearMessageSeconds = 6;

    private readonly DispatcherTimer _exportTimer;
    private readonly DispatcherTimer _clearConfirmTimer;
    private readonly DispatcherTimer _clearMessageTimer;

    private bool _loading;
    private bool _clearArmed;
    private bool _hasExcludedApps;
    private long _rowCount;
    private string _dataPath = string.Empty;

    public SettingsViewModel()
    {
        ThemeOptions =
        [
            new SettingOption("system", 0, "Sistem"),
            new SettingOption("light", 1, "Açık"),
            new SettingOption("dark", 2, "Koyu"),
        ];

        IdleThresholdOptions =
        [
            new SettingOption("30", 30, "30 saniye"),
            new SettingOption("60", 60, "1 dakika"),
            new SettingOption("120", 120, "2 dakika"),
            new SettingOption("300", 300, "5 dakika"),
        ];

        BreakIntervalOptions =
        [
            new SettingOption("20", 20, "20 dakika"),
            new SettingOption("30", 30, "30 dakika"),
            new SettingOption("45", 45, "45 dakika"),
            new SettingOption("60", 60, "60 dakika"),
            new SettingOption("90", 90, "90 dakika"),
        ];

        RetentionOptions =
        [
            new SettingOption("90", 90, "90 gün"),
            new SettingOption("180", 180, "180 gün"),
            new SettingOption("365", 365, "365 gün"),
        ];

        AccentPresets =
        [
            new AccentPreset("#4D7DFF", "Mavi"),
            new AccentPreset("#8B5CF6", "Mor"),
            new AccentPreset("#EC4899", "Pembe"),
            new AccentPreset("#F28C28", "Turuncu"),
            new AccentPreset("#2FB37A", "Yeşil"),
            new AccentPreset("#22A5C9", "Turkuaz"),
            new AccentPreset("#D6554A", "Kırmızı"),
            new AccentPreset("#7A8394", "Gri"),
        ];

        ShortcutRows =
        [
            new ShortcutRow("Ctrl+1 – Ctrl+6", "Sayfalar arasında geçiş yap"),
            new ShortcutRow("Ctrl+P", "Takibi duraklat veya sürdür"),
            new ShortcutRow("F5", "Verileri yenile"),
        ];

        VersionText = $"Sürüm {AppInfo.DisplayVersion}";

        ExportCsvCommand = new RelayCommand(_ => ExportCsv());
        ExportJsonCommand = new RelayCommand(_ => ExportJson());
        ClearDataCommand = new RelayCommand(_ => ClearAllData());
        RemoveExcludedAppCommand = new RelayCommand(RemoveExcludedApp);

        _exportTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(ExportMessageSeconds) };
        _exportTimer.Tick += (_, _) =>
        {
            _exportTimer.Stop();
            ExportMessages.Clear();
        };

        _clearConfirmTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(ClearConfirmSeconds) };
        _clearConfirmTimer.Tick += (_, _) =>
        {
            _clearConfirmTimer.Stop();
            IsClearArmed = false;
        };

        _clearMessageTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(ClearMessageSeconds) };
        _clearMessageTimer.Tick += (_, _) =>
        {
            _clearMessageTimer.Stop();
            ClearMessages.Clear();
        };

        Refresh();
    }

    // ---------------------------------------------------------------- Genel

    public bool StartWithWindows
    {
        get => Read(settings => settings.StartWithWindows);
        set
        {
            if (_loading || value == StartWithWindows)
            {
                return;
            }

            AppServices.Settings.Update(settings => settings.StartWithWindows = value);
            AppServices.Autostart.Apply(value);
            OnPropertyChanged();
        }
    }

    public bool StartMinimized
    {
        get => Read(settings => settings.StartMinimized);
        set
        {
            if (_loading || value == StartMinimized)
            {
                return;
            }

            AppServices.Settings.Update(settings => settings.StartMinimized = value);
            OnPropertyChanged();
        }
    }

    public bool ShowTrayIcon
    {
        get => Read(settings => settings.ShowTrayIcon);
        set
        {
            if (_loading || value == ShowTrayIcon)
            {
                return;
            }

            AppServices.Settings.Update(settings => settings.ShowTrayIcon = value);
            OnPropertyChanged();
        }
    }

    /// <summary>Checked means paused: the UI switch is the inverse of <see cref="SettingsModel.TrackingEnabled"/>.</summary>
    public bool IsTrackingPaused
    {
        get => !Read(settings => settings.TrackingEnabled);
        set
        {
            if (_loading)
            {
                return;
            }

            bool enabled = !value;
            if (enabled == Read(settings => settings.TrackingEnabled))
            {
                return;
            }

            AppServices.Settings.Update(settings => settings.TrackingEnabled = enabled);
            AppServices.Tracking.SetTrackingEnabled(enabled);
            OnPropertyChanged();
        }
    }

    public int IdleThresholdSeconds
    {
        get => Read(settings => settings.IdleThresholdSeconds);
        set
        {
            if (_loading || value <= 0 || value == IdleThresholdSeconds)
            {
                return;
            }

            AppServices.Settings.Update(settings => settings.IdleThresholdSeconds = value);
            OnPropertyChanged();
        }
    }

    public ObservableCollection<SettingOption> ThemeOptions { get; }

    public ObservableCollection<SettingOption> IdleThresholdOptions { get; }

    public ObservableCollection<SettingOption> BreakIntervalOptions { get; }

    public ObservableCollection<SettingOption> RetentionOptions { get; }

    // ---------------------------------------------------------------- Görünüm

    public string Theme
    {
        get => Read(settings => settings.Theme);
        set
        {
            if (_loading || string.IsNullOrWhiteSpace(value) || string.Equals(value, Theme, StringComparison.Ordinal))
            {
                return;
            }

            AppServices.Settings.Update(settings => settings.Theme = value);
            AppServices.Theme.ApplyFromSettings();
            OnPropertyChanged();
        }
    }

    public bool UseSystemAccent
    {
        get => Read(settings => settings.UseSystemAccent);
        set
        {
            if (_loading || value == UseSystemAccent)
            {
                return;
            }

            AppServices.Settings.Update(settings => settings.UseSystemAccent = value);
            AppServices.Theme.ApplyFromSettings();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ShowAccentPresets));
        }
    }

    public bool ShowAccentPresets => !Read(settings => settings.UseSystemAccent);

    public ObservableCollection<AccentPreset> AccentPresets { get; }

    /// <summary>Selecting a swatch turns the system accent off and re-applies the theme live.</summary>
    internal void SelectAccent(AccentPreset? preset)
    {
        if (preset is null)
        {
            return;
        }

        try
        {
            AppServices.Settings.Update(settings =>
            {
                settings.UseSystemAccent = false;
                settings.AccentColor = preset.Hex;
            });
            AppServices.Theme.ApplyFromSettings();
            UpdateAccentSelection(preset.Hex);
            OnPropertyChanged(nameof(UseSystemAccent));
            OnPropertyChanged(nameof(ShowAccentPresets));
        }
        catch (Exception ex)
        {
            CrashLog.Write("settings-accent", ex);
        }
    }

    // ---------------------------------------------------------------- Bildirimler

    public bool LimitNotificationsEnabled
    {
        get => Read(settings => settings.LimitNotificationsEnabled);
        set
        {
            if (_loading || value == LimitNotificationsEnabled)
            {
                return;
            }

            AppServices.Settings.Update(settings => settings.LimitNotificationsEnabled = value);
            OnPropertyChanged();
        }
    }

    public bool ShieldEnabled
    {
        get => Read(settings => settings.ShieldEnabled);
        set
        {
            if (_loading || value == ShieldEnabled)
            {
                return;
            }

            AppServices.Settings.Update(settings => settings.ShieldEnabled = value);
            OnPropertyChanged();
        }
    }

    public bool BreakReminderEnabled
    {
        get => Read(settings => settings.BreakReminderEnabled);
        set
        {
            if (_loading || value == BreakReminderEnabled)
            {
                return;
            }

            AppServices.Settings.Update(settings => settings.BreakReminderEnabled = value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(BreakIntervalEnabled));
        }
    }

    public bool BreakIntervalEnabled => Read(settings => settings.BreakReminderEnabled);

    public int BreakIntervalMinutes
    {
        get => Read(settings => settings.BreakIntervalMinutes);
        set
        {
            if (_loading || value <= 0 || value == BreakIntervalMinutes)
            {
                return;
            }

            AppServices.Settings.Update(settings => settings.BreakIntervalMinutes = value);
            OnPropertyChanged();
        }
    }

    public bool WeeklySummaryEnabled
    {
        get => Read(settings => settings.WeeklySummaryEnabled);
        set
        {
            if (_loading || value == WeeklySummaryEnabled)
            {
                return;
            }

            AppServices.Settings.Update(settings => settings.WeeklySummaryEnabled = value);
            OnPropertyChanged();
        }
    }

    // ---------------------------------------------------------------- Veri ve gizlilik

    public int RetentionDays
    {
        get => Read(settings => settings.RetentionDays);
        set
        {
            if (_loading || value <= 0 || value == RetentionDays)
            {
                return;
            }

            AppServices.Settings.Update(settings => settings.RetentionDays = value);
            OnPropertyChanged();
        }
    }

    public string RowCountText => $"{_rowCount.ToString("N0", TextFormat.Tr)} satır";

    public string DataPathText => _dataPath;

    public ObservableCollection<StatusMessage> ExportMessages { get; } = [];

    public ObservableCollection<StatusMessage> ClearMessages { get; } = [];

    public ICommand ExportCsvCommand { get; }

    public ICommand ExportJsonCommand { get; }

    public ICommand ClearDataCommand { get; }

    public bool IsClearArmed
    {
        get => _clearArmed;
        private set
        {
            if (SetProperty(ref _clearArmed, value))
            {
                OnPropertyChanged(nameof(ClearDataButtonText));
            }
        }
    }

    public string ClearDataButtonText => _clearArmed ? "Emin misin? Onayla" : "Tüm verileri sil";

    public ObservableCollection<ExcludedAppRow> ExcludedApps { get; } = [];

    public bool HasExcludedApps
    {
        get => _hasExcludedApps;
        private set => SetProperty(ref _hasExcludedApps, value);
    }

    public ICommand RemoveExcludedAppCommand { get; }

    // ---------------------------------------------------------------- Kısayollar / Hakkında

    public ObservableCollection<ShortcutRow> ShortcutRows { get; }

    public string VersionText { get; }

    // ---------------------------------------------------------------- refresh

    /// <summary>Re-reads settings and data statistics. Never writes back, so it is safe on every event.</summary>
    internal void Refresh()
    {
        try
        {
            _loading = true;
            SettingsModel settings = AppServices.Settings.Current;

            OnPropertyChanged(
                nameof(StartWithWindows),
                nameof(StartMinimized),
                nameof(ShowTrayIcon),
                nameof(IsTrackingPaused),
                nameof(IdleThresholdSeconds),
                nameof(Theme),
                nameof(UseSystemAccent),
                nameof(ShowAccentPresets),
                nameof(LimitNotificationsEnabled),
                nameof(ShieldEnabled),
                nameof(BreakReminderEnabled),
                nameof(BreakIntervalEnabled),
                nameof(BreakIntervalMinutes),
                nameof(WeeklySummaryEnabled),
                nameof(RetentionDays));

            UpdateAccentSelection(settings.AccentColor);
            RefreshExcludedApps(settings);

            _rowCount = AppServices.Repository.RowCount();
            _dataPath = AppPaths.DataDirectory;
            OnPropertyChanged(nameof(RowCountText));
            OnPropertyChanged(nameof(DataPathText));

            _loading = false;
        }
        catch (Exception ex)
        {
            _loading = false;
            CrashLog.Write("settings-refresh", ex);
        }
    }

    /// <summary>Stops transient timers and disarms the destructive action when the page goes away.</summary>
    internal void OnPageHidden()
    {
        _exportTimer.Stop();
        _clearConfirmTimer.Stop();
        _clearMessageTimer.Stop();
        ExportMessages.Clear();
        ClearMessages.Clear();
        IsClearArmed = false;
    }

    private void RefreshExcludedApps(SettingsModel settings)
    {
        Dictionary<string, AppRecord> registry;
        try
        {
            registry = AppServices.Repository.LoadApps();
        }
        catch (Exception ex)
        {
            CrashLog.Write("settings-load-apps", ex);
            registry = new Dictionary<string, AppRecord>(StringComparer.Ordinal);
        }

        ExcludedApps.Clear();
        foreach (string appKey in settings.ExcludedApps)
        {
            string displayName = registry.TryGetValue(appKey, out AppRecord? record)
                                 && !string.IsNullOrWhiteSpace(record.DisplayName)
                ? record.DisplayName
                : UsageAggregator.FriendlyName(appKey);
            ExcludedApps.Add(new ExcludedAppRow(appKey, displayName));
        }

        HasExcludedApps = ExcludedApps.Count > 0;
    }

    private void UpdateAccentSelection(string? accentColor)
    {
        foreach (AccentPreset preset in AccentPresets)
        {
            preset.IsSelected = string.Equals(preset.Hex, accentColor, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---------------------------------------------------------------- actions

    private void ExportCsv()
    {
        try
        {
            string path = AppServices.Export.ExportCsv(30);
            ExportService.RevealInExplorer(path);
            ShowExportMessage($"CSV hazır: {path}", success: true);
        }
        catch (Exception ex)
        {
            CrashLog.Write("settings-export-csv", ex);
            ShowExportMessage("CSV dışa aktarılamadı. Ayrıntılar günlük dosyasında.", success: false);
        }
    }

    private void ExportJson()
    {
        try
        {
            string path = AppServices.Export.ExportSummaryJson();
            ExportService.RevealInExplorer(path);
            ShowExportMessage($"JSON özet hazır: {path}", success: true);
        }
        catch (Exception ex)
        {
            CrashLog.Write("settings-export-json", ex);
            ShowExportMessage("JSON özet yazılamadı. Ayrıntılar günlük dosyasında.", success: false);
        }
    }

    private void ShowExportMessage(string text, bool success)
    {
        ExportMessages.Clear();
        ExportMessages.Add(new StatusMessage(
            text,
            success ? SymbolRegular.CheckmarkCircle24 : SymbolRegular.Warning24,
            StatusBrush(success)));
        _exportTimer.Stop();
        _exportTimer.Start();
    }

    /// <summary>Two-step inline confirmation; the second click inside four seconds clears the database.</summary>
    private void ClearAllData()
    {
        if (!_clearArmed)
        {
            IsClearArmed = true;
            _clearConfirmTimer.Stop();
            _clearConfirmTimer.Start();
            return;
        }

        _clearConfirmTimer.Stop();
        IsClearArmed = false;

        try
        {
            AppServices.Repository.ClearAllData();
            AppServices.RaiseDataChanged();
            ClearMessages.Clear();
            ClearMessages.Add(new StatusMessage(
                "Tüm kullanım verileri silindi. Yeni kayıtlar hemen başlar.",
                SymbolRegular.CheckmarkCircle24,
                StatusBrush(true)));
            _clearMessageTimer.Stop();
            _clearMessageTimer.Start();
            Refresh();
        }
        catch (Exception ex)
        {
            CrashLog.Write("settings-clear-data", ex);
            ClearMessages.Clear();
            ClearMessages.Add(new StatusMessage(
                "Veriler silinemedi. Ayrıntılar günlük dosyasında.",
                SymbolRegular.Warning24,
                StatusBrush(false)));
            _clearMessageTimer.Stop();
            _clearMessageTimer.Start();
        }
    }

    private void RemoveExcludedApp(object? parameter)
    {
        if (parameter is not ExcludedAppRow row)
        {
            return;
        }

        try
        {
            AppServices.Settings.Update(settings => settings.ExcludedApps.Remove(row.AppKey));
            AppServices.RaiseDataChanged();
            Refresh();
        }
        catch (Exception ex)
        {
            CrashLog.Write("settings-remove-excluded", ex);
        }
    }

    private static T Read<T>(Func<SettingsModel, T> selector) => selector(AppServices.Settings.Current);

    private static Brush StatusBrush(bool success)
    {
        string key = success ? "SystemFillColorSuccessBrush" : "SystemFillColorCriticalBrush";
        Color fallback = success ? Color.FromRgb(0x2F, 0xB3, 0x7A) : Color.FromRgb(0xD6, 0x55, 0x4A);
        return Application.Current?.TryFindResource(key) as Brush ?? new SolidColorBrush(fallback);
    }

    // ---------------------------------------------------------------- row models

    /// <summary>One combo box entry; <see cref="Key"/> drives string settings, <see cref="Value"/> int settings.</summary>
    public sealed class SettingOption
    {
        public SettingOption(string key, int value, string label)
        {
            Key = key;
            Value = value;
            Label = label;
        }

        public string Key { get; }

        public int Value { get; }

        public string Label { get; }
    }

    /// <summary>A preset accent colour swatch with its own selection ring state.</summary>
    public sealed class AccentPreset : ObservableObject
    {
        private bool _isSelected;

        public AccentPreset(string hex, string name)
        {
            Hex = hex;
            Name = name;
            Brush = CreateBrush(hex);
        }

        public string Hex { get; }

        public string Name { get; }

        public Brush Brush { get; }

        public bool IsSelected
        {
            get => _isSelected;
            set => SetProperty(ref _isSelected, value);
        }

        private static Brush CreateBrush(string hex)
        {
            try
            {
                if (ColorConverter.ConvertFromString(hex) is Color color)
                {
                    var brush = new SolidColorBrush(color);
                    brush.Freeze();
                    return brush;
                }
            }
            catch
            {
                // Fall through to the neutral swatch.
            }

            return Brushes.Gray;
        }
    }

    /// <summary>Transient inline status line (export result, data deletion result).</summary>
    public sealed class StatusMessage
    {
        public StatusMessage(string text, SymbolRegular symbol, Brush brush)
        {
            Text = text;
            Symbol = symbol;
            Brush = brush;
        }

        public string Text { get; }

        public SymbolRegular Symbol { get; }

        public Brush Brush { get; }
    }

    /// <summary>One excluded-application row.</summary>
    public sealed class ExcludedAppRow
    {
        public ExcludedAppRow(string appKey, string displayName)
        {
            AppKey = appKey;
            DisplayName = displayName;
        }

        public string AppKey { get; }

        public string DisplayName { get; }
    }

    /// <summary>One read-only keyboard shortcut row.</summary>
    public sealed class ShortcutRow
    {
        public ShortcutRow(string keys, string description)
        {
            Keys = keys;
            Description = description;
        }

        public string Keys { get; }

        public string Description { get; }
    }
}
