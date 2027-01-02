using System.Diagnostics;
using System.Runtime.InteropServices;
using Groundwork.Rendering.UserInterface;

namespace Groundwork.Rendering.D3D12;

/// <summary>Decides when a changed interface needs a frame of its own. Only the render owner uses it.</summary>
internal struct InterfaceSchedule
{
    /// <summary>A host sets the interface close to its next scene. This time lets the scene bring it along, because a frame
    /// of its own would take the place of that scene in the queue of the display.</summary>
    internal static readonly TimeSpan SceneDelay = TimeSpan.FromMilliseconds(16);
    private InterfaceList? _shown;
    private long _changed;
    private bool _waits;
    private bool _unknown;

    /// <summary>Records the interface of a presented frame.</summary>
    internal void Show(InterfaceList? list) => (_shown, _waits, _unknown) = (Visible(list), false, false);

    /// <summary>The window now shows the interface of another renderer, so even no interface is a change.</summary>
    internal void Inherit() => _unknown = true;

    /// <summary>Time until the interface is due, or null while the window already shows it.</summary>
    internal TimeSpan? Remaining(InterfaceList? list, long now)
    {
        if (!_unknown && ReferenceEquals(Visible(list), _shown))
        {
            _waits = false;
            return null;
        }
        // Further changes do not start the time again. A host that changes a counter all the time would never see it.
        if (!_waits)
            (_waits, _changed) = (true, now);
        var remaining = SceneDelay - Stopwatch.GetElapsedTime(_changed, now);
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    /// <summary>True when the interface waited long enough and looks different from the one in the window.</summary>
    internal bool IsDue(InterfaceList? list, long now)
    {
        if (Remaining(list, now) != TimeSpan.Zero)
            return false;
        list = Visible(list);
        if (list is null || _shown is null || !ReferenceEquals(list.Atlas, _shown.Atlas) ||
            !MemoryMarshal.AsBytes(list.Instances).SequenceEqual(MemoryMarshal.AsBytes(_shown.Instances)))
            return true;
        Show(list);
        return false;
    }

    private static InterfaceList? Visible(InterfaceList? list) => list is { Count: > 0 } ? list : null;
}
