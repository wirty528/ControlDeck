using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI.ViewManagement;

namespace ControlDeck.App.Helpers;

/// <summary>
/// Centralizes Fluent 2 motion curves, timings, and Windows accessibility / transparency checks.
/// </summary>
public sealed class FluentMotionHelper
{
    public static readonly TimeSpan FasterDuration = TimeSpan.FromMilliseconds(83);
    public static readonly TimeSpan FastDuration = TimeSpan.FromMilliseconds(167);
    public static readonly TimeSpan NormalDuration = TimeSpan.FromMilliseconds(250);

    private readonly UISettings _uiSettings = new();

    public bool AnimationsEnabled => _uiSettings.AnimationsEnabled;
    public bool AdvancedEffectsEnabled => _uiSettings.AdvancedEffectsEnabled;

    public event EventHandler? VisualPreferencesChanged;

    public FluentMotionHelper()
    {
        _uiSettings.AdvancedEffectsEnabledChanged += OnSettingsChanged;
        _uiSettings.AnimationsEnabledChanged += OnSettingsChanged;
        _uiSettings.ColorValuesChanged += OnColorValuesChanged;
    }

    private void OnSettingsChanged(UISettings sender, UISettingsAnimationsEnabledChangedEventArgs args)
        => VisualPreferencesChanged?.Invoke(this, EventArgs.Empty);

    private void OnSettingsChanged(UISettings sender, object args)
        => VisualPreferencesChanged?.Invoke(this, EventArgs.Empty);

    private void OnColorValuesChanged(UISettings sender, object args)
        => VisualPreferencesChanged?.Invoke(this, EventArgs.Empty);

    public static CubicBezierEasingFunction CreateDecelerateEasing(Compositor compositor)
        => compositor.CreateCubicBezierEasingFunction(new Vector2(0f, 0f), new Vector2(0.2f, 1f));

    public static CubicBezierEasingFunction CreateAccelerateEasing(Compositor compositor)
        => compositor.CreateCubicBezierEasingFunction(new Vector2(0.4f, 0f), new Vector2(1f, 1f));

    public static CubicBezierEasingFunction CreateStandardEasing(Compositor compositor)
        => compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0f), new Vector2(0f, 1f));

    public void AnimateWindowEntrance(UIElement element)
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
        var ease = CreateDecelerateEasing(compositor);

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(0f, 0f);
        opacityAnim.InsertKeyFrame(1f, 1f, ease);
        opacityAnim.Duration = NormalDuration;

        var translateAnim = compositor.CreateVector3KeyFrameAnimation();
        translateAnim.InsertKeyFrame(0f, new Vector3(0f, 14f, 0f));
        translateAnim.InsertKeyFrame(1f, Vector3.Zero, ease);
        translateAnim.Duration = NormalDuration;

        visual.StartAnimation("Opacity", opacityAnim);
        visual.StartAnimation("Translation", translateAnim);
    }

    public void AnimateWindowExit(UIElement element, Action onCompleted)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);

        if (!AnimationsEnabled)
        {
            visual.Opacity = 0f;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            onCompleted();
            return;
        }

        var compositor = visual.Compositor;
        var ease = CreateAccelerateEasing(compositor);
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(0f, visual.Opacity);
        opacityAnim.InsertKeyFrame(1f, 0f, ease);
        opacityAnim.Duration = FastDuration;

        var translateAnim = compositor.CreateVector3KeyFrameAnimation();
        translateAnim.InsertKeyFrame(0f, Vector3.Zero);
        translateAnim.InsertKeyFrame(1f, new Vector3(0f, 12f, 0f), ease);
        translateAnim.Duration = FastDuration;

        visual.StartAnimation("Opacity", opacityAnim);
        visual.StartAnimation("Translation", translateAnim);

        batch.Completed += (_, _) =>
        {
            visual.Opacity = 1f;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            onCompleted();
        };
        batch.End();
    }

    public void AnimateCardReveal(UIElement element)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);

        if (!AnimationsEnabled)
        {
            visual.Opacity = 1f;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            return;
        }

        var compositor = visual.Compositor;
        var ease = CreateDecelerateEasing(compositor);

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(0f, 0f);
        opacityAnim.InsertKeyFrame(1f, 1f, ease);
        opacityAnim.Duration = FastDuration;

        var slideAnim = compositor.CreateVector3KeyFrameAnimation();
        slideAnim.InsertKeyFrame(0f, new Vector3(0f, 8f, 0f));
        slideAnim.InsertKeyFrame(1f, Vector3.Zero, ease);
        slideAnim.Duration = FastDuration;

        visual.StartAnimation("Opacity", opacityAnim);
        visual.StartAnimation("Translation", slideAnim);
    }

    public void AnimateIconSwap(UIElement element)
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
        var ease = CreateDecelerateEasing(compositor);

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(0f, 0f);
        opacityAnim.InsertKeyFrame(1f, 1f, ease);
        opacityAnim.Duration = FastDuration;

        var slideAnim = compositor.CreateVector3KeyFrameAnimation();
        slideAnim.InsertKeyFrame(0f, new Vector3(0f, 8f, 0f));
        slideAnim.InsertKeyFrame(1f, Vector3.Zero, ease);
        slideAnim.Duration = FastDuration;

        visual.StartAnimation("Opacity", opacityAnim);
        visual.StartAnimation("Translation", slideAnim);
    }

    public void AnimateOnboardingReveal(UIElement element)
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
        var ease = CreateDecelerateEasing(compositor);
        var duration = TimeSpan.FromMilliseconds(280);

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(0f, 0f);
        opacityAnim.InsertKeyFrame(1f, 1f, ease);
        opacityAnim.Duration = duration;

        var slideAnim = compositor.CreateVector3KeyFrameAnimation();
        slideAnim.InsertKeyFrame(0f, new Vector3(0f, 14f, 0f));
        slideAnim.InsertKeyFrame(1f, Vector3.Zero, ease);
        slideAnim.Duration = duration;

        visual.StartAnimation("Opacity", opacityAnim);
        visual.StartAnimation("Translation", slideAnim);
    }

    public void AnimateFadeOut(UIElement element, Action onCompleted)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);

        if (!AnimationsEnabled)
        {
            visual.Opacity = 0f;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            onCompleted();
            return;
        }

        var compositor = visual.Compositor;
        var ease = CreateAccelerateEasing(compositor);
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);

        var opacityAnim = compositor.CreateScalarKeyFrameAnimation();
        opacityAnim.InsertKeyFrame(0f, visual.Opacity);
        opacityAnim.InsertKeyFrame(1f, 0f, ease);
        opacityAnim.Duration = FastDuration;

        var slideAnim = compositor.CreateVector3KeyFrameAnimation();
        slideAnim.InsertKeyFrame(0f, Vector3.Zero);
        slideAnim.InsertKeyFrame(1f, new Vector3(0f, -10f, 0f), ease);
        slideAnim.Duration = FastDuration;

        visual.StartAnimation("Opacity", opacityAnim);
        visual.StartAnimation("Translation", slideAnim);

        batch.Completed += (_, _) =>
        {
            visual.Opacity = 1f;
            visual.Properties.InsertVector3("Translation", Vector3.Zero);
            onCompleted();
        };
        batch.End();
    }
}
