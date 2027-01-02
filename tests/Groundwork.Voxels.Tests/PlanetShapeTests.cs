using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Groundwork.Voxels.Tests;

/// <summary>Generators 7 and 8: craters, level ground and solids of a host in a landscape.</summary>
[TestClass]
public sealed class PlanetShapeTests
{
    private const double Radius = 8192;
    private static readonly PlanetLandscapeShape Ground = PlanetLandscapeTests.Eroded;
    private static readonly PlanetDensityField Natural = PlanetLandscapeTests.Field(42, Ground);

    private static PlanetDepositRecipe Deposits => new(PlanetLandscapeTests.Recipe(Ground), PlanetDepositTests.OreShape, PlanetDepositTests.CoalShape, 0);

    private static PlanetDensityField Field(IEnumerable<PlanetShape> shapes, bool deposits = false)
    {
        var recipe = deposits ? new PlanetShapeRecipe(Deposits, shapes) : new PlanetShapeRecipe(PlanetLandscapeTests.Recipe(Ground), shapes);
        return PlanetTerrainGenerator.CreateLandscape(Describe(recipe.GeneratorVersion, recipe.ParameterSha256), recipe);
    }

    private static PlanetDescriptor Describe(uint version, string digest) =>
        new(Natural.Descriptor.WorldId, Natural.Descriptor.PlanetId, 42, version, 1, 1, digest, Radius);

    /// <summary>A place on the natural ground with two directions along it.</summary>
    private sealed class Place
    {
        private readonly PlanetVector _up, _east, _north;
        private readonly double _height;

        internal Place((double X, double Y, double Z) direction)
        {
            var vertex = PlanetLandscapeTests.At(direction, Radius);
            _up = Unit(new(vertex.X, vertex.Y, vertex.Z));
            _east = Unit(Math.Abs(_up.Y) < .9 ? new(_up.Z, 0, -_up.X) : new(0, -_up.Z, _up.Y));
            _north = new(_up.Y * _east.Z - _up.Z * _east.Y, _up.Z * _east.X - _up.X * _east.Z, _up.X * _east.Y - _up.Y * _east.X);
            _height = Natural.SampleLandform(vertex).Elevation / 256d;
        }

        internal double Height => _height;
        internal PlanetVector Up => _up;
        internal PlanetVector East => _east;
        internal PlanetVector North => _north;

        internal PlanetVector At(double east, double north, double up)
        {
            var out1 = Radius + _height + up;
            return new(_up.X * out1 + _east.X * east + _north.X * north, _up.Y * out1 + _east.Y * east + _north.Y * north,
                _up.Z * out1 + _east.Z * east + _north.Z * north);
        }

        internal LatticeCoordinate Vertex(double east, double north, double up) => PlanetShapeTests.Vertex(At(east, north, up));
    }

    private static LatticeCoordinate Vertex(PlanetVector at) => new((long)Math.Round(at.X), (long)Math.Round(at.Y), (long)Math.Round(at.Z));

    private static PlanetVector Unit(PlanetVector vector)
    {
        var length = Math.Sqrt(vector.X * vector.X + vector.Y * vector.Y + vector.Z * vector.Z);
        return new(vector.X / length, vector.Y / length, vector.Z / length);
    }

    private static double Distance(PlanetVector a, PlanetVector b) =>
        Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y) + (a.Z - b.Z) * (a.Z - b.Z));

    /// <summary>One shape of a random kind and size at the ground.</summary>
    private static PlanetShape Shape(Random random, uint id, Place place)
    {
        var (adds, blend) = (random.Next(2) == 0, random.Next(3) * random.NextDouble() * 5);
        var at = place.At(0, 0, Next(-8, 8));
        var other = place.At(Next(-20, 20), Next(-20, 20), Next(-12, 12));
        return (id % 7) switch
        {
            0 => PlanetShape.Crater(id, at, random.Next(2) == 0 ? at : other, Next(16, 40), Next(3, 14), Next(0, 3)),
            1 => PlanetShape.Level(id, at, random.Next(2) == 0 ? at : other, Next(4, 24), Math.Round(place.Height), Next(16, 40)),
            2 => PlanetShape.Sphere(id, adds, at, Next(1, 20), blend),
            3 => PlanetShape.Capsule(id, adds, at, other, Next(1, 8), blend),
            4 => PlanetShape.Box(id, adds, at, new(Next(-1, 1), Next(-1, 1), Next(-1, 1)), new(Next(-1, 1), Next(-1, 1), Next(-1, 1)), Next(1, 14), Next(1, 14), Next(1, 14), blend),
            5 => PlanetShape.Cone(id, adds, at, place.At(Next(-4, 4), Next(-4, 4), 25), Next(0, 9), Next(1, 9), blend),
            _ => PlanetShape.Ring(id, adds, at, other with { X = other.X - at.X, Y = other.Y - at.Y, Z = other.Z - at.Z }, Next(9, 24), Next(1, 8), blend),
        };
        double Next(double low, double high) => low + random.NextDouble() * (high - low);
    }

    private static (PlanetShape[] Shapes, Place[] Places) Many(int seed, int places)
    {
        var random = new Random(seed);
        var shapes = new List<PlanetShape>();
        var centers = new List<Place>();
        for (var index = 0; index < places; index++)
        {
            var place = new Place(PlanetLandscapeTests.Direction(random));
            // Shapes of other places stay out of the way, and up to three of one place overlap.
            if (centers.Any(other => Distance(other.At(0, 0, 0), place.At(0, 0, 0)) < 600))
                continue;
            centers.Add(place);
            for (var count = random.Next(1, 4); count > 0; count--)
                shapes.Add(Shape(random, (uint)shapes.Count, place));
        }
        return ([.. shapes], [.. centers]);
    }

    [TestMethod]
    public void GroundBeyondTheReachOfAShapeKeepsEveryBit()
    {
        var (shapes, places) = Many(638, 60);
        var field = Field(shapes);
        var random = new Random(1);
        int changed = 0, beyond = 0;
        foreach (var shape in shapes)
        for (var sample = 0; sample < 300; sample++)
        {
            var (x, y, z) = PlanetLandscapeTests.Direction(random);
            var far = shape.ReachCells * (.2 + 1.2 * random.NextDouble());
            var away = Unit(new(x, y, z));
            var center = shape.Center;
            var vertex = Vertex(new(center.X + away.X * far, center.Y + away.Y * far, center.Z + away.Z * far));
            if (shapes.All(other => !Reaches(other, vertex)))
            {
                beyond++;
                Assert.AreEqual(Natural.SampleDensity(vertex), field.SampleDensity(vertex), $"{vertex} near shape {shape.Id}");
                Assert.AreEqual(Natural.SampleMaterial(vertex), field.SampleMaterial(vertex));
            }
            else if (Natural.SampleDensity(vertex) != field.SampleDensity(vertex))
                changed++;
        }
        Assert.IsGreaterThan(3000, beyond);
        Assert.IsGreaterThan(3000, changed);

        bool Reaches(PlanetShape shape, LatticeCoordinate vertex)
        {
            PlanetVector at = new(vertex.X, vertex.Y, vertex.Z), center = shape.Center;
            if (shape.IsGround)
                (at, center) = (Sea(at), Middle(Sea(shape.A), Sea(shape.B)));
            // A solid goes on as far as the widest join beside it.
            var wider = shape.IsGround ? 0 : shapes.Where(other => !other.IsGround && Distance(other.Center, shape.Center) < 200)
                .Max(static other => other.Blend) - shape.Blend;
            return Distance(at, center) <= shape.ReachCells + wider;
        }

        static PlanetVector Sea(PlanetVector at) => Unit(at) is var up ? new(up.X * Radius, up.Y * Radius, up.Z * Radius) : default;
        static PlanetVector Middle(PlanetVector a, PlanetVector b) => new((a.X + b.X) * .5, (a.Y + b.Y) * .5, (a.Z + b.Z) * .5);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void BricksRowsPartsAndScalarSamplesAreTheSame(bool deposits)
    {
        var (shapes, places) = Many(7, 24);
        PlanetDensityField field = Field(shapes, deposits), other = Field(shapes, deposits);
        foreach (var place in places)
        foreach (var key in new[] { place.Vertex(0, 0, 0), place.Vertex(22, 0, 6), place.Vertex(0, -22, -6) }.Select(static vertex => vertex.Locate().Brick).Distinct())
        {
            using var whole = PlanetLandscapeTests.Generate(new(other, PlanetBrickStore.BrickPayloadBytes, 1, DensityIntervalMode.FullSignScan), key);
            using var parts = PlanetLandscapeTests.Generate(new(other, PlanetBrickStore.BrickPayloadBytes, 1), key);
            for (var z = 0; z <= 32; z += 2)
            for (var y = 0; y <= 32; y++)
            for (var x = 0; x <= 32; x++)
            {
                var vertex = key.Vertex(x, y, z);
                var density = field.SampleDensity(vertex);
                if (density != whole.ReadDensity(x, y, z) || density != parts.ReadDensity(x, y, z))
                    Assert.Fail($"{vertex}: {density}, brick {whole.ReadDensity(x, y, z)}, parts {parts.ReadDensity(x, y, z)}.");
                if (x == 32 || y == 32 || z == 32)
                    continue;
                var material = field.SampleMaterial(vertex);
                if (material != whole.ReadMaterial(x, y, z) || material != parts.ReadMaterial(x, y, z))
                    Assert.Fail($"{vertex}: material {material}, brick {whole.ReadMaterial(x, y, z)}.");
            }
        }
    }

    [TestMethod]
    public void BoundsHoldForAHundredThousandBoxes()
    {
        var (shapes, places) = Many(3, 200);
        var field = Field(shapes);
        long tight = 0;
        Parallel.For(0, 20, part =>
        {
            var random = new Random(part);
            for (var box = 0; box < 5000; box++)
            {
                var place = places[random.Next(places.Length)];
                var edge = 1 << random.Next(0, 6);
                var corner = place.Vertex(random.Next(-60, 60), random.Next(-60, 60), random.Next(-45, 45));
                var maximum = new LatticeCoordinate(corner.X + edge, corner.Y + edge, corner.Z + edge);
                var (local, global) = (field.GetLocalDensityInterval(corner, maximum), field.GetDensityInterval(corner, maximum));
                if (local.Minimum < global.Minimum || local.Maximum > global.Maximum)
                    Assert.Fail("The bounds of a box exceed those of the planet.");
                if (local.IsSurfaceFree)
                    Interlocked.Increment(ref tight);
                for (var sample = 0; sample < 12; sample++)
                {
                    var vertex = new LatticeCoordinate(corner.X + random.Next(edge + 1), corner.Y + random.Next(edge + 1), corner.Z + random.Next(edge + 1));
                    var density = field.SampleDensity(vertex);
                    if (density < local.Minimum || density > local.Maximum)
                        Assert.Fail($"{vertex}: {density} is outside of {local.Minimum} to {local.Maximum}, box {edge}.");
                }
            }
        });
        Console.WriteLine($"{shapes.Length} shapes, {tight} of 100000 boxes without a surface");
        Assert.IsGreaterThan(40_000, tight);
    }

    [TestMethod]
    public void TheSolidCoreAndTheHighestGroundHoldForEveryShape()
    {
        var place = new Place((.3, .8, .5));
        var field = Field([
            PlanetShape.Capsule(1, false, place.At(0, 0, 10), place.At(0, 0, -300), 12, 8),
            PlanetShape.Cone(2, true, place.At(80, 0, -10), place.At(80, 0, 400), 20, 5, 8),
        ]);
        Assert.IsLessThan(Natural.SolidCoreRadiusCells, field.SolidCoreRadiusCells);
        Assert.IsGreaterThan(Radius + place.Height - 340, field.SolidCoreRadiusCells);
        var top = -field.GetDensityInterval(default, default).Minimum / 256d;
        Assert.IsGreaterThan(Radius + place.Height + 400, top);
        Assert.IsGreaterThan(0L, field.SampleDensity(place.Vertex(0, 0, -290)));
        Assert.IsLessThan(0L, field.SampleDensity(place.Vertex(80, 0, 390)));
        var random = new Random(4);
        for (var sample = 0; sample < 2000; sample++)
            Assert.IsLessThan(0L, field.SampleDensity(PlanetLandscapeTests.At(sample % 2 == 0 ? PlanetLandscapeTests.Direction(random) : (.3, .8, .5), field.SolidCoreRadiusCells - 1)));
    }

    [TestMethod]
    public void ACraterHasABowlARimAndAnEnd()
    {
        var place = new Place((.3, .8, .5));
        var at = place.At(0, 0, 0);
        var field = Field([PlanetShape.Crater(1, at, at, 32, 12, 3)]);
        Assert.IsInRange(-12.1, -10.5, Change(0));
        // The ground between control points rounds the crest off.
        Assert.IsInRange(.9, 3.1, Change(32));
        Assert.IsInRange(0, .7, Change(52));
        Assert.AreEqual(0, Change(94));

        var trench = Field([PlanetShape.Crater(1, place.At(-100, 0, 0), place.At(100, 0, 0), 20, 6, 1)]);
        foreach (var along in new[] { -100, -40, 0, 70, 100 })
            Assert.IsInRange(-6.1, -4, Height(trench, along, 0) - Height(Natural, along, 0));
        Assert.AreEqual(Height(Natural, 0, 70), Height(trench, 0, 70));

        double Change(double east) => Height(field, east, 0) - Height(Natural, east, 0);
        double Height(PlanetDensityField from, double east, double north) => from.SampleLandform(place.Vertex(east, north, 0)).Elevation / 256d;
    }

    [TestMethod]
    public void LevelGroundIsExactlyLevel()
    {
        // Steep ground with fine detail and ledges.
        var random = new Random(2);
        var place = new Place((1, 0, 0));
        while (Natural.SampleLandscape(place.Vertex(0, 0, 0)).Mountain < 60)
            place = new(PlanetLandscapeTests.Direction(random));
        var (at, height) = (place.At(0, 0, 0), Math.Round(place.Height));
        var field = Field([PlanetShape.Level(1, at, at, 24, height, 40)]);
        double least = double.MaxValue, most = double.MinValue;
        for (var z = -24; z <= 24; z += 2)
        for (var x = -24; x <= 24; x += 2)
        {
            if (x * x + z * z > 23 * 23)
                continue;
            var natural = Natural.SampleLandform(place.Vertex(x, z, 0)).Elevation / 256d;
            (least, most) = (Math.Min(least, natural), Math.Max(most, natural));
            Assert.AreEqual(height, field.SampleLandform(place.Vertex(x, z, 0)).Elevation / 256d, 1 / 200d);
        }
        Assert.IsGreaterThan(8, most - least);
    }

    [TestMethod]
    public void ArchesAndTunnelsLeaveRoomToWalkThrough()
    {
        var place = new Place((.3, .8, .5));
        var field = Field([
            PlanetShape.Ring(1, true, place.At(0, 0, 0), place.North, 14, 3, 2),
            PlanetShape.Sphere(2, true, place.At(100, 0, -5), 30, 6),
            PlanetShape.Capsule(3, false, place.At(60, 0, 4), place.At(140, 0, 4), 4, 1),
        ]);
        Assert.IsLessThan(0L, field.SampleDensity(place.Vertex(0, 0, 14)), "The arch is open at its top.");
        Assert.IsGreaterThan(0L, field.SampleDensity(place.Vertex(0, 0, 20)));
        for (var north = -8; north <= 8; north++)
            Assert.IsGreaterThan(0L, field.SampleDensity(place.Vertex(0, north, 6)), $"The way through the arch is blocked at {north}.");
        for (var east = 62; east <= 138; east += 2)
            Assert.IsGreaterThan(0L, field.SampleDensity(place.Vertex(east, 0, 4)), $"The tunnel is blocked at {east}.");
        Assert.IsLessThan(0L, field.SampleDensity(place.Vertex(100, 0, 15)), "The hill over the tunnel is open.");
        // From a distance the outermost surface counts.
        foreach (var elevation in new[] { field.SampleLandform(place.Vertex(0, 0, 0)).Elevation / 256d, field.SampleDistantElevation(place.Vertex(0, 0, 0)) })
            Assert.AreEqual(place.Height + 17, elevation, 1.5);
        Assert.AreEqual(place.Height + 25, field.SampleLandform(place.Vertex(100, 0, 0)).Elevation / 256d, 1.5);
    }

    [TestMethod]
    public void DistantGroundMeetsTheOutermostSurface()
    {
        var (shapes, places) = Many(11, 60);
        var field = Field(shapes);
        var random = new Random(5);
        double worst = 0, sum = 0;
        int count = 0, above = 0, buried = 0;
        foreach (var place in places)
        for (var sample = 0; sample < 40; sample++)
        {
            double east = random.Next(-50, 51), north = random.Next(-50, 51);
            var vertex = place.Vertex(east, north, 0);
            var elevation = field.SampleLandform(vertex).Elevation / 256d;
            var direction = ((double)vertex.X, (double)vertex.Y, (double)vertex.Z);
            // Nothing solid stands above it, and the ground below is solid. Vertices lie up to a cell beside the ray, which
            // counts on walls.
            var at = PlanetLandscapeTests.At(direction, Radius + elevation - 2);
            buried += field.SampleDensity(at) < 0 ? 0 : 1;
            for (var up = 2d; up < 60; up += 1.5)
                if (field.SampleDensity(PlanetLandscapeTests.At(direction, Radius + elevation + up)) < 0)
                {
                    above++;
                    break;
                }
            var difference = Math.Abs(field.SampleDistantElevation(vertex) - elevation);
            worst = Math.Max(worst, difference);
            sum += difference;
            count++;
        }
        Console.WriteLine($"distant against exact ground at shapes: mean {sum / count:F2}, worst {worst:F1} cells, {count} places, {above} with ground above and {buried} without below");
        Assert.IsLessThan(count / 50, above);
        Assert.IsLessThan(count / 50, buried);
        Assert.IsLessThan(1, sum / count);
    }

    [TestMethod]
    public void TheOrderOfTheListDoesNotMatter()
    {
        var (shapes, places) = Many(19, 20);
        PlanetDensityField first = Field(shapes), second = Field(shapes.Reverse());
        Assert.AreEqual(first.Descriptor.ParameterSha256, second.Descriptor.ParameterSha256);
        foreach (var place in places)
            Assert.AreEqual(PlanetLandscapeTests.Hash(first, place.Vertex(0, 0, 0).Locate().Brick), PlanetLandscapeTests.Hash(second, place.Vertex(0, 0, 0).Locate().Brick));
    }

    [TestMethod]
    public void TheIdentityCoversEveryShape()
    {
        var place = new Place((.3, .8, .5));
        PlanetVector a = place.At(0, 0, 0), b = place.At(9, 0, 0);
        var landscape = PlanetLandscapeTests.Recipe(Ground);
        var recipes = new[]
        {
            PlanetShape.Sphere(1, true, a, 5, 1), PlanetShape.Sphere(2, true, a, 5, 1), PlanetShape.Sphere(1, false, a, 5, 1),
            PlanetShape.Sphere(1, true, b, 5, 1), PlanetShape.Sphere(1, true, a, 6, 1), PlanetShape.Sphere(1, true, a, 5, 2),
            PlanetShape.Capsule(1, true, a, b, 5, 1), PlanetShape.Capsule(1, true, b, a, 5, 1), PlanetShape.Cone(1, true, a, b, 5, 1, 1),
            PlanetShape.Cone(1, true, a, b, 5, 2, 1), PlanetShape.Ring(1, true, a, b, 5, 1, 1), PlanetShape.Box(1, true, a, place.Up, place.East, 5, 1, 1, 1),
            PlanetShape.Crater(1, a, a, 16, 5, 1), PlanetShape.Crater(1, a, a, 16, 5, 2), PlanetShape.Level(1, a, a, 16, 5, 20), PlanetShape.Level(1, a, a, 16, 5, 21),
        }.Select(shape => new PlanetShapeRecipe(landscape, [shape])).Append(new PlanetShapeRecipe(Deposits, [PlanetShape.Sphere(1, true, a, 5, 1)])).ToArray();
        Assert.HasCount(recipes.Length, recipes.Select(static recipe => recipe.ParameterSha256).Distinct().ToArray());
        Assert.AreEqual(7u, recipes[0].GeneratorVersion);
        Assert.AreEqual(8u, recipes[^1].GeneratorVersion);
        var digest = recipes[0].ParameterSha256;
        foreach (var version in new[] { PlanetDensityField.LandscapeGeneratorVersion, PlanetDensityField.ShapeDepositGeneratorVersion })
            Assert.ThrowsExactly<ArgumentException>(() => PlanetTerrainGenerator.CreateLandscape(Describe(version, digest), recipes[0]));
        Assert.ThrowsExactly<ArgumentException>(() => PlanetTerrainGenerator.CreateLandscape(Describe(7, recipes[1].ParameterSha256), recipes[0]));
    }

    [TestMethod]
    public void ImpossibleShapesAreRefused()
    {
        var place = new Place((.3, .8, .5));
        PlanetVector a = place.At(0, 0, 0), b = place.At(9, 0, 0);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PlanetShape.Crater(1, a, a, 12, 5, 1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PlanetShape.Crater(1, a, a, 20, 21, 1));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PlanetShape.Level(1, a, a, 20, 5, 8));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PlanetShape.Sphere(1, true, a, double.NaN, 0));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PlanetShape.Sphere(1, true, a, 500, 20));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PlanetShape.Capsule(1, true, a, place.At(1000, 0, 0), 20, 2));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PlanetShape.Ring(1, true, a, b, 5, 6, 2));
        Assert.ThrowsExactly<ArgumentException>(() => PlanetShape.Ring(1, true, a, default, 5, 2, 2));
        Assert.ThrowsExactly<ArgumentException>(() => PlanetShape.Cone(1, true, a, a, 5, 2, 2));
        Assert.ThrowsExactly<ArgumentException>(() => PlanetShape.Box(1, true, a, place.Up, place.Up, 5, 2, 2, 2));
        Assert.ThrowsExactly<ArgumentException>(() => PlanetShape.Sphere(1, true, a with { X = double.PositiveInfinity }, 5, 2));
        Assert.ThrowsExactly<ArgumentException>(() => Field([]));
        Assert.ThrowsExactly<ArgumentException>(() => Field([PlanetShape.Sphere(1, true, a, 5, 1), PlanetShape.Sphere(1, true, b, 5, 1)]));
        Assert.ThrowsExactly<ArgumentException>(() => Field([PlanetShape.Sphere(1, true, new(10, 0, 0), 5, 1)]), "A shape lies in the core.");
        Assert.ThrowsExactly<ArgumentException>(() => Field([PlanetShape.Crater(1, default, default, 20, 5, 1)]));
        var crowd = Enumerable.Range(0, PlanetShapeRecipe.MaximumNearbyShapes + 1).Select(i => PlanetShape.Sphere((uint)i, true, a, 5, 1)).ToArray();
        Assert.IsNotNull(Field(crowd[1..]));
        Assert.ThrowsExactly<ArgumentException>(() => Field(crowd));
    }

    [TestMethod]
    public void WarmQueriesDoNotAllocate()
    {
        var (shapes, places) = Many(23, 4);
        var field = Field(shapes);
        var vertex = places[0].Vertex(0, 0, 0);
        var sum = Query();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            sum += Query();
        Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.AreNotEqual(0, sum);

        long Query() => field.SampleDensity(vertex) + field.SampleMaterial(vertex) + field.SampleLandform(vertex).Elevation +
            (long)field.SampleDistantElevation(vertex) + field.GetLocalDensityInterval(vertex, vertex).Minimum;
    }

    /// <summary>Shortcuts deep in rock and far out in the air must not move a surface, whatever overlaps with whatever join.</summary>
    [TestMethod]
    public void OverlappingSolidsHaveTheSurfaceOfExactJoins()
    {
        var random = new Random(4);
        long compared = 0;
        for (var round = 0; round < 60; round++)
        {
            var place = new Place(PlanetLandscapeTests.Direction(random));
            var solids = Enumerable.Range(0, 2 + random.Next(4)).Select(_ => (Adds: random.Next(2) == 0, Radius: 4 + random.NextDouble() * 30,
                Blend: random.Next(3) * 16 * random.NextDouble(),
                At: place.At(random.Next(-25, 25), random.Next(-25, 25), random.Next(-25, 40)))).ToArray();
            var field = Field(solids.Select((solid, id) => PlanetShape.Sphere((uint)id, solid.Adds, solid.At, solid.Radius, solid.Blend)));
            for (var sample = 0; sample < 4000; sample++)
            {
                var vertex = place.Vertex(random.Next(-60, 61), random.Next(-60, 61), random.Next(-60, 76));
                var exact = Natural.SampleDensity(vertex) / 256d;
                foreach (var (adds, radius, blend, at) in solids)
                {
                    var (ground, distance) = (adds ? exact : -exact, Distance(new(vertex.X, vertex.Y, vertex.Z), at) - radius);
                    var rest = Math.Max(0, blend - Math.Abs(ground - distance));
                    var joined = Math.Min(ground, distance) - (rest > 0 ? rest * rest / (4 * blend) : 0);
                    exact = adds ? joined : -joined;
                }
                if (Math.Abs(exact) < .1)
                    continue;
                compared++;
                Assert.AreEqual(exact < 0, field.SampleDensity(vertex) < 0, $"Round {round}, {vertex}: {exact}, {string.Join("; ", solids)}");
            }
        }
        Assert.IsGreaterThan(200_000, compared);
    }

    /// <summary>A coarse cell is 3.47 cells from corner to corner. Its surface is right only if both ends of an edge are.</summary>
    [TestMethod]
    [DataRow(0d)]
    [DataRow(2d)]
    [DataRow(6d)]
    public void VerticesBesideASurfaceHaveTheirExactDistance(double blend)
    {
        var place = new Place((.3, .8, -.5));
        var (high, low) = (place.At(0, 0, 40), place.At(200, 0, -40));
        var field = Field([PlanetShape.Sphere(1, true, high, 8, blend), PlanetShape.Sphere(2, false, low, 8, blend)]);
        for (var x = -12; x <= 12; x++)
        for (var y = -12; y <= 12; y++)
        for (var z = -12; z <= 12; z++)
            foreach (var (center, sign) in new[] { (high, 1), (low, -1) })
            {
                var middle = Vertex(center);
                var vertex = new LatticeCoordinate(middle.X + x, middle.Y + y, middle.Z + z);
                var distance = Distance(new(vertex.X, vertex.Y, vertex.Z), center) - 8;
                if (Math.Abs(distance) <= 3.47)
                    Assert.AreEqual(distance * 256 * sign, field.SampleDensity(vertex), 1.1, $"{vertex}");
            }
    }

    /// <summary>The meshes of a whole window, with the joins of fine and coarse blocks, before and after a player digs into shapes.</summary>
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    public void MeshesStayClosedAndEditsOnShapesComeBack(int seed)
    {
        var random = new Random(seed);
        var place = new Place(PlanetLandscapeTests.Direction(random));
        var (up, east) = (place.Up, place.East);
        var field = Field([PlanetShape.Crater(1, place.At(-20, -60, 0), place.At(20, -60, 0), 24, 8, 2),
            PlanetShape.Ring(2, true, place.At(0, 0, 0), place.North, 14, 4, 3),
            PlanetShape.Capsule(3, false, place.At(-30, 40, -4), place.At(30, 40, -4), 5, 2),
            PlanetShape.Cone(4, true, place.At(40, 0, -4), place.At(40, 0, 20), 8, 3, 2),
            PlanetShape.Box(5, false, place.At(-40, 0, 0), up, east, 6, 5, 7, 1)], deposits: true);
        var selection = VolumeStreamingSelection.Select(field.Descriptor, place.At(0, 20, 0), east, supportCells: 8);
        var overlay = new VolumeEditOverlay(field);
        Audit(overlay);

        // Into the crown of the arch, a wall onto the crater, and the floor of the tunnel.
        LatticeCoordinate[] edits = [place.Vertex(0, 0, 17), place.Vertex(0, -60, Top(0, -60) + 1), place.Vertex(0, 40, -10)];
        Edit(edits[0], false);
        Edit(edits[1], true);
        Edit(edits[2], false);
        Assert.IsGreaterThan(0, field.SampleDensity(place.Vertex(0, 40, -4)));
        Audit(overlay);

        var bytes = new byte[8 + 32 * overlay.Count];
        Assert.IsTrue(overlay.TryWrite(bytes, out _));
        var restored = VolumeEditOverlay.Restore(Field(field.Shapes!.Shapes.ToArray(), deposits: true), 4096, bytes, static _ => true);
        CollectionAssert.AreEqual(overlay.Digest, restored.Digest);
        foreach (var at in edits)
            Assert.AreEqual(overlay.SampleDensity(at), restored.SampleDensity(at));

        int Top(double eastwards, double northwards)
        {
            var height = 40;
            while (field.SampleDensity(place.Vertex(eastwards, northwards, height)) >= 0)
                height--;
            return height;
        }

        void Edit(LatticeCoordinate at, bool add)
        {
            var tick = (ulong)overlay.Count + 1;
            var before = overlay.SampleDensity(at);
            overlay = overlay.Apply(new(tick, 1, tick, new(at.X - 1, at.Y - 1, at.Z - 1), new(at.X + 1, at.Y + 1, at.Z + 1),
                add ? VolumeBrushOperation.Add : VolumeBrushOperation.Remove, add ? (ushort)2 : (ushort)0), 4096, static () => { }, out _)!;
            Assert.IsNotNull(overlay);
            Assert.AreNotEqual(before < 0, overlay.SampleDensity(at) < 0, $"The edit at {at} must change the ground of the shape.");
        }

        void Audit(VolumeEditOverlay source)
        {
            var requests = source.Refine(selection, static () => { });
            var store = new PlanetBrickStore(source, (long)requests.Length * PlanetBrickStore.BrickPayloadBytes, requests.Length);
            foreach (var request in requests)
                Assert.IsTrue(store.TryGenerate(request.Brick));
            using var plan = VolumeMeshPlan.TryCreate(store, requests, 1, long.MaxValue, source.Digest);
            Assert.IsNotNull(plan);
            VolumeEditCreaseTests.Audit(plan);
        }
    }

    [TestMethod]
    public void GroundWithShapesIsFrozen()
    {
        var (shapes, places) = Many(638, 12);
        var field = Field(shapes, deposits: true);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var place in places)
            hash.AppendData(Convert.FromHexString(PlanetLandscapeTests.Hash(field, place.Vertex(0, 0, 0).Locate().Brick)));
        Assert.AreEqual("99912906ee703d424aa849584b1f02174c55dfcae38232fc7a9a0338720cb8b1", Convert.ToHexStringLower(hash.GetHashAndReset()));
    }
}
