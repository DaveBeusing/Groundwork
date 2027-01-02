using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    private const uint SnowGroundDescriptorOffset = FirstTextureDescriptor + MaxTextureSlots;
    // The snow constants, constants and map of the cloud shadow, the ground textures and their constants, the lamps and their shadows.
    private const uint SnowGroundDescriptorCount = LampGroundDescriptor + 2;
    private const uint SnowGroundSceneSlots = 2;
    private const int SnowGroundConstantStride = 1280;
    private uint SnowGroundFirstDescriptor => FirstTextureDescriptor + MaxTextureSlots +
        (_enableFusedTerrainSky ? AtlasResourceCount + 1u : 0u) +
        (_opticalEnabled ? 5u + TemporalCloudDescriptors + CloudNoiseDescriptors : 0u);
    private ID3D12DescriptorHeap* _snowGroundSource;
    private ID3D12Resource* _snowGroundConstants;
    private byte* _snowGroundMapped;
    private bool _snowGroundUnavailable;
    private int _snowGroundPrepared;
    private uint _snowGroundSlot;
    private readonly RenderScene?[] _snowGroundScenes = new RenderScene?[SnowGroundSceneSlots];
    private readonly object?[] _snowGroundGeometry = new object?[SnowGroundSceneSlots];
    private readonly object?[] _snowGroundMaterials = new object?[SnowGroundSceneSlots];

    // Called only after the existing frame retirement check permits this frame slot's reuse.
    private void BeginSnowGroundFrame()
    {
        _snowGroundPrepared = 0;
        _snowGroundSlot = 0;
        Array.Clear(_snowGroundScenes);
        Array.Clear(_snowGroundGeometry);
        Array.Clear(_snowGroundMaterials);
        _resourceDiagnostics?.SetLamps(0, 0);
    }

    private void BindSnowGround(ID3D12GraphicsCommandList* commands, in RenderScene scene, uint rootIndex)
    {
        for (var n = 0; n < _snowGroundPrepared; n++)
        {
            // Fog replay can change fog constants but retains this geometric/weather frame.
            if (_snowGroundScenes[n] is { } known && known.View == scene.View && known.World == scene.World && known.Rain == scene.Rain && known.CloudShadows == scene.CloudShadows && known.Lamps == scene.Lamps && known.VerticalFieldOfView == scene.VerticalFieldOfView && known.PlanetLight == scene.PlanetLight &&
                ReferenceEquals(_snowGroundGeometry[n], ActiveMeshGeometry) && ReferenceEquals(_snowGroundMaterials[n], _frameTerrainMaterials))
            {
                _snowGroundSlot = (uint)n;
                BindSnowGroundTable(commands, rootIndex);
                return;
            }
        }
        if (_snowGroundPrepared >= SnowGroundSceneSlots)
            throw new InvalidOperationException("A frame contains too many independent terrain weather scenes.");
        _snowGroundSlot = (uint)_snowGroundPrepared++;
        _snowGroundScenes[_snowGroundSlot] = scene;
        _snowGroundGeometry[_snowGroundSlot] = ActiveMeshGeometry;
        _snowGroundMaterials[_snowGroundSlot] = _frameTerrainMaterials;
        EnsureFrameSrv();
        var increment = _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        var destination = _shadowSrv->GetCPUDescriptorHandleForHeapStart();
        destination.ptr += SnowGroundBlock * increment;
        var source = _snowGroundSource->GetCPUDescriptorHandleForHeapStart();
        // Disjoint fixed-size blocks; no descriptor consumed by an in-flight frame is changed.
        _device->CopyDescriptorsSimple(SnowGroundDescriptorOffset, destination, source,
            D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        destination.ptr += SnowGroundDescriptorOffset * increment;
        D3D12_CONSTANT_BUFFER_VIEW_DESC* descriptor = null;
        D3D12_CONSTANT_BUFFER_VIEW_DESC value = default;
        // White ground belongs to falling snow, so it needs the same pipelines. Wet ground stays after the rain.
        var snows = _rainMapped != null && _snowPipeline != null && !_rainUnavailable && !_snowUnavailable &&
            scene.Rain is { GroundSnow: > 0, Strength: > 0, Snow: > 0 };
        if (UsesSceneColor && scene.World.IsIdentity && scene.Rain is { } rain && (snows || rain.GroundWet > 0) &&
            ActiveMeshGeometry is { HasPackedNormals: true, HasGeneratedOrbitalNormals: false } && PrepareSnowGround())
        {
            var constants = SnowGroundConstants.Prepare(snows ? rain : rain with { GroundSnow = 0 }, scene.View);
            var offset = ((_nextFrame * (int)SnowGroundSceneSlots) + (int)_snowGroundSlot) * SnowGroundConstantStride;
            var mapped = new Span<byte>(_snowGroundMapped + offset, SnowGroundConstantStride);
            // Two more than the real amount ask the ground for the mark of GroundReflection.hlsl.
            var wet = WetGround.Prepare(rain, scene.View, scene.Water);
            MemoryMarshal.Write(mapped, in constants);
            MemoryMarshal.AsBytes(rain.Ground.Tops).CopyTo(mapped[sizeof(SnowGroundConstants)..]);
            MemoryMarshal.Write(mapped[(sizeof(SnowGroundConstants) + RenderRainGround.Columns * sizeof(ushort))..], _recordingGroundMirror && rain.GroundReflections && wet.Eye.W > 0
                ? wet with { Eye = wet.Eye + new Vector4(0, 0, 0, 2) } : wet);
            value = new() { BufferLocation = _snowGroundConstants->GetGPUVirtualAddress() + (ulong)offset,
                SizeInBytes = SnowGroundConstantStride };
            descriptor = &value;
            ObserveUse(_snowGroundConstants);
        }
        // A null CBV reads as zero: dry/default frames allocate no snow upload resource.
        _device->CreateConstantBufferView(descriptor, destination);
        destination.ptr += increment;
        WriteCloudShadowDescriptors(scene, destination);
        destination.ptr += 2 * increment;
        WriteGroundDescriptors(destination, increment);
        destination.ptr += 2 * increment;
        WriteLampDescriptor(scene, destination);
        BindSnowGroundTable(commands, rootIndex);
    }

    private uint SnowGroundBlock => SnowGroundFirstDescriptor +
        ((uint)_nextFrame * SnowGroundSceneSlots + _snowGroundSlot) * SnowGroundDescriptorCount;

    private void BindSnowGroundTable(ID3D12GraphicsCommandList* commands, uint rootIndex)
    {
        var heap = _shadowSrv;
        commands->SetDescriptorHeaps(1, &heap);
        var handle = heap->GetGPUDescriptorHandleForHeapStart();
        handle.ptr += SnowGroundBlock * _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        commands->SetGraphicsRootDescriptorTable(rootIndex, handle);
    }

    private bool PrepareSnowGround()
    {
        if (_snowGroundUnavailable) return false;
        if (_snowGroundMapped != null) return true;
        try
        {
            _snowGroundConstants = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                Buffer((ulong)(_frames.Length * SnowGroundSceneSlots * SnowGroundConstantStride)),
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            ObserveResource(_snowGroundConstants, D3D12ResourceOwner.SceneColor);
            void* mapped = null;
            D3D12_RANGE unread = default;
            Check(_snowGroundConstants->Map(0, &unread, &mapped), "Map terrain snow constants");
            _snowGroundMapped = (byte*)mapped;
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            _snowGroundUnavailable = true;
            ReleaseSnowGround();
            return false;
        }
    }

    private void ReleaseSnowGround()
    {
        if (_snowGroundMapped != null) _snowGroundConstants->Unmap(0, null);
        ReleaseObservedResource(_snowGroundConstants);
        _snowGroundConstants = null;
        _snowGroundMapped = null;
    }

    private void ReleaseSnowGroundDescriptors()
    {
        Release(_snowGroundSource);
        _snowGroundSource = null;
    }
}
