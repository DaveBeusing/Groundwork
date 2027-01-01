using System.Security.Cryptography;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class PlanetLandscapeRiverTests
{
    private const int Radius = PlanetLandscapeTests.Radius;

    // Cells of about 13 m on the faces of a cube. The narrowest river is twice as wide.
    private const int Edge = 1280;

    [TestMethod]
    [DataRow(42UL, false)]
    [DataRow(20261111UL, false)]
    [DataRow(ulong.MaxValue, false)]
    [DataRow(42UL, true)]
    public void RiversReachTheSeaOrALake(ulong seed, bool eroded)
    {
        var (gully, ledge) = eroded ? (PlanetLandscapeTests.Eroded.GullyDepthCells, PlanetLandscapeTests.Eroded.LedgeHeightCells) : (0, 0);
        var field = PlanetLandscapeTests.Field(seed, PlanetLandscapeTests.Rivers with { GullyDepthCells = gully, LedgeHeightCells = ledge });
        var dry = PlanetLandscapeTests.Field(seed, PlanetLandscapeTests.Reference with { GullyDepthCells = gully, LedgeHeightCells = ledge });
        const byte water = 1, river = 2, sea = 3;
        var cells = new byte[6 * Edge * Edge];
        int filled = 0, risen = 0;
        Parallel.For(0, 6 * Edge, row =>
        {
            for (var u = 0; u < Edge; u++)
            {
                var place = PlanetLandscapeTests.At(Direction(row / Edge, u, row % Edge), Radius);
                var height = field.SampleLandscape(place).Height;
                var before = dry.SampleLandscape(place).Height;
                if (height > before) Interlocked.Increment(ref risen);
                if (height >= 0) continue;
                cells[row * Edge + u] = height < -30 ? sea : before >= 0 ? river : water;
                // The spline and the detail of the exact ground must not close a channel.
                if (before >= 0 && height < -2 && (u & 15) == 0 && field.SampleLandform(place).Elevation >= 0)
                    Interlocked.Increment(ref filled);
            }
        });
        Assert.AreEqual(0, risen, "Rivers only take ground away.");
        Assert.AreEqual(0, filled, "The exact ground closes a channel.");

        var seen = new bool[cells.Length];
        var open = new Stack<int>();
        long total = 0, joined = 0, crumbs = 0;
        for (var start = 0; start < cells.Length; start++)
        {
            if (cells[start] == 0 || seen[start]) continue;
            seen[start] = true;
            open.Push(start);
            int size = 0, rivers = 0;
            var reachesSea = false;
            while (open.TryPop(out var cell))
            {
                size++;
                rivers += cells[cell] == river ? 1 : 0;
                reachesSea |= cells[cell] == sea;
                for (var dv = -1; dv <= 1; dv++)
                for (var du = -1; du <= 1; du++)
                {
                    var next = Index(cell / (Edge * Edge), cell % Edge + du, cell / Edge % Edge + dv);
                    if (cells[next] == 0 || seen[next]) continue;
                    seen[next] = true;
                    open.Push(next);
                }
            }
            total += rivers;
            if (reachesSea) joined += rivers;
            else if (size < 100) crumbs += rivers;
        }
        Console.WriteLine($"{seed}: rivers {(double)total / cells.Length:P2} of the planet, {(double)joined / total:P1} reach the sea, {(double)crumbs / total:P2} in ponds");
        Assert.IsGreaterThan(cells.Length / 100, total);
        Assert.IsGreaterThan(.7 * total, joined);
        // The rest are lakes of more than a hectare.
        Assert.IsLessThan(.002 * total, crumbs);
    }

    [TestMethod]
    [DataRow(42UL, "e44cf2a977ec5fc4fa6972c9f34c0c108b5a0fd12fd51de3f7f04a3fbbb1ba7e")]
    [DataRow(ulong.MaxValue, "4a2418f34a5910fae626c1b9ea8d4f47ab8ad3506a3fa3be09539f44cbf39f07")]
    public void RiverBricksMatchScalarSamplesAndStayFrozen(ulong seed, string expected)
    {
        var field = PlanetLandscapeTests.Field(seed, PlanetLandscapeTests.Rivers);
        var dry = PlanetLandscapeTests.Field(seed);
        var random = new Random(11);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (var found = 0; found < 6;)
        {
            var place = PlanetLandscapeTests.At(PlanetLandscapeTests.Direction(random), Radius);
            // Ground at the bank or in the bed that a river has lowered.
            if (dry.SampleLandscape(place).Height - field.SampleLandscape(place).Height < 6) continue;
            found++;
            var key = new LatticeBrick(place.X >> 5, place.Y >> 5, place.Z >> 5);
            using var lease = PlanetLandscapeTests.Generate(new PlanetBrickStore(PlanetLandscapeTests.Field(seed, PlanetLandscapeTests.Rivers),
                PlanetBrickStore.BrickPayloadBytes, 1), key);
            for (var z = 0; z <= 32; z += 3)
            for (var y = 0; y <= 32; y += 2)
            for (var x = 0; x <= 32; x++)
                Assert.AreEqual(field.SampleDensity(key.Vertex(x, y, z)), lease.ReadDensity(x, y, z), $"{key} {x},{y},{z}");
            hash.AppendData(Convert.FromHexString(PlanetLandscapeTests.Hash(field, key)));
        }
        var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
        Assert.AreEqual(expected, actual);
    }

    private static (double, double, double) Direction(int face, int u, int v)
    {
        double a = (2 * u + 1 - Edge) / (double)Edge, b = (2 * v + 1 - Edge) / (double)Edge;
        var side = (face & 1) == 0 ? 1d : -1d;
        return (face >> 1) switch { 0 => (side, a, b), 1 => (a, side, b), _ => (a, b, side) };
    }

    // A cell beyond the edge of a face belongs to the next face.
    private static int Index(int face, int u, int v)
    {
        if ((uint)u >= Edge || (uint)v >= Edge)
        {
            var (x, y, z) = Direction(face, u, v);
            double ax = Math.Abs(x), ay = Math.Abs(y), az = Math.Abs(z);
            double a, b, length;
            if (ax >= ay && ax >= az) (face, a, b, length) = (x > 0 ? 0 : 1, y, z, ax);
            else if (ay >= az) (face, a, b, length) = (y > 0 ? 2 : 3, x, z, ay);
            else (face, a, b, length) = (z > 0 ? 4 : 5, x, y, az);
            (u, v) = (Cell(a / length), Cell(b / length));
        }
        return (face * Edge + v) * Edge + u;

        static int Cell(double value) => Math.Clamp((int)((value + 1) * .5 * Edge), 0, Edge - 1);
    }
}
