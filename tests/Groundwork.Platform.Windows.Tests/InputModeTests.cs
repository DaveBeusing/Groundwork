using System.Text;
using Groundwork.Core;

namespace Groundwork.Platform.Windows.Tests;

[TestClass]
public sealed class InputModeTests
{
    private const nint Press = 0x001e0001;
    private const nint Repeat = Press | 1 << 30;

    [TestMethod]
    public void CombinesSurrogatePairsAndDropsHalves()
    {
        var input = Enabled();
        Assert.AreEqual("aé😀b", Type(input, "aé😀b"));
        Assert.AreEqual("x", Type(input, "\ud83dx"));
        Assert.AreEqual("y", Type(input, "\ude00y"));
        Assert.AreEqual("😀", Type(input, "\ud83d\ud83d\ude00"));
    }

    [TestMethod]
    public void ControlCharactersStayKeyEvents() =>
        Assert.AreEqual("a b", Type(Enabled(), "\b\t\ra\u001b\u0001 \u007f\u0085b"));

    [TestMethod]
    public void RepeatedKeysTypeAgainAndCountMergedRepeats()
    {
        var input = Enabled();
        Assert.AreEqual("a", Type(input, "a"));
        Assert.AreEqual("a", Type(input, "a", Repeat));
        Assert.AreEqual("aaa", Type(input, "a", Repeat + 2));
    }

    [TestMethod]
    public void KeyHeldWhileTextInputStartsTypesOnlyAfterTheNextPress()
    {
        var input = new WindowsCharacterInput();
        Assert.AreEqual("", Type(input, "t"));
        input.Enable(true);
        Assert.AreEqual("", Type(input, "tt", Repeat));
        Assert.AreEqual("t", Type(input, "t"));
        Assert.AreEqual("t", Type(input, "t", Repeat));

        input.Reset(); // focus loss
        Assert.AreEqual("", Type(input, "t", Repeat));
        input.Enable(false);
        Assert.AreEqual("", Type(input, "t"));
    }

    [TestMethod]
    public void NumberTypedWithAltCountsAsAPress()
    {
        var release = unchecked((int)0xc0380001); // Windows passes the release of Alt.
        Assert.AreEqual("ä", Type(Enabled(), "ä", release));
        Assert.AreEqual("ä", Type(Enabled(), "ä", unchecked((nint)0xc0380001L)));
    }

    [TestMethod]
    public void FocusLossDropsHalfAPair()
    {
        var input = Enabled();
        Assert.AreEqual("", Type(input, "\ud83d"));
        input.Reset();
        Assert.AreEqual("", Type(input, "\ude00"));
    }

    [TestMethod]
    public void CharactersKeepTheirOrderWithKeys()
    {
        var buffer = new WindowsInputBuffer(8);
        buffer.Change(InputDevice.Keyboard, InputControl.A, true, 1);
        buffer.Type(new Rune('a'), 2, 2);
        buffer.Change(InputDevice.Keyboard, InputControl.Enter, true, 3);

        var snapshot = buffer.Capture();
        CollectionAssert.AreEqual(new[]
        {
            new InputEvent(InputEventKind.Pressed, InputDevice.Keyboard, InputControl.A, 1, 1, default, 0),
            new InputEvent(InputEventKind.CharacterTyped, InputDevice.Keyboard, InputControl.None, 2, 2, default, 0) { Character = new('a') },
            new InputEvent(InputEventKind.CharacterTyped, InputDevice.Keyboard, InputControl.None, 3, 2, default, 0) { Character = new('a') },
            new InputEvent(InputEventKind.Pressed, InputDevice.Keyboard, InputControl.Enter, 4, 3, default, 0)
        }, snapshot.Events.ToArray());
        Assert.IsFalse(snapshot.TransitionLoss);
    }

    [TestMethod]
    public void FullBufferReportsLostCharacters()
    {
        var buffer = new WindowsInputBuffer(2);
        buffer.Type(new Rune('a'), 3, 1);
        var snapshot = buffer.Capture();
        Assert.HasCount(2, snapshot.Events);
        Assert.AreEqual(3UL, snapshot.LastSequence);
        Assert.IsTrue(snapshot.TransitionLoss);
    }

    [TestMethod]
    public void FocusLossRemovesCharactersAndKeepsKeys()
    {
        var buffer = new WindowsInputBuffer(3);
        buffer.Change(InputDevice.Keyboard, InputControl.A, true, 1);
        buffer.Type(new Rune('a'), 2, 1);
        buffer.Motion(new(4, 5));
        buffer.ClearFocus(2);

        var snapshot = buffer.Capture();
        CollectionAssert.AreEqual(new[] { InputEventKind.Pressed, InputEventKind.FocusCleared },
            snapshot.Events.Select(e => e.Kind).ToArray());
        CollectionAssert.AreEqual(new ulong[] { 1, 4 }, snapshot.Events.Select(e => e.Sequence).ToArray());
        Assert.AreEqual(default, snapshot.PointerMotion);
        Assert.IsFalse(snapshot.TransitionLoss);
    }

    [TestMethod]
    public void MotionAddsUpWithoutEventsUntilCapture()
    {
        var buffer = new WindowsInputBuffer(1);
        for (var i = 0; i < 8000; i++)
        {
            buffer.Motion(new(1, -2));
        }

        var snapshot = buffer.Capture();
        Assert.AreEqual(new InputPoint(8000, -16000), snapshot.PointerMotion);
        Assert.IsTrue(snapshot.Events.IsEmpty);
        Assert.IsFalse(snapshot.TransitionLoss);
        Assert.AreEqual(default, buffer.Capture().PointerMotion);

        buffer.Motion(new(int.MaxValue, int.MinValue));
        buffer.Motion(new(1, -1));
        Assert.AreEqual(new InputPoint(int.MaxValue, int.MinValue), buffer.Capture().PointerMotion);
    }

    [TestMethod]
    public void PlacingThePointerIsNoMovement()
    {
        var buffer = new WindowsInputBuffer(1);
        buffer.Place(new InputPoint(7, 8));
        var snapshot = buffer.Capture();
        Assert.AreEqual(new InputPoint(7, 8), snapshot.PointerPosition);
        Assert.IsTrue(snapshot.Events.IsEmpty);
    }

    [TestMethod]
    public void AbsoluteMiceStartWithoutAJump()
    {
        var motion = new WindowsPointerMotion();
        var screen = new InputPoint(1920, 1080);
        Assert.AreEqual(new InputPoint(3, -4), motion.Translate(new() { X = 3, Y = -4 }, screen));
        Assert.AreEqual(default, motion.Translate(At(32768, 32768), screen));
        Assert.AreEqual(new InputPoint(-960, 540), motion.Translate(At(0, 65535), screen));
        motion.Reset();
        Assert.AreEqual(default, motion.Translate(At(65535, 0), screen));
        Assert.AreEqual(new InputPoint(-1920, 1080), motion.Translate(At(0, 65535), screen));

        static Win32.RawMouse At(int x, int y) => new() { Flags = Win32.RawMouseAbsolute, X = x, Y = y };
    }

    [TestMethod]
    [DataRow(CursorMode.Free)]
    [DataRow(CursorMode.Hidden)]
    [DataRow(CursorMode.Captured)]
    public void OnlyAnOpenFocusedWindowHoldsTheCursor(CursorMode mode)
    {
        var open = new HostWindowSnapshot(HostWindowPhase.Open, 400, 300, true, 1);
        Assert.AreEqual(mode, WindowsHostModule.ActiveCursor(mode, open, suspended: false));
        Assert.AreEqual(CursorMode.Free, WindowsHostModule.ActiveCursor(mode, open, suspended: true));
        Assert.AreEqual(CursorMode.Free, WindowsHostModule.ActiveCursor(mode, open with { Focused = false }, false));
        Assert.AreEqual(CursorMode.Free, WindowsHostModule.ActiveCursor(mode, open with { ClientHeight = 0 }, false));
        foreach (var phase in Enum.GetValues<HostWindowPhase>().Where(phase => phase != HostWindowPhase.Open))
        {
            Assert.AreEqual(CursorMode.Free, WindowsHostModule.ActiveCursor(mode, open with { Phase = phase }, false));
        }
    }

    [TestMethod]
    public async Task ModesCanBeRequestedWithoutAWindow()
    {
        await using var fixture = new HostFixture();
        fixture.Host.SetCursorMode(CursorMode.Captured);
        fixture.Host.SetTextInput(true);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => fixture.Host.SetCursorMode(0));
        await fixture.InitializeAsync();
        await fixture.Host.StopAsync(CancellationToken.None);
        fixture.Host.SetCursorMode(CursorMode.Free);
        fixture.Host.SetTextInput(false);
    }

    private static WindowsCharacterInput Enabled()
    {
        var input = new WindowsCharacterInput();
        input.Enable(true);
        return input;
    }

    internal static string Type(WindowsCharacterInput input, string units, nint parameters = Press)
    {
        var typed = new StringBuilder();
        foreach (var unit in units)
        {
            for (var count = input.Translate(unit, parameters, out var character); count > 0; count--)
            {
                typed.Append(character.ToString());
            }
        }

        return typed.ToString();
    }
}
