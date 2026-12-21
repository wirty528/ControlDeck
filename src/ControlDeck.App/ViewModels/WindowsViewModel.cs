using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ControlDeck.App.Helpers;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;

namespace ControlDeck.App.ViewModels;

public sealed partial class WindowsViewModel : ObservableObject, IDisposable
{
    private readonly IWindowManagerService _windowManager;
    private readonly IProcessMonitorService _processMonitor;
    private readonly ISettingsService _settingsService;
    private readonly MainViewModel _mainViewModel;
    private readonly UiDispatcher _dispatcher;

    public Func<nint>? MainWindowHandleProvider { get; set; }
    public event EventHandler? HungListAppeared;

    public ObservableCollection<WindowEntry> HungWindows { get; } = [];
    public ObservableCollection<string> WhitelistItems { get; } = [];
    public ObservableCollection<WindowEntry> OpenWindows { get; } = [];
    public ObservableCollection<ProcessInfoEntry> HeavyProcesses { get; } = [];

    [ObservableProperty]
    private bool _isClosingWindows;

    [ObservableProperty]
    private bool _hasHungWindows;

    [ObservableProperty]
    private bool _isRestartingExplorer;

    [ObservableProperty]
    private bool _isLoadingProcesses;

    [ObservableProperty]
    private int _selectedSortIndex; // 0 = RAM, 1 = CPU

    [ObservableProperty]
    private string _newWhitelistProcess = string.Empty;

    [ObservableProperty]
    private string _openWindowsSummary = "Оценка открытых окон…";

    public WindowsViewModel(
        IWindowManagerService windowManager,
        IProcessMonitorService processMonitor,
        ISettingsService settingsService,
        MainViewModel mainViewModel,
        UiDispatcher dispatcher)
    {
        _windowManager = windowManager;
        _processMonitor = processMonitor;
        _settingsService = settingsService;
        _mainViewModel = mainViewModel;
        _dispatcher = dispatcher;

        ReloadWhitelist();
        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    partial void OnSelectedSortIndexChanged(int value)
    {
        _ = RefreshProcessesAsync();
    }

    public async Task RefreshAllAsync()
    {
        RefreshOpenWindows();
        await RefreshProcessesAsync();
    }

    [RelayCommand]
    public void RefreshOpenWindows()
    {
        nint ownHwnd = MainWindowHandleProvider?.Invoke() ?? 0;
        var open = _windowManager.GetOpenUserWindows(ownHwnd);

        OpenWindows.Clear();
        foreach (var w in open)
            OpenWindows.Add(w);

        int closable = open.Count(static w => !w.IsWhitelisted);
        int whitelisted = open.Count - closable;
        OpenWindowsSummary = open.Count == 0
            ? Loc.Pick("Пользовательских окон для закрытия нет.", "No user windows to close.")
            : Loc.Pick(
                $"Окон: {open.Count} (к закрытию: {closable}, в исключениях: {whitelisted})",
                $"Windows: {open.Count} (to close: {closable}, excluded: {whitelisted})");
    }

    [RelayCommand]
    private async Task SoftCloseAllWindowsAsync()
    {
        if (IsClosingWindows) return;

        IsClosingWindows = true;
        try
        {
            nint ownHwnd = MainWindowHandleProvider?.Invoke() ?? 0;
            int timeoutSec = _settingsService.Current.SoftCloseTimeoutSeconds;

            var result = await Task.Run(() =>
                _windowManager.SoftCloseAllWindowsAsync(ownHwnd, TimeSpan.FromSeconds(timeoutSec)));

            HungWindows.Clear();
            foreach (var h in result.HungWindows)
                HungWindows.Add(h);

            HasHungWindows = HungWindows.Count > 0;
            if (HasHungWindows)
            {
                HungListAppeared?.Invoke(this, EventArgs.Empty);
                _mainViewModel.ShowStatus(
                    $"Закрыто: {result.ClosedCount}. Не закрылись ({result.HungWindows.Count}) — ждут сохранения или не отвечают.",
                    isError: false);
            }
            else if (result.SentCount == 0)
            {
                _mainViewModel.ShowStatus($"Нет окон для закрытия (в исключениях: {result.SkippedWhitelistedCount}).");
            }
            else
            {
                _mainViewModel.ShowStatus(
                    $"Мягко закрыто окон: {result.ClosedCount} (в исключениях: {result.SkippedWhitelistedCount}).");
            }

            RefreshOpenWindows();
        }
        catch (Exception ex)
        {
            _mainViewModel.ShowStatus($"Ошибка при закрытии окон: {ex.Message}", isError: true);
        }
        finally
        {
            IsClosingWindows = false;
        }
    }

    [RelayCommand]
    private void ForceKillHungWindow(WindowEntry? window)
    {
        if (window is null) return;

        var res = _windowManager.ForceTerminateProcess(window.ProcessId, window.ProcessName);
        _mainViewModel.ShowStatus(res);

        if (res.Success)
        {
            HungWindows.Remove(window);
            HasHungWindows = HungWindows.Count > 0;
            RefreshOpenWindows();
        }
    }

    [RelayCommand]
    private void ForceKillAllHungWindows()
    {
        if (HungWindows.Count == 0) return;

        var snapshot = HungWindows.ToList();
        int killed = 0;
        foreach (var win in snapshot)
        {
            var res = _windowManager.ForceTerminateProcess(win.ProcessId, win.ProcessName);
            if (res.Success)
            {
                HungWindows.Remove(win);
                killed++;
            }
        }

        HasHungWindows = HungWindows.Count > 0;
        _mainViewModel.ShowStatus($"Принудительно завершено процессов: {killed}.");
        RefreshOpenWindows();
    }

    [RelayCommand]
    private void ClearHungList()
    {
        HungWindows.Clear();
        HasHungWindows = false;
    }

    [RelayCommand]
    private void AddToWhitelist()
    {
        var result = _settingsService.AddToWhitelist(NewWhitelistProcess);
        _mainViewModel.ShowStatus(result);
        if (result.Success)
        {
            NewWhitelistProcess = string.Empty;
            ReloadWhitelist();
            RefreshOpenWindows();
        }
    }

    [RelayCommand]
    private void AddWindowToWhitelist(WindowEntry? window)
    {
        if (window is null) return;
        var result = _settingsService.AddToWhitelist(window.ProcessName);
        _mainViewModel.ShowStatus(result);
        if (result.Success)
        {
            ReloadWhitelist();
            RefreshOpenWindows();
        }
    }

    [RelayCommand]
    private void RemoveFromWhitelist(string? processName)
    {
        if (string.IsNullOrWhiteSpace(processName)) return;
        var result = _settingsService.RemoveFromWhitelist(processName);
        _mainViewModel.ShowStatus(result);
        if (result.Success)
        {
            ReloadWhitelist();
            RefreshOpenWindows();
        }
    }

    [RelayCommand]
    private async Task RestartExplorerAsync()
    {
        if (IsRestartingExplorer) return;

        IsRestartingExplorer = true;
        try
        {
            var result = await Task.Run(() => _windowManager.RestartExplorerAsync());
            _mainViewModel.ShowStatus(result);
        }
        finally
        {
            IsRestartingExplorer = false;
        }
    }

    [RelayCommand]
    public async Task RefreshProcessesAsync()
    {
        if (IsLoadingProcesses) return;

        IsLoadingProcesses = true;
        try
        {
            var sort = SelectedSortIndex == 1 ? ProcessSortMode.Cpu : ProcessSortMode.Memory;
            var items = await Task.Run(() => _processMonitor.GetTopProcessesAsync(sort, count: 10));

            HeavyProcesses.Clear();
            foreach (var p in items)
                HeavyProcesses.Add(p);
        }
        catch (Exception ex)
        {
            _mainViewModel.ShowStatus($"Не удалось обновить список процессов: {ex.Message}", isError: true);
        }
        finally
        {
            IsLoadingProcesses = false;
        }
    }

    [RelayCommand]
    private async Task TerminateHeavyProcessAsync(ProcessInfoEntry? process)
    {
        if (process is null) return;

        var result = _processMonitor.TerminateProcess(process.ProcessId, process.Name);
        _mainViewModel.ShowStatus(result);

        if (result.Success)
        {
            HeavyProcesses.Remove(process);
            await Task.Delay(250);
            await RefreshProcessesAsync();
        }
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
        => _dispatcher.Enqueue(() =>
        {
            ReloadWhitelist();
            RefreshOpenWindows();
        });

    private void ReloadWhitelist()
    {
        WhitelistItems.Clear();
        foreach (var proc in _settingsService.Current.WhitelistProcesses)
            WhitelistItems.Add(proc);
    }

    public void Dispose()
    {
        _settingsService.SettingsChanged -= OnSettingsChanged;
    }
}
