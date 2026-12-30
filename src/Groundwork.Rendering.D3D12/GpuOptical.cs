using System.Numerics;
using Groundwork.Rendering.Optics;
using Groundwork.Rendering.Materials;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

/// <summary>Actual selected output branch. No visibility, content, or fence authority.</summary>
public enum D3D12OpticalStatus { Disabled, Ready, LegacyFallback, InvalidView, UnsupportedCoverage, ReadyRasterSky, ReadyRasterForeground }

internal sealed unsafe partial class GpuDevice
{
    // Internal offscreen-only prerequisite fixture. This is not current-world admission.
    internal bool ForegroundOpticalReplayForTests { get; set; }
    private bool _recordingForegroundReplay;
    internal const float OpticalMaximumOpaqueEmission = 1e30f;
    internal const float SceneColorMaximumOpaqueEmission = 32768;
    internal const float OpticalMaximumNormalStrength = 1_000_000;
    // LOCAL MEASUREMENT SWITCH, never committed.
    internal static readonly int OpticalMaximumPixels = int.TryParse(Environment.GetEnvironmentVariable("GROUNDWORK_DIAG_SCENE_PIXELS"), out var diag) ? diag : 1920 * 1080;
    internal static readonly ulong DiagMemoryScale = (ulong)((OpticalMaximumPixels + 1920 * 1080 - 1) / (1920 * 1080));
    internal const int OpticalConstantStride = 512;
    private static readonly ulong OpticalMaximumAlignedColorBytes = DiagMemoryScale * 36 * 1024 * 1024;
    private readonly bool _opticalEnabled;
    private ID3D12Resource* _opticalColor;
    private ID3D12Resource* _opticalConstants;
    private byte* _opticalMapped;
    private ID3D12DescriptorHeap* _opticalRtv;
    private ID3D12RootSignature* _opticalRoot;
    private ID3D12PipelineState* _opticalPipeline;
    private int _opticalWidth, _opticalHeight;
    private D3D12OpticalStatus _lastOpticalStatus;
    private bool _opticalPreparationFailed;
    internal D3D12OpticalStatus OpticalStatusForTests => _lastOpticalStatus;
    private uint OpticalFirstDescriptor => FirstTextureDescriptor + MaxTextureSlots +
        (_enableFusedTerrainSky ? AtlasResourceCount + 1u : 0u);

    private bool TryPrepareOpticalTarget(int width, int height, bool referenceBindings = true)
    {
        if ((long)width * height > OpticalMaximumPixels) return false;
        if (_opticalColor != null && _opticalWidth == width && _opticalHeight == height) return true;
        if (!IsIdle) return false;
        ReleaseOpticalTarget();
        try
        {
            var description = Texture(width, height, DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT,
                D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET);
            var allocation = _device->GetResourceAllocationInfo(1, 1, &description).SizeInBytes;
            if (allocation == 0 || allocation > OpticalMaximumAlignedColorBytes) return false;
            var clear = new D3D12_CLEAR_VALUE { Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT };
            _opticalColor = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, description,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, &clear);
            ObserveResource(_opticalColor, D3D12ResourceOwner.Optical, allocation);
            _opticalRtv = CreateHeap(_device, D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
            _device->CreateRenderTargetView(_opticalColor, null, _opticalRtv->GetCPUDescriptorHandleForHeapStart());
            EnsureFrameSrv();
            WriteTextureSrv(_opticalColor, DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT, OpticalFirstDescriptor);
            WriteTextureSrv(_depth, DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT, OpticalFirstDescriptor + 1);
            if (referenceBindings && _opticalConstants == null)
            {
                _opticalConstants = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                    Buffer((ulong)(_frames.Length * OpticalConstantStride)), D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
                ObserveResource(_opticalConstants, D3D12ResourceOwner.Optical);
                void* mapped = null;
                var unread = new D3D12_RANGE();
                Check(_opticalConstants->Map(0, &unread, &mapped), "Map optical frame constants");
                _opticalMapped = (byte*)mapped;
            }
            if (referenceBindings && _opticalRoot == null)
            {
                _opticalRoot = CreateOpticalRoot();
                _opticalPipeline = CreateFramePipeline(_opticalRoot, sky: true, opticalComposite: true);
            }
            _opticalWidth = width;
            _opticalHeight = height;
            return true;
        }
        catch (GpuNativeException error) when (error.HResult is TextureOutOfMemory or TextureUnsupported && !IsRemoved)
        {
            ReleaseOpticalTarget();
            if (_opticalConstants != null && _opticalMapped == null)
            {
                ReleaseObservedResource(_opticalConstants);
                _opticalConstants = null;
            }
            if (_opticalRoot != null && _opticalPipeline == null)
            {
                Release(_opticalRoot);
                _opticalRoot = null;
            }
            return false;
        }
    }

    private ID3D12RootSignature* CreateOpticalRoot()
    {
        D3D12_DESCRIPTOR_RANGE range = new()
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = 2,
        };
        D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[2];
        parameters[0] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV };
        parameters[1] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &range },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        D3D12_ROOT_SIGNATURE_DESC description = new() { NumParameters = 2, pParameters = parameters };
        ID3DBlob* blob = null;
        ID3DBlob* error = null;
        try
        {
            Check(SerializeRootSignature(&description, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1,
                &blob, &error), "Serialize optical root");
            ID3D12RootSignature* root = null;
            var result = _device->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(),
                __uuidof<ID3D12RootSignature>(), (void**)&root);
            if (result.Value < 0) Release(root);
            Check(result, "Create optical root");
            return root;
        }
        finally { Release(error); Release(blob); }
    }

    private static bool HasReferenceOpticalCoverage(in RenderFrame frame, D3D12Renderer? owner)
    {
        if (owner?.RequiresCurrentWorldOpticalCoverage == true || frame.Sky is not { Optical: { ReferenceBody: true } } sky)
            return false;
        if (frame.Scene is not { } scene) return true;
        var outer = Math.Max(sky.AtmosphereRadiusMeters, sky.Aurora is { } aurora
            ? (double)sky.PlanetRadiusMeters + aurora.BaseAltitudeMeters + aurora.ThicknessMeters : sky.PlanetRadiusMeters);
        if (sky.Clouds is { } clouds) outer = Math.Max(outer, (double)sky.PlanetRadiusMeters + clouds.BaseAltitudeMeters + clouds.ThicknessMeters);
        var eyeLength = Math.Sqrt((double)sky.EyeMeters.X * sky.EyeMeters.X +
            (double)sky.EyeMeters.Y * sky.EyeMeters.Y + (double)sky.EyeMeters.Z * sky.EyeMeters.Z);
        return scene.FarPlane >= eyeLength + outer;
    }

    private bool ValidOpticalView(in RenderFrame frame, RenderScene? subsequent, D3D12Renderer? owner)
    {
        if (subsequent.HasValue || owner?.RequiresCurrentWorldOpticalCoverage == true ||
            frame.Sky is not { Optical: { } profile } sky || !profile.IsValid || !profile.ReferenceBody ||
            sky.Clouds is { } requestedClouds && !CloudNativeProfileIsSupported(requestedClouds, sky.PlanetRadiusMeters) ||
            sky.EyeMeters.LengthSquared() < sky.PlanetRadiusMeters * (double)sky.PlanetRadiusMeters ||
            PropStream is { HasTransparentAssets: true }) return false;
        if (frame.Scene is not { } scene) return true;
        var outer = Math.Max(sky.AtmosphereRadiusMeters, sky.Aurora is { } aurora
            ? (double)sky.PlanetRadiusMeters + aurora.BaseAltitudeMeters + aurora.ThicknessMeters : sky.PlanetRadiusMeters);
        if (sky.Clouds is { } clouds) outer = Math.Max(outer, (double)sky.PlanetRadiusMeters + clouds.BaseAltitudeMeters + clouds.ThicknessMeters);
        var eyeLength = Math.Sqrt((double)sky.EyeMeters.X * sky.EyeMeters.X +
            (double)sky.EyeMeters.Y * sky.EyeMeters.Y + (double)sky.EyeMeters.Z * sky.EyeMeters.Z);
        if (scene.FarPlane < eyeLength + outer) return false;
        return (scene.PropOrigin ?? profile.SceneOrigin) is { } origin &&
            OpticalViewMatchesSky(scene, sky, origin, scene.PropOrigin.HasValue ? scene.PropEye : null);
    }

    /// <summary>The sky and the scene must describe one camera. A null eye is taken from the view matrix.</summary>
    private static bool OpticalViewMatchesSky(in RenderScene scene, in RenderSky sky, PropPoint origin, PropPoint? canonicalEye)
    {
        var lens = Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView, 1, scene.NearPlane, scene.FarPlane);
        if (!float.IsFinite(lens.M33) || !float.IsFinite(lens.M43) ||
            !(lens.M43 / sky.PlanetRadiusMeters < 0)) return false;
        var forward = -new Vector3(scene.View.M13, scene.View.M23, scene.View.M33);
        var up = new Vector3(scene.View.M12, scene.View.M22, scene.View.M32);
        if (!Matrix4x4.Invert(scene.View, out var inverse) ||
            MathF.Abs(scene.VerticalFieldOfView - sky.VerticalFieldOfView) > 0.0001f ||
            Vector3.DistanceSquared(forward, sky.Forward) > 0.000001f ||
            Vector3.DistanceSquared(up, sky.Up) > 0.000001f) return false;
        if (!origin.IsValid) return false;
        var local = inverse.Translation;
        var eye = canonicalEye ?? new PropPoint(origin.X + local.X, origin.Y + local.Y, origin.Z + local.Z);
        if (!eye.IsValid) return false;
        var expectedLocal = new Vector3((float)(eye.X - origin.X), (float)(eye.Y - origin.Y),
            (float)(eye.Z - origin.Z));
        var expectedEye = new Vector3((float)eye.X, (float)eye.Y, (float)eye.Z);
        // Reject unrepresentable or unre-based local views before squared-distance arithmetic.
        var localLimit = 128.0 * sky.PlanetRadiusMeters;
        if (!Finite(local) || !Finite(expectedLocal) || !Finite(expectedEye) ||
            MaxAbs(local) > localLimit || MaxAbs(expectedLocal) > localLimit) return false;
        if (scene.Sunlight is { } sunlight &&
            Vector3.DistanceSquared(Vector3.Normalize(sunlight.Direction), sky.SunDirection) > .000001f) return false;
        // Bound inverse-view roundoff to four represented increments; canonical volume eye conversion needs only one.
        var localTolerance = OpticalCoordinateTolerance(expectedLocal);
        var eyeTolerance = OpticalCoordinateTolerance(expectedEye, canonicalEye.HasValue ? 1 : 4);
        return MaxAbs(expectedLocal - local) <= localTolerance && MaxAbs(expectedEye - sky.EyeMeters) <= eyeTolerance;
    }

    private static bool Finite(Vector3 value) => float.IsFinite(value.X) && float.IsFinite(value.Y) && float.IsFinite(value.Z);
    private static float MaxAbs(Vector3 value) => MathF.Max(MathF.Abs(value.X), MathF.Max(MathF.Abs(value.Y), MathF.Abs(value.Z)));
    private static float OpticalCoordinateTolerance(Vector3 value, int increments = 4)
    {
        var maximum = MaxAbs(value);
        return MathF.Max(.001f, increments * (MathF.BitIncrement(maximum) - maximum));
    }

    private bool PrepareOpticalDrawPipelines(bool props, RenderScene? scene)
    {
        if (scene?.TerrainMaterial is { } scalar && !SupportsOpticalMaterial(scalar)) return false;
        if (_frameTerrainMaterials is { } materials)
        {
            foreach (var entry in materials.Palette.Entries)
                if (!SupportsOpticalMaterial(entry.Descriptor)) return false;
            if (materials.PropMaterials is { } propMaterials)
                foreach (var entry in propMaterials.Palette.Entries)
                    if (!SupportsOpticalMaterial(entry.Descriptor)) return false;
        }
        if (props && PropStream is { } stream)
        {
            lock (stream.Gate)
                if (!TryInitializeProps(stream)) return false;
            if (FramePropMaterialAddress != 0 && !TryPreparePropMaterialPipeline()) return false;
        }
        return _opticalPipelinesAvailable;
    }

    // The foreground blend weights the half-float scene target by zero. An infinite sample would become NaN.
    private bool SupportsOpticalMaterial(PbrMaterialDescriptor material) => OpticalMaterialIsSupported(material) &&
        (!UsesSceneColor || MaxAbs(material.Emissive) <= SceneColorMaximumOpaqueEmission);

    internal static bool OpticalMaterialIsSupported(PbrMaterialDescriptor material) =>
        MaxAbs(material.Emissive) <= OpticalMaximumOpaqueEmission && material.NormalStrength <= OpticalMaximumNormalStrength;

    private void DrawOpticalComposite(ID3D12GraphicsCommandList* commands, GpuTarget target,
        in RenderFrame frame, ref FrameSkyPreparation preparation)
    {
        ref readonly var sky = ref preparation.Get(target, frame.Sky!.Value);
        var profile = frame.Sky.Value.Optical!.Value;
        var lens = frame.Scene is { } scene
            ? Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView, (float)target.Width / target.Height,
                scene.NearPlane, scene.FarPlane) : default;
        var preparedSky = TwilightPreviewEnabledForTests ? sky with
        { RayleighScale = sky.RayleighScale with { W = 1 / sky.RayleighScale.W },
          AerosolScale = sky.AerosolScale with { W = 1 / sky.AerosolScale.W } } : sky;
        preparedSky = preparedSky with { AuroraPhase = preparedSky.AuroraPhase with
            { W = frame.Scene is { } coveredScene ? coveredScene.FarPlane / frame.Sky.Value.PlanetRadiusMeters : 0 } };
        var constants = new ReferenceOpticalConstants(new(preparedSky, new(lens.M33, lens.M43 / frame.Sky.Value.PlanetRadiusMeters,
            _recordingForegroundReplay ? -profile.Exposure : profile.Exposure,
            profile.Quality == RenderOpticalQuality.FullResolution64 ? 64 : 128)), PrepareCloudConstants(frame.Sky.Value));
        var offset = _nextFrame * OpticalConstantStride;
        *(ReferenceOpticalConstants*)(_opticalMapped + offset) = constants;
        ObserveUse(_opticalConstants);
        ObserveUse(_opticalColor);
        ObserveUse(_depth);
        ObserveUse(target.Buffer);
        commands->OMSetRenderTargets(0, null, false, null);
        RecordTransition(commands, _opticalColor, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        if (!_recordingForegroundReplay)
            RecordTransition(commands, target.Buffer, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PRESENT,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
        var rtv = target.Rtv;
        BindFrameRaster(commands, target);
        commands->OMSetRenderTargets(1, &rtv, false, null);
        commands->SetPipelineState(_opticalPipeline);
        commands->SetGraphicsRootSignature(_opticalRoot);
        var heap = _shadowSrv;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetGraphicsRootConstantBufferView(0, _opticalConstants->GetGPUVirtualAddress() + (uint)offset);
        var descriptor = heap->GetGPUDescriptorHandleForHeapStart();
        descriptor.ptr += OpticalFirstDescriptor * _device->GetDescriptorHandleIncrementSize(
            D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        commands->SetGraphicsRootDescriptorTable(1, descriptor);
        commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        RecordSkyDraw(commands, 1);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);
    }

    private void ReleaseOpticalTarget()
    {
        ReleaseObservedResource(_opticalColor);
        Release(_opticalRtv);
        _opticalColor = null;
        _opticalRtv = null;
        _opticalWidth = _opticalHeight = 0;
    }

    private void ReleaseOpticalResources()
    {
        ReleaseOpticalTarget();
        if (_opticalMapped != null) _opticalConstants->Unmap(0, null);
        _opticalMapped = null;
        ReleaseObservedResource(_opticalConstants);
        _opticalConstants = null;
        Release(_opticalPipeline);
        Release(_opticalRoot);
        _opticalPipeline = null;
        _opticalRoot = null;
        ReleaseOpticalPipelinePeers();
    }

    private readonly record struct ReferenceOpticalConstants(OpticalConstants Optical, CloudConstants Clouds);

    private readonly record struct OpticalConstants(SkyConstants Sky, Vector4 DepthExposureSamples);
}
