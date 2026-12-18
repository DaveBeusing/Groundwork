namespace Groundwork.Voxels;

/// <summary>Elapsed <see cref="System.Diagnostics.Stopwatch"/> ticks in successful, newly generated bricks.</summary>
/// <param name="ReservationTicks">Input validation and store admission.</param>
/// <param name="AllocationTicks">Post-admission cancellation check and payload allocation.</param>
/// <param name="DensityTicks">Density row sampling and writes.</param>
/// <param name="MaterialTicks">Material row sampling, validation and writes.</param>
/// <param name="SharedVertexTicks">Shared face, edge and corner validation.</param>
/// <param name="PublishTicks">Store lock acquisition and publication, excluding shared vertex validation.</param>
public readonly record struct VolumeBrickGenerationTiming(long ReservationTicks, long AllocationTicks,
    long DensityTicks, long MaterialTicks, long SharedVertexTicks, long PublishTicks)
{
    /// <summary>New bricks whose closed density domain was proven surface-free analytically.</summary>
    public int IntervalProvenBricks { get; init; }

    /// <summary>New bricks classified by scanning final samples, including uncertain or disabled analytic proofs.</summary>
    public int FullSignScanBricks { get; init; }

    /// <summary>New bricks classified surface-free by analytic or final-sample sign analysis.</summary>
    public int SurfaceFreeBricks { get; init; }

    /// <summary>New bricks published from an analytic proof before sampling; their payload is sampled on first read.</summary>
    public int DeferredPayloadBricks { get; init; }

    /// <summary>Analytically proven 8-cell sub-blocks (64 per proven brick) not sampled during generation.</summary>
    public int ProvenSubBlocks { get; init; }

    public static VolumeBrickGenerationTiming operator +(VolumeBrickGenerationTiming left, VolumeBrickGenerationTiming right) =>
        checked(new(left.ReservationTicks + right.ReservationTicks, left.AllocationTicks + right.AllocationTicks,
            left.DensityTicks + right.DensityTicks, left.MaterialTicks + right.MaterialTicks,
            left.SharedVertexTicks + right.SharedVertexTicks, left.PublishTicks + right.PublishTicks)
        {
            IntervalProvenBricks = left.IntervalProvenBricks + right.IntervalProvenBricks,
            FullSignScanBricks = left.FullSignScanBricks + right.FullSignScanBricks,
            SurfaceFreeBricks = left.SurfaceFreeBricks + right.SurfaceFreeBricks,
            DeferredPayloadBricks = left.DeferredPayloadBricks + right.DeferredPayloadBricks,
            ProvenSubBlocks = left.ProvenSubBlocks + right.ProvenSubBlocks
        });
}
