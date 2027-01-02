using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal readonly record struct ShadowGpuTiming(double FrameMicroseconds, double TerrainMicroseconds,
    double NearShadowMicroseconds, double FarShadowMicroseconds, int ShadowPassCount);

internal readonly record struct SkyGpuPassEdges(ulong TerrainStart, ulong TerrainEnd, ulong DrawStart, ulong DrawEnd);
internal readonly record struct SkyGpuComputeEdges(ulong AtlasStart, ulong AtlasEnd, ulong VrsStart, ulong VrsEnd);

/// <summary>Parts of the optical composite with cloud layers. Without the temporal route trace and resolve are zero.</summary>
internal readonly record struct SkyGpuCloudPasses(double NoiseMicroseconds, double TraceMicroseconds, double ResolveMicroseconds,
    double CompositeMicroseconds);

internal readonly record struct SkyGpuTiming(double FrameMicroseconds, double SkyMicroseconds, bool HasSky,
    ulong FrameStart = 0, ulong FrameEnd = 0, ulong SkyStart = 0, ulong SkyEnd = 0, ulong Frequency = 0,
    bool HasLookupSplit = false, double LookupComputeMicroseconds = 0, double LookupDrawBarrierMicroseconds = 0,
    double TerrainMicroseconds = 0, double NearShadowMicroseconds = 0, double FarShadowMicroseconds = 0,
    SkyGpuPassEdges PassEdges = default)
{
    internal SkyGpuComputeEdges ComputeEdges { get; init; }
    internal SkyGpuCloudPasses CloudPasses { get; init; }
    internal double RainMicroseconds { get; init; }
    internal double LightningMicroseconds { get; init; }
    internal double SmokeMicroseconds { get; init; }
    internal double ParticlesMicroseconds { get; init; }
    internal double PlumesMicroseconds { get; init; }
    internal double InterfaceMicroseconds { get; init; }
    /// <summary>Map of the cloud shadow with the noise of the clouds, which the composite then finds ready.</summary>
    internal double CloudShadowMicroseconds { get; init; }
    /// <summary>New light for a part of the probes of the bounced light.</summary>
    internal double BouncedLightMicroseconds { get; init; }
    /// <summary>Color and depth of the water, with its copy on the foreground route.</summary>
    internal double WaterMicroseconds { get; init; }
    /// <summary>Both ambient occlusion passes, with the second application of the foreground route.</summary>
    internal double OcclusionMicroseconds { get; init; }
    /// <summary>Resolve and copy of the anti-aliasing over several frames.</summary>
    internal double TemporalMicroseconds { get; init; }
    /// <summary>The output pass with the exposure and glow before it.</summary>
    internal double ImageMicroseconds { get; init; }
    /// <summary>All shadow maps of lamps that this frame draws again.</summary>
    internal double LampShadowMicroseconds { get; init; }
}

internal sealed unsafe partial class GpuDevice
{
    private TerrainTiming? _terrainTiming;

    // An opt-in measurement waits for retirement before reusing its query heap.
    // The normal renderer never allocates these resources.
    internal void EnableTerrainTimingForTests() => EnableTiming(measureShadows: false);

    internal void EnableShadowTimingForTests() => EnableTiming(measureShadows: true);

    internal void EnableSkyTimingForTests() => EnableTiming(measureShadows: true, measureSky: true);

    internal ulong SkyTimestampFrequencyForTests => _terrainTiming is { MeasuresSky: true } timing
        ? timing.Frequency : throw new InvalidOperationException("Sky timing is not enabled.");

    private void EnableTiming(bool measureShadows, bool measureSky = false)
    {
        if (_device == null || _queue == null || !IsIdle || _terrainTiming is not null)
            throw new InvalidOperationException("Timing requires an idle device without an active query heap.");

        var measurePassEdges = measureSky && _retirementHooks?.AfterSkyGpuPassDetailsRetired is not null;
        var measureComputeEdges = measureSky && _retirementHooks?.AfterSkyComputeDetailsRetired is not null;
        _terrainTiming = new(_device, _queue, measureShadows, measureSky, measurePassEdges, measureComputeEdges);
        if (measureSky && _retirementHooks?.AfterSkyClockCalibration is { } calibrated)
        {
            ulong gpu = 0, cpu = 0;
            Check(_queue->GetClockCalibration(&gpu, &cpu), "Calibrate diagnostic GPU and CPU clocks");
            calibrated(gpu, cpu, _terrainTiming.Frequency);
        }
    }

    internal SkyGpuTiming ReadSkyTimingForTests(ulong sequence, bool includePrepass = false)
    {
        if (sequence == 0 || _terrainTiming is not { MeasuresSky: true } timing || timing.Sequence != sequence || !IsIdle)
            throw new InvalidOperationException("No retired sky measurement matches this frame.");
        return timing.ReadSkyMicroseconds(includePrepass);
    }

    internal double ReadTerrainTimingForTests(ulong sequence)
    {
        if (sequence == 0 || _terrainTiming is not { MeasuresShadows: false } timing || timing.Sequence != sequence || !IsIdle)
            throw new InvalidOperationException("No retired terrain measurement matches this frame.");

        return timing.ReadTerrainMicroseconds();
    }

    internal ShadowGpuTiming ReadShadowTimingForTests(ulong sequence)
    {
        if (sequence == 0 || _terrainTiming is not { MeasuresShadows: true } timing || timing.Sequence != sequence || !IsIdle)
            throw new InvalidOperationException("No retired shadow measurement matches this frame.");

        return timing.ReadShadowMicroseconds();
    }

    // Query zero always starts the frame in shadow timing mode. Other zero offsets mean
    // the corresponding pass was absent. Only the layout of a submitted attempt is published.
    private struct ShadowTimingLayout
    {
        internal uint QueryCount;
        internal uint FrameEnd;
        internal uint TerrainStart;
        internal uint TerrainEnd;
        internal uint NearStart;
        internal uint FarStart;
        internal uint SkyStart;
        internal bool FusedTerrainSky;
        internal uint SkyEnd;
        internal uint SkyLookupComputeEnd;
        internal uint SkyDrawStart;
        internal uint SkyDrawEnd;
        internal uint AtlasDispatchStart;
        internal uint AtlasDispatchEnd;
        internal uint VrsDispatchStart;
        internal uint VrsDispatchEnd;
        internal uint CloudNoiseEnd;
        internal uint CloudTraceEnd;
        internal uint CloudResolveEnd;
        internal uint CloudShadowStart;
        internal uint CloudShadowEnd;
        internal uint BouncedLightStart;
        internal uint BouncedLightEnd;
        internal uint RainStart;
        internal uint RainEnd;
        internal uint ParticlesStart;
        internal uint ParticlesEnd;
        internal uint PlumesStart;
        internal uint PlumesEnd;
        internal uint WaterStart;
        internal uint WaterEnd;
        internal uint OcclusionStart;
        internal uint OcclusionEnd;
        internal uint OcclusionReplayStart;
        internal uint OcclusionReplayEnd;
        internal uint TemporalStart;
        internal uint TemporalEnd;
        internal uint ImageStart;
        internal uint ImageEnd;
        internal uint LampShadowStart;
        internal uint InterfaceStart;
        internal uint InterfaceEnd;
        internal uint LightningStart;
        internal uint LightningEnd;
        internal uint GroundLightningStart;
        internal uint GroundLightningEnd;
        internal uint SmokeStart;
        internal uint SmokeEnd;
    }

    private sealed class TerrainTiming : IDisposable
    {
        private const uint TerrainQueryCount = 2;
        private const uint ShadowQueryCount = 8;
        private const D3D12_QUERY_TYPE Timestamp = D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_TIMESTAMP;
        private readonly ulong _frequency;
        private ID3D12QueryHeap* _heap;
        private ID3D12Resource* _results;
        private ShadowTimingLayout _submitted;

        internal TerrainTiming(ID3D12Device* device, ID3D12CommandQueue* queue, bool measureShadows, bool measureSky,
            bool measurePassEdges, bool measureComputeEdges)
        {
            ulong frequency = 0;
            Check(queue->GetTimestampFrequency(&frequency), "Get direct queue timestamp frequency");
            if (frequency == 0)
                throw new InvalidOperationException("The direct queue returned a zero timestamp frequency.");
            _frequency = frequency;
            MeasuresShadows = measureShadows;
            MeasuresSky = measureSky;
            MeasuresPassEdges = measurePassEdges;
            MeasuresComputeEdges = measureComputeEdges;

            var queryCount = measureSky ? ShadowQueryCount + 38 : measureShadows ? ShadowQueryCount : TerrainQueryCount;
            if (measurePassEdges)
                queryCount += 2;
            if (measureComputeEdges)
                queryCount += 4;
            var description = new D3D12_QUERY_HEAP_DESC
            {
                Type = D3D12_QUERY_HEAP_TYPE.D3D12_QUERY_HEAP_TYPE_TIMESTAMP,
                Count = queryCount,
            };
            ID3D12QueryHeap* heap = null;
            Check(device->CreateQueryHeap(&description, __uuidof<ID3D12QueryHeap>(), (void**)&heap), "Create GPU timestamp heap");
            _heap = heap;
            try
            {
                _results = CreateResource(device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK,
                    Buffer(queryCount * sizeof(ulong)), D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal bool MeasuresShadows { get; }
        internal bool MeasuresSky { get; }
        internal bool MeasuresPassEdges { get; }
        internal bool MeasuresComputeEdges { get; }
        internal ulong Frequency => _frequency;
        internal ulong Sequence { get; private set; }

        internal uint Stamp(ID3D12GraphicsCommandList* commands, ref ShadowTimingLayout layout)
        {
            var index = layout.QueryCount++;
            commands->EndQuery(_heap, Timestamp, index);
            return index;
        }

        internal void BeginTerrain(ID3D12GraphicsCommandList* commands, ref ShadowTimingLayout layout)
        {
            if (MeasuresShadows)
                layout.TerrainStart = Stamp(commands, ref layout);
            else
                commands->EndQuery(_heap, Timestamp, 0);
        }

        internal void EndTerrain(ID3D12GraphicsCommandList* commands, ref ShadowTimingLayout layout, bool deferResolve = false)
        {
            if (MeasuresShadows)
                layout.TerrainEnd = Stamp(commands, ref layout);
            else
            {
                commands->EndQuery(_heap, Timestamp, 1);
                if (!deferResolve)
                    ResolveTerrain(commands);
            }
        }

        internal void ResolveTerrain(ID3D12GraphicsCommandList* commands) => Resolve(commands, TerrainQueryCount);

        internal void EndFrame(ID3D12GraphicsCommandList* commands, ref ShadowTimingLayout layout)
        {
            layout.FrameEnd = Stamp(commands, ref layout);
            Resolve(commands, layout.QueryCount);
        }

        internal void Publish(ulong sequence, bool hasTerrain, in ShadowTimingLayout layout)
        {
            _submitted = layout;
            Sequence = MeasuresShadows || hasTerrain ? sequence : 0;
        }

        internal double ReadTerrainMicroseconds()
        {
            var ticks = Map(TerrainQueryCount);
            try
            {
                return Microseconds(ticks, 0, 1);
            }
            finally
            {
                Unmap();
            }
        }

        internal ShadowGpuTiming ReadShadowMicroseconds()
        {
            var layout = _submitted;
            var ticks = Map(layout.QueryCount);
            try
            {
                var shadowPasses = (layout.NearStart == 0 ? 0 : 1) + (layout.FarStart == 0 ? 0 : 1);
                return new(Microseconds(ticks, 0, layout.FrameEnd),
                    layout.TerrainStart == 0 ? 0 : Microseconds(ticks, layout.TerrainStart, layout.TerrainEnd),
                    OptionalPassMicroseconds(ticks, layout.NearStart), OptionalPassMicroseconds(ticks, layout.FarStart),
                    shadowPasses);
            }
            finally
            {
                Unmap();
            }
        }

        internal SkyGpuTiming ReadSkyMicroseconds(bool includePrepass = false)
        {
            var layout = _submitted;
            var ticks = Map(layout.QueryCount);
            try
            {
                return new(Microseconds(ticks, 0, layout.FrameEnd),
                    layout.SkyStart == 0 ? 0 : Microseconds(ticks, layout.SkyStart, layout.SkyEnd),
                    layout.SkyStart != 0 || layout.FusedTerrainSky,
                    ticks[0], ticks[layout.FrameEnd], layout.SkyStart == 0 ? 0 : ticks[layout.SkyStart],
                    layout.SkyStart == 0 ? 0 : ticks[layout.SkyEnd], _frequency,
                    layout.SkyLookupComputeEnd != 0,
                    layout.SkyLookupComputeEnd == 0 ? 0 : Microseconds(ticks, layout.SkyStart, layout.SkyLookupComputeEnd),
                    layout.SkyLookupComputeEnd == 0 ? 0 : Microseconds(ticks, layout.SkyLookupComputeEnd, layout.SkyEnd),
                    includePrepass && layout.TerrainStart != 0 ? Microseconds(ticks, layout.TerrainStart, layout.TerrainEnd) : 0,
                    includePrepass ? OptionalPassMicroseconds(ticks, layout.NearStart) : 0,
                    includePrepass ? OptionalPassMicroseconds(ticks, layout.FarStart) : 0,
                    MeasuresPassEdges ? new SkyGpuPassEdges(
                        OptionalTick(ticks, layout.TerrainStart),
                        OptionalTick(ticks, layout.TerrainEnd),
                        OptionalTick(ticks, layout.SkyDrawStart), OptionalTick(ticks, layout.SkyDrawEnd)) : default)
                {
                    ComputeEdges = MeasuresComputeEdges ? new(
                        OptionalTick(ticks, layout.AtlasDispatchStart), OptionalTick(ticks, layout.AtlasDispatchEnd),
                        OptionalTick(ticks, layout.VrsDispatchStart), OptionalTick(ticks, layout.VrsDispatchEnd)) : default,
                    RainMicroseconds = layout.RainStart == 0 ? 0 : Microseconds(ticks, layout.RainStart, layout.RainEnd),
                    ImageMicroseconds = layout.ImageStart == 0 ? 0 : Microseconds(ticks, layout.ImageStart, layout.ImageEnd),
                    ParticlesMicroseconds = layout.ParticlesStart == 0 ? 0 : Microseconds(ticks, layout.ParticlesStart, layout.ParticlesEnd),
                    PlumesMicroseconds = layout.PlumesStart == 0 ? 0 : Microseconds(ticks, layout.PlumesStart, layout.PlumesEnd),
                    InterfaceMicroseconds = layout.InterfaceStart == 0 ? 0 : Microseconds(ticks, layout.InterfaceStart, layout.InterfaceEnd),
                    LightningMicroseconds = (layout.LightningStart == 0 ? 0 : Microseconds(ticks, layout.LightningStart, layout.LightningEnd)) +
                        (layout.GroundLightningStart == 0 ? 0 : Microseconds(ticks, layout.GroundLightningStart, layout.GroundLightningEnd)),
                    SmokeMicroseconds = layout.SmokeStart == 0 ? 0 : Microseconds(ticks, layout.SmokeStart, layout.SmokeEnd),
                    CloudShadowMicroseconds = layout.CloudShadowStart == 0 ? 0 : Microseconds(ticks, layout.CloudShadowStart, layout.CloudShadowEnd),
                    BouncedLightMicroseconds = layout.BouncedLightStart == 0 ? 0 : Microseconds(ticks, layout.BouncedLightStart, layout.BouncedLightEnd),
                    WaterMicroseconds = layout.WaterStart == 0 ? 0 : Microseconds(ticks, layout.WaterStart, layout.WaterEnd),
                    OcclusionMicroseconds = (layout.OcclusionStart == 0 ? 0 : Microseconds(ticks, layout.OcclusionStart, layout.OcclusionEnd)) +
                        (layout.OcclusionReplayStart == 0 ? 0 : Microseconds(ticks, layout.OcclusionReplayStart, layout.OcclusionReplayEnd)),
                    TemporalMicroseconds = layout.TemporalStart == 0 ? 0 : Microseconds(ticks, layout.TemporalStart, layout.TemporalEnd),
                    LampShadowMicroseconds = OptionalPassMicroseconds(ticks, layout.LampShadowStart),
                    CloudPasses = layout.CloudNoiseEnd == 0 ? default : new(
                        Microseconds(ticks, layout.SkyStart, layout.CloudNoiseEnd),
                        layout.CloudTraceEnd == 0 ? 0 : Microseconds(ticks, layout.CloudNoiseEnd, layout.CloudTraceEnd),
                        layout.CloudResolveEnd == 0 ? 0 : Microseconds(ticks, layout.CloudTraceEnd, layout.CloudResolveEnd),
                        Microseconds(ticks, Math.Max(layout.CloudNoiseEnd, layout.CloudResolveEnd), layout.SkyEnd)),
                };
            }
            finally
            {
                Unmap();
            }
        }

        private void Resolve(ID3D12GraphicsCommandList* commands, uint count) =>
            commands->ResolveQueryData(_heap, Timestamp, 0, count, _results, 0);

        private ulong* Map(uint count)
        {
            var range = new D3D12_RANGE { End = count * sizeof(ulong) };
            void* mapped = null;
            Check(_results->Map(0, &range, &mapped), "Map GPU timestamp results");
            return (ulong*)mapped;
        }

        private void Unmap()
        {
            D3D12_RANGE written = default;
            _results->Unmap(0, &written);
        }

        private double OptionalPassMicroseconds(ulong* ticks, uint start) =>
            start == 0 ? 0 : Microseconds(ticks, start, start + 1);

        private static ulong OptionalTick(ulong* ticks, uint index) => index == 0 ? 0 : ticks[index];

        private double Microseconds(ulong* ticks, uint start, uint end)
        {
            if (ticks[end] < ticks[start])
                throw new InvalidOperationException("GPU timestamps were recorded out of order.");
            return (ticks[end] - ticks[start]) * 1_000_000d / _frequency;
        }

        public void Dispose()
        {
            Release(_results);
            Release(_heap);
            _results = null;
            _heap = null;
        }
    }
}
