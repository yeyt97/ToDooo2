using Microsoft.UI.Content;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using ToDooo.Interop;
using Windows.Graphics;

namespace ToDooo.Helpers;

internal sealed class WindowDragHelper
{
    private WindowDragAnchor? _anchor;
    private uint _pointerId;
    private IntPtr _hwnd;
    private bool _snapToScreen;

    public bool IsActive => _anchor is not null;

    public static bool IsPrimaryPointerPressed(UIElement relativeTo, PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(relativeTo);
        return point.PointerDeviceType == PointerDeviceType.Mouse
            ? point.Properties.IsLeftButtonPressed
            : point.IsInContact && point.Properties.IsPrimary;
    }

    public static bool TryGetScreenPoint(IntPtr hwnd, UIElement root, PointerRoutedEventArgs args,
        out NativeMethods.POINT screen)
    {
        if (args.Pointer.PointerDeviceType == PointerDeviceType.Mouse)
        {
            return NativeMethods.GetCursorPos(out screen);
        }

        return TryGetNativePoint(args.Pointer.PointerId, out screen) ||
            TryGetLocalPoint(hwnd, root, args, out screen);
    }

    private static bool TryGetNativePoint(uint pointerId, out NativeMethods.POINT screen)
    {
        if (NativeMethods.GetPointerInfo(pointerId, out var info) && info.PointerId == pointerId)
        {
            screen = info.PixelLocation;
            return true;
        }

        screen = default;
        return false;
    }

    private static bool TryGetLocalPoint(IntPtr hwnd, UIElement root, PointerRoutedEventArgs args,
        out NativeMethods.POINT screen)
    {
        var local = args.GetCurrentPoint(root).Position;
        try
        {
            var converter = ContentCoordinateConverter.CreateForWindowId(
                Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd));
            var point = converter.ConvertLocalToScreen(local);
            screen = new NativeMethods.POINT { X = point.X, Y = point.Y };
            return true;
        }
        catch
        {
            screen = default;
            return false;
        }
    }

    public bool TryBegin(IntPtr hwnd, UIElement root, UIElement capture, PointerRoutedEventArgs args,
        bool snapToScreen = false)
    {
        if (IsActive || !IsPrimaryPointerPressed(root, args) || !NativeMethods.GetWindowRect(hwnd, out var rect))
        {
            return false;
        }

        var pointer = args.Pointer;
        var mouse = pointer.PointerDeviceType == PointerDeviceType.Mouse;
        NativeMethods.POINT start = default;
        if (!TryGetScreenPoint(hwnd, root, args, out start))
        {
            return false;
        }

        var dpi = (int)NativeMethods.GetDpiForWindow(hwnd);
        if (dpi <= 0 || !capture.CapturePointer(pointer))
        {
            return false;
        }

        _hwnd = hwnd;
        _pointerId = pointer.PointerId;
        _snapToScreen = snapToScreen;
        _anchor = new WindowDragAnchor(rect.Left, rect.Top, start.X, start.Y, dpi,
            pointer.PointerDeviceType == PointerDeviceType.Touch);
        args.Handled = true;
        return true;
    }

    public void Move(UIElement root, PointerRoutedEventArgs args)
    {
        if (_anchor is not { } anchor || args.Pointer.PointerId != _pointerId)
        {
            return;
        }

        args.Handled = true;
        NativeMethods.POINT screen;
        var valid = TryGetScreenPoint(_hwnd, root, args, out screen);
        if (!valid || !anchor.Update(screen.X, screen.Y))
        {
            return;
        }

        ApplyPosition(anchor);
    }

    public bool End(UIElement capture, UIElement root, PointerRoutedEventArgs args, bool canceled = false)
    {
        if (_anchor is not { } anchor || args.Pointer.PointerId != _pointerId)
        {
            return false;
        }

        if (!canceled && TryGetScreenPoint(_hwnd, root, args, out var last))
        {
            if (anchor.Update(last.X, last.Y))
            {
                ApplyPosition(anchor);
            }
        }

        _anchor = null;
        if (!canceled)
        {
            capture.ReleasePointerCapture(args.Pointer);
            args.Handled = true;
        }
        return anchor.Moved;
    }

    public (int Left, int Top) PositionAtDpi(int dpi) => _anchor!.Position(dpi);

    private void ApplyPosition(WindowDragAnchor anchor)
    {
        var dpi = (int)NativeMethods.GetDpiForWindow(_hwnd);
        if (dpi <= 0 || !NativeMethods.GetWindowRect(_hwnd, out var current))
        {
            return;
        }

        var (left, top) = anchor.Position(dpi);
        if (_snapToScreen)
        {
            (left, top) = WindowSnap.SnapDragged(_hwnd, left, top, current.Right - current.Left,
                current.Bottom - current.Top, IntPtr.Zero, allowOffscreen: true);
        }

        if (left != current.Left || top != current.Top)
        {
            NativeMethods.SetWindowPos(_hwnd, IntPtr.Zero, left, top, 0, 0,
                NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSIZE |
                NativeMethods.SWP_NOSENDCHANGING);
        }
    }
}
