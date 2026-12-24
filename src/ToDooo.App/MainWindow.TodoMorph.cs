using System.Diagnostics;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Windows.Foundation;
using Windows.UI;

namespace ToDooo;

public sealed partial class MainWindow
{
    private sealed class TabAddBurstParticle
    {
        public required Ellipse Shape { get; init; }
        public double Angle { get; init; }
        public double Distance { get; init; }
        public double Delay { get; init; }
    }

    private readonly Stopwatch _tabAddBurstClock = new();
    private readonly List<TabAddBurstParticle> _tabAddBurstParticles = new();
    private Ellipse? _tabAddBurstRing;
    private Ellipse? _tabAddBurstCore;
    private Action? _tabAddBurstCompleted;
    private Point _tabAddBurstCenter;
    private double _tabAddBurstElapsedSeconds;
    private double _tabAddBurstLastFrameSeconds;
    private double _tabAddBurstDurationSeconds = 0.52;
    private bool _tabAddBurstRenderingHooked;

    private void StartTabAddSpinner()
    {
        TabAddSyncGlyph.Opacity = 1;
        TabAddCheckGlyph.Opacity = 0;
        TabAddPlus.Opacity = 0;

        var visual = ElementCompositionPreview.GetElementVisual(TabAddSyncGlyph);
        visual.CenterPoint = new Vector3(9f, 9f, 0f);
        visual.StopAnimation("RotationAngleInDegrees");
        visual.RotationAngleInDegrees = 0f;

        var spin = visual.Compositor.CreateScalarKeyFrameAnimation();
        spin.Duration = TimeSpan.FromMilliseconds(820);
        spin.InsertKeyFrame(0f, 0f);
        spin.InsertKeyFrame(1f, 360f);
        spin.IterationBehavior = Microsoft.UI.Composition.AnimationIterationBehavior.Forever;
        visual.StartAnimation("RotationAngleInDegrees", spin);
    }

    private void StopTabAddSpinner()
    {
        var visual = ElementCompositionPreview.GetElementVisual(TabAddSyncGlyph);
        visual.StopAnimation("RotationAngleInDegrees");
        visual.RotationAngleInDegrees = 0f;
        TabAddSyncGlyph.Opacity = 0;
    }

    private void PlayTabAddSuccessBurst(Color accentColor, Action completed)
    {
        CancelTabAddSuccessBurst();
        StopTabAddSpinner();
        TabAddCheckGlyph.Opacity = 1;
        TabAddPlus.Opacity = 0;

        var buttonRect = BoundsInRoot(TabAddSaveButton);
        _tabAddBurstCenter = new Point(
            buttonRect.X + (buttonRect.Width / 2),
            buttonRect.Y + (buttonRect.Height / 2));
        _tabAddBurstCompleted = completed;

        _tabAddBurstRing = new Ellipse
        {
            Width = 28,
            Height = 28,
            Stroke = new SolidColorBrush(accentColor),
            StrokeThickness = 2.4,
            Opacity = 0,
            IsHitTestVisible = false,
        };
        _tabAddBurstCore = new Ellipse
        {
            Width = 18,
            Height = 18,
            Fill = new SolidColorBrush(accentColor),
            Opacity = 0,
            IsHitTestVisible = false,
        };
        TabComposerFxOverlay.Children.Add(_tabAddBurstCore);
        TabComposerFxOverlay.Children.Add(_tabAddBurstRing);

        for (var index = 0; index < 8; index++)
        {
            var particle = new Ellipse
            {
                Width = 5,
                Height = 5,
                Fill = new SolidColorBrush(accentColor),
                Opacity = 0,
                IsHitTestVisible = false,
            };
            var item = new TabAddBurstParticle
            {
                Shape = particle,
                Angle = (Math.PI * 2 * index / 8) + (Math.PI / 8),
                Distance = index % 2 == 0 ? 30 : 25,
                Delay = (index % 4) * 0.025,
            };
            _tabAddBurstParticles.Add(item);
            TabComposerFxOverlay.Children.Add(particle);
        }

        StartTabAddSuccessPulse();
        ApplyTabAddSuccessFrame(0);
        _tabAddBurstElapsedSeconds = 0;
        _tabAddBurstLastFrameSeconds = 0;
        _tabAddBurstClock.Restart();
        if (!_tabAddBurstRenderingHooked)
        {
            _tabAddBurstRenderingHooked = true;
            CompositionTarget.Rendering += TabAddBurst_Rendering;
        }
    }

    private void StartTabAddSuccessPulse()
    {
        var visual = ElementCompositionPreview.GetElementVisual(TabAddCard);
        visual.CenterPoint = new Vector3(21f, 21f, 0f);
        visual.StopAnimation("Scale");
        visual.Scale = Vector3.One;

        var ease = visual.Compositor.CreateCubicBezierEasingFunction(
            new Vector2(0.22f, 0.8f),
            new Vector2(0.36f, 1f));
        var pulse = visual.Compositor.CreateVector3KeyFrameAnimation();
        pulse.Duration = TimeSpan.FromMilliseconds(430);
        pulse.InsertKeyFrame(0f, Vector3.One);
        pulse.InsertKeyFrame(0.28f, new Vector3(1.18f, 1.18f, 1f), ease);
        pulse.InsertKeyFrame(1f, Vector3.One, ease);
        visual.StartAnimation("Scale", pulse);
    }

    private void TabAddBurst_Rendering(object? sender, object e)
    {
        var now = _tabAddBurstClock.Elapsed.TotalSeconds;
        var dt = Math.Clamp(now - _tabAddBurstLastFrameSeconds, 0.001, 0.05);
        _tabAddBurstLastFrameSeconds = now;
        _tabAddBurstElapsedSeconds += dt;
        var progress = Math.Clamp(_tabAddBurstElapsedSeconds / _tabAddBurstDurationSeconds, 0, 1);
        ApplyTabAddSuccessFrame(progress);

        if (progress < 1)
        {
            return;
        }

        var completed = _tabAddBurstCompleted;
        CancelTabAddSuccessBurst();
        completed?.Invoke();
    }

    private void ApplyTabAddSuccessFrame(double progress)
    {
        var easeOut = EaseOutCubic(progress);

        if (_tabAddBurstRing is { } ring)
        {
            var size = Lerp(28, 88, easeOut);
            ring.Width = size;
            ring.Height = size;
            ring.StrokeThickness = Lerp(2.4, 0.7, progress);
            ring.Opacity = (1 - progress) * 0.9;
            Canvas.SetLeft(ring, _tabAddBurstCenter.X - (size / 2));
            Canvas.SetTop(ring, _tabAddBurstCenter.Y - (size / 2));
        }

        if (_tabAddBurstCore is { } core)
        {
            var size = Lerp(18, 56, easeOut);
            core.Width = size;
            core.Height = size;
            core.Opacity = Math.Pow(1 - progress, 1.7) * 0.28;
            Canvas.SetLeft(core, _tabAddBurstCenter.X - (size / 2));
            Canvas.SetTop(core, _tabAddBurstCenter.Y - (size / 2));
        }

        foreach (var particle in _tabAddBurstParticles)
        {
            var local = Math.Clamp(
                (progress - particle.Delay) / Math.Max(0.01, 1 - particle.Delay),
                0,
                1);
            if (local <= 0)
            {
                particle.Shape.Opacity = 0;
                continue;
            }

            var travel = EaseOutCubic(local);
            var distance = Lerp(8, particle.Distance, travel);
            var angle = particle.Angle + ((particle.Delay > 0 ? 1 : -1) * local * 0.18);
            var x = _tabAddBurstCenter.X + (Math.Cos(angle) * distance);
            var y = _tabAddBurstCenter.Y + (Math.Sin(angle) * distance);
            var emerge = EaseOutCubic(Math.Clamp(local / 0.22, 0, 1));
            var fade = 1 - EaseInOutCubic(Math.Clamp((local - 0.38) / 0.62, 0, 1));
            var size = Lerp(1.5, 5.8, emerge) * Lerp(1, 0.62, local);
            particle.Shape.Width = size;
            particle.Shape.Height = size;
            particle.Shape.Opacity = fade * EaseOutCubic(Math.Clamp(local / 0.08, 0, 1));
            Canvas.SetLeft(particle.Shape, x - (size / 2));
            Canvas.SetTop(particle.Shape, y - (size / 2));
        }

        var checkOpacity = 1 - EaseInOutCubic(Math.Clamp(progress / 0.32, 0, 1));
        var plusOpacity = EaseOutCubic(Math.Clamp((progress - 0.58) / 0.32, 0, 1));
        TabAddCheckGlyph.Opacity = checkOpacity;
        TabAddPlus.Opacity = plusOpacity;
    }

    private void CancelTabAddSuccessBurst()
    {
        if (_tabAddBurstRenderingHooked)
        {
            _tabAddBurstRenderingHooked = false;
            CompositionTarget.Rendering -= TabAddBurst_Rendering;
        }

        _tabAddBurstClock.Stop();
        TabComposerFxOverlay.Children.Clear();
        _tabAddBurstParticles.Clear();
        _tabAddBurstRing = null;
        _tabAddBurstCore = null;
        _tabAddBurstCompleted = null;

        var visual = ElementCompositionPreview.GetElementVisual(TabAddCard);
        visual.StopAnimation("Scale");
        visual.Scale = Vector3.One;
    }

    private Rect BoundsInRoot(FrameworkElement element)
    {
        var origin = element.TransformToVisual(Root).TransformPoint(new Point(0, 0));
        return new Rect(origin.X, origin.Y, element.ActualWidth, element.ActualHeight);
    }
}
