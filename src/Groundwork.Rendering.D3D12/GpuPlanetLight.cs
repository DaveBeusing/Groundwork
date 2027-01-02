using System.Runtime.CompilerServices;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;

namespace Groundwork.Rendering.D3D12;

// Light of a planet on props. It shares the constant buffer of the cloud shadow, which every pixel shader of props reads already.
// A frame without clouds has no such buffer, so the light then brings its own, in which the part of the clouds stays zero.
internal sealed unsafe partial class GpuDevice
{
    internal const int PlanetLightOffset = 144;
    private ID3D12Resource* _planetLightConstants;
    private byte* _planetLightMapped;
    private bool _planetLightUnavailable;
    /// <summary>Lets a test fail the creation of the buffer.</summary>
    internal Func<int?>? PlanetLightCreationFailureForTests;

    private static void WritePlanetLight(byte* constants, in RenderScene scene) =>
        Unsafe.WriteUnaligned(constants + PlanetLightOffset, scene.PlanetLight.GetValueOrDefault());

    /// <summary>The address of constants without a cloud shadow, or zero if no planet lights this scene.</summary>
    private ulong WritePlanetLightConstants(in RenderScene scene, int slot)
    {
        if (scene.PlanetLight is not { IsDark: false } || !PreparePlanetLight())
            return 0;
        var offset = (_nextFrame * (int)SnowGroundSceneSlots + slot) * CloudShadowConstantStride;
        new Span<byte>(_planetLightMapped + offset, PlanetLightOffset).Clear();
        WritePlanetLight(_planetLightMapped + offset, scene);
        ObserveUse(_planetLightConstants);
        return _planetLightConstants->GetGPUVirtualAddress() + (ulong)offset;
    }

    // Without the buffer props keep the light that they have.
    private bool PreparePlanetLight()
    {
        if (_planetLightUnavailable || _planetLightMapped != null)
            return !_planetLightUnavailable;
        try
        {
            if (PlanetLightCreationFailureForTests?.Invoke() is { } failure)
                throw new GpuNativeException("Create planet light", failure);
            _planetLightConstants = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                Buffer((ulong)(_frames.Length * (int)SnowGroundSceneSlots * CloudShadowConstantStride)),
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            ObserveResource(_planetLightConstants, D3D12ResourceOwner.Props);
            void* mapped = null;
            D3D12_RANGE unread = default;
            Check(_planetLightConstants->Map(0, &unread, &mapped), "Map planet light constants");
            _planetLightMapped = (byte*)mapped;
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            _planetLightUnavailable = true;
            ReleasePlanetLight();
            return false;
        }
    }

    private void ReleasePlanetLight()
    {
        if (_planetLightMapped != null) _planetLightConstants->Unmap(0, null);
        ReleaseObservedResource(_planetLightConstants);
        _planetLightConstants = null;
        _planetLightMapped = null;
    }
}
