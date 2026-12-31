using Groundwork.Rendering.Passes;
using Groundwork.Rendering.Textures;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal readonly record struct GpuTextureRequirements(int PayloadBytes, int StagingBytes,
    long TextureAllocationBytes, long StagingAllocationBytes, int SourceMip, int MipCount = 1);

internal readonly record struct GpuTextureIdentity(long Device, ulong RendererEpoch, int Slot, ulong Generation);

internal readonly record struct GpuFrameTextureImport(RenderResourceFormat Format, int Width, int Height, int MipLevels = 1);

internal readonly record struct GpuTextureStatistics(long NativeBytes, long StagingBytes, long NativePeakBytes,
    ulong UploadedBytes);

internal enum GpuTexturePreparationStep { Pipeline, Destination, Close }

internal sealed unsafe partial class GpuDevice
{
    internal const int MaxTextureSlots = 32;
    internal const int MaxTextureCopyBytes = 2 * 1024 * 1024;
    private const uint ShadowDescriptors = 2;
    // Slot two is permanently reserved for the untextured fallback.
    private const uint FirstTextureDescriptor = ShadowDescriptors + 1;
    private const int TextureOutOfMemory = unchecked((int)0x8007000E);
    private const int TextureUnsupported = unchecked((int)0x887A0004);
    private static long _nextTextureDeviceId;
    private long _textureDeviceId;
    private ulong _textureGeneration;
    private TextureEntry?[]? _textureSlots;
    private int _pendingTextureSlot = -1;
    private Frame? _textureCopyContext;
    private ulong _textureCopyFence;
    private D3D12TextureCopyQualification.Hold? _textureQualificationHold;
    private ID3D12Resource* _textureStaging;
    private ID3D12RootSignature* _textureRoot;
    private ID3D12PipelineState* _texturePipeline;
    private ID3D12PipelineState* _textureNormalPipeline;
    private ID3D12PipelineState* _textureShadowPipeline;
    private ID3D12PipelineState* _textureShadowNormalPipeline;
    private GpuTextureIdentity _frameTexture;

    internal GpuTextureStatistics TextureStatistics { get; private set; }
    private bool MipTailsEnabled => PropMipTailPreview || TerrainMipTailPreview;
    internal bool HasTextureCopy => _pendingTextureSlot >= 0;
    internal Func<GpuTexturePreparationStep, int?>? TexturePreparationFailureForTests;
    internal bool DisableUnalignedBlockTexturesForTests;

    internal bool TryGetTextureRequirements(CookedTexture texture, out GpuTextureRequirements requirements) =>
        TryGetTextureRequirements(texture, 0, out requirements);

    internal bool TryGetTextureRequirements(CookedTexture texture, int sourceMip, out GpuTextureRequirements requirements) =>
        TryDescribeTexture(texture, sourceMip, out requirements, out _, out _, out _, out _);

    internal bool TryGetTextureTierRequirements(CookedTexture texture, int requestedMip,
        in D3D12TextureReservation reservation, out GpuTextureRequirements requirements, bool mipTail = false)
    {
        if (mipTail && !MipTailsEnabled) { requirements = default; return false; }
        // A smaller cooked BC1 mip can be illegal as a native resource's top level.
        // Search toward finer tiers and accept only one that fits the issued credit.
        for (var mip = Math.Min(requestedMip, texture.Mips.Length - 1); mip >= 0; mip--)
        {
            if (TryDescribeTexture(texture, mip, out requirements, out _, out _, out _, out _,
                    mipTail ? texture.Mips.Length - mip : 1) &&
                requirements.PayloadBytes <= reservation.PayloadBytes &&
                requirements.StagingAllocationBytes <= reservation.StagingBytes &&
                requirements.TextureAllocationBytes <= reservation.NativeBytes)
                return true;
        }

        requirements = default;
        return false;
    }

    private bool TryDescribeTexture(CookedTexture texture, int sourceMip, out GpuTextureRequirements requirements,
        out D3D12_RESOURCE_DESC description, out D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint,
        out uint rows, out GpuFrameTextureImport import, int mipCount = 1)
    {
        if (mipCount != 1) return TryDescribeTextureTail(texture, sourceMip, mipCount, out requirements,
            out description, out footprint, out rows, out import);
        ArgumentNullException.ThrowIfNull(texture);
        requirements = default;
        description = default;
        footprint = default;
        rows = 0;
        import = default;
        if (_device == null || (uint)sourceMip >= (uint)texture.Mips.Length)
            return false;

        var (format, portableFormat) = (texture.Format, texture.ColorSpace) switch
        {
            (TextureFormat.Rgba8, TextureColorSpace.Linear) => (DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, RenderResourceFormat.Rgba8Unorm),
            (TextureFormat.Rgba8, TextureColorSpace.Srgb) => (DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM_SRGB, RenderResourceFormat.Rgba8UnormSrgb),
            (TextureFormat.Bc1, TextureColorSpace.Linear) => (DXGI_FORMAT.DXGI_FORMAT_BC1_UNORM, RenderResourceFormat.Bc1Unorm),
            (TextureFormat.Bc1, TextureColorSpace.Srgb) => (DXGI_FORMAT.DXGI_FORMAT_BC1_UNORM_SRGB, RenderResourceFormat.Bc1UnormSrgb),
            _ => default,
        };
        var mip = texture.Mips[sourceMip];
        if (format == DXGI_FORMAT.DXGI_FORMAT_UNKNOWN || mip.Width is < 1 or > RenderPlanLimits.TextureDimension ||
            mip.Height is < 1 or > RenderPlanLimits.TextureDimension || mip.Offset < 0 ||
            texture.Semantic is not (TextureSemantic.Color or TextureSemantic.Data or TextureSemantic.Normal) ||
            texture.ColorSpace == TextureColorSpace.Srgb && texture.Semantic != TextureSemantic.Color)
            return false;
        var bc1 = texture.Format == TextureFormat.Bc1;
        if (bc1 && !IsLegalBc1LevelZero(mip.Width, mip.Height, false) && !SupportsUnalignedBlockTexture())
            return false;
        var expectedRows = bc1 ? (mip.Height + 3) / 4 : mip.Height;
        var expectedRowBytes = bc1 ? ((mip.Width + 3) / 4) * 8 : mip.Width * 4;
        if (mip.RowBytes != expectedRowBytes || mip.ByteLength != (long)expectedRows * expectedRowBytes ||
            mip.ByteLength > texture.Payload.Length - mip.Offset || mip.ByteLength > MaxTextureCopyBytes)
            return false;

        var support = new D3D12_FEATURE_DATA_FORMAT_SUPPORT { Format = format };
        const D3D12_FORMAT_SUPPORT1 required =
            D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_TEXTURE2D |
            D3D12_FORMAT_SUPPORT1.D3D12_FORMAT_SUPPORT1_SHADER_SAMPLE;
        if (_device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_FORMAT_SUPPORT, &support, (uint)sizeof(D3D12_FEATURE_DATA_FORMAT_SUPPORT)).Value < 0 ||
            (support.Support1 & required) != required)
            return false;

        var desc = Texture(mip.Width, mip.Height, format, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_NONE);
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT layout = default;
        uint rowCount = 0;
        ulong rowBytes = 0;
        ulong stagingBytes = 0;
        _device->GetCopyableFootprints(&desc, 0, 1, 0, &layout, &rowCount, &rowBytes, &stagingBytes);
        if (stagingBytes is 0 or > MaxTextureCopyBytes || layout.Offset != 0 || rowCount != expectedRows ||
            rowBytes != (ulong)expectedRowBytes || layout.Footprint.RowPitch < rowBytes ||
            (rowCount - 1UL) * layout.Footprint.RowPitch + rowBytes > stagingBytes)
            return false;
        var stageDesc = Buffer(stagingBytes);
        var textureAllocation = _device->GetResourceAllocationInfo(1, 1, &desc).SizeInBytes;
        var stagingAllocation = _device->GetResourceAllocationInfo(1, 1, &stageDesc).SizeInBytes;
        if (textureAllocation is 0 or > long.MaxValue || stagingAllocation is 0 or > long.MaxValue)
            return false;

        requirements = new(mip.ByteLength, (int)stagingBytes, (long)textureAllocation, (long)stagingAllocation, sourceMip);
        footprint = layout;
        description = desc;
        rows = rowCount;
        import = new(portableFormat, mip.Width, mip.Height);
        return true;
    }

    private bool TryDescribeTextureTail(CookedTexture texture, int sourceMip, int mipCount,
        out GpuTextureRequirements requirements, out D3D12_RESOURCE_DESC description,
        out D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint, out uint rows, out GpuFrameTextureImport import)
    {
        requirements = default; description = default; footprint = default; rows = 0; import = default;
        if (texture is null || mipCount is < 2 or > 31 || (uint)sourceMip >= (uint)texture.Mips.Length ||
            mipCount != texture.Mips.Length - sourceMip || !MipTailsEnabled ||
            !TryDescribeTexture(texture, sourceMip, out var first, out var desc, out _, out _, out var firstImport))
            return false;
        if (mipCount > System.Numerics.BitOperations.Log2((uint)Math.Max(desc.Width, desc.Height)) + 1) return false;
        desc.MipLevels = (ushort)mipCount;
        Span<D3D12_PLACED_SUBRESOURCE_FOOTPRINT> layouts = stackalloc D3D12_PLACED_SUBRESOURCE_FOOTPRINT[31];
        Span<uint> counts = stackalloc uint[31];
        Span<ulong> rowBytes = stackalloc ulong[31];
        ulong stagingBytes = 0;
        fixed (D3D12_PLACED_SUBRESOURCE_FOOTPRINT* l = layouts)
        fixed (uint* c = counts)
        fixed (ulong* b = rowBytes)
            _device->GetCopyableFootprints(&desc, 0, (uint)mipCount, 0, l, c, b, &stagingBytes);
        if (stagingBytes is 0 or > MaxTextureCopyBytes) return false;
        long payload = 0; ulong precedingEnd = 0;
        bool blocks = texture.Format == TextureFormat.Bc1;
        for (int level = 0; level < mipCount; level++)
        {
            var mip = texture.Mips[sourceMip + level]; var layout = layouts[level];
            int expectedWidth = Math.Max(1, texture.Mips[sourceMip].Width >> level);
            int expectedHeight = Math.Max(1, texture.Mips[sourceMip].Height >> level);
            int expectedRows = blocks ? (mip.Height + 3) / 4 : mip.Height;
            int expectedBytes = blocks ? ((mip.Width + 3) / 4) * 8 : mip.Width * 4;
            if (mip.Width != expectedWidth || mip.Height != expectedHeight || mip.Offset < 0 ||
                mip.RowBytes != expectedBytes || mip.ByteLength != (long)expectedRows * expectedBytes ||
                mip.Offset > texture.Payload.Length || mip.ByteLength > texture.Payload.Length - mip.Offset ||
                counts[level] != expectedRows || rowBytes[level] != (ulong)expectedBytes ||
                layout.Offset < precedingEnd || layout.Offset > stagingBytes || layout.Offset % 512 != 0 ||
                layout.Footprint.Width != (uint)(blocks ? (mip.Width + 3) & ~3 : mip.Width) ||
                layout.Footprint.Height != (uint)(blocks ? (mip.Height + 3) & ~3 : mip.Height) ||
                layout.Footprint.Depth != 1 || layout.Footprint.Format != desc.Format ||
                layout.Footprint.RowPitch < expectedBytes || layout.Footprint.RowPitch > MaxTextureCopyBytes ||
                layout.Footprint.RowPitch % 256 != 0)
                return false;
            ulong end = layout.Offset + (counts[level] - 1UL) * layout.Footprint.RowPitch + rowBytes[level];
            if (end > stagingBytes) return false;
            precedingEnd = end; payload += mip.ByteLength;
            if (payload > MaxTextureCopyBytes) return false;
        }
        var staging = Buffer(stagingBytes);
        ulong nativeBytes = _device->GetResourceAllocationInfo(1, 1, &desc).SizeInBytes;
        ulong uploadBytes = _device->GetResourceAllocationInfo(1, 1, &staging).SizeInBytes;
        if (nativeBytes is 0 or > long.MaxValue || uploadBytes is 0 or > long.MaxValue) return false;
        requirements = first with { PayloadBytes = (int)payload, StagingBytes = (int)stagingBytes,
            TextureAllocationBytes = (long)nativeBytes, StagingAllocationBytes = (long)uploadBytes, MipCount = mipCount };
        description = desc; footprint = layouts[0]; rows = counts[0];
        import = firstImport with { MipLevels = mipCount };
        return true;
    }

    private void FillTextureTailUpload(ID3D12Resource* staging, CookedTexture texture,
        GpuTextureRequirements requirements, D3D12_RESOURCE_DESC description)
    {
        Span<D3D12_PLACED_SUBRESOURCE_FOOTPRINT> layouts = stackalloc D3D12_PLACED_SUBRESOURCE_FOOTPRINT[31];
        fixed (D3D12_PLACED_SUBRESOURCE_FOOTPRINT* pointer = layouts)
            _device->GetCopyableFootprints(&description, 0, (uint)requirements.MipCount, 0, pointer, null, null, null);
        void* mapped = null; var unread = default(D3D12_RANGE);
        Check(staging->Map(0, &unread, &mapped), "Map mip-tail upload");
        try
        {
            for (int level = 0; level < requirements.MipCount; level++)
            {
                var mip = texture.Mips[requirements.SourceMip + level]; var layout = layouts[level];
                int count = mip.ByteLength / mip.RowBytes;
                for (int row = 0; row < count; row++)
                    texture.Payload.Slice(mip.Offset + row * mip.RowBytes, mip.RowBytes).CopyTo(
                        new Span<byte>((byte*)mapped + layout.Offset + (ulong)row * layout.Footprint.RowPitch, mip.RowBytes));
            }
        }
        finally
        {
            var written = new D3D12_RANGE { End = (nuint)requirements.StagingBytes };
            staging->Unmap(0, &written);
        }
    }

    private bool SupportsUnalignedBlockTexture()
    {
        if (DisableUnalignedBlockTexturesForTests)
            return false;
        var options = new D3D12_FEATURE_DATA_D3D12_OPTIONS8();
        return _device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_D3D12_OPTIONS8,
            &options, (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS8)).Value >= 0 &&
            options.UnalignedBlockTexturesSupported;
    }

    internal static bool IsLegalBc1LevelZero(int width, int height, bool supportsUnaligned) =>
        width > 0 && height > 0 && (supportsUnaligned || ((width | height) & 3) == 0);

    internal bool TrySubmitTexture(CookedTexture texture, ulong rendererEpoch, in GpuTextureRequirements reserved,
        out GpuTextureIdentity identity, Func<bool>? authorize = null,
        D3D12TextureCopyQualification.Hold? qualification = null, bool qualificationRequired = false)
    {
        identity = default;
        if (rendererEpoch == 0 || HasTextureCopy || !IsIdle || reserved.MipCount > 1 && !MipTailsEnabled ||
            !TryDescribeTexture(texture, reserved.SourceMip, out var actual, out var description, out var footprint,
                out var rows, out var import, reserved.MipCount) ||
            reserved != actual)
            return false;

        var slots = _textureSlots ??= new TextureEntry[MaxTextureSlots];
        var slot = Array.IndexOf(slots, null);
        if (slot < 0)
            return false;
        if (_textureDeviceId == 0)
            _textureDeviceId = Interlocked.Increment(ref _nextTextureDeviceId);
        var candidate = new GpuTextureIdentity(_textureDeviceId, rendererEpoch, slot, checked(++_textureGeneration));
        ID3D12Resource* staging = null;
        ID3D12Resource* destination = null;
        var descriptorWritten = false;
        try
        {
            Frame context;
            try
            {
                EnsureTexturePipeline();
                context = EnsureTextureCopyContext();
                staging = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD, Buffer((ulong)actual.StagingBytes),
                    D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
                ObserveResource(staging, D3D12ResourceOwner.TextureStaging, (ulong)actual.StagingAllocationBytes);
                ObserveTextureAllocationPeak(actual.StagingAllocationBytes);
                Check(TexturePreparationFailureForTests?.Invoke(GpuTexturePreparationStep.Destination) ?? 0,
                    "Prepare texture destination");
                destination = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, description,
                    D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
                ObserveResource(destination, D3D12ResourceOwner.Texture, (ulong)actual.TextureAllocationBytes);
                ObserveTextureAllocationPeak(actual.StagingAllocationBytes + actual.TextureAllocationBytes);
                if (actual.MipCount == 1)
                    FillTextureUpload(staging, texture, actual.SourceMip, footprint.Footprint.RowPitch, rows);
                else FillTextureTailUpload(staging, texture, actual, description);
            }
            catch (GpuNativeException error) when (error.HResult is (TextureOutOfMemory or TextureUnsupported) &&
                !IsRemoved && IsIdle)
            {
                // Allocation and feature exhaustion here affect only the optional ticket.
                return false;
            }
            WriteTextureSrv(destination, description.Format, (uint)slot + FirstTextureDescriptor, actual.MipCount);
            descriptorWritten = true;
            var entry = new TextureEntry(candidate, destination, import, actual.TextureAllocationBytes);

            if (!TryRecordTextureCopy(context, staging, destination, footprint, description, actual.MipCount) || authorize?.Invoke() == false)
                return false;

            if (qualification?.TryEnqueue(this) == true)
                _textureQualificationHold = qualification;
            else if (qualificationRequired)
                return false;
            var retire = BeginQueueWork();
            _resourceDiagnostics?.BeginTextureCopy(retire, (nint)staging, (nint)destination);
            slots[slot] = entry;
            _pendingTextureSlot = slot;
            _textureStaging = staging;
            destination = staging = null;
            var nativeBytes = TextureStatistics.NativeBytes + actual.TextureAllocationBytes;
            TextureStatistics = new(nativeBytes, actual.StagingAllocationBytes,
                TextureStatistics.NativePeakBytes,
                TextureStatistics.UploadedBytes + (ulong)actual.PayloadBytes);
            var commands = (ID3D12CommandList*)context.Commands;
            _queue->ExecuteCommandLists(1, &commands);
            Check(SignalQueueWork(retire), "Signal texture copy");
            _resourceDiagnostics?.SignalTextureCopy(retire);
            _textureCopyFence = retire;
            identity = candidate;
            return true;
        }
        finally
        {
            if (descriptorWritten && destination != null)
                WriteTextureSrv(null, description.Format, (uint)slot + FirstTextureDescriptor);
            ReleaseObservedResource(destination);
            ReleaseObservedResource(staging);
        }
    }

    private bool TryRecordTextureCopy(Frame context, ID3D12Resource* staging, ID3D12Resource* destination,
        D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint, D3D12_RESOURCE_DESC description, int mipCount)
    {
        try
        {
            Check(context.Allocator->Reset(), "Reset texture copy allocator");
            Check(context.Commands->Reset(context.Allocator, null), "Reset texture copy command list");
            var source = new D3D12_TEXTURE_COPY_LOCATION
            {
                pResource = staging,
                Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT
            };
            source.PlacedFootprint = footprint;
            var target = new D3D12_TEXTURE_COPY_LOCATION
            {
                pResource = destination,
                Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX
            };
            Span<D3D12_PLACED_SUBRESOURCE_FOOTPRINT> layouts = stackalloc D3D12_PLACED_SUBRESOURCE_FOOTPRINT[31];
            fixed (D3D12_PLACED_SUBRESOURCE_FOOTPRINT* pointer = layouts)
                _device->GetCopyableFootprints(&description, 0, (uint)mipCount, 0, pointer, null, null, null);
            for (int level = 0; level < mipCount; level++)
            {
                source.PlacedFootprint = layouts[level];
                target.SubresourceIndex = (uint)level;
                context.Commands->CopyTextureRegion(&target, 0, 0, 0, &source, null);
            }
            Transition(context.Commands, destination, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
            var failure = TexturePreparationFailureForTests?.Invoke(GpuTexturePreparationStep.Close);
            Check(failure is { } injected ? new(injected) : context.Commands->Close(), "Close texture copy command list");
            return true;
        }
        catch (GpuNativeException error) when (error.HResult == TextureOutOfMemory && !IsRemoved && IsIdle)
        {
            // D3D12 cannot reset a command list after Close fails. The whole
            // dedicated copy context is private and has never submitted this list.
            _textureCopyContext = null;
            context.Dispose();
            return false;
        }
    }

    private void ObserveTextureAllocationPeak(long candidateBytes)
    {
        TextureStatistics = TextureStatistics with
        {
            NativePeakBytes = Math.Max(TextureStatistics.NativePeakBytes, TextureStatistics.NativeBytes + candidateBytes)
        };
    }

    private Frame EnsureTextureCopyContext()
    {
        if (_textureCopyContext is { } context)
            return context;

        var created = new Frame();
        try
        {
            created.Initialize(_device);
            _textureCopyContext = created;
            return created;
        }
        catch
        {
            created.Dispose();
            throw;
        }
    }

    private static void FillTextureUpload(ID3D12Resource* staging, CookedTexture texture, int sourceMip, uint rowPitch, uint rows)
    {
        void* mapped = null;
        var unread = default(D3D12_RANGE);
        Check(staging->Map(0, &unread, &mapped), "Map texture upload");
        var mip = texture.Mips[sourceMip];
        try
        {
            for (var row = 0; row < rows; row++)
                texture.Payload.Slice(mip.Offset + row * mip.RowBytes, mip.RowBytes)
                    .CopyTo(new Span<byte>((byte*)mapped + row * rowPitch, mip.RowBytes));
        }
        finally
        {
            var written = new D3D12_RANGE { End = (nuint)((rows - 1UL) * rowPitch + (uint)mip.RowBytes) };
            staging->Unmap(0, &written);
        }
    }

    internal bool TryRetireTextureCopy(out GpuTextureIdentity identity)
    {
        identity = default;
        if (!HasTextureCopy || _textureCopyFence == 0)
            return false;
        var completed = ReadCompletedValue();
        if (completed == ulong.MaxValue)
            throw new GpuNativeException("Read texture copy fence after device removal", RemovedReason);
        if (!_retirement.CanReuse(completed, _textureCopyFence))
            return false;
        SettleTextureQualification();
        var entry = _textureSlots![_pendingTextureSlot]!;
        identity = entry.Identity;
        entry.Ready = true;
        ReleaseObservedResource(_textureStaging);
        _textureStaging = null;
        _pendingTextureSlot = -1;
        _textureCopyFence = 0;
        TextureStatistics = TextureStatistics with { StagingBytes = 0 };
        return true;
    }

    internal bool TryReleaseTexture(GpuTextureIdentity identity)
    {
        if (FindTexture(identity) is not { Ready: true } entry || !IsIdle)
            return false;
        // The shared queue includes all accepted draws and the distinct post-Present signal.
        WriteTextureSrv(null, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, (uint)identity.Slot + FirstTextureDescriptor);
        ReleaseObservedResource(entry.Resource);
        _textureSlots![identity.Slot] = null;
        TextureStatistics = TextureStatistics with { NativeBytes = TextureStatistics.NativeBytes - entry.AllocationBytes };
        if (_frameTexture == identity)
            _frameTexture = default;
        return true;
    }

    internal bool SetFrameTexture(GpuTextureIdentity binding, ulong rendererEpoch)
    {
        var canBind = binding.RendererEpoch == rendererEpoch && FindTexture(binding) is { Ready: true };
        _frameTexture = canBind ? binding : default;
        return canBind;
    }

    private GpuFrameTextureImport FrameTextureImport() =>
        FindTexture(_frameTexture) is { Ready: true } entry ? entry.Import : default;

    private TextureEntry? FindTexture(GpuTextureIdentity binding) =>
        binding.Device != 0 && binding.Device == _textureDeviceId && _textureSlots is { } slots &&
        (uint)binding.Slot < (uint)slots.Length && slots[binding.Slot] is { } entry && entry.Identity == binding
            ? entry : null;

    private void EnsureTexturePipeline()
    {
        if (_textureRoot != null)
            return;
        EnsureFrameSrv();
        try
        {
            _textureRoot = CreateFrameRoot(60, texture: true, snowGround: true);
            _texturePipeline = CreateFramePipeline(_textureRoot, sky: false, texture: true);
            Check(TexturePreparationFailureForTests?.Invoke(GpuTexturePreparationStep.Pipeline) ?? 0,
                "Prepare texture pipeline");
            _textureNormalPipeline = CreateFramePipeline(_textureRoot, sky: false, normals: true, texture: true);
            _textureShadowPipeline = CreateFramePipeline(_textureRoot, sky: false, shadow: true, texture: true);
            _textureShadowNormalPipeline = CreateFramePipeline(_textureRoot, sky: false, normals: true, shadow: true, texture: true);
        }
        catch
        {
            ReleaseTexturePipelines();
            throw;
        }
    }

    private void EnsureFrameSrv()
    {
        if (_shadowSrv != null)
            return;
        var description = new D3D12_DESCRIPTOR_HEAP_DESC
        {
            Type = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,
            NumDescriptors = SnowGroundFirstDescriptor + (uint)_frames.Length * SnowGroundSceneSlots * SnowGroundDescriptorCount,
            Flags = D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,
        };
        ID3D12DescriptorHeap* heap = null;
        Check(_device->CreateDescriptorHeap(&description, __uuidof<ID3D12DescriptorHeap>(), (void**)&heap), "Create frame SRV heap");
        description.NumDescriptors = SnowGroundDescriptorOffset;
        description.Flags = D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_NONE;
        ID3D12DescriptorHeap* source = null;
        try
        {
            Check(_device->CreateDescriptorHeap(&description, __uuidof<ID3D12DescriptorHeap>(), (void**)&source), "Create terrain descriptor source heap");
        }
        catch
        {
            Release(source);
            Release(heap);
            throw;
        }
        _shadowSrv = heap;
        _snowGroundSource = source;
        for (uint i = 0; i < ShadowDescriptors; i++)
            WriteTextureSrv(null, DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT, i);
        for (uint i = ShadowDescriptors; i < FirstTextureDescriptor + MaxTextureSlots; i++)
            WriteTextureSrv(null, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, i);
    }

    private void WriteTextureSrv(ID3D12Resource* texture, DXGI_FORMAT format, uint index, int mipCount = 1)
    {
        var view = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = format,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
            Shader4ComponentMapping = 5768, // Identity component mapping.
        };
        view.Texture2D.MipLevels = (uint)mipCount;
        var handle = _shadowSrv->GetCPUDescriptorHandleForHeapStart();
        handle.ptr += index * _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        _device->CreateShaderResourceView(texture, &view, handle);
        if (index < SnowGroundDescriptorOffset)
        {
            handle = _snowGroundSource->GetCPUDescriptorHandleForHeapStart();
            handle.ptr += index * _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
            _device->CreateShaderResourceView(texture, &view, handle);
        }
    }

    private D3D12_GPU_DESCRIPTOR_HANDLE TextureGpuDescriptor(int index)
    {
        var handle = _shadowSrv->GetGPUDescriptorHandleForHeapStart();
        handle.ptr += ((uint)index + FirstTextureDescriptor) *
            _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        return handle;
    }

    private void ReleaseTextures()
    {
        SettleTextureQualification();
        _textureCopyContext?.Dispose();
        _textureCopyContext = null;
        ReleaseObservedResource(_textureStaging);
        _textureStaging = null;
        if (_textureSlots is { } slots)
            foreach (var slot in slots)
                if (slot is not null)
                    ReleaseObservedResource(slot.Resource);
        _textureSlots = null;
        _pendingTextureSlot = -1;
        _textureCopyFence = 0;
        _frameTexture = default;
        ReleaseTexturePipelines();
        TextureStatistics = TextureStatistics with { NativeBytes = 0, StagingBytes = 0 };
    }

    internal void ConfirmTextureQualificationSubmission(D3D12TextureCopyQualification.Hold hold)
    {
        if (ReferenceEquals(_textureQualificationHold, hold))
            hold.MarkSubmitted(this, _textureCopyFence);
    }

    private void SettleTextureQualification()
    {
        _textureQualificationHold?.SettleNative(this);
        _textureQualificationHold = null;
    }

    private void ReleaseTexturePipelines()
    {
        Release(_textureShadowNormalPipeline);
        Release(_textureShadowPipeline);
        Release(_textureNormalPipeline);
        Release(_texturePipeline);
        Release(_textureRoot);
        _textureShadowNormalPipeline = _textureShadowPipeline = _textureNormalPipeline = _texturePipeline = null;
        _textureRoot = null;
    }

    private sealed class TextureEntry(GpuTextureIdentity identity, ID3D12Resource* resource,
        GpuFrameTextureImport import, long allocationBytes)
    {
        internal readonly GpuTextureIdentity Identity = identity;
        internal readonly ID3D12Resource* Resource = resource;
        internal readonly GpuFrameTextureImport Import = import;
        internal readonly long AllocationBytes = allocationBytes;
        internal bool Ready;
    }
}
