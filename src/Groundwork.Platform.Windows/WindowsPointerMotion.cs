using Groundwork.Core;

namespace Groundwork.Platform.Windows;

/// <summary>Turns raw mouse reports into relative movement. Only the window thread uses it.</summary>
internal sealed class WindowsPointerMotion
{
    private InputPoint? _last;

    internal void Reset() => _last = null;

    /// <param name="mouse">The raw report.</param>
    /// <param name="screen">The pixels that the range of absolute coordinates covers. Relative reports ignore it.</param>
    internal InputPoint Translate(in Win32.RawMouse mouse, InputPoint screen)
    {
        if ((mouse.Flags & Win32.RawMouseAbsolute) == 0)
        {
            return new(mouse.X, mouse.Y);
        }

        // Remote desktops, virtual machines and tablets report a place. The first one only sets the start.
        var place = new InputPoint((int)((long)mouse.X * screen.X / 65535), (int)((long)mouse.Y * screen.Y / 65535));
        var last = _last ?? place;
        _last = place;
        return new(place.X - last.X, place.Y - last.Y);
    }
}
