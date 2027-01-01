using Groundwork.Rendering.UserInterface;

namespace Groundwork.Rendering.D3D12;

public sealed partial class D3D12Renderer
{
    private InterfaceList? _userInterface;
    private bool _userInterfaceUnavailable;

    /// <summary>True when the device could not create the resources of the interface. The scene goes on without it, so the
    /// host should offer another way to read and leave the game.</summary>
    public bool UserInterfaceUnavailable => Volatile.Read(ref _userInterfaceUnavailable);

    /// <summary>Draws this interface over every frame from now on, at the size of the window. Null removes it.</summary>
    /// <remarks>Any thread can call this at any time. The latest list wins. It belongs to no frame sequence and presents
    /// nothing by itself: it appears with the next scene, mask or redraw. A new renderer starts without an interface.</remarks>
    public void SetUserInterface(InterfaceList? list) => Volatile.Write(ref _userInterface, list);
}
