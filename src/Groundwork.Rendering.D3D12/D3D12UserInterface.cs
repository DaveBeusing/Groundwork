using Groundwork.Platform.Windows;
using Groundwork.Rendering.UserInterface;

namespace Groundwork.Rendering.D3D12;

public sealed partial class D3D12Renderer
{
    private InterfaceList? _userInterface;
    private bool _userInterfaceSet;
    private bool _userInterfaceUnavailable;

    /// <summary>True when the device could not create the resources of the interface. The scene goes on without it, so the
    /// host should offer another way to read and leave the game.</summary>
    public bool UserInterfaceUnavailable => Volatile.Read(ref _userInterfaceUnavailable);

    /// <summary>Draws this interface over every frame from now on, at the size of the window. Null removes it.</summary>
    /// <remarks>Any thread can call this at any time. The latest list wins. It belongs to no frame sequence. Set it right
    /// before the scene it belongs to, and that scene shows it. While no scene arrives and
    /// <see cref="D3D12DiagnosticsOptions.SceneColorOutput"/> is on, the renderer draws it over the last image by itself.
    /// A new renderer starts without an interface.</remarks>
    public void SetUserInterface(InterfaceList? list)
    {
        Volatile.Write(ref _userInterface, list);
        Volatile.Write(ref _userInterfaceSet, true); // After the list, so the owner never sees it alone.
        // No work for a scene. Wake counts that.
        lock (_lifecycle)
            _wake?.Set();
    }

    /// <summary>Draws the interface over the last presented scene image. No scene, sequence or confirmation is involved.</summary>
    private GpuFrameSubmitResult TrySubmitInterface(GpuDevice gpu, WindowsPresentationTargetLease target, WindowsSwapChain chain,
        RendererWatchdog watchdog, InterfaceList? list)
    {
        using var operation = TryBegin(target);
        if (operation is null || !Matches(operation.Snapshot, chain) || !watchdog.TryAdvance(RendererStage.Submit))
            return GpuFrameSubmitResult.Busy;
        gpu.CurrentInterface = list;
        var submission = gpu.TryRenderInterface(chain.CurrentBuffer);
        if (gpu.InterfaceUnavailable)
            Volatile.Write(ref _userInterfaceUnavailable, true);
        return submission;
    }
}
