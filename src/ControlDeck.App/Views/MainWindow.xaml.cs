using System.ComponentModel;
using System.Diagnostics;
using ControlDeck.App.Helpers;
using ControlDeck.App.ViewModels;
using ControlDeck.Core.Interop;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;
using Microsoft.UI;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Graphics;
using Windows.System;
using WinRT.Interop;

namespace ControlDeck.App.Views;

public sealed partial class MainWindow : Window
{
    private const int DefaultLogicalWidth = 480;
    private const int DefaultLogicalHeight = 700;

    private readonly ISettingsService _settingsService;
    private readonly ITimerService _timerService;
    private readonly IPowerService _powerService;
    private readonly ISmartShutdownService _smartShutdownService;
    private readonly IResourceOptimizationService _resourceOptimization;
    private readonly IUpdateService _updateService;
    private readonly FluentMotionHelper _motionHelper;
    private readonly UiDispatcher _dispatcher;
    private readonly AppLogger _logger;

    private nint _hwnd;
    private WindowMessageRouter? _messageRouter;
    private TrayIconService? _trayIconService;
    private GlobalHotkeyService? _hotkeyService;

    private int _previousTabIndex = -1;
    private bool _isDialogOpen;
    private bool _isOnboardingActive;
    private bool _isHiding;
    private bool _isExiting;
    private bool _isVisibleState;

    public MainViewModel ViewModel { get; }
    public AppStrings Strings => AppStrings.Instance;
    public event EventHandler<bool>? DeckVisibilityChanged;

    public MainWindow(
        MainViewModel viewModel,
        ISettingsService settingsService,
        ITimerService timerService,
        IPowerService powerService,
        ISmartShutdownService smartShutdownService,
        IResourceOptimizationService resourceOptimization,
        IUpdateService updateService,
        FluentMotionHelper motionHelper,
        UiDispatcher dispatcher,
        AppLogger logger)
    {
        ViewModel = viewModel;
        _settingsService = settingsService;
        _timerService = timerService;
        _powerService = powerService;
        _smartShutdownService = smartShutdownService;
        _resourceOptimization = resourceOptimization;
        _updateService = updateService;
        _motionHelper = motionHelper;
        _dispatcher = dispatcher;
        _logger = logger;

        InitializeComponent();

        _dispatcher.Initialize(DispatcherQueue);
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        ViewModel.TrayTooltipChanged += OnTrayTooltipChanged;
        _motionHelper.VisualPreferencesChanged += OnVisualPreferencesChanged;
        _settingsService.SettingsChanged += OnSettingsChanged;
        Activated += OnWindowActivated;
        OnboardingHost.Completed += OnOnboardingCompleted;
    }

    public void StartOnboarding()
    {
        _dispatcher.Enqueue(() =>
        {
            _isOnboardingActive = true;
            TabBarContainer.Visibility = Visibility.Collapsed;
            ContentFrame.Visibility = Visibility.Collapsed;
            StatusInfoBar.Visibility = Visibility.Collapsed;
            SettingsButton.IsEnabled = false;
            OnboardingHost.Visibility = Visibility.Visible;
            OnboardingHost.StartSequence();
        });
    }

    private void OnOnboardingCompleted(object? sender, EventArgs e)
    {
        var updated = _settingsService.Current;
        if (!updated.OnboardingCompleted || updated.OnboardingVersion < AppSettings.CurrentOnboardingVersion)
        {
            updated.OnboardingCompleted = true;
            updated.OnboardingVersion = AppSettings.CurrentOnboardingVersion;
            _settingsService.Save(updated);
        }

        _motionHelper.AnimateFadeOut(OnboardingHost, () =>
        {
            _dispatcher.Enqueue(() =>
            {
                OnboardingHost.Visibility = Visibility.Collapsed;
                TabBarContainer.Visibility = Visibility.Visible;
                ContentFrame.Visibility = Visibility.Visible;
                StatusInfoBar.Visibility = Visibility.Visible;
                SettingsButton.IsEnabled = true;
                _isOnboardingActive = false;
                _motionHelper.AnimateOnboardingReveal(ContentFrame);
                RefreshActivePageData();
            });
        });
    }

    public nint WindowHandle => _hwnd;

    public Visibility ToVisibility(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    public Visibility ToInvertedVisibility(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    public double ToOpacity(bool active) => active ? 1.0 : 0.4;

    public void SetDialogOpen(bool isOpen) => _isDialogOpen = isOpen;

    public void InitializeDeck(bool startHidden)
    {
        _hwnd = WindowNative.GetWindowHandle(this);

        ConfigureWindowChrome();
        ApplyThemeAndBackdrop(_settingsService.Current);
        PositionNearSystemTray();

        SetupSystemIntegration();

        // Navigate initial module.
        NavigateToTab(0, suppressAnimation: true);

        if (startHidden)
        {
            AppWindow.Hide();
            _isVisibleState = false;
        }
        else
        {
            ShowFromTray();
            if (!_settingsService.Current.OnboardingCompleted ||
                _settingsService.Current.OnboardingVersion < AppSettings.CurrentOnboardingVersion)
            {
                StartOnboarding();
            }
        }
    }

    public void ShowFromTray(bool focusPowerTab = false)
    {
        _dispatcher.Enqueue(() =>
        {
            _isHiding = false;
            PositionNearSystemTray();
            ApplyAlwaysOnTop(_settingsService.Current.AlwaysOnTop);
            AppWindow.Show();
            Activate();
            NativeWindowMethods.SetForegroundWindow(_hwnd);
            _isVisibleState = true;
            _resourceOptimization.OnAppShown();
            DeckVisibilityChanged?.Invoke(this, true);
            _motionHelper.AnimateWindowEntrance(RootGrid);

            if ((!_settingsService.Current.OnboardingCompleted ||
                 _settingsService.Current.OnboardingVersion < AppSettings.CurrentOnboardingVersion) &&
                !_isOnboardingActive)
            {
                StartOnboarding();
                return;
            }

            if (focusPowerTab)
            {
                ModuleSelectorBar.SelectedItem = PowerTab;
                NavigateToTab(1, suppressAnimation: false);
            }

            RefreshActivePageData();
        });
    }

    public void HideToTray()
    {
        _dispatcher.Enqueue(() =>
        {
            if (!_isVisibleState || _isHiding)
                return;

            _isHiding = true;
            _motionHelper.AnimateWindowExit(RootGrid, () =>
            {
                _dispatcher.Enqueue(() =>
                {
                    if (!_isExiting)
                    {
                        AppWindow.Hide();
                        _isVisibleState = false;
                        DeckVisibilityChanged?.Invoke(this, false);
                        _resourceOptimization.OnAppHiddenToTray();
                    }
                    _isHiding = false;
                });
            });
        });
    }

    public void ToggleVisibility()
    {
        if (_isVisibleState)
            HideToTray();
        else
            ShowFromTray();
    }

    public void PrepareForExit()
    {
        _isExiting = true;
        _hotkeyService?.Dispose();
        _trayIconService?.Dispose();
        _messageRouter?.Dispose();

        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        ViewModel.TrayTooltipChanged -= OnTrayTooltipChanged;
        _motionHelper.VisualPreferencesChanged -= OnVisualPreferencesChanged;
        _settingsService.SettingsChanged -= OnSettingsChanged;
    }

    private void ConfigureWindowChrome()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "ControlDeck.ico");
        if (File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
        }

        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsResizable = true;
            presenter.SetBorderAndTitleBar(hasBorder: true, hasTitleBar: false);
            presenter.IsAlwaysOnTop = _settingsService.Current.AlwaysOnTop;
        }

        AppWindow.IsShownInSwitchers = false;
        AppWindow.Closing += OnAppWindowClosing;
    }

    private void SetupSystemIntegration()
    {
        _messageRouter = new WindowMessageRouter(_hwnd);

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "ControlDeck.ico");
        _trayIconService = new TrayIconService(_hwnd, _messageRouter, _logger, iconPath)
        {
            IsWindowVisibleProvider = () => _isVisibleState,
            IsTimerActiveProvider = () => _timerService.CurrentState.IsActive,
            ActiveTimerSummaryProvider = () =>
            {
                var st = _timerService.CurrentState;
                return st.IsActive ? $"{st.Action.ToDisplayName()} {st.FormatRemaining()}" : null;
            },
            IsSmartShutdownArmedProvider = () => _smartShutdownService.CurrentState.IsArmed,
            IsCaffeineActiveProvider = () => _powerService.CurrentCaffeineState.IsActive
        };

        _trayIconService.UpdateTooltip(ViewModel.BuildTrayTooltip());
        _trayIconService.ToggleWindowRequested += (_, _) => ToggleVisibility();
        _trayIconService.CancelTimerRequested += (_, _) =>
        {
            var res = _timerService.Cancel();
            ViewModel.ShowStatus(res);
        };
        _trayIconService.CancelSmartShutdownRequested += (_, _) =>
        {
            var res = _smartShutdownService.Cancel();
            ViewModel.ShowStatus(res);
        };
        _trayIconService.ToggleCaffeineRequested += (_, _) =>
        {
            var next = _powerService.CurrentCaffeineState.IsActive
                ? CaffeineDuration.Off
                : CaffeineDuration.Indefinite;
            var res = _powerService.SetCaffeine(next);
            ViewModel.ShowStatus(res);
        };
        _trayIconService.ExitRequested += (_, _) => App.CurrentApp.ShutdownApplication();

        _hotkeyService = new GlobalHotkeyService(_hwnd, _messageRouter, _logger);
        _hotkeyService.Triggered += (_, _) => ToggleVisibility();

        var hotkeyResult = _hotkeyService.Register(_settingsService.Current.Hotkey);
        if (!hotkeyResult.Success)
        {
            ViewModel.ShowStatus(hotkeyResult);
        }
    }

    private void PositionNearSystemTray()
    {
        uint dpi = NativeWindowMethods.GetDpiForWindow(_hwnd);
        double scale = dpi > 0 ? dpi / 96.0 : 1.0;

        int width = (int)Math.Round(DefaultLogicalWidth * scale);
        int height = (int)Math.Round(DefaultLogicalHeight * scale);
        int margin = (int)Math.Round(12 * scale);

        NativeWindowMethods.GetCursorPos(out var cursor);
        nint monitor = NativeWindowMethods.MonitorFromPoint(cursor, NativeWindowMethods.MONITOR_DEFAULTTONEAREST);

        var monitorInfo = new NativeWindowMethods.MONITORINFO
        {
            cbSize = (uint)System.Runtime.InteropServices.Marshal.SizeOf<NativeWindowMethods.MONITORINFO>()
        };

        if (NativeWindowMethods.GetMonitorInfo(monitor, ref monitorInfo))
        {
            var work = monitorInfo.rcWork;
            int maxHeight = Math.Max(420, (work.Bottom - work.Top) - margin * 2);
            height = Math.Min(height, maxHeight);

            int x = work.Right - width - margin;
            int y = work.Bottom - height - margin;
            AppWindow.MoveAndResize(new RectInt32(x, y, width, height));
        }
        else
        {
            AppWindow.Resize(new SizeInt32(width, height));
        }
    }

    private void ApplyThemeAndBackdrop(AppSettings settings)
    {
        RootGrid.RequestedTheme = settings.Theme switch
        {
            AppThemePreference.Light => ElementTheme.Light,
            AppThemePreference.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default
        };

        bool allowEffects = _motionHelper.AdvancedEffectsEnabled && MicaController.IsSupported();
        if (allowEffects)
        {
            var kind = settings.Backdrop == BackdropPreference.MicaAlt
                ? MicaKind.BaseAlt
                : MicaKind.Base;

            SystemBackdrop = new MicaBackdrop { Kind = kind };
            RootGrid.Background = new SolidColorBrush(Colors.Transparent);
        }
        else
        {
            SystemBackdrop = null;
            if (Application.Current.Resources.TryGetValue("SolidBackgroundFillColorBaseBrush", out var brushObj) &&
                brushObj is Brush solidBrush)
            {
                RootGrid.Background = solidBrush;
            }
        }
    }

    private void ApplyAlwaysOnTop(bool alwaysOnTop)
    {
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.IsAlwaysOnTop = alwaysOnTop;
        }
    }

    private void OnAppWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (!_isExiting)
        {
            args.Cancel = true;
            HideToTray();
        }
    }

    private void OnWindowActivated(object sender, WindowActivatedEventArgs args)
    {
        if (args.WindowActivationState == WindowActivationState.Deactivated)
        {
            var smartPhase = _smartShutdownService.CurrentState.Phase;
            bool keepVisibleForSmartMode = smartPhase is SmartShutdownPhase.AwaitingConfirmation
                or SmartShutdownPhase.Monitoring
                or SmartShutdownPhase.WarningCountdown;

            if (!_isDialogOpen && !_isOnboardingActive && !_isExiting && !keepVisibleForSmartMode && _settingsService.Current.HideOnFocusLoss)
            {
                HideToTray();
            }
        }
    }

    private void RootGrid_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Escape && !_isDialogOpen && !_isOnboardingActive && _settingsService.Current.HideOnEsc)
        {
            e.Handled = true;
            HideToTray();
        }
    }

    private void ModuleSelectorBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args)
    {
        if (sender.SelectedItem is null)
            return;

        int index = sender.Items.IndexOf(sender.SelectedItem);
        if (index >= 0)
        {
            NavigateToTab(index, suppressAnimation: false);
        }
    }

    private void NavigateToTab(int tabIndex, bool suppressAnimation)
    {
        if (tabIndex == _previousTabIndex && ContentFrame.Content is not null)
            return;

        Type pageType = tabIndex switch
        {
            1 => typeof(PowerPage),
            2 => typeof(WindowsPage),
            _ => typeof(HardwarePage)
        };

        NavigationTransitionInfo transition;
        if (suppressAnimation || !_motionHelper.AnimationsEnabled || _previousTabIndex < 0)
        {
            transition = new SuppressNavigationTransitionInfo();
        }
        else
        {
            transition = new SlideNavigationTransitionInfo
            {
                Effect = tabIndex > _previousTabIndex
                    ? SlideNavigationTransitionEffect.FromRight
                    : SlideNavigationTransitionEffect.FromLeft
            };
        }

        _previousTabIndex = tabIndex;
        ViewModel.SelectedTabIndex = tabIndex;
        ContentFrame.Navigate(pageType, null, transition);
    }

    private void RefreshActivePageData()
    {
        if (ContentFrame.Content is PowerPage pp)
            pp.OnDeckShown();
        else if (ContentFrame.Content is WindowsPage wp)
            wp.OnDeckShown();
        else if (ContentFrame.Content is HardwarePage hp)
            hp.OnDeckShown();
    }

    private async void SettingsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isDialogOpen) return;

        _isDialogOpen = true;
        try
        {
            var vm = new SettingsViewModel(_settingsService, _updateService, _logger);
            var dialog = new SettingsDialog(vm)
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = RootGrid.RequestedTheme,
                PinTrayIconAction = () => _trayIconService?.TryPromoteTrayIcon() ?? false,
                ReplayOnboardingAction = StartOnboarding,
                CheckUpdatesAction = () => _updateService.CheckForUpdatesAsync(manualCheck: true),
                InstallUpdateAction = release =>
                {
                    ViewModel.PresentAvailableUpdate(release);
                    ViewModel.InstallUpdateNowCommand.Execute(null);
                }
            };

            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                var updated = vm.BuildUpdatedSettings();
                var saveRes = _settingsService.Save(updated);

                if (saveRes.Success)
                {
                    var hkRes = _hotkeyService?.Register(updated.Hotkey);
                    if (hkRes is not null && !hkRes.Success)
                    {
                        ViewModel.ShowStatus(hkRes);
                    }
                    else
                    {
                        ViewModel.ShowStatus(Loc.Pick("Параметры пульта применены.", "Settings applied."));
                    }

                    var exePath = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
                    _settingsService.SetStartWithWindows(updated.StartWithWindows, exePath);
                }
                else
                {
                    ViewModel.ShowStatus(saveRes);
                }
            }
        }
        finally
        {
            _isDialogOpen = false;
        }
    }

    private void HideButton_Click(object sender, RoutedEventArgs e) => HideToTray();

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        _dispatcher.Enqueue(() =>
        {
            Loc.ApplyPreference(settings.Language);
            Title = Strings.AppTitle;
            ApplyThemeAndBackdrop(settings);
            ApplyAlwaysOnTop(settings.AlwaysOnTop);
            _trayIconService?.UpdateTooltip(ViewModel.BuildTrayTooltip());
            RefreshActivePageData();
        });
    }

    private void OnVisualPreferencesChanged(object? sender, EventArgs e)
    {
        _dispatcher.Enqueue(() => ApplyThemeAndBackdrop(_settingsService.Current));
    }

    private void OnTrayTooltipChanged(object? sender, string tooltip)
    {
        _dispatcher.Enqueue(() => _trayIconService?.UpdateTooltip(tooltip));
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsStatusError))
        {
            StatusInfoBar.Severity = ViewModel.IsStatusError
                ? InfoBarSeverity.Warning
                : InfoBarSeverity.Informational;
        }
    }
}
