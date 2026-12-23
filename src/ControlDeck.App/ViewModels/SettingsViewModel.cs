using CommunityToolkit.Mvvm.ComponentModel;
using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;

namespace ControlDeck.App.ViewModels;

public sealed partial class SettingsViewModel : ObservableObject
{
    public IReadOnlyList<string> AvailableKeys { get; } =
    [
        "Q", "W", "E", "D", "K", "P", "Space", "F1", "F2", "F8", "F9", "F10", "F11", "F12"
    ];

    [ObservableProperty]
    private bool _hotkeyWin;

    [ObservableProperty]
    private bool _hotkeyAlt;

    [ObservableProperty]
    private bool _hotkeyCtrl;

    [ObservableProperty]
    private bool _hotkeyShift;

    [ObservableProperty]
    private string _hotkeyKey = "Q";

    [ObservableProperty]
    private bool _hideOnEsc;

    [ObservableProperty]
    private bool _hideOnFocusLoss;

    [ObservableProperty]
    private bool _alwaysOnTop;

    [ObservableProperty]
    private int _selectedThemeIndex;

    [ObservableProperty]
    private int _selectedBackdropIndex;

    [ObservableProperty]
    private int _selectedLanguageIndex;

    [ObservableProperty]
    private double _softCloseTimeoutSeconds = 4;

    [ObservableProperty]
    private bool _startWithWindows;

    [ObservableProperty]
    private bool _lateNightSuggestionsEnabled = true;

    [ObservableProperty]
    private bool _gameOptimizationEnabled = true;

    [ObservableProperty]
    private bool _autoCheckUpdates = true;

    [ObservableProperty]
    private bool _showMonitorMapOnSingleDisplay;

    public string SettingsFilePath { get; }
    public string LogDirectoryPath { get; }
    public string CurrentVersion { get; }

    public string HotkeyPreview => BuildHotkeyConfig().FormatDisplay();

    private readonly AppSettings _source;

    public SettingsViewModel(ISettingsService settingsService, IUpdateService updateService, AppLogger logger)
    {
        _source = settingsService.Current;
        SettingsFilePath = settingsService.SettingsFilePath;
        LogDirectoryPath = logger.LogDirectoryPath;
        CurrentVersion = $"v{updateService.CurrentVersion}";

        HotkeyWin = _source.Hotkey.Win;
        HotkeyAlt = _source.Hotkey.Alt;
        HotkeyCtrl = _source.Hotkey.Ctrl;
        HotkeyShift = _source.Hotkey.Shift;
        HotkeyKey = AvailableKeys.Contains(_source.Hotkey.Key, StringComparer.OrdinalIgnoreCase)
            ? AvailableKeys.First(k => string.Equals(k, _source.Hotkey.Key, StringComparison.OrdinalIgnoreCase))
            : "Q";

        HideOnEsc = _source.HideOnEsc;
        HideOnFocusLoss = _source.HideOnFocusLoss;
        AlwaysOnTop = _source.AlwaysOnTop;
        SelectedThemeIndex = (int)_source.Theme;
        SelectedBackdropIndex = (int)_source.Backdrop;
        SelectedLanguageIndex = (int)_source.Language;
        SoftCloseTimeoutSeconds = _source.SoftCloseTimeoutSeconds;
        StartWithWindows = _source.StartWithWindows;
        LateNightSuggestionsEnabled = _source.LateNightSuggestionsEnabled;
        GameOptimizationEnabled = _source.GameOptimizationEnabled;
        AutoCheckUpdates = _source.AutoCheckUpdates;
        ShowMonitorMapOnSingleDisplay = _source.ShowMonitorMapOnSingleDisplay;
    }

    partial void OnHotkeyWinChanged(bool value) => OnPropertyChanged(nameof(HotkeyPreview));
    partial void OnHotkeyAltChanged(bool value) => OnPropertyChanged(nameof(HotkeyPreview));
    partial void OnHotkeyCtrlChanged(bool value) => OnPropertyChanged(nameof(HotkeyPreview));
    partial void OnHotkeyShiftChanged(bool value) => OnPropertyChanged(nameof(HotkeyPreview));
    partial void OnHotkeyKeyChanged(string value) => OnPropertyChanged(nameof(HotkeyPreview));

    public HotkeyConfig BuildHotkeyConfig() => new()
    {
        Win = HotkeyWin,
        Alt = HotkeyAlt,
        Ctrl = HotkeyCtrl,
        Shift = HotkeyShift,
        Key = HotkeyKey
    };

    public AppSettings BuildUpdatedSettings() => new()
    {
        Hotkey = BuildHotkeyConfig(),
        HideOnEsc = HideOnEsc,
        HideOnFocusLoss = HideOnFocusLoss,
        AlwaysOnTop = AlwaysOnTop,
        Theme = (AppThemePreference)Math.Clamp(SelectedThemeIndex, 0, 2),
        Backdrop = (BackdropPreference)Math.Clamp(SelectedBackdropIndex, 0, 1),
        Language = (AppLanguagePreference)Math.Clamp(SelectedLanguageIndex, 0, 2),
        SoftCloseTimeoutSeconds = Math.Clamp((int)Math.Round(SoftCloseTimeoutSeconds), 2, 15),
        DefaultTimerAction = _source.DefaultTimerAction,
        StartWithWindows = StartWithWindows,
        AutostartInitialized = _source.AutostartInitialized,
        OnboardingCompleted = _source.OnboardingCompleted,
        OnboardingVersion = _source.OnboardingVersion,
        LateNightSuggestionsEnabled = LateNightSuggestionsEnabled,
        LateNightStartHour = _source.LateNightStartHour,
        GameOptimizationEnabled = GameOptimizationEnabled,
        AutoCheckUpdates = AutoCheckUpdates,
        SkippedUpdateVersion = _source.SkippedUpdateVersion,
        UpdateSnoozedUntilUtc = _source.UpdateSnoozedUntilUtc,
        VpnSetupCompleted = _source.VpnSetupCompleted,
        SelectedVpnId = _source.SelectedVpnId,
        ShowMonitorMapOnSingleDisplay = ShowMonitorMapOnSingleDisplay,
        SavedLidAcAction = _source.SavedLidAcAction,
        SavedLidDcAction = _source.SavedLidDcAction,
        WhitelistProcesses = [.. _source.WhitelistProcesses]
    };
}
