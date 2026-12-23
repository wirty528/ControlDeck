using ControlDeck.App.Helpers;
using ControlDeck.Core.Localization;
using ControlDeck.Core.Models;
using ControlDeck.Core.Services.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace ControlDeck.App.Views;

public sealed partial class OnboardingView : UserControl
{
    private static readonly (string FileName, string CaptionRu, string CaptionEn)[] SlideshowFrames =
    [
        ("device_laptop.png", "Проверяем форм-фактор устройства…", "Checking your device type…"),
        ("device_desktop.png", "Определяем процессор и видеокарту…", "Detecting processor and graphics…"),
        ("device_tablet.png", "Собираем сведения о дисках, Windows и языке…", "Reading storage, Windows, and language…")
    ];

    public AppStrings Strings => AppStrings.Instance;

    private readonly ISystemProfileService _profileService;
    private readonly FluentMotionHelper _motionHelper;
    private readonly Dictionary<string, BitmapImage> _deviceImages = new(StringComparer.OrdinalIgnoreCase);

    private DispatcherQueueTimer? _slideshowTimer;
    private CancellationTokenSource? _detectCts;
    private int _frameIndex;
    private int _runId;

    public event EventHandler? Completed;

    public OnboardingView()
    {
        _profileService = App.CurrentApp.Services.GetRequiredService<ISystemProfileService>();
        _motionHelper = App.CurrentApp.Services.GetRequiredService<FluentMotionHelper>();

        InitializeComponent();
        PreloadDeviceImages();
        Unloaded += OnUnloaded;
    }

    private void PreloadDeviceImages()
    {
        var devicesDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Devices");
        foreach (var name in new[] { "device_laptop.png", "device_desktop.png", "device_tablet.png" })
        {
            try
            {
                var fullPath = Path.Combine(devicesDir, name);
                if (File.Exists(fullPath))
                {
                    _deviceImages[name] = new BitmapImage(new Uri(fullPath));
                }
            }
            catch
            {
                // Non-fatal: onboarding will still complete cleanly without the image.
            }
        }
    }

    public void StartSequence()
    {
        StopSequence();

        int currentRun = ++_runId;
        _detectCts = new CancellationTokenSource();
        var token = _detectCts.Token;

        _frameIndex = 0;
        ApplySlide(0, animate: false);

        ResultPanel.Visibility = Visibility.Collapsed;
        ShowcasePanel.StopPresentation();
        ShowcasePanel.Visibility = Visibility.Collapsed;
        DetectingPanel.Visibility = Visibility.Visible;
        DetectProgressRing.IsActive = true;
        _motionHelper.AnimateOnboardingReveal(DetectingPanel);

        _slideshowTimer = DispatcherQueue.CreateTimer();
        _slideshowTimer.Interval = TimeSpan.FromMilliseconds(520);
        _slideshowTimer.Tick += OnSlideshowTick;
        _slideshowTimer.Start();

        _ = RunDetectionAsync(currentRun, token);
    }

    public void StopSequence()
    {
        if (_slideshowTimer is not null)
        {
            _slideshowTimer.Stop();
            _slideshowTimer.Tick -= OnSlideshowTick;
            _slideshowTimer = null;
        }

        _detectCts?.Cancel();
        _detectCts?.Dispose();
        _detectCts = null;
        DetectProgressRing.IsActive = false;
        ShowcasePanel.StopPresentation();
        ShowcasePanel.Visibility = Visibility.Collapsed;
    }

    private void OnSlideshowTick(DispatcherQueueTimer sender, object args)
    {
        _frameIndex = (_frameIndex + 1) % SlideshowFrames.Length;
        ApplySlide(_frameIndex, animate: true);
    }

    private void ApplySlide(int index, bool animate)
    {
        var (fileName, captionRu, captionEn) = SlideshowFrames[index];
        if (_deviceImages.TryGetValue(fileName, out var bitmap))
        {
            SlideshowImage.Source = bitmap;
        }
        SlideshowCaption.Text = Loc.Pick(captionRu, captionEn);

        if (animate)
        {
            _motionHelper.AnimateIconSwap(SlideshowImage);
        }
    }

    private async Task RunDetectionAsync(int runId, CancellationToken ct)
    {
        try
        {
            var profileTask = _profileService.DetectProfileAsync(ct);
            var minDelayTask = Task.Delay(2300, ct);

            await Task.WhenAll(profileTask, minDelayTask);
            var profile = await profileTask;

            if (ct.IsCancellationRequested || runId != _runId)
                return;

            DispatcherQueue.TryEnqueue(() =>
            {
                if (ct.IsCancellationRequested || runId != _runId)
                    return;

                ShowResult(profile);
            });
        }
        catch (OperationCanceledException)
        {
            // Expected if stopped/restarted.
        }
    }

    private void ShowResult(SystemProfileInfo profile)
    {
        StopSequence();

        var targetFile = profile.Category switch
        {
            DeviceCategory.Laptop => "device_laptop.png",
            DeviceCategory.Tablet => "device_tablet.png",
            _ => "device_desktop.png"
        };

        if (_deviceImages.TryGetValue(targetFile, out var bitmap))
        {
            ResultDeviceImage.Source = bitmap;
        }

        ResultDeviceTitle.Text = profile.DeviceTypeName;
        ResultDeviceSubtitle.Text = profile.DeviceSubtitle;

        SetSpecField(CpuValueText, profile.CpuName);
        SetSpecField(GpuValueText, profile.GpuName);
        SetSpecField(RamValueText, profile.RamSummary);
        SetSpecField(StorageValueText, profile.StorageSummary);
        SetSpecField(MonitorsValueText, profile.MonitorsSummary);
        SetSpecField(WindowsValueText, profile.WindowsVersion);
        SetSpecField(LanguageValueText, profile.SystemLanguage);

        _motionHelper.AnimateFadeOut(DetectingPanel, () =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                DetectingPanel.Visibility = Visibility.Collapsed;
                ResultPanel.Visibility = Visibility.Visible;
                _motionHelper.AnimateOnboardingReveal(ResultPanel);
                StartWorkButton.Focus(FocusState.Programmatic);
            });
        });
    }

    private static void SetSpecField(TextBlock textBlock, string value)
    {
        textBlock.Text = value;
        ToolTipService.SetToolTip(textBlock, value);
    }

    private void StartWorkButton_Click(object sender, RoutedEventArgs e)
    {
        StopSequence();

        _motionHelper.AnimateFadeOut(ResultPanel, () =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                ResultPanel.Visibility = Visibility.Collapsed;
                ShowcasePanel.Visibility = Visibility.Visible;
                ShowcasePanel.StartPresentation();
            });
        });
    }

    private void ShowcasePanel_Finished(object? sender, EventArgs e)
    {
        ShowcasePanel.StopPresentation();
        ShowcasePanel.Visibility = Visibility.Collapsed;
        Completed?.Invoke(this, EventArgs.Empty);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        StopSequence();
    }
}
