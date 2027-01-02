using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

/// <summary>Rock made of cubes of one metre, as triangles for the surface and as exact ground for a path tracer.</summary>
internal sealed class BouncedLightScene
{
    internal const int Size = 64;
    private readonly bool[] _solid = new bool[Size * Size * Size];
    private readonly Vector3[] _color = new Vector3[Size * Size * Size];

    /// <summary>Canonical place of the local origin. Its parts below a metre put the faces into the middle of the cells.</summary>
    internal (double X, double Y, double Z) Origin { get; init; } = (1000.37, -2000.45, 3000.41);

    /// <summary>Turns the scene around its middle for the mesh. Places and directions of the path tracer stay.</summary>
    internal Quaternion Turn { get; init; } = Quaternion.Identity;

    internal Vector3 Place(Vector3 place) => Vector3.Transform(place - new Vector3(Size / 2), Turn) + new Vector3(Size / 2);
    internal Vector3 Way(Vector3 direction) => Vector3.Transform(direction, Turn);

    internal static BouncedLightScene Ground(int height, (double, double, double)? origin = null, Quaternion? turn = null)
    {
        var scene = new BouncedLightScene { Origin = origin ?? (1000.37, -2000.45, 3000.41), Turn = turn ?? Quaternion.Identity };
        scene.Fill((0, 0, 0), (Size, Size, height), true);
        return scene;
    }

    internal static BouncedLightScene CaveMouth((double, double, double)? origin = null, Quaternion? turn = null)
    {
        var scene = Ground(20, origin, turn);
        scene.Fill((0, 24, 20), (Size, Size, 40), true);
        scene.Fill((29, 24, 20), (34, 50, 24), false);
        return scene;
    }

    internal static BouncedLightScene Gorge((double, double, double)? origin = null, Quaternion? turn = null)
    {
        var scene = Ground(30, origin, turn);
        scene.Fill((28, 0, 18), (34, Size, 30), false);
        return scene;
    }

    /// <summary>A room of eight by eight by five metres in walls of one metre.</summary>
    internal static BouncedLightScene Room(bool window, (double, double, double)? origin = null, Quaternion? turn = null)
    {
        var scene = Ground(20, origin, turn);
        scene.Fill((27, 27, 20), (37, 37, 26), true);
        scene.Fill((28, 28, 20), (36, 36, 25), false);
        if (window)
            scene.Fill((30, 27, 21), (34, 28, 24), false);
        return scene;
    }

    internal void Fill((int X, int Y, int Z) from, (int X, int Y, int Z) to, bool solid, Vector3? color = null)
    {
        for (var z = from.Z; z < to.Z; z++)
            for (var y = from.Y; y < to.Y; y++)
                for (var x = from.X; x < to.X; x++)
                    (_solid[Index(x, y, z)], _color[Index(x, y, z)]) = (solid, color ?? new(0.5f));
    }

    internal bool IsSolid(int x, int y, int z) =>
        (uint)x < Size && (uint)y < Size && (uint)z < Size && _solid[Index(x, y, z)];

    private static int Index(int x, int y, int z) => (z * Size + y) * Size + x;

    /// <summary>All faces between rock and air, without those on the sides of the scene.</summary>
    internal IEnumerable<(Vector3 Middle, Vector3 Normal, Vector3 Color)> Faces()
    {
        for (var z = 0; z < Size; z++)
        {
            for (var y = 0; y < Size; y++)
            {
                for (var x = 0; x < Size; x++)
                {
                    if (!IsSolid(x, y, z))
                        continue;
                    foreach (var (dx, dy, dz) in new[] { (1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1) })
                    {
                        if (x + dx is < 0 or >= Size || y + dy is < 0 or >= Size || z + dz < 0 || IsSolid(x + dx, y + dy, z + dz))
                            continue;
                        var normal = new Vector3(dx, dy, dz);
                        yield return (new Vector3(x, y, z) + new Vector3(0.5f) + normal * 0.5f, normal, _color[Index(x, y, z)]);
                    }
                }
            }
        }
    }

    internal RenderMesh Mesh()
    {
        List<Vector3> positions = [];
        List<uint> colors = [], normals = [];
        foreach (var (middle, normal, color) in Faces())
        {
            var right = MathF.Abs(normal.Z) > 0.5f ? Vector3.UnitX : Vector3.UnitZ;
            var up = Vector3.Cross(normal, right);
            Vector3 a = middle - right * 0.5f - up * 0.5f, b = a + right, c = b + up, d = a + up;
            positions.AddRange(new[] { a, b, c, a, c, d }.Select(Place));
            var packed = (uint)MathF.Round(color.X * 255) | (uint)MathF.Round(color.Y * 255) << 8 | (uint)MathF.Round(color.Z * 255) << 16 | 0xFF000000;
            colors.AddRange(Enumerable.Repeat(packed, 6));
            normals.AddRange(Enumerable.Repeat(PackedTerrainNormal.Encode(Way(normal)), 6));
        }
        return RenderMesh.CreateWithTerrainNormals(positions.ToArray(), Enumerable.Range(0, positions.Count).Select(index => (uint)index).ToArray(),
            colors.ToArray(), normals.ToArray());
    }

    internal BouncedLightSurface Surface(RenderMesh? mesh = null)
    {
        mesh ??= Mesh();
        return BouncedLightSurface.TryCreate([new(mesh, 0, mesh.Positions.Length / 3)], Origin, 2 << 20)!;
    }

    /// <param name="sun">In the directions of the path tracer, like the eye.</param>
    /// <param name="up">Direction in the turned scene. Null turns the up of the path tracer.</param>
    internal BouncedLightConstants Constants(BouncedLightSurface surface, in RenderSunlight sun, Vector3 eye, Vector3? up = null, RenderLamp? lamp = null) =>
        BouncedLightConstants.Create(surface, sun with { Direction = Way(sun.Direction) }, 1, Place(eye), Place(eye), up ?? Way(Vector3.UnitZ),
            Origin, Reflectance, 0, lamp is { } shining ? [shining with { Position = Place(shining.Position), Direction = Way(shining.Direction) }] : []);

    private static readonly Vector3 Reflectance = new(0.5f);

    /// <summary>Every probe that ground can ask for.</summary>
    internal static uint[] Entries(BouncedLightSurface surface, in BouncedLightConstants constants, in (double X, double Y, double Z) origin)
    {
        List<uint> entries = [];
        var anchor = GridPoint.Floor(origin.X, origin.Y, origin.Z) - constants.Anchor;
        for (var cascade = 0; cascade < BouncedLightProbes.Cascades; cascade++)
            for (var z = 0; z < 32; z++)
                for (var y = 0; y < 32; y++)
                    for (var x = 0; x < 32; x++)
                        if (surface.IsActive(cascade, constants.Cascade(cascade) + new GridPoint(x, y, z) + anchor.Shift(cascade)))
                            entries.Add(BouncedLightProbes.Entry(cascade, x, y, z));
        return [.. entries];
    }

    /// <summary>The exact light of a surface from all sides except straight from the sun, by following paths.</summary>
    internal Vector3 Follow(in RenderSunlight sun, Vector3 place, Vector3 normal, int paths, int bounces, int seed, RenderLamp? lamp = null)
    {
        var random = new Random(seed);
        var ground = PropSkyLight.GroundLight(Vector3.UnitZ, Reflectance, sun);
        var sum = Vector3.Zero;
        for (var path = 0; path < paths; path++)
        {
            var share = Vector3.One;
            Vector3 at = place, side = normal;
            for (var bounce = 0; bounce < bounces; bounce++)
            {
                var direction = Cosine(side, random);
                if (!Cast(at + side * 0.001f, direction, out var distance, out var hit, out var color))
                {
                    sum += share * (direction.Z > 0 ? sun.Ambient : ground);
                    break;
                }
                at += direction * distance;
                side = hit;
                share *= color;
                var facing = Vector3.Dot(side, sun.Direction);
                if (facing > 0 && !Cast(at + side * 0.001f, sun.Direction, out _, out _, out _))
                    sum += share * sun.Direct * facing;
                if (lamp is not { } shining)
                    continue;
                var toLamp = shining.Position - at;
                if (!Cast(at + side * 0.001f, Vector3.Normalize(toLamp), out var wall, out _, out _) || wall > toLamp.Length())
                    sum += share * RenderLampGrid.Light(RenderLampGrid.Pack(shining), at, side);
            }
        }
        return sum / paths;
    }

    private static Vector3 Cosine(Vector3 normal, Random random)
    {
        float around = random.NextSingle() * MathF.Tau, radius = MathF.Sqrt(random.NextSingle());
        var right = MathF.Abs(normal.Z) > 0.5f ? Vector3.UnitX : Vector3.UnitZ;
        return radius * MathF.Cos(around) * right + radius * MathF.Sin(around) * Vector3.Cross(normal, right) +
            MathF.Sqrt(1 - radius * radius) * normal;
    }

    internal bool Cast(Vector3 start, Vector3 direction, out float distance, out Vector3 normal, out Vector3 color)
    {
        var cell = GridPoint.Floor(start);
        int[] place = [cell.X, cell.Y, cell.Z];
        distance = 0;
        normal = color = default;
        var axis = 0;
        for (var step = 0; step < 4 * Size; step++)
        {
            if (IsSolid(place[0], place[1], place[2]))
            {
                normal[axis] = direction[axis] < 0 ? 1 : -1;
                color = _color[Index(place[0], place[1], place[2])];
                return true;
            }
            var best = float.MaxValue;
            for (var a = 0; a < 3; a++)
            {
                if (MathF.Abs(direction[a]) < 1e-9f)
                    continue;
                var to = (place[a] + (direction[a] > 0 ? 1 : 0) - start[a]) / direction[a];
                if (to < best)
                    (best, axis) = (to, a);
            }
            distance = best;
            place[axis] += direction[axis] > 0 ? 1 : -1;
            if (place[axis] < 0 || place[axis] >= Size)
                return false;
        }
        return false;
    }
}
