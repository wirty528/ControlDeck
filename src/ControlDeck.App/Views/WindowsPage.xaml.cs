using ControlDeck.App.Helpers;
using ControlDeck.App.ViewModels;
using ControlDeck.Core.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace ControlDeck.App.Views;

public sealed partial class WindowsPage : Page
{
    private readonly FluentMotionHelper _motionHelper;
    private readonly MainWindow _mainWindow;

    public WindowsViewModel ViewModel { get; }
    public AppStrings Strings => AppStrings.Instance;

    public WindowsPage()
    {
        ViewModel = App.CurrentApp.Services.GetRequiredService<WindowsViewModel>();
        _motionHelper = App.CurrentApp.Services.GetRequiredService<FluentMotionHelper>();
        _mainWindow = App.CurrentApp.Services.GetRequiredService<MainWindow>();

        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public void OnDeckShown()
    {
        _ = ViewModel.RefreshAllAsync();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ViewModel.MainWindowHandleProvider = () => _mainWindow.WindowHandle;
        ViewModel.HungListAppeared += OnHungListAppeared;
        _ = ViewModel.RefreshAllAsync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.HungListAppeared -= OnHungListAppeared;
    }

    private void OnHungListAppeared(object? sender, EventArgs e)
    {
        _motionHelper.AnimateCardReveal(HungWindowsCard);
    }

    private void ForceKillHungButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: WindowEntry entry })
        {
            ViewModel.ForceKillHungWindowCommand.Execute(entry);
        }
    }

    private void RemoveWhitelistButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string name })
        {
            ViewModel.RemoveFromWhitelistCommand.Execute(name);
        }
    }

    private void AddOpenWindowToWhitelist_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: WindowEntry entry })
        {
            ViewModel.AddWindowToWhitelistCommand.Execute(entry);
        }
    }

    private void TerminateProcessButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ProcessInfoEntry proc })
        {
            ViewModel.TerminateHeavyProcessCommand.Execute(proc);
        }
    }

    private void WhitelistInputBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            ViewModel.AddToWhitelistCommand.Execute(null);
        }
    }
}
