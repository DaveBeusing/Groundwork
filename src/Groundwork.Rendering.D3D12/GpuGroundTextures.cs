using System.Numerics;
using Groundwork.Rendering.Textures;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

/// <summary>The texture array of the ground kinds and their constants. Both are immutable, and the device session keeps them
/// for the next renderer, so a return from orbit uploads nothing.</summary>
internal sealed unsafe partial class GpuDevice
{
    private const uint GroundConstantBytes = 512;
    private const uint GroundUploadTimeoutMilliseconds = 10_000;
    private ID3D12Resource* _groundLayers;
    private ID3D12Resource* _groundConstants;
    private int _groundTextureCount;
    // One bit for each texture with an outline for leaves.
    private uint _groundCutouts;
    internal nint GroundLayersForTests => (nint)_groundLayers;

    /// <summary>Uploads the set and waits for the copy. Runs once for each session, before its first frame.</summary>
    private void PrepareGroundTextures(GroundTextureSet? set)
    {
        if (set is null)
            return;
        _groundTextureCount = set.Textures.Length;
        for (var index = 0; index < set.Textures.Length; index++)
            if (set.Textures[index].Cutout) _groundCutouts |= 1u << index;
        // The session keeps one set for its life.
        if (_session?.RetainedGroundTextures is { } retained && retained != set)
            throw new InvalidOperationException("A device session shows one set of ground textures.");
        Span<nint> shared = stackalloc nint[2];
        if (_session?.TryAcquireAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.GroundTextures, shared) == true)
        {
            _groundLayers = (ID3D12Resource*)shared[0];
            _groundConstants = (ID3D12Resource*)shared[1];
            ObserveResource(_groundLayers, D3D12ResourceOwner.Texture);
            ObserveResource(_groundConstants, D3D12ResourceOwner.Texture);
            return;
        }

        var first = set.Textures[0].Texture;
        var description = Texture(first.Width, first.Height, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
            D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_NONE);
        description.DepthOrArraySize = (ushort)_groundTextureCount;
        description.MipLevels = (ushort)first.Mips.Length;
        _groundLayers = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, description,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
        ObserveResource(_groundLayers, D3D12ResourceOwner.Texture);
        _groundConstants = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD, Buffer(GroundConstantBytes),
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
        ObserveResource(_groundConstants, D3D12ResourceOwner.Texture);
        D3D12_RANGE unread = default;
        void* mapped = null;
        Check(_groundConstants->Map(0, &unread, &mapped), "Map ground constants");
        var constants = new Span<Vector4>(mapped, 3 * GroundTextureSet.MaximumTextures);
        constants.Clear();
        for (var kind = 0; kind < _groundTextureCount; kind++)
        {
            ref readonly var ground = ref set.Textures[kind];
            constants[kind] = new(ground.Tone, ground.Slope);
            constants[GroundTextureSet.MaximumTextures + kind] = new(ground.Structure, ground.Repeats, ground.Larger, ground.Scattered ? 1 : 0);
            // Rounding leaves a small mean, which would tilt all distant ground.
            var mean = ground.Texture.Payload.Slice(ground.Texture.Mips[^1].Offset, 3);
            constants[2 * GroundTextureSet.MaximumTextures + kind] = new(new Vector3(mean[0] - 128, mean[1] - 128, mean[2] - 128) / 127, ground.ReliefMeters);
        }
        _groundConstants->Unmap(0, null);
        UploadGroundTextures(set, description);
        _session?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.GroundTextures,
            [(nint)_groundLayers, (nint)_groundConstants]);
        if (_session is not null)
            _session.RetainedGroundTextures = set;
    }

    private void UploadGroundTextures(GroundTextureSet set, D3D12_RESOURCE_DESC description)
    {
        int mips = description.MipLevels, count = _groundTextureCount * mips;
        var footprints = stackalloc D3D12_PLACED_SUBRESOURCE_FOOTPRINT[count];
        ulong bytes = 0;
        _device->GetCopyableFootprints(&description, 0, (uint)count, 0, footprints, null, null, &bytes);
        ID3D12Resource* staging = null;
        ID3D12CommandAllocator* allocator = null;
        ID3D12GraphicsCommandList* commands = null;
        ID3D12Fence* fence = null;
        try
        {
            staging = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD, Buffer(bytes),
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            D3D12_RANGE unread = default;
            void* mapped = null;
            Check(staging->Map(0, &unread, &mapped), "Map ground textures");
            for (var kind = 0; kind < _groundTextureCount; kind++)
            {
                var texture = set.Textures[kind].Texture;
                for (var level = 0; level < mips; level++)
                {
                    var mip = texture.Mips[level];
                    ref readonly var target = ref footprints[kind * mips + level];
                    for (var row = 0; row < mip.Height; row++)
                        texture.Payload.Slice(mip.Offset + row * mip.RowBytes, mip.RowBytes).CopyTo(new Span<byte>(
                            (byte*)mapped + target.Offset + (ulong)row * target.Footprint.RowPitch, mip.RowBytes));
                }
            }
            staging->Unmap(0, null);

            Check(_device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
                __uuidof<ID3D12CommandAllocator>(), (void**)&allocator), "Create ground upload allocator");
            Check(_device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT, allocator, null,
                __uuidof<ID3D12GraphicsCommandList>(), (void**)&commands), "Create ground upload list");
            for (var index = 0; index < count; index++)
            {
                var source = new D3D12_TEXTURE_COPY_LOCATION
                {
                    pResource = staging, Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT,
                };
                source.PlacedFootprint = footprints[index];
                var target = new D3D12_TEXTURE_COPY_LOCATION
                {
                    pResource = _groundLayers, Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
                };
                target.SubresourceIndex = (uint)index;
                commands->CopyTextureRegion(&target, 0, 0, 0, &source, null);
            }
            Transition(commands, _groundLayers, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
            Check(commands->Close(), "Close ground upload list");
            Check(_device->CreateFence(0, D3D12_FENCE_FLAGS.D3D12_FENCE_FLAG_NONE, __uuidof<ID3D12Fence>(), (void**)&fence),
                "Create ground upload fence");
            using var copied = new ManualResetEvent(false);
            Check(fence->SetEventOnCompletion(1, (HANDLE)copied.SafeWaitHandle.DangerousGetHandle()), "Watch ground upload");
            var list = (ID3D12CommandList*)commands;
            _queue->ExecuteCommandLists(1, &list);
            var signalled = _queue->Signal(fence, 1);
            // The copy still reads the staging memory until the fence passes or the device is gone.
            if (signalled.Value < 0 || !copied.WaitOne((int)GroundUploadTimeoutMilliseconds))
            {
                if (!IsRemoved)
                {
                    staging = null;
                    allocator = null;
                    commands = null;
                    fence = null;
                    _groundLayers->AddRef();
                }
                Check(signalled, "Signal ground upload");
                throw new TimeoutException("The ground textures did not reach the device in time.");
            }
            Check(_device->GetDeviceRemovedReason(), "Upload ground textures");
        }
        finally
        {
            Release(fence);
            Release(commands);
            Release(allocator);
            Release(staging);
        }
    }

    // Both descriptors follow the snow constants of each block. Null views read as zero and keep the table complete.
    private void WriteGroundDescriptors(D3D12_CPU_DESCRIPTOR_HANDLE handle, uint increment)
    {
        WriteGroundLayers(handle);
        handle.ptr += increment;
        if (_groundConstants == null)
        {
            _device->CreateConstantBufferView(null, handle);
            return;
        }
        var constants = new D3D12_CONSTANT_BUFFER_VIEW_DESC
        {
            BufferLocation = _groundConstants->GetGPUVirtualAddress(), SizeInBytes = GroundConstantBytes,
        };
        _device->CreateConstantBufferView(&constants, handle);
        ObserveUse(_groundLayers);
        ObserveUse(_groundConstants);
    }

    private void WriteGroundLayers(D3D12_CPU_DESCRIPTOR_HANDLE handle)
    {
        var view = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, Shader4ComponentMapping = 5768, // Identity component mapping.
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2DARRAY,
        };
        view.Texture2DArray.MipLevels = _groundLayers == null ? 1 : uint.MaxValue;
        view.Texture2DArray.ArraySize = (uint)Math.Max(_groundTextureCount, 1);
        _device->CreateShaderResourceView(_groundLayers, &view, handle);
    }

    // Ground lies at a flat angle to the eye, where filters without a direction blur it.
    private static D3D12_STATIC_SAMPLER_DESC GroundSampler() => new()
    {
        Filter = D3D12_FILTER.D3D12_FILTER_ANISOTROPIC,
        AddressU = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_WRAP,
        AddressV = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_WRAP,
        AddressW = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_WRAP,
        ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_ALWAYS,
        MaxAnisotropy = 4, MaxLOD = float.MaxValue, RegisterSpace = 2,
        ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
    };

    private Vector4[]? _groundConstantsForTests;

    /// <summary>Scatters all kinds or none, so that one device can compare both. Needs an idle queue.</summary>
    /// <param name="repeats">Zero keeps the size of the textures. Others set it for all kinds, with a copy that is 16 times larger.</param>
    /// <param name="reliefMeters">Null keeps the relief of the textures.</param>
    internal void ScatterGroundForTests(bool scattered, int repeats = 0, float? reliefMeters = null)
    {
        if (_groundConstants == null)
            return;
        D3D12_RANGE unread = default;
        void* mapped = null;
        Check(_groundConstants->Map(0, &unread, &mapped), "Map ground constants");
        const int count = GroundTextureSet.MaximumTextures;
        var constants = new Span<Vector4>(mapped, 3 * count);
        _groundConstantsForTests ??= constants.ToArray();
        for (var kind = 0; kind < GroundTextureSet.Count; kind++)
        {
            var shape = _groundConstantsForTests[count + kind];
            constants[count + kind] = new(shape.X, repeats > 0 ? repeats : shape.Y, repeats > 0 ? 16 : shape.Z, scattered ? 1 : 0);
            constants[2 * count + kind].W = reliefMeters ?? _groundConstantsForTests[2 * count + kind].W;
        }
        _groundConstants->Unmap(0, null);
    }

    private void ReleaseGroundTextures()
    {
        ReleaseObservedResource(_groundLayers);
        ReleaseObservedResource(_groundConstants);
        _groundLayers = _groundConstants = null;
    }
}
