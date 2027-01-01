using System.Numerics;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Groundwork.Voxels;

/// <summary>A versioned, immutable baseline sampler. Calls may run concurrently and must return stable values.</summary>
public interface IPlanetBrickSource
{
    PlanetDescriptor Descriptor { get; }
    long SampleDensity(LatticeCoordinate vertex);
    ushort SampleMaterial(LatticeCoordinate cell);
}

public enum BrickAvailability
{
    Ungenerated,
    Generating,
    Known,
    Unavailable,
}

/// <summary>Immutable choice of homogeneous-sign analysis for a controlled comparison.</summary>
public enum DensityIntervalMode
{
    /// <summary>Use conservative analytic proofs, then scan final samples when uncertain.</summary>
    ConservativeProof,
    /// <summary>Skip only analytic proofs and classify the same final samples by a full sign scan.</summary>
    FullSignScan,
}

/// <summary>
/// Sparse baseline storage scoped to a single planet descriptor. Quotas cover logical array payload
/// (including in-flight and retained bricks) and the number of live reader leases.
/// </summary>
public sealed class PlanetBrickStore
{
    public const int CellEdge = PlanetDescriptor.BrickEdge;
    public const int VertexEdge = CellEdge + 1;
    public const int VertexCount = VertexEdge * VertexEdge * VertexEdge;
    public const int CellCount = CellEdge * CellEdge * CellEdge;
    public const int BrickPayloadBytes = checked(VertexCount * sizeof(long) + CellCount * sizeof(ushort));

    private readonly object _gate = new();
    // Marks imported entries without keeping this store alive.
    private readonly object _identity = new();
    private readonly Dictionary<LatticeBrick, Entry> _entries = new();
    private readonly IPlanetBrickSource _source;
    private readonly long _payloadLimit;
    private readonly int _leaseLimit;
    private int _leases;
    private long _chargedBytes;
    private long _deferredMaterializations;
    private long _deferredSubBlocks;
    private long _haloPointSamples;

    public PlanetBrickStore(IPlanetBrickSource source, long payloadByteLimit, int leaseLimit)
        : this(source, payloadByteLimit, leaseLimit, DensityIntervalMode.ConservativeProof) { }

    /// <summary>Creates a store with a fixed comparison mode; canonical sampling and reuse are unchanged.</summary>
    public PlanetBrickStore(IPlanetBrickSource source, long payloadByteLimit, int leaseLimit,
        DensityIntervalMode densityIntervalMode)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegative(payloadByteLimit);
        ArgumentOutOfRangeException.ThrowIfNegative(leaseLimit);
        if (densityIntervalMode is not (DensityIntervalMode.ConservativeProof or DensityIntervalMode.FullSignScan))
            throw new ArgumentOutOfRangeException(nameof(densityIntervalMode));

        Descriptor = source.Descriptor ?? throw new ArgumentException("The source requires a descriptor.", nameof(source));
        if (Descriptor.TerrainSchemaVersion != PlanetDensityField.TerrainSchemaVersion)
            throw new ArgumentException("The brick store does not support the source terrain schema.", nameof(source));

        _source = source;
        _payloadLimit = payloadByteLimit;
        _leaseLimit = leaseLimit;
        IntervalMode = densityIntervalMode;
    }

    public PlanetDescriptor Descriptor { get; }
    public DensityIntervalMode IntervalMode { get; }

    public long ChargedPayloadBytes
    {
        get
        {
            lock (_gate)
                return _chargedBytes;
        }
    }

    public BrickAvailability GetAvailability(LatticeBrick key)
    {
        lock (_gate)
            return _entries.TryGetValue(key, out var entry) ? entry.Availability : BrickAvailability.Ungenerated;
    }

    /// <summary>
    /// Generates a brick outside the store lock. Returns false under quota pressure or while the key
    /// is generating or retiring. Source failures and cancellation release the reservation.
    /// </summary>
    public bool TryGenerate(LatticeBrick key, CancellationToken cancellationToken = default) =>
        TryGenerateCore(key, false, out _, cancellationToken);

    internal bool TryGenerateProfiled(LatticeBrick key, out VolumeBrickGenerationTiming timing,
        CancellationToken cancellationToken = default) =>
        TryGenerateCore(key, true, out timing, cancellationToken);

    // The caller proves equivalent sampling inputs and holds a charged reader on the donor generation.
    // Each store retains its own entry, leases and full payload charge.
    internal bool TryImport(LatticeBrick key, PlanetBrickStore donor)
    {
        long[]? density;
        ushort[]? materials;
        bool uniformDensitySign;
        ulong provenSolid, provenAir, sampled = AllBlocks;
        Entry source;
        lock (donor._gate)
        {
            if (!donor._entries.TryGetValue(key, out var known) || known.Availability != BrickAvailability.Known)
                return false;
            source = known;
            (density, materials) = source.CompletePayload is { } complete ? complete : default;
            uniformDensitySign = source.UniformDensitySign;
            provenSolid = source.ProvenSolidBlocks;
            provenAir = source.ProvenAirBlocks;
        }

        // A complete donor payload is immutable and shared. A partial one is shared as well: from here on, either
        // store copies the arrays before it samples another block. The unsampled blocks stay deferred.
        if (density is null)
        {
            lock (source.MaterializationGate)
            {
                sampled = source.SampledBlocks;
                if (sampled != 0)
                    (density, materials) = source.ShareArrays();
            }
        }

        lock (_gate)
        {
            if (_entries.ContainsKey(key) || _payloadLimit - _chargedBytes < BrickPayloadBytes)
                return false;
            if (density is not null)
                ValidateSharedVertices(key, density, sampled, donor._identity);
            var entry = new Entry(key)
            {
                UniformDensitySign = uniformDensitySign,
                ProvenSolidBlocks = provenSolid,
                ProvenAirBlocks = provenAir,
                Availability = BrickAvailability.Known,
                Donor = donor._identity
            };
            if (density is not null)
                entry.Publish(density, materials!, sampled, shared: sampled != AllBlocks);
            _entries.Add(key, entry);
            _chargedBytes += BrickPayloadBytes;
            return true;
        }
    }

    /// <summary>The arrays an entry holds right now, for tests of sharing.</summary>
    internal (long[]? Density, ushort[]? Materials) ReadPayload(LatticeBrick key)
    {
        lock (_gate)
            return _entries[key].Arrays;
    }

    private bool TryGenerateCore(LatticeBrick key, bool measure, out VolumeBrickGenerationTiming timing,
        CancellationToken cancellationToken)
    {
        timing = default;
        var started = measure ? Stopwatch.GetTimestamp() : 0;
        cancellationToken.ThrowIfCancellationRequested();
        var origin = key.Vertex(0, 0, 0);
        var upper = key.Vertex(CellEdge, CellEdge, CellEdge);
        if (origin.X < -PlanetDensityField.MaximumCoordinate || origin.Y < -PlanetDensityField.MaximumCoordinate ||
            origin.Z < -PlanetDensityField.MaximumCoordinate || upper.X > PlanetDensityField.MaximumCoordinate ||
            upper.Y > PlanetDensityField.MaximumCoordinate || upper.Z > PlanetDensityField.MaximumCoordinate)
            throw new ArgumentOutOfRangeException(nameof(key), "Brick vertices must fit the supported density domain.");

        Entry entry;
        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var existing))
                return existing.Availability == BrickAvailability.Known;
            if (_payloadLimit - _chargedBytes < BrickPayloadBytes)
                return false;

            entry = new Entry(key);
            _entries.Add(key, entry);
            _chargedBytes += BrickPayloadBytes;
        }

        var published = false;
        try
        {
            var reserved = measure ? Stopwatch.GetTimestamp() : 0;
            cancellationToken.ThrowIfCancellationRequested();

            // Prove the complete closed sampling region, including shared upper faces
            // and overlay writes, before any sample is taken. A proven brick publishes
            // its sign without a payload; the first payload reader samples it with the
            // unchanged canonical path (EnsurePayload). Its full charge stays reserved
            // here, so deferred sampling never needs quota and reads cannot fail on it.
            var proofStarted = measure ? Stopwatch.GetTimestamp() : 0;
            PlanetDensityInterval interval = default;
            var intervalProofAvailable = IntervalMode == DensityIntervalMode.ConservativeProof &&
                PlanetDensityIntervals.TryGet(_source, origin, upper, out interval);
            var intervalProven = intervalProofAvailable && interval.IsSurfaceFree;
            var proofTicks = measure ? Stopwatch.GetTimestamp() - proofStarted : 0;
            if (intervalProven)
            {
                lock (_gate)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (entry.Availability != BrickAvailability.Generating)
                        return false;
                    var publishing = measure ? Stopwatch.GetTimestamp() : 0;
                    entry.UniformDensitySign = true;
                    if (interval.Maximum < 0)
                        entry.ProvenSolidBlocks = AllBlocks;
                    else
                        entry.ProvenAirBlocks = AllBlocks;
                    entry.Availability = BrickAvailability.Known;
                    published = true;
                    if (measure)
                        timing = new(reserved - started, 0, proofTicks, 0, 0, Stopwatch.GetTimestamp() - publishing)
                        {
                            IntervalProvenBricks = 1,
                            SurfaceFreeBricks = 1,
                            DeferredPayloadBricks = 1,
                            ProvenSubBlocks = BlockCount
                        };
                    return true;
                }
            }

            // A straddling brick refines its proof over 16- and 8-cell sub-blocks (#338). Only
            // unproven sub-blocks are sampled now; proven ones keep their analytic sign and are
            // sampled on first read, so every value read anywhere remains canonical.
            ulong provenSolid = 0, provenAir = 0;
            if (IntervalMode == DensityIntervalMode.ConservativeProof && intervalProofAvailable)
            {
                var hierarchyStarted = measure ? Stopwatch.GetTimestamp() : 0;
                (provenSolid, provenAir) = ProveSubBlocks(origin);
                proofTicks += measure ? Stopwatch.GetTimestamp() - hierarchyStarted : 0;
            }
            var initialBlocks = AllBlocks & ~(provenSolid | provenAir);

            var allocating = measure ? Stopwatch.GetTimestamp() : 0;
            var density = new long[VertexCount];
            var materials = new ushort[CellCount];
            var allocated = measure ? Stopwatch.GetTimestamp() : 0;
            var (densityTicks, materialTicks) = Sample(origin, density, materials, initialBlocks, measure, cancellationToken);

            // Uncertain bounds and custom/cave fields keep the final-sample proof.
            // Zero is outside, just as in regular and Transvoxel sign classification.
            var classificationStarted = measure ? Stopwatch.GetTimestamp() : 0;
            var uniformDensitySign = initialBlocks == AllBlocks
                ? HasUniformDensitySign(density)
                : HasUniformDensitySign(density, initialBlocks, provenSolid, provenAir);
            var sampled = measure ? Stopwatch.GetTimestamp() : 0;
            densityTicks += sampled - classificationStarted + proofTicks;
            lock (_gate)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (entry.Availability != BrickAvailability.Generating)
                    return false;

                var seamStart = measure ? Stopwatch.GetTimestamp() : 0;
                ValidateSharedVertices(key, density, initialBlocks);
                var seams = measure ? Stopwatch.GetTimestamp() - seamStart : 0;
                entry.ProvenSolidBlocks = provenSolid;
                entry.ProvenAirBlocks = provenAir;
                entry.Publish(density, materials, initialBlocks);
                entry.UniformDensitySign = uniformDensitySign;
                entry.Availability = BrickAvailability.Known;
                published = true;
                if (measure)
                {
                    var publish = Stopwatch.GetTimestamp() - sampled - seams;
                    timing = new(reserved - started, allocated - allocating, densityTicks, materialTicks, seams, publish)
                    {
                        FullSignScanBricks = 1,
                        SurfaceFreeBricks = uniformDensitySign ? 1 : 0,
                        ProvenSubBlocks = BitOperations.PopCount(provenSolid | provenAir)
                    };
                }
                return true;
            }
        }
        finally
        {
            if (!published)
            {
                lock (_gate)
                    ReleaseEntry(entry);
            }
        }
    }

    private (long DensityTicks, long MaterialTicks) Sample(LatticeCoordinate origin, long[] density,
        ushort[] materials, ulong blocks, bool measure, CancellationToken cancellationToken)
    {
        if (blocks == 0)
            return (0, 0);
        if (measure || blocks != AllBlocks || _source is PlanetDensityField or PlanetGeologyField ||
            _source is VolumeEditOverlay { SupportsRowSampling: true } or VolumeEditOverlay { GeologyBaseline: not null })
            return SampleRows(origin, density, materials, blocks, measure, cancellationToken);

        for (var z = 0; z < VertexEdge; z++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            for (var y = 0; y < VertexEdge; y++)
            for (var x = 0; x < VertexEdge; x++)
            {
                var coordinate = new LatticeCoordinate(origin.X + x, origin.Y + y, origin.Z + z);
                density[Index(x, y, z, VertexEdge)] = _source.SampleDensity(coordinate);
                if (x < CellEdge && y < CellEdge && z < CellEdge)
                {
                    var material = _source.SampleMaterial(coordinate);
                    if (material == 0)
                        throw new InvalidOperationException("A generated cell must have a nonzero material identifier.");
                    materials[Index(x, y, z, CellEdge)] = material;
                }
            }
        }
        return (0, 0);
    }

    /// <summary>Reads that sampled deferred sub-blocks, over the lifetime of this store.</summary>
    internal long DeferredPayloadMaterializations => Interlocked.Read(ref _deferredMaterializations);

    /// <summary>Deferred 8-cell sub-blocks sampled on demand, over the lifetime of this store.</summary>
    internal long DeferredSubBlockSamples => Interlocked.Read(ref _deferredSubBlocks);

    /// <summary>Plan reads served by one canonical point sample instead of sampling a proven sub-block.</summary>
    internal long HaloPointSamples => Interlocked.Read(ref _haloPointSamples);

    // Eight-cell sub-blocks of a brick: bit x + 4y + 16z. Each covers its closed vertex
    // range [8b, 8b + 8] on every axis and its own cells [8b, 8b + 8).
    internal const int BlockEdge = 8;
    internal const int BlocksPerAxis = CellEdge / BlockEdge;
    internal const int BlockCount = BlocksPerAxis * BlocksPerAxis * BlocksPerAxis;
    internal const ulong AllBlocks = ulong.MaxValue;

    internal static int BlockBit(int x, int y, int z) => x + BlocksPerAxis * (y + BlocksPerAxis * z);

    // The one block whose closed range certainly contains a vertex (or owns a cell).
    internal static ulong VertexBlock(int x, int y, int z) =>
        1UL << BlockBit(Math.Min(x >> 3, BlocksPerAxis - 1), Math.Min(y >> 3, BlocksPerAxis - 1),
            Math.Min(z >> 3, BlocksPerAxis - 1));

    // Every block whose closed range contains the vertex: up to two per axis.
    internal static ulong ClosedVertexBlocks(int x, int y, int z)
    {
        int bx = ClosedBlocks(x), by = ClosedBlocks(y), bz = ClosedBlocks(z);
        ulong blocks = 0;
        for (var k = 0; k < BlocksPerAxis; k++)
        {
            if ((bz & (1 << k)) == 0)
                continue;
            for (var j = 0; j < BlocksPerAxis; j++)
                if ((by & (1 << j)) != 0)
                    blocks |= (ulong)bx << (BlocksPerAxis * (j + BlocksPerAxis * k));
        }
        return blocks;
    }

    // A plan's gradient, transition-face and material halo can touch a few values of a
    // proven sub-block that no reader has sampled. The scalar source path is bit-identical
    // to the row path (PlanetBrickRowParityTests), so such a value is sampled on its own
    // instead of sampling the whole 9^3-vertex block for it. Nothing is cached or charged.
    // Flat ground on a brick boundary needs a whole face of them, each several times. From the
    // vertex count of one block on, a brick therefore samples the blocks that it is asked for.
    internal const int MaximumHaloReads = (BlockEdge + 1) * (BlockEdge + 1) * (BlockEdge + 1);

    private long SampleHaloDensity(LatticeCoordinate vertex)
    {
        Interlocked.Increment(ref _haloPointSamples);
        return _source.SampleDensity(vertex);
    }

    private ushort SampleHaloMaterial(LatticeCoordinate cell)
    {
        Interlocked.Increment(ref _haloPointSamples);
        var material = _source.SampleMaterial(cell);
        if (material == 0)
            throw new InvalidOperationException("A generated cell must have a nonzero material identifier.");
        return material;
    }

    // Lazy 32/16/8 subdivision with the #211 local bound: a 16-cell child that is proven
    // proves its eight 8-cell blocks; only straddling children are refined.
    private (ulong Solid, ulong Air) ProveSubBlocks(LatticeCoordinate origin)
    {
        ulong solid = 0, air = 0;
        for (var child = 0; child < 8; child++)
        {
            int cx = (child & 1) * 2, cy = ((child >> 1) & 1) * 2, cz = (child >> 2) * 2;
            ulong childBlocks = 0;
            for (var dz = 0; dz < 2; dz++)
            for (var dy = 0; dy < 2; dy++)
            for (var dx = 0; dx < 2; dx++)
                childBlocks |= 1UL << BlockBit(cx + dx, cy + dy, cz + dz);
            if (!TryProve(origin, cx, cy, cz, 2 * BlockEdge, out var childSolid))
            {
                for (var dz = 0; dz < 2; dz++)
                for (var dy = 0; dy < 2; dy++)
                for (var dx = 0; dx < 2; dx++)
                {
                    if (TryProve(origin, cx + dx, cy + dy, cz + dz, BlockEdge, out var blockSolid))
                    {
                        var bit = 1UL << BlockBit(cx + dx, cy + dy, cz + dz);
                        if (blockSolid) solid |= bit; else air |= bit;
                    }
                }
                continue;
            }
            if (childSolid) solid |= childBlocks; else air |= childBlocks;
        }
        return (solid, air);

        bool TryProve(LatticeCoordinate o, int bx, int by, int bz, int edge, out bool isSolid)
        {
            // Block coordinates are in 8-cell units; the closed box includes shared upper faces.
            var minimum = new LatticeCoordinate(o.X + bx * BlockEdge, o.Y + by * BlockEdge, o.Z + bz * BlockEdge);
            var maximum = new LatticeCoordinate(minimum.X + edge, minimum.Y + edge, minimum.Z + edge);
            isSolid = false;
            if (!PlanetDensityIntervals.TryGet(_source, minimum, maximum, out var bound) || !bound.IsSurfaceFree)
                return false;
            isSolid = bound.Maximum < 0;
            return true;
        }
    }

    // Samples the requested sub-blocks once, with the generation path. Sampling is deterministic
    // for this immutable source, so values are bit-identical to an eagerly generated brick;
    // rewriting a shared vertex stores the value it already holds. Callers hold a lease or read
    // session on the entry (or a store reference, for fingerprints); the entry's charge was
    // reserved at generation. Lock order: lease gate -> entry gate -> store gate.
    private void EnsureBlocks(Entry entry, ulong blocks)
    {
        if ((entry.SampledBlocks & blocks) == blocks)
            return;
        lock (entry.MaterializationGate)
        {
            var missing = blocks & ~entry.SampledBlocks;
            if (missing == 0)
                return;
            var (density, materials) = entry.Arrays;
            if (density is not null && entry.ArraysShared)
            {
                density = (long[])density.Clone();
                materials = (ushort[])materials!.Clone();
            }
            density ??= new long[VertexCount];
            materials ??= new ushort[CellCount];
            Sample(entry.Key.Vertex(0, 0, 0), density, materials, missing, false, CancellationToken.None);
            var sampled = entry.SampledBlocks | missing;
            lock (_gate)
            {
                // Earlier vertices were compared when they were sampled; compare the new ones.
                ValidateSharedVertices(entry.Key, density, missing);
                entry.Donor = null;
                entry.Publish(density, materials, sampled);
            }
            Interlocked.Increment(ref _deferredMaterializations);
            Interlocked.Add(ref _deferredSubBlocks, BitOperations.PopCount(missing));
        }
    }

    private (long[] Density, ushort[] Materials) EnsurePayload(Entry entry)
    {
        EnsureBlocks(entry, AllBlocks);
        return entry.CompletePayload!.Value;
    }

    private (long DensityTicks, long MaterialTicks) SampleRows(LatticeCoordinate origin, long[] density,
        ushort[] materials, ulong blocks, bool measure, CancellationToken cancellationToken)
    {
        if (blocks != AllBlocks)
            return SampleBlockRows(origin, density, materials, blocks, measure, cancellationToken);
        var overlay = _source as VolumeEditOverlay;
        var field = _source as PlanetDensityField ?? overlay?.DensityBaseline;
        var geology = _source as PlanetGeologyField ?? overlay?.GeologyBaseline;
        var reuseRows = field?.SupportsBrickRowReuse == true;
        var setupStart = measure ? Stopwatch.GetTimestamp() : 0;
        Span<int> scratch = reuseRows ? stackalloc int[PlanetDensityField.BrickRows.ScratchLength] : [];
        Span<long> uncarved = geology is null ? [] : stackalloc long[VertexEdge];
        // The V3 relief depends on X and Z only, so one row serves every Y of a Z plane.
        Span<long> relief = geology is { HasConnectedRelief: true } ? stackalloc long[VertexEdge] : [];
        Span<PlanetGeologyField.CaveCell> caves = geology is null ? [] : stackalloc PlanetGeologyField.CaveCell[PlanetGeologyField.CaveCell.PerBrick];
        Span<long> unedited = geology is not null && overlay is not null ? stackalloc long[VertexEdge] : [];
        var brickRows = reuseRows ? new PlanetDensityField.BrickRows(field!, origin, scratch) : default;
        long densityTicks = measure ? Stopwatch.GetTimestamp() - setupStart : 0, materialTicks = 0;
        for (var z = 0; z < VertexEdge; z++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!relief.IsEmpty)
            {
                var reliefStart = measure ? Stopwatch.GetTimestamp() : 0;
                geology!.SampleReliefRow(origin with { Z = origin.Z + z }, relief);
                densityTicks += measure ? Stopwatch.GetTimestamp() - reliefStart : 0;
            }
            for (var y = 0; y < VertexEdge; y++)
            {
                // The source is immutable. Group each row by sample type to avoid a timer read for each value.
                var rowStart = measure ? Stopwatch.GetTimestamp() : 0;
                var row = new LatticeCoordinate(origin.X, origin.Y + y, origin.Z + z);
                var densityRow = density.AsSpan(Index(0, y, z, VertexEdge), VertexEdge);
                var naturalDensity = unedited.IsEmpty ? densityRow : unedited;
                if (geology is not null)
                {
                    geology.SampleDensityRow(row, relief, caves, uncarved, naturalDensity);
                    if (overlay is not null)
                    {
                        naturalDensity.CopyTo(densityRow);
                        overlay.ApplyDensityRow(row, densityRow);
                    }
                }
                else if (reuseRows)
                {
                    brickRows.SampleDensity(row, densityRow);
                    overlay?.ApplyDensityRow(row, densityRow);
                }
                else
                    SampleDensityRow(row, densityRow);
                var densityEnd = measure ? Stopwatch.GetTimestamp() : 0;
                densityTicks += densityEnd - rowStart;
                if (y == CellEdge || z == CellEdge)
                    continue;

                var materialRow = materials.AsSpan(Index(0, y, z, CellEdge), CellEdge);
                if (geology is not null)
                {
                    geology.SampleMaterialRow(row, uncarved, naturalDensity, materialRow);
                    overlay?.ApplyMaterialRow(row, materialRow);
                }
                else if (reuseRows)
                {
                    brickRows.SampleMaterial(row, materialRow);
                    overlay?.ApplyMaterialRow(row, materialRow);
                }
                else
                    SampleMaterialRow(row, materialRow);
                foreach (var material in materialRow)
                {
                    if (material == 0)
                        throw new InvalidOperationException("A generated cell must have a nonzero material identifier.");
                }
                materialTicks += measure ? Stopwatch.GetTimestamp() - densityEnd : 0;
            }
        }
        return (densityTicks, materialTicks);
    }

    // Partial sampling exists only for sources with analytic proofs: V1/V2/V3 fields and
    // their edit overlays. Each row samples the merged X segments of the requested blocks whose
    // closed Y/Z ranges contain it; materials cover only the requested blocks' own cells.
    private (long DensityTicks, long MaterialTicks) SampleBlockRows(LatticeCoordinate origin, long[] density,
        ushort[] materials, ulong blocks, bool measure, CancellationToken cancellationToken)
    {
        var overlay = _source as VolumeEditOverlay;
        var geology = _source as PlanetGeologyField ?? overlay?.GeologyBaseline;
        var field = _source as PlanetDensityField ?? overlay?.DensityBaseline;
        if (field is null && geology is null)
            throw new InvalidOperationException("Partial brick sampling requires a generator with an analytic proof.");
        var reuseRows = field?.SupportsBrickRowReuse == true;
        Span<int> scratch = reuseRows ? stackalloc int[PlanetDensityField.BrickRows.ScratchLength] : [];
        var brickRows = reuseRows ? new PlanetDensityField.BrickRows(field!, origin, scratch) : default;
        // Geology materials read the row's uncarved and natural (unedited) densities at each cell's
        // lower vertex. Material segments lie inside the row's density segments, so both are current.
        Span<long> uncarved = geology is null ? [] : stackalloc long[VertexEdge];
        // The V3 relief depends on X and Z only, so one row serves every Y of a Z plane.
        Span<long> relief = geology is { HasConnectedRelief: true } ? stackalloc long[VertexEdge] : [];
        Span<PlanetGeologyField.CaveCell> caves = geology is null ? [] : stackalloc PlanetGeologyField.CaveCell[PlanetGeologyField.CaveCell.PerBrick];
        Span<long> unedited = geology is not null && overlay is not null ? stackalloc long[VertexEdge] : [];
        long densityTicks = 0, materialTicks = 0;
        var bounds = BlockBounds(blocks);
        for (var z = bounds.MinZ; z <= bounds.MaxZ; z++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!relief.IsEmpty)
            {
                var reliefStart = measure ? Stopwatch.GetTimestamp() : 0;
                geology!.SampleReliefRow(origin with { Z = origin.Z + z }, relief);
                densityTicks += measure ? Stopwatch.GetTimestamp() - reliefStart : 0;
            }
            var zBlocks = ClosedBlocks(z);
            for (var y = bounds.MinY; y <= bounds.MaxY; y++)
            {
                var rowStart = measure ? Stopwatch.GetTimestamp() : 0;
                var yBlocks = ClosedBlocks(y);
                var densityColumns = 0;
                for (var bz = 0; bz < BlocksPerAxis; bz++)
                for (var by = 0; by < BlocksPerAxis; by++)
                    if ((zBlocks & (1 << bz)) != 0 && (yBlocks & (1 << by)) != 0)
                        densityColumns |= (int)(blocks >> (BlocksPerAxis * (by + BlocksPerAxis * bz))) & 0xF;
                if (densityColumns == 0)
                    continue;

                var row = new LatticeCoordinate(origin.X, origin.Y + y, origin.Z + z);
                var densityRow = density.AsSpan(Index(0, y, z, VertexEdge), VertexEdge);
                for (var bx = 0; bx < BlocksPerAxis;)
                {
                    if ((densityColumns & (1 << bx)) == 0) { bx++; continue; }
                    var first = bx;
                    while (bx < BlocksPerAxis && (densityColumns & (1 << bx)) != 0)
                        bx++;
                    var start = first * BlockEdge;
                    var length = (bx - first) * BlockEdge + 1;
                    var segment = densityRow.Slice(start, length);
                    var segmentOrigin = row with { X = row.X + start };
                    if (geology is not null)
                    {
                        var natural = unedited.IsEmpty ? segment : unedited.Slice(start, length);
                        geology.SampleDensityRow(segmentOrigin, relief.IsEmpty ? [] : relief.Slice(start, length),
                            caves, uncarved.Slice(start, length), natural);
                        if (overlay is not null)
                            natural.CopyTo(segment);
                    }
                    else if (reuseRows)
                        brickRows.SampleDensity(row, densityRow, start, length);
                    else
                        field!.SampleDensityRow(segmentOrigin, segment);
                    overlay?.ApplyDensityRow(segmentOrigin, segment);
                }
                var densityEnd = measure ? Stopwatch.GetTimestamp() : 0;
                densityTicks += densityEnd - rowStart;
                if (y == CellEdge || z == CellEdge)
                    continue;

                var materialColumns = (int)(blocks >> (BlocksPerAxis * ((y >> 3) + BlocksPerAxis * (z >> 3)))) & 0xF;
                var materialRow = materials.AsSpan(Index(0, y, z, CellEdge), CellEdge);
                for (var bx = 0; bx < BlocksPerAxis;)
                {
                    if ((materialColumns & (1 << bx)) == 0) { bx++; continue; }
                    var first = bx;
                    while (bx < BlocksPerAxis && (materialColumns & (1 << bx)) != 0)
                        bx++;
                    var start = first * BlockEdge;
                    var segment = materialRow.Slice(start, (bx - first) * BlockEdge);
                    var segmentOrigin = row with { X = row.X + start };
                    if (geology is not null)
                    {
                        var natural = unedited.IsEmpty ? densityRow : unedited;
                        geology.SampleMaterialRow(segmentOrigin, uncarved.Slice(start, segment.Length),
                            natural.Slice(start, segment.Length), segment);
                    }
                    else if (reuseRows)
                        brickRows.SampleMaterial(row, materialRow, start, segment.Length);
                    else
                        field!.SampleMaterialRow(segmentOrigin, segment);
                    overlay?.ApplyMaterialRow(segmentOrigin, segment);
                    foreach (var material in segment)
                    {
                        if (material == 0)
                            throw new InvalidOperationException("A generated cell must have a nonzero material identifier.");
                    }
                }
                materialTicks += measure ? Stopwatch.GetTimestamp() - densityEnd : 0;
            }
        }
        return (densityTicks, materialTicks);
    }

    // Closed vertex bounds of a set of blocks, per axis.
    private static (int MinX, int MaxX, int MinY, int MaxY, int MinZ, int MaxZ) BlockBounds(ulong blocks)
    {
        int minX = BlocksPerAxis, maxX = -1, minY = BlocksPerAxis, maxY = -1, minZ = BlocksPerAxis, maxZ = -1;
        for (var rest = blocks; rest != 0; rest &= rest - 1)
        {
            var bit = BitOperations.TrailingZeroCount(rest);
            int x = bit % BlocksPerAxis, y = bit / BlocksPerAxis % BlocksPerAxis, z = bit / (BlocksPerAxis * BlocksPerAxis);
            minX = Math.Min(minX, x); maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y); maxY = Math.Max(maxY, y);
            minZ = Math.Min(minZ, z); maxZ = Math.Max(maxZ, z);
        }
        return (minX * BlockEdge, maxX * BlockEdge + BlockEdge, minY * BlockEdge, maxY * BlockEdge + BlockEdge,
            minZ * BlockEdge, maxZ * BlockEdge + BlockEdge);
    }

    // Bit b is set when vertex coordinate c lies in block b's closed range [8b, 8b + 8].
    private static int ClosedBlocks(int c)
    {
        var upper = Math.Min(c >> 3, BlocksPerAxis - 1);
        return (1 << upper) | ((c & 7) == 0 && c > 0 && c < CellEdge ? 1 << (upper - 1) : 0);
    }

    private void SampleDensityRow(LatticeCoordinate origin, Span<long> values)
    {
        if (_source is PlanetDensityField field)
        {
            field.SampleDensityRow(origin, values);
            return;
        }
        if (_source is VolumeEditOverlay overlay && overlay.TrySampleDensityRow(origin, values))
            return;
        for (var x = 0; x < values.Length; x++)
            values[x] = _source.SampleDensity(origin with { X = origin.X + x });
    }

    private void SampleMaterialRow(LatticeCoordinate origin, Span<ushort> values)
    {
        if (_source is PlanetDensityField field)
        {
            field.SampleMaterialRow(origin, values);
            return;
        }
        if (_source is VolumeEditOverlay overlay && overlay.TrySampleMaterialRow(origin, values))
            return;
        for (var x = 0; x < values.Length; x++)
            values[x] = _source.SampleMaterial(origin with { X = origin.X + x });
    }

    /// <summary>Hashes each immutable payload separately in native numeric byte order, little-endian on Windows x64.</summary>
    internal (string DensitySha256, string MaterialSha256) Fingerprint(LatticeBrick key)
    {
        Entry entry;
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var known) || known.Availability != BrickAvailability.Known)
                throw new InvalidOperationException("Brick fingerprints require a published payload.");
            entry = known;
        }
        var (density, materials) = EnsurePayload(entry);

        return (Convert.ToHexStringLower(SHA256.HashData(MemoryMarshal.AsBytes(density.AsSpan()))),
            Convert.ToHexStringLower(SHA256.HashData(MemoryMarshal.AsBytes(materials.AsSpan()))));
    }

    /// <summary>Acquires a reader of a published brick if a lease slot is available.</summary>
    public BrickLease? TryAcquire(LatticeBrick key)
    {
        lock (_gate)
        {
            if (_leases == _leaseLimit || !_entries.TryGetValue(key, out var entry) ||
                entry.Availability != BrickAvailability.Known)
                return null;

            var lease = new BrickLease(this, entry);
            entry.Readers++;
            _leases++;
            return lease;
        }
    }

    /// <summary>Revokes new access. Generation or existing readers keep the reservation until they finish.</summary>
    public bool Evict(LatticeBrick key)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var entry) || entry.Availability == BrickAvailability.Unavailable)
                return false;

            var release = entry.Availability == BrickAvailability.Known && entry.Readers == 0;
            entry.Availability = BrickAvailability.Unavailable;
            if (release)
                ReleaseEntry(entry);
            return true;
        }
    }

    private void ReleaseReader(Entry entry)
    {
        lock (_gate)
        {
            entry.Readers--;
            _leases--;
            if (entry.Readers == 0 && entry.Availability == BrickAvailability.Unavailable)
                ReleaseEntry(entry);
        }
    }

    private void ReleaseEntry(Entry entry)
    {
        _entries.Remove(entry.Key);
        _chargedBytes -= BrickPayloadBytes;
    }

    // Compare all intersecting faces, edges and corners against published payloads,
    // including evicted payloads still visible to readers. Concurrent generators publish serially.
    // The donor compared all its sampled vertices. Entries that still hold only its samples need no second comparison.
    private void ValidateSharedVertices(LatticeBrick key, long[] density, ulong sampled, object? donor = null)
    {
        if ((sampled & BoundaryBlocks) == 0)
            return;
        var bounds = sampled == AllBlocks ? (0, CellEdge, 0, CellEdge, 0, CellEdge) : BlockBounds(sampled);
        for (var dz = -1; dz <= 1; dz++)
        for (var dy = -1; dy <= 1; dy++)
        for (var dx = -1; dx <= 1; dx++)
        {
            var neighbor = new LatticeBrick(key.X + dx, key.Y + dy, key.Z + dz);
            // Unsampled vertices on either side are compared when they are sampled.
            if (neighbor == key || !_entries.TryGetValue(neighbor, out var entry) || entry.Arrays.Density is not { } other ||
                donor is not null && ReferenceEquals(entry.Donor, donor))
                continue;
            var otherSampled = entry.SampledBlocks;
            var complete = sampled == AllBlocks && otherSampled == AllBlocks;

            for (var z = Math.Max(bounds.Item5, dz * CellEdge); z <= Math.Min(bounds.Item6, (dz + 1) * CellEdge); z++)
            for (var y = Math.Max(bounds.Item3, dy * CellEdge); y <= Math.Min(bounds.Item4, (dy + 1) * CellEdge); y++)
            for (var x = Math.Max(bounds.Item1, dx * CellEdge); x <= Math.Min(bounds.Item2, (dx + 1) * CellEdge); x++)
            {
                int ox = x - dx * CellEdge, oy = y - dy * CellEdge, oz = z - dz * CellEdge;
                if (!complete && (!IsVertexSampled(sampled, x, y, z) || !IsVertexSampled(otherSampled, ox, oy, oz)))
                    continue;
                var matching = Index(ox, oy, oz, VertexEdge);
                if (density[Index(x, y, z, VertexEdge)] != other[matching])
                    throw new InvalidOperationException("The source returned conflicting density at a shared vertex.");
            }
        }
    }

    private static int Index(int x, int y, int z, int edge) => (z * edge + y) * edge + x;

    private static bool IsVertexSampled(ulong sampled, int x, int y, int z) =>
        sampled == AllBlocks || (sampled & VertexAxisBlocks[x] & VertexAxisBlocks[VertexEdge + y] &
            VertexAxisBlocks[2 * VertexEdge + z]) != 0;

    // For each axis and vertex coordinate, the blocks whose closed range contains it on that axis.
    private static readonly ulong[] VertexAxisBlocks = CreateVertexAxisBlocks();

    private static ulong[] CreateVertexAxisBlocks()
    {
        var result = new ulong[3 * VertexEdge];
        for (var axis = 0; axis < 3; axis++)
        for (var c = 0; c < VertexEdge; c++)
        {
            var closed = ClosedBlocks(c);
            for (var bit = 0; bit < BlockCount; bit++)
            {
                var coordinate = axis == 0 ? bit % BlocksPerAxis : axis == 1 ? bit / BlocksPerAxis % BlocksPerAxis :
                    bit / (BlocksPerAxis * BlocksPerAxis);
                if ((closed & (1 << coordinate)) != 0)
                    result[axis * VertexEdge + c] |= 1UL << bit;
            }
        }
        return result;
    }

    // Blocks that touch a brick face, edge or corner (any block coordinate 0 or 3).
    private const ulong BoundaryBlocks = ~0x0000_0660_0660_0000UL;

    // Exact sign homogeneity of a partially sampled brick: every proven block has the same
    // analytic sign, and every vertex of every sampled block's closed range matches it.
    private static bool HasUniformDensitySign(long[] density, ulong sampled, ulong provenSolid, ulong provenAir)
    {
        if (provenSolid != 0 && provenAir != 0)
            return false;
        bool? solid = provenSolid != 0 ? true : provenAir != 0 ? false : null;
        for (var bit = 0; bit < BlockCount; bit++)
        {
            if ((sampled & (1UL << bit)) == 0)
                continue;
            int bx = bit % BlocksPerAxis * BlockEdge, by = bit / BlocksPerAxis % BlocksPerAxis * BlockEdge,
                bz = bit / (BlocksPerAxis * BlocksPerAxis) * BlockEdge;
            for (var z = bz; z <= bz + BlockEdge; z++)
            for (var y = by; y <= by + BlockEdge; y++)
            {
                var row = density.AsSpan(Index(bx, y, z, VertexEdge), BlockEdge + 1);
                solid ??= row[0] < 0;
                if (solid.Value ? row.ContainsAnyInRange(0L, long.MaxValue) : row.ContainsAnyInRange(long.MinValue, -1L))
                    return false;
            }
        }
        return true;
    }

    private static bool HasUniformDensitySign(ReadOnlySpan<long> density) => density[0] < 0
        ? !density.ContainsAnyInRange(0L, long.MaxValue)
        : !density.ContainsAnyInRange(long.MinValue, -1L);

    private static int CheckedIndex(int x, int y, int z, int edge)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(x);
        ArgumentOutOfRangeException.ThrowIfNegative(y);
        ArgumentOutOfRangeException.ThrowIfNegative(z);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(x, edge);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(y, edge);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(z, edge);
        return Index(x, y, z, edge);
    }

    internal sealed class Entry(LatticeBrick key)
    {
        private PayloadArrays? _payload;

        public LatticeBrick Key { get; } = key;
        public BrickAvailability Availability { get; set; } = BrickAvailability.Generating;
        public bool UniformDensitySign { get; set; }
        /// <summary>Sub-blocks proven solid or air before sampling; immutable once published.</summary>
        public ulong ProvenSolidBlocks { get; set; }
        public ulong ProvenAirBlocks { get; set; }
        public int Readers { get; set; }
        private int _haloReads;
        public object MaterializationGate { get; } = new();
        /// <summary>The store that sampled everything this entry holds. Guarded by the owning store's gate.</summary>
        public object? Donor { get; set; }

        public ulong ProvenBlocks => ProvenSolidBlocks | ProvenAirBlocks;

        /// <summary>
        /// Whether one more value of a proven sub-block is sampled on its own. Parallel readers may lose
        /// a count. That moves only the change to whole blocks, never a value.
        /// </summary>
        public bool TryCountHaloRead()
        {
            if (_haloReads >= MaximumHaloReads)
                return false;
            _haloReads++;
            return true;
        }

        // One immutable reference publishes the arrays and the blocks whose values they hold.
        // Arrays are written only for unsampled blocks, under the materialization gate, and never while shared.
        public ulong SampledBlocks => Volatile.Read(ref _payload)?.Sampled ?? 0;

        public (long[]? Density, ushort[]? Materials) Arrays =>
            Volatile.Read(ref _payload) is { } payload ? (payload.Density, payload.Materials) : (null, null);

        public (long[] Density, ushort[] Materials)? CompletePayload =>
            Volatile.Read(ref _payload) is { Sampled: AllBlocks } payload ? (payload.Density, payload.Materials) : null;

        public long[]? DensityIfSampled(ulong block) =>
            Volatile.Read(ref _payload) is { } payload && (payload.Sampled & block) != 0 ? payload.Density : null;

        /// <summary>The densities, if the vertex and its neighbors along the axes are sampled.</summary>
        public long[]? InnerDensity(int x, int y, int z)
        {
            if (CompleteDensity is { } complete)
                return complete;
            if (Volatile.Read(ref _payload) is not { } payload)
                return null;
            var blocks = VertexBlock(x - 1, y, z) | VertexBlock(x + 1, y, z) | VertexBlock(x, y - 1, z) |
                VertexBlock(x, y + 1, z) | VertexBlock(x, y, z - 1) | VertexBlock(x, y, z + 1);
            return (payload.Sampled & blocks) == blocks ? payload.Density : null;
        }

        public ushort[]? MaterialsIfSampled(ulong block) =>
            Volatile.Read(ref _payload) is { } payload && (payload.Sampled & block) != 0 ? payload.Materials : null;

        // Complete payloads are also published as plain arrays for the hot read path.
        public long[]? CompleteDensity => Volatile.Read(ref _completeDensity);
        public ushort[]? CompleteMaterials => Volatile.Read(ref _completeMaterials);
        private long[]? _completeDensity;
        private ushort[]? _completeMaterials;

        public bool ArraysShared => Volatile.Read(ref _payload)?.Shared == true;

        /// <summary>Hands the arrays to another entry. The caller holds the materialization gate.</summary>
        public (long[] Density, ushort[] Materials) ShareArrays()
        {
            var payload = _payload!;
            if (!payload.Shared)
                Volatile.Write(ref _payload, payload with { Shared = true });
            return (payload.Density, payload.Materials);
        }

        public void Publish(long[] density, ushort[] materials, ulong sampled, bool shared = false)
        {
            Volatile.Write(ref _payload, new PayloadArrays(density, materials, sampled, shared));
            if (sampled == AllBlocks)
            {
                Volatile.Write(ref _completeMaterials, materials);
                Volatile.Write(ref _completeDensity, density);
            }
        }

        private sealed record PayloadArrays(long[] Density, ushort[] Materials, ulong Sampled, bool Shared);
    }

    /// <summary>
    /// An immutable brick reader. Disposal revokes public access immediately; active plan read
    /// sessions defer returning its existing lease slot and allowing retirement until they finish.
    /// </summary>
    public sealed class BrickLease : IDisposable
    {
        private readonly object _gate = new();
        private readonly PlanetBrickStore _store;
        private Entry? _entry;
        private int _readSessions;
        private bool _disposed;

        internal BrickLease(PlanetBrickStore store, Entry entry)
        {
            _store = store;
            _entry = entry;
            Key = entry.Key;
        }

        public LatticeBrick Key { get; }
        public PlanetDescriptor Descriptor => _store.Descriptor;

        internal bool SharesStoreWith(BrickLease other) => ReferenceEquals(_store, other._store);

        /// <summary>Reads a signed density vertex, including the shared upper boundary.</summary>
        public long ReadDensity(int x, int y, int z)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var index = CheckedIndex(x, y, z, VertexEdge);
                return (_entry!.CompleteDensity ?? DensityPayload(VertexBlock(x, y, z)))[index];
            }
        }

        /// <summary>Reads a cell material. Its identifier is independent of density sign.</summary>
        public ushort ReadMaterial(int x, int y, int z)
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                var index = CheckedIndex(x, y, z, CellEdge);
                return (_entry!.CompleteMaterials ?? MaterialPayload(VertexBlock(x, y, z)))[index];
            }
        }

        // A plan pairs these calls for its lifetime. Its Enter/Exit guard keeps every
        // in-flight extraction inside that lifetime, including concurrent plan disposal.
        // Sessions retain this lease's existing charged store reader and quota slot;
        // they do not acquire another reader, copy payloads or keep uncharged arrays.
        internal void EnterReadSession()
        {
            lock (_gate)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                _readSessions = checked(_readSessions + 1);
            }
        }

        internal void ExitReadSession()
        {
            lock (_gate)
            {
                if (_readSessions == 0)
                    throw new InvalidOperationException("The brick has no active read session.");
                _readSessions--;
                if (_disposed && _readSessions == 0)
                    ReleaseReader();
            }
        }

        // Only callers holding their own session and preventing its concurrent exit
        // may use these accessors. VolumeMeshPlan supplies that guard once per build,
        // rather than taking a monitor for each immutable density or material value.
        internal bool HasUniformDensitySignInSession()
        {
            EnsureReadSession();
            return _entry!.UniformDensitySign;
        }

        internal long ReadDensityInSession(int x, int y, int z)
        {
            EnsureReadSession();
            var index = CheckedIndex(x, y, z, VertexEdge);
            var entry = _entry!;
            return (entry.CompleteDensity ?? entry.DensityIfSampled(VertexBlock(x, y, z)))?[index] ??
                ReadUnsampledDensityInSession(entry, x, y, z, index);
        }

        /// <summary>Central differences of a vertex whose six neighbors this brick holds and has sampled.</summary>
        internal bool TryReadInnerGradientInSession(int x, int y, int z, out Vector3 gradient)
        {
            EnsureReadSession();
            gradient = default;
            if (x is < 1 or >= CellEdge || y is < 1 or >= CellEdge || z is < 1 or >= CellEdge ||
                _entry!.InnerDensity(x, y, z) is not { } density)
                return false;

            var index = Index(x, y, z, VertexEdge);
            gradient = new(Half(density[index + 1], density[index - 1]),
                Half(density[index + VertexEdge], density[index - VertexEdge]),
                Half(density[index + VertexEdge * VertexEdge], density[index - VertexEdge * VertexEdge]));
            return true;

            static float Half(long high, long low) => (float)(((double)high - low) / 2);
        }

        // Any sampled block whose closed range contains the vertex holds its canonical value.
        // An unproven block is sampled by the mesher anyway; a proven one only for this halo.
        [MethodImpl(MethodImplOptions.NoInlining)]
        private long ReadUnsampledDensityInSession(Entry entry, int x, int y, int z, int index)
        {
            var blocks = ClosedVertexBlocks(x, y, z);
            if (entry.DensityIfSampled(blocks) is { } density)
                return density[index];
            var unproven = blocks & ~entry.ProvenBlocks;
            if (unproven == 0)
            {
                if (entry.TryCountHaloRead())
                    return _store.SampleHaloDensity(Key.Vertex(x, y, z));
                unproven = blocks;
            }
            return DensityPayload(unproven & (0 - unproven))[index];
        }

        internal ReadOnlySpan<long> ReadRegularDensityRowInSession(int y, int z)
        {
            EnsureReadSession();
            // The upper X boundary is read canonically by the plan, not from this brick.
            // Only columns of blocks sampled by EnsureBlocksInSession are canonical.
            var payload = _entry!.Arrays.Density ??
                throw new InvalidOperationException("Rows require sampled sub-blocks.");
            return payload.AsSpan(CheckedIndex(0, y, z, VertexEdge), CellEdge);
        }

        internal ushort ReadMaterialInSession(int x, int y, int z)
        {
            EnsureReadSession();
            var index = CheckedIndex(x, y, z, CellEdge);
            var entry = _entry!;
            if (entry.CompleteMaterials is { } complete)
                return complete[index];
            var block = VertexBlock(x, y, z);
            if (entry.MaterialsIfSampled(block) is { } materials)
                return materials[index];
            return (entry.ProvenBlocks & block) != 0 && entry.TryCountHaloRead()
                ? _store.SampleHaloMaterial(Key.Vertex(x, y, z))
                : MaterialPayload(block)[index];
        }

        /// <summary>Sub-blocks of this brick whose closed range is analytically sign-homogeneous.</summary>
        internal ulong ProvenBlocksInSession()
        {
            EnsureReadSession();
            return _entry!.ProvenBlocks;
        }

        internal void EnsureBlocksInSession(ulong blocks)
        {
            EnsureReadSession();
            _store.EnsureBlocks(_entry!, blocks);
        }

        // Fast path: the containing block is sampled. Otherwise sample it once.
        private long[] DensityPayload(ulong block)
        {
            var entry = _entry!;
            if (entry.DensityIfSampled(block) is { } density)
                return density;
            _store.EnsureBlocks(entry, block);
            return entry.DensityIfSampled(block)!;
        }

        private ushort[] MaterialPayload(ulong block)
        {
            var entry = _entry!;
            if (entry.MaterialsIfSampled(block) is { } materials)
                return materials;
            _store.EnsureBlocks(entry, block);
            return entry.MaterialsIfSampled(block)!;
        }

        private void EnsureReadSession()
        {
            if (Volatile.Read(ref _readSessions) == 0)
                throw new InvalidOperationException("A brick read requires an active read session.");
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                    return;
                _disposed = true;
                if (_readSessions == 0)
                    ReleaseReader();
            }
        }

        // Called under the lease gate only after public access is revoked and all
        // sessions finish. No accessor may retain a payload past this quota release.
        private void ReleaseReader()
        {
            var entry = _entry!;
            _entry = null;
            _store.ReleaseReader(entry);
        }
    }
}
