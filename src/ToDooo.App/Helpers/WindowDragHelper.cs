using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using ToDooo.Interop;
using Windows.Foundation;

namespace ToDooo.Helpers;

/// <summary>
/// 统一鼠标与触屏/触控笔的标题栏拖拽，不修改任何窗口样式。
/// - 鼠标：继续走原有 GetCursorPos 绝对坐标逻辑；
/// - 触屏/笔：用屏幕绝对坐标锚定，每帧只提交一次 SetWindowPos，
///   避免窗口移动改变局部坐标基准后产生回弹和抽搐。
/// </summary>
internal static class WindowDragHelper
{
    private static readonly Dictionary<IntPtr, TouchDragState> TouchStates = new();

    private sealed class TouchDragState
    {
        public uint PointerId;
        public NativeMethods.POINT StartScreen;
        public NativeMethods.POINT LatestScreen;
        public NativeMethods.RECT StartWindowRect;
        public bool HasPendingMove;
        public bool FallbackQueued;
        public Action<int, int>? MoveCallback;
        public EventHandler<object>? RenderingHandler;
        public UIElement? CaptureElement;
    }

    public static bool IsPrimaryPointerPressed(UIElement relativeTo, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(relativeTo);
        return point.PointerDeviceType == PointerDeviceType.Mouse
            ? point.Properties.IsLeftButtonPressed
            : point.IsInContact;
    }

    public static bool TryBeginTouchDrag(IntPtr hwnd, UIElement root, UIElement captureElement, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(root);
        if (point.PointerDeviceType == PointerDeviceType.Mouse || !point.IsInContact ||
            hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out var windowRect) ||
            !TryGetPointerScreenPoint(hwnd, point.Position, out var startScreen))
        {
            return false;
        }

        CancelTouchDrag(hwnd);
        var state = new TouchDragState
        {
            PointerId = e.Pointer.PointerId,
            StartScreen = startScreen,
            LatestScreen = startScreen,
            StartWindowRect = windowRect,
            CaptureElement = captureElement,
        };
        TouchStates[hwnd] = state;
        captureElement.CapturePointer(e.Pointer);
        e.Handled = true;
        return true;
    }

    public static bool TryMoveTouchDrag(IntPtr hwnd, UIElement root, PointerRoutedEventArgs e, Action<int, int>? customMove = null)
    {
        if (!TouchStates.TryGetValue(hwnd, out var state) || e.Pointer.PointerId != state.PointerId)
        {
            return false;
        }

        e.Handled = true;

        var point = e.GetCurrentPoint(root).Position;
        if (!TryGetPointerScreenPoint(hwnd, point, out var screen))
        {
            return true;
        }

        state.LatestScreen = screen;
        state.HasPendingMove = true;
        if (customMove is not null)
        {
            state.MoveCallback = customMove;
        }

        if (state.RenderingHandler is null)
        {
            state.RenderingHandler = (_, _) => ApplyPendingTouchMove(hwnd, state);
            CompositionTarget.Rendering += state.RenderingHandler;
        }

        if (!state.FallbackQueued)
        {
            state.FallbackQueued = true;
            root.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                state.FallbackQueued = false;
                ApplyPendingTouchMove(hwnd, state);
            });
        }

        return true;
    }

    public static bool TryEndTouchDrag(IntPtr hwnd, PointerRoutedEventArgs e)
    {
        if (!TouchStates.TryGetValue(hwnd, out var state) || e.Pointer.PointerId != state.PointerId)
        {
            return false;
        }

        ApplyPendingTouchMove(hwnd, state);
        TouchStates.Remove(hwnd);
        StopRendering(state);
        state.CaptureElement?.ReleasePointerCapture(e.Pointer);
        e.Handled = true;
        return true;
    }

    public static void CancelTouchDrag(IntPtr hwnd)
    {
        if (TouchStates.Remove(hwnd, out var state))
        {
            StopRendering(state);
        }
    }

    public static bool IsTouchDragActive(IntPtr hwnd) => TouchStates.ContainsKey(hwnd);

    public static bool TryGetScreenPoint(IntPtr hwnd, UIElement root, PointerRoutedEventArgs e, out NativeMethods.POINT screenPoint) =>
        NativeMethods.GetCursorPos(out screenPoint);

    private static void ApplyPendingTouchMove(IntPtr hwnd, TouchDragState state)
    {
        if (!state.HasPendingMove)
        {
            return;
        }

        state.HasPendingMove = false;
        if (!TouchStates.TryGetValue(hwnd, out var current) || !ReferenceEquals(current, state))
        {
            return;
        }

        var x = state.StartWindowRect.Left + state.LatestScreen.X - state.StartScreen.X;
        var y = state.StartWindowRect.Top + state.LatestScreen.Y - state.StartScreen.Y;
        if (state.MoveCallback is not null)
        {
            state.MoveCallback(x, y);
            return;
        }

        NativeMethods.SetWindowPos(
            hwnd, IntPtr.Zero,
            x, y, 0, 0,
            NativeMethods.SWP_NOZORDER | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_NOSIZE);
    }

    private static void StopRendering(TouchDragState state)
    {
        if (state.RenderingHandler is not null)
        {
            CompositionTarget.Rendering -= state.RenderingHandler;
            state.RenderingHandler = null;
        }
    }

    private static bool TryGetPointerScreenPoint(IntPtr hwnd, Point local, out NativeMethods.POINT screenPoint)
    {
        screenPoint = default;
        if (!NativeMethods.ClientToScreen(hwnd, out var clientOrigin))
        {
            return false;
        }

        var scale = Math.Max(1.0, NativeMethods.GetDpiForWindow(hwnd) / 96.0);
        screenPoint = new NativeMethods.POINT
        {
            X = clientOrigin.X + (int)Math.Round(local.X * scale),
            Y = clientOrigin.Y + (int)Math.Round(local.Y * scale),
        };
        return true;
    }
}
