using System.Numerics;
using Groundwork.Rendering.Optics;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    // Independent optional profile cap, not a performance or total renderer budget.
    // Volume owners do not allocate the separate reference HDR target or peers.
    // This RGBA8 backing is at most 9 MiB. Replacement requires idle, so old/new
    // backing never overlaps; all constants remain in the existing owner ledger.
    private const ulong VolumeOpticalMaximumAlignedColorBytes = 9 * 1024 * 1024;
    private const int VolumeOpticalConstantStride = 1024;
    private const int VolumePrefixPlaneOffset = 768;
    private const int VolumeCloudConstantOffset = 432;
    // Fills the constant slice up to its end.
    // The third value of the cloud constants, which layers leave empty.
    private const int VolumeCloudFlashOffset = VolumeCloudConstantOffset + 32;
    private const int VolumeCloudLayerOffset = VolumeOpticalConstantStride - CloudLayerConstants.Bytes;
    private readonly bool _volumeOpticalOnly;
    private ID3D12Resource* _volumeOpticalColor;
    private ID3D12DescriptorHeap* _volumeOpticalRtv;
    private ID3D12Resource* _volumeOpticalConstants;
    private byte* _volumeOpticalMapped;
    private ID3D12RootSignature* _volumeOpticalRoot;
    private ID3D12PipelineState* _volumeOpticalPipeline;
    private ID3D12PipelineState* _volumeCloudOpticalPipeline;
    private int _volumeOpticalWidth, _volumeOpticalHeight;
    private bool _recordingVolumeOptical;
    private bool _volumeOpticalPreparationFailed;
    private VolumeOpticalAdmission _volumeOpticalAdmission;
    // Loading looks the same as a material that never arrives. This bounds how long one renderer may omit props for it.
    internal const int MaximumPropMaterialLoadFrames = 60;
    private int _propMaterialLoadFrames = MaximumPropMaterialLoadFrames;
    private bool _missesPropMaterials;
    private D3D12VolumeOpticalAdmissionReason _volumeOpticalReason;
    private uint _volumeOpticalOverlapModel;
    private PropOpticalOverlapObservation _volumeOpticalOverlapObservation;
    private D3D12VolumeOpticalRasterObservation _volumeOpticalRasterObservation;
    internal Func<int?>? VolumeOpticalTargetCreationFailureForTests;
    internal Func<int?>? VolumeCloudOpticalPipelineFailureForTests;

    private GpuFrameSubmitResult TryRenderVolumeOptical(GpuTarget target, in RenderFrame frame,
        RenderScene? subsequent, Readback? readback, D3D12Renderer? owner, bool damageReadbackForTests)
    {
        _volumeOpticalOverlapModel = 0;
        _volumeOpticalOverlapObservation = default;
        _volumeOpticalRasterObservation = default;
        if (frame.Sky is { Aurora: { } dormant } &&
            (dormant.Activity == 0 || dormant.EmissionRadiance == 0) && !frame.Sky.Value.HasClouds)
        {
            // Aurora can wake on the night side of the globe, which another renderer draws.
            PrepareForegroundPipelineForSession();
            PublishVolumeOpticalStatus(D3D12OpticalStatus.Disabled, D3D12VolumeOpticalAdmissionReason.DormantEmission);
            return TryRenderCore(target, frame, subsequent, readback, owner, damageReadbackForTests);
        }
        _volumeOpticalReason = D3D12VolumeOpticalAdmissionReason.UnsupportedProfile;
        var sceneTarget = SceneTarget(target);
        if (!_opticalEnabled || !TwilightPreviewEnabledForTests || SkyLookupPrototypeEnabledForTests ||
            SkySolarTableEnabledForTests || !UsesVolumeLegacySkyProfile(sceneTarget, frame) ||
            subsequent.HasValue || damageReadbackForTests ||
            !TryAdmitVolumeOptical(sceneTarget, frame, owner, out var admission))
        {
            PublishVolumeOpticalStatus(D3D12OpticalStatus.UnsupportedCoverage, _volumeOpticalReason);
            return TryRenderCore(target, frame, subsequent, readback, owner, damageReadbackForTests);
        }
        if (!TryReleaseForegroundColor() ||
            !TryPrepareVolumeOpticalTarget(sceneTarget.Width, sceneTarget.Height, frame.Sky!.Value))
        {
            PublishVolumeOpticalStatus(D3D12OpticalStatus.LegacyFallback, D3D12VolumeOpticalAdmissionReason.OptionalResourcesUnavailable);
            return TryRenderCore(target, frame, subsequent, readback, owner, damageReadbackForTests);
        }
        _volumeOpticalAdmission = admission;
        _recordingVolumeOptical = true;
        // Broad optical exclusions and capture classification apply, but original
        // opaque PSOs stay selected; only the reference HDR route selects peers.
        _recordingOptical = true;
        PublishVolumeOpticalStatus(D3D12OpticalStatus.ReadyRasterSky, D3D12VolumeOpticalAdmissionReason.AdmittedRasterSamples);
        _volumeOpticalPreparationFailed = false;
        GpuFrameSubmitResult result;
        try
        {
            result = TryRenderCore(target, frame, subsequent, readback, owner, damageReadbackForTests);
        }
        finally
        {
            _recordingOptical = false;
            _recordingVolumeOptical = false;
            _recordingReducedClouds = false;
            _recordingTemporalClouds = false;
            _volumeOpticalAdmission = default;
        }
        if (_volumeOpticalPreparationFailed)
        {
            // Actual opaque bindings could not be completed. No optical list was
            // submitted; retain the normal renderer's bounded fallback.
            PublishVolumeOpticalStatus(D3D12OpticalStatus.LegacyFallback, D3D12VolumeOpticalAdmissionReason.OpaqueBindingsUnavailable);
            return TryRenderCore(target, frame, subsequent, readback, owner, damageReadbackForTests);
        }
        return result;
    }

    private void PublishVolumeOpticalStatus(D3D12OpticalStatus status, D3D12VolumeOpticalAdmissionReason reason)
    {
        _lastOpticalStatus = status;
        _volumeOpticalReason = reason;
        if (reason is not (D3D12VolumeOpticalAdmissionReason.ActorInitialCameraBoundsOverlap
            or D3D12VolumeOpticalAdmissionReason.ActorNearCameraBoundsOverlap))
        {
            _volumeOpticalOverlapModel = 0;
            _volumeOpticalOverlapObservation = default;
        }
        if (reason is not (D3D12VolumeOpticalAdmissionReason.NoCertifiedRasterTiles
            or D3D12VolumeOpticalAdmissionReason.AdmittedRasterSamples))
            _volumeOpticalRasterObservation = default;
        _resourceDiagnostics?.SetOpticalStatus(status);
        _resourceDiagnostics?.SetVolumeOpticalReason(reason, _volumeOpticalOverlapModel,
            _volumeOpticalOverlapObservation, _volumeOpticalRasterObservation);
    }

    private bool UsesVolumeLegacySkyProfile(GpuTarget target, in RenderFrame frame)
    {
        if (frame.Sky is not { } sky) return false;
        // Only the ordinary full-rate legacy shader has a matching linear helper.
        // Do not silently substitute it for the separate direct-sunlit approximation.
        PrepareSkyConstants(target, sky with { Optical = null, Aurora = null, GroundFog = null }, out var legacy);
        return !IsSunlitSkyCandidate(legacy);
    }

    private bool PrepareVolumeOpticalDrawPipelines(bool props, RenderScene? scene)
    {
        if (!props) return PropStream is null;
        if (scene is not { PropOrigin: not null } || PropStream is not { } stream || PropTerrain is not { } terrain)
            return false;
        if (_volumeOpticalAdmission.OmitsProps) return true;
        lock (stream.Gate)
        {
            if (_volumeOpticalAdmission.Props is not { } admitted || !ReferenceEquals(admitted.Stream, stream) ||
                !stream.MatchesOpticalSnapshot(admitted, _volumeOpticalAdmission.Coverage.Descriptor.WorldId,
                    _volumeOpticalAdmission.Coverage.Terrain) ||
                !CanDrawProps(stream, terrain) || !TryInitializeProps(stream) ||
                _propMeshes is null || _propMeshCursor != _propMeshes.Length ||
                _propData == null || _propGeometry == null)
                return false;
            // Without an instance nothing uses the prop materials, which a new renderer loads over several frames.
            // The snapshot keeps its version check through Execute.
            if (_recordingVolumeForeground && admitted.OuterRadiusMeters == 0) return _precisePropPositionVerified;
            _missesPropMaterials = !PropMaterialsAreComplete(stream);
            return !_missesPropMaterials && _precisePropPositionVerified;
        }
    }

    private bool PropMaterialsAreComplete(D3D12PropCells stream)
    {
        var materials = _frameTerrainMaterials?.PropMaterials;
        if (stream.HasMaterialAssets && (FramePropMaterialAddress == 0 || materials is null ||
            !TryPreparePropMaterialPipeline() || _propAttributeViews is null))
            return false;
        for (var asset = 0; asset < stream.Assets.Length; asset++)
        {
            var descriptor = stream.Assets[asset];
            // The exact current snapshot proved that no transparent model has
            // pending/staged/resident instances. Its dormant mesh may remain registered.
            if (descriptor.Transparent) continue;
            if (!PropMaterialBindingMatches(descriptor.Model.Material, descriptor.AlphaMaskRequired))
                return false;
            if (descriptor.AlphaMaskRequired)
            {
                if (materials is null || !materials.HasAlphaMask(descriptor.Model.Material) ||
                    !materials.TryGetAlphaMaskMap(descriptor.Model.Material, out var map) ||
                    _frameTerrainMaterials is null ||
                    map.Identity.RendererEpoch != _frameTerrainMaterials.View.View.RendererEpoch ||
                    FindTexture(map.Identity) is not { Ready: true } ||
                    _propAttributeViews![asset * 2].SizeInBytes == 0 ||
                    _propAttributeViews[asset * 2 + 1].SizeInBytes == 0)
                    return false;
            }
        }
        return true;
    }

    private bool VolumeOpticalOpaqueRecordIsComplete(bool hasProps)
    {
        if (hasProps && !_volumeOpticalAdmission.OmitsProps && (!_propReportReady || !_requiredPropDrawIncluded))
            _volumeOpticalPreparationFailed = true;
        return !_volumeOpticalPreparationFailed;
    }

    private bool TryPrepareVolumeOpticalTarget(int width, int height, in RenderSky sky)
    {
        _recordingReducedClouds = false;
        _recordingTemporalClouds = false;
        if (!_opticalEnabled || width < 1 || height < 1 || (long)width * height > OpticalMaximumPixels)
            return false;
        // Nonzero extents are published only after the complete preparation.
        if (_volumeOpticalWidth == width && _volumeOpticalHeight == height)
            return !sky.HasClouds || TryPrepareVolumeClouds(width, height, sky);
        if (!IsIdle) return false;
        ReleaseVolumeOpticalTarget();
        try
        {
            Check(VolumeOpticalTargetCreationFailureForTests?.Invoke() ?? 0, "Prepare volume optical target");
            // The linear scene target blends the volume sky in place and needs no second color.
            if (!UsesSceneColor && !TryCreateVolumeOpticalColor(width, height)) return false;
            EnsureFrameSrv();
            if (_volumeOpticalColor != null)
                WriteTextureSrv(_volumeOpticalColor, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, OpticalFirstDescriptor + 2);
            WriteTextureSrv(_depth, DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT, OpticalFirstDescriptor + 1);
            if (!TryPrepareVolumeOpticalBindings()) return false;
            if (sky.HasClouds && !TryPrepareVolumeClouds(width, height, sky)) return false;
            EnsureSkyPipeline();
            if (!sky.CloudLayers.HasValue) PrepareForegroundPipelineForSession();
            _volumeOpticalWidth = width;
            _volumeOpticalHeight = height;
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            ReleaseVolumeOpticalTarget();
            if (_volumeOpticalConstants != null && _volumeOpticalMapped == null)
            {
                ReleaseObservedResource(_volumeOpticalConstants);
                _volumeOpticalConstants = null;
            }
            if (_volumeOpticalRoot != null && _volumeOpticalPipeline == null)
            {
                Release(_volumeForegroundOpticalPipeline);
                _volumeForegroundOpticalPipeline = null;
                Release(_volumeOpticalRoot);
                _volumeOpticalRoot = null;
            }
            return false;
        }
    }

    private bool TryCreateVolumeOpticalColor(int width, int height)
    {
        var description = Texture(width, height, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
            D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET);
        var allocation = _device->GetResourceAllocationInfo(1, 1, &description).SizeInBytes;
        if (allocation == 0 || allocation > VolumeOpticalMaximumAlignedColorBytes) return false;
        var clear = new D3D12_CLEAR_VALUE { Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM };
        _volumeOpticalColor = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, description,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, &clear);
        ObserveResource(_volumeOpticalColor, D3D12ResourceOwner.Optical, allocation);
        _volumeOpticalRtv = CreateHeap(_device, D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
        _device->CreateRenderTargetView(_volumeOpticalColor, null, _volumeOpticalRtv->GetCPUDescriptorHandleForHeapStart());
        return true;
    }

    private bool TryPrepareVolumeOpticalBindings()
    {
        if (_volumeOpticalConstants == null)
        {
            _volumeOpticalConstants = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                Buffer((ulong)(_frames.Length * VolumeOpticalConstantStride)),
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            ObserveResource(_volumeOpticalConstants, D3D12ResourceOwner.Optical);
        }
        if (_volumeOpticalMapped == null)
        {
            void* mapped = null;
            var unread = new D3D12_RANGE();
            Check(_volumeOpticalConstants->Map(0, &unread, &mapped), "Map volume optical constants");
            _volumeOpticalMapped = (byte*)mapped;
        }
        if (_volumeOpticalRoot == null) AcquireForegroundPipeline();
        if (_volumeOpticalPipeline == null && !TryAcquirePipeline(SceneColorSession, _device,
            D3D12DeviceSession.AtlasPipelineSet.VolumeOptical, ref _volumeOpticalRoot, ref _volumeOpticalPipeline))
        {
            if (_volumeOpticalRoot == null) _volumeOpticalRoot = CreateVolumeOpticalRoot();
            _volumeOpticalPipeline = CreateFramePipeline(_volumeOpticalRoot, sky: true,
                opticalComposite: true, volumeOpticalComposite: true);
            SceneColorSession?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.VolumeOptical,
                [(nint)_volumeOpticalRoot, (nint)_volumeOpticalPipeline]);
        }
        return _volumeOpticalMapped != null && _volumeOpticalRoot != null && _volumeOpticalPipeline != null;
    }

    private bool TryPrepareVolumeClouds(int width, int height, in RenderSky sky)
    {
        if (sky.CloudLayers.HasValue)
        {
            _recordingTemporalClouds = RequestsTemporalClouds(sky) && TryPrepareTemporalClouds(width, height, foreground: false, HasCloudDetail(sky));
            return _recordingTemporalClouds || TryPrepareLayeredClouds(foreground: false, HasCloudDetail(sky));
        }
        _recordingReducedClouds = RequestsReducedClouds(sky) && TryPrepareReducedClouds(width, height, foreground: false);
        return _recordingReducedClouds || TryPrepareVolumeCloudOpticalPipeline();
    }

    private bool TryPrepareVolumeCloudOpticalPipeline()
    {
        if (_volumeCloudOpticalPipeline != null) return true;
        try
        {
            Check(VolumeCloudOpticalPipelineFailureForTests?.Invoke() ?? 0, "Prepare volume cloud optical pipeline");
            _volumeCloudOpticalPipeline = CreateFramePipeline(_volumeOpticalRoot, sky: true,
                opticalComposite: true, volumeOpticalComposite: true, volumeCloudOpticalComposite: true);
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // Keep the existing bounded target/root usable; never release an in-flight predecessor.
            return false;
        }
    }

    private ID3D12RootSignature* CreateVolumeOpticalRoot(bool reducedClouds = false, bool temporalClouds = false, bool cloudNoise = false)
    {
        // The temporal root adds the marched values at t2, the last or current frame at t5 and its own root constants.
        // The roots of cloud layers end with a table of the noise textures at t7 and t8 and the flashes at b2.
        var tables = temporalClouds ? 4u : reducedClouds ? 3u : 2u;
        var count = tables + 1;
        D3D12_DESCRIPTOR_RANGE* ranges = stackalloc D3D12_DESCRIPTOR_RANGE[5];
        D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[8];
        parameters[0] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV };
        for (uint index = 0; index < tables; index++)
        {
            ranges[index] = new()
            {
                RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV,
                NumDescriptors = index < 2 ? 1 : temporalClouds && index == 2 ? TemporalTraceTargets : 2,
                BaseShaderRegister = index < 3 ? index : 5,
            };
            parameters[index + 1] = new()
            {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
                DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &ranges[index] },
                ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
            };
        }
        if (temporalClouds)
            parameters[count++] = new()
            {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
                Constants = new() { ShaderRegister = 1, Num32BitValues = TemporalCloudConstants.Dwords },
                ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
            };
        D3D12_STATIC_SAMPLER_DESC* samplers = stackalloc D3D12_STATIC_SAMPLER_DESC[(int)CloudNoiseTextures];
        if (cloudNoise)
        {
            ranges[tables] = new()
            {
                RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV,
                NumDescriptors = CloudNoiseTextures, BaseShaderRegister = 7,
            };
            parameters[count++] = new()
            {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
                DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &ranges[tables] },
                ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
            };
            parameters[count++] = new()
            {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV, Descriptor = new() { ShaderRegister = 2 },
                ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
            };
            for (uint index = 0; index < CloudNoiseTextures; index++) samplers[index] = CloudNoiseSampler(index);
        }
        return CreateOpticalRoot(new D3D12_ROOT_SIGNATURE_DESC
        {
            NumParameters = count, pParameters = parameters, NumStaticSamplers = cloudNoise ? CloudNoiseTextures : 0, pStaticSamplers = samplers,
        });
    }

    private ID3D12RootSignature* CreateOpticalRoot(D3D12_ROOT_SIGNATURE_DESC description)
    {
        ID3DBlob* blob = null;
        ID3DBlob* error = null;
        try
        {
            Check(SerializeRootSignature(&description, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1,
                &blob, &error), "Serialize volume optical root");
            ID3D12RootSignature* root = null;
            var result = _device->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(),
                __uuidof<ID3D12RootSignature>(), (void**)&root);
            if (result.Value < 0) Release(root);
            Check(result, "Create volume optical root");
            return root;
        }
        finally { Release(error); Release(blob); }
    }

    private void DrawVolumeLegacySky(ID3D12GraphicsCommandList* commands, GpuTarget target,
        in RenderSky sky, ref FrameSkyPreparation preparation)
    {
        ref readonly var constants = ref preparation.Get(target, sky);
        commands->SetPipelineState(_skyPipeline);
        commands->SetGraphicsRootSignature(_skyRoot);
        fixed (SkyConstants* values = &constants)
            commands->SetGraphicsRoot32BitConstants(0, SkyConstantCount, values, 0);
        RecordSkyDraw(commands, 1);
    }

    private void DrawVolumeOpticalComposite(ID3D12GraphicsCommandList* commands, GpuTarget target,
        in RenderFrame frame, ref FrameSkyPreparation preparation, ref ShadowTimingLayout timingLayout)
    {
        ref readonly var sky = ref preparation.Get(target, frame.Sky!.Value);
        var profile = frame.Sky.Value.Optical!.Value;
        var rays = _volumeOpticalAdmission.Rays;
        var radius = frame.Sky.Value.PlanetRadiusMeters;
        var offset = _nextFrame * VolumeOpticalConstantStride;
        var constants = _volumeOpticalMapped + offset;
        new Span<byte>(constants, _recordingVolumeForeground ? 560 : VolumeOpticalConstantStride).Clear();
        *(OpticalConstants*)constants = new(sky, new(0, 0, profile.Exposure,
            profile.Quality == RenderOpticalQuality.FullResolution64 ? 64 : 128));
        *(Vector4*)(constants + 256) = new(rays.Eye, 1 / radius);
        *(Vector4*)(constants + 272) = new(rays.Forward, _recordingVolumeForeground && profile.ClearDepthIsSky ? 1 : 0);
        *(Vector4*)(constants + 288) = new(rays.Right, 0);
        *(Vector4*)(constants + 304) = new(rays.Up, 0);
        *(Vector4*)(constants + 320) = new(rays.ScreenScale.X, rays.ScreenScale.Y, rays.ScreenBias.X, rays.ScreenBias.Y);
        ((uint*)(constants + 336))[0] = (uint)target.Width;
        ((uint*)(constants + 336))[1] = (uint)target.Height;
        ((uint*)(constants + 336))[2] = GpuOpticalRasterCoverage.Columns;
        ((uint*)(constants + 336))[3] = GpuOpticalRasterCoverage.Rows;
        _volumeOpticalAdmission.CopyTileWordsTo(new Span<uint>(constants + 352, GpuOpticalRasterCoverage.WordCount));
        if (frame.Sky.Value.CloudLayers is { } layers)
            *(CloudLayerConstants*)(constants + VolumeCloudLayerOffset) = CloudLayerConstants.Create(layers, radius);
        if (frame.Sky.Value.HasClouds) *(CloudConstants*)(constants + VolumeCloudConstantOffset) = PrepareCloudConstants(frame.Sky.Value);
        (_cloudFlashes, _groundFlashes) = frame.Sky.Value.CloudLayers.HasValue ? WriteCloudFlashes(target, frame) : default;
        if (_cloudFlashes != 0) ((uint*)(constants + VolumeCloudFlashOffset))[0] = _cloudFlashes;
        if (_groundFlashes != 0) ((uint*)(constants + VolumeCloudFlashOffset))[1] = _groundFlashes;
        ObserveUse(_volumeOpticalConstants);
        // Null while the volume sky blends directly over the linear scene target, which is already bound for writing.
        var source = _recordingVolumeForeground ? _opticalColor : _volumeOpticalColor;
        if (source != null) ObserveUse(source);
        ObserveUse(_depth);
        ObserveUse(target.Buffer);
        commands->OMSetRenderTargets(0, null, false, null);
        if (source != null) RecordTransition(commands, source, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        if (!_recordingVolumeForeground && source != null) RecordTransition(commands, target.Buffer, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PRESENT,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
        var heap = _shadowSrv;
        commands->SetDescriptorHeaps(1, &heap);
        var frameConstants = _volumeOpticalConstants->GetGPUVirtualAddress() + (uint)offset;
        var firstDescriptor = heap->GetGPUDescriptorHandleForHeapStart();
        var increment = _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        firstDescriptor.ptr += OpticalFirstDescriptor * increment;
        var depthDescriptor = firstDescriptor;
        depthDescriptor.ptr += increment;
        // The cloud shadow wrote both textures before the ground was drawn.
        if (!_recordingCloudShadow) _cloudBulgesRecorded = false;
        if (frame.Sky.Value.CloudLayers.HasValue)
        {
            if (!_recordingCloudShadow) WriteCloudNoise(commands, frameConstants);
            if (_terrainTiming is { MeasuresSky: true } timing) timingLayout.CloudNoiseEnd = timing.Stamp(commands, ref timingLayout);
        }
        if (_recordingReducedClouds) DrawReducedClouds(commands, frameConstants, depthDescriptor);
        if (_recordingTemporalClouds) DrawTemporalClouds(commands, target, frame.Sky.Value, frameConstants, depthDescriptor, ref timingLayout);
        var rtv = target.Rtv;
        BindFrameRaster(commands, target);
        commands->OMSetRenderTargets(1, &rtv, false, null);
        commands->SetPipelineState(_recordingReducedClouds
            ? _recordingVolumeForeground ? _reducedCloudForegroundPipeline : _reducedCloudSkyPipeline
            : _recordingTemporalClouds ? TemporalPipeline(_recordingVolumeForeground, HasCloudDetail(frame.Sky.Value))
            : frame.Sky.Value.CloudLayers.HasValue ? LayeredPipeline(_recordingVolumeForeground, HasCloudDetail(frame.Sky.Value))
            : _recordingVolumeForeground ? _volumeForegroundOpticalPipeline :
            frame.Sky.Value.Clouds.HasValue ? _volumeCloudOpticalPipeline : _volumeOpticalPipeline);
        commands->SetGraphicsRootSignature(_recordingReducedClouds ? _reducedCloudRoot :
            _recordingTemporalClouds ? _temporalCloudRoot : frame.Sky.Value.CloudLayers.HasValue ? _layeredCloudRoot : _volumeOpticalRoot);
        commands->SetGraphicsRootConstantBufferView(0, frameConstants);
        // The direct route does not read a color. Bind its depth view to keep the shared root complete.
        var descriptor = firstDescriptor;
        descriptor.ptr += (_recordingVolumeForeground ? 0u : source != null ? 2u : 1u) * increment;
        commands->SetGraphicsRootDescriptorTable(1, descriptor);
        commands->SetGraphicsRootDescriptorTable(2, depthDescriptor);
        if (_recordingReducedClouds)
        {
            descriptor.ptr = firstDescriptor.ptr + 3 * increment;
            commands->SetGraphicsRootDescriptorTable(3, descriptor);
        }
        if (_recordingTemporalClouds) BindTemporalClouds(commands, TemporalCloudOutput);
        else if (frame.Sky.Value.CloudLayers.HasValue) commands->SetGraphicsRootDescriptorTable(3, CloudNoiseTable(0));
        if (frame.Sky.Value.CloudLayers.HasValue) BindCloudFlashes(commands, _recordingTemporalClouds ? 7u : 4u, frameConstants);
        commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        RecordSkyDraw(commands, 1);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);
    }

    private void ReleaseVolumeOpticalTarget()
    {
        ReleaseReducedCloudTargets();
        ReleaseTemporalCloudTargets();
        ReleaseObservedResource(_volumeOpticalColor);
        Release(_volumeOpticalRtv);
        _volumeOpticalColor = null;
        _volumeOpticalRtv = null;
        _volumeOpticalWidth = _volumeOpticalHeight = 0;
    }

    private void ReleaseVolumeOpticalResources()
    {
        ReleaseVolumeOpticalTarget();
        if (_volumeOpticalMapped != null) _volumeOpticalConstants->Unmap(0, null);
        _volumeOpticalMapped = null;
        ReleaseObservedResource(_volumeOpticalConstants);
        _volumeOpticalConstants = null;
        ReleaseReducedCloudPipelines();
        ReleaseLayeredCloudPipelines();
        ReleaseTemporalCloudPipelines();
        ReleaseCloudNoise();
        ReleaseCloudShadow();
        Release(_volumeOpticalPipeline);
        Release(_volumeCloudOpticalPipeline);
        Release(_volumeForegroundOpticalPipeline);
        Release(_volumeOpticalRoot);
        _volumeOpticalPipeline = null;
        _volumeCloudOpticalPipeline = null;
        _volumeForegroundOpticalPipeline = null;
        _volumeOpticalRoot = null;
    }
}
