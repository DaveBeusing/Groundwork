using Groundwork.Rendering.Passes;
using Groundwork.Rendering.Textures;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal enum GpuFrameSubmitResult { Busy, Rejected, Submitted }

internal sealed unsafe partial class GpuDevice : IDisposable
{
    internal const int TwilightPreviewAbiVersion = 1;

    private const int AdapterNotFound = unchecked((int)0x887A0002);
    private readonly Frame[] _frames = [new(), new()];
    private IDXGIFactory4* _factory;
    private ID3D12Device* _device;
    private ID3D12CommandQueue* _queue;
    private ID3D12Fence* _fence;
    private ID3D12RootSignature* _root;
    private ID3D12PipelineState* _pipeline;
    private ID3D12Resource* _cubeGeometry;
    private ID3D12Resource* _depth;
    private ID3D12DescriptorHeap* _depthHeap;
    private int _depthWidth;
    private int _depthHeight;
    private ulong _depthGeneration;
    private readonly bool _replaceSkyColorClear;
    private bool _skyColorClearActivationPending;
    private readonly (GpuPassShape Shape, ValidatedRenderPlan? Plan)[] _passPlans = new (GpuPassShape, ValidatedRenderPlan?)[8];
    private int _nextPassPlan;
    private int _lastPassPlan;
    private int _nextFrame;
    private readonly D3D12_HEAP_TYPE _meshUploadHeap;
    private GpuRetirement _retirement;
    private readonly GpuRetirementTestHooks? _retirementHooks;
    private readonly ResourceDiagnostics? _resourceDiagnostics;
    private volatile bool _observedFenceSentinel;
    private D3D12DeviceSession? _session;

    internal bool PropMipTailPreview { get; }
    internal bool TerrainMipTailPreview { get; }

    internal bool UsesMipTail(D3D12TextureSlot slot) => slot.IsProp ? PropMipTailPreview : TerrainMipTailPreview;

    internal bool UseNeutralAtlasReturnMask => _enableFusedTerrainSky && _enableSkyAtlasPrefilter && !_flatFusedSky;

    internal GpuDevice(bool warp, bool enableDebugLayer = false, bool enableDred = false, RenderMeshPair? meshes = null,
        GpuRetirementTestHooks? retirementHooks = null, RenderMeshRegion? region = null, D3D12DeviceSession? session = null,
        ResourceDiagnostics? resourceDiagnostics = null, bool? skyLookupPrototype = null, bool? skyLookupResourceReuse = null,
        bool? twilightPreview = null, bool deferVolumeTerrainPipeline = false, bool? skySolarTable = null,
        bool replaceSkyColorClear = true, bool? fuseTerrainSky = null, bool? skyAtlasPrefilter = null,
        bool? flatFusedSky = null, bool sessionOrbitalMeshes = false, bool? skyFallbackAtlas = null,
        bool? parallelSkyChart = null, GpuOrbitalCaptureTrace? orbitalCapture = null, bool? opticalPreview = null,
        bool volumeOpticalOnly = false, bool propMipTailPreview = false, bool volumeForegroundOpticalPreview = false,
        bool terrainMipTailPreview = false, D3D12SceneColorOutput? sceneColorOutput = null,
        D3D12PipelineTrace? pipelineTrace = null, GroundTextureSet? groundTextures = null)
    {
        if (meshes is not null && region is not null)
            throw new ArgumentException("Only one initial mesh set may be supplied.", nameof(region));

        if (sceneColorOutput is { IsValid: false })
            throw new ArgumentOutOfRangeException(nameof(sceneColorOutput));

        _sceneColorOutput = sceneColorOutput;
        TemporalAntialiasingEnabledForTests = sceneColorOutput is { TemporalAntialiasing: true };
        _pipelineTrace = pipelineTrace;
        // These routes write display values. Their requests keep the existing reported fallback while
        // the scene output owns the single tone mapping. The volume optical routes write linear radiance.
        var displayRoutes = sceneColorOutput is null;
        _opticalEnabled = (displayRoutes || volumeOpticalOnly || volumeForegroundOpticalPreview) && (opticalPreview ?? Environment.GetEnvironmentVariable("GROUNDWORK_OPTICAL_PREVIEW") == "1");
        _volumeOpticalOnly = volumeOpticalOnly;
        _volumeForegroundOpticalPreview = volumeForegroundOpticalPreview;
        _drawsSessionGlobe = sessionOrbitalMeshes;
        PropMipTailPreview = propMipTailPreview;
        TerrainMipTailPreview = terrainMipTailPreview;
        _retirementHooks = retirementHooks;
        _resourceDiagnostics = resourceDiagnostics;
        if (orbitalCapture is not null && (_orbitalCaptureOwner = orbitalCapture.TryAttach()) != 0)
        {
            _orbitalCapture = orbitalCapture;
            _orbitalRecording = new();
        }
        // The nullable override is an explicit native test seam. Runtime
        // diagnostics must still opt into the shared renderer/client preview.
        TwilightPreviewEnabledForTests = twilightPreview ?? (skyLookupPrototype == true ||
            Environment.GetEnvironmentVariable("GROUNDWORK_TWILIGHT_PREVIEW") == "1");
        SkyLookupPrototypeEnabledForTests = displayRoutes && TwilightPreviewEnabledForTests && (skyLookupPrototype ??
            Environment.GetEnvironmentVariable("GROUNDWORK_SKY_LOOKUP_PROTOTYPE") == "1");
        SkySolarTableEnabledForTests = displayRoutes && TwilightPreviewEnabledForTests && !SkyLookupPrototypeEnabledForTests && (skySolarTable ??
            Environment.GetEnvironmentVariable("GROUNDWORK_SKY_SCATTERING_ATLAS") == "1");
        _replaceSkyColorClear = SkySolarTableEnabledForTests && replaceSkyColorClear;
        _skyInitializesColor = TwilightPreviewEnabledForTests && replaceSkyColorClear &&
            !SkyLookupPrototypeEnabledForTests && !SkySolarTableEnabledForTests;
        _enableSkyAtlasPrefilter = skyAtlasPrefilter ??
            Environment.GetEnvironmentVariable("GROUNDWORK_SKY_ATLAS_PREFILTER") == "1";
        _enableParallelSkyChart = parallelSkyChart ??
            Environment.GetEnvironmentVariable("GROUNDWORK_SKY_PARALLEL_CHART") == "1";
        _enableFusedTerrainSky = _replaceSkyColorClear &&
            (fuseTerrainSky ?? Environment.GetEnvironmentVariable("GROUNDWORK_SKY_FUSE_TERRAIN") == "1");
        _flatFusedSky = _enableFusedTerrainSky &&
            (flatFusedSky ?? Environment.GetEnvironmentVariable("GROUNDWORK_SKY_FUSED_FLAT") == "1");
        _enableSkyFallbackAtlas = skyFallbackAtlas ??
            Environment.GetEnvironmentVariable("GROUNDWORK_SKY_FALLBACK_ATLAS") == "1";
        _skyColorClearActivationPending = _replaceSkyColorClear;
        SkyLookupResourceReuseEnabledForTests = SkyLookupPrototypeEnabledForTests && (skyLookupResourceReuse ??
            Environment.GetEnvironmentVariable("GROUNDWORK_SKY_LOOKUP_REUSE_RESOURCES") == "1");
        try
        {
            fixed (IDXGIFactory4** factory = &_factory)
                Check(CreateFactory(0, __uuidof<IDXGIFactory4>(), (void**)factory), "CreateDXGIFactory2");
            lock (DiagnosticStartup)
            {
                // Reserve an in-flight open before releasing the lock. An existing
                // device for the same adapter can be returned by D3D12CreateDevice.
                if (Volatile.Read(ref _activeDevices) == 0)
                {
                    if (!Volatile.Read(ref _openedDevice))
                        _debugLayerEnabled |= enableDebugLayer && !_debugLayerEnabled && TryEnableDebugLayer();
                    _dredEnabled |= enableDred && !_dredEnabled && TryEnableDred();
                }
                DebugLayerEnabled = enableDebugLayer && _debugLayerEnabled;
                DredEnabled = enableDred && _dredEnabled;
                CountDeviceReference();
            }
            var reused = false;
            try
            {
                if (session is not null)
                {
                    _device = session.Attach(out var adapter, out _queue, SkyLookupResourceReuseEnabledForTests, UsesSceneColor);
                    _session = session;
                    reused = _device != null;
                    if (adapter is not null)
                        Adapter = adapter;
                }
                if (_device == null)
                    _device = OpenDevice(warp);
            }
            catch
            {
                UncountDeviceReference();
                throw;
            }
            if (reused)
                Check(_device->GetDeviceRemovedReason(), "Reattach session device");
            if (DebugLayerEnabled)
                ConfigureDebugQueue();
            if (_queue == null)
            {
                var queueDescription = new D3D12_COMMAND_QUEUE_DESC();
                fixed (ID3D12CommandQueue** queue = &_queue)
                    Check(_device->CreateCommandQueue(&queueDescription, __uuidof<ID3D12CommandQueue>(), (void**)queue), "CreateCommandQueue");
            }
            fixed (ID3D12Fence** fence = &_fence)
                Check(_device->CreateFence(0, D3D12_FENCE_FLAGS.D3D12_FENCE_FLAG_NONE, __uuidof<ID3D12Fence>(), (void**)fence), "CreateFence");
            var uploadOptions = new D3D12_FEATURE_DATA_D3D12_OPTIONS16();
            var supported = _device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_D3D12_OPTIONS16,
                &uploadOptions, (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS16)).Value >= 0 &&
                uploadOptions.GPUUploadHeapSupported;
            _meshUploadHeap = supported ? D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_GPU_UPLOAD : D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD;
            // A successive preview volume owner can present its sky/clear mask
            // before compiling the terrain pipelines. The first scene still
            // creates them on this owner before any native draw is recorded.
            if (!deferVolumeTerrainPipeline || !reused || !TwilightPreviewEnabledForTests)
                CreatePipeline();
            if (region is not null)
                ActiveMeshGeometry = PrepareMeshGeometry(region, sessionOrbitalMeshes: sessionOrbitalMeshes);
            else if (meshes is not null)
                ActiveMeshGeometry = PrepareMeshGeometry(meshes);
            else
                CreateCubeGeometry();
            foreach (var frame in _frames)
                frame.Initialize(_device);
            _session?.Retain(_device, _queue, Adapter);
            PrepareGroundTextures(groundTextures);
            RetainTerrainPipelines();
            PrewarmFusedColorPipelines();
            _retirementHooks?.AfterDeviceInitialize?.Invoke(this);
        }
        catch
        {
            try
            {
                if (SkyLookupResourceReuseEnabledForTests)
                    _session?.DiscardParkedSkyLookup();
                ReleaseResources();
            }
            finally { _orbitalCapture?.Detach(_orbitalCaptureOwner); }
            throw;
        }
    }

    internal IDXGIFactory4* Factory => _factory;
    internal ID3D12Device* Device => _device;
    internal ID3D12CommandQueue* Queue => _queue;
    internal bool TerrainPipelineReadyForTests => _pipeline != null && _normalPipeline != null;
    internal int RemovedReason => _device == null ? 0 : _device->GetDeviceRemovedReason().Value;
    internal bool IsRemoved => RemovedReason < 0;
    internal bool IsIdle => _fence != null && _retirement.IsIdle(ReadCompletedValue());

    private ulong ReadCompletedValue()
    {
        var completed = _fence->GetCompletedValue();
        if (_retirementHooks?.CompletedValue is { } observe)
        {
            // A test may hide completion or inject the sentinel, but it cannot
            // fabricate successful retirement or hide an actual removal sentinel.
            var observed = observe(this, completed);
            completed = completed == ulong.MaxValue || observed == ulong.MaxValue
                ? ulong.MaxValue : Math.Min(completed, observed);
        }
        if (completed == ulong.MaxValue)
            _observedFenceSentinel = true;
        _resourceDiagnostics?.Complete(completed);
        RetireSkySolarUpload(completed);
        DrainRetiredSkyTimingForTests(completed);
        return completed;
    }

    internal GpuTarget Attach(ID3D12Resource* backBuffer, int width, int height, bool preservesColorOnPresent = false)
    {
        RequireColorTarget(backBuffer, width, height);
        var (sceneWidth, sceneHeight) = _sceneColorOutput?.SceneExtent(width, height) ?? (width, height);
        if (_depthWidth != sceneWidth || _depthHeight != sceneHeight)
        {
            if (!IsIdle)
                throw new InvalidOperationException("Cannot replace depth while GPU work is outstanding.");

            ReleaseOpticalTarget();
            ReleaseVolumeOpticalTarget();
            ReleaseSceneColorTarget();
            ReleaseOcclusionTarget();
            ReleaseNearLightTarget();
            ReleaseMirrorTextures();
            ReleaseTemporalImages();
            ReleaseObservedResource(_depth);
            _depth = null;
            _depthWidth = 0;
            _depthHeight = 0;
            if (_depthHeap == null)
                _depthHeap = CreateDepthAttachmentHeap();
            var clear = new D3D12_CLEAR_VALUE { Format = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT };
            clear.DepthStencil.Depth = 1;
            _depth = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT,
                Texture(sceneWidth, sceneHeight, _opticalEnabled || UsesSceneColor ? DXGI_FORMAT.DXGI_FORMAT_R32_TYPELESS : DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL),
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE, &clear);
            ObserveResource(_depth, D3D12ResourceOwner.Depth);
            CreateDepthAttachmentViews();
            _depthWidth = sceneWidth;
            _depthHeight = sceneHeight;
            _depthGeneration = checked(_depthGeneration + 1);
        }

        if (UsesSceneColor && _sceneColorTarget is null)
            CreateSceneColorTarget(sceneWidth, sceneHeight);
        if (_opticalEnabled && !_volumeOpticalOnly && !_volumeForegroundOpticalPreview)
            TryPrepareOpticalTarget(sceneWidth, sceneHeight, referenceBindings: !_volumeForegroundOpticalPreview);
        return new GpuTarget(this, backBuffer, width, height, _depthGeneration, preservesColorOnPresent);
    }

    private void RequireColorTarget(ID3D12Resource* target, int width, int height)
    {
        if (target == null || width is < 1 or > RenderPlanLimits.TextureDimension ||
            height is < 1 or > RenderPlanLimits.TextureDimension)
            throw new ArgumentException("A bounded native color target is required.", nameof(target));
        var description = target->GetDesc();
        if (description.Dimension != D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE2D ||
            description.Width != (ulong)width || description.Height != (uint)height ||
            description.Format != DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM || description.MipLevels != 1 ||
            description.DepthOrArraySize != 1 || description.SampleDesc.Count != 1 ||
            (description.Flags & D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET) == 0)
            throw new ArgumentException("The native target does not match the fixed color attachment.", nameof(target));

        ID3D12Device* device = null;
        try
        {
            Check(target->GetDevice(__uuidof<ID3D12Device>(), (void**)&device), "Resolve color target device");
            if (device != _device)
                throw new ArgumentException("The color target belongs to another device.", nameof(target));
        }
        finally
        {
            Release(device);
        }
    }

    internal GpuFrameSubmitResult TryRender(GpuTarget target, in RenderFrame frame, D3D12Renderer owner) =>
        TryRender(target, frame, null, null, owner);

    private GpuFrameSubmitResult TryRender(GpuTarget target, in RenderFrame frame, RenderScene? subsequent,
        Readback? readback, D3D12Renderer? owner, bool damageReadbackForTests = false)
    {
        if (frame.Sky is { Optical: { VolumeForeground: true } })
            return TryRenderVolumeForeground(target, frame, subsequent, readback, owner, damageReadbackForTests);
        if (frame.Sky is { Optical: { VolumeSky: true } })
            return TryRenderVolumeOptical(target, frame, subsequent, readback, owner, damageReadbackForTests);
        var optical = frame.Sky is { Optical: not null };
        if (optical && !HasReferenceOpticalCoverage(frame, owner))
        {
            _lastOpticalStatus = D3D12OpticalStatus.UnsupportedCoverage;
            _resourceDiagnostics?.SetOpticalStatus(_lastOpticalStatus);
            return TryRenderCore(target, frame, subsequent, readback, owner, damageReadbackForTests);
        }
        if (optical && (!ValidOpticalView(frame, subsequent, owner) ||
            ForegroundOpticalReplayForTests && (owner is not null || frame.Scene is null ||
                PropStream is { HasTransparentAssets: true } || subsequent.HasValue || frame.Scene.Value.ShadowOrigin.HasValue)))
        {
            _lastOpticalStatus = D3D12OpticalStatus.InvalidView;
            _resourceDiagnostics?.SetOpticalStatus(_lastOpticalStatus);
            return TryRenderCore(target, frame, subsequent, readback, owner, damageReadbackForTests);
        }
        if (optical && (!_opticalEnabled || _opticalColor == null || _opticalRoot == null || _opticalMapped == null || _opticalPipeline == null || !_opticalPipelinesAvailable ||
            _opticalWidth != SceneTarget(target).Width || _opticalHeight != SceneTarget(target).Height))
        {
            // Optional resources cannot hold protected terrain readiness. The observer reports this branch.
            _lastOpticalStatus = D3D12OpticalStatus.LegacyFallback;
            _resourceDiagnostics?.SetOpticalStatus(_lastOpticalStatus);
            return TryRenderCore(target, frame, subsequent, readback, owner, damageReadbackForTests);
        }
        _lastOpticalStatus = optical ? D3D12OpticalStatus.Ready : D3D12OpticalStatus.Disabled;
        _resourceDiagnostics?.SetOpticalStatus(_lastOpticalStatus);
        _recordingForegroundReplay = optical && ForegroundOpticalReplayForTests;
        SetOpticalPipelineMode(optical);
        _opticalPreparationFailed = false;
        GpuFrameSubmitResult result;
        try
        {
            result = TryRenderCore(target, frame, subsequent, readback, owner, damageReadbackForTests);
        }
        finally { SetOpticalPipelineMode(false); _recordingForegroundReplay = false; }
        if (optical && _opticalPreparationFailed)
        {
            // Exactly one bounded legacy retry after rejected optional preparation/recording.
            // Any recorded optical command list was rejected before native submission.
            _lastOpticalStatus = D3D12OpticalStatus.LegacyFallback;
            _resourceDiagnostics?.SetOpticalStatus(_lastOpticalStatus);
            return TryRenderCore(target, frame, subsequent, readback, owner, damageReadbackForTests);
        }
        return result;
    }

    private GpuFrameSubmitResult TryRenderCore(GpuTarget target, in RenderFrame submittedFrame, RenderScene? subsequent,
        Readback? readback, D3D12Renderer? owner, bool damageReadbackForTests)
    {
        // Normalize only renderer-local draw/cache inputs for a selected fallback. Authorization and capture
        // retain the exact submitted frame, including the requested optical profile.
        var frame = !_recordingOptical && submittedFrame.Sky is { Optical: not null } requested
            ? submittedFrame with { Sky = requested with { Optical = null, Aurora = null, GroundFog = null } } : submittedFrame;
        if (UsesSceneColor)
            frame = SceneLinearFrame(frame);
        var completed = ReadCompletedValue();
        if (completed == ulong.MaxValue)
            throw new GpuNativeException("Read GPU retirement fence after device removal", RemovedReason);
        var context = _frames[_nextFrame];
        if (!_retirement.CanReuse(completed, context.Retirement)
            || _terrainTiming is not null && !_retirement.IsIdle(completed))
            return GpuFrameSubmitResult.Busy;

        BeginSnowGroundFrame();
        var sceneTarget = SceneTarget(target);
        if (_device == null || _queue == null || _depth == null || !target.IsCurrent(this, _depthGeneration)
            || sceneTarget.Width != _depthWidth || sceneTarget.Height != _depthHeight
            || readback is not null && !readback.Matches(this, target)
            || frame.Scene.HasValue && (ActiveMeshGeometry is { } mesh ? !mesh.HasLiveBinding(this) : _cubeGeometry == null)
            || _retirementHooks?.RejectPreparedPlan?.Invoke(frame.Sequence) == true)
            return GpuFrameSubmitResult.Rejected;

        var shadowCpu = BeginShadowCpuScope(reset: true);
        var shadows = frame.Scene is { } scene ? PrepareShadows(sceneTarget, scene) : default;
        EndShadowCpuScope(shadowCpu);
        var hasProps = frame.Scene is { PropOrigin: not null } && PropTerrain.HasValue && PropStream is not null;
        var terrainAppearance = PrepareFrameTerrainMaterials(frame.Scene is { World.IsIdentity: true }, shadows.Constants.Enabled,
            prepareSingleAxis: frame.Sky is null, props: hasProps);
        var water = PrepareWater(frame);
        PrepareMirror(sceneTarget, frame, water, subsequent.HasValue);
        _recordingCloudShadow = PrepareCloudShadow(frame);
        PreparePropWind(frame.Scene);
        PrepareImageEffects(sceneTarget, frame);
        if (frame.Scene is { } propShadowScene)
        {
            shadowCpu = BeginShadowCpuScope();
            shadows = SelectPropShadows(shadows, propShadowScene);
            EndShadowCpuScope(shadowCpu);
        }
        _recordingNearLight = PrepareNearLight(sceneTarget, frame);
        _compositeOwnsOpaque = ReadCompositeOwnsOpaque(frame, owner);
        var lampShadows = SelectLampShadows(frame.Scene);
        var shape = new GpuPassShape(sceneTarget.Width, sceneTarget.Height,
            frame.Scene.HasValue ? ActiveMeshGeometry?.PackedBytes ?? checked((int)(VertexCount * VertexStride)) : 0,
            frame.Scene.HasValue, frame.Sky.HasValue,
            hasProps,
            frame.Scene.HasValue && subsequent.HasValue, shadows.NearKind, shadows.FarKind,
            readback is not null, owner is not null || damageReadbackForTests, frame.Scene.HasValue && !terrainAppearance ? FrameTextureImport() : default,
            terrainAppearance, terrainAppearance || (hasProps && FramePropMaterialAddress != 0) ? _frameTerrainMaterials!.Imports : default,
            TransparentPropsAfterSky: !_recordingOptical && TwilightPreviewEnabledForTests && hasProps && frame.Sky.HasValue &&
                PropStream is { HasTransparentAssets: true }, SkyAfterOpaque: _recordingOptical || TwilightPreviewEnabledForTests,
            SkyReplacesColorClear: !_recordingOptical && _replaceSkyColorClear && frame.Scene.HasValue && frame.Sky.HasValue && !subsequent.HasValue,
            SkyInitializesColor: !_recordingOptical && _skyInitializesColor && frame.Scene is null && frame.Sky.HasValue && subsequent is null,
            PropMaterialConstants: hasProps && FramePropMaterialAddress != 0, Optical: _recordingOptical,
            VolumeOptical: _recordingVolumeOptical && !_recordingVolumeForeground, ForegroundReplay: _recordingForegroundReplay,
            ForegroundWorld: _recordingVolumeForeground, SceneColor: UsesSceneColor, AmbientOcclusion: _recordingNearLight || PrepareAmbientOcclusion(frame),
            OutputWidth: target.Width, OutputHeight: target.Height, Rain: PrepareRain(frame),
            Water: water == WaterView.Surface, Underwater: water == WaterView.Underwater,
            CompositeOwnsOpaque: _compositeOwnsOpaque,
            PropShadows: shadows.Props is not null || _lampShadowProps is not null, LampShadows: lampShadows,
            PropsReceiveShadows: hasProps && shadows.Constants.Enabled && ReceivesPropShadows(frame.Scene!.Value),
            TemporalAntialiasing: PrepareTemporalAntialiasing(sceneTarget, frame, subsequent.HasValue), ImageExposure: RecordsImageExposure, ImageGlow: RecordsImageGlow,
            UserInterface: PrepareInterface(),
            Lightning: PrepareLightning(frame), CompositeLightsGround: CompositeLightsGround(frame),
            Smoke: PrepareSmoke(frame, sceneTarget),
            NearLight: _recordingNearLight,
            Spray: water == WaterView.Surface && PrepareSpray(frame, sceneTarget),
            Particles: PrepareParticles(frame),
            Plumes: PreparePlumes(frame),
            Haze: water != WaterView.Underwater && !subsequent.HasValue && PrepareHaze(frame),
            Mirror: _recordingMirror, GroundMirror: _recordingGroundMirror);
        // An interface covers the scene, so its buffer is no source for the next frame.
        var reusableColor = _recordingOptical || UsesSceneColor || shape.UserInterface ? null : ReusableAtlasColor(target, frame, shape, damageReadbackForTests);
        // A rebuilt cascade must run even when a physical back buffer still
        // contains the exact output of this scene and its old cascades.
        var reuseColor = !damageReadbackForTests && shape.Near != ShadowPassKind.Draw && shape.Far != ShadowPassKind.Draw &&
            shape.LampShadows != ShadowPassKind.Draw &&
            reusableColor.HasValue && target.AtlasColor == reusableColor;
        // The primary scene and target extent stay fixed across recording retries.
        var terrainPreparation = new FrameTerrainPreparation(_retirementHooks?.AfterTerrainConstantsPrepared, primary: true, _groundLayers != null);
        var skyPreparation = new FrameSkyPreparation(this);
        var damage = reuseColor ? null : FindAtlasDamage(target, reusableColor, ref terrainPreparation);
        if (damage.HasValue && frame.Sky is { } damageSky && frame.Scene is { } damageScene &&
            !CanReuseFusedDamage(target, damageScene, damageSky, ref terrainPreparation, ref skyPreparation))
        {
            // A new mesh can lose the full-frame fused host. Refresh the
            // entire buffer before switching away from the cached sky color.
            damage = null;
            reusableColor = null;
        }
        reuseColor |= !damageReadbackForTests && damage is { PixelCount: 0 };
        if (damage is { PixelCount: 0 })
            damage = null;
        shape = shape with { PreserveColor = damage is { PixelCount: > 0 } };
        if (GetPassPlan(shape) is not { } plan)
        {
            if (!terrainAppearance && FramePropMaterialAddress == 0)
                return GpuFrameSubmitResult.Rejected;
            shape = shape with { MaterialConstants = false, PropMaterialConstants = false, MaterialMaps = default };
            if (GetPassPlan(shape) is not { } fallback)
                return GpuFrameSubmitResult.Rejected;
            terrainAppearance = false;
            FrameTerrainMaterialAddress = 0;
            FramePropMaterialAddress = 0;
            reusableColor = null;
            reuseColor = false;
            damage = null;
            plan = fallback;
        }

        if (frame.Scene.HasValue && _pipeline == null)
            CreatePipeline();

        var terrainPbr = !terrainAppearance && TryPrepareTerrainPbr(frame.Scene, shadows.Constants.Enabled);
        if (_recordingOptical && (!_recordingVolumeOptical || _recordingVolumeForeground) && !PrepareOpticalDrawPipelines(hasProps, frame.Scene))
        {
            _opticalPreparationFailed = true;
            return GpuFrameSubmitResult.Rejected;
        }
        if (_recordingVolumeForeground && !(_volumeOpticalAdmission.SessionGlobe
            ? TryPrepareSessionGlobeExtras(frame, out _volumeOpticalReason)
            : owner is not null && TryPrepareVolumeForegroundExtras(sceneTarget, frame, owner, _volumeOpticalAdmission, out _volumeOpticalReason)))
        {
            _volumeOpticalPreparationFailed = true;
            return GpuFrameSubmitResult.Rejected;
        }
        var submitted = false;
        D3D12PropCells? deferredProps = null;
        try
        {
            const int maxRecordings = 3;
            for (var attempt = 0; attempt < maxRecordings; attempt++)
            {
                if (_recordingVolumeOptical && !PrepareVolumeOpticalDrawPipelines(hasProps, frame.Scene))
                {
                    _volumeOpticalPreparationFailed = true;
                    return GpuFrameSubmitResult.Rejected;
                }
                if (_recordingOptical && (!_recordingVolumeOptical || _recordingVolumeForeground) && !_opticalPipelinesAvailable)
                {
                    _opticalPreparationFailed = true;
                    return GpuFrameSubmitResult.Rejected;
                }
                BeginFrameRecordingMeasurement();
                Check(context.Allocator->Reset(), "Reset allocator");
                Check(context.Commands->Reset(context.Allocator, _pipeline), "Reset command list");
                BeginPropMeasurement(context.Commands, frame.Sequence);
                _recordedSolarUpload = false;
                _recordedSkySolarTable = false;
                _recordedSkyPrefilter = false;
                _recordedFusedMaterialPrefix = false;
                _recordedDamageTerrainBatchesSkipped = 0;
                _recordedDamageTerrainVerticesSkipped = 0;
                _recordedDamageSkyTailOnly = false;
                _recordedDamageFlatClearOnly = false;
                _recordedDamageFlatTerrainClear = false;
                _recordedDamageEmptyClear = false;
                _recordedAtlasRectCapture = null;
                _recordedAtlasRectRestore = false;
                _recordedAtlasTerrainOverPreservedColor = false;
                BeginOrbitalCapture(target, submittedFrame, reuseColor, damage.HasValue, subsequent.HasValue);
                _recordedInterface = false;
                if (_recordingOptical || UsesSceneColor || shape.UserInterface) _orbitalRecording?.MarkUnsupportedComposition();
                ShadowTimingLayout timingLayout;
                if (reuseColor)
                    RecordPreservedAtlasColor(context.Commands, target, frame.Sky.HasValue, out timingLayout);
                else
                {
                    // The depth certificate and prop recording must see the same staged and resident cut.
                    // Recorded prop shadows and props read the same payload records.
                    var propRecordGate = (shadows.DrawsProps ? shadows.Props!.Gate : null) ?? _lampShadowProps?.Gate ??
                        (_enableFusedTerrainSky && shape.Props && frame.Sky.HasValue ? PropStream?.Gate : null);
                    if (propRecordGate is not null) Monitor.Enter(propRecordGate);
                    try
                    {
                        Record(context.Commands, target, frame, subsequent, readback, shadows, plan, terrainPbr,
                            terrainAppearance, ref terrainPreparation, ref skyPreparation, out timingLayout, damage);
                    }
                    finally
                    {
                        if (propRecordGate is not null) Monitor.Exit(propRecordGate);
                    }
                }
                EndPropMeasurement(context.Commands, readback is not null, _orbitalRecording?.Requested == true);
                Check(context.Commands->Close(), "Close command list");
                if (_recordingForegroundReplay && _opticalPreparationFailed)
                    return GpuFrameSubmitResult.Rejected;
                if (_recordingVolumeOptical && !VolumeOpticalOpaqueRecordIsComplete(hasProps))
                {
                    // This command list is never executed. A skipped/aborted opaque
                    // pass cannot turn its missing depth into optical NoHit coverage.
                    _volumeOpticalPreparationFailed = true;
                    return GpuFrameSubmitResult.Rejected;
                }
                if (attempt == 0 && _retirementHooks?.RejectRecordedPlan?.Invoke(frame.Sequence) == true)
                    return GpuFrameSubmitResult.Rejected;

                _retirementHooks?.BeforeValidateRecordedBindings?.Invoke(frame.Sequence, attempt);

                // Hold the recorded prop cut through Execute and Signal. Check the
                // volume authority immediately before the native submission.
                var reusedProps = reuseColor ? reusableColor?.Props : null;
                var propGate = _recordingVolumeOptical ? _volumeOpticalAdmission.Props?.Stream.Gate ?? _propFrameStream?.Gate :
                    reusedProps?.Stream.Gate ?? _propFrameStream?.Gate;
                var textureGate = owner?.RecordedTextureGate;
                if (propGate is not null) Monitor.Enter(propGate);
                textureGate?.Enter();
                bool textureIsCurrent;
                try
                {
                    textureIsCurrent = owner is null || owner.RecordedTextureIsCurrent();
                    if (textureIsCurrent && PropsMatch())
                    {
                        if (owner is not null && !owner.AuthorizeRecordedFrame(submittedFrame))
                            return GpuFrameSubmitResult.Rejected;
                        textureIsCurrent = owner is null || owner.RecordedTextureIsCurrent();
                        if (textureIsCurrent && PropsMatch())
                        {
                            // The texture view is sealed for this submission. Only
                            // this owner can release its exact native binding.
                            if (owner?.SealOrbitObservationCut != true)
                            {
                                textureGate?.Exit();
                                textureGate = null;
                            }
                            var commands = (ID3D12CommandList*)context.Commands;
                            var next = BeginQueueWork();
                            _resourceDiagnostics?.BeginDraw(frame.Sequence, next);
                            _retirementHooks?.BeforeExecute?.Invoke(frame.Sequence);
                            // From here the linear target holds an image that the window does not show yet.
                            _sceneImagePresented = _sceneImageInherited = false;
                            _queue->ExecuteCommandLists(1, &commands);
                            MarkPropMeasurementExecuted();
                            Check(SignalQueueWork(next), "Signal queue");
                            if (reuseColor)
                                PublishPreservedAtlasColor(frame.Sky.HasValue);
                            else if (_recordedAtlasDamage is { } written)
                                PublishAtlasDamage(frame.Sky.HasValue, written);
                            PublishAtlasRect();
                            // An observation may begin only after any already
                            // authorized qualification redraw is on the queue.
                            textureGate?.Exit();
                            textureGate = null;
                            if (_recordedSolarUpload)
                                _skySolarUploadFence = next;
                            _terrainTiming?.Publish(frame.Sequence, frame.Scene.HasValue, timingLayout);
                            _resourceDiagnostics?.Signal(next, draw: true);
                            context.Retirement = next;
                            _nextFrame = (_nextFrame + 1) % _frames.Length;
                            PublishTemporalClouds();
                            PublishTemporalAntialiasing();
                            PublishImageEffects();
                            PublishCloudNoise();
                            PublishSmoke();
                            var recordedProps = _propAdmissionPrepared && _propReportReady && _propFrameStream == reusableColor?.Props?.Stream;
                            var propCpuStart = BeginPropCpuScope();
                            PublishRecordedProps(deferredProps, frame.Sequence);
                            EndPropCpuScope(propCpuStart);
                            SubmitPropMeasurement(frame.Sequence, next);
                            if (reusedProps is { } preserved)
                                preserved.Stream.Statistics = PropStatistics(0, 0);
                            // Only cache an accepted physical buffer with a settled prop cut.
                            var propsAreReusable = reusableColor?.Props is not { } expected ||
                                reuseColor || recordedProps && ReadReusablePropColor() == expected;
                            target.AtlasColor = propsAreReusable && (reuseColor || _recordedFusedTerrainSky || !frame.Sky.HasValue)
                                ? reusableColor : null;
                            PublishInterface(next);
                            PublishShadows(shadows);
                            PublishParticles();
                            PublishLampShadows();
                            PublishShadowCpuMeasurement(frame.Sequence);
                            PublishOrbitalCapture(target, next);
                            submitted = true;
                            PublishSkyQualificationForTests(frame.Sequence, next);
                            PublishSkySolarTable();
                            PublishSkyAtlasPrefilter();
                            PublishFusedTerrainSky();
                            if (_skyColorClearActivationPending && shape.SkyReplacesColorClear)
                                ReportSkyColorClearReplacement();
                            return GpuFrameSubmitResult.Submitted;
                        }
                    }
                }
                finally
                {
                    textureGate?.Exit();
                    if (propGate is not null) Monitor.Exit(propGate);
                }

                bool PropsMatch() => (!_recordingVolumeOptical || VolumeOpticalAdmissionIsCurrent()) &&
                    (reusedProps is { } expected ? ReadReusablePropColor() == expected : RecordedPropsAreCurrent());

                // Paired legacy/HDR props cannot be retried as a terrain-only optical list.
                if (_recordingForegroundReplay || _recordingVolumeOptical)
                {
                    if (_recordingForegroundReplay) _opticalPreparationFailed = true;
                    if (_recordingVolumeOptical) _volumeOpticalPreparationFailed = true;
                    return GpuFrameSubmitResult.Rejected;
                }

                // A producer can start work between looking up a preserved
                // buffer and submitting it. Record the normal prop pass on retry.
                if (reusedProps.HasValue && textureIsCurrent)
                {
                    reuseColor = false;
                    reusableColor = null;
                    continue;
                }

                // Drop the stale prop cut and keep current material bindings for the retry.
                // A stale texture cut falls back to numeric terrain materials for protected content.
                deferredProps ??= _propFrameStream;
                AbortRecordedProps();
                shadows = shadows with { Props = null };
                AbortLampPropShadows();
                _propShadowDraws = _propShadowInstances = 0;
                PropShadowTriangles = 0;
                if (!textureIsCurrent)
                {
                    reusableColor = null;
                    reuseColor = false;
                    damage = null;
                    owner!.ClearFrameTexture(this);
                    terrainAppearance = false;
                    shape = shape with { Texture = default, MaterialConstants = false, PropMaterialConstants = false, MaterialMaps = default, PreserveColor = false };
                }
                FramePropMaterialAddress = 0;
                if (attempt == maxRecordings - 1 || GetPassPlan(shape with
                    { Props = false, TransparentPropsAfterSky = false, PropMaterialConstants = false, PropShadows = false, PropsReceiveShadows = false,
                        MaterialMaps = terrainAppearance ? _frameTerrainMaterials!.Imports : default }) is not { } terrainPlan)
                    return GpuFrameSubmitResult.Rejected;
                plan = terrainPlan;
                terrainPbr = !terrainAppearance && TryPrepareTerrainPbr(frame.Scene, shadows.Constants.Enabled);
            }
            return GpuFrameSubmitResult.Rejected;
        }
        finally
        {
            var propCpuStart = BeginPropCpuScope();
            AbortRecordedProps();
            EndPropCpuScope(propCpuStart);
            AbortPropMeasurement();
            _orbitalRecording?.Abort();
            if (!submitted)
                InvalidateShadowCache();
        }
    }

    private void ReportSkyColorClearReplacement()
    {
        _skyColorClearActivationPending = false;
        try { Console.WriteLine("SKY COLOR COVERAGE active opaque and sky replace color clear"); }
        catch (IOException) { }
    }

    private ValidatedRenderPlan? GetPassPlan(in GpuPassShape shape)
    {
        ref readonly var last = ref _passPlans[_lastPassPlan];
        if (last.Plan is not null && last.Shape == shape)
            return last.Plan;

        for (var index = 0; index < _passPlans.Length; index++)
        {
            ref readonly var entry = ref _passPlans[index];
            if (entry.Plan is not null && entry.Shape == shape)
            {
                _lastPassPlan = index;
                return entry.Plan;
            }
        }

        if (!GpuPassPlan.TryCreate(shape, out var plan))
            return null;

        // Descriptions have only symbolic slots. The actual bindings are checked separately
        // on every use, including after resize or a new target reusing the same extent.
        _passPlans[_nextPassPlan] = (shape, plan);
        _lastPassPlan = _nextPassPlan;
        _nextPassPlan = (_nextPassPlan + 1) % _passPlans.Length;
        return plan;
    }

    internal ulong BeginQueueWork() => _retirement.BeginSubmission();

    internal int? InjectedPresentFailure() => _retirementHooks?.PresentFailure?.Invoke(this);

    internal void ObserveNativePresentForTests(ulong fence, int result) =>
        _retirementHooks?.AfterNativePresent?.Invoke(fence, result);

    internal HRESULT SignalQueueWork(ulong value)
    {
        if (_retirementHooks?.SignalFailure?.Invoke(this, value) is int failure)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(failure, 0);
            return new HRESULT(failure);
        }

        var result = _queue->Signal(_fence, value);
        if (result.Value >= 0)
            _retirement.CompleteSignal(value);
        return result;
    }

    internal bool WakeOnQueueRetirement(WaitHandle wake)
    {
        // The renderer holds the wake event until native work and its fence settle.
        // Keep the existing bounded retirement poll if registration fails.
        return _fence->SetEventOnCompletion(_retirement.Submitted, (HANDLE)wake.SafeWaitHandle.DangerousGetHandle()).Value >= 0;
    }

    public void Dispose() => DisposeCore(healthyStop: false);

    internal ulong DisposeAfterHealthyStop() => DisposeCore(healthyStop: true);

    private ulong DisposeCore(bool healthyStop)
    {
        var idle = IsIdle;
        var removed = (_fence != null && !idle || _resourceDiagnostics is not null || healthyStop) && IsRemoved;
        if (_fence != null && !idle && !removed)
            throw new InvalidOperationException("GPU resources are still owned by an unretired submission.");
        if (_resourceDiagnostics is not null && removed)
            _resourceDiagnostics.NoteCustody(D3D12CustodyStatus.ConfirmedRemoval);
        var session = _session;
        ulong parkedStamp = 0;
        if (healthyStop && SkyLookupResourceReuseEnabledForTests && idle && !removed &&
            ReadObservedCustody() == D3D12CustodyStatus.None)
            parkedStamp = TryParkSkyLookupStorage();
        if (parkedStamp == 0 && SkyLookupResourceReuseEnabledForTests)
            session?.DiscardParkedSkyLookup();
        try
        {
            ReleaseResources();
            return parkedStamp;
        }
        catch
        {
            if (parkedStamp != 0)
                session?.DiscardParkedSkyLookup(parkedStamp);
            throw;
        }
        finally
        {
            _orbitalCapture?.Detach(_orbitalCaptureOwner);
        }
    }

    private ID3D12Device* OpenDevice(bool warp)
    {
        if (warp)
        {
            IDXGIAdapter1* adapter = null;
            Check(_factory->EnumWarpAdapter(__uuidof<IDXGIAdapter1>(), (void**)&adapter), "EnumWarpAdapter");
            try
            {
                DXGI_ADAPTER_DESC1 description;
                Check(adapter->GetDesc1(&description), "GetDesc1");
                var device = TryOpenDevice(adapter, description);
                return device != null ? device : throw new PlatformNotSupportedException("WARP lacks feature level 11_0 or shader model 6.0.");
            }
            finally
            {
                Release(adapter);
            }
        }

        for (uint index = 0; ; index++)
        {
            IDXGIAdapter1* adapter = null;
            var result = _factory->EnumAdapters1(index, &adapter);
            if (result.Value == AdapterNotFound)
                break;
            Check(result, "EnumAdapters1");
            try
            {
                DXGI_ADAPTER_DESC1 description;
                Check(adapter->GetDesc1(&description), "GetDesc1");
                if ((description.Flags & (uint)DXGI_ADAPTER_FLAG.DXGI_ADAPTER_FLAG_SOFTWARE) == 0)
                {
                    var device = TryOpenDevice(adapter, description);
                    if (device != null)
                        return device;
                }
            }
            finally
            {
                Release(adapter);
            }
        }

        throw new PlatformNotSupportedException("No hardware adapter supports D3D12 feature level 11_0 and shader model 6.0.");
    }

    private ID3D12Device* TryOpenDevice(IDXGIAdapter1* adapter, DXGI_ADAPTER_DESC1 description)
    {
        ID3D12Device* device = null;
        if (CreateDevice((IUnknown*)adapter, D3D_FEATURE_LEVEL.D3D_FEATURE_LEVEL_11_0, __uuidof<ID3D12Device>(), (void**)&device) < 0)
            return null;

        Volatile.Write(ref _openedDevice, true);
        var shader = new D3D12_FEATURE_DATA_SHADER_MODEL { HighestShaderModel = D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_0 };
        try
        {
            if (device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_SHADER_MODEL, &shader,
                (uint)sizeof(D3D12_FEATURE_DATA_SHADER_MODEL)).Value < 0 ||
                shader.HighestShaderModel < D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_0)
                return null;

            Adapter = DescribeAdapter(adapter, description);
            var selected = device;
            device = null;
            return selected;
        }
        finally
        {
            Release(device);
        }
    }

    private void ReleaseResources()
    {
        DisposePropMeasurements();
        foreach (var frame in _frames)
            frame.Dispose();
        ReleaseObservedResource(_depth);
        Release(_depthHeap);
        ActiveMeshGeometry?.Dispose();
        ActiveMeshGeometry = null;
        ReleaseObservedResource(_cubeGeometry);
        ReleaseSkyLookup();
        ReleaseSkySolarTable();
        ReleaseFusedTerrainSky();
        ReleaseAtlasRect();
        Release(_skyPipeline);
        Release(_skyRoot);
        _skyPipeline = null;
        _skyRoot = null;
        Release(_skySunlitPipeline);
        Release(_skySunlitRoot);
        _skySunlitPipeline = null;
        _skySunlitRoot = null;
        _presentReadback?.Dispose();
        _presentReadback = null;
        ReleasePropShadows();
        ReleaseProps();
        ReleaseTerrainMaterialConstants();
        ReleaseTextures();
        ReleaseShadows();
        Release(_normalPipeline);
        _normalPipeline = null;
        ReleasePbrPipeline();
        ReleaseTerrainAppearancePipelines();
        _terrainTiming?.Dispose();
        _terrainTiming = null;
        Release(_pipeline);
        Release(_root);
        ReleaseOpticalResources();
        ReleaseVolumeOpticalResources();
        ReleaseLightning();
        ReleaseSmoke();
        ReleaseRain();
        ReleaseSpray();
        ReleaseParticles();
        ReleasePlumes();
        ReleaseHaze();
        ReleaseSnowGround();
        ReleaseGroundTextures();
        ReleaseLamps();
        ReleaseLampShadows();
        ReleasePlanetLight();
        ReleaseWater();
        ReleaseMirror();
        ReleaseAmbientOcclusion();
        ReleaseNearLight();
        ReleaseTemporalAntialiasing();
        ReleaseSceneOutput();
        ReleaseInterface();
        Release(_fence);
        Release(_queue);
        _depth = _cubeGeometry = null;
        _depthHeap = null;
        _pipeline = null;
        _root = null;
        _fence = null;
        _queue = null;
        try
        {
            FinishDebugReport();
        }
        finally
        {
            if (_device != null)
            {
                Release(_device);
                UncountDeviceReference();
            }
            Release(_factory);
            _device = null;
            _factory = null;
            _session?.Detach();
            _session = null;
        }
    }

    private sealed class Frame : IDisposable
    {
        internal ID3D12CommandAllocator* Allocator;
        internal ID3D12GraphicsCommandList* Commands;
        internal ulong Retirement;

        internal void Initialize(ID3D12Device* device)
        {
            fixed (ID3D12CommandAllocator** allocator = &Allocator)
                Check(device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT,
                    __uuidof<ID3D12CommandAllocator>(), (void**)allocator), "CreateCommandAllocator");
            fixed (ID3D12GraphicsCommandList** commands = &Commands)
                Check(device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT, Allocator,
                    null, __uuidof<ID3D12GraphicsCommandList>(), (void**)commands), "CreateCommandList");
            Check(Commands->Close(), "Close initial command list");
        }

        public void Dispose()
        {
            Release(Commands);
            Release(Allocator);
            Commands = null;
            Allocator = null;
        }
    }
}

internal sealed unsafe class GpuTarget : IDisposable
{
    private readonly GpuDevice _owner;
    private readonly ulong _depthGeneration;
    private ID3D12DescriptorHeap* _heap;
    private ID3D12Resource* _buffer;
    internal int Width { get; }
    internal int Height { get; }
    internal bool PreservesColorOnPresent { get; }
    internal GpuDevice.AtlasColorKey? AtlasColor { get; set; }
    internal long CaptureRenderOwner { get; set; }
    internal ulong CaptureRenderSequence { get; set; }
    internal ulong CaptureRenderFence { get; set; }
    internal long CaptureColorOwner { get; set; }
    internal ulong CaptureColorSequence { get; set; }
    internal ulong CaptureColorFence { get; set; }
    internal ID3D12Resource* Buffer => _buffer;
    internal D3D12_CPU_DESCRIPTOR_HANDLE Rtv => _heap->GetCPUDescriptorHandleForHeapStart();

    internal GpuTarget(GpuDevice owner, ID3D12Resource* buffer, int width, int height, ulong depthGeneration,
        bool preservesColorOnPresent, D3D12ResourceOwner resourceOwner = D3D12ResourceOwner.Presentation)
    {
        _owner = owner;
        _depthGeneration = depthGeneration;
        _heap = CreateHeap(owner.Device, D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
        owner.Device->CreateRenderTargetView(buffer, null, Rtv);
        _buffer = buffer;
        owner.ObserveResource(buffer, resourceOwner);
        Width = width;
        Height = height;
        PreservesColorOnPresent = preservesColorOnPresent;
    }

    internal bool IsCurrent(GpuDevice owner, ulong depthGeneration) =>
        _buffer != null && _heap != null && ReferenceEquals(owner, _owner) && depthGeneration == _depthGeneration;

    /// <summary>Gives the buffer to another owner.</summary>
    internal void Forget()
    {
        _owner.ForgetObservedResource(_buffer);
        _buffer = null;
        Dispose();
    }

    public void Dispose()
    {
        AtlasColor = null;
        Release(_heap);
        if (_buffer != null)
            _owner.ReleaseObservedResource(_buffer);
        _heap = null;
        _buffer = null;
    }
}
