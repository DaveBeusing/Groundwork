using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Groundwork.Core;
using Microsoft.Win32.SafeHandles;

namespace Groundwork.Platform.Windows;

public sealed partial class WindowsHostModule
{
    private const int MessageBatchLimit = 64;
    private const nuint ModalStopTimer = 1;
    private const uint ModalStopPollMilliseconds = 25;
    [ThreadStatic] private static WindowsHostModule? s_uiHost;
    private nint _window;
    private bool _minimized;
    private bool _destroyingWindow;
    private int _modalDepth;

    private void RunUiThread(object? state)
    {
        var lease = (IRuntimeWorkLease)state!;
        SafeWaitHandle? wake = null;
        var wakeRetained = false;
        nint instance = 0;
        ushort atom = 0;
        s_uiHost = this;
        try
        {
            if (ObserveStop())
            {
                return;
            }

            wake = _wake.Handle.SafeWaitHandle;
            wake.DangerousAddRef(ref wakeRetained);
            instance = Win32.GetModuleHandle(null);
            if (instance == 0)
            {
                throw Win32.Error(nameof(Win32.GetModuleHandle));
            }

            atom = RegisterWindowClass(instance);
            _window = Win32.CreateWindow(0, atom, _options.Title, Win32.WindowStyle,
                Win32.UseDefault, Win32.UseDefault, _options.WindowWidth, _options.WindowHeight,
                0, 0, instance, 0);
            if (_window == 0)
            {
                throw Win32.Error(nameof(Win32.CreateWindow));
            }

            if (ObserveStop())
            {
                return;
            }

            Win32.ShowWindow(_window, Win32.ShowNormal);
            if (ObserveStop())
            {
                return;
            }

            UpdateSize(_window, _minimized, starting: false);
            OpenInputModes(_window);
            _presentation.Open(_window, Read());
            _ready.TrySetResult();
            Pump(wake.DangerousGetHandle());
        }
        catch (Exception error)
        {
            FailUi(error);
        }
        finally
        {
            _ready.TrySetCanceled();
            DrainPresentationTarget();
            _presentation.Dispose();
            var nativeReleased = ReleaseWindow(atom, instance);
            if (wakeRetained)
            {
                wake!.DangerousRelease();
            }

            s_uiHost = null;
            if (nativeReleased)
            {
                ReleaseOwnership(lease);
            }

            Finish(nativeReleased);
        }
    }

    private static unsafe ushort RegisterWindowClass(nint instance)
    {
        var className = $"Groundwork.Host.{Guid.NewGuid():N}";
        var cursor = Win32.LoadCursor(0, Win32.Arrow);
        if (cursor == 0)
        {
            throw Win32.Error(nameof(Win32.LoadCursor));
        }

        fixed (char* name = className)
        {
            var definition = new Win32.WindowClass
            {
                Style = 8, // CS_DBLCLKS
                Procedure = (nint)(delegate* unmanaged[Stdcall]<nint, uint, nuint, nint, nint>)&WindowProcedure,
                Instance = instance,
                Cursor = cursor,
                Background = 6, // COLOR_WINDOW + 1
                ClassName = (nint)name
            };
            var atom = Win32.RegisterClass(definition);
            return atom == 0 ? throw Win32.Error(nameof(Win32.RegisterClass)) : atom;
        }
    }

    private bool ObserveStop()
    {
        if (!StopRequested && _wake.Handle.WaitOne(TimeSpan.Zero))
        {
            // Composition reserves the UI wake for terminal host stop.
            MarkStop();
        }

        return StopRequested;
    }

    private unsafe void Pump(nint wake)
    {
        while (!StopRequested)
        {
            var result = Win32.MsgWaitForMultipleObjectsEx(
                1, &wake, Win32.Infinite, Win32.AllInput, Win32.InputAvailable);
            if (result == Win32.WaitObject)
            {
                MarkStop();
                return;
            }

            if (result == Win32.WaitFailed)
            {
                throw Win32.Error(nameof(Win32.MsgWaitForMultipleObjectsEx));
            }

            if (result != Win32.WaitObject + 1)
            {
                throw new InvalidOperationException($"Unexpected Win32 wait result {result}.");
            }

            DispatchPendingMessages(draining: false);
        }
    }

    private void DispatchPendingMessages(bool draining)
    {
        for (var i = 0; i < MessageBatchLimit && (draining || !StopRequested); i++)
        {
            if (!Win32.PeekMessage(out var message, 0, 0, 0, Win32.RemoveMessage))
            {
                return;
            }

            if (message.Id == Win32.Quit)
            {
                if (!draining)
                {
                    RequestStop(HostStopReason.WindowClose);
                    return;
                }

                continue;
            }

            Win32.TranslateMessage(message);
            Win32.DispatchMessage(message);
        }
    }

    private unsafe void DrainPresentationTarget()
    {
        _presentation.Revoke(PresentationTargetRevocation.Closing);
        if (_presentation.DrainWake is null)
        {
            return;
        }

        try
        {
            if (_window != 0)
            {
                BeginClosing(_window);
            }
        }
        catch (Exception error)
        {
            RecordFailure(error, FaultClass.UnknownCritical, FaultOrigin.Cleanup);
        }

        // DXGI can wait for messages on this STA. Keep pumping until the renderer
        // releases its attachment, even if the coordinator has entered custody.
        var useMessageWait = true;
        while (_presentation.DrainWake is { } acknowledged)
        {
            if (useMessageWait)
            {
                var handle = acknowledged.SafeWaitHandle.DangerousGetHandle();
                var result = Win32.MsgWaitForMultipleObjectsEx(
                    1, &handle, Win32.Infinite, Win32.AllInput, Win32.InputAvailable);
                if (result != Win32.WaitObject && result != Win32.WaitObject + 1)
                {
                    Exception error = result == Win32.WaitFailed ? Win32.Error(nameof(Win32.MsgWaitForMultipleObjectsEx)) :
                        new InvalidOperationException($"Unexpected Win32 drain wait result {result}.");
                    RecordFailure(error, FaultClass.UnknownCritical, FaultOrigin.Cleanup);
                    useMessageWait = false;
                }
            }
            else
            {
                // A failed native message wait does not authorize destroying the HWND.
                acknowledged.WaitOne((int)ModalStopPollMilliseconds);
            }

            DispatchPendingMessages(draining: true);
        }
    }

    private bool ReleaseWindow(ushort atom, nint instance)
    {
        var released = true;
        if (_window != 0)
        {
            try
            {
                BeginClosing(_window);
            }
            catch (Exception error)
            {
                RecordFailure(error, FaultClass.UnknownCritical, FaultOrigin.Cleanup);
            }

            _destroyingWindow = true;
            if (!Win32.DestroyWindow(_window))
            {
                RecordFailure(Win32.Error(nameof(Win32.DestroyWindow)), FaultClass.IncompleteCleanup, FaultOrigin.Cleanup);
                released = false;
            }
        }

        if (atom != 0 && !Win32.UnregisterClass(atom, instance))
        {
            RecordFailure(Win32.Error(nameof(Win32.UnregisterClass)), FaultClass.IncompleteCleanup, FaultOrigin.Cleanup);
            released = false;
        }

        return released;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static nint WindowProcedure(nint window, uint message, nuint wParam, nint lParam)
    {
        var host = s_uiHost;
        if (host is null)
        {
            return Win32.DefWindowProc(window, message, wParam, lParam);
        }

        try
        {
            return host.HandleMessage(window, message, wParam, lParam);
        }
        catch (Exception error)
        {
            // No managed failure may cross the native callback boundary.
            try
            {
                host.FailUi(error);
            }
            catch (Exception)
            {
                host.MarkStop();
            }

            return 0;
        }
    }

    private nint HandleMessage(nint window, uint message, nuint wParam, nint lParam)
    {
        if (message == Win32.NonClientDestroy)
        {
            CloseInputModes();
            if (_window == window)
            {
                _window = 0;
                if (!_destroyingWindow && _presentation.Revoke(PresentationTargetRevocation.NativeDestroyed))
                {
                    FailUi(new InvalidOperationException("The attached presentation window was destroyed unexpectedly."));
                    BeginClosing(window);
                }
                else if (!StopRequested)
                {
                    RequestStop(HostStopReason.WindowClose);
                    BeginClosing(window);
                }
            }

            return Win32.DefWindowProc(window, message, wParam, lParam);
        }

        if (message == Win32.Close)
        {
            RequestStop(HostStopReason.WindowClose);
            BeginClosing(window);
            if (_modalDepth != 0)
            {
                Win32.DefWindowProc(window, Win32.CancelMode, 0, 0);
            }

            return 0;
        }

        // Native move/size and menu loops dispatch messages while the outer pump is paused.
        switch (message)
        {
            case Win32.EnterMenuLoop:
            case Win32.EnterSizeMove:
                if (_modalDepth++ == 0 && Win32.SetTimer(window, ModalStopTimer, ModalStopPollMilliseconds, 0) == 0)
                {
                    var error = Win32.Error(nameof(Win32.SetTimer));
                    Win32.DefWindowProc(window, Win32.CancelMode, 0, 0);
                    throw error;
                }

                ApplyCursor(window);
                return 0;
            case Win32.ExitMenuLoop:
            case Win32.ExitSizeMove:
                if (_modalDepth > 0 && --_modalDepth == 0)
                {
                    Win32.KillTimer(window, ModalStopTimer);
                    ApplyCursor(window);
                }

                return 0;
            // Releasing F10 or Alt alone would open the window menu, which then takes all keys. Alt+Space passes a character.
            case Win32.SystemCommand when (wParam & 0xfff0) == Win32.KeyMenu && lParam == 0:
                return 0;
            case Win32.Timer when wParam == ModalStopTimer:
                if (_modalDepth != 0 && ObserveStop())
                {
                    Win32.DefWindowProc(window, Win32.CancelMode, 0, 0);
                }

                return 0;
        }

        if (StopRequested)
        {
            return Win32.DefWindowProc(window, message, wParam, lParam);
        }

        var current = Read();
        switch (message)
        {
            case Win32.InputModesChanged:
                ApplyInputModes(window);
                return 0;
            case Win32.Size:
                _minimized = wParam == Win32.SizeMinimized;
                UpdateSize(window, _minimized, current.Phase == HostWindowPhase.Starting);
                ApplyCursor(window);
                break;
            case Win32.Moved:
                ApplyCursor(window);
                break;
            // A press on the frame that also focuses the window must reach the frame before the cursor is held.
            case Win32.MouseActivate when Win32.HitTest(lParam) != Win32.ClientHit:
                _framePressed = true;
                break;
            case Win32.FrameLeftDown:
                return PressFrame(window, message, wParam, lParam);
            case Win32.DpiChanged:
                ApplySuggestedBounds(window, lParam);
                return 0;
            case Win32.FocusGained:
                Publish(current.Phase, current.ClientWidth, current.ClientHeight, true);
                ApplyCursor(window);
                break;
            case Win32.FocusLost:
                ClearFocus(window);
                Publish(current.Phase, current.ClientWidth, current.ClientHeight, false);
                break;
            case Win32.KeyDown or Win32.KeyUp or Win32.SystemKeyDown or Win32.SystemKeyUp when current.Focused:
                Input.Change(InputDevice.Keyboard, WindowsInputTranslation.Key(wParam, lParam),
                    message is Win32.KeyDown or Win32.SystemKeyDown, SampleTimestamp());
                break;
            case Win32.Character when current.Focused:
                if (_characters.Translate(wParam, lParam, out var character) is > 0 and var count)
                {
                    Input.Type(character, count, SampleTimestamp());
                }

                break;
            case Win32.RawInput:
                ReadRawMouse(lParam);
                break;
            case Win32.CursorShape when _cursor != CursorMode.Free && Win32.HitTest(lParam) == Win32.ClientHit:
                Win32.SetCursor(0);
                return 1;
            case Win32.MouseMove:
                _framePressed = false;
                if (_cursor != _wantedCursor)
                {
                    ApplyCursor(window); // Windows refused it before, or a press on the frame has ended.
                }

                if (_cursor == CursorMode.Captured)
                {
                    KeepPinned(window, WindowsInputTranslation.Position(lParam));
                    break;
                }

                Input.Move(WindowsInputTranslation.Position(lParam), SampleTimestamp());
                break;
            case Win32.VerticalWheel or Win32.HorizontalWheel:
                Input.Wheel(message == Win32.VerticalWheel ? InputControl.WheelVertical : InputControl.WheelHorizontal,
                    WindowsInputTranslation.HighSigned(wParam), SampleTimestamp());
                break;
            case Win32.CaptureChanged:
                Input.ClearPointerButtons(Volatile.Read(ref _lastClockTimestamp));
                break;
            default:
                if (HandleMouseButton(window, message, wParam) &&
                    message is Win32.AuxiliaryDown or Win32.AuxiliaryUp or Win32.AuxiliaryDoubleClick)
                {
                    return 1;
                }

                break;
        }

        return Win32.DefWindowProc(window, message, wParam, lParam);
    }

    // Windows returns from this only after the press, a drag or the click on a button of the frame has ended.
    private nint PressFrame(nint window, uint message, nuint wParam, nint lParam)
    {
        _framePressed = true;
        ApplyCursor(window);
        try
        {
            return Win32.DefWindowProc(window, message, wParam, lParam);
        }
        finally
        {
            _framePressed = false;
            ApplyCursor(window);
        }
    }

    private bool HandleMouseButton(nint window, uint message, nuint parameter)
    {
        var control = WindowsInputTranslation.MouseButton(message, parameter);
        if (control == InputControl.None)
        {
            return false;
        }

        var down = message is not (Win32.LeftUp or Win32.RightUp or Win32.MiddleUp or Win32.AuxiliaryUp);
        Input.Change(InputDevice.Mouse, control, down, SampleTimestamp());
        if (down)
        {
            Win32.SetCapture(window);
        }
        else if (!Input.HasPointerButton())
        {
            ReleaseCaptureIfOwned(window);
        }

        return true;
    }

    // Only a process that is per-monitor DPI aware gets this message. The suggested bounds keep the
    // window at its visible size and on the new monitor. Windows then reports the size as usual.
    private static unsafe void ApplySuggestedBounds(nint window, nint suggested)
    {
        var bounds = *(Win32.Rectangle*)suggested;
        if (!Win32.SetWindowPos(window, 0, bounds.Left, bounds.Top, bounds.Right - bounds.Left,
            bounds.Bottom - bounds.Top, Win32.KeepOrderAndActivation))
        {
            throw Win32.Error(nameof(Win32.SetWindowPos));
        }
    }

    private void UpdateSize(nint window, bool minimized, bool starting)
    {
        if (!Win32.GetClientRect(window, out var rectangle))
        {
            throw Win32.Error(nameof(Win32.GetClientRect));
        }

        var phase = starting ? HostWindowPhase.Starting : minimized ? HostWindowPhase.Minimized : HostWindowPhase.Open;
        Publish(phase, minimized ? 0 : rectangle.Right - rectangle.Left,
            minimized ? 0 : rectangle.Bottom - rectangle.Top, Read().Focused);
    }

    private void BeginClosing(nint window)
    {
        var current = Read();
        if (current.Phase is HostWindowPhase.Closing or HostWindowPhase.Closed)
        {
            return;
        }

        CloseInputModes();
        ClearFocus(window);
        Publish(HostWindowPhase.Closing, current.ClientWidth, current.ClientHeight, false);
    }

    private void ClearFocus(nint window)
    {
        _framePressed = false;
        ChangeCursor(window, CursorMode.Free);
        _characters.Reset();
        Input.ClearFocus(Volatile.Read(ref _lastClockTimestamp));
        ReleaseCaptureIfOwned(window);
    }

    private void ReleaseCaptureIfOwned(nint window)
    {
        // A native menu loop owns the capture until it ends and refuses to release it.
        if (_modalDepth == 0 && Win32.GetCapture() == window && !Win32.ReleaseCapture())
        {
            throw Win32.Error(nameof(Win32.ReleaseCapture));
        }
    }

    private void FailUi(Exception error)
    {
        var started = _ready.Task.IsCompletedSuccessfully;
        try
        {
            RequestStop(started ? HostStopReason.RuntimeFault : HostStopReason.StartupFault);
        }
        catch (Exception stopError)
        {
            RecordFailure(stopError, FaultClass.UnknownCritical, FaultOrigin.Cleanup);
        }

        RecordFailure(error, FaultClass.UnknownCritical, FaultOrigin.Primary);
        _ready.TrySetException(error);
    }
}
