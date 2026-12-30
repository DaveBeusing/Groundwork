using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Voxels;

/// <summary>Version 2 planet terrain with bounded local cavities and deterministic rock and ore.</summary>
public sealed class PlanetGeologyField : IPlanetBrickSource
{
    public const uint GeneratorVersion = 2;
    private const int CellEdge = 64;
    private const int HalfEdge = CellEdge / 2;
    private const int Unit = PlanetDensityField.UnitsPerCell;
    private const int Fade = 4 * Unit;
    private const int ChamberRadius = 9;
    private const int PassageRadius = 5;
    private const long PassageReachSquared = (PassageRadius + Fade / Unit) * (PassageRadius + Fade / Unit);
    private const ulong StrataStream = 0x5354524154410002UL;
    private const ulong OreStream = 0x4F52450000000002UL;
    private const ulong SeamStream = 0x5345414D00000004UL;
    private const ulong PortalStream = 0x504F5254414C0002UL;
    private const ulong ShaftStream = 0x5348414654000002UL;
    private static readonly LatticeCoordinate Hub = new(HalfEdge, HalfEdge, HalfEdge);
    private readonly PlanetDensityField _landform;
    private readonly PlanetGeologyRecipe _recipe;
    private readonly PlanetSeamRecipe? _seam;
    private readonly long _portalDepthMargin;
    private readonly PlanetConnectedRelief? _relief;
    private readonly long _minimumConnectedElevation;

    public const uint ConnectedGeneratorVersion = 3;
    /// <summary>V3 terrain with a second deposit material. Its density is identical to V3.</summary>
    public const uint SeamGeneratorVersion = 4;

    public PlanetGeologyField(PlanetDescriptor descriptor, PlanetGeologyRecipe recipe)
        : this(descriptor, recipe, null, null) { }

    internal static PlanetGeologyField CreateConnected(PlanetDescriptor descriptor, PlanetConnectedRecipe recipe) =>
        new(descriptor, recipe.Geology, recipe, null);

    internal static PlanetGeologyField CreateSeamed(PlanetDescriptor descriptor, PlanetSeamRecipe recipe) =>
        new(descriptor, recipe.Connected.Geology, recipe.Connected, recipe);

    private PlanetGeologyField(PlanetDescriptor descriptor, PlanetGeologyRecipe recipe, PlanetConnectedRecipe? connected,
        PlanetSeamRecipe? seam)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(recipe);
        var version = seam is not null ? SeamGeneratorVersion :
            connected is not null ? ConnectedGeneratorVersion : GeneratorVersion;
        if (descriptor.GeneratorVersion != version ||
            descriptor.TerrainSchemaVersion != PlanetDensityField.TerrainSchemaVersion ||
            descriptor.ParameterSha256 != (seam?.ParameterSha256 ?? connected?.ParameterSha256 ?? recipe.ParameterSha256))
            throw new ArgumentException("The descriptor does not match the selected geology recipe.", nameof(descriptor));

        Descriptor = descriptor;
        _recipe = recipe;
        _seam = seam;
        _relief = connected is null ? null : new(descriptor.Seed, connected);
        _minimumConnectedElevation = connected is null ? 0 :
            -(long)Math.Max(connected.MainValleyAmplitude, connected.TributaryAmplitude) - connected.CutAmplitude;
        _portalDepthMargin = PortalDepthMargin(recipe.Landform) + (connected?.MaximumReliefVariation ?? 0);
        _landform = new PlanetDensityField(new PlanetDescriptor(descriptor.WorldId, descriptor.PlanetId,
            descriptor.Seed, PlanetDensityField.GeneratorVersion, descriptor.TerrainSchemaVersion,
            descriptor.MaterialCatalogVersion, recipe.Landform.ParameterSha256, descriptor.RadiusMeters,
            descriptor.CellSizeMeters), recipe.Landform);
    }

    internal static bool UsesGeology(uint generatorVersion) =>
        generatorVersion is GeneratorVersion or ConnectedGeneratorVersion or SeamGeneratorVersion;

    public PlanetDescriptor Descriptor { get; }
    // Carve returns the natural negative density unchanged at/under MaximumCaveDepth.
    // V3 valley/cut minima must be included before applying that depth bound.
    internal double SolidCoreRadiusCells => _landform.SolidCoreRadiusCells +
        _minimumConnectedElevation / (double)Unit - _recipe.MaximumCaveDepth;

    internal ushort OreMaterial => _recipe.Ore;
    /// <summary>The V4 seam material, or zero for V2 and V3.</summary>
    internal ushort SeamMaterial => _seam?.Material ?? 0;
    internal ushort OreHostMaterial => _recipe.MiddleRock;

    /// <summary>Whether a natural material is finite and leaves the host rock behind when it is mined.</summary>
    internal bool IsDeposit(ushort material) => material == _recipe.Ore || _seam is not null && material == _seam.Material;

    /// <summary>Returns the uncarved relief shared by density, geology depth and orbital rendering.</summary>
    public PlanetLandform SampleLandform(LatticeCoordinate vertex)
    {
        var baseline = _landform.SampleLandform(vertex);
        var relief = SampleConnectedRelief(vertex);
        return new(baseline.ContinentMask, baseline.BaseElevation, baseline.Mountain + relief.Ridge,
            baseline.Valley + relief.Valley, baseline.Detail - relief.Cut);
    }

    /// <summary>Returns the V3 relief contributions, or zero for V2.</summary>
    public PlanetConnectedSample SampleConnectedRelief(LatticeCoordinate vertex)
    {
        PlanetDensityField.ValidateCoordinate(vertex);
        return _relief?.Sample(vertex) ?? default;
    }

    public long SampleUncarvedDensity(LatticeCoordinate vertex) =>
        _landform.SampleDensity(vertex, _relief is null ? 0 : SampleConnectedRelief(vertex).Elevation);

    public long SampleDensity(LatticeCoordinate vertex) => Carve(vertex, SampleUncarvedDensity(vertex));

    public ushort SampleMaterial(LatticeCoordinate cell) => Material(cell, SampleUncarvedDensity(cell));

    // The density and material lattice overlap at each cell's lower vertex. Keep the
    // natural density for ore classification even when the caller overlays an edit.
    // The relief row holds SampleReliefRow of the same X and Z, or is empty for V2. The caller
    // passes the same cleared CaveCell span, of length CaveCell.PerBrick, for every row of a brick.
    internal void SampleDensityRow(LatticeCoordinate origin, ReadOnlySpan<long> relief, Span<CaveCell> caves,
        Span<long> uncarved, Span<long> density)
    {
        _landform.SampleDensityRow(origin, uncarved);
        var (cellY, localY) = PlanetDensityField.Grid(origin.Y, CellEdge);
        var (cellZ, localZ) = PlanetDensityField.Grid(origin.Z, CellEdge);
        // At most one cell boundary crosses a row, so its cell and nearby portals rarely change.
        ref var cell = ref Unsafe.NullRef<CaveCell>();
        var portals = 0;
        for (var x = 0; x < density.Length; x++)
        {
            if (_relief is not null)
                uncarved[x] = checked(uncarved[x] - relief[x]);
            var baseline = uncarved[x];
            if (!InCaveDepth(baseline))
            {
                density[x] = baseline;
                continue;
            }
            var (cellX, localX) = PlanetDensityField.Grid(origin.X + x, CellEdge);
            if (Unsafe.IsNullRef(ref cell) || cell.Key.X != cellX)
            {
                cell = ref caves[(int)(cellX & 1 | (cellY & 1) << 1 | (cellZ & 1) << 2)];
                var key = new LatticeCoordinate(cellX, cellY, cellZ);
                if (!cell.Prepared || cell.Key != key)
                    Prepare(ref cell, key);
                portals = PortalsNearRow(ref cell, localY, localZ);
            }
            density[x] = Carve(new(localX, localY, localZ), ref cell, portals, baseline);
        }
    }

    internal bool HasConnectedRelief => _relief is not null;

    /// <summary>Samples the V3 relief elevation of one X row. It does not depend on Y.</summary>
    internal void SampleReliefRow(LatticeCoordinate origin, Span<long> elevation)
    {
        PlanetDensityField.ValidateCoordinate(origin);
        PlanetDensityField.ValidateCoordinate(origin with { X = origin.X + elevation.Length - 1 });
        _relief!.SampleRow(origin, elevation);
    }

    internal void SampleMaterialRow(LatticeCoordinate origin, ReadOnlySpan<long> uncarved,
        ReadOnlySpan<long> naturalDensity, Span<ushort> materials)
    {
        const int blockSize = 32;
        Span<int> ore = stackalloc int[blockSize];
        Span<int> seam = stackalloc int[_seam is null ? 0 : blockSize];
        for (var start = 0; start < materials.Length; start += blockSize)
        {
            var count = Math.Min(blockSize, materials.Length - start);
            // Most rows of a surface or deep brick need no deposit noise. Fill it from the first cell that does.
            var filled = count;
            for (var i = 0; i < count; i++)
            {
                var x = start + i;
                var cell = origin with { X = origin.X + x };
                var material = Stratum(cell, uncarved[x]);
                if (material == _recipe.MiddleRock && naturalDensity[x] < 0)
                {
                    if (filled == count)
                    {
                        filled = i;
                        _landform.FillNoiseRow(cell, _recipe.OreNoiseCells, OreStream, ore[i..count]);
                        if (_seam is not null)
                            _landform.FillNoiseRow(cell, _seam.NoiseCells, SeamStream, seam[i..count]);
                    }
                    if (IsSeamDepth(uncarved[x]) && seam[i] >= _seam!.Threshold)
                        material = _seam.Material;
                    else if (ore[i] >= _recipe.OreThreshold)
                        material = _recipe.Ore;
                }
                materials[x] = material;
            }
        }
    }

    /// <summary>
    /// Conservatively bounds every carved V2/V3 density sample in an inclusive lattice box. The
    /// uncarved bound is the V1 local corner bound widened by the V3 relief range over the box's X and Z
    /// (<see cref="PlanetConnectedRelief.Bound"/>). Carving never lowers
    /// density: every blend adds a nonnegative rounded fraction and every union takes a maximum.
    /// It changes a vertex only inside the cave depth window and near a feature of the vertex's own
    /// 64-cell geology cell. The result is at most max(uncarved, cavity), where the cavity value is the
    /// feature's radius minus the distance. It is negative beyond the radius, so rock stays rock in the
    /// blend zone, and at most ChamberRadius elsewhere. Features are tested against the box with exact integer box
    /// distances; hash admission is exact and the portal depth admission is ignored (conservative).
    /// </summary>
    internal PlanetDensityInterval GetLocalDensityInterval(LatticeCoordinate minimum, LatticeCoordinate maximum)
    {
        var natural = _landform.GetLocalDensityInterval(minimum, maximum);
        var (lowestRelief, highestRelief) = _relief?.Bound(minimum, maximum) ?? (0, 0);
        var low = checked(natural.Minimum - highestRelief);
        var high = checked(natural.Maximum - lowestRelief);
        // Carve returns the baseline when it is at or below -MaximumCaveDepth or at or above Fade.
        if (high <= -(long)_recipe.MaximumCaveDepth * Unit || low >= Fade)
            return new(low, high);
        return MayOpen(minimum, maximum, OpensAt(low, ChamberRadius), OpensAt(low, PassageRadius))
            ? new(low, Math.Max(high, (long)ChamberRadius * Unit))
            // Farther than its radius, a feature blends the baseline toward a negative cavity value only.
            : new(low, Math.Max(high, -1));
    }

    // Whether a chamber or portal can empty a sample at this baseline or above it. Below the minimum cave
    // depth the blend weight grows over Fade, and with it the density at the centre of a feature. The first
    // depths therefore stay rock. One unit covers the rounding of the blend.
    private bool OpensAt(long baseline, int radius)
    {
        var interior = -baseline - (long)_recipe.MinimumCaveDepth * Unit;
        return interior > 0 && BlendDistance(baseline, 0, radius, interior) >= -1;
    }

    // Upper bound of geology cells inspected for one box before the bound gives up.
    internal const int MaximumLocalCaveCells = 64;

    private bool MayOpen(LatticeCoordinate minimum, LatticeCoordinate maximum, bool chambers, bool portals)
    {
        var x0 = PlanetDensityField.Grid(minimum.X, CellEdge).Index;
        var y0 = PlanetDensityField.Grid(minimum.Y, CellEdge).Index;
        var z0 = PlanetDensityField.Grid(minimum.Z, CellEdge).Index;
        var x1 = PlanetDensityField.Grid(maximum.X, CellEdge).Index;
        var y1 = PlanetDensityField.Grid(maximum.Y, CellEdge).Index;
        var z1 = PlanetDensityField.Grid(maximum.Z, CellEdge).Index;
        if ((Int128)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > MaximumLocalCaveCells)
            return true;
        for (var z = z0; z <= z1; z++)
        for (var y = y0; y <= y1; y++)
        for (var x = x0; x <= x1; x++)
        {
            var key = new LatticeCoordinate(x, y, z);
            // The box part inside this cell, in the local coordinates Carve uses.
            var low = new LatticeCoordinate(Math.Max(minimum.X - x * CellEdge, 0),
                Math.Max(minimum.Y - y * CellEdge, 0), Math.Max(minimum.Z - z * CellEdge, 0));
            var high = new LatticeCoordinate(Math.Min(maximum.X - x * CellEdge, CellEdge - 1),
                Math.Min(maximum.Y - y * CellEdge, CellEdge - 1), Math.Min(maximum.Z - z * CellEdge, CellEdge - 1));
            if (CellMayOpen(key, low, high, chambers, portals))
                return true;
        }
        return false;
    }

    private bool CellMayOpen(LatticeCoordinate key, LatticeCoordinate low, LatticeCoordinate high, bool chambers, bool portals)
    {
        const long passage = PassageRadius * PassageRadius;
        if (chambers && BoxDistanceSquared(low, high, Hub, Hub) <= ChamberRadius * ChamberRadius)
            return true;
        if (portals)
        {
            for (var axis = 0; _recipe.PortalChance > 0 && axis < 3; axis++)
            {
                for (var side = 0; side < 2; side++)
                {
                    var positive = side == 1;
                    var hash = PortalHash(key, axis, positive);
                    if ((hash >> 48) >= (ulong)_recipe.PortalChance)
                        continue;
                    var (face, approach, turn, spine) = PortalPath(axis, positive, hash);
                    if (BoxDistanceSquared(low, high, face, approach) <= passage ||
                        BoxDistanceSquared(low, high, approach, turn) <= passage ||
                        BoxDistanceSquared(low, high, turn, spine) <= passage ||
                        BoxDistanceSquared(low, high, spine, Hub) <= passage)
                        return true;
                }
            }
        }

        if (HasShaft(key))
        {
            // The boxes around quarters of the ramp are no farther than the ramp. Its steps of
            // 16 and 20 cells divide evenly, so the quarter points are exact lattice points.
            var end = ShaftEnd(key);
            var step = new LatticeCoordinate((end.X - Hub.X) / 4, (end.Y - Hub.Y) / 4, (end.Z - Hub.Z) / 4);
            var from = Hub;
            for (var quarter = 0; quarter < 4; quarter++)
            {
                var to = new LatticeCoordinate(from.X + step.X, from.Y + step.Y, from.Z + step.Z);
                if (BoxDistanceSquared(low, high, from, to) <= passage)
                    return true;
                from = to;
            }
        }
        return false;
    }

    // Squared distance between the lattice box [low, high] and the axis-aligned box spanned by a and b.
    private static long BoxDistanceSquared(LatticeCoordinate low, LatticeCoordinate high,
        LatticeCoordinate a, LatticeCoordinate b)
    {
        static long Gap(long low, long high, long a, long b) =>
            Math.Max(0, Math.Max(Math.Min(a, b) - high, low - Math.Max(a, b)));
        var x = Gap(low.X, high.X, a.X, b.X);
        var y = Gap(low.Y, high.Y, a.Y, b.Y);
        var z = Gap(low.Z, high.Z, a.Z, b.Z);
        return x * x + y * y + z * z;
    }

    private ushort Material(LatticeCoordinate cell, long baseline)
    {
        var material = Stratum(cell, baseline);
        if (material != _recipe.MiddleRock)
            return material;
        // A seam replaces ore and host rock alike. Its depth ignores the strata noise.
        if (IsSeamDepth(baseline) && _landform.Noise(cell, _seam!.NoiseCells, SeamStream) >= _seam.Threshold)
            material = _seam.Material;
        else if (_landform.Noise(cell, _recipe.OreNoiseCells, OreStream) >= _recipe.OreThreshold)
            material = _recipe.Ore;
        // The noise is cheaper than the carved density of a single cell.
        return material != _recipe.MiddleRock && Carve(cell, baseline) < 0 ? material : _recipe.MiddleRock;
    }

    private bool IsSeamDepth(long baseline) => _seam is not null && -baseline >= (long)_seam.MinimumDepthCells * Unit;

    // The rock band of a cell, without deposits.
    private ushort Stratum(LatticeCoordinate cell, long baseline)
    {
        // The strata noise moves a band by at most StrataReliefCells. Sample it only where that can matter.
        var depth = -baseline;
        var maximumShift = (long)_recipe.StrataReliefCells * Unit;
        var shallowEnd = (long)_recipe.ShallowBandCells * Unit;
        var deepStart = (long)_recipe.DeepBandCells * Unit;
        if (depth + maximumShift >= shallowEnd && depth - maximumShift < shallowEnd ||
            depth + maximumShift >= deepStart && depth - maximumShift < deepStart)
            depth += PlanetDensityField.RoundDivide((long)_landform.Noise(cell, _recipe.StrataNoiseCells, StrataStream) *
                _recipe.StrataReliefCells * Unit, 32768);
        if (depth < shallowEnd)
            return _recipe.ShallowRock;
        return depth >= deepStart ? _recipe.DeepRock : _recipe.MiddleRock;
    }

    /// <summary>
    /// Cave features of one 64-cell geology cell, reused by the rows of one brick. They depend only on the
    /// seed, the recipe and the cell. The portal depth is still tested only once a sample is near the portal.
    /// </summary>
    internal struct CaveCell
    {
        // A brick's closed vertex range meets at most two geology cells per axis.
        internal const int PerBrick = 8;
        internal const int PortalCount = 6;
        internal bool Prepared, HasShaft;
        internal LatticeCoordinate Key, ShaftEnd;
        internal PortalPaths Portals;
    }

    [InlineArray(CaveCell.PortalCount)]
    internal struct PortalPaths
    {
        private Portal _first;
    }

    internal enum PortalState : byte { Absent, Untested, Open, Closed }

    internal struct Portal
    {
        internal PortalState State;
        internal LatticeCoordinate Face, Approach, Turn, Spine;
        internal long MinimumY, MaximumY, MinimumZ, MaximumZ;
    }

    private void Prepare(ref CaveCell cell, LatticeCoordinate key)
    {
        cell.Key = key;
        cell.Prepared = true;
        cell.HasShaft = HasShaft(key);
        cell.ShaftEnd = cell.HasShaft ? ShaftEnd(key) : default;
        for (var index = 0; index < CaveCell.PortalCount; index++)
        {
            ref var portal = ref cell.Portals[index];
            portal.State = PortalState.Absent;
            int axis = index >> 1;
            var positive = (index & 1) != 0;
            var hash = PortalHash(key, axis, positive);
            if ((hash >> 48) >= (ulong)_recipe.PortalChance)
                continue;
            portal.State = PortalState.Untested;
            (portal.Face, portal.Approach, portal.Turn, portal.Spine) = PortalPath(axis, positive, hash);
            // The path box, in the row's Y and Z. The path ends at the hub.
            portal.MinimumY = Math.Min(Hub.Y, Math.Min(portal.Face.Y, portal.Turn.Y));
            portal.MaximumY = Math.Max(Hub.Y, Math.Max(portal.Face.Y, portal.Turn.Y));
            portal.MinimumZ = Math.Min(Hub.Z, Math.Min(portal.Face.Z, portal.Turn.Z));
            portal.MaximumZ = Math.Max(Hub.Z, Math.Max(portal.Face.Z, portal.Turn.Z));
        }
    }

    // The portals whose path box is close enough to an X row to reach any of its samples.
    private static int PortalsNearRow(ref CaveCell cell, long localY, long localZ)
    {
        var portals = 0;
        for (var index = 0; index < CaveCell.PortalCount; index++)
        {
            ref var portal = ref cell.Portals[index];
            if (portal.State == PortalState.Absent)
                continue;
            var y = localY - Math.Clamp(localY, portal.MinimumY, portal.MaximumY);
            var z = localZ - Math.Clamp(localZ, portal.MinimumZ, portal.MaximumZ);
            if (y * y + z * z < PassageReachSquared)
                portals |= 1 << index;
        }
        return portals;
    }

    // The row form of Carve(vertex, baseline), for a baseline inside the cave depth window.
    private long Carve(LatticeCoordinate local, ref CaveCell cell, int portals, long baseline)
    {
        var depth = -baseline;
        var remainingDepth = (long)_recipe.MaximumCaveDepth * Unit - depth;
        var interior = Math.Min(remainingDepth, depth - (long)_recipe.MinimumCaveDepth * Unit);
        var density = baseline;
        if (interior > 0)
        {
            density = Blend(baseline, DistanceSquared(local, Hub, Hub), ChamberRadius, interior);
            for (; portals != 0; portals &= portals - 1)
            {
                ref var portal = ref cell.Portals[BitOperations.TrailingZeroCount(portals)];
                if (portal.State == PortalState.Closed)
                    continue;
                var distance = PathDistanceSquared(local, portal.Face, portal.Approach, portal.Turn, portal.Spine);
                if (distance >= PassageReachSquared)
                    continue;
                if (portal.State == PortalState.Untested)
                    portal.State = AdmitsPortal(cell.Key, portal.Face) ? PortalState.Open : PortalState.Closed;
                if (portal.State == PortalState.Open)
                    density = Math.Max(density, Blend(baseline, distance, PassageRadius, interior));
            }
        }

        // The box around the ramp is never farther away than the ramp itself.
        return cell.HasShaft && DistanceSquared(local, Hub, cell.ShaftEnd) < PassageReachSquared
            ? Math.Max(density, BlendDistance(baseline, RampDistance(local, cell.ShaftEnd), PassageRadius,
                Math.Min(remainingDepth, depth + Fade)))
            : density;
    }

    // Carving changes nothing at or below the maximum cave depth, or at least Fade above the surface.
    private bool InCaveDepth(long baseline) =>
        baseline > -(long)_recipe.MaximumCaveDepth * Unit && baseline < Fade;

    private long Carve(LatticeCoordinate vertex, long baseline)
    {
        var depth = -baseline;
        var remainingDepth = (long)_recipe.MaximumCaveDepth * Unit - depth;
        if (!InCaveDepth(baseline))
            return baseline;

        var (x, localX) = PlanetDensityField.Grid(vertex.X, CellEdge);
        var (y, localY) = PlanetDensityField.Grid(vertex.Y, CellEdge);
        var (z, localZ) = PlanetDensityField.Grid(vertex.Z, CellEdge);
        var key = new LatticeCoordinate(x, y, z);
        var local = new LatticeCoordinate(localX, localY, localZ);

        var interior = Math.Min(remainingDepth, depth - (long)_recipe.MinimumCaveDepth * Unit);
        var density = baseline;
        if (interior > 0)
        {
            density = Blend(baseline, DistanceSquared(local, Hub, Hub), ChamberRadius, interior);
            for (var axis = 0; _recipe.PortalChance > 0 && axis < 3; axis++)
            {
                density = Math.Max(density, PortalDensity(key, local, axis, positive: false, baseline, interior));
                density = Math.Max(density, PortalDensity(key, local, axis, positive: true, baseline, interior));
            }
        }

        if (HasShaft(key))
        {
            density = Math.Max(density, BlendDistance(baseline, RampDistance(local, ShaftEnd(key)),
                PassageRadius, Math.Min(remainingDepth, depth + Fade)));
        }
        return density;
    }

    private long PortalDensity(LatticeCoordinate key, LatticeCoordinate local, int axis, bool positive,
        long baseline, long depthWeight)
    {
        var hash = PortalHash(key, axis, positive);
        if ((hash >> 48) >= (ulong)_recipe.PortalChance)
            return baseline;

        var (face, approach, turn, spine) = PortalPath(axis, positive, hash);
        var distance = PathDistanceSquared(local, face, approach, turn, spine);
        return distance < PassageReachSquared && AdmitsPortal(key, face)
            ? Blend(baseline, distance, PassageRadius, depthWeight)
            : baseline;
    }

    private bool HasShaft(LatticeCoordinate key) =>
        _recipe.ShaftChance > 0 && (Hash(key, ShaftStream) >> 48) < (ulong)_recipe.ShaftChance;

    // Two neighboring cells share one owner and therefore one hash for the portal between them.
    private ulong PortalHash(LatticeCoordinate key, int axis, bool positive) =>
        Hash(positive ? key : WithAxis(key, axis, Axis(key, axis) - 1), PortalStream + (ulong)axis);

    private static long PathDistanceSquared(LatticeCoordinate local, LatticeCoordinate face,
        LatticeCoordinate approach, LatticeCoordinate turn, LatticeCoordinate spine)
    {
        var distance = Math.Min(DistanceSquared(local, face, approach), DistanceSquared(local, approach, turn));
        distance = Math.Min(distance, DistanceSquared(local, turn, spine));
        return Math.Min(distance, DistanceSquared(local, spine, Hub));
    }

    // Both halves make the same admission decision before carving their paths.
    private bool AdmitsPortal(LatticeCoordinate key, LatticeCoordinate face)
    {
        var centre = new LatticeCoordinate(key.X * CellEdge + face.X, key.Y * CellEdge + face.Y,
            key.Z * CellEdge + face.Z);
        var depth = -SampleUncarvedDensity(centre);
        return depth >= (long)_recipe.MinimumCaveDepth * Unit + _portalDepthMargin &&
            depth <= (long)_recipe.MaximumCaveDepth * Unit - _portalDepthMargin;
    }

    // Both sides use the same two lateral offsets and a normal stub. All bends and
    // their support lie strictly inside the cell, so the stubs alone reach the face.
    private static (LatticeCoordinate Face, LatticeCoordinate Approach, LatticeCoordinate Turn, LatticeCoordinate Spine)
        PortalPath(int axis, bool positive, ulong hash)
    {
        var first = (axis + 1) % 3;
        var second = (axis + 2) % 3;
        var face = WithAxis(Hub, axis, positive ? CellEdge : 0);
        face = WithAxis(face, first, HalfEdge + (long)(hash % 17) - 8);
        face = WithAxis(face, second, HalfEdge + (long)((hash >> 16) % 17) - 8);
        var approach = WithAxis(face, axis, positive ? 48 : 16);
        var turn = WithAxis(approach, second, HalfEdge);
        return (face, approach, turn, WithAxis(turn, first, HalfEdge));
    }

    private static LatticeCoordinate ShaftEnd(LatticeCoordinate key)
    {
        var axis = RadialAxis(key);
        var lateral = (axis + 1) % 3;
        var end = WithAxis(Hub, axis, Axis(key, axis) < 0 ? 16 : 48);
        return WithAxis(end, lateral, HalfEdge + (Axis(key, lateral) < 0 ? -20 : 20));
    }

    private static long PortalDepthMargin(PlanetLandformRecipe recipe)
    {
        // Bound the base field throughout a four-cell box around the common face point.
        // Its radial displacement is below seven cells. Trilinear noise changes by at
        // most its corner range times Manhattan displacement / scale, plus rounding.
        return Fade + 7 * Unit + 1 +
            ScaledChange((long)recipe.HighElevation - recipe.LowElevation, recipe.ContinentScaleCells, 65535) +
            ScaledChange(recipe.Mountains.Amplitude, recipe.Mountains.ScaleCells, 32768) +
            ScaledChange(recipe.Valleys.Amplitude, recipe.Valleys.ScaleCells, 32768) +
            ScaledChange(recipe.Detail.Amplitude, recipe.Detail.ScaleCells, 32768);

        static long ScaledChange(long amplitude, int scale, int divisor)
        {
            var noiseChange = Math.Min(65535, (65535L * 12 + scale - 1) / scale + 3);
            return amplitude == 0 ? 0 : (amplitude * noiseChange + divisor - 1) / divisor + 1;
        }
    }

    private static long Blend(long baseline, long squared, int radius, long depthWeight)
    {
        var outerRadius = radius + Fade / Unit;
        if (squared >= outerRadius * outerRadius)
            return baseline;

        var distance = PlanetDensityField.NearestSquareRoot((UInt128)squared << 16);
        return BlendDistance(baseline, distance, radius, depthWeight);
    }

    private static long BlendDistance(long baseline, long distance, int radius, long depthWeight)
    {
        var outer = radius * Unit + Fade;
        if (distance >= outer)
            return baseline;

        var cavity = radius * Unit - distance;
        var weight = Math.Min(Fade, Math.Min(depthWeight, outer - distance));
        return baseline + PlanetDensityField.RoundDivide(Math.Max(0, cavity - baseline) * weight, Fade);
    }

    private static long RampDistance(LatticeCoordinate local, LatticeCoordinate end)
    {
        var x = local.X - Hub.X;
        var y = local.Y - Hub.Y;
        var z = local.Z - Hub.Z;
        var dx = end.X - Hub.X;
        var dy = end.Y - Hub.Y;
        var dz = end.Z - Hub.Z;
        var lengthSquared = dx * dx + dy * dy + dz * dz;
        var projection = Math.Clamp(x * dx + y * dy + z * dz, 0, lengthSquared);
        var px = x * lengthSquared - dx * projection;
        var py = y * lengthSquared - dy * projection;
        var pz = z * lengthSquared - dz * projection;
        var squared = (UInt128)(px * px + py * py + pz * pz);
        return PlanetDensityField.NearestSquareRoot((squared << 16) / (ulong)(lengthSquared * lengthSquared));
    }

    private ulong Hash(LatticeCoordinate key, ulong stream)
    {
        var hash = PlanetDensityField.Mix(Descriptor.Seed ^ stream);
        hash = PlanetDensityField.Mix(hash ^ unchecked((ulong)key.X));
        hash = PlanetDensityField.Mix(hash ^ unchecked((ulong)key.Y));
        return PlanetDensityField.Mix(hash ^ unchecked((ulong)key.Z));
    }

    private static int RadialAxis(LatticeCoordinate key)
    {
        var x = Math.Abs(checked(key.X * CellEdge + HalfEdge));
        var y = Math.Abs(checked(key.Y * CellEdge + HalfEdge));
        var z = Math.Abs(checked(key.Z * CellEdge + HalfEdge));
        return x >= y && x >= z ? 0 : y >= z ? 1 : 2;
    }

    private static long DistanceSquared(LatticeCoordinate point, LatticeCoordinate a, LatticeCoordinate b)
    {
        static long Delta(long point, long a, long b) => point - Math.Clamp(point, Math.Min(a, b), Math.Max(a, b));
        var x = Delta(point.X, a.X, b.X);
        var y = Delta(point.Y, a.Y, b.Y);
        var z = Delta(point.Z, a.Z, b.Z);
        return x * x + y * y + z * z;
    }

    private static long Axis(LatticeCoordinate point, int axis) => axis switch
    {
        0 => point.X,
        1 => point.Y,
        _ => point.Z,
    };

    private static LatticeCoordinate WithAxis(LatticeCoordinate point, int axis, long value) => axis switch
    {
        0 => point with { X = value },
        1 => point with { Y = value },
        _ => point with { Z = value },
    };
}
