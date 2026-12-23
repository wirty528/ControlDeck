using ControlDeck.App.Helpers;
using ControlDeck.App.ViewModels;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Windows.Foundation;
using Windows.UI;

namespace ControlDeck.App.Views;

public sealed partial class MonitorLayoutMapControl : UserControl
{
    private static readonly Color[] OverlapAccentPalette =
    [
        Color.FromArgb(255, 76, 194, 255),  // Fluent Sky Blue
        Color.FromArgb(255, 71, 209, 178),  // Teal
        Color.FromArgb(255, 180, 140, 255), // Soft Lavender
        Color.FromArgb(255, 255, 184, 77),  // Warm Amber
        Color.FromArgb(255, 255, 122, 138), // Coral
        Color.FromArgb(255, 108, 203, 95)   // Mint Green
    ];

    private sealed class MonitorVisual
    {
        public required DisplayMonitorInfo Monitor { get; init; }
        public required Border Root { get; init; }
        public required Border TopSnapBar { get; init; }
        public required Rect CanvasRect { get; init; }
    }

    private sealed class WindowTileVisual
    {
        public required Border Root { get; init; }
        public required Border AccentStrip { get; init; }
        public required TextBlock Label { get; init; }
        public required WorkspaceWindowInfo Window { get; set; }
        public Rect CanvasRect { get; set; }
    }

    private readonly IWorkspaceMapService _mapService;
    private readonly IResourceOptimizationService _resourceOptimization;
    private readonly ISettingsService _settingsService;
    private readonly MainViewModel _mainViewModel;
    private readonly MainWindow _mainWindow;

    private readonly List<MonitorVisual> _monitorVisuals = [];
    private readonly Dictionary<nint, WindowTileVisual> _windowTiles = [];
    private Border? _snapPreviewOverlay;
    private Storyboard? _tileBoundsStoryboard;

    private Microsoft.UI.Dispatching.DispatcherQueueTimer? _liveTimer;
    private WorkspaceMapSnapshot? _snapshot;
    private WorkspaceMapProjection _projection;
    private string _monitorsSignature = string.Empty;
    private bool _refreshInFlight;

    // Active drag / resize state
    private enum InteractionKind { None, Drag, Resize }
    private InteractionKind _interaction = InteractionKind.None;
    private WindowTileVisual? _activeTile;
    private MonitorVisual? _snappedMonitor;
    private Point _startCanvasPoint;
    private double _startTileLeft;
    private double _startTileTop;
    private double _startTileWidth;
    private double _startTileHeight;
    private bool _didMove;
    private long _lastLiveApplyTicks;

    public AppStrings Strings => AppStrings.Instance;

    public MonitorLayoutMapControl()
    {
        _mapService = App.CurrentApp.Services.GetRequiredService<IWorkspaceMapService>();
        _resourceOptimization = App.CurrentApp.Services.GetRequiredService<IResourceOptimizationService>();
        _settingsService = App.CurrentApp.Services.GetRequiredService<ISettingsService>();
        _mainViewModel = App.CurrentApp.Services.GetRequiredService<MainViewModel>();
        _mainWindow = App.CurrentApp.Services.GetRequiredService<MainWindow>();

        InitializeComponent();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _mainWindow.DeckVisibilityChanged += OnDeckVisibilityChanged;
        _resourceOptimization.EcoModeChanged += OnEcoModeChanged;
        _settingsService.SettingsChanged += OnSettingsChanged;
        RefreshMap();
        UpdateLiveTimerState(isVisible: true);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _mainWindow.DeckVisibilityChanged -= OnDeckVisibilityChanged;
        _resourceOptimization.EcoModeChanged -= OnEcoModeChanged;
        _settingsService.SettingsChanged -= OnSettingsChanged;
        StopLiveTimer();
    }

    private void OnSettingsChanged(object? sender, AppSettings settings)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ApplyDisplayCountVisibility();
            if (Visibility == Visibility.Visible)
            {
                RefreshMap();
                UpdateLiveTimerState(isVisible: true);
            }
        });
    }

    private bool ApplyDisplayCountVisibility()
    {
        int count = _snapshot?.Monitors.Count ?? 0;
        bool shouldShow = count >= 2 || _settingsService.Current.ShowMonitorMapOnSingleDisplay;
        Visibility = shouldShow ? Visibility.Visible : Visibility.Collapsed;
        if (!shouldShow)
            StopLiveTimer();
        return shouldShow;
    }

    private void OnDeckVisibilityChanged(object? sender, bool isVisible)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (isVisible)
            {
                RefreshMap();
                UpdateLiveTimerState(isVisible: true);
            }
            else
            {
                StopLiveTimer();
            }
        });
    }

    private void OnEcoModeChanged(object? sender, bool isEco)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            if (isEco)
                StopLiveTimer();
            else
                UpdateLiveTimerState(isVisible: true);
        });
    }

    private void UpdateLiveTimerState(bool isVisible)
    {
        // Zero background polling in Game Eco Mode or when hidden to tray.
        if (!isVisible || _resourceOptimization.IsEcoModeActive)
        {
            StopLiveTimer();
            return;
        }

        if (_liveTimer is not null)
        {
            if (!_liveTimer.IsRunning)
                _liveTimer.Start();
            return;
        }

        _liveTimer = DispatcherQueue.CreateTimer();
        _liveTimer.Interval = TimeSpan.FromMilliseconds(140);
        _liveTimer.Tick += (_, _) =>
        {
            if (_interaction == InteractionKind.None)
                RefreshMap();
        };
        _liveTimer.Start();
    }

    private void StopLiveTimer()
    {
        if (_liveTimer is not null)
        {
            _liveTimer.Stop();
            _liveTimer = null;
        }
    }

    public void RefreshMap()
    {
        if (_refreshInFlight || _interaction != InteractionKind.None)
            return;

        _refreshInFlight = true;
        nint ownHwnd = _mainWindow.WindowHandle;

        _ = Task.Run(() => _mapService.GetSnapshot(ownHwnd)).ContinueWith(t =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                _refreshInFlight = false;
                if (t.IsCompletedSuccessfully && _interaction == InteractionKind.None)
                {
                    _snapshot = t.Result;
                    SyncMapVisuals();
                }
            });
        });
    }

    private void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        _monitorsSignature = string.Empty;
        RefreshMap();
    }

    private void MapCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        _monitorsSignature = string.Empty;
        SyncMapVisuals();
    }

    private void SyncMapVisuals()
    {
        if (_snapshot is null || _snapshot.Monitors.Count == 0)
            return;

        if (!ApplyDisplayCountVisibility())
            return;

        double canvasW = MapCanvas.ActualWidth;
        double canvasH = MapCanvas.ActualHeight;
        if (canvasW < 40 || canvasH < 40)
            return;

        SummaryText.Text = FormatSummary(_snapshot);
        _projection = WorkspaceMapProjection.Fit(_snapshot.Monitors, canvasW, canvasH, padding: 8);

        // 1. Rebuild monitors only when monitor topology or canvas size changes (zero flicker).
        string sig = $"{canvasW:F0}x{canvasH:F0}|" + string.Join(";", _snapshot.Monitors.Select(static m => $"{m.Number}:{m.Left},{m.Top},{m.Width},{m.Height},{m.IsPrimary}"));
        if (!string.Equals(sig, _monitorsSignature, StringComparison.Ordinal))
        {
            _monitorsSignature = sig;
            RebuildMonitorBorders();
        }

        // 2. Sync window tiles in place (no clear, smooth real-time updates).
        var accentBrush = GetThemeBrush("AccentFillColorDefaultBrush", Color.FromArgb(255, 0, 120, 212));
        var windowBg = GetThemeBrush("SolidBackgroundFillColorBaseBrush", Color.FromArgb(240, 32, 32, 32));
        var defaultStroke = GetThemeBrush("ControlStrongStrokeColorDefaultBrush", Color.FromArgb(180, 150, 150, 150));
        var textPrimary = GetThemeBrush("TextFillColorPrimaryBrush", Colors.White);

        var aliveHandles = new HashSet<nint>();
        var ordered = _snapshot.Windows.OrderByDescending(static w => w.ZOrder).ToList();

        int z = 10;
        foreach (var win in ordered)
        {
            aliveHandles.Add(win.Handle);

            var (x, y, rawW, rawH) = _projection.ToCanvasRect(win.Left, win.Top, win.Width, win.Height);
            double tileW = Math.Clamp(rawW, 74, Math.Max(74, canvasW - 10));
            double tileH = Math.Clamp(rawH, 30, Math.Max(30, canvasH - 10));
            double clampedX = Math.Clamp(x, 2, Math.Max(2, canvasW - tileW - 2));
            double clampedY = Math.Clamp(y, 2, Math.Max(2, canvasH - tileH - 2));

            if (!_windowTiles.TryGetValue(win.Handle, out var tile))
            {
                tile = CreateWindowTile(win, windowBg, defaultStroke, textPrimary);
                _windowTiles[win.Handle] = tile;
                MapCanvas.Children.Add(tile.Root);
            }

            tile.Window = win;
            tile.Label.Text = win.ShortTitle;
            tile.Root.Width = tileW;
            tile.Root.Height = tileH;
            tile.CanvasRect = new Rect(clampedX, clampedY, tileW, tileH);

            Canvas.SetLeft(tile.Root, clampedX);
            Canvas.SetTop(tile.Root, clampedY);
            Canvas.SetZIndex(tile.Root, z++);
            ToolTipService.SetToolTip(tile.Root, $"{win.ShortTitle} — {win.FullTitle}");
        }

        // Remove tiles for closed windows.
        var toRemove = _windowTiles.Keys.Where(h => !aliveHandles.Contains(h)).ToList();
        foreach (var h in toRemove)
        {
            MapCanvas.Children.Remove(_windowTiles[h].Root);
            _windowTiles.Remove(h);
        }

        ApplyOverlapColorAccents(ordered, defaultStroke, accentBrush);
    }

    private void RebuildMonitorBorders()
    {
        foreach (var mv in _monitorVisuals)
            MapCanvas.Children.Remove(mv.Root);
        _monitorVisuals.Clear();

        if (_snapPreviewOverlay is not null)
        {
            MapCanvas.Children.Remove(_snapPreviewOverlay);
            _snapPreviewOverlay = null;
        }

        if (_snapshot is null)
            return;

        var accentBrush = GetThemeBrush("AccentFillColorDefaultBrush", Color.FromArgb(255, 0, 120, 212));
        var secondaryMonitorBg = GetThemeBrush("CardBackgroundFillColorSecondaryBrush", Color.FromArgb(255, 48, 48, 48));
        var monitorStroke = GetThemeBrush("CardStrokeColorDefaultBrush", Color.FromArgb(120, 128, 128, 128));

        foreach (var mon in _snapshot.Monitors)
        {
            var (x, y, w, h) = _projection.ToCanvasRect(mon.Left, mon.Top, mon.Width, mon.Height);
            double monW = Math.Max(34, w);
            double monH = Math.Max(24, h);

            Brush fill = mon.IsPrimary
                ? CreateTintedAccentBrush(accentBrush, opacity: 0.24)
                : secondaryMonitorBg;

            var topSnapBar = new Border
            {
                Width = Math.Clamp(monW * 0.46, 22, 74),
                Height = 3.5,
                CornerRadius = new CornerRadius(2),
                Background = new SolidColorBrush(Colors.White),
                Opacity = 0.50,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 0, 0),
                IsHitTestVisible = false
            };

            var numberLabel = new TextBlock
            {
                Text = mon.Number.ToString(),
                FontSize = Math.Clamp(monH * 0.30, 13, 24),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.50,
                IsHitTestVisible = false
            };

            var contentGrid = new Grid();
            contentGrid.Children.Add(numberLabel);
            contentGrid.Children.Add(topSnapBar);

            var monBorder = new Border
            {
                Width = monW,
                Height = monH,
                CornerRadius = new CornerRadius(6),
                Background = fill,
                BorderBrush = mon.IsPrimary ? accentBrush : monitorStroke,
                BorderThickness = new Thickness(mon.IsPrimary ? 1.5 : 1),
                Child = contentGrid
            };

            string tip = mon.IsPrimary
                ? Loc.Pick($"Монитор {mon.Number} (основной) • {mon.ResolutionText}", $"Display {mon.Number} (primary) • {mon.ResolutionText}")
                : Loc.Pick($"Монитор {mon.Number} • {mon.ResolutionText}", $"Display {mon.Number} • {mon.ResolutionText}");
            ToolTipService.SetToolTip(monBorder, tip);

            Canvas.SetLeft(monBorder, x);
            Canvas.SetTop(monBorder, y);
            Canvas.SetZIndex(monBorder, 1);
            MapCanvas.Children.Add(monBorder);

            _monitorVisuals.Add(new MonitorVisual
            {
                Monitor = mon,
                Root = monBorder,
                TopSnapBar = topSnapBar,
                CanvasRect = new Rect(x, y, monW, monH)
            });
        }

        // Translucent Windows 11-style Snap maximize preview overlay (hidden until hovering a white top bar)
        _snapPreviewOverlay = new Border
        {
            CornerRadius = new CornerRadius(6),
            Background = new SolidColorBrush(Colors.White) { Opacity = 0.16 },
            BorderBrush = new SolidColorBrush(Colors.White) { Opacity = 0.78 },
            BorderThickness = new Thickness(1.5),
            Opacity = 0,
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        Canvas.SetZIndex(_snapPreviewOverlay, 500);
        MapCanvas.Children.Add(_snapPreviewOverlay);
    }

    private void ApplyOverlapColorAccents(
        List<WorkspaceWindowInfo> orderedBackToFront,
        Brush defaultStroke,
        Brush accentBrush)
    {
        for (int i = 0; i < orderedBackToFront.Count; i++)
        {
            var win = orderedBackToFront[i];
            if (!_windowTiles.TryGetValue(win.Handle, out var tile))
                continue;

            bool overlapsAny = false;
            bool coveredByHigher = false;
            var r1 = tile.CanvasRect;

            for (int j = 0; j < orderedBackToFront.Count; j++)
            {
                if (i == j) continue;
                if (!_windowTiles.TryGetValue(orderedBackToFront[j].Handle, out var other))
                    continue;

                if (RectsOverlap(r1, other.CanvasRect))
                {
                    overlapsAny = true;
                    if (j > i)
                        coveredByHigher = true;
                }
            }

            if (overlapsAny)
            {
                Color c = PickStableColor(win.ProcessName, win.Handle);
                var brush = new SolidColorBrush(c);
                tile.AccentStrip.Background = brush;
                tile.AccentStrip.Visibility = Visibility.Visible;
                tile.Root.BorderBrush = brush;
                tile.Root.BorderThickness = new Thickness(coveredByHigher ? 1 : 1.5);
                tile.Root.Opacity = coveredByHigher ? 0.80 : 0.96;
            }
            else
            {
                tile.AccentStrip.Visibility = Visibility.Collapsed;
                tile.Root.BorderBrush = i == orderedBackToFront.Count - 1 ? accentBrush : defaultStroke;
                tile.Root.BorderThickness = new Thickness(1);
                tile.Root.Opacity = 0.94;
            }
        }
    }

    private WindowTileVisual CreateWindowTile(
        WorkspaceWindowInfo win,
        Brush bg,
        Brush stroke,
        Brush fg)
    {
        var outerGrid = new Grid();
        outerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        outerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        outerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        // Left overlap accent bar (3px, shown when overlapping another window)
        var accentStrip = new Border
        {
            Width = 3,
            CornerRadius = new CornerRadius(3, 0, 0, 3),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false
        };
        Grid.SetColumn(accentStrip, 0);
        outerGrid.Children.Add(accentStrip);

        // Clean centered window title
        var label = new TextBlock
        {
            Text = win.ShortTitle,
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = fg,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(7, 0, 4, 0),
            IsHitTestVisible = false
        };
        Grid.SetColumn(label, 1);
        outerGrid.Children.Add(label);

        // Bigger, vertically centered close button
        var closeBtn = new Button
        {
            Width = 24,
            Height = 24,
            Padding = new Thickness(0),
            Margin = new Thickness(0, 0, 4, 0),
            CornerRadius = new CornerRadius(4),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            Content = new FontIcon { Glyph = "\uE711", FontSize = 10 }
        };
        ToolTipService.SetToolTip(closeBtn, Strings.MonitorMapCloseWindowTooltip);
        closeBtn.PointerPressed += (_, args) => args.Handled = true;
        Grid.SetColumn(closeBtn, 2);
        outerGrid.Children.Add(closeBtn);

        // Subtle bottom-right resize grip
        var resizeGrip = new Border
        {
            Width = 12,
            Height = 12,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = new SolidColorBrush(Colors.Transparent),
            Padding = new Thickness(0, 0, 2, 2),
            Child = new FontIcon
            {
                Glyph = "\uE740",
                FontSize = 7,
                Opacity = 0.55,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                IsHitTestVisible = false
            }
        };
        Grid.SetColumnSpan(resizeGrip, 3);
        outerGrid.Children.Add(resizeGrip);

        var border = new Border
        {
            CornerRadius = new CornerRadius(5),
            Background = bg,
            Opacity = 0.94,
            BorderBrush = stroke,
            BorderThickness = new Thickness(1),
            Child = outerGrid
        };

        var visual = new WindowTileVisual
        {
            Root = border,
            AccentStrip = accentStrip,
            Label = label,
            Window = win
        };

        closeBtn.Click += (_, _) => OnCloseMiniWindow(visual.Window);

        resizeGrip.PointerPressed += (s, args) => BeginInteraction(visual, InteractionKind.Resize, resizeGrip, args);
        resizeGrip.PointerMoved += (s, args) => UpdateInteraction(resizeGrip, args);
        resizeGrip.PointerReleased += (s, args) => EndInteraction(resizeGrip, args);
        resizeGrip.PointerCanceled += (s, args) => CancelInteraction(resizeGrip, args);

        border.PointerPressed += (s, args) => BeginInteraction(visual, InteractionKind.Drag, border, args);
        border.PointerMoved += (s, args) => UpdateInteraction(border, args);
        border.PointerReleased += (s, args) => EndInteraction(border, args);
        border.PointerCanceled += (s, args) => CancelInteraction(border, args);

        return visual;
    }

    private void BeginInteraction(WindowTileVisual tile, InteractionKind kind, UIElement captureTarget, PointerRoutedEventArgs e)
    {
        _interaction = kind;
        _activeTile = tile;
        _snappedMonitor = null;
        _startCanvasPoint = e.GetCurrentPoint(MapCanvas).Position;
        _startTileLeft = Canvas.GetLeft(tile.Root);
        _startTileTop = Canvas.GetTop(tile.Root);
        _startTileWidth = tile.Root.Width;
        _startTileHeight = tile.Root.Height;
        _didMove = false;
        _lastLiveApplyTicks = 0;

        StopTileBoundsAnimation();
        Canvas.SetZIndex(tile.Root, 999);
        captureTarget.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    private void UpdateInteraction(UIElement captureTarget, PointerRoutedEventArgs e)
    {
        if (_interaction == InteractionKind.None || _activeTile is null)
            return;

        var pos = e.GetCurrentPoint(MapCanvas).Position;
        double dx = pos.X - _startCanvasPoint.X;
        double dy = pos.Y - _startCanvasPoint.Y;

        if (!_didMove && (Math.Abs(dx) >= 3 || Math.Abs(dy) >= 3))
            _didMove = true;

        if (!_didMove)
            return;

        double canvasW = MapCanvas.ActualWidth;
        double canvasH = MapCanvas.ActualHeight;

        if (_interaction == InteractionKind.Drag)
        {
            var hoveredSnapMon = FindHoveredTopSnapMonitor(pos);
            if (hoveredSnapMon is not null)
            {
                if (!ReferenceEquals(_snappedMonitor, hoveredSnapMon))
                {
                    EnterTopSnapPreview(_activeTile, hoveredSnapMon);
                }
            }
            else
            {
                bool wasSnapped = _snappedMonitor is not null;
                if (wasSnapped)
                {
                    ExitTopSnapPreview();
                }

                double maxLeft = Math.Max(0, canvasW - _startTileWidth);
                double maxTop = Math.Max(0, canvasH - _startTileHeight);
                double newLeft = Math.Clamp(_startTileLeft + dx, 0, maxLeft);
                double newTop = Math.Clamp(_startTileTop + dy, 0, maxTop);

                if (wasSnapped)
                {
                    // Smoothly shrink back from maximized preview to original window size under cursor.
                    AnimateTileBounds(_activeTile.Root, newLeft, newTop, _startTileWidth, _startTileHeight, durationMs: 140);
                }
                else
                {
                    StopTileBoundsAnimation();
                    Canvas.SetLeft(_activeTile.Root, newLeft);
                    Canvas.SetTop(_activeTile.Root, newTop);
                    _activeTile.Root.Width = _startTileWidth;
                    _activeTile.Root.Height = _startTileHeight;
                }

                _activeTile.CanvasRect = new Rect(newLeft, newTop, _startTileWidth, _startTileHeight);
                ApplyLiveWindowTransformIfReady(_activeTile.Window.Handle, newLeft, newTop, _startTileWidth, _startTileHeight, resize: false);
            }
        }
        else if (_interaction == InteractionKind.Resize)
        {
            double maxW = Math.Max(74, canvasW - _startTileLeft - 2);
            double maxH = Math.Max(30, canvasH - _startTileTop - 2);
            double newW = Math.Clamp(_startTileWidth + dx, 74, maxW);
            double newH = Math.Clamp(_startTileHeight + dy, 30, maxH);

            _activeTile.Root.Width = newW;
            _activeTile.Root.Height = newH;
            _activeTile.CanvasRect = new Rect(_startTileLeft, _startTileTop, newW, newH);

            ApplyLiveWindowTransformIfReady(_activeTile.Window.Handle, _startTileLeft, _startTileTop, newW, newH, resize: true);
        }

        e.Handled = true;
    }

    private void EndInteraction(UIElement captureTarget, PointerRoutedEventArgs e)
    {
        if (_interaction == InteractionKind.None || _activeTile is null)
            return;

        var kind = _interaction;
        var tile = _activeTile;
        var snappedMon = _snappedMonitor;
        bool moved = _didMove;
        double finalLeft = Canvas.GetLeft(tile.Root);
        double finalTop = Canvas.GetTop(tile.Root);
        double finalW = tile.Root.Width;
        double finalH = tile.Root.Height;

        ExitTopSnapPreview();
        captureTarget.ReleasePointerCapture(e.Pointer);
        _interaction = InteractionKind.None;
        _activeTile = null;
        _didMove = false;
        e.Handled = true;

        if (kind == InteractionKind.Drag && snappedMon is not null)
        {
            _ = Task.Run(() => _mapService.MaximizeWindowOnMonitor(tile.Window.Handle, snappedMon.Monitor))
                .ContinueWith(t =>
                {
                    if (t.IsCompletedSuccessfully && !t.Result.Success)
                        _mainViewModel.ShowStatus(t.Result);
                    DispatcherQueue.TryEnqueue(RefreshMap);
                });
        }
        else if (moved)
        {
            var (desktopX, desktopY) = _projection.ToDesktopPoint(finalLeft, finalTop);
            if (kind == InteractionKind.Resize)
            {
                int desktopW = (int)Math.Round(finalW / _projection.Scale);
                int desktopH = (int)Math.Round(finalH / _projection.Scale);
                _ = Task.Run(() => _mapService.SetWindowBounds(tile.Window.Handle, desktopX, desktopY, desktopW, desktopH))
                    .ContinueWith(t =>
                    {
                        if (t.IsCompletedSuccessfully && !t.Result.Success)
                            _mainViewModel.ShowStatus(t.Result);
                        DispatcherQueue.TryEnqueue(RefreshMap);
                    });
            }
            else
            {
                _ = Task.Run(() => _mapService.MoveWindow(tile.Window.Handle, desktopX, desktopY))
                    .ContinueWith(t =>
                    {
                        if (t.IsCompletedSuccessfully && !t.Result.Success)
                            _mainViewModel.ShowStatus(t.Result);
                        DispatcherQueue.TryEnqueue(RefreshMap);
                    });
            }
        }
        else if (kind == InteractionKind.Drag)
        {
            _ = Task.Run(() => _mapService.FocusWindow(tile.Window.Handle));
        }
    }

    private void CancelInteraction(UIElement captureTarget, PointerRoutedEventArgs e)
    {
        if (_interaction != InteractionKind.None)
        {
            ExitTopSnapPreview();
            StopTileBoundsAnimation();
            captureTarget.ReleasePointerCapture(e.Pointer);
            _interaction = InteractionKind.None;
            _activeTile = null;
            _didMove = false;
            SyncMapVisuals();
        }
    }

    private MonitorVisual? FindHoveredTopSnapMonitor(Point cursor)
    {
        foreach (var mv in _monitorVisuals)
        {
            var r = mv.CanvasRect;
            // Top snap hit zone: horizontal span of the monitor and top 18px strip.
            if (cursor.X >= r.Left && cursor.X <= r.Right &&
                cursor.Y >= r.Top - 6 && cursor.Y <= r.Top + 18)
            {
                return mv;
            }
        }
        return null;
    }

    private void EnterTopSnapPreview(WindowTileVisual tile, MonitorVisual monitor)
    {
        // Reset previous bar highlight if switching directly from another monitor's snap bar.
        if (_snappedMonitor is not null)
        {
            _snappedMonitor.TopSnapBar.Opacity = 0.50;
            _snappedMonitor.TopSnapBar.Height = 3.5;
        }

        _snappedMonitor = monitor;
        monitor.TopSnapBar.Opacity = 1.0;
        monitor.TopSnapBar.Height = 4.5;

        var r = monitor.CanvasRect;
        if (_snapPreviewOverlay is not null)
        {
            _snapPreviewOverlay.Visibility = Visibility.Visible;
            Canvas.SetLeft(_snapPreviewOverlay, r.Left);
            Canvas.SetTop(_snapPreviewOverlay, r.Top);
            _snapPreviewOverlay.Width = r.Width;
            _snapPreviewOverlay.Height = r.Height;
            AnimateOpacity(_snapPreviewOverlay, 1.0, 150);
        }

        // Smoothly stretch/shrink the dragged mini-window to fit the monitor's exact bounds!
        double pad = 3;
        double targetX = r.Left + pad;
        double targetY = r.Top + pad;
        double targetW = Math.Max(40, r.Width - pad * 2);
        double targetH = Math.Max(24, r.Height - pad * 2);

        tile.CanvasRect = new Rect(targetX, targetY, targetW, targetH);
        AnimateTileBounds(tile.Root, targetX, targetY, targetW, targetH, durationMs: 170);
    }

    private void ExitTopSnapPreview()
    {
        if (_snappedMonitor is not null)
        {
            _snappedMonitor.TopSnapBar.Opacity = 0.50;
            _snappedMonitor.TopSnapBar.Height = 3.5;
            _snappedMonitor = null;
        }

        if (_snapPreviewOverlay is not null && _snapPreviewOverlay.Visibility == Visibility.Visible)
        {
            AnimateOpacity(_snapPreviewOverlay, 0.0, 120, hideWhenZero: true);
        }
    }

    private void AnimateTileBounds(Border tile, double toLeft, double toTop, double toWidth, double toHeight, int durationMs)
    {
        StopTileBoundsAnimation();

        var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
        var dur = new Duration(TimeSpan.FromMilliseconds(durationMs));
        var sb = new Storyboard();

        AddDoubleAnim(sb, tile, "(Canvas.Left)", Canvas.GetLeft(tile), toLeft, dur, ease);
        AddDoubleAnim(sb, tile, "(Canvas.Top)", Canvas.GetTop(tile), toTop, dur, ease);
        AddDoubleAnim(sb, tile, "Width", tile.Width, toWidth, dur, ease);
        AddDoubleAnim(sb, tile, "Height", tile.Height, toHeight, dur, ease);

        _tileBoundsStoryboard = sb;
        sb.Begin();
    }

    private void StopTileBoundsAnimation()
    {
        if (_tileBoundsStoryboard is null)
            return;

        if (_activeTile is not null)
        {
            double l = Canvas.GetLeft(_activeTile.Root);
            double t = Canvas.GetTop(_activeTile.Root);
            double w = _activeTile.Root.Width;
            double h = _activeTile.Root.Height;
            _tileBoundsStoryboard.Stop();
            Canvas.SetLeft(_activeTile.Root, l);
            Canvas.SetTop(_activeTile.Root, t);
            _activeTile.Root.Width = w;
            _activeTile.Root.Height = h;
        }
        else
        {
            _tileBoundsStoryboard.Stop();
        }

        _tileBoundsStoryboard = null;
    }

    private static void AddDoubleAnim(
        Storyboard sb,
        DependencyObject target,
        string propertyPath,
        double from,
        double to,
        Duration duration,
        EasingFunctionBase ease)
    {
        var anim = new DoubleAnimation
        {
            From = from,
            To = to,
            Duration = duration,
            EasingFunction = ease,
            EnableDependentAnimation = true
        };
        Storyboard.SetTarget(anim, target);
        Storyboard.SetTargetProperty(anim, propertyPath);
        sb.Children.Add(anim);
    }

    private static void AnimateOpacity(Border element, double toOpacity, int durationMs, bool hideWhenZero = false)
    {
        var sb = new Storyboard();
        var anim = new DoubleAnimation
        {
            To = toOpacity,
            Duration = new Duration(TimeSpan.FromMilliseconds(durationMs)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(anim, element);
        Storyboard.SetTargetProperty(anim, "Opacity");
        sb.Children.Add(anim);
        if (hideWhenZero)
        {
            sb.Completed += (_, _) =>
            {
                if (element.Opacity <= 0.05)
                    element.Visibility = Visibility.Collapsed;
            };
        }
        sb.Begin();
    }

    private void ApplyLiveWindowTransformIfReady(nint handle, double canvasX, double canvasY, double canvasW, double canvasH, bool resize)
    {
        long now = Environment.TickCount64;
        if (now - _lastLiveApplyTicks < 16) // ~60 FPS real-time desktop movement/resize
            return;
        _lastLiveApplyTicks = now;

        var (desktopX, desktopY) = _projection.ToDesktopPoint(canvasX, canvasY);
        if (resize)
        {
            int desktopW = (int)Math.Round(canvasW / _projection.Scale);
            int desktopH = (int)Math.Round(canvasH / _projection.Scale);
            _ = Task.Run(() => _mapService.SetWindowBounds(handle, desktopX, desktopY, desktopW, desktopH));
        }
        else
        {
            _ = Task.Run(() => _mapService.MoveWindow(handle, desktopX, desktopY));
        }
    }

    private void OnCloseMiniWindow(WorkspaceWindowInfo win)
    {
        var res = _mapService.CloseWindow(win.Handle);
        if (!res.Success)
            _mainViewModel.ShowStatus(res);

        _ = Task.Delay(220).ContinueWith(_ => DispatcherQueue.TryEnqueue(RefreshMap));
    }

    private static bool RectsOverlap(Rect a, Rect b)
        => a.Left < b.Right - 4 && a.Right > b.Left + 4 && a.Top < b.Bottom - 4 && a.Bottom > b.Top + 4;

    private static Color PickStableColor(string processName, nint handle)
    {
        int hash = !string.IsNullOrWhiteSpace(processName)
            ? StringComparer.OrdinalIgnoreCase.GetHashCode(processName)
            : handle.GetHashCode();
        int idx = Math.Abs(hash) % OverlapAccentPalette.Length;
        return OverlapAccentPalette[idx];
    }

    private static string FormatSummary(WorkspaceMapSnapshot snapshot)
    {
        int m = snapshot.Monitors.Count;
        int w = snapshot.Windows.Count;
        return Loc.Pick($"{m} экр. • {w} окн.", $"{m} disp. • {w} win.");
    }

    private static Brush GetThemeBrush(string key, Color fallback)
    {
        if (Application.Current.Resources.TryGetValue(key, out var obj) && obj is Brush brush)
            return brush;
        return new SolidColorBrush(fallback);
    }

    private static Brush CreateTintedAccentBrush(Brush accentBrush, double opacity)
    {
        if (accentBrush is SolidColorBrush scb)
            return new SolidColorBrush(scb.Color) { Opacity = opacity };
        return new SolidColorBrush(Color.FromArgb(255, 0, 120, 212)) { Opacity = opacity };
    }
}
