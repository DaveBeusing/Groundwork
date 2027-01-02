using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

/// <summary>Map of the sunlight below cloud layers, written before the opaque passes of every frame that asks for it. It
/// takes 1.25 MiB. Terrain finds it behind the descriptors of the snow on the ground, props through a table of their own.</summary>
internal sealed unsafe partial class GpuDevice
{
    private const DXGI_FORMAT CloudShadowFormat = DXGI_FORMAT.DXGI_FORMAT_R16G16_UNORM;
    private const uint CloudShadowGroundDescriptor = SnowGroundDescriptorOffset + 1;
    private const int CloudShadowConstantStride = 256;
    // The last ones belong to water and to the pass that writes the map.
    private const int CloudShadowSlots = (int)SnowGroundSceneSlots + 2;
    private const int WaterNoCloudShadow = 2, WaterCloudShadow = 3;
    private bool _waterFindsCloudShadow;
    private ulong _waterCloudShadow;
    private ID3D12Resource* _cloudShadow;
    private ID3D12Resource* _cloudShadowConstants;
    private byte* _cloudShadowMapped;
    private ID3D12RootSignature* _cloudShadowRoot;
    private ID3D12PipelineState* _cloudShadowPipeline;
    private bool _cloudShadowUnavailable;
    private bool _recordingCloudShadow;
    private RenderSky _cloudShadowSky;

    /// <summary>The sunlight that the ground around gets on average, for its light on props and for the share of the shade in corners.</summary>
    private RenderSunlight BelowClouds(in RenderSunlight sun, in RenderScene scene) => _recordingCloudShadow && scene.CloudShadows is { } shadows
        ? sun with { Direct = sun.Direct * shadows.MeanSunlight(_cloudShadowSky.CloudLayers!.Value) } : sun;

    /// <summary>Without its resources the frame keeps the full sunlight.</summary>
    private bool PrepareCloudShadow(in RenderFrame frame)
    {
        if (_cloudShadowUnavailable || !_recordingVolumeOptical || !UsesSceneColor || _volumeOpticalMapped == null ||
            frame.Scene is not { CloudShadows.Strength: > 0 } || frame.Sky is not { CloudLayers: not null, CloudLighting: not null } sky)
            return false;
        _cloudShadowSky = sky;
        try
        {
            PrepareCloudNoise();
            if (_cloudShadowRoot == null) _cloudShadowRoot = CreateCloudShadowRoot();
            if (_cloudShadowPipeline == null) _cloudShadowPipeline = CreateCloudNoisePipeline("CloudShadow.cs.dxil", _cloudShadowRoot);
            if (_cloudShadow == null) _cloudShadow = CreateCloudShadowMap();
            if (_cloudShadowConstants == null)
            {
                _cloudShadowConstants = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                    Buffer((ulong)(_frames.Length * CloudShadowSlots * CloudShadowConstantStride)),
                    D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
                ObserveResource(_cloudShadowConstants, D3D12ResourceOwner.Optical);
                void* mapped = null;
                D3D12_RANGE unread = default;
                Check(_cloudShadowConstants->Map(0, &unread, &mapped), "Map cloud shadow constants");
                _cloudShadowMapped = (byte*)mapped;
            }
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            _cloudShadowUnavailable = true;
            ReleaseCloudShadow();
            return false;
        }
    }

    // Ground and water read the map for each pixel, spray for each vertex.
    private const D3D12_RESOURCE_STATES CloudShadowRead = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE |
        D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;

    private ID3D12Resource* CreateCloudShadowMap()
    {
        var description = Texture(CloudShadowChart.Texels, CloudShadowChart.Texels * CloudShadowChart.Levels, CloudShadowFormat,
            D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS);
        var allocation = _device->GetResourceAllocationInfo(1, 1, &description).SizeInBytes;
        EnsureFrameSrv();
        var resource = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, description,
            CloudShadowRead);
        ObserveResource(resource, D3D12ResourceOwner.Optical, allocation);
        var write = new D3D12_UNORDERED_ACCESS_VIEW_DESC
        {
            Format = CloudShadowFormat, ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D,
        };
        var handle = _shadowSrv->GetCPUDescriptorHandleForHeapStart();
        handle.ptr += (CloudNoiseFirstDescriptor + CloudShadowUavDescriptor) *
            _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        _device->CreateUnorderedAccessView(resource, null, &write, handle);
        return resource;
    }

    private ID3D12RootSignature* CreateCloudShadowRoot()
    {
        var noise = new D3D12_DESCRIPTOR_RANGE
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = CloudNoiseTextures, BaseShaderRegister = 7,
        };
        var map = new D3D12_DESCRIPTOR_RANGE { RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_UAV, NumDescriptors = 1 };
        var parameters = stackalloc D3D12_ROOT_PARAMETER[4];
        parameters[0] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV };
        parameters[1] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &noise },
        };
        parameters[2] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &map },
        };
        parameters[3] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV, Descriptor = new() { ShaderRegister = 3 } };
        var samplers = stackalloc D3D12_STATIC_SAMPLER_DESC[(int)CloudNoiseTextures];
        for (uint index = 0; index < CloudNoiseTextures; index++)
            samplers[index] = CloudNoiseSampler(index) with { ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_ALL };
        return CreateOpticalRoot(new D3D12_ROOT_SIGNATURE_DESC
        {
            NumParameters = 4, pParameters = parameters, NumStaticSamplers = CloudNoiseTextures, pStaticSamplers = samplers,
        });
    }

    /// <summary>Records before the first pass that reads the map. The composite writes the constants of the frame later, but
    /// before the list runs. It finds the columns of the clouds ready.</summary>
    private void WriteCloudShadow(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderScene scene)
    {
        var heap = _shadowSrv;
        commands->SetDescriptorHeaps(1, &heap);
        ObserveUse(_volumeOpticalConstants);
        ObserveUse(_cloudShadow);
        var frameConstants = _volumeOpticalConstants->GetGPUVirtualAddress() + (ulong)(_nextFrame * VolumeOpticalConstantStride);
        WriteCloudNoise(commands, frameConstants);
        const D3D12_RESOURCE_STATES pixel = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
        const D3D12_RESOURCE_STATES compute = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
        const D3D12_RESOURCE_STATES write = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
        // The bulges stay readable by pixels alone: light samples leave them out, so this pass never reads them.
        RecordTransition(commands, _cloudColumns, pixel, compute);
        RecordTransition(commands, _cloudShadow, CloudShadowRead, write);
        commands->SetPipelineState(_cloudShadowPipeline);
        commands->SetComputeRootSignature(_cloudShadowRoot);
        commands->SetComputeRootConstantBufferView(0, frameConstants);
        commands->SetComputeRootDescriptorTable(1, CloudNoiseTable(0));
        commands->SetComputeRootDescriptorTable(2, CloudNoiseTable(CloudShadowUavDescriptor));
        commands->SetComputeRootConstantBufferView(3, WriteCloudShadowConstants(scene, CloudShadowSlots - 1));
        *(CloudShadowView*)(_cloudShadowMapped + (_nextFrame * CloudShadowSlots + CloudShadowSlots - 1) * CloudShadowConstantStride +
            sizeof(CloudShadowConstants)) = CloudShadowView.Create(scene, _cloudShadowSky, (float)target.Width / target.Height);
        commands->Dispatch(CloudShadowChart.Texels / 8, CloudShadowChart.Texels * CloudShadowChart.Levels / 8, 1);
        RecordTransition(commands, _cloudShadow, write, CloudShadowRead);
        RecordTransition(commands, _cloudColumns, compute, pixel);
        commands->SetPipelineState(_pipeline);
    }

    private ulong WriteCloudShadowConstants(in RenderScene scene, int slot)
    {
        var offset = (_nextFrame * CloudShadowSlots + slot) * CloudShadowConstantStride;
        *(CloudShadowConstants*)(_cloudShadowMapped + offset) =
            CloudShadowConstants.Create(scene, _cloudShadowSky, scene.CloudShadows!.Value);
        WritePlanetLight(_cloudShadowMapped + offset, scene);
        ObserveUse(_cloudShadowConstants);
        return _cloudShadowConstants->GetGPUVirtualAddress() + (ulong)offset;
    }

    /// <summary>Fills the constants and the map of one block of ground descriptors. Without shadows and without the light
    /// of a planet, both read as zero.</summary>
    private void WriteCloudShadowDescriptors(in RenderScene scene, D3D12_CPU_DESCRIPTOR_HANDLE destination)
    {
        var draws = _recordingCloudShadow && scene.CloudShadows.HasValue;
        D3D12_CONSTANT_BUFFER_VIEW_DESC constants = new()
        {
            BufferLocation = draws ? WriteCloudShadowConstants(scene, (int)_snowGroundSlot) : WritePlanetLightConstants(scene, (int)_snowGroundSlot),
            SizeInBytes = CloudShadowConstantStride,
        };
        _device->CreateConstantBufferView(constants.BufferLocation != 0 ? &constants : null, destination);
        destination.ptr += _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        CreateCloudShadowView(draws ? _cloudShadow : null, destination);
    }

    // An empty view reads as zero.
    private void CreateCloudShadowView(ID3D12Resource* map, D3D12_CPU_DESCRIPTOR_HANDLE destination)
    {
        var view = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = CloudShadowFormat, ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
            Shader4ComponentMapping = 5768, // Identity component mapping.
        };
        view.Texture2D.MipLevels = 1;
        _device->CreateShaderResourceView(map, &view, destination);
    }

    private D3D12_CPU_DESCRIPTOR_HANDLE SceneColorDescriptor(int index)
    {
        var handle = _sceneColorSrv->GetCPUDescriptorHandleForHeapStart();
        handle.ptr += (nuint)index * _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        return handle;
    }

    /// <summary>Water counts from the camera along the axes of the scene, so its view has a rotation alone.</summary>
    private void WriteWaterCloudShadow(in RenderScene scene)
    {
        if (!_recordingCloudShadow || scene.CloudShadows is null)
        {
            // The block behind the constants of all frames stays zero.
            _waterCloudShadow = _waterConstants->GetGPUVirtualAddress() + (ulong)(_frames.Length * WaterSurfaces * WaterConstantStride);
            return;
        }
        // No list has read this descriptor before the map existed, and the map stays as long as the device.
        if (!_waterFindsCloudShadow) CreateCloudShadowView(_cloudShadow, SceneColorDescriptor(WaterCloudShadow));
        _waterFindsCloudShadow = true;
        var turn = scene.View;
        turn.Translation = System.Numerics.Vector3.Zero;
        _waterCloudShadow = WriteCloudShadowConstants(scene with { World = System.Numerics.Matrix4x4.Identity, View = turn }, CloudShadowSlots - 2);
    }

    // The constants at this root parameter and the map at the next one.
    private void BindWaterCloudShadow(ID3D12GraphicsCommandList* commands, uint rootIndex)
    {
        var shaded = _recordingCloudShadow;
        if (shaded) ObserveUse(_cloudShadow);
        commands->SetGraphicsRootConstantBufferView(rootIndex, _waterCloudShadow);
        var map = _sceneColorSrv->GetGPUDescriptorHandleForHeapStart();
        map.ptr += (ulong)(shaded ? WaterCloudShadow : WaterNoCloudShadow) *
            _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        commands->SetGraphicsRootDescriptorTable(rootIndex + 1, map);
    }

    /// <summary>Props share the shade of the terrain that was drawn last.</summary>
    private void BindPropCloudShadow(ID3D12GraphicsCommandList* commands, uint rootIndex)
    {
        var heap = _shadowSrv;
        commands->SetDescriptorHeaps(1, &heap);
        var handle = heap->GetGPUDescriptorHandleForHeapStart();
        handle.ptr += (SnowGroundBlock + CloudShadowGroundDescriptor) *
            _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        commands->SetGraphicsRootDescriptorTable(rootIndex, handle);
    }

    private void ReleaseCloudShadow()
    {
        if (_cloudShadowMapped != null) _cloudShadowConstants->Unmap(0, null);
        ReleaseObservedResource(_cloudShadowConstants);
        ReleaseObservedResource(_cloudShadow);
        Release(_cloudShadowPipeline);
        Release(_cloudShadowRoot);
        _cloudShadowConstants = _cloudShadow = null;
        _cloudShadowMapped = null;
        _cloudShadowPipeline = null;
        _cloudShadowRoot = null;
        _recordingCloudShadow = false;
    }
}
