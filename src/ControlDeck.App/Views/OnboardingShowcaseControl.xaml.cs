using System.Numerics;
using ControlDeck.App.Helpers;
using ControlDeck.Core.Localization;
using Microsoft.UI.Composition;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.UI.ViewManagement;

namespace ControlDeck.App.Views;

/// <summary>
/// Authentic Windows 11 Fluent 2 / OOBE animated presentation for Control Deck onboarding.
/// Runs natively on Microsoft.UI.Composition with zero external dependencies,
/// automatic Light/Dark &amp; Mica support, RU/EN localization, and UISettings.AnimationsEnabled compliance.
/// </summary>
public sealed partial class OnboardingShowcaseControl : UserControl
{
    private sealed record SlideMeta(
        string TitleRu,
        string TitleEn,
        string SubtitleRu,
        string SubtitleEn,
        int DurationMs);

    private static readonly SlideMeta[] Slides =
    [
        new(
            "Всё под рукой — Win + Alt + Q",
            "Always at hand — Win + Alt + Q",
            "Компактный пульт плавно выезжает из трея рядом с часами",
            "A compact panel slides up from the tray near the clock",
            1900),
        new(
            "Звук, экран и быстрый VPN",
            "Sound, display & quick VPN",
            "Ползунки громкости, яркости и защищённое соединение в один клик",
            "Volume, brightness, and quick VPN toggle in one place",
            1950),
        new(
            "Выключится, когда всё докачается",
            "Shuts down when downloads finish",
            "Отследит загрузку до 100% и сам переведёт ПК в сон",
            "Tracks active downloads to 100% and puts your PC to sleep",
            2100),
        new(
            "Система и скорая помощь",
            "System & quick fixes",
            "Нагрузка процессора, памяти, диска и восстановление сети",
            "Live CPU, memory, and disk usage plus one-click network repair",
            2050),
        new(
            "Готово к работе",
            "Ready to go",
            "Пульт управления настроен и ждёт вашего запуска",
            "Control Deck is ready whenever you need it",
            2200)
    ];

    private readonly UISettings _uiSettings = new();
    private readonly UIElement[] _scenes;
    private readonly Border[] _dots;

    private DispatcherQueueTimer? _slideTimer;
    private DispatcherQueueTimer? _progressTimer;
    private CancellationTokenSource? _slideCts;
    private int _currentSlide;
    private int _sequenceId;
    private bool _isPlaying;

    /// <summary>
    /// When true, loops smoothly back to slide 1 after slide 5. Defaults to false (stops on final frame).
    /// </summary>
    public bool IsLooping { get; set; }

    /// <summary>
    /// Raised when the user clicks the primary "Начать работу" / "Get started" button.
    /// </summary>
    public event EventHandler? StartWorkRequested;

    /// <summary>
    /// Raised when the user clicks "Пропустить" / "Skip".
    /// </summary>
    public event EventHandler? SkipRequested;

    private bool AnimationsEnabled => _uiSettings.AnimationsEnabled;

    public OnboardingShowcaseControl()
    {
        InitializeComponent();

        _scenes =
        [
            Slide1Scene,
            Slide2Scene,
            Slide3Scene,
            Slide4Scene,
            Slide5Scene
        ];

        _dots = [Dot0, Dot1, Dot2, Dot3, Dot4];

        ApplyStaticLocalizedText();

        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        Loc.LanguageChanged += OnLanguageChanged;
    }

    /// <summary>
    /// Starts the 5-slide onboarding presentation from slide 1.
    /// </summary>
    public void StartPresentation()
    {
        StopPresentation();
        _isPlaying = true;
        _sequenceId++;
        GoToSlide(0, animateTransition: false);
    }

    /// <summary>
    /// Stops all active timers and composition animations cleanly.
    /// </summary>
    public void StopPresentation()
    {
        _isPlaying = false;
        _sequenceId++;
        CancelSlideTimers();
        StopPulseAnimation();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyStaticLocalizedText();
        if (!_isPlaying)
        {
            StartPresentation();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        StopPresentation();
        Loc.LanguageChanged -= OnLanguageChanged;
    }

    private void OnLanguageChanged(object? sender, string languageCode)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ApplyStaticLocalizedText();
            UpdateSlideCaption(_currentSlide);
        });
    }

    private void ApplyStaticLocalizedText()
    {
        SkipButtonText.Text = Loc.Pick("Пропустить", "Skip");
        ReplayButtonText.Text = Loc.Pick("Повторить", "Replay");
        StartWorkButtonText.Text = Loc.Pick("Начать работу", "Get started");

        Slide1MiniAppTitle.Text = Loc.Pick("Пульт управления", "Control Deck");
        Slide2VpnTitle.Text = Loc.Pick("Быстрый VPN", "Quick VPN");

        Slide3DownloadTitle.Text = Loc.Pick("Отслеживание загрузки", "Tracking download");
        Slide3DownloadSub.Text = Loc.Pick("Ждём завершения скачивания…", "Waiting for download to finish…");
        Slide3DoneTitle.Text = Loc.Pick("Загрузка завершена — 100%", "Download complete — 100%");
        Slide3DoneSub.Text = Loc.Pick("Переход в режим сна", "Entering sleep mode");

        Slide4CpuLabel.Text = Loc.Pick("Процессор", "CPU");
        Slide4RamLabel.Text = Loc.Pick("Память", "Memory");
        Slide4DiskLabel.Text = Loc.Pick("Диск", "Disk");
        Slide4FixTitle.Text = Loc.Pick("Починить интернет", "Fix internet");
        Slide4FixIdleText.Text = Loc.Pick("Запустить", "Fix now");
        Slide4FixSuccessText.Text = Loc.Pick("Готово", "Fixed");

        Slide5BrandLabel.Text = Loc.Pick("Пульт управления", "Control Deck");
    }

    private void GoToSlide(int index, bool animateTransition)
    {
        CancelSlideTimers();
        StopPulseAnimation();

        int prevIndex = _currentSlide;
        _currentSlide = Math.Clamp(index, 0, Slides.Length - 1);
        int runId = _sequenceId;

        _slideCts = new CancellationTokenSource();
        var ct = _slideCts.Token;

        UpdateChrome(_currentSlide);
        UpdateSlideCaption(_currentSlide);

        if (animateTransition && prevIndex != _currentSlide)
        {
            _scenes[prevIndex].Visibility = Visibility.Collapsed;
        }

        for (int i = 0; i < _scenes.Length; i++)
        {
            _scenes[i].Visibility = i == _currentSlide ? Visibility.Visible : Visibility.Collapsed;
        }

        AnimateElementEntrance(_scenes[_currentSlide], offsetY: 12f, durationMs: 280);
        if (animateTransition)
        {
            AnimateElementEntrance(CaptionPanel, offsetY: 8f, durationMs: 240);
        }

        PlaySceneAnimation(_currentSlide, ct);

        bool isLastSlide = _currentSlide == Slides.Length - 1;
        if (!isLastSlide || IsLooping)
        {
            _slideTimer = DispatcherQueue.CreateTimer();
            _slideTimer.Interval = TimeSpan.FromMilliseconds(Slides[_currentSlide].DurationMs);
            _slideTimer.IsRepeating = false;
            _slideTimer.Tick += (_, _) =>
            {
                if (ct.IsCancellationRequested || runId != _sequenceId || !_isPlaying)
                    return;

                int next = (_currentSlide + 1) % Slides.Length;
                GoToSlide(next, animateTransition: true);
            };
            _slideTimer.Start();
        }
    }

    private void UpdateChrome(int index)
    {
        bool isLast = index == Slides.Length - 1;

        StepCounterText.Text = $"{index + 1} / {Slides.Length}";
        SkipButton.Visibility = isLast ? Visibility.Collapsed : Visibility.Visible;
        ReplayButton.Visibility = isLast && !IsLooping ? Visibility.Visible : Visibility.Collapsed;

        // Update dot indicators
        var accentBrush = GetThemeBrush("AccentFillColorDefaultBrush");
        var neutralBrush = GetThemeBrush("TextFillColorTertiaryBrush");

        for (int i = 0; i < _dots.Length; i++)
        {
            bool active = i == index;
            _dots[i].Width = active ? 20 : 6;
            _dots[i].Opacity = active ? 1.0 : 0.4;
            if (active && accentBrush is not null)
                _dots[i].Background = accentBrush;
            else if (!active && neutralBrush is not null)
                _dots[i].Background = neutralBrush;
        }

        // Reveal primary CTA softly on the final slide
        if (isLast)
        {
            if (StartWorkButton.Visibility != Visibility.Visible)
            {
                StartWorkButton.Visibility = Visibility.Visible;
                AnimateElementEntrance(StartWorkButton, offsetY: 10f, durationMs: 320, delayMs: 220);
            }
        }
        else
        {
            StartWorkButton.Visibility = Visibility.Collapsed;
        }
    }

    private void UpdateSlideCaption(int index)
    {
        var meta = Slides[index];
        SlideTitleText.Text = Loc.Pick(meta.TitleRu, meta.TitleEn);
        SlideSubtitleText.Text = Loc.Pick(meta.SubtitleRu, meta.SubtitleEn);
    }

    private void PlaySceneAnimation(int index, CancellationToken ct)
    {
        switch (index)
        {
            case 0:
                PlaySlide1Animation(ct);
                break;
            case 1:
                PlaySlide2Animation(ct);
                break;
            case 2:
                PlaySlide3Animation(ct);
                break;
            case 3:
                PlaySlide4Animation(ct);
                break;
            case 4:
                PlaySlide5Animation();
                break;
        }
    }

    // -------------------------------------------------------------------------
    // Slide 1: Hotkey press -> Mini deck slides up from system tray
    // -------------------------------------------------------------------------
    private void PlaySlide1Animation(CancellationToken ct)
    {
        if (!AnimationsEnabled)
        {
            ResetVisual(Slide1HotkeyBadge, opacity: 1f);
            ResetVisual(Slide1Flyout, opacity: 1f);
            return;
        }

        // Subtle hotkey entrance
        AnimateElementEntrance(Slide1HotkeyBadge, offsetY: 8f, durationMs: 260, delayMs: 60);

        // Mini deck slides up smoothly from the tray
        ElementCompositionPreview.SetIsTranslationEnabled(Slide1Flyout, true);
        var flyoutVisual = ElementCompositionPreview.GetElementVisual(Slide1Flyout);
        var compositor = flyoutVisual.Compositor;
        var decelerate = FluentMotionHelper.CreateDecelerateEasing(compositor);

        flyoutVisual.CenterPoint = new Vector3(83f, 146f, 0f);
        flyoutVisual.Opacity = 0f;
        flyoutVisual.Properties.InsertVector3("Translation", new Vector3(0f, 30f, 0f));

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(0f, 0f);
        opacityAnim.InsertKeyFrame(1f, 1f, decelerate);
        opacityAnim.Duration = TimeSpan.FromMilliseconds(380);
        opacityAnim.DelayTime = TimeSpan.FromMilliseconds(280);

        var slideAnim = compositor.CreateVector3KeyFrameAnimation();
        slideAnim.InsertKeyFrame(0f, new Vector3(0f, 30f, 0f));
        slideAnim.InsertKeyFrame(1f, Vector3.Zero, decelerate);
        slideAnim.Duration = TimeSpan.FromMilliseconds(420);
        slideAnim.DelayTime = TimeSpan.FromMilliseconds(280);

        var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
        scaleAnim.InsertKeyFrame(0f, new Vector3(0.95f, 0.95f, 1f));
        scaleAnim.InsertKeyFrame(1f, Vector3.One, decelerate);
        scaleAnim.Duration = TimeSpan.FromMilliseconds(420);
        scaleAnim.DelayTime = TimeSpan.FromMilliseconds(280);

        flyoutVisual.StartAnimation("Opacity", opacityAnim);
        flyoutVisual.StartAnimation("Translation", slideAnim);
        flyoutVisual.StartAnimation("Scale", scaleAnim);

        // Gentle press feedback on Q keycap right as flyout rises
        var qVisual = ElementCompositionPreview.GetElementVisual(Slide1QKeyCap);
        qVisual.CenterPoint = new Vector3(13f, 12f, 0f);
        var pressAnim = compositor.CreateVector3KeyFrameAnimation();
        pressAnim.InsertKeyFrame(0f, Vector3.One);
        pressAnim.InsertKeyFrame(0.45f, new Vector3(0.90f, 0.90f, 1f), decelerate);
        pressAnim.InsertKeyFrame(1f, Vector3.One, decelerate);
        pressAnim.Duration = TimeSpan.FromMilliseconds(260);
        pressAnim.DelayTime = TimeSpan.FromMilliseconds(180);
        qVisual.StartAnimation("Scale", pressAnim);

        _ = ct;
    }

    // -------------------------------------------------------------------------
    // Slide 2: Volume & Brightness sliders glide + VPN toggle switches ON
    // -------------------------------------------------------------------------
    private void PlaySlide2Animation(CancellationToken ct)
    {
        const float trackWidth = 206f;
        const float thumbOffset = 8f;

        Slide2VpnStatus.Text = Loc.Pick("Отключено", "Disconnected");
        Slide2VolumeValue.Text = "34%";
        Slide2BrightnessValue.Text = "82%";

        if (!AnimationsEnabled)
        {
            SetBarScale(Slide2VolumeFill, 0.78f);
            SetTranslationX(Slide2VolumeThumb, trackWidth * 0.78f - thumbOffset);
            Slide2VolumeValue.Text = "78%";

            SetBarScale(Slide2BrightnessFill, 0.56f);
            SetTranslationX(Slide2BrightnessThumb, trackWidth * 0.56f - thumbOffset);
            Slide2BrightnessValue.Text = "56%";

            ResetVisual(Slide2VpnTrackOn, opacity: 1f);
            ResetVisual(Slide2VpnThumbOn, opacity: 1f);
            SetTranslationX(Slide2VpnThumb, 20f);
            Slide2VpnStatus.Text = Loc.Pick("Подключено", "Connected");
            return;
        }

        // Volume: 34% -> 78%
        AnimateSlider(
            Slide2VolumeFill,
            Slide2VolumeThumb,
            trackWidth,
            fromRatio: 0.34f,
            toRatio: 0.78f,
            durationMs: 650,
            delayMs: 140);

        // Brightness: 82% -> 56%
        AnimateSlider(
            Slide2BrightnessFill,
            Slide2BrightnessThumb,
            trackWidth,
            fromRatio: 0.82f,
            toRatio: 0.56f,
            durationMs: 650,
            delayMs: 320);

        // Update numeric readouts smoothly
        _ = RunDelayedAsync(420, ct, () => Slide2VolumeValue.Text = "78%");
        _ = RunDelayedAsync(620, ct, () => Slide2BrightnessValue.Text = "56%");

        // VPN ToggleSwitch: OFF -> ON
        ResetVisual(Slide2VpnTrackOn, opacity: 0f);
        ResetVisual(Slide2VpnThumbOn, opacity: 0f);
        SetTranslationX(Slide2VpnThumb, 0f);

        _ = RunDelayedAsync(720, ct, () =>
        {
            var compositor = ElementCompositionPreview.GetElementVisual(Slide2VpnThumb).Compositor;
            var standard = FluentMotionHelper.CreateStandardEasing(compositor);
            var duration = TimeSpan.FromMilliseconds(260);

            ElementCompositionPreview.SetIsTranslationEnabled(Slide2VpnThumb, true);
            var thumbVisual = ElementCompositionPreview.GetElementVisual(Slide2VpnThumb);
            var moveAnim = compositor.CreateVector3KeyFrameAnimation();
            moveAnim.InsertKeyFrame(0f, Vector3.Zero);
            moveAnim.InsertKeyFrame(1f, new Vector3(20f, 0f, 0f), standard);
            moveAnim.Duration = duration;
            thumbVisual.StartAnimation("Translation", moveAnim);

            AnimateOpacity(Slide2VpnTrackOn, 0f, 1f, 220, 0);
            AnimateOpacity(Slide2VpnThumbOn, 0f, 1f, 220, 0);
            Slide2VpnStatus.Text = Loc.Pick("Подключено", "Connected");
        });
    }

    // -------------------------------------------------------------------------
    // Slide 3: Download progress 64% -> 100%, then cross-fade to Sleep + Check
    // -------------------------------------------------------------------------
    private void PlaySlide3Animation(CancellationToken ct)
    {
        if (!AnimationsEnabled)
        {
            ResetVisual(Slide3DownloadGroup, opacity: 0f);
            ResetVisual(Slide3CompleteGroup, opacity: 1f);
            Slide3PercentText.Text = "100%";
            return;
        }

        ResetVisual(Slide3DownloadGroup, opacity: 1f);
        ResetVisual(Slide3CompleteGroup, opacity: 0f);
        Slide3PercentText.Text = "64%";

        // Animate progress bar from 64% -> 100%
        var barVisual = ElementCompositionPreview.GetElementVisual(Slide3ProgressFill);
        var compositor = barVisual.Compositor;
        var standard = FluentMotionHelper.CreateStandardEasing(compositor);

        barVisual.CenterPoint = Vector3.Zero;
        var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
        scaleAnim.InsertKeyFrame(0f, new Vector3(0.64f, 1f, 1f));
        scaleAnim.InsertKeyFrame(1f, Vector3.One, standard);
        scaleAnim.Duration = TimeSpan.FromMilliseconds(820);
        scaleAnim.DelayTime = TimeSpan.FromMilliseconds(120);
        barVisual.StartAnimation("Scale", scaleAnim);

        // Live percentage ticker (64% -> 100%)
        int elapsedMs = 0;
        const int totalMs = 820;
        _progressTimer = DispatcherQueue.CreateTimer();
        _progressTimer.Interval = TimeSpan.FromMilliseconds(33);
        _progressTimer.Tick += (_, _) =>
        {
            if (ct.IsCancellationRequested)
            {
                _progressTimer?.Stop();
                return;
            }

            elapsedMs += 33;
            double t = Math.Clamp((elapsedMs - 100.0) / totalMs, 0.0, 1.0);
            double eased = 1.0 - Math.Pow(1.0 - t, 3.0);
            int pct = (int)Math.Round(64 + 36 * eased);
            Slide3PercentText.Text = $"{pct}%";

            if (t >= 1.0)
            {
                _progressTimer?.Stop();
            }
        };
        _progressTimer.Start();

        // Cross-fade into Sleep + Green Checkmark at 1040ms
        _ = RunDelayedAsync(1040, ct, () =>
        {
            AnimateOpacity(Slide3DownloadGroup, 1f, 0f, 180, 0);
            AnimateElementEntrance(Slide3CompleteGroup, offsetY: 10f, durationMs: 300, delayMs: 90);

            var badgeVisual = ElementCompositionPreview.GetElementVisual(Slide3CheckBadge);
            var c = badgeVisual.Compositor;
            var decel = FluentMotionHelper.CreateDecelerateEasing(c);
            badgeVisual.CenterPoint = new Vector3(11f, 11f, 0f);
            var popAnim = c.CreateVector3KeyFrameAnimation();
            popAnim.InsertKeyFrame(0f, new Vector3(0.4f, 0.4f, 1f));
            popAnim.InsertKeyFrame(1f, Vector3.One, decel);
            popAnim.Duration = TimeSpan.FromMilliseconds(260);
            popAnim.DelayTime = TimeSpan.FromMilliseconds(200);
            badgeVisual.StartAnimation("Scale", popAnim);
        });
    }

    // -------------------------------------------------------------------------
    // Slide 4: 3 Staggered Telemetry Tiles + "Fix Internet" -> Green Checkmark
    // -------------------------------------------------------------------------
    private void PlaySlide4Animation(CancellationToken ct)
    {
        if (!AnimationsEnabled)
        {
            ResetVisual(Slide4CpuTile, opacity: 1f);
            ResetVisual(Slide4RamTile, opacity: 1f);
            ResetVisual(Slide4DiskTile, opacity: 1f);
            ResetVisual(Slide4FixCard, opacity: 1f);
            SetBarScale(Slide4CpuBar, 0.24f);
            SetBarScale(Slide4RamBar, 0.48f);
            SetBarScale(Slide4DiskBar, 0.12f);
            ResetVisual(Slide4FixIdleBadge, opacity: 0f);
            ResetVisual(Slide4FixSuccessBadge, opacity: 1f);
            return;
        }

        AnimateElementEntrance(Slide4CpuTile, offsetY: 10f, durationMs: 240, delayMs: 0);
        AnimateElementEntrance(Slide4RamTile, offsetY: 10f, durationMs: 240, delayMs: 80);
        AnimateElementEntrance(Slide4DiskTile, offsetY: 10f, durationMs: 240, delayMs: 160);
        AnimateElementEntrance(Slide4FixCard, offsetY: 10f, durationMs: 260, delayMs: 220);

        AnimateBarFill(Slide4CpuBar, 0.24f, durationMs: 420, delayMs: 140);
        AnimateBarFill(Slide4RamBar, 0.48f, durationMs: 460, delayMs: 220);
        AnimateBarFill(Slide4DiskBar, 0.12f, durationMs: 380, delayMs: 300);

        ResetVisual(Slide4FixIdleBadge, opacity: 1f);
        ResetVisual(Slide4FixSuccessBadge, opacity: 0f);

        // Transition "Fix Internet" button to Green Checkmark badge
        _ = RunDelayedAsync(780, ct, () =>
        {
            AnimateOpacity(Slide4FixIdleBadge, 1f, 0f, 160, 0);
            AnimateOpacity(Slide4FixSuccessBadge, 0f, 1f, 220, 80);

            var badgeVisual = ElementCompositionPreview.GetElementVisual(Slide4FixSuccessBadge);
            var c = badgeVisual.Compositor;
            var decel = FluentMotionHelper.CreateDecelerateEasing(c);
            badgeVisual.CenterPoint = new Vector3(36f, 12f, 0f);
            var scaleAnim = c.CreateVector3KeyFrameAnimation();
            scaleAnim.InsertKeyFrame(0f, new Vector3(0.88f, 0.88f, 1f));
            scaleAnim.InsertKeyFrame(1f, Vector3.One, decel);
            scaleAnim.Duration = TimeSpan.FromMilliseconds(240);
            scaleAnim.DelayTime = TimeSpan.FromMilliseconds(80);
            badgeVisual.StartAnimation("Scale", scaleAnim);
        });
    }

    // -------------------------------------------------------------------------
    // Slide 5: Control Deck Emblem + Subtle Fluent Hairline Pulse + CTA
    // -------------------------------------------------------------------------
    private void PlaySlide5Animation()
    {
        if (!AnimationsEnabled)
        {
            ResetVisual(Slide5LogoCard, opacity: 1f);
            ResetVisual(Slide5ReadyPill, opacity: 1f);
            ResetVisual(Slide5PulseRing, opacity: 0f);
            return;
        }

        AnimateElementEntrance(Slide5LogoCard, offsetY: 12f, durationMs: 320, delayMs: 0);
        AnimateElementEntrance(Slide5ReadyPill, offsetY: 8f, durationMs: 280, delayMs: 120);

        // Clean, subtle Windows 11 hairline pulse ring (no neon glow)
        var ringVisual = ElementCompositionPreview.GetElementVisual(Slide5PulseRing);
        var compositor = ringVisual.Compositor;
        var decelerate = FluentMotionHelper.CreateDecelerateEasing(compositor);

        ringVisual.CenterPoint = new Vector3(52f, 52f, 0f);

        var scaleAnim = compositor.CreateVector3KeyFrameAnimation();
        scaleAnim.InsertKeyFrame(0f, new Vector3(0.86f, 0.86f, 1f));
        scaleAnim.InsertKeyFrame(1f, new Vector3(1.16f, 1.16f, 1f), decelerate);
        scaleAnim.Duration = TimeSpan.FromMilliseconds(2100);
        scaleAnim.IterationBehavior = AnimationIterationBehavior.Forever;

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(0f, 0.42f);
        opacityAnim.InsertKeyFrame(0.75f, 0.0f, decelerate);
        opacityAnim.InsertKeyFrame(1f, 0.0f);
        opacityAnim.Duration = TimeSpan.FromMilliseconds(2100);
        opacityAnim.IterationBehavior = AnimationIterationBehavior.Forever;

        ringVisual.StartAnimation("Scale", scaleAnim);
        ringVisual.StartAnimation("Opacity", opacityAnim);
    }

    private void StopPulseAnimation()
    {
        var ringVisual = ElementCompositionPreview.GetElementVisual(Slide5PulseRing);
        ringVisual.StopAnimation("Scale");
        ringVisual.StopAnimation("Opacity");
        ringVisual.Opacity = 0f;
    }

    // -------------------------------------------------------------------------
    // Composition Helpers (Fluent Motion Curves)
    // -------------------------------------------------------------------------
    private void AnimateElementEntrance(UIElement element, float offsetY, int durationMs, int delayMs = 0)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);

        if (!AnimationsEnabled)
        {
            visual.StopAnimation("Opacity");
            visual.StopAnimation("Translation");
            visual.Opacity = 1f;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            return;
        }

        var compositor = visual.Compositor;
        var ease = FluentMotionHelper.CreateDecelerateEasing(compositor);
        var duration = TimeSpan.FromMilliseconds(durationMs);
        var delay = TimeSpan.FromMilliseconds(delayMs);

        visual.Opacity = 0f;
        visual.Properties.InsertVector3("Translation", new Vector3(0f, offsetY, 0f));

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(0f, 0f);
        opacityAnim.InsertKeyFrame(1f, 1f, ease);
        opacityAnim.Duration = duration;
        opacityAnim.DelayTime = delay;

        var translateAnim = compositor.CreateVector3KeyFrameAnimation();
        translateAnim.InsertKeyFrame(0f, new Vector3(0f, offsetY, 0f));
        translateAnim.InsertKeyFrame(1f, Vector3.Zero, ease);
        translateAnim.Duration = duration;
        translateAnim.DelayTime = delay;

        visual.StartAnimation("Opacity", opacityAnim);
        visual.StartAnimation("Translation", translateAnim);
    }

    private static void AnimateOpacity(UIElement element, float from, float to, int durationMs, int delayMs)
    {
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        var ease = FluentMotionHelper.CreateStandardEasing(compositor);

        var anim = compositor.CreateScalarKeyFrameAnimation();
        anim.InsertKeyFrame(0f, from);
        anim.InsertKeyFrame(1f, to, ease);
        anim.Duration = TimeSpan.FromMilliseconds(durationMs);
        anim.DelayTime = TimeSpan.FromMilliseconds(delayMs);
        visual.StartAnimation("Opacity", anim);
    }

    private static void AnimateSlider(
        UIElement fillBar,
        UIElement thumb,
        float trackWidth,
        float fromRatio,
        float toRatio,
        int durationMs,
        int delayMs)
    {
        const float thumbHalf = 8f;

        var fillVisual = ElementCompositionPreview.GetElementVisual(fillBar);
        var compositor = fillVisual.Compositor;
        var standard = FluentMotionHelper.CreateStandardEasing(compositor);
        var duration = TimeSpan.FromMilliseconds(durationMs);
        var delay = TimeSpan.FromMilliseconds(delayMs);

        fillVisual.CenterPoint = Vector3.Zero;
        fillVisual.Scale = new Vector3(fromRatio, 1f, 1f);

        var fillAnim = compositor.CreateVector3KeyFrameAnimation();
        fillAnim.InsertKeyFrame(0f, new Vector3(fromRatio, 1f, 1f));
        fillAnim.InsertKeyFrame(1f, new Vector3(toRatio, 1f, 1f), standard);
        fillAnim.Duration = duration;
        fillAnim.DelayTime = delay;
        fillVisual.StartAnimation("Scale", fillAnim);

        ElementCompositionPreview.SetIsTranslationEnabled(thumb, true);
        var thumbVisual = ElementCompositionPreview.GetElementVisual(thumb);
        float fromX = Math.Max(0f, trackWidth * fromRatio - thumbHalf);
        float toX = Math.Max(0f, trackWidth * toRatio - thumbHalf);
        thumbVisual.Properties.InsertVector3("Translation", new Vector3(fromX, 0f, 0f));

        var thumbAnim = compositor.CreateVector3KeyFrameAnimation();
        thumbAnim.InsertKeyFrame(0f, new Vector3(fromX, 0f, 0f));
        thumbAnim.InsertKeyFrame(1f, new Vector3(toX, 0f, 0f), standard);
        thumbAnim.Duration = duration;
        thumbAnim.DelayTime = delay;
        thumbVisual.StartAnimation("Translation", thumbAnim);
    }

    private static void AnimateBarFill(UIElement bar, float targetRatio, int durationMs, int delayMs)
    {
        var visual = ElementCompositionPreview.GetElementVisual(bar);
        var compositor = visual.Compositor;
        var ease = FluentMotionHelper.CreateDecelerateEasing(compositor);

        visual.CenterPoint = Vector3.Zero;
        visual.Scale = new Vector3(0.05f, 1f, 1f);

        var anim = compositor.CreateVector3KeyFrameAnimation();
        anim.InsertKeyFrame(0f, new Vector3(0.05f, 1f, 1f));
        anim.InsertKeyFrame(1f, new Vector3(targetRatio, 1f, 1f), ease);
        anim.Duration = TimeSpan.FromMilliseconds(durationMs);
        anim.DelayTime = TimeSpan.FromMilliseconds(delayMs);
        visual.StartAnimation("Scale", anim);
    }

    private static void SetBarScale(UIElement bar, float ratio)
    {
        var visual = ElementCompositionPreview.GetElementVisual(bar);
        visual.StopAnimation("Scale");
        visual.CenterPoint = Vector3.Zero;
        visual.Scale = new Vector3(ratio, 1f, 1f);
    }

    private static void SetTranslationX(UIElement element, float x)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation("Translation");
        visual.Properties.InsertVector3("Translation", new Vector3(x, 0f, 0f));
    }

    private static void ResetVisual(UIElement element, float opacity)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation("Opacity");
        visual.StopAnimation("Translation");
        visual.StopAnimation("Scale");
        visual.Opacity = opacity;
        visual.Properties.InsertVector3("Translation", Vector3.Zero);
        visual.Scale = Vector3.One;
    }

    private async Task RunDelayedAsync(int delayMs, CancellationToken ct, Action action)
    {
        try
        {
            await Task.Delay(delayMs, ct);
            if (!ct.IsCancellationRequested)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!ct.IsCancellationRequested)
                        action();
                });
            }
        }
        catch (OperationCanceledException)
        {
            // Expected when slide changes or presentation stops.
        }
    }

    private void CancelSlideTimers()
    {
        if (_slideTimer is not null)
        {
            _slideTimer.Stop();
            _slideTimer = null;
        }

        if (_progressTimer is not null)
        {
            _progressTimer.Stop();
            _progressTimer = null;
        }

        if (_slideCts is not null)
        {
            _slideCts.Cancel();
            _slideCts.Dispose();
            _slideCts = null;
        }
    }

    private static Brush? GetThemeBrush(string key)
    {
        return Application.Current.Resources.TryGetValue(key, out var value) ? value as Brush : null;
    }

    // -------------------------------------------------------------------------
    // User Interactions
    // -------------------------------------------------------------------------
    private void PagerDot_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && int.TryParse(btn.Tag?.ToString(), out int target))
        {
            _isPlaying = true;
            GoToSlide(target, animateTransition: true);
        }
    }

    private void SkipButton_Click(object sender, RoutedEventArgs e)
    {
        StopPresentation();
        SkipRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ReplayButton_Click(object sender, RoutedEventArgs e)
    {
        StartPresentation();
    }

    private void StartWorkButton_Click(object sender, RoutedEventArgs e)
    {
        StopPresentation();
        StartWorkRequested?.Invoke(this, EventArgs.Empty);
    }
}
