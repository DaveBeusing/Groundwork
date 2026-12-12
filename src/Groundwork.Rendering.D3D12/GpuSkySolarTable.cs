using System.Numerics;
using System.Security.Cryptography;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

// Integrated diagnostic of the compressed scattering payload and its shared native storage.
internal sealed unsafe partial class GpuDevice
{
    private const string AtlasPayload = "B3A459275741A702787F1E25428FEE3EB3793783EB5F4904782FCC37953BD086";
    private const string AtlasProfile = "ScatteringAtlas/PackedInteriorTerminal2D/H12/V28/S32/A16/R4096/R4208/H40/H14/Haze1-1.35/Solar256RG16F";
    private const int AtlasPackedIndex = 0;
    private const int AtlasMaskIndex = 4;
    private const int AtlasSolarDepthIndex = 5;
    private const int AtlasResourceCount = AtlasSolarDepthIndex + 1;
    private const int AtlasPackedBytes = 813896;
    private const int AtlasMaskBytes = 172032;
    private const ulong AtlasExplicitByteLimit = D3D12SharedSkyTable.ExplicitByteLimit;
    private static readonly string[] AtlasResourceNames =
        ["scattering-atlas-hybrid-sparse.bin", "scattering-atlas-hybrid-terminal.rgb9e5",
         "scattering-atlas-hybrid-terminal.rg8", "depth.rg16f", "guard.bits", "solar-depth.rg16f"];

    private static readonly string[] AtlasMemberHashes =
        ["F323E894E3F1159092BD1B24473E0765653004A98A99A95284E1D8F46EBA2C0D",
         "DBE88EDADC3B88DD9A414A8D36D414E20F4F9F84CC5094E81CC819EA0153A2A1",
         "B7DC4A6E5A993F24D2A87E0963ACE10ED78C5F9F99F234D6E2C35403F6EC8346",
         "DB0C981124D121BAD9B8809938285C57B8790B4065CCC733D2D19C97AC95C6CD",
         "ACCDC4CF63703F2A398DF6E03E60AE872D02DAE988F93C0A023D511CB1B0BAC5",
         "B471A93B5245DC26F7BE153448A7D656AD47AAFEA82C8F6C5E1360D750DF0DEA"];
    private readonly nint[] _skyAtlasResources = new nint[AtlasResourceCount];
    private readonly D3D12_PLACED_SUBRESOURCE_FOOTPRINT[] _skyAtlasCopies = new D3D12_PLACED_SUBRESOURCE_FOOTPRINT[AtlasResourceCount];
    private D3D12SharedSkyTable? _sharedSkyAtlas;
    private bool _ownsSkyAtlasUpload;
    private ulong _deferredSkyAtlasBytes;
    private ID3D12RootSignature* _skySolarRoot;
    private ID3D12PipelineState* _skySolarPipeline;
    private ID3D12DescriptorHeap* _skySolarDescriptors;
    private ID3D12Resource* _skySolarUpload;
    private ulong _skySolarUploadFence;
    private int _skyAtlasNextUpload;
    private int _skyAtlasStaged = -1;
    private bool _recordedSolarUpload;
    private bool _recordedSkySolarTable;
    private bool _skySolarTableUnavailable;
    private bool _skySolarPipelineUnavailable;
    internal bool SkySolarTableEnabledForTests { get; }
    internal ulong SkySolarTableDrawsForTests { get; private set; }
    internal ReadOnlySpan<nint> AtlasResourcesForTests => _skyAtlasResources;
    internal nint AtlasStagingForTests => (nint)_skySolarUpload;
    internal nint AtlasSolarPipelineForTests => (nint)_skySolarPipeline;
    internal nint AtlasSolarRootForTests => (nint)_skySolarRoot;
    internal static ulong SharedAtlasBytesForTests(nint device) =>
        D3D12SharedSkyTable.GetAllocatedBytesForTests(device, AtlasPayload, AtlasProfile);

    private static bool IsSolarTableProfile(in SkyConstants value)
    {
        float hazeScale = value.AerosolLoss.X / (.0024f * 4096);
        float aerosol = value.AerosolScale.X;
        // The procedural-star atlas classifiers are not certificates for catalogue coverage.
        return value.CelestialStrength.Z == 0 && value.AuroraPhase.Z == 0 && value.EyeOuter.W == 4208f / 4096 &&
            value.RayleighScale.W == 1f / (40f / 4096) && value.AerosolScale.W == 1f / (14f / 4096) &&
            new Vector3(value.RayleighScale.X, value.RayleighScale.Y, value.RayleighScale.Z) ==
                new Vector3(.0012f, .0026f, .005f) * 4096 &&
            new Vector3(value.RayleighLoss.X, value.RayleighLoss.Y, value.RayleighLoss.Z) ==
                new Vector3(.0014f, .003f, .006f) * 4096 &&
            value.AerosolLoss.Y == value.AerosolLoss.X && value.AerosolLoss.Z == value.AerosolLoss.X &&
            value.AerosolScale.Y == aerosol && value.AerosolScale.Z == aerosol &&
            hazeScale is >= .99999f and <= 1.35001f && MathF.Abs(aerosol - hazeScale * (.002f * 4096)) < .00001f &&
            value.UpDisk.W == MathF.Sin(.009f) && value.SunEnergy.W == 16;
    }

    private bool TryPrepareSkySolarTable(ID3D12GraphicsCommandList* commands, bool readyOnly = false)
    {
        if (_skySolarTableUnavailable)
            return false;
        if (_skyAtlasResources[0] == 0)
        {
            _sharedSkyAtlas = D3D12SharedSkyTable.TryAcquire(_device, AtlasPayload, AtlasProfile,
                out _ownsSkyAtlasUpload, _deferredSkyAtlasBytes, readyOnly);
            if (_sharedSkyAtlas is null)
                return false;
            if (!TryPrepareSkyAtlas(out bool budgetBusy))
            {
                ReleaseSkySolarTable();
                _skySolarTableUnavailable = !budgetBusy;
                return false;
            }
            _deferredSkyAtlasBytes = 0;
            if (!_ownsSkyAtlasUpload)
                _session?.RetainSharedSkyTable(_sharedSkyAtlas);
        }
        if (_ownsSkyAtlasUpload && _skyAtlasNextUpload < AtlasResourceCount)
        {
            if (readyOnly || _skySolarUploadFence != 0)
                return false;
            int i = _skyAtlasNextUpload;
            if (_skyAtlasStaged != i)
            {
                void* upload;
                Check(_skySolarUpload->Map(0, null, &upload), "Map scattering atlas staging");
                try { FillAtlasStaging(i, (byte*)upload); }
                finally { _skySolarUpload->Unmap(0, null); }
                _skyAtlasStaged = i;
            }
            ObserveUse(_skySolarUpload);
            var resource = (ID3D12Resource*)_skyAtlasResources[i];
            var footprint = _skyAtlasCopies[i];
            ObserveUse(resource);
            int bufferBytes = AtlasBufferBytes(i);
            if (bufferBytes != 0)
                commands->CopyBufferRegion(resource, 0, _skySolarUpload, 0, (ulong)bufferBytes);
            else
            {
                var source = new D3D12_TEXTURE_COPY_LOCATION
                {
                    pResource = _skySolarUpload,
                    Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT,
                };
                source.PlacedFootprint = footprint;
                var target = new D3D12_TEXTURE_COPY_LOCATION
                {
                    pResource = resource,
                    Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
                };
                commands->CopyTextureRegion(&target, 0, 0, 0, &source, null);
            }
            RecordTransition(commands, resource, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE |
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
            _recordedSolarUpload = true;
            // Use Direct for this draw. The upload buffer can only be
            // overwritten after this recorded copy is accepted and retired.
            return false;
        }
        for (int i = 0; i < AtlasResourceCount; i++)
            ObserveUse((ID3D12Resource*)_skyAtlasResources[i]);
        _recordedSkySolarTable = true;
        return true;
    }

    private bool TryBindSkySolarTable(ID3D12GraphicsCommandList* commands)
    {
        if (_skySolarPipelineUnavailable)
            return false;
        if (_skySolarPipeline == null)
        {
            try { PrepareSkySolarPipeline(); }
            catch (GpuNativeException error) when (error.HResult is (TextureOutOfMemory or TextureUnsupported) && !IsRemoved)
            {
                // This optional draw does not own the shared Atlas storage.
                // Prefilter and fused draws may still use it without Solar.
                Release(_skySolarPipeline);
                Release(_skySolarRoot);
                _skySolarPipeline = null;
                _skySolarRoot = null;
                _skySolarPipelineUnavailable = true;
                return false;
            }
        }
        var heap = _skySolarDescriptors;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetPipelineState(_skySolarPipeline);
        commands->SetGraphicsRootSignature(_skySolarRoot);
        commands->SetGraphicsRootDescriptorTable(2, heap->GetGPUDescriptorHandleForHeapStart());
        return true;
    }

    private void PublishSkySolarTable()
    {
        if (!_recordedSkySolarTable || SkySolarTableDrawsForTests++ != 0)
            return;
        try { Console.WriteLine("SKY SCATTERING ATLAS active compressed full chart diagnostic with shared solar depth RG16F"); }
        catch (IOException) { }
    }

    private void RetireSkySolarUpload(ulong completed)
    {
        if (_skySolarUpload != null && _skySolarUploadFence != 0 &&
            completed != ulong.MaxValue && completed >= _skySolarUploadFence)
        {
            _skySolarUploadFence = 0;
            _skyAtlasNextUpload++;
            if (_skyAtlasNextUpload == AtlasResourceCount)
            {
                ReleaseObservedResource(_skySolarUpload);
                _skySolarUpload = null;
                // The final copy and shader-read transition have retired.
                _sharedSkyAtlas!.PublishRetiredUpload();
                _session?.RetainSharedSkyTable(_sharedSkyAtlas);
            }
        }
    }

    private bool TryPrepareSkyAtlas(out bool budgetBusy)
    {
        budgetBusy = false;
        if (!_ownsSkyAtlasUpload)
        {
            try
            {
                _sharedSkyAtlas!.Resources.CopyTo(_skyAtlasResources);
                _skySolarDescriptors = _sharedSkyAtlas.Descriptors;
                if (_resourceDiagnostics is { } readerLedger)
                    foreach (var resource in _skyAtlasResources)
                        readerLedger.Track(resource, D3D12ResourceOwner.Texture, 0, borrowed: true);
                return true;
            }
            catch (GpuNativeException error) when (error.HResult is (TextureOutOfMemory or TextureUnsupported) && !IsRemoved)
            {
                ReleaseSkySolarTable();
                return false;
            }
            catch
            {
                ReleaseSkySolarTable();
                throw;
            }
        }

        var descriptions = stackalloc D3D12_RESOURCE_DESC[AtlasResourceCount];
        descriptions[AtlasPackedIndex] = Buffer(AtlasPackedBytes);
        descriptions[1] = Texture(512, 56, DXGI_FORMAT.DXGI_FORMAT_R9G9B9E5_SHAREDEXP, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_NONE);
        descriptions[2] = Texture(512, 28, DXGI_FORMAT.DXGI_FORMAT_R8G8_UNORM, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_NONE);
        descriptions[3] = Texture(28, 12, DXGI_FORMAT.DXGI_FORMAT_R16G16_FLOAT, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_NONE);
        descriptions[AtlasMaskIndex] = Buffer(AtlasMaskBytes);
        descriptions[AtlasSolarDepthIndex] = Texture(256, 256, DXGI_FORMAT.DXGI_FORMAT_R16G16_FLOAT,
            D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_NONE);
        var allocations = stackalloc ulong[AtlasResourceCount];
        ulong stagingBytes = 0, committed = 0;
        for (int i = 0; i < AtlasResourceCount; i++)
        {
            ulong bytes = _device->GetResourceAllocationInfo(1, 1, descriptions + i).SizeInBytes;
            if (bytes is 0 or > AtlasExplicitByteLimit || committed + bytes > AtlasExplicitByteLimit)
            {
                Console.WriteLine($"SKY SCATTERING ATLAS exact fallback: allocation {i} is {bytes}; preceding allocations {committed}.");
                return false;
            }
            committed += bytes;
            allocations[i] = bytes;
            int bufferBytes = AtlasBufferBytes(i);
            if (bufferBytes != 0)
                stagingBytes = Math.Max(stagingBytes, (ulong)bufferBytes);
            else
            {
                D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint;
                ulong layoutBytes;
                _device->GetCopyableFootprints(descriptions + i, 0, 1, 0, &footprint, null, null, &layoutBytes);
                if (layoutBytes is 0 or > AtlasExplicitByteLimit || footprint.Offset != 0)
                {
                    Console.WriteLine($"SKY SCATTERING ATLAS exact fallback: copy layout {i} reports {layoutBytes}, offset {footprint.Offset}.");
                    return false;
                }
                _skyAtlasCopies[i] = footprint;
                stagingBytes = Math.Max(stagingBytes, layoutBytes);
            }
        }
        var uploadDescription = Buffer(stagingBytes);
        ulong uploadAllocation = _device->GetResourceAllocationInfo(1, 1, &uploadDescription).SizeInBytes;
        if (uploadAllocation is 0 or > AtlasExplicitByteLimit || committed + uploadAllocation > AtlasExplicitByteLimit)
        {
            Console.WriteLine($"SKY SCATTERING ATLAS exact fallback: DEFAULT {committed}, UPLOAD {uploadAllocation}.");
            return false;
        }
        if (!_sharedSkyAtlas!.TryReserveStorage(committed, uploadAllocation))
        {
            budgetBusy = true;
            _deferredSkyAtlasBytes = committed + uploadAllocation;
            return false;
        }
        try
        {
            _skySolarUpload = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD, uploadDescription,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            ObserveResource(_skySolarUpload, D3D12ResourceOwner.TextureStaging, uploadAllocation);
            var heap = new D3D12_DESCRIPTOR_HEAP_DESC
            {
                Type = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,
                NumDescriptors = AtlasResourceCount,
                Flags = D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,
            };
            fixed (ID3D12DescriptorHeap** address = &_skySolarDescriptors)
                Check(_device->CreateDescriptorHeap(&heap, __uuidof<ID3D12DescriptorHeap>(), (void**)address),
                    "Create scattering atlas descriptors");
            var handle = _skySolarDescriptors->GetCPUDescriptorHandleForHeapStart();
            uint increment = _device->GetDescriptorHandleIncrementSize(heap.Type);
            for (int i = 0; i < AtlasResourceCount; i++)
            {
                var description = descriptions[i];
                var resource = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, description,
                    D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
                _skyAtlasResources[i] = (nint)resource;
                ObserveResource(resource, D3D12ResourceOwner.Texture, allocations[i]);
                var view = CreateAtlasView(i, description.Format);
                _device->CreateShaderResourceView(resource, &view, handle);
                handle.ptr += increment;
            }
            _sharedSkyAtlas!.InstallStorage(_skyAtlasResources, _skySolarDescriptors, committed);
            Console.WriteLine($"SKY SCATTERING ATLAS native allocations: DEFAULT {committed}, UPLOAD {uploadAllocation}.");
            return true;
        }
        catch (GpuNativeException error) when (error.HResult is (TextureOutOfMemory or TextureUnsupported) && !IsRemoved)
        {
            Console.WriteLine($"SKY SCATTERING ATLAS exact fallback: native layout {error.HResult:X8} {error.Message}");
            ReleaseSkySolarTable();
            return false;
        }
        catch
        {
            ReleaseSkySolarTable();
            throw;
        }
    }

    private void PrepareSkySolarPipeline()
    {
        const D3D12DeviceSession.AtlasPipelineSet set = D3D12DeviceSession.AtlasPipelineSet.Solar;
        Span<nint> objects = stackalloc nint[2];
        if (_session?.TryAcquireAtlasPipelines(_device, set, objects) == true)
        {
            _skySolarRoot = (ID3D12RootSignature*)objects[0];
            _skySolarPipeline = (ID3D12PipelineState*)objects[1];
            return;
        }

        _skySolarRoot = CreateSkyLookupRoot(AtlasResourceCount);
        if (_retirementHooks?.SkySolarPipelineCreationFailure?.Invoke() is { } failure)
            Check(failure, "Injected Solar pipeline creation");
        _skySolarPipeline = CreateFramePipeline(_skySolarRoot, sky: true, skySolarTable: true);
        _session?.RetainAtlasPipelines(_device, set, [(nint)_skySolarRoot, (nint)_skySolarPipeline]);
    }

    private void FillAtlasStaging(int index, byte* target)
    {
        using var input = typeof(GpuDevice).Assembly.GetManifestResourceStream(AtlasResourceNames[index])
            ?? throw new InvalidOperationException("Missing embedded scattering atlas resource.");
        if (Convert.ToHexString(SHA256.HashData(input)) != AtlasMemberHashes[index])
            throw new InvalidOperationException("The scattering atlas member does not match its baked identity.");
        input.Position = 0;
        int bufferBytes = AtlasBufferBytes(index);
        if (bufferBytes != 0)
            input.ReadExactly(new Span<byte>(target, bufferBytes));
        else
        {
            int pixelBytes = index == 2 ? 2 : 4;
            var footprint = _skyAtlasCopies[index].Footprint;
            for (uint z = 0; z < footprint.Depth; z++)
            for (uint row = 0; row < footprint.Height; row++)
            {
                ulong offset = ((ulong)z * footprint.Height + row) * footprint.RowPitch;
                input.ReadExactly(new Span<byte>(target + offset, checked((int)footprint.Width * pixelBytes)));
            }
        }
        if (input.ReadByte() != -1)
            throw new InvalidOperationException("Unexpected trailing bytes in the scattering atlas payload.");
    }

    private static int AtlasBufferBytes(int index) => index switch
    {
        AtlasPackedIndex => AtlasPackedBytes,
        AtlasMaskIndex => AtlasMaskBytes,
        _ => 0,
    };

    private static D3D12_SHADER_RESOURCE_VIEW_DESC CreateAtlasView(int index, DXGI_FORMAT format)
    {
        var view = new D3D12_SHADER_RESOURCE_VIEW_DESC { Format = format, Shader4ComponentMapping = 5768 };
        int bufferBytes = AtlasBufferBytes(index);
        if (bufferBytes == 0)
        {
            view.ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D;
            view.Texture2D = new() { MipLevels = 1 };
        }
        else
        {
            view.Format = DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS;
            view.ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_BUFFER;
            view.Buffer = new() { NumElements = (uint)bufferBytes / sizeof(uint), Flags = D3D12_BUFFER_SRV_FLAGS.D3D12_BUFFER_SRV_FLAG_RAW };
        }
        return view;
    }

    private void ReleaseSkySolarTable()
    {
        ReleaseSkyAtlasPrefilter();
        Release(_skySolarPipeline);
        Release(_skySolarRoot);
        ReleaseObservedResource(_skySolarUpload);
        if (_sharedSkyAtlas is { } shared && shared.Descriptors != null)
        {
            var freed = shared.Release();
            if (_ownsSkyAtlasUpload)
            {
                foreach (var resource in _skyAtlasResources)
                {
                    if (freed)
                        _resourceDiagnostics?.Release(resource);
                    else
                        _resourceDiagnostics?.ForgetTransferred(resource);
                }
            }
            else if (_resourceDiagnostics is { } readerLedger)
            {
                foreach (var resource in _skyAtlasResources)
                    readerLedger.ForgetTransferred(resource);
            }
        }
        else
        {
            Release(_skySolarDescriptors);
            foreach (var resource in _skyAtlasResources)
                ReleaseObservedResource((ID3D12Resource*)resource);
            _sharedSkyAtlas?.Release();
        }
        _skyAtlasResources.AsSpan().Clear();
        _sharedSkyAtlas = null;
        _ownsSkyAtlasUpload = false;
        _skySolarPipeline = null;
        _skySolarRoot = null;
        _skySolarDescriptors = null;
        _skySolarUpload = null;
    }
}
