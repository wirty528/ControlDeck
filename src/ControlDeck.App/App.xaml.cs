using ControlDeck.App.Helpers;
using ControlDeck.App.ViewModels;
using ControlDeck.App.Views;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Logging;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services;
using ControlDeck.Core.Services.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;

namespace ControlDeck.App;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\ControlDeck_WinUI3_SingleInstance_v1";

    private Mutex? _singleInstanceMutex;
    private ServiceProvider? _services;
    private MainWindow? _mainWindow;

    public static App CurrentApp => (App)Current;
    public IServiceProvider Services => _services ?? throw new InvalidOperationException("DI container is not initialized.");

    public App()
    {
        InitializeComponent();
        UnhandledException += OnAppUnhandledException;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            Exit();
            return;
        }

        _services = ConfigureServices();

        var logger = _services.GetRequiredService<AppLogger>();
        var settingsService = _services.GetRequiredService<ISettingsService>();
        Loc.ApplyPreference(settingsService.Current.Language);
        logger.Info(nameof(App), $"Запуск «Пульт управления» (Language={Loc.CurrentLanguageCode}).");

        var notifications = _services.GetRequiredService<NotificationService>();
        var timerService = _services.GetRequiredService<ITimerService>();
        var smartShutdown = _services.GetRequiredService<ISmartShutdownService>();
        var powerService = _services.GetRequiredService<IPowerService>();
        var resourceOptimization = _services.GetRequiredService<IResourceOptimizationService>();
        var lateNightWatcher = _services.GetRequiredService<ILateNightWatcherService>();
        var updateService = _services.GetRequiredService<IUpdateService>();
        var mainVm = _services.GetRequiredService<MainViewModel>();
        var powerVm = _services.GetRequiredService<PowerViewModel>();

        // Enable autostart by default once on initial launch (user can turn it off anytime in Settings).
        if (!settingsService.Current.AutostartInitialized)
        {
            var exePath = Environment.ProcessPath ?? System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
            if (settingsService.Current.StartWithWindows && !string.IsNullOrEmpty(exePath))
            {
                settingsService.SetStartWithWindows(true, exePath);
            }
            var updated = settingsService.Current;
            updated.AutostartInitialized = true;
            settingsService.Save(updated);
        }

        notifications.Initialize();
        timerService.OneMinuteWarning += (_, state) => notifications.ShowTimerOneMinuteWarning(state);
        timerService.TimerExecuted += (_, res) => mainVm.ShowStatus(res);

        smartShutdown.FinalWarningStarted += (_, state) =>
        {
            notifications.ShowSmartShutdownFinalWarning(state);
            _mainWindow?.ShowFromTray(focusPowerTab: true);
        };
        smartShutdown.ActionExecuted += (_, res) => mainVm.ShowStatus(res);

        powerService.LowBatterySleepTriggered += (_, info) =>
        {
            notifications.ShowLowBatterySleepNotice(info);
            mainVm.ShowStatus($"Низкий заряд ({info.ChargePercent}%) — переход в спящий режим.");
        };

        lateNightWatcher.LateNightActivityDetected += (_, activities) =>
        {
            powerVm.PresentLateNightSuggestion(activities);
            notifications.ShowLateNightSuggestion(activities[0]);
        };

        updateService.UpdateAvailable += (_, release) =>
        {
            notifications.ShowUpdateAvailable(release);
        };

        notifications.Extend15MinutesRequested += (_, _) =>
        {
            var res = timerService.Extend(TimeSpan.FromMinutes(15));
            mainVm.ShowStatus(res);
        };
        notifications.CancelTimerRequested += (_, _) =>
        {
            var res = timerService.Cancel();
            mainVm.ShowStatus(res);
        };
        notifications.CancelSmartShutdownRequested += (_, _) =>
        {
            var res = smartShutdown.Cancel();
            mainVm.ShowStatus(res);
        };
        notifications.LateNightAcceptRequested += (_, _) =>
        {
            _mainWindow?.ShowFromTray(focusPowerTab: true);
            powerVm.AcceptLateNightSuggestionCommand.Execute(null);
        };
        notifications.LateNightDeclineRequested += (_, _) =>
        {
            lateNightWatcher.DeclineForCooldown();
            powerVm.DismissLateNightSuggestion();
        };
        notifications.LateNightNeverRequested += (_, _) =>
        {
            lateNightWatcher.DisablePermanently();
            powerVm.DismissLateNightSuggestion();
            mainVm.ShowStatus(Loc.Pick(
                "Ночные предложения отключены. Включить можно в параметрах пульта.",
                "Late-night prompts disabled. You can re-enable them in Settings."));
        };
        notifications.UpdateNowRequested += (_, _) =>
        {
            _mainWindow?.ShowFromTray();
            mainVm.InstallUpdateNowCommand.Execute(null);
        };
        notifications.UpdateTomorrowRequested += (_, _) =>
        {
            mainVm.SnoozeUpdateCommand.Execute(null);
        };
        notifications.UpdateSkipRequested += (_, _) =>
        {
            mainVm.SkipUpdateCommand.Execute(null);
        };
        notifications.FallbackAlertRaised += (_, message) =>
        {
            mainVm.ShowStatus(message, isError: false);
            _mainWindow?.ShowFromTray(focusPowerTab: true);
        };

        _mainWindow = _services.GetRequiredService<MainWindow>();
        bool startMinimized = Environment.GetCommandLineArgs()
            .Any(static a => string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase));

        _mainWindow.InitializeDeck(startHidden: startMinimized);

        resourceOptimization.Start();
        lateNightWatcher.Start();
        updateService.StartBackgroundChecks();
        if (startMinimized)
        {
            resourceOptimization.OnAppHiddenToTray();
        }
    }

    public void ShutdownApplication()
    {
        try
        {
            _services?.GetService<AppLogger>()?.Info(nameof(App), "Завершение работы приложения.");
            _mainWindow?.PrepareForExit();
            _mainWindow?.Close();
            _services?.Dispose();
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch
        {
            // Ignore cleanup exceptions on shutdown.
        }
        finally
        {
            Exit();
        }
    }

    private static ServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        // Core services
        services.AddSingleton<AppLogger>();
        services.AddSingleton<ISettingsService, SettingsService>();
        services.AddSingleton<IPowerService, PowerService>();
        services.AddSingleton<ITimerService, TimerService>();
        services.AddSingleton<IProcessMonitorService, ProcessMonitorService>();
        services.AddSingleton<IWindowManagerService, WindowManagerService>();
        services.AddSingleton<ISmartShutdownProbe, WindowsSmartShutdownProbe>();
        services.AddSingleton<ISmartShutdownService, SmartShutdownService>();
        services.AddSingleton<IResourceOptimizationService, ResourceOptimizationService>();
        services.AddSingleton<ILateNightWatcherService, LateNightWatcherService>();
        services.AddSingleton<IAudioService, AudioService>();
        services.AddSingleton<IDisplayService, DisplayService>();
        services.AddSingleton<ITelemetryService, TelemetryService>();
        services.AddSingleton<IVpnService, VpnService>();
        services.AddSingleton<INetworkRepairService, NetworkRepairService>();
        services.AddSingleton<IWorkspaceMapService, WorkspaceMapService>();
        services.AddSingleton<ISystemProfileService, SystemProfileService>();
        services.AddSingleton<IUpdateService>(sp => new UpdateService(
            sp.GetRequiredService<ISettingsService>(),
            sp.GetRequiredService<IResourceOptimizationService>(),
            sp.GetRequiredService<AppLogger>()));

        // App helpers
        services.AddSingleton<UiDispatcher>();
        services.AddSingleton<FluentMotionHelper>();
        services.AddSingleton<NotificationService>();
        services.AddSingleton<ConnectivityMonitor>();

        // ViewModels
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<PowerViewModel>();
        services.AddSingleton<WindowsViewModel>();
        services.AddSingleton<HardwareViewModel>();

        // Main window
        services.AddSingleton<MainWindow>();

        return services.BuildServiceProvider();
    }

    private void OnAppUnhandledException(object sender, Microsoft.UI.Xaml.UnhandledExceptionEventArgs e)
    {
        try
        {
            _services?.GetService<AppLogger>()?.Error(nameof(App), "Необработанное исключение UI.", e.Exception);
            _services?.GetService<MainViewModel>()?.ShowStatus($"Внутренняя ошибка: {e.Exception.Message}", isError: true);
            e.Handled = true;
        }
        catch
        {
            // Let crash occur only if recovery itself fails.
        }
    }
}
