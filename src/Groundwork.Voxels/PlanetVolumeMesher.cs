using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;

namespace Groundwork.Voxels;

/// <summary>A brick reader and its sampling stride. Adjacent strides must be equal or differ by 2:1.</summary>
public readonly record struct VolumeMeshInput(PlanetBrickStore.BrickLease Brick, int Stride);

public readonly record struct VolumeVertex(Vector3 Position, Vector3 Normal, ushort Material);
public readonly record struct VolumeTriangle(VolumeVertex A, VolumeVertex B, VolumeVertex C)
{
    /// <summary>True for geometry emitted by the 2:1 transition cells.</summary>
    public bool IsTransition { get; init; }
}

/// <summary>Immutable mesh of one complete 2�2�2 brick neighborhood, relative to its canonical origin.</summary>
public sealed class PlanetVolumeMesh
{
    private readonly VolumeTriangle[] _triangles;
    private readonly uint[] _colors = [];

    internal PlanetVolumeMesh(PlanetDescriptor descriptor, LatticeCoordinate origin, ulong revision,
        byte lodMask, string planIdentity, VolumeTriangle[] triangles, uint[]? colors = null)
        : this(descriptor, origin, revision, lodMask, planIdentity, triangles, OuterRadius(origin, triangles))
    {
        _colors = colors ?? [];
    }

    private PlanetVolumeMesh(PlanetDescriptor descriptor, LatticeCoordinate origin, ulong revision,
        byte lodMask, string planIdentity, VolumeTriangle[] triangles, double outerRadiusCells)
    {
        Descriptor = descriptor;
        Origin = origin;
        TerrainRevision = revision;
        LodMask = lodMask;
        PlanIdentity = planIdentity;
        _triangles = triangles;
        OuterRadiusCells = outerRadiusCells;
    }

    public const uint MesherVersion = 2;
    public PlanetDescriptor Descriptor { get; }
    public LatticeCoordinate Origin { get; }
    public ulong TerrainRevision { get; }
    public byte LodMask { get; }
    public string PlanIdentity { get; }
    public ReadOnlySpan<VolumeTriangle> Triangles => _triangles;
    /// <summary>Packed RGBA8 colors of the three vertices of each triangle, or none if the color policy of the renderer gives them.
    /// Only distant ground with its own surface has them, see <see cref="PlanetDistantTerrain.WithSurface"/>.</summary>
    public ReadOnlySpan<uint> Colors => _colors;

    /// <summary>Outward bound of every vertex distance from the planet centre, in cells; zero without triangles.</summary>
    /// <remarks>Computed once by the mesh worker. Not finite when a vertex is not finite.</remarks>
    internal double OuterRadiusCells { get; }

    internal PlanetVolumeMesh ForPlan(VolumeMeshPlan plan) =>
        new(plan.Descriptor, Origin, plan.TerrainRevision, LodMask, plan.Identity, _triangles, OuterRadiusCells);

    internal bool SharesTriangles(PlanetVolumeMesh other) => ReferenceEquals(_triangles, other._triangles);

    private static double OuterRadius(LatticeCoordinate origin, VolumeTriangle[] triangles)
    {
        var squared = 0d;
        foreach (ref readonly var triangle in triangles.AsSpan())
            squared = Math.Max(squared, Math.Max(Square(triangle.A.Position),
                Math.Max(Square(triangle.B.Position), Square(triangle.C.Position))));
        // Math.Max propagates NaN. Three additions, three squares and one square root stay
        // far below 16 roundings, so 2^-48 relative growth is outward in the lattice domain.
        return squared == 0 ? 0 : Math.BitIncrement(Math.Sqrt(squared) * (1 + Math.ScaleB(1, -48)));

        double Square(Vector3 position)
        {
            var x = origin.X + (double)position.X;
            var y = origin.Y + (double)position.Y;
            var z = origin.Z + (double)position.Z;
            return x * x + y * y + z * z;
        }
    }
}

/// <summary>
/// Modified Marching Cubes and Transvoxel extraction of an immutable brick neighborhood.
/// Coordinates are in lattice-cell units relative to the origin, independent of chart and render frame.
/// </summary>
public static class PlanetVolumeMesher
{
    public static readonly int TrianglePayloadBytes = Unsafe.SizeOf<VolumeTriangle>();
    private const int QuantizationBits = 16;
    private const int Quantization = 1 << QuantizationBits;
    private static readonly int[] FaceBits = [0, 1, 2, 5, 8, 7, 6, 3, 4];

    /// <summary>
    /// Builds a standalone eight-brick mesh. Use a shared VolumeMeshPlan for neighboring outputs.
    /// </summary>
    public static PlanetVolumeMesh? Build(ReadOnlySpan<VolumeMeshInput> inputs, ulong terrainRevision, long payloadLimit)
    {
        ArgumentOutOfRangeException.ThrowIfZero(terrainRevision);
        ArgumentOutOfRangeException.ThrowIfNegative(payloadLimit);
        using var plan = VolumeMeshPlan.Borrow(inputs, terrainRevision);
        return Build(plan, plan.Minimum, payloadLimit);
    }

    /// <summary>
    /// Independently extracts an aligned eight-brick neighborhood using the plan's common LODs
    /// and density halo. Plan identity must match for meshes admitted together.
    /// Counts triangles before allocation. Returns null if their payload exceeds the limit.
    /// </summary>
    public static PlanetVolumeMesh? Build(VolumeMeshPlan plan, LatticeBrick minimum, long payloadLimit)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentOutOfRangeException.ThrowIfNegative(payloadLimit);
        plan.Enter();
        try
        {
            var region = plan.RegionIndex(minimum);
            var hasValidatedCount = plan.TryGetValidatedTriangleCount(region, out var count);
            if (!hasValidatedCount)
            {
                count = Extract(plan, region, null, out var borrowedInverted);
                if (borrowedInverted)
                    throw new InvalidOperationException("Plan geometry no longer matches its sealed layout.");
            }
            if (checked((long)count * TrianglePayloadBytes) > payloadLimit)
                return null;

            var triangles = new VolumeTriangle[count];
            // The leased plan already validated empty regions against the same immutable inputs.
            if (!hasValidatedCount || count != 0)
            {
                var written = Extract(plan, region, triangles, out var inverted);
                if (written != count || inverted)
                    throw new InvalidOperationException("Input changed between mesh passes.");
            }

            byte mask = 0;
            for (var slot = 0; slot < 8; slot++)
            {
                var c = Corner(slot);
                var index = region + (int)c.X + (int)c.Y * plan.Width + (int)c.Z * plan.Width * plan.Height;
                if (plan.Stride(index) == 2)
                    mask |= (byte)(1 << slot);
            }
            return new PlanetVolumeMesh(plan.Descriptor, minimum.Vertex(0, 0, 0), plan.TerrainRevision,
                mask, plan.Identity, triangles);
        }
        finally
        {
            plan.Exit();
        }
    }

    /// <param name="known">A validated plan. Its counts are taken over for every unchanged region with the same mesh layout.</param>
    /// <param name="unchanged">Whether every sample that the region at this minimum reads equals the one behind <paramref name="known"/>.</param>
    internal static bool TryValidateTriangleCounts(VolumeMeshPlan plan, int[]? counts, int workers,
        VolumeMeshPlan? known = null, Func<LatticeBrick, bool>? unchanged = null)
    {
        var failed = false;
        VolumeWorkers.ForEach(plan.RegionCount, workers, index =>
        {
            if (Volatile.Read(ref failed))
                return;
            var region = plan.MeshRegion(index);
            var inverted = false;
            var minimum = plan.RegionMinimum(index);
            if (known is null || unchanged?.Invoke(minimum) != true || !plan.HasSameMeshLayout(known, minimum) ||
                !known.TryGetValidatedTriangleCount(region, out var count))
                count = Extract(plan, region, null, out inverted);
            if (inverted)
                Volatile.Write(ref failed, true);
            else if (counts is not null)
                counts[index] = count;
        });
        return !failed;
    }

    private static int Extract(VolumeMeshPlan plan, int region, VolumeTriangle[]? output, out bool inverted)
    {
        inverted = false;
        var count = 0;
        Span<long> density = stackalloc long[13];
        Span<long> endpoint = stackalloc long[7];
        // Emitted corners in half cells, so that displaced fine positions stay whole numbers.
        Span<Vector128<int>> positions = stackalloc Vector128<int>[13];
        Span<Vector3> samplePositions = stackalloc Vector3[13];
        Span<VolumeVertex> vertices = stackalloc VolumeVertex[12];
        var anchor = HalfCells(plan.BrickPosition(region));
        var usesGeology = PlanetGeologyField.UsesGeology(plan.Descriptor.GeneratorVersion);
        for (var slot = 0; slot < 8; slot++)
        {
            var corner = Corner(slot);
            var brickIndex = region + (int)corner.X + (int)corner.Y * plan.Width + (int)corner.Z * plan.Width * plan.Height;
            // Regular cases and transition cases use only samples inside this closed
            // brick. Neighbor-owned face samples were validated on publication. Halo
            // reads are only needed for normals/materials of triangles actually emitted.
            if (plan.HasUniformDensitySign(brickIndex))
                continue;

            var origin = plan.BrickPosition(brickIndex);
            var step = plan.Stride(brickIndex);
            // V1 is only this sharp at edits, which always refine to stride one. A coarse V1 crease promotes the layout.
            var allowCrease = usesGeology || step == 1;
            var proven = plan.ProvenBlocks(brickIndex);
            var nearCoarse = step == 1 && HasCoarseNeighbor(plan, brickIndex);
            for (var z = 0; z < 32; z += step)
            for (var y = 0; y < 32; y += step)
            {
                // Every corner of a cell lies in its 8-cell block's closed range. A proven
                // block therefore has only empty or full cells and emits nothing (#338).
                var blockRow = 4 * ((y >> 3) + 4 * (z >> 3));
                var rowProven = (int)(proven >> blockRow) & 0xF;
                if (rowProven == 0xF)
                    continue;
                plan.EnsureBlocks(brickIndex, (ulong)(~rowProven & 0xF) << blockRow);

                // Adjacent cells share a face. Carry its samples and sign bits along the row.
                var row = origin + new Vector3(0, y, z);
                var columns = ~rowProven & 0xF;
                var low = plan.ReadRegularCellRow(row, brickIndex, columns);
                var highY = plan.ReadRegularCellRow(row + new Vector3(0, step, 0), brickIndex, columns);
                var highZ = plan.ReadRegularCellRow(row + new Vector3(0, 0, step), brickIndex, columns);
                var highYZ = plan.ReadRegularCellRow(row + new Vector3(0, step, step), brickIndex, columns);
                var signs = new RowSigns(low, highY, highZ, highYZ);
                if ((columns & 8) != 0)
                {
                    // At X=32 the neighboring brick can own the canonical endpoint.
                    signs.AddEndpoint(ReadRegularEndFace(plan, row + new Vector3(32, 0, 0), brickIndex, step, endpoint));
                }

                // Most cells are empty or full. Visit only those that the surface crosses.
                for (var crossed = signs.CrossedCells(step, columns); crossed != 0; crossed &= crossed - 1)
                {
                    var x = BitOperations.TrailingZeroCount(crossed);
                    var column = x + step;
                    var code = ReadRegularFace(low, highY, highZ, highYZ, x, density);
                    if (column == 32)
                    {
                        for (var i = 0; i < 8; i += 2)
                            density[i + 1] = endpoint[i];
                        code |= RegularFaceMask(density[1..]) << 1;
                    }
                    else
                        code |= ReadRegularFace(low, highY, highZ, highYZ, column, density[1..]) << 1;

                    for (var i = 0; i < 8; i++)
                    {
                        var point = origin + new Vector3(x, y, z) + Corner(i) * step;
                        samplePositions[i] = point;
                        positions[i] = HalfCells(nearCoarse ? FinePosition(point, brickIndex, plan) : point);
                    }

                    count = Emit(TransvoxelTables.RegularCells[TransvoxelTables.RegularClass[code]],
                        TransvoxelTables.RegularVertices[code], density, positions, samplePositions,
                        false, vertices, plan, anchor, output, count, ref inverted, allowCrease);
                    if (inverted)
                        return count;
                }
            }

            if (!nearCoarse)
                continue;
            for (var axis = 0; axis < 3; axis++)
            for (var direction = -1; direction <= 1; direction += 2)
            {
                var neighbor = plan.Neighbor(brickIndex, axis, direction);
                if (neighbor < 0 || plan.Stride(neighbor) != 2)
                    continue;
                var normal = Axis(axis);
                var u = Axis((axis + 1) % 3);
                var v = Axis((axis + 2) % 3);
                var start = origin + normal * (direction > 0 ? 32 : 0);
                var faceBlock = direction > 0 ? PlanetBrickStore.BlocksPerAxis - 1 : 0;
                for (var y = 0; y < 32; y += 2)
                for (var x = 0; x < 32; x += 2)
                {
                    // All 13 samples lie on the face of one 8-cell block's closed range. A proven
                    // block gives them one sign, so the cell is case 0 or 511 and emits nothing.
                    if (proven != 0 && (proven & FaceBlock(axis, faceBlock, x >> 3, y >> 3)) != 0)
                        continue;
                    var point = start + u * x + v * y;
                    for (var i = 0; i < 9; i++)
                    {
                        samplePositions[i] = point + u * (i % 3) + v * (i / 3);
                        positions[i] = HalfCells(FinePosition(samplePositions[i], brickIndex, plan));
                        density[i] = plan.Read(samplePositions[i]);
                    }
                    for (var i = 0; i < 4; i++)
                    {
                        samplePositions[9 + i] = point + u * ((i & 1) * 2) + v * ((i >> 1) * 2);
                        positions[9 + i] = HalfCells(samplePositions[9 + i]);
                        density[9 + i] = plan.Read(samplePositions[9 + i]);
                    }
                    var code = 0;
                    for (var i = 0; i < FaceBits.Length; i++)
                        if (density[FaceBits[i]] < 0)
                            code |= 1 << i;
                    var cellClass = TransvoxelTables.TransitionClass[code];
                    count = Emit(TransvoxelTables.TransitionCells[cellClass & 127],
                        TransvoxelTables.TransitionVertices[code], density, positions, samplePositions,
                        ((cellClass & 128) != 0) == (direction > 0), vertices, plan, anchor, output, count, ref inverted, allowCrease: false, transition: true);
                    if (inverted)
                        return count;
                }
            }
        }
        return count;
    }

    // Bit positions and sample slots use the even (left) corners of a regular cube.
    // Slicing by one and shifting the mask gives the matching odd (right) corners.
    private static int ReadRegularEndFace(VolumeMeshPlan plan, Vector3 corner, int cellBrick, int step, Span<long> density)
    {
        density[0] = plan.ReadRegularCellEnd(corner, cellBrick);
        density[2] = plan.ReadRegularCellEnd(corner + new Vector3(0, step, 0), cellBrick);
        density[4] = plan.ReadRegularCellEnd(corner + new Vector3(0, 0, step), cellBrick);
        density[6] = plan.ReadRegularCellEnd(corner + new Vector3(0, step, step), cellBrick);
        return RegularFaceMask(density);
    }

    private static int ReadRegularFace(ReadOnlySpan<long> low, ReadOnlySpan<long> highY,
        ReadOnlySpan<long> highZ, ReadOnlySpan<long> highYZ, int column, Span<long> density)
    {
        density[0] = low[column];
        density[2] = highY[column];
        density[4] = highZ[column];
        density[6] = highYZ[column];
        return RegularFaceMask(density);
    }

    private static int RegularFaceMask(ReadOnlySpan<long> density) =>
        (density[0] < 0 ? 1 : 0) | (density[2] < 0 ? 4 : 0) |
        (density[4] < 0 ? 16 : 0) | (density[6] < 0 ? 64 : 0);

    private static int Emit(byte[] cell, byte[] edges, ReadOnlySpan<long> density,
        ReadOnlySpan<Vector128<int>> positions, ReadOnlySpan<Vector3> samples, bool reverse,
        Span<VolumeVertex> vertices, VolumeMeshPlan plan, Vector128<int> anchor,
        VolumeTriangle[]? output, int count, ref bool inverted, bool allowCrease, bool transition = false)
    {
        // A count without the check for inverted triangles depends on positions alone.
        var needsNormals = output is not null || !allowCrease;
        // The edges of a cell share corners. Bits mark the gradients that are known.
        Span<Vector3> gradients = stackalloc Vector3[13];
        var known = 0;
        for (var i = 0; i < (cell[0] >> 4); i++)
        {
            var a = edges[i] >> 4;
            var b = edges[i] & 15;
            if (density[a] >= 0)
                (a, b) = (b, a);
            // Keep exact-zero vertices off cell corners with a fixed 1/65536-cell symbolic offset.
            var weight = EdgeWeight(density[a], density[b]);
            // Canonical Q17 arithmetic precedes the neighborhood-relative float conversion. A plan has at
            // most 8 bricks on each axis, so every value fits 32 bits.
            var ticks = ((positions[a] - anchor) << QuantizationBits) + (positions[b] - positions[a]) * weight;
            var position = (Vector128.ConvertToSingle(ticks) * (1f / (2 * Quantization))).AsVector3();
            if (!needsNormals)
            {
                vertices[i] = new VolumeVertex(position, default, 0);
                continue;
            }
            var normal = Vector3.Lerp(Gradient(a, samples, gradients), Gradient(b, samples, gradients),
                weight / (float)Quantization);
            if (normal.LengthSquared() > 0)
                normal /= (float)Math.Sqrt((double)normal.X * normal.X + (double)normal.Y * normal.Y + (double)normal.Z * normal.Z);
            ushort material = 0;
            if (output is not null)
                material = plan.Material(samples[a]);
            vertices[i] = new VolumeVertex(position, normal, material);
        }

        for (var i = 1; i <= (cell[0] & 15) * 3; i += 3)
        {
            var a = vertices[cell[i]];
            var b = vertices[cell[i + (reverse ? 2 : 1)]];
            var c = vertices[cell[i + (reverse ? 1 : 2)]];
            var face = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
            if (face == Vector3.Zero)
                continue;
            if (needsNormals && Vector3.Dot(face, a.Normal + b.Normal + c.Normal) <= 0)
            {
                if (!allowCrease)
                    inverted = true;
                else if (output is not null)
                {
                    // The regular table supplies solid-to-air winding. At a sharp
                    // geology union or edit, the wider smoothing stencil can cross another wall.
                    // Keep the topology and use the oriented face normal at that crease.
                    var normal = Vector3.Normalize(face);
                    a = a with { Normal = normal };
                    b = b with { Normal = normal };
                    c = c with { Normal = normal };
                }
            }
            if (output is not null)
                output[count] = new VolumeTriangle(a, b, c) { IsTransition = transition };
            count++;
        }
        return count;

        Vector3 Gradient(int corner, ReadOnlySpan<Vector3> samples, Span<Vector3> gradients)
        {
            if ((known & (1 << corner)) == 0)
            {
                gradients[corner] = plan.Gradient(samples[corner]);
                known |= 1 << corner;
            }
            return gradients[corner];
        }
    }

    /// <summary>Place of the surface between a solid and an air sample, in 1/65536 of the edge and never at its ends.</summary>
    internal static int EdgeWeight(long solid, long air)
    {
        // Both products fit 64 bits for every density of a generated planet. An edge that is no crossing takes the exact path.
        const long narrow = 1L << 46;
        if (solid is < 0 and > -narrow && air is >= 0 and < narrow)
        {
            var width = air - solid;
            return (int)Math.Clamp((-solid * Quantization + width / 2) / width, 1, Quantization - 1);
        }

        var numerator = -(Int128)solid;
        var denominator = (Int128)air - solid;
        if (denominator <= 0)
            throw new InvalidOperationException("Table edge does not cross the isosurface.");
        return (int)Int128.Clamp((numerator * Quantization + denominator / 2) / denominator, 1, Quantization - 1);
    }

    private static Vector128<int> HalfCells(Vector3 position) => Vector128.ConvertToInt32((position * 2).AsVector128());

    private static bool HasCoarseNeighbor(VolumeMeshPlan plan, int brickIndex)
    {
        for (var axis = 0; axis < 3; axis++)
        for (var direction = -1; direction <= 1; direction += 2)
            if (plan.Neighbor(brickIndex, axis, direction) is >= 0 and var neighbor && plan.Stride(neighbor) == 2)
                return true;
        return false;
    }

    /// <summary>Signs of the four sample rows at the edges of one row of cells, one bit for each column.</summary>
    private ref struct RowSigns
    {
        private ulong _any;
        private ulong _all;

        public RowSigns(ReadOnlySpan<long> low, ReadOnlySpan<long> highY, ReadOnlySpan<long> highZ, ReadOnlySpan<long> highYZ)
        {
            for (var x = 0; x < 32; x += 4)
            {
                var (a, b, c, d) = (Load(low, x), Load(highY, x), Load(highZ, x), Load(highYZ, x));
                _any |= (ulong)(a | b | c | d).ExtractMostSignificantBits() << x;
                _all |= (ulong)(a & b & c & d).ExtractMostSignificantBits() << x;
            }

            static Vector256<long> Load(ReadOnlySpan<long> row, int x) => Vector256.Create(row.Slice(x, 4));
        }

        public void AddEndpoint(int face)
        {
            _any |= face != 0 ? 1UL << 32 : 0;
            _all |= face == 0b0101_0101 ? 1UL << 32 : 0;
        }

        /// <summary>First columns of the cells whose eight corners have both signs, only in the given 8-cell blocks.</summary>
        public readonly uint CrossedCells(int step, int blocks)
        {
            // One byte for each block. A block that is not sampled holds no canonical values.
            var columns = ((uint)blocks & 1) * 0xFF | ((uint)blocks & 2) * 0x7F80 | ((uint)blocks & 4) * 0x3FC000 | ((uint)blocks & 8) * 0x1FE00000;
            if (step == 2)
                columns &= 0x5555_5555;
            return (uint)((_any | _any >> step) & ~(_all & _all >> step)) & columns;
        }
    }

    private static Vector3 FinePosition(Vector3 position, int brickIndex, VolumeMeshPlan plan)
    {
        var result = position;
        var origin = plan.BrickPosition(brickIndex);
        for (var axis = 0; axis < 3; axis++)
        for (var direction = -1; direction <= 1; direction += 2)
        {
            var boundary = origin[axis] + (direction > 0 ? 32 : 0);
            if (position[axis] != boundary)
                continue;
            var neighbor = plan.Neighbor(brickIndex, axis, direction);
            if (neighbor >= 0 && plan.Stride(neighbor) == 2)
                result -= Axis(axis) * (0.5f * direction);
        }
        return result;
    }
    // The block at normal coordinate n and face coordinates (a, b) along the u and v axes.
    private static ulong FaceBlock(int axis, int n, int a, int b) => 1UL << axis switch
    {
        0 => PlanetBrickStore.BlockBit(n, a, b),
        1 => PlanetBrickStore.BlockBit(b, n, a),
        _ => PlanetBrickStore.BlockBit(a, b, n)
    };

    private static Vector3 Corner(int i) => new(i & 1, (i >> 1) & 1, (i >> 2) & 1);
    private static Vector3 Axis(int axis) => axis switch
    {
        0 => Vector3.UnitX,
        1 => Vector3.UnitY,
        _ => Vector3.UnitZ
    };
}
