using System.Numerics;
using System.Diagnostics;
using TerraFX.Interop.DirectX;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    private const uint SkyConstantCount = 40;
    private ID3D12RootSignature* _skyRoot;
    private ID3D12PipelineState* _skyPipeline;

    internal bool SkySplitDrawRecordedForTests { get; private set; }

    private void DrawSky(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderSky sky,
        ref ShadowTimingLayout timingLayout)
    {
        var constants = PrepareSkyConstants(target, sky);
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
            EnsureSkyPipeline();
            commands->SetPipelineState(_skyPipeline);
            commands->SetGraphicsRootSignature(_skyRoot);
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
        else if (TwilightPreviewEnabledForTests && !SkyLookupPrototypeEnabledForTests && _session is not null &&
            _session.TryAcquireSkyPipeline(out var root, out var pipeline))
        {
            _skyRoot = root;
            _skyPipeline = pipeline;
            reused = true;
        }
        else
        {
            if (_skyRoot == null)
                _skyRoot = SkyLookupPrototypeEnabledForTests ? CreateSkyLookupRoot() : CreateFrameRoot(SkyConstantCount);
            _skyPipeline = CreateFramePipeline(_skyRoot, sky: true, skyLookup: SkyLookupPrototypeEnabledForTests);
            if (TwilightPreviewEnabledForTests && !SkyLookupPrototypeEnabledForTests)
                _session?.RetainSkyPipeline(_skyRoot, _skyPipeline);
        }
        _retirementHooks?.AfterSkyPipelineReady?.Invoke(started, Stopwatch.GetTimestamp(), reused);
    }

    private SkyConstants PrepareSkyConstants(GpuTarget target, in RenderSky sky)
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
        return new SkyConstants(
            new(sky.EyeMeters / radius, sky.AtmosphereRadiusMeters / radius),
            new(forward, MathF.Tan(sky.VerticalFieldOfView * 0.5f)),
            new(right, (float)target.Width / target.Height),
            new(up, MathF.Sin(sky.SunAngularRadius)),
            new(Vector3.Normalize(sky.SunDirection), sky.SunRadiance),
            new(sky.RayleighScattering * radius, rayleighScale),
            new(sky.AerosolScattering * radius, aerosolScale),
            new(sky.RayleighExtinction * radius, 0),
            new(sky.AerosolExtinction * radius, 0), sky.StarSeed, _skyLookupFallbackMaskForTests ? 1u : 0u, (uint)target.Height, 0);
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
        Vector4 RayleighLoss, Vector4 AerosolLoss, uint StarSeed, uint FallbackMask, uint TargetHeight, uint Padding);
}
