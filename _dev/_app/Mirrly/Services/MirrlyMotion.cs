using System.Numerics;
using System.Runtime.CompilerServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace Mirrly.Services;

internal static class MirrlyMotion
{
    private static readonly Vector2 EaseOutControl1 = new(0.23f, 1.0f);
    private static readonly Vector2 EaseOutControl2 = new(0.32f, 1.0f);
    private static readonly ConditionalWeakTable<FrameworkElement, PressHookState> PressHooks = new();
    private static readonly ConditionalWeakTable<FontIcon, IconConfirmState> IconConfirmStates = new();
    private static readonly ConditionalWeakTable<TextBlock, LabelConfirmState> LabelConfirmStates = new();
    private static readonly UISettings UiSettings = new();

    private static Color DefaultConfirmEmerald => Color.FromArgb(255, 110, 231, 183);

    private sealed class PressHookState
    {
        public float PressedScale;
        public bool IsPressed;
    }

    private sealed class IconConfirmState
    {
        public string OriginalGlyph = string.Empty;
        public Brush? OriginalForeground;
        public int Generation;
        public bool IsActive;
    }

    private sealed class LabelConfirmState
    {
        public string OriginalText = string.Empty;
        public int Generation;
        public bool IsActive;
    }

    public static bool AreAnimationsEnabled => AnimationsEnabled;

    private static bool AnimationsEnabled
    {
        get
        {
            try
            {
                return UiSettings.AnimationsEnabled;
            }
            catch
            {
                return true;
            }
        }
    }

    public static void AttachPressFeedbackOnLoaded(FrameworkElement root, float pressedScale = 0.97f)
    {
        if (root.IsLoaded)
        {
            AttachPressFeedbackRecursive(root, pressedScale);
            return;
        }

        void OnLoaded(object sender, RoutedEventArgs args)
        {
            root.Loaded -= OnLoaded;
            AttachPressFeedbackRecursive(root, pressedScale);
        }

        root.Loaded += OnLoaded;
    }

    public static void AttachPressFeedbackRecursive(DependencyObject root, float pressedScale = 0.97f)
    {
        if (root is FrameworkElement element && element is ButtonBase)
        {
            AttachPressFeedback(element, pressedScale);
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            AttachPressFeedbackRecursive(child, pressedScale);
        }
    }

    public static void AttachPressFeedback(FrameworkElement element, float pressedScale = 0.97f)
    {
        if (PressHooks.TryGetValue(element, out _))
        {
            return;
        }

        var state = new PressHookState { PressedScale = pressedScale };
        PressHooks.Add(element, state);

        UpdateCenterPoint(element);
        element.SizeChanged += (_, _) => UpdateCenterPoint(element);

        element.AddHandler(
            UIElement.PointerPressedEvent,
            new PointerEventHandler((_, _) =>
            {
                if (element is Control { IsEnabled: false })
                {
                    return;
                }

                state.IsPressed = true;
                if (AnimationsEnabled)
                {
                    AnimateScale(element, state.PressedScale, durationMs: 110);
                }
            }),
            handledEventsToo: true);

        void Release()
        {
            if (!state.IsPressed)
            {
                return;
            }

            state.IsPressed = false;
            if (AnimationsEnabled)
            {
                AnimateScale(element, 1.0f, durationMs: 160);
            }
        }

        element.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => Release()), handledEventsToo: true);
        element.AddHandler(UIElement.PointerCanceledEvent, new PointerEventHandler((_, _) => Release()), handledEventsToo: true);
        element.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler((_, _) => Release()), handledEventsToo: true);
        element.PointerExited += (_, _) => Release();
    }

    public static void AnimatePageEntrance(UIElement? element)
    {
        if (element is null)
        {
            return;
        }

        AnimateReveal(element, fromY: 8f, fromScale: 0.992f, durationMs: 170);
    }

    public static void AnimatePanelReveal(UIElement? element, float fromY = 10f, int durationMs = 190)
    {
        if (element is null)
        {
            return;
        }

        AnimateReveal(element, fromY: fromY, fromScale: 0.985f, durationMs: durationMs);
    }

    public static void AnimateReveal(
        UIElement element,
        float fromY = 8f,
        float fromScale = 0.985f,
        int durationMs = 175)
    {
        if (!AnimationsEnabled)
        {
            element.Opacity = 1;
            return;
        }

        try
        {
            if (element is FrameworkElement fe)
            {
                UpdateCenterPoint(fe);
            }

            ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            var visual = ElementCompositionPreview.GetElementVisual(element);
            var compositor = visual.Compositor;
            var easing = compositor.CreateCubicBezierEasingFunction(EaseOutControl1, EaseOutControl2);
            var duration = TimeSpan.FromMilliseconds(durationMs);

            var opacity = compositor.CreateScalarKeyFrameAnimation();
            opacity.InsertKeyFrame(0f, 0f);
            opacity.InsertKeyFrame(1f, 1f, easing);
            opacity.Duration = TimeSpan.FromMilliseconds(Math.Min(durationMs, 145));

            var translation = compositor.CreateVector3KeyFrameAnimation();
            translation.InsertKeyFrame(0f, new Vector3(0f, fromY, 0f));
            translation.InsertKeyFrame(1f, Vector3.Zero, easing);
            translation.Duration = duration;

            var scale = compositor.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(0f, new Vector3(fromScale, fromScale, 1f));
            scale.InsertKeyFrame(1f, Vector3.One, easing);
            scale.Duration = duration;

            visual.StartAnimation("Opacity", opacity);
            visual.StartAnimation("Translation", translation);
            visual.StartAnimation("Scale", scale);
        }
        catch
        {
            element.Opacity = 1;
        }
    }

    public static void StartStatusPulse(UIElement? element)
    {
        if (element is null || !AnimationsEnabled)
        {
            return;
        }

        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            var compositor = visual.Compositor;
            var animation = compositor.CreateScalarKeyFrameAnimation();
            animation.InsertKeyFrame(0f, 1.0f);
            animation.InsertKeyFrame(0.5f, 0.42f);
            animation.InsertKeyFrame(1.0f, 1.0f);
            animation.Duration = TimeSpan.FromMilliseconds(1800);
            animation.IterationBehavior = AnimationIterationBehavior.Forever;
            visual.StartAnimation("Opacity", animation);
        }
        catch
        {
            // Safe ignore if element visual is unavailable.
        }
    }

    public static void StopStatusPulse(UIElement? element)
    {
        if (element is null)
        {
            return;
        }

        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            visual.StopAnimation("Opacity");
            visual.Opacity = 1.0f;
        }
        catch
        {
            element.Opacity = 1.0;
        }
    }

    public static void AnimateIconSpinOnce(UIElement? element, int durationMs = 380)
    {
        if (element is null || !AnimationsEnabled)
        {
            return;
        }

        try
        {
            if (element is FrameworkElement fe)
            {
                UpdateCenterPoint(fe);
            }

            var visual = ElementCompositionPreview.GetElementVisual(element);
            var compositor = visual.Compositor;
            var easing = compositor.CreateCubicBezierEasingFunction(EaseOutControl1, EaseOutControl2);

            var rotation = compositor.CreateScalarKeyFrameAnimation();
            rotation.InsertKeyFrame(0f, 0f);
            rotation.InsertKeyFrame(1f, 360f, easing);
            rotation.Duration = TimeSpan.FromMilliseconds(durationMs);

            visual.StartAnimation("RotationAngleInDegrees", rotation);
        }
        catch
        {
            // Safe ignore if visual tree is not realized yet.
        }
    }

    public static async Task FlashIconConfirmAsync(
        FontIcon? icon,
        string confirmGlyph = "\uE73E",
        Color? confirmColor = null,
        int holdMs = 1150)
    {
        if (icon is null)
        {
            return;
        }

        var state = IconConfirmStates.GetOrCreateValue(icon);
        if (!state.IsActive)
        {
            state.OriginalGlyph = icon.Glyph;
            state.OriginalForeground = icon.Foreground;
        }

        state.IsActive = true;
        var generation = ++state.Generation;

        icon.Glyph = confirmGlyph;
        icon.Foreground = new SolidColorBrush(confirmColor ?? DefaultConfirmEmerald);
        PulsePop(icon, peakScale: 1.16f);

        await Task.Delay(holdMs);

        if (generation != state.Generation)
        {
            return;
        }

        state.IsActive = false;
        icon.Glyph = state.OriginalGlyph;
        if (state.OriginalForeground is not null)
        {
            icon.Foreground = state.OriginalForeground;
        }
        else
        {
            icon.ClearValue(Control.ForegroundProperty);
        }
    }

    public static async Task FlashButtonConfirmAsync(
        FontIcon? icon,
        TextBlock? label,
        string? confirmLabel = null,
        Color? confirmColor = null,
        int holdMs = 1300)
    {
        LabelConfirmState? labelState = null;
        var labelGeneration = 0;

        if (label is not null && !string.IsNullOrWhiteSpace(confirmLabel))
        {
            labelState = LabelConfirmStates.GetOrCreateValue(label);
            if (!labelState.IsActive)
            {
                labelState.OriginalText = label.Text;
            }

            labelState.IsActive = true;
            labelGeneration = ++labelState.Generation;
            label.Text = confirmLabel;
        }

        await FlashIconConfirmAsync(icon, "\uE73E", confirmColor, holdMs);

        if (label is not null && labelState is not null && labelGeneration == labelState.Generation)
        {
            labelState.IsActive = false;
            if (string.Equals(label.Text, confirmLabel, StringComparison.Ordinal))
            {
                label.Text = labelState.OriginalText;
            }
        }
    }

    private static void PulsePop(FrameworkElement element, float peakScale = 1.12f)
    {
        if (!AnimationsEnabled)
        {
            return;
        }

        try
        {
            UpdateCenterPoint(element);
            var visual = ElementCompositionPreview.GetElementVisual(element);
            var compositor = visual.Compositor;
            var easing = compositor.CreateCubicBezierEasingFunction(EaseOutControl1, EaseOutControl2);

            var scale = compositor.CreateVector3KeyFrameAnimation();
            scale.InsertKeyFrame(0f, Vector3.One);
            scale.InsertKeyFrame(0.35f, new Vector3(peakScale, peakScale, 1f), easing);
            scale.InsertKeyFrame(1f, Vector3.One, easing);
            scale.Duration = TimeSpan.FromMilliseconds(220);

            visual.StartAnimation("Scale", scale);
        }
        catch
        {
            // Safe ignore if element is not in visual tree.
        }
    }

    private static void UpdateCenterPoint(FrameworkElement element)
    {
        try
        {
            var visual = ElementCompositionPreview.GetElementVisual(element);
            visual.CenterPoint = new Vector3(
                (float)(element.ActualWidth * 0.5),
                (float)(element.ActualHeight * 0.5),
                0f);
        }
        catch
        {
            // Safe ignore before visual attachment.
        }
    }

    private static void AnimateScale(FrameworkElement element, float targetScale, int durationMs)
    {
        try
        {
            UpdateCenterPoint(element);
            var visual = ElementCompositionPreview.GetElementVisual(element);
            var compositor = visual.Compositor;
            var easing = compositor.CreateCubicBezierEasingFunction(EaseOutControl1, EaseOutControl2);

            var animation = compositor.CreateVector3KeyFrameAnimation();
            animation.InsertKeyFrame(1f, new Vector3(targetScale, targetScale, 1f), easing);
            animation.Duration = TimeSpan.FromMilliseconds(durationMs);
            visual.StartAnimation("Scale", animation);
        }
        catch
        {
            // Safe ignore if element is unloaded.
        }
    }
}
