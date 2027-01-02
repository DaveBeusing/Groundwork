using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

/// <summary>Light that the ground around gives back. A pass before the opaque ones traces new light for a part of the probes.
/// Terrain and props find the probes behind the ground textures. See BouncedLightProbes for the layout.</summary>
/// <remarks>Takes about 9 MiB with two frames in flight, and nothing before the first frame that asks for it.</remarks>
internal sealed unsafe partial class GpuDevice
{
    /// <summary>A window with more surface than this keeps its even light.</summary>
    internal const int BouncedSurfaceBytes = 2 << 20;
    private const uint BouncedLightGroundDescriptor = LampGroundDescriptor + 2;
    private const int BouncedConstantBytes = 256;
    private const int BouncedFrameBytes = BouncedConstantBytes + BouncedLightSchedule.ProbesPerFrame * sizeof(uint);
    private const int BouncedProbeBytes = BouncedLightProbes.ProbeWords * sizeof(uint);
    private ID3D12Resource* _bouncedSurface;
    private ID3D12Resource* _bouncedProbes;
    private ID3D12Resource* _bouncedResults;
    // For each frame in flight the constants, the entries and room for one new surface.
    private ID3D12Resource* _bouncedUpload;
    private byte* _bouncedMapped;
    private ID3D12RootSignature* _bouncedRoot;
    private ID3D12PipelineState* _bouncedTrace;
    private ID3D12PipelineState* _bouncedStore;
    private bool _bouncedUnavailable;
    private bool _recordingBouncedLight;
    private int _bouncedEntries;
    private BouncedLightSchedule? _bouncedSchedule;
    // The surface of this frame. The source can have a newer one a moment later.
    private BouncedLightSurface? _bouncedFrame;
    private BouncedLightSurface? _bouncedUploaded;
    private BouncedLightSurface? _bouncedRecorded;

    private static ulong BouncedFrameStride => ((ulong)BouncedFrameBytes + 255 & ~255ul) + BouncedSurfaceBytes;
    private ulong BouncedFrameOffset => (ulong)_nextFrame * BouncedFrameStride;

    /// <summary>Picks the probes of this frame. Without its resources or a surface the frame keeps its even light.</summary>
    private bool PrepareBouncedLight(in RenderFrame frame)
    {
        _bouncedRecorded = null;
        _bouncedFrame = null;
        if (_bouncedUnavailable || frame.Scene is not { BouncedLight.Strength: > 0, World.IsIdentity: true, Sunlight: { } sun, PropOrigin: { } origin } scene ||
            !(scene.PropEye.LengthSquared > 0) || ActiveMeshGeometry?.BouncedSurface?.Read() is not { } surface)
            return false;
        try
        {
            PrepareBouncedResources();
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            _bouncedUnavailable = true;
            ReleaseBouncedLight();
            return false;
        }

        _bouncedFrame = surface;
        // Light from before a pause can belong to another time of the day.
        if (!_recordingBouncedLight)
            _bouncedSchedule!.Reset();
        var length = Math.Sqrt(scene.PropEye.LengthSquared);
        var up = Vector3.Normalize(new((float)(scene.PropEye.X / length), (float)(scene.PropEye.Y / length), (float)(scene.PropEye.Z / length)));
        var place = (origin.X, origin.Y, origin.Z);
        var light = BelowClouds(sun, scene) with { EyeRangeMeters = MathF.Round(sun.EyeRangeMeters) };
        var constants = BouncedLightConstants.Create(surface, light, scene.BouncedLight.Value.Strength, 2 * HalfEye(scene.View),
            LampPlace(scene.View), up, place, scene.PropGroundReflectance, _bouncedSchedule!.Epoch,
            scene.Lamps.AsSpan());
        var entries = _bouncedSchedule.Next(surface, constants, GridPoint.Floor(origin.X, origin.Y, origin.Z));
        constants.Probes = (uint)entries.Length;
        _bouncedEntries = entries.Length;
        var mapped = _bouncedMapped + BouncedFrameOffset;
        *(BouncedLightConstants*)mapped = constants;
        entries.CopyTo(new(mapped + BouncedConstantBytes, BouncedLightSchedule.ProbesPerFrame));
        return true;
    }

    private void PrepareBouncedResources()
    {
        _bouncedSchedule ??= new();
        if (_bouncedRoot == null) _bouncedRoot = CreateBouncedRoot();
        if (_bouncedTrace == null) _bouncedTrace = CreateCloudNoisePipeline("BouncedLight.cs.dxil", _bouncedRoot);
        if (_bouncedStore == null) _bouncedStore = CreateCloudNoisePipeline("BouncedLightStore.cs.dxil", _bouncedRoot);
        // New resources hold zeros, so no probe is usable before its first light.
        if (_bouncedProbes == null) _bouncedProbes = CreateBouncedBuffer(BouncedLightProbes.Slots * BouncedProbeBytes, true);
        if (_bouncedResults == null) _bouncedResults = CreateBouncedBuffer(BouncedLightSchedule.ProbesPerFrame * BouncedProbeBytes, true);
        if (_bouncedSurface == null) _bouncedSurface = CreateBouncedBuffer(BouncedSurfaceBytes, false);
        if (_bouncedUpload != null)
            return;
        _bouncedUpload = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD, Buffer((ulong)_frames.Length * BouncedFrameStride),
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
        ObserveResource(_bouncedUpload, D3D12ResourceOwner.Terrain);
        void* mapped = null;
        D3D12_RANGE unread = default;
        Check(_bouncedUpload->Map(0, &unread, &mapped), "Map bounced light constants");
        _bouncedMapped = (byte*)mapped;
    }

    private ID3D12Resource* CreateBouncedBuffer(int bytes, bool write)
    {
        var description = Buffer((ulong)bytes);
        if (write) description.Flags = D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
        var resource = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, description, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON);
        ObserveResource(resource, D3D12ResourceOwner.Terrain);
        return resource;
    }

    private ID3D12RootSignature* CreateBouncedRoot()
    {
        var parameters = stackalloc D3D12_ROOT_PARAMETER[5];
        parameters[0] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV };
        parameters[1] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV };
        parameters[2] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV, Descriptor = new() { ShaderRegister = 1 } };
        parameters[3] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_UAV };
        parameters[4] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_UAV, Descriptor = new() { ShaderRegister = 1 } };
        var description = new D3D12_ROOT_SIGNATURE_DESC { NumParameters = 5, pParameters = parameters };
        ID3DBlob* blob = null;
        ID3DBlob* error = null;
        ID3D12RootSignature* root = null;
        try
        {
            Check(SerializeRootSignature(&description, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1, &blob, &error),
                "Serialize bounced light root signature");
            var created = _device->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(), __uuidof<ID3D12RootSignature>(), (void**)&root);
            if (created.Value < 0) Release(root);
            Check(created, "Create bounced light root signature");
            return root;
        }
        finally
        {
            Release(error);
            Release(blob);
        }
    }

    private void WriteBouncedLight(ID3D12GraphicsCommandList* commands)
    {
        const D3D12_RESOURCE_STATES write = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
        // Every list finds buffers in the common state, and their first use changes it.
        ObserveUse(_bouncedSurface);
        ObserveUse(_bouncedProbes);
        ObserveUse(_bouncedResults);
        ObserveUse(_bouncedUpload);
        var upload = BouncedFrameOffset;
        var surface = _bouncedFrame!;
        if (!ReferenceEquals(surface, _bouncedUploaded))
        {
            var offset = upload + BouncedFrameStride - BouncedSurfaceBytes;
            MemoryMarshal.AsBytes(surface.Words.AsSpan()).CopyTo(new(_bouncedMapped + offset, BouncedSurfaceBytes));
            commands->CopyBufferRegion(_bouncedSurface, 0, _bouncedUpload, offset, (ulong)surface.Bytes);
            RecordTransition(commands, _bouncedSurface, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
            _bouncedRecorded = surface;
        }
        if (_bouncedEntries == 0)
            return;
        var address = _bouncedUpload->GetGPUVirtualAddress() + upload;
        commands->SetComputeRootSignature(_bouncedRoot);
        commands->SetComputeRootConstantBufferView(0, address);
        commands->SetComputeRootShaderResourceView(1, _bouncedSurface->GetGPUVirtualAddress());
        commands->SetComputeRootShaderResourceView(2, address + BouncedConstantBytes);
        commands->SetComputeRootUnorderedAccessView(3, _bouncedProbes->GetGPUVirtualAddress());
        commands->SetComputeRootUnorderedAccessView(4, _bouncedResults->GetGPUVirtualAddress());
        commands->SetPipelineState(_bouncedTrace);
        commands->Dispatch((uint)_bouncedEntries, 1, 1);
        // The second pass writes what the first one reads, and reads what it writes.
        var barrier = new D3D12_RESOURCE_BARRIER { Type = D3D12_RESOURCE_BARRIER_TYPE.D3D12_RESOURCE_BARRIER_TYPE_UAV };
        commands->ResourceBarrier(1, &barrier);
        _resourceDiagnostics?.Barrier();
        commands->SetPipelineState(_bouncedStore);
        commands->Dispatch((uint)(_bouncedEntries + 63) / 64, 1, 1);
        RecordTransition(commands, _bouncedProbes, write, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        commands->SetPipelineState(_pipeline);
    }

    /// <summary>Runs after every accepted submission. What a dropped list recorded never happened, so the next frame repeats it.</summary>
    private void PublishBouncedLight()
    {
        if (!_recordingBouncedLight)
            return;
        _bouncedUploaded = _bouncedRecorded ?? _bouncedUploaded;
        _bouncedSchedule!.Confirm();
    }

    /// <summary>Fills the constants and the probes of one block of ground descriptors. Without this light both read as zero.</summary>
    private void WriteBouncedDescriptors(D3D12_CPU_DESCRIPTOR_HANDLE handle, uint increment)
    {
        D3D12_CONSTANT_BUFFER_VIEW_DESC constants = default;
        if (_recordingBouncedLight)
            constants = new() { BufferLocation = _bouncedUpload->GetGPUVirtualAddress() + BouncedFrameOffset, SizeInBytes = BouncedConstantBytes };
        _device->CreateConstantBufferView(_recordingBouncedLight ? &constants : null, handle);
        handle.ptr += increment;
        var view = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS, ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_BUFFER,
            Shader4ComponentMapping = 5768, // Identity component mapping.
        };
        view.Buffer.NumElements = BouncedLightProbes.Slots * BouncedLightProbes.ProbeWords;
        view.Buffer.Flags = D3D12_BUFFER_SRV_FLAGS.D3D12_BUFFER_SRV_FLAG_RAW;
        _device->CreateShaderResourceView(_recordingBouncedLight ? _bouncedProbes : null, &view, handle);
    }

    private void ReleaseBouncedLight()
    {
        if (_bouncedMapped != null) _bouncedUpload->Unmap(0, null);
        ReleaseObservedResource(_bouncedUpload);
        ReleaseObservedResource(_bouncedSurface);
        ReleaseObservedResource(_bouncedResults);
        ReleaseObservedResource(_bouncedProbes);
        Release(_bouncedStore);
        Release(_bouncedTrace);
        Release(_bouncedRoot);
        _bouncedUpload = _bouncedSurface = _bouncedResults = _bouncedProbes = null;
        _bouncedMapped = null;
        _bouncedStore = _bouncedTrace = null;
        _bouncedRoot = null;
        _bouncedUploaded = _bouncedRecorded = null;
        _recordingBouncedLight = false;
    }
}
