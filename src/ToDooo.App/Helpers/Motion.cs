using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.UI.ViewManagement;

namespace ToDooo.Helpers;

internal static class Motion
{
    private static readonly UISettings Settings = new();

    internal static bool Enabled => Settings.AnimationsEnabled;

    internal static CubicBezierEasingFunction EaseOut(Compositor compositor) =>
        compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0f), new Vector2(0f, 1f));

    internal static void Enter(UIElement element, float horizontal = 0, float vertical = 0)
    {
        ElementCompositionPreview.SetIsTranslationEnabled(element, true);
        var visual = ElementCompositionPreview.GetElementVisual(element);
        visual.StopAnimation("Translation");
        visual.StopAnimation("Opacity");
        visual.Properties.InsertVector3("Translation", Vector3.Zero);
        visual.Opacity = 1;
        if (!Enabled)
        {
            return;
        }

        var compositor = visual.Compositor;
        var easing = EaseOut(compositor);
        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.Duration = TimeSpan.FromMilliseconds(180);
        slide.InsertKeyFrame(0, new Vector3(horizontal, vertical, 0));
        slide.InsertKeyFrame(1, Vector3.Zero, easing);

        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.Duration = TimeSpan.FromMilliseconds(130);
        fade.InsertKeyFrame(0, 0.72f);
        fade.InsertKeyFrame(1, 1, easing);

        visual.StartAnimation("Translation", slide);
        visual.StartAnimation("Opacity", fade);
    }
}
