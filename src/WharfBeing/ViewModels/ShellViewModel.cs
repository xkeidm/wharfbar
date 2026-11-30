using System.Windows.Input;
using System.Windows.Media;
using WharfBeing.Models;
using WharfBeing.Services;
using Wpf.Ui.Controls;

namespace WharfBeing.ViewModels;

/// <summary>Title-bar state for the shell: tracking status, today's total, pause and focus chips.</summary>
public sealed class ShellViewModel : ObservableObject
{
    private string _todayText = "Bugün 0 dk";
    private string _statusText = "Takip aktif";
    private string _activeAppText = string.Empty;
    private bool _isPaused;
    private bool _isFocusRunning;
    private string _focusChipText = string.Empty;
    private SymbolRegular _pauseSymbol = SymbolRegular.Pause24;
    private Brush _statusBrush = Brushes.Gray;

    public ShellViewModel()
    {
        TogglePauseCommand = new RelayCommand(TogglePause);
        StartFocusCommand = new RelayCommand(() => (System.Windows.Application.Current as App)?.StartQuickFocus());
        OpenSettingsCommand = new RelayCommand(() => AppServices.Navigation.NavigateToSettings());
        OpenFocusCommand = new RelayCommand(() => AppServices.Navigation.Navigate("focus"));
        Refresh();
    }

    public string TodayText
    {
        get => _todayText;
        private set => SetProperty(ref _todayText, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string ActiveAppText
    {
        get => _activeAppText;
        private set
        {
            if (SetProperty(ref _activeAppText, value))
            {
                OnPropertyChanged(nameof(ActiveAppVisible));
            }
        }
    }

    public bool ActiveAppVisible => !string.IsNullOrWhiteSpace(ActiveAppText);

    public bool IsPaused
    {
        get => _isPaused;
        private set => SetProperty(ref _isPaused, value);
    }

    public SymbolRegular PauseSymbol
    {
        get => _pauseSymbol;
        private set => SetProperty(ref _pauseSymbol, value);
    }

    public bool IsFocusRunning
    {
        get => _isFocusRunning;
        private set => SetProperty(ref _isFocusRunning, value);
    }

    public string FocusChipText
    {
        get => _focusChipText;
        private set => SetProperty(ref _focusChipText, value);
    }

    public Brush StatusBrush
    {
        get => _statusBrush;
        private set => SetProperty(ref _statusBrush, value);
    }

    public string PauseTooltip => IsPaused ? "Takibi sürdür" : "Takibi duraklat";

    public string VersionText => $"WharfBeing {AppInfo.DisplayVersion}";

    public ICommand TogglePauseCommand { get; }

    public ICommand StartFocusCommand { get; }

    public ICommand OpenSettingsCommand { get; }

    public ICommand OpenFocusCommand { get; }

    private static void TogglePause() => (_ = System.Windows.Application.Current as App)?.TogglePause();

    internal void Refresh()
    {
        SettingsModel settings = AppServices.Settings.Current;
        IsPaused = !settings.TrackingEnabled;
        PauseSymbol = IsPaused ? SymbolRegular.Play24 : SymbolRegular.Pause24;
        OnPropertyChanged(nameof(PauseTooltip));

        StatusBrush = Brush("SystemFillColorSuccessBrush", Color.FromRgb(0x2F, 0xB3, 0x7A));
        if (IsPaused)
        {
            StatusText = "Duraklatıldı";
            StatusBrush = Brush("SystemFillColorCautionBrush", Color.FromRgb(0xF2, 0x8C, 0x28));
        }

        ApplyFocusState();
    }

    internal void ApplyTrackedState(TrackingSnapshot snapshot, FocusService focus)
    {
        TodayText = $"Bugün {TextFormat.Duration(snapshot.TodaySeconds)}";
        IsPaused = !snapshot.TrackingEnabled;

        StatusBrush = Brush("SystemFillColorSuccessBrush", Color.FromRgb(0x2F, 0xB3, 0x7A));
        switch (snapshot.State)
        {
            case TrackingState.Paused:
                StatusText = "Duraklatıldı";
                StatusBrush = Brush("SystemFillColorCautionBrush", Color.FromRgb(0xF2, 0x8C, 0x28));
                ActiveAppText = string.Empty;
                break;
            case TrackingState.Locked:
                StatusText = "Kilitli";
                StatusBrush = Brush("TextFillColorSecondaryBrush", Color.FromRgb(0x9E, 0xA2, 0xA8));
                ActiveAppText = string.Empty;
                break;
            case TrackingState.Idle:
                StatusText = "Boşta";
                StatusBrush = Brush("TextFillColorSecondaryBrush", Color.FromRgb(0x9E, 0xA2, 0xA8));
                ActiveAppText = string.Empty;
                break;
            default:
                StatusText = "Takip aktif";
                ActiveAppText = snapshot.ActiveAppName ?? string.Empty;
                break;
        }

        PauseSymbol = snapshot.TrackingEnabled ? SymbolRegular.Pause24 : SymbolRegular.Play24;
        ApplyFocusState(focus);
    }

    internal void ApplyFocusState(FocusService? focus = null)
    {
        focus ??= AppServices.Focus;
        IsFocusRunning = focus.IsRunning;
        FocusChipText = focus.IsRunning ? $"Odak {focus.RemainingText()}" : string.Empty;
    }

    private static Brush Brush(string resourceKey, Color fallback)
        => System.Windows.Application.Current?.TryFindResource(resourceKey) as Brush
           ?? new SolidColorBrush(fallback);
}
