using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;

namespace Roomwright.Views;

/// <summary>
/// The house entrance: fade in while rising 12 px, 280 ms on EaseSmooth (MotionTokens.xaml).
/// With reduced motion the element only fades. (KeyFrameAnimation.DelayTime is not implemented on Uno, so no stagger here.)
/// </summary>
public static class Entrance
{
    public static bool ReduceMotion { get; set; }

    public static void Play(UIElement element)
    {
        // An element that is not in the tree yet has nothing to enter from; animating it there can
        // leave its visual at opacity 0.
        if (element is FrameworkElement { IsLoaded: false })
        {
            return;
        }
        var visual = ElementCompositionPreview.GetElementVisual(element);
        var compositor = visual.Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new Vector2(0.23f, 1f), new Vector2(0.32f, 1f));
        var duration = TimeSpan.FromMilliseconds(ReduceMotion ? 150 : 280);

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, 0);
        fade.InsertKeyFrame(1, 1, ease);
        fade.Duration = duration;
        visual.StartAnimation("Opacity", fade);

        if (ReduceMotion)
        {
            return;
        }
        // Translation has to be enabled before it can be animated.
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var rise = compositor.CreateVector3KeyFrameAnimation();
        rise.InsertKeyFrame(0, new Vector3(0, 12, 0));
        rise.InsertKeyFrame(1, Vector3.Zero, ease);
        rise.Duration = duration;
        visual.StartAnimation("Translation", rise);
    }
}
