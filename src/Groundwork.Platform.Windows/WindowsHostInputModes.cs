using Groundwork.Core;

namespace Groundwork.Platform.Windows;

public sealed partial class WindowsHostModule
{
    // In a process that is not DPI aware, a place can come back off by a pixel.
    private const int PinTolerance = 2;
    private readonly Lock _modes = new();
    private readonly WindowsCharacterInput _characters = new();
    private readonly WindowsPointerMotion _motion = new();
    private CursorMode _requestedCursor = CursorMode.Free;
    private bool _requestedText;
    private bool _modesPosted;
    private nint _modeWindow;

    // The window thread owns everything below.
    private CursorMode _wantedCursor = CursorMode.Free;
    private volatile CursorMode _cursor = CursorMode.Free;
    private Win32.Point _pin;
    private bool _framePressed;

    /// <summary>What the window thread holds right now. For tests, because a reader can only see a past state.</summary>
    internal CursorMode HeldCursor => _cursor;

    public void SetCursorMode(CursorMode mode)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode));
        }

        lock (_modes)
        {
            if (_requestedCursor != mode)
            {
                PostInputModes();
                _requestedCursor = mode;
            }
        }
    }

    public void SetTextInput(bool enabled)
    {
        lock (_modes)
        {
            if (_requestedText != enabled)
            {
                PostInputModes();
                _requestedText = enabled;
            }
        }
    }

    /// <summary>The mode that applies now. Everything but an open, focused window without a native drag or menu is free.</summary>
    internal static CursorMode ActiveCursor(CursorMode wanted, in HostWindowSnapshot state, bool suspended) =>
        suspended || state is not { Phase: HostWindowPhase.Open, Focused: true, ClientWidth: > 0, ClientHeight: > 0 }
            ? CursorMode.Free
            : wanted;

    // The caller holds the lock, so the window thread reads the modes only after the caller has stored them.
    private void PostInputModes()
    {
        if (_modeWindow == 0 || _modesPosted)
        {
            return;
        }

        if (!Win32.PostMessage(_modeWindow, Win32.InputModesChanged, 0, 0))
        {
            throw Win32.Error(nameof(Win32.PostMessage));
        }

        _modesPosted = true;
    }

    private void OpenInputModes(nint window)
    {
        lock (_modes)
        {
            _modeWindow = window;
        }

        ApplyInputModes(window);
    }

    private void CloseInputModes()
    {
        lock (_modes)
        {
            _modeWindow = 0;
        }
    }

    private void ApplyInputModes(nint window)
    {
        bool text;
        lock (_modes)
        {
            _modesPosted = false;
            (_wantedCursor, text) = (_requestedCursor, _requestedText);
        }

        _characters.Enable(text);
        ApplyCursor(window);
    }

    private void ApplyCursor(nint window) =>
        ChangeCursor(window, ActiveCursor(_wantedCursor, Read(), StopRequested || _modalDepth != 0 || _framePressed));

    private void ChangeCursor(nint window, CursorMode mode)
    {
        var previous = _cursor;
        if (mode == CursorMode.Captured && !TryPin(window))
        {
            mode = CursorMode.Free;
        }

        if (mode == previous)
        {
            return;
        }

        _cursor = mode;
        if (previous == CursorMode.Captured)
        {
            Unpin(window);
        }

        RefreshCursor(window);
    }

    // The cursor stays where it is, so neither entering nor leaving the mode moves it. Only a cursor
    // outside the client area has to move, because a click there would leave the window.
    private bool TryPin(nint window)
    {
        if (!Win32.GetCursorPos(out var cursor) || !TryReadClientArea(window, out var area))
        {
            return false;
        }

        var start = _cursor == CursorMode.Captured ? _pin : cursor;
        _pin = new Win32.Point
        {
            X = Math.Clamp(start.X, area.Left, area.Right - 1),
            Y = Math.Clamp(start.Y, area.Top, area.Bottom - 1)
        };
        if (_cursor != CursorMode.Captured)
        {
            _motion.Reset();
            if (!Win32.ListenToRawMouse(window, listen: true))
            {
                throw Win32.Error(nameof(Win32.RegisterRawInputDevices));
            }

            Input.Place(null);
        }

        // Windows refuses both on the secure desktop. The next mouse move then tries again.
        Win32.ClipCursor(new Win32.Rectangle { Left = _pin.X, Top = _pin.Y, Right = _pin.X + 1, Bottom = _pin.Y + 1 });
        if (cursor.X != _pin.X || cursor.Y != _pin.Y)
        {
            Win32.SetCursorPos(_pin.X, _pin.Y);
        }

        return true;
    }

    private void Unpin(nint window)
    {
        Win32.FreeCursor();
        Win32.ListenToRawMouse(window, listen: false);
        if (TryReadClientArea(window, out var area))
        {
            // Windows reports the place only with the next move, but a menu needs it at once.
            Input.Place(new InputPoint(_pin.X - area.Left, _pin.Y - area.Top));
        }
    }

    // Windows drops the clip on its own, for example when another program sets one.
    private void KeepPinned(nint window, InputPoint position)
    {
        if (TryReadClientArea(window, out var area) &&
            (Math.Abs(area.Left + position.X - _pin.X) > PinTolerance ||
             Math.Abs(area.Top + position.Y - _pin.Y) > PinTolerance))
        {
            ApplyCursor(window);
        }
    }

    private void ReadRawMouse(nint parameter)
    {
        if (_cursor != CursorMode.Captured || !Win32.TryReadRawMouse(parameter, out var mouse))
        {
            return;
        }

        var desktop = (mouse.Flags & Win32.RawMouseVirtualDesktop) != 0;
        Input.Motion(_motion.Translate(mouse, (mouse.Flags & Win32.RawMouseAbsolute) == 0 ? default : new InputPoint(
            Win32.GetSystemMetrics(desktop ? Win32.VirtualScreenWidth : Win32.ScreenWidth),
            Win32.GetSystemMetrics(desktop ? Win32.VirtualScreenHeight : Win32.ScreenHeight))));
    }

    // Without this the old shape stays until the mouse moves.
    private void RefreshCursor(nint window)
    {
        var over = Win32.GetCursorPos(out var cursor) && Win32.WindowFromPoint(cursor) == window &&
            TryReadClientArea(window, out var area) &&
            cursor.X >= area.Left && cursor.X < area.Right && cursor.Y >= area.Top && cursor.Y < area.Bottom;
        if (_cursor != CursorMode.Free)
        {
            if (over)
            {
                Win32.SetCursor(0);
            }
        }
        else if (over)
        {
            // The host may have replaced the cursor of the window class.
            Win32.DefWindowProc(window, Win32.CursorShape, (nuint)window, (nint)(Win32.MouseMove << 16 | Win32.ClientHit));
        }
        else
        {
            Win32.SetCursor(Win32.LoadCursor(0, Win32.Arrow)); // The window is gone from under a hidden cursor.
        }
    }

    private static bool TryReadClientArea(nint window, out Win32.Rectangle area)
    {
        Win32.Point origin = default;
        if (!Win32.GetClientRect(window, out area) || area.Right <= 0 || area.Bottom <= 0 ||
            !Win32.ClientToScreen(window, ref origin))
        {
            return false;
        }

        area = new Win32.Rectangle
        {
            Left = origin.X,
            Top = origin.Y,
            Right = origin.X + area.Right,
            Bottom = origin.Y + area.Bottom
        };
        return true;
    }
}
