using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

/// <summary>The two noise textures of cloud layers. The map of the columns is written in every frame that draws layers, the
/// volume of the bulges once for the device. They take 8 MiB and 2 MiB.</summary>
internal sealed unsafe partial class GpuDevice
{
    private const int CloudBulgeTexels = 128;
    private const uint CloudNoiseTextures = 2;
    // Both views for the pixel shaders, then both for the compute shaders, then the map of the cloud shadow.
    private const uint CloudShadowUavDescriptor = 2 * CloudNoiseTextures;
    private const uint CloudNoiseDescriptors = CloudShadowUavDescriptor + 1;
    private const DXGI_FORMAT CloudColumnFormat = DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_UNORM;
    private const DXGI_FORMAT CloudBulgeFormat = DXGI_FORMAT.DXGI_FORMAT_R8_UNORM;
    private ID3D12Resource* _cloudColumns;
    private ID3D12Resource* _cloudBulges;
    private ID3D12RootSignature* _cloudNoiseRoot;
    private ID3D12PipelineState* _cloudColumnPipeline;
    private ID3D12PipelineState* _cloudBulgePipeline;
    private bool _cloudBulgesWritten, _cloudBulgesRecorded;

    private uint CloudNoiseFirstDescriptor => OpticalFirstDescriptor + 5 + TemporalCloudDescriptors;

    /// <summary>Prepares the textures and their passes. Without them no layer is drawn. A failure throws.</summary>
    private void PrepareCloudNoise()
    {
        if (_cloudNoiseRoot == null) AcquireCloudNoisePipelines();
        if (_cloudNoiseRoot == null) _cloudNoiseRoot = CreateCloudNoiseRoot();
        if (_cloudColumnPipeline == null) _cloudColumnPipeline = CreateCloudNoisePipeline("CloudColumns.cs.dxil", _cloudNoiseRoot);
        if (_cloudBulgePipeline == null)
        {
            _cloudBulgePipeline = CreateCloudNoisePipeline("CloudBulges.cs.dxil", _cloudNoiseRoot);
            ForegroundSession?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.CloudNoise,
                [(nint)_cloudNoiseRoot, (nint)_cloudColumnPipeline, (nint)_cloudBulgePipeline]);
        }
        var columns = Texture(CloudColumnView.Texels, CloudColumnView.Texels, CloudColumnFormat,
            D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS);
        var bulges = Texture(CloudBulgeTexels, CloudBulgeTexels, CloudBulgeFormat,
            D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS);
        bulges.Dimension = D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE3D;
        bulges.DepthOrArraySize = CloudBulgeTexels;
        if (_cloudColumns == null) _cloudColumns = CreateCloudNoiseTexture(columns, 0);
        if (_cloudBulges == null) _cloudBulges = CreateCloudNoiseTexture(bulges, 1);
    }

    private void AcquireCloudNoisePipelines()
    {
        Span<nint> objects = stackalloc nint[3];
        if (ForegroundSession?.TryAcquireAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.CloudNoise, objects) != true)
            return;
        _cloudNoiseRoot = (ID3D12RootSignature*)objects[0];
        _cloudColumnPipeline = (ID3D12PipelineState*)objects[1];
        _cloudBulgePipeline = (ID3D12PipelineState*)objects[2];
    }

    private ID3D12Resource* CreateCloudNoiseTexture(D3D12_RESOURCE_DESC description, uint index)
    {
        var allocation = _device->GetResourceAllocationInfo(1, 1, &description).SizeInBytes;
        EnsureFrameSrv();
        // Between frames both wait in the state that the pixel shaders read. The first use changes it like every other one.
        var resource = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, description,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        ObserveResource(resource, D3D12ResourceOwner.Optical, allocation);
        var volume = description.Dimension == D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE3D;
        var read = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = description.Format, Shader4ComponentMapping = 5768, // Identity component mapping.
            ViewDimension = volume ? D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE3D : D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
        };
        var write = new D3D12_UNORDERED_ACCESS_VIEW_DESC
        {
            Format = description.Format,
            ViewDimension = volume ? D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE3D : D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D,
        };
        if (volume)
        {
            read.Texture3D.MipLevels = 1;
            write.Texture3D.WSize = CloudBulgeTexels;
        }
        else read.Texture2D.MipLevels = 1;
        var increment = _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        var handle = _shadowSrv->GetCPUDescriptorHandleForHeapStart();
        handle.ptr += (CloudNoiseFirstDescriptor + index) * increment;
        _device->CreateShaderResourceView(resource, &read, handle);
        handle.ptr += CloudNoiseTextures * increment;
        _device->CreateUnorderedAccessView(resource, null, &write, handle);
        return resource;
    }

    private ID3D12RootSignature* CreateCloudNoiseRoot()
    {
        var range = new D3D12_DESCRIPTOR_RANGE
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_UAV, NumDescriptors = CloudNoiseTextures,
        };
        var parameters = stackalloc D3D12_ROOT_PARAMETER[2];
        parameters[0] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV };
        parameters[1] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &range },
        };
        return CreateOpticalRoot(new D3D12_ROOT_SIGNATURE_DESC { NumParameters = 2, pParameters = parameters });
    }

    private ID3D12PipelineState* CreateCloudNoisePipeline(string shaderName, ID3D12RootSignature* root)
    {
        var shader = LoadShader(shaderName);
        fixed (byte* code = shader)
        {
            var description = new D3D12_COMPUTE_PIPELINE_STATE_DESC
            {
                pRootSignature = root, CS = new() { pShaderBytecode = code, BytecodeLength = (nuint)shader.Length },
            };
            ID3D12PipelineState* pipeline = null;
            var result = CreateComputeState(&description, &pipeline, shaderName);
            if (result.Value < 0) Release(pipeline);
            Check(result, "Create cloud noise pipeline");
            return pipeline;
        }
    }

    /// <summary>Linear filters for the map, which ends at its border, and for the volume, which repeats.</summary>
    private static D3D12_STATIC_SAMPLER_DESC CloudNoiseSampler(uint index)
    {
        var address = index == 0 ? D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP
            : D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_WRAP;
        return new()
        {
            Filter = D3D12_FILTER.D3D12_FILTER_MIN_MAG_LINEAR_MIP_POINT, AddressU = address, AddressV = address, AddressW = address,
            ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_ALWAYS, MaxAnisotropy = 1, MaxLOD = 0,
            ShaderRegister = index, ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
    }

    /// <summary>Records before every pass that reads layers: inside the optical composite, or with the cloud shadow.</summary>
    private void WriteCloudNoise(ID3D12GraphicsCommandList* commands, ulong frameConstants)
    {
        ObserveUse(_cloudColumns);
        ObserveUse(_cloudBulges);
        commands->SetComputeRootSignature(_cloudNoiseRoot);
        commands->SetComputeRootConstantBufferView(0, frameConstants);
        commands->SetComputeRootDescriptorTable(1, CloudNoiseTable(CloudNoiseTextures));
        Write(_cloudColumns, _cloudColumnPipeline, CloudColumnView.Texels / 8, 1);
        // A rejected list never ran. The volume counts as written after the submission.
        _cloudBulgesRecorded = !_cloudBulgesWritten;
        if (_cloudBulgesRecorded) Write(_cloudBulges, _cloudBulgePipeline, CloudBulgeTexels / 4, CloudBulgeTexels / 4);

        void Write(ID3D12Resource* texture, ID3D12PipelineState* pipeline, uint groups, uint depth)
        {
            RecordTransition(commands, texture, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
            commands->SetPipelineState(pipeline);
            commands->Dispatch(groups, groups, depth);
            RecordTransition(commands, texture, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        }
    }

    private D3D12_GPU_DESCRIPTOR_HANDLE CloudNoiseTable(uint first)
    {
        var handle = _shadowSrv->GetGPUDescriptorHandleForHeapStart();
        handle.ptr += (CloudNoiseFirstDescriptor + first) *
            _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        return handle;
    }

    /// <summary>Runs after every accepted submission.</summary>
    private void PublishCloudNoise()
    {
        // Only a frame with the volume route resets the mark before it records.
        _cloudBulgesWritten |= _recordingVolumeOptical && _cloudBulgesRecorded;
        _cloudBulgesRecorded = false;
    }

    private void ReleaseCloudNoise()
    {
        ReleaseObservedResource(_cloudColumns);
        ReleaseObservedResource(_cloudBulges);
        Release(_cloudColumnPipeline);
        Release(_cloudBulgePipeline);
        Release(_cloudNoiseRoot);
        _cloudColumns = null;
        _cloudBulges = null;
        _cloudColumnPipeline = null;
        _cloudBulgePipeline = null;
        _cloudNoiseRoot = null;
        _cloudBulgesWritten = _cloudBulgesRecorded = false;
    }
}
