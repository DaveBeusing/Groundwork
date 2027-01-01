using System.Text;

namespace Groundwork.Platform.Windows;

/// <summary>Turns the UTF-16 units of WM_CHAR into complete characters. Only the window thread uses it.</summary>
internal sealed class WindowsCharacterInput
{
    private char _high;
    private bool _pressed;

    internal bool Enabled { get; private set; }

    internal void Enable(bool enabled)
    {
        if (Enabled != enabled)
        {
            Enabled = enabled;
            Reset();
        }
    }

    /// <summary>Drops half a pair. A key that is still held then types nothing until the next press.</summary>
    internal void Reset() => (_high, _pressed) = ('\0', false);

    /// <summary>Returns how often the character was typed, or zero if the unit completes none.</summary>
    internal int Translate(nuint unit, nint parameters, out Rune character)
    {
        character = default;
        // Bit 30 alone marks a repeat. With bit 31 it is a release, as when Alt ends a number typed on the numpad.
        _pressed |= ((parameters >> 30) & 3) != 1;
        var value = (char)unit;
        var high = _high;
        _high = '\0';
        if (!Enabled || !_pressed)
        {
            return 0;
        }

        if (char.IsHighSurrogate(value))
        {
            _high = value;
            return 0;
        }

        // Enter, Backspace, Escape and Ctrl with a letter arrive here as well. They stay key events.
        if (char.IsControl(value))
        {
            return 0;
        }

        var complete = high != '\0' && char.IsLowSurrogate(value)
            ? Rune.TryCreate(high, value, out character)
            : Rune.TryCreate(value, out character);
        return complete ? Math.Max(1, (int)(parameters & 0xffff)) : 0;
    }
}
