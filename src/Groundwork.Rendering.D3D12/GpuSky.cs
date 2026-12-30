using System.Numerics;
using System.Diagnostics;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    // 60 root constants plus two lookup descriptor tables occupy 62 of 64 DWORDs.
    private const uint SkyConstantCount = 60;
    private ID3D12RootSignature* _skyRoot;
    private ID3D12PipelineState* _skyPipeline;
    private ID3D12RootSignature* _skySunlitRoot;
    private ID3D12PipelineState* _skySunlitPipeline;
    private bool _skySunlitUnavailable;
    private bool _skySunlitSelected;

    internal bool SkySplitDrawRecordedForTests { get; private set; }
    internal bool SkySunlitSelectedForTests => _skySunlitSelected;

    private void DrawSky(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderSky sky,
        ref FrameSkyPreparation preparation, ref ShadowTimingLayout timingLayout)
    {
        ref readonly var constants = ref preparation.Get(target, sky);
        if (SkyLookupPrototypeEnabledForTests)
        {
            EnsureSkyPipeline();
            BuildSkyLookup(commands, in constants, ref timingLayout);
        }
        var atlasReady = SkySolarTableEnabledForTests && IsSolarTableProfile(constants) && TryPrepareSkySolarTable(commands);
        ID3D12GraphicsCommandList5* vrs = null;
        if (atlasReady)
        {
            vrs = BindSkyAtlasPrefilter(commands, target, in constants, ref timingLayout);
            if (!_recordedSkyPrefilter && !TryBindSkySolarTable(commands))
            {
                atlasReady = false;
                _recordedSkySolarTable = false;
            }
        }
        if (!atlasReady)
        {
            _skySunlitSelected = TwilightPreviewEnabledForTests && !SkyLookupPrototypeEnabledForTests &&
                IsSunlitSkyCandidate(constants) && TryPrepareSunlitSkyPipeline();
            if (_skySunlitSelected)
            {
                commands->SetPipelineState(_skySunlitPipeline);
                commands->SetGraphicsRootSignature(_skySunlitRoot);
            }
            else
            {
                EnsureSkyPipeline();
                commands->SetPipelineState(_skyPipeline);
                commands->SetGraphicsRootSignature(_skyRoot);
            }
        }
        var drawTiming = _terrainTiming is { MeasuresPassEdges: true } timing ? timing : null;
        var graphicsInputs = vrs == null ? constants : AdaptiveSkyGraphicsInputs(constants, target);
        try
        {
            commands->SetGraphicsRoot32BitConstants(0, SkyConstantCount, &graphicsInputs, 0);
            if (SkyLookupPrototypeEnabledForTests)
                commands->SetGraphicsRootDescriptorTable(2, SkyLookupSrv());
            if (drawTiming is not null)
                timingLayout.SkyDrawStart = drawTiming.Stamp(commands, ref timingLayout);
            RecordSkyDraw(commands, 1);
        }
        finally
        {
            if (vrs != null)
            {
                // The following props and any other draws keep the ordinary full rate.
                vrs->RSSetShadingRateImage(null);
                vrs->RSSetShadingRate(D3D12_SHADING_RATE.D3D12_SHADING_RATE_1X1, null);
                vrs->Release();
            }
        }
        if (vrs != null && _enableSkySplitDraw)
        {
            DrawSkyFineTiles(commands, target, in graphicsInputs);
            SkySplitDrawRecordedForTests = true;
        }
        if (drawTiming is not null)
            timingLayout.SkyDrawEnd = drawTiming.Stamp(commands, ref timingLayout);
        if (SkyLookupPrototypeEnabledForTests)
            FinishSkyLookup(commands);
    }

    private void EnsureSkyPipeline()
    {
        if (_skyPipeline != null)
            return;

        var started = _retirementHooks?.AfterSkyPipelineReady is not null ? Stopwatch.GetTimestamp() : 0;
        var reused = false;
        if (SkyLookupPrototypeEnabledForTests && _session is not null &&
            _session.TryAcquireSkyLookupPipelines(out var lookupRoot, out var lookupGraphics, out var lookupCompute))
        {
            _skyRoot = lookupRoot;
            _skyPipeline = lookupGraphics;
            _skyLookupCompute = lookupCompute;
            reused = true;
        }
        else if (TwilightPreviewEnabledForTests && !SkyLookupPrototypeEnabledForTests && !UsesSceneColor && _session is not null &&
            _session.TryAcquireSkyPipeline(out var root, out var pipeline))
        {
            _skyRoot = root;
            _skyPipeline = pipeline;
            reused = true;
        }
        else if (TryAcquirePipeline(SceneColorSession, _device, D3D12DeviceSession.AtlasPipelineSet.SceneColorSky,
            ref _skyRoot, ref _skyPipeline))
            reused = true;
        else
        {
            if (_skyRoot == null)
                _skyRoot = SkyLookupPrototypeEnabledForTests ? CreateSkyLookupRoot() : CreateFrameRoot(SkyConstantCount);
            _skyPipeline = CreateFramePipeline(_skyRoot, sky: true, skyLookup: SkyLookupPrototypeEnabledForTests);
            if (TwilightPreviewEnabledForTests && !SkyLookupPrototypeEnabledForTests && !UsesSceneColor)
                _session?.RetainSkyPipeline(_skyRoot, _skyPipeline);
            SceneColorSession?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.SceneColorSky,
                [(nint)_skyRoot, (nint)_skyPipeline]);
        }
        _retirementHooks?.AfterSkyPipelineReady?.Invoke(started, Stopwatch.GetTimestamp(), reused);
    }

    private static bool IsSunlitSkyCandidate(in SkyConstants constants)
    {
        var eye = new Vector3(constants.EyeOuter.X, constants.EyeOuter.Y, constants.EyeOuter.Z);
        var sun = new Vector3(constants.SunEnergy.X, constants.SunEnergy.Y, constants.SunEnergy.Z);
        var eyeSquared = Vector3.Dot(eye, eye);
        return constants.CelestialStrength.Z == 0 && constants.AuroraPhase.Z == 0 && constants.SunEnergy.W > 0 && constants.EyeOuter.W <= 1.125f && eyeSquared >= 1 &&
            eyeSquared < constants.EyeOuter.W * constants.EyeOuter.W && Vector3.Dot(eye, sun) > .5f;
    }

    private bool TryPrepareSunlitSkyPipeline()
    {
        if (_skySunlitUnavailable)
            return false;
        if (_skySunlitPipeline != null)
            return true;
        var started = _retirementHooks?.AfterSkyPipelineReady is not null ? Stopwatch.GetTimestamp() : 0;
        Span<nint> objects = stackalloc nint[2];
        // Session pipelines target display color.
        var session = UsesSceneColor ? null : _session;
        var reused = session?.TryAcquireAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.DirectSunlit, objects) == true;
        if (reused)
        {
            _skySunlitRoot = (ID3D12RootSignature*)objects[0];
            _skySunlitPipeline = (ID3D12PipelineState*)objects[1];
        }
        else
        {
            ID3D12RootSignature* preparedRoot = null;
            ID3D12PipelineState* preparedPipeline = null;
            try
            {
                preparedRoot = CreateFrameRoot(SkyConstantCount);
                if (_retirementHooks?.SkySunlitPipelineCreationFailure?.Invoke() is { } failure)
                    Check(failure, "Injected sunlit sky pipeline creation");
                preparedPipeline = CreateFramePipeline(preparedRoot, sky: true, skySunlit: true);
                session?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.DirectSunlit,
                    [(nint)preparedRoot, (nint)preparedPipeline]);
                _skySunlitRoot = preparedRoot;
                _skySunlitPipeline = preparedPipeline;
                preparedRoot = null;
                preparedPipeline = null;
            }
            catch (GpuNativeException error) when (error.HResult is (TextureOutOfMemory or TextureUnsupported) && !IsRemoved)
            {
                _skySunlitUnavailable = true;
                return false;
            }
            finally
            {
                Release(preparedPipeline);
                Release(preparedRoot);
            }
        }
        _retirementHooks?.AfterSkyPipelineReady?.Invoke(started, Stopwatch.GetTimestamp(), reused);
        return true;
    }

    private struct FrameSkyPreparation(GpuDevice owner)
    {
        private SkyConstants _constants;
        private bool _prepared;
        private bool _fallbackMask;

        // The owner, sky snapshot and target extent remain fixed during TryRender,
        // including admission, fallback and recording retries. Graphics overrides
        // are derived copies and never modify this base preparation.
        [System.Diagnostics.CodeAnalysis.UnscopedRef]
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveInlining)]
        internal ref readonly SkyConstants Get(GpuTarget target, in RenderSky sky)
        {
            // The diagnostic mask may be changed while an owner is idle,
            // including by a test hook before a recording retry.
            var fallbackMask = owner._skyLookupFallbackMaskForTests;
            if (!_prepared || _fallbackMask != fallbackMask)
            {
                owner.PrepareSkyConstants(target, sky, out _constants);
                _prepared = true;
                _fallbackMask = fallbackMask;
                owner._retirementHooks?.AfterSkyConstantsPrepared?.Invoke();
            }
            return ref _constants;
        }
    }

    private void PrepareSkyConstants(GpuTarget target, in RenderSky sky, out SkyConstants constants)
    {
        var radius = sky.PlanetRadiusMeters;
        var forward = Vector3.Normalize(sky.Forward);
        var right = Vector3.Normalize(Vector3.Cross(forward, sky.Up));
        var up = Vector3.Cross(right, forward);
        var rayleighScale = sky.RayleighHeightMeters / radius;
        var aerosolScale = sky.AerosolHeightMeters / radius;
        if (TwilightPreviewEnabledForTests)
        {
            // Preview shaders store reciprocal heights to avoid per-sample division.
            rayleighScale = 1f / rayleighScale;
            aerosolScale = 1f / aerosolScale;
        }
        var rotation = sky.Celestial is { } profile ? Quaternion.Normalize(profile.CelestialToPlanet) : default;
        var magnetic = sky.Aurora is { } aurora ? Quaternion.Normalize(aurora.MagneticToPlanet) : default;
        constants = new SkyConstants(
            new(sky.EyeMeters / radius, sky.AtmosphereRadiusMeters / radius),
            new(forward, MathF.Tan(sky.VerticalFieldOfView * 0.5f)),
            new(right, (float)target.Width / target.Height),
            new(up, MathF.Sin(sky.SunAngularRadius)),
            new(Vector3.Normalize(sky.SunDirection), sky.SunRadiance),
            new(sky.RayleighScattering * radius, rayleighScale),
            new(sky.AerosolScattering * radius, aerosolScale),
            new(sky.RayleighExtinction * radius, 0),
            new(sky.AerosolExtinction * radius, 0), sky.StarSeed, _skyLookupFallbackMaskForTests ? 1u : 0u, (uint)target.Height, 0,
            new Vector4(rotation.X, rotation.Y, rotation.Z, rotation.W),
            sky.Celestial is { } strengths ? new Vector4(strengths.StarRadiance, strengths.BackgroundRadiance, (float)strengths.Catalogue, 0) : Vector4.Zero,
            new(magnetic.X, magnetic.Y, magnetic.Z, magnetic.W),
            sky.Aurora is { } shell ? new(shell.BaseAltitudeMeters / radius, shell.ThicknessMeters / radius,
                shell.Activity, shell.EmissionRadiance) : Vector4.Zero,
            sky.Aurora is { } animation ? new(Groundwork.Rendering.Optics.AuroraField.AnimationPhase(animation.SimulationTimeSeconds),
                Groundwork.Rendering.Optics.AuroraField.SeedPhase(animation.Seed), 1, 0) : Vector4.Zero);
    }

    private void RecordSkyDraw(ID3D12GraphicsCommandList* commands, uint instanceCount)
    {
        commands->DrawInstanced(3, instanceCount, 0, 0);
        _retirementHooks?.SkyDrawRecorded?.Invoke();
        if (_retirementHooks?.AfterSkyRecordMeasured is not null)
            _skyRecordDrawCount++;
    }

    private readonly record struct SkyConstants(Vector4 EyeOuter, Vector4 ForwardTan, Vector4 RightAspect,
        Vector4 UpDisk, Vector4 SunEnergy, Vector4 RayleighScale, Vector4 AerosolScale,
        Vector4 RayleighLoss, Vector4 AerosolLoss, uint StarSeed, uint FallbackMask, uint TargetHeight, uint Padding,
        Vector4 CelestialRotation, Vector4 CelestialStrength, Vector4 AuroraRotation, Vector4 AuroraShell, Vector4 AuroraPhase);
}
