using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Windows.Foundation;
using Windows.Graphics;

namespace ToDooo.Helpers;

internal static class WindowCaptionRegion
{
    public static void Register(AppWindow window, FrameworkElement root, FrameworkElement dragRegion, double topInset = 0)
    {
        var input = InputNonClientPointerSource.GetForWindowId(window.Id);
        RectInt32? lastBounds = null;
        dragRegion.LayoutUpdated += (_, _) =>
        {
            if (dragRegion.XamlRoot is not { } xamlRoot)
            {
                return;
            }

            var bounds = dragRegion.TransformToVisual(root).TransformBounds(
                new Rect(0, 0, dragRegion.ActualWidth, dragRegion.ActualHeight));
            var scale = xamlRoot.RasterizationScale;
            var left = (int)Math.Round(bounds.Left * scale);
            var top = (int)Math.Round(Math.Max(bounds.Top, topInset) * scale);
            var right = (int)Math.Round(bounds.Right * scale);
            var bottom = (int)Math.Round(bounds.Bottom * scale);
            var caption = new RectInt32(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
            if (lastBounds is { } previous && caption.Equals(previous))
            {
                return;
            }

            input.SetRegionRects(NonClientRegionKind.Caption,
                caption.Width > 0 && caption.Height > 0 ? [caption] : []);
            lastBounds = caption;
        };
    }
}
