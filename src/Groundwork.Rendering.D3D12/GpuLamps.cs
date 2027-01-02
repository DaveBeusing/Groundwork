using System.Numerics;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;

namespace Groundwork.Rendering.D3D12;

/// <summary>Lamps of the frame, sorted into the cells that Lamps.hlsli reads. The view lies in every block of ground
/// descriptors, behind those of the cloud shadow. Nothing is allocated before the first frame with a lamp.</summary>
internal sealed unsafe partial class GpuDevice
{
    // Offsets 3 and 4 hold the textures and constants of the ground.
    private const uint LampGroundDescriptor = SnowGroundDescriptorOffset + 5;
    private const int LampStride = (RenderLampGrid.ByteLength + 255) & ~255;
    // One part of the buffer for each block of ground descriptors, and the last one for water.
    private const int LampSlots = (int)SnowGroundSceneSlots + 1;
    private const int WaterNoLampShadows = 4, WaterLampShadows = 5;
    private RenderLampGrid? _lampGrid;
    private ID3D12Resource* _lamps;
    private byte* _lampsMapped;
    private bool _lampsUnavailable;
    private ulong _waterLamps;
    private bool _waterHasLampShadows, _waterFindsLampShadows;
    // The scene that the grid holds. It keeps the choice of the shadows, so the frame sorts it once, before its first pass.
    private RenderScene _lampScene;

    /// <summary>Fills the views of one block, of the lamps and of their shadows. Without lamps it reads as zero, and the shader leaves the light alone.</summary>
    private void WriteLampDescriptor(in RenderScene scene, D3D12_CPU_DESCRIPTOR_HANDLE destination)
    {
        var shines = WriteLamps(scene, (int)_snowGroundSlot, out var slot);
        _resourceDiagnostics?.SetLamps(shines ? _lampGrid!.Count : 0, shines ? _lampGrid!.Dropped : 0);
        var description = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS, ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_BUFFER,
            Shader4ComponentMapping = 5768, // Identity component mapping.
        };
        description.Buffer.FirstElement = shines ? (ulong)(slot * LampStride / sizeof(uint)) : 0;
        description.Buffer.NumElements = RenderLampGrid.ByteLength / sizeof(uint);
        description.Buffer.Flags = D3D12_BUFFER_SRV_FLAGS.D3D12_BUFFER_SRV_FLAG_RAW;
        _device->CreateShaderResourceView(shines ? _lamps : null, &description, destination);
        destination.ptr += _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        WriteLampShadowDescriptor(shines && _lampGrid!.HasShadows, destination);
    }

    /// <summary>Copies the lamps of a scene into a part of the buffer that this frame owns. False without lamps.</summary>
    private bool WriteLamps(in RenderScene scene, int part, out int slot)
    {
        slot = _nextFrame * LampSlots + part;
        if (scene.Lamps.IsDefaultOrEmpty || !PrepareLamps())
            return false;
        // Another scene in the same frame has no maps of its own.
        if (_lampScene.Lamps != scene.Lamps || _lampScene.View != scene.View || _lampScene.VerticalFieldOfView != scene.VerticalFieldOfView ||
            _lampScene.NearPlane != scene.NearPlane || _lampScene.FarPlane != scene.FarPlane)
            BuildLamps(scene, shadows: false);
        _lampGrid!.Bytes.CopyTo(new(_lampsMapped + slot * LampStride, LampStride));
        ObserveUse(_lamps);
        return true;
    }

    /// <summary>Once for each frame with water. The descriptors of water belong to all frames, so they never change after their first use.</summary>
    private void WriteWaterLamps(in RenderScene scene)
    {
        // Without lamps the block of zeros behind the water constants says so.
        _waterLamps = WriteLamps(scene, LampSlots - 1, out var slot) ? _lamps->GetGPUVirtualAddress() + (ulong)(slot * LampStride) : WaterZeros;
        _waterHasLampShadows = _waterLamps != WaterZeros && _lampGrid!.HasShadows;
        if (!_waterHasLampShadows || _waterFindsLampShadows)
            return;
        // No list has read this descriptor before the atlas existed, and the atlas stays as long as the device.
        WriteLampShadowDescriptor(true, SceneColorDescriptor(WaterLampShadows));
        _waterFindsLampShadows = true;
    }

    // The lamps at this root parameter and the atlas at the next one.
    private void BindWaterLamps(ID3D12GraphicsCommandList* commands, uint rootIndex)
    {
        if (_waterLamps != WaterZeros) ObserveUse(_lamps);
        if (_waterHasLampShadows) ObserveUse(_lampShadowAtlas);
        commands->SetGraphicsRootShaderResourceView(rootIndex, _waterLamps);
        var atlas = _sceneColorSrv->GetGPUDescriptorHandleForHeapStart();
        atlas.ptr += (ulong)(_waterHasLampShadows ? WaterLampShadows : WaterNoLampShadows) *
            _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        commands->SetGraphicsRootDescriptorTable(rootIndex + 1, atlas);
    }

    private void BuildLamps(in RenderScene scene, bool shadows)
    {
        // The depth has the size of the image, so this is the projection of the terrain.
        var view = scene.View;
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView,
            (float)_depthWidth / _depthHeight, scene.NearPlane, scene.FarPlane);
        var eye = -Vector3.TransformNormal(view.Translation, Matrix4x4.Transpose(view));
        _lampGrid!.Build(scene.Lamps.AsSpan(), view * projection, eye, _depthWidth, _depthHeight, shadows);
        _lampScene = scene;
    }

    private bool PrepareLamps()
    {
        if (_lampsUnavailable) return false;
        if (_lampsMapped != null) return true;
        try
        {
            _lamps = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                Buffer((ulong)(_frames.Length * LampSlots * LampStride)),
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            ObserveResource(_lamps, D3D12ResourceOwner.SceneColor);
            void* mapped = null;
            D3D12_RANGE unread = default;
            Check(_lamps->Map(0, &unread, &mapped), "Map lamps");
            _lampsMapped = (byte*)mapped;
            _lampGrid = new();
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            _lampsUnavailable = true;
            ReleaseLamps();
            return false;
        }
    }

    private void ReleaseLamps()
    {
        if (_lampsMapped != null) _lamps->Unmap(0, null);
        ReleaseObservedResource(_lamps);
        _lamps = null;
        _lampsMapped = null;
        _lampGrid = null;
        _lampScene = default;
    }
}
