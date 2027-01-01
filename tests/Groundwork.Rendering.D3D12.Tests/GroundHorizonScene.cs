using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

/// <summary>A terrain window with its distant sheet as the renderer packs them, and exact rays against every triangle.</summary>
internal sealed class GroundHorizonScene
{
    private const double Tile = 4;
    private readonly Dictionary<(int X, int Y), List<int>> _tiles = [];
    private readonly List<(PropPoint A, PropPoint B, PropPoint C)> _triangles = [];
    private readonly GroundFrame _frame;

    internal GroundHorizonScene(IPlanetBrickSource source, IPlanetBrickSource canonical, PlanetVector place,
        D3D12Renderer.VolumeTerrainPack? previous = null, GroundCoverBuilder? covers = null, bool sheet = true)
    {
        var window = VolumeStreamingSelection.Select(source.Descriptor, place, new(1, 0, 0));
        var store = new PlanetBrickStore(source, (long)window.Requests.Length * PlanetBrickStore.BrickPayloadBytes, window.Requests.Length);
        foreach (var request in window.Requests)
            Assert.IsTrue(store.TryGenerate(request.Brick));
        using var plan = VolumeMeshPlan.TryCreate(store, window.Requests, 1, long.MaxValue);
        Assert.IsNotNull(plan);
        var meshes = new List<PlanetVolumeMesh>();
        for (var z = 0; z < plan.Depth; z += 2)
        for (var y = 0; y < plan.Height; y += 2)
        for (var x = 0; x < plan.Width; x += 2)
            meshes.Add(PlanetVolumeMesher.Build(plan, new(plan.Minimum.X + x, plan.Minimum.Y + y, plan.Minimum.Z + z), long.MaxValue)!);
        var distant = sheet ? PlanetDistantTerrain.Build(canonical, window, 800, 40_000).Mesh : null;
        var pack = D3D12Renderer.PackVolumeTerrainReusing(meshes.ToArray(), distant, PlanetLocalFrame.Create(place), long.MaxValue, long.MaxValue,
            null, out _, out var included, false, previous);
        Assert.IsNotNull(pack);
        Assert.AreEqual(sheet, included);
        Pack = pack;
        pack.AddCover(new(1, 1, default, window.Minimum, window.Width, ""), source.Descriptor.CellSizeMeters, covers ?? new(static work => work()));
        Cover = pack.Cover!.Read()!;
        _frame = new(Cover.Origin);
        foreach (var slice in pack.Slices)
        {
            var positions = slice.Mesh.Positions.Slice(3 * slice.First, 3 * slice.Count);
            for (var first = 0; first < positions.Length; first += 3)
                Add(Project(positions[first]), Project(positions[first + 1]), Project(positions[first + 2]));
        }
    }

    internal D3D12Renderer.VolumeTerrainPack Pack { get; }
    internal GroundCover Cover { get; }

    internal PropPoint Canonical(PropPoint local)
    {
        var offset = _frame.East * (float)local.X + _frame.North * (float)local.Y + _frame.Up * (float)local.Z;
        return new(Cover.Origin.X + offset.X, Cover.Origin.Y + offset.Y, Cover.Origin.Z + offset.Z);
    }

    internal bool IsInWindow(PropPoint local)
    {
        var offset = Canonical(local).RelativeTo(Cover.Origin);
        return offset.X > Cover.Minimum.X && offset.Y > Cover.Minimum.Y && offset.Z > Cover.Minimum.Z &&
            offset.X < Cover.Maximum.X && offset.Y < Cover.Maximum.Y && offset.Z < Cover.Maximum.Z;
    }

    private PropPoint Project(Vector3 position)
    {
        return new(Dot(_frame.East), Dot(_frame.North), Dot(_frame.Up));
        double Dot(Vector3 axis) => (double)position.X * axis.X + (double)position.Y * axis.Y + (double)position.Z * axis.Z;
    }

    private void Add(PropPoint a, PropPoint b, PropPoint c)
    {
        _triangles.Add((a, b, c));
        for (var y = Cell(Math.Min(a.Y, Math.Min(b.Y, c.Y))); y <= Cell(Math.Max(a.Y, Math.Max(b.Y, c.Y))); y++)
            for (var x = Cell(Math.Min(a.X, Math.Min(b.X, c.X))); x <= Cell(Math.Max(a.X, Math.Max(b.X, c.X))); x++)
            {
                if (!_tiles.TryGetValue((x, y), out var list))
                    _tiles.Add((x, y), list = []);
                list.Add(_triangles.Count - 1);
            }
    }

    private static int Cell(double value) => (int)Math.Floor(value / Tile);

    /// <summary>The height of the highest drawn triangle over a place, or null beside the ground.</summary>
    internal double? Top(double x, double y)
    {
        double? top = null;
        foreach (var index in _tiles.GetValueOrDefault((Cell(x), Cell(y))) ?? [])
            if (Hit(new(x, y, 1000), new(x, y, -1000), index) is { } at && (top is null || 1000 - 2000 * at > top))
                top = 1000 - 2000 * at;
        return top;
    }

    /// <summary>Tests a line between two places against each triangle in the tiles that it crosses.</summary>
    internal bool IsBlocked(PropPoint from, PropPoint to)
    {
        int x = Cell(from.X), y = Cell(from.Y);
        double deltaX = to.X - from.X, deltaY = to.Y - from.Y;
        int stepX = Math.Sign(deltaX), stepY = Math.Sign(deltaY);
        var nextX = stepX == 0 ? double.PositiveInfinity : ((x + (stepX > 0 ? 1 : 0)) * Tile - from.X) / deltaX;
        var nextY = stepY == 0 ? double.PositiveInfinity : ((y + (stepY > 0 ? 1 : 0)) * Tile - from.Y) / deltaY;
        while (true)
        {
            foreach (var index in _tiles.GetValueOrDefault((x, y)) ?? [])
                if (Hit(from, to, index).HasValue)
                    return true;
            if (Math.Min(nextX, nextY) > 1)
                return false;
            if (nextX < nextY)
                (x, nextX) = (x + stepX, nextX + Tile / Math.Abs(deltaX));
            else
                (y, nextY) = (y + stepY, nextY + Tile / Math.Abs(deltaY));
        }
    }

    private double? Hit(PropPoint from, PropPoint to, int index)
    {
        const double edge = 1e-9;
        var (a, b, c) = _triangles[index];
        PropPoint line = to.RelativeTo(from), along = b.RelativeTo(a), across = c.RelativeTo(a), start = from.RelativeTo(a);
        var normal = Cross(line, across);
        var area = Dot(along, normal);
        if (area == 0)
            return null;
        var u = Dot(start, normal) / area;
        var turned = Cross(start, along);
        var v = Dot(line, turned) / area;
        var at = Dot(across, turned) / area;
        return u >= -edge && v >= -edge && u + v <= 1 + edge && at is > 0 and < 1 ? at : null;
    }

    private static double Dot(PropPoint a, PropPoint b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
    private static PropPoint Cross(PropPoint a, PropPoint b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);

    /// <summary>Level ground 2 m below the origin with a ridge of 58 m across the second axis, 48 m away.</summary>
    /// <param name="hole">Leaves a gap of one triangle in each row.</param>
    internal static (RenderMesh Mesh, GroundCover Cover) Ridge(PropPoint origin, bool hole = false)
    {
        var frame = new GroundFrame(origin);
        var positions = new List<Vector3>();
        for (var y = -96; y < 192; y += 4)
            for (var x = -96; x < 96; x += 4)
            {
                // Seen from above they turn to the left.
                Vector3 a = At(x, y), b = At(x + 4, y), c = At(x + 4, y + 4), d = At(x, y + 4);
                if (!(hole && x == 0))
                    positions.AddRange([a, b, c]);
                positions.AddRange([a, c, d]);
            }
        var mesh = RenderMesh.Create(positions.ToArray(), Enumerable.Range(0, positions.Count).Select(index => (uint)index).ToArray());
        return (mesh, GroundCover.Create([new(mesh, 0, positions.Count / 3)], [], origin, new(-200), new(200)));

        Vector3 At(float x, float y) => frame.East * x + frame.North * y + frame.Up * (Math.Max(0, 60 - 2 * Math.Abs(y - 48)) - 2);
    }

    /// <summary>A planet with mountains, or the rolling hills with caves of an older recipe.</summary>
    internal static PlanetDensityField Field(ulong seed, bool mountains)
    {
        const int unit = PlanetDensityField.UnitsPerCell;
        Guid world = new("00112233-4455-6677-8899-aabbccddeeff"), planet = new("144ad5db-7b9f-48fc-b316-beb39905c48e");
        if (!mountains)
        {
            var hills = new PlanetLandformRecipe(1024, -24 * unit, 32 * unit, new(192, 24 * unit), new(96, 12 * unit), new(24, 2 * unit), 48, 1, 2);
            return new(new(world, planet, seed, 1, 1, 1, hills.ParameterSha256, 4096), hills);
        }
        var shape = new PlanetLandscapeRecipe(new()
        {
            ContinentScaleCells = 6144, RangeScaleCells = 3072, RidgeScaleCells = 300, HillScaleCells = 320, SeaPermille = 520,
            MountainPermille = 350, SeaDepthCells = 60, PlainHeightCells = 20, HillHeightCells = 12, MountainHeightCells = 125, DetailHeightCells = 3,
        }, 48, 1, 2);
        return PlanetTerrainGenerator.CreateLandscape(new(world, planet, seed, PlanetDensityField.LandscapeGeneratorVersion,
            PlanetDensityField.TerrainSchemaVersion, 1, shape.ParameterSha256, 8192), shape);
    }

    /// <summary>The ground with air inside capsules, like a player digs it.</summary>
    internal sealed class Dug(PlanetDensityField ground, params (PlanetVector From, PlanetVector To, double Radius)[] tunnels) : IPlanetBrickSource
    {
        public PlanetDescriptor Descriptor => ground.Descriptor;
        public ushort SampleMaterial(LatticeCoordinate cell) => ground.SampleMaterial(cell);

        public long SampleDensity(LatticeCoordinate vertex)
        {
            var density = ground.SampleDensity(vertex);
            foreach (var (from, to, radius) in tunnels)
            {
                PropPoint line = new(to.X - from.X, to.Y - from.Y, to.Z - from.Z), offset = new(vertex.X - from.X, vertex.Y - from.Y, vertex.Z - from.Z);
                var part = Math.Clamp(Dot(line, offset) / Dot(line, line), 0, 1);
                var away = new PropPoint(offset.X - line.X * part, offset.Y - line.Y * part, offset.Z - line.Z * part);
                density = Math.Max(density, (long)((radius - Math.Sqrt(Dot(away, away))) * PlanetDensityField.UnitsPerCell));
            }
            return density;
        }
    }
}
