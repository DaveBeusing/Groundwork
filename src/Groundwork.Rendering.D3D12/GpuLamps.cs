using System.Numerics;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;

namespace Groundwork.Rendering.D3D12;

/// <summary>Lamps of the frame, sorted into the cells that Lamps.hlsli reads. The view lies in every block of ground
/// descriptors, behind those of the cloud shadow. Nothing is allocated before the first frame with a lamp.</summary>
internal sealed unsafe partial class GpuDevice
{
    // Offsets 3 and 4 stay free for the textures and constants of the ground.
    private const uint LampGroundDescriptor = SnowGroundDescriptorOffset + 5;
    private const int LampStride = (RenderLampGrid.ByteLength + 255) & ~255;
    private RenderLampGrid? _lampGrid;
    private ID3D12Resource* _lamps;
    private byte* _lampsMapped;
    private bool _lampsUnavailable;
    // The scene that the grid holds. It keeps the choice of the shadows, so the frame sorts it once, before its first pass.
    private RenderScene _lampScene;

    /// <summary>Fills the views of one block, of the lamps and of their shadows. Without lamps it reads as zero, and the shader leaves the light alone.</summary>
    private void WriteLampDescriptor(in RenderScene scene, D3D12_CPU_DESCRIPTOR_HANDLE destination)
    {
        var shines = !scene.Lamps.IsDefaultOrEmpty && PrepareLamps();
        var slot = _nextFrame * (int)SnowGroundSceneSlots + (int)_snowGroundSlot;
        if (shines)
        {
            // Another scene in the same frame has no maps of its own.
            if (_lampScene.Lamps != scene.Lamps || _lampScene.View != scene.View || _lampScene.VerticalFieldOfView != scene.VerticalFieldOfView ||
                _lampScene.NearPlane != scene.NearPlane || _lampScene.FarPlane != scene.FarPlane)
                BuildLamps(scene, shadows: false);
            _lampGrid!.Bytes.CopyTo(new(_lampsMapped + slot * LampStride, LampStride));
            ObserveUse(_lamps);
        }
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
                Buffer((ulong)(_frames.Length * (int)SnowGroundSceneSlots * LampStride)),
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
