using System.Runtime.InteropServices;
using Groundwork.Core;

namespace Groundwork.Platform.Windows.Tests;

public sealed partial class WindowsDesktopSmokeTests
{
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(1f)]
    [DataRow(1.5f)]
    public async Task SwitchingBetweenLookingAndMenusMovesNothing(float scale)
    {
        RequireInteractiveDesktop();
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = watchdog.Token;
        await using var fixture = new HostFixture();
        await fixture.InitializeAsync(token);
        await fixture.Host.StartAsync(token);
        var window = await OpenInForeground(fixture, token);
        var free = ReadClip();
        if (scale != 1)
        {
            var bounds = ReadBounds(window);
            SendDpiChanged(window, new Win32.Rectangle
            {
                Left = bounds.Left,
                Top = bounds.Top,
                Right = bounds.Left + (int)((bounds.Right - bounds.Left) * scale),
                Bottom = bounds.Top + (int)((bounds.Bottom - bounds.Top) * scale)
            });
        }

        var start = PlaceCursor(window, 120, 90);
        await AwaitCondition(() => fixture.Host.Capture().PointerPosition == new InputPoint(120, 90), token);

        for (var i = 0; i < 3; i++)
        {
            fixture.Host.SetCursorMode(CursorMode.Captured);
            await AwaitCondition(() => IsPinned(ReadClip(), start), token);
            Assert.AreEqual(start, ReadCursor());
            var entered = fixture.Host.Capture();
            Assert.AreEqual(default, entered.PointerMotion);
            Assert.IsNull(entered.PointerPosition);

            MoveMouse(30, -12);
            InputPoint motion = default;
            await AwaitCondition(() =>
            {
                var input = fixture.Host.Capture();
                Assert.IsFalse(input.Events.Any(e => e.Kind == InputEventKind.PointerMoved));
                motion = new(motion.X + input.PointerMotion.X, motion.Y + input.PointerMotion.Y);
                return motion is { X: >= 30, Y: <= -12 }; // Exact on Windows. Wine adds its pointer acceleration.
            }, token);
            Assert.AreEqual(start, ReadCursor());

            fixture.Host.SetCursorMode(CursorMode.Free);
            await AwaitCondition(() => ReadClip() == free, token);
            Assert.AreEqual(start, ReadCursor());
            var left = fixture.Host.Capture();
            Assert.AreEqual(default, left.PointerMotion);
            Assert.AreEqual(new InputPoint(120, 90), left.PointerPosition);
        }

        await fixture.Host.StopAsync(token);
        Assert.IsNull(fixture.Host.Failure);
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(CursorMode.Hidden)]
    [DataRow(CursorMode.Captured)]
    public async Task FocusLossMinimizeAndCloseReleaseTheCursor(CursorMode mode)
    {
        RequireInteractiveDesktop();
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = watchdog.Token;
        await using var fixture = new HostFixture();
        fixture.Host.SetCursorMode(mode); // before the window exists
        await fixture.InitializeAsync(token);
        var free = ReadClip();
        await fixture.Host.StartAsync(token);
        var window = await OpenInForeground(fixture, token);
        PlaceCursor(window, 120, 90);
        await AwaitCondition(Held, token);

        await Task.Run(() => Focus(window, 0), token).WaitAsync(token);
        await AwaitCondition(() => Released() && CursorIsVisible(), token);
        await Task.Run(() => Focus(window, window), token).WaitAsync(token);
        await AwaitCondition(Held, token);

        Assert.IsTrue(ShowWindowAsync(window, 6)); // SW_MINIMIZE
        await AwaitCondition(Released, token);
        Assert.IsTrue(ShowWindowAsync(window, 9)); // SW_RESTORE
        await OpenInForeground(fixture, token);
        PlaceCursor(window, 120, 90);
        await AwaitCondition(Held, token);

        Assert.IsTrue(PostMessage(window, Win32.Close, 0, 0));
        await fixture.Host.StopAsync(token);
        Assert.IsTrue(Released());
        Assert.IsNull(fixture.Host.Failure);

        bool Held() => !CursorIsVisible() && (mode == CursorMode.Hidden ? ReadClip() == free : ReadClip() != free);

        bool Released() => ReadClip() == free && fixture.Host.HeldCursor == CursorMode.Free;
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public async Task HostThatAsksForNothingKeepsCursorAndEvents()
    {
        RequireInteractiveDesktop();
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = watchdog.Token;
        await using var fixture = new HostFixture();
        await fixture.InitializeAsync(token);
        var free = ReadClip();
        await fixture.Host.StartAsync(token);
        var window = await OpenInForeground(fixture, token);
        PlaceCursor(window, 120, 90);
        fixture.Host.Capture();
        PressKey(window, 0x41, 0x1e);
        PressKey(window, 0x42, 0x30);
        var kinds = new List<InputEventKind>();
        await AwaitCondition(() =>
        {
            kinds.AddRange(fixture.Host.Capture().Events.Select(e => e.Kind));
            return kinds.Count(kind => kind == InputEventKind.Released) == 2;
        }, token);
        Assert.DoesNotContain(InputEventKind.CharacterTyped, kinds);
        Assert.IsTrue(CursorIsVisible());
        Assert.AreEqual(free, ReadClip());
        await fixture.Host.StopAsync(token);
        Assert.IsNull(fixture.Host.Failure);
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow("00000409", "yz;")]
    [DataRow("00000407", "zyö")]
    public async Task TypesWithTheLayoutOfTheWindow(string layoutName, string expected)
    {
        RequireInteractiveDesktop();
        using var watchdog = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = watchdog.Token;
        await using var fixture = new HostFixture();
        fixture.Host.SetTextInput(true);
        await fixture.InitializeAsync(token);
        await fixture.Host.StartAsync(token);
        var window = await OpenInForeground(fixture, token);
        using var layout = new KeyboardLayoutTests.Layout(layoutName);
        SendMessage(window, 0x0050, 0, layout.Handle); // WM_INPUTLANGCHANGEREQUEST
        fixture.Host.Capture();

        var events = new List<InputEvent>();
        foreach (var scan in new[] { 0x15, 0x2c, 0x27 })
        {
            // Windows queues the character behind messages that are already posted, so the release has to wait for it.
            Assert.IsTrue(PostMessage(window, Win32.KeyDown, layout.VirtualKey(scan), scan << 16 | 1));
            await AwaitEvent(InputEventKind.CharacterTyped);
            Assert.IsTrue(PostMessage(window, Win32.KeyUp, layout.VirtualKey(scan), unchecked((int)0xc0000001) | scan << 16));
            await AwaitEvent(InputEventKind.Released);
        }

        Assert.AreEqual(expected, string.Concat(events.Where(e => e.Kind == InputEventKind.CharacterTyped).Select(e => e.Character)));
        CollectionAssert.AreEqual(
            new[] { InputEventKind.Pressed, InputEventKind.CharacterTyped, InputEventKind.Released },
            events.Take(3).Select(e => e.Kind).ToArray());
        await fixture.Host.StopAsync(token);
        Assert.IsNull(fixture.Host.Failure);

        Task AwaitEvent(InputEventKind kind) => AwaitCondition(() =>
        {
            var next = fixture.Host.Capture().Events.Where(e => e.Device == InputDevice.Keyboard).ToArray();
            events.AddRange(next);
            return next.Any(e => e.Kind == kind);
        }, token);
    }

    private static async Task<nint> OpenInForeground(HostFixture fixture, CancellationToken token)
    {
        var window = FindWindow(null, fixture.Options.Title);
        Assert.AreNotEqual(nint.Zero, window);
        await AwaitSnapshot(fixture.Host, state => state.Phase == HostWindowPhase.Open, token);
        for (var i = 0; i < 100 && GetForegroundWindow() != window; i++)
        {
            SetForegroundWindow(window);
            await Task.Delay(10, token);
        }

        if (GetForegroundWindow() != window)
        {
            Assert.Inconclusive("Windows did not bring the test window to the front.");
        }

        await AwaitSnapshot(fixture.Host, state => state.Focused, token);
        return window;
    }

    private static void PressKey(nint window, uint key, int scan)
    {
        Assert.IsTrue(PostMessage(window, Win32.KeyDown, key, scan << 16 | 1));
        Assert.IsTrue(PostMessage(window, Win32.KeyUp, key, unchecked((int)0xc0000001) | scan << 16));
    }

    private static (int X, int Y) PlaceCursor(nint window, int x, int y)
    {
        var point = new Win32.Point { X = x, Y = y };
        Assert.IsTrue(Win32.ClientToScreen(window, ref point));
        Assert.IsTrue(Win32.SetCursorPos(point.X, point.Y));
        return (point.X, point.Y);
    }

    private static (int X, int Y) ReadCursor()
    {
        Assert.IsTrue(Win32.GetCursorPos(out var point));
        return (point.X, point.Y);
    }

    private static unsafe (int Left, int Top, int Right, int Bottom) ReadClip()
    {
        Win32.Rectangle clip;
        Assert.IsTrue(GetClipCursor(&clip));
        return (clip.Left, clip.Top, clip.Right, clip.Bottom);
    }

    private static bool IsPinned((int Left, int Top, int Right, int Bottom) clip, (int X, int Y) place) =>
        clip == (place.X, place.Y, place.X + 1, place.Y + 1);

    private static void MoveMouse(int x, int y) => SendMouseEvent(1, x, y, 0, 0); // MOUSEEVENTF_MOVE

    private static unsafe bool CursorIsVisible()
    {
        var info = new CursorInfo { Size = (uint)sizeof(CursorInfo) };
        Assert.IsTrue(GetCursorInfo(&info));
        return info.Flags == 1 && info.Cursor != 0; // CURSOR_SHOWING
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct CursorInfo
    {
        internal uint Size;
        internal uint Flags;
        internal nint Cursor;
        internal Win32.Point Position;
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint window);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetClipCursor(Win32.Rectangle* area);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool GetCursorInfo(CursorInfo* info);

    [LibraryImport("user32.dll", EntryPoint = "mouse_event")]
    private static partial void SendMouseEvent(uint flags, int x, int y, uint data, nint extra);
}
