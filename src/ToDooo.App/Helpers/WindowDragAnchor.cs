namespace ToDooo.Helpers;

internal sealed class WindowDragAnchor(int windowLeft, int windowTop, int startX, int startY, int startDpi, bool touch)
{
    private readonly int _threshold = touch ? Math.Max(1, (int)Math.Round(3 * startDpi / 96.0)) : 1;
    private int _screenX = startX;
    private int _screenY = startY;

    public bool Moved { get; private set; }

    public bool Update(int screenX, int screenY)
    {
        if (_screenX == screenX && _screenY == screenY)
        {
            return false;
        }

        if (!Moved && Math.Abs(screenX - startX) < _threshold && Math.Abs(screenY - startY) < _threshold)
        {
            return false;
        }

        Moved = true;
        _screenX = screenX;
        _screenY = screenY;
        return true;
    }

    public (int Left, int Top) Position(int dpi)
    {
        var ratio = dpi / (double)startDpi;
        return (_screenX - (int)Math.Round((startX - windowLeft) * ratio),
            _screenY - (int)Math.Round((startY - windowTop) * ratio));
    }
}
