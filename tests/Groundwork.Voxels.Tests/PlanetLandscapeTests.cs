using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class PlanetLandscapeTests
{
    internal const int Radius = 8192;
    private static readonly Guid World = new("00112233-4455-6677-8899-aabbccddeeff");
    private static readonly Guid Planet = new("10213243-5465-7687-98a9-bacbdcedfe0f");
    internal static readonly ulong[] Seeds = [42, 20261111, ulong.MaxValue];
    internal static readonly PlanetLandscapeShape Reference = new()
    {
        ContinentScaleCells = 6144, RangeScaleCells = 3072, RidgeScaleCells = 640, HillScaleCells = 320,
        SeaPermille = 520, MountainPermille = 350,
        SeaDepthCells = 60, PlainHeightCells = 20, HillHeightCells = 12, MountainHeightCells = 125, DetailHeightCells = 3,
    };

    [TestMethod]
    public void TilesSideBySideNeverShareASlot()
    {
        var random = new Random(191);
        for (var round = 0; round < 50; round++)
        {
            long x = random.Next(-100_000, 100_000), y = random.Next(-100_000, 100_000), z = random.Next(-100_000, 100_000);
            var slots = new HashSet<int>();
            for (var c = 0; c < 8; c++)
            for (var b = 0; b < 16; b++)
            for (var a = 0; a < 16; a++)
            {
                var slot = PlanetLandscape.TileSlot(x + a, y + b, z + c);
                Assert.IsInRange(0, PlanetLandscape.TileSlots - 1, slot);
                Assert.IsTrue(slots.Add(slot), $"({x + a}, {y + b}, {z + c}) takes the slot of a tile beside it.");
            }
        }
    }

    [TestMethod]
    public void BrickRowsPartsAndScalarSamplesAreTheSame()
    {
        foreach (var (seed, shape) in Seeds.Select(seed => (seed, Reference)).Append((42UL, Eroded)).Append((7UL, Eroded)))
        {
            var field = Field(seed, shape);
            foreach (var key in SurfaceBricks(field).Append(new(0, 0, 0)).Append(new(-1, -1, -1)))
            {
                var fresh = Field(seed, shape);
                var store = new PlanetBrickStore(fresh, PlanetBrickStore.BrickPayloadBytes, 1);
                using var lease = Generate(store, key);
                for (var z = 0; z <= 32; z += 3)
                for (var y = 0; y <= 32; y += 2)
                for (var x = 0; x <= 32; x++)
                    Assert.AreEqual(field.SampleDensity(key.Vertex(x, y, z)), lease.ReadDensity(x, y, z), $"{seed} {key} {x},{y},{z}");
                for (var z = 0; z < 32; z += 5)
                for (var y = 0; y < 32; y += 5)
                for (var x = 0; x < 32; x++)
                    Assert.AreEqual(field.SampleMaterial(key.Vertex(x, y, z)), lease.ReadMaterial(x, y, z));
            }
        }
    }

    [TestMethod]
    public void RowsMatchScalarAtBothEdgesOfTheDomain()
    {
        var field = Field(42);
        var edge = PlanetDensityField.MaximumCoordinate / PlanetDescriptor.BrickEdge;
        foreach (var key in new LatticeBrick[] { new(edge - 1, -edge, edge - 1), new(-edge, 0, edge - 1) })
        {
            using var lease = Generate(new PlanetBrickStore(Field(42), PlanetBrickStore.BrickPayloadBytes, 1), key);
            for (var z = 0; z <= 32; z += 8)
            for (var y = 0; y <= 32; y += 8)
            for (var x = 0; x <= 32; x++)
                Assert.AreEqual(field.SampleDensity(key.Vertex(x, y, z)), lease.ReadDensity(x, y, z));
        }
    }

    [TestMethod]
    public void BoundsContainEverySampleAndStayInsideTheEnvelope()
    {
        var random = new Random(525);
        foreach (var field in Fields().Append(Field(7, Small, 128)))
        {
            var radius = (int)field.Descriptor.RadiusMeters;
            for (var i = 0; i < 160; i++)
            {
                var surface = Surface(field, Direction(random));
                var minimum = new LatticeCoordinate(surface.X - random.Next(0, 20), surface.Y - random.Next(0, 20), surface.Z - random.Next(0, 20));
                if ((i & 1) == 0)
                    minimum = new(minimum.X & ~7L, minimum.Y & ~7L, minimum.Z & ~7L);
                var size = (i % 3) switch { 0 => 8, 1 => 32, _ => random.Next(0, 34) };
                var maximum = new LatticeCoordinate(minimum.X + size, minimum.Y + Math.Min(size, 8), minimum.Z + Math.Min(size, 8));
                var local = field.GetLocalDensityInterval(minimum, maximum);
                var global = field.GetDensityInterval(minimum, maximum);
                Assert.IsTrue(global.Minimum <= local.Minimum && local.Maximum <= global.Maximum);
                for (var z = minimum.Z; z <= maximum.Z; z++)
                for (var y = minimum.Y; y <= maximum.Y; y++)
                for (var x = minimum.X; x <= maximum.X; x++)
                {
                    var density = field.SampleDensity(new LatticeCoordinate(x, y, z));
                    Assert.IsTrue(local.Minimum <= density && density <= local.Maximum, $"{radius} {x},{y},{z}: {density} outside {local}");
                }
            }
            var far = PlanetDensityField.MaximumCoordinate;
            _ = field.GetLocalDensityInterval(new(far - 32, -far, 0), new(far, -far + 32, 32));
        }
    }

    [TestMethod]
    public void EverySeedHasSeaLandAndHighMountains()
    {
        foreach (var seed in Seeds.Concat(Enumerable.Range(0, 24).Select(i => (ulong)i)))
        {
            var field = Field(seed);
            var random = new Random(1);
            int sea = 0, count = 12_000;
            double highest = 0, deepest = 0;
            for (var i = 0; i < count; i++)
            {
                var height = field.SampleDistantElevation(At(Direction(random), Radius));
                sea += height < 0 ? 1 : 0;
                highest = Math.Max(highest, height);
                deepest = Math.Min(deepest, height);
            }
            Console.WriteLine($"{seed}: sea {100.0 * sea / count:F1} %, highest {highest:F1}, deepest {deepest:F1}");
            Assert.IsTrue(sea > .35 * count && sea < .65 * count, $"{seed}: sea {sea}");
            Assert.IsGreaterThanOrEqualTo(Seeds.Contains(seed) ? 120 : 100, highest, $"{seed}: highest {highest}");
            Assert.IsLessThanOrEqualTo(-45, deepest, $"{seed}: deepest {deepest}");
        }
    }

    [TestMethod]
    public void ARayFromTheCentreMeetsTheGroundOnce()
    {
        var random = new Random(3);
        foreach (var field in Fields())
        for (var i = 0; i < 400; i++)
        {
            var direction = Direction(random);
            var previous = long.MinValue;
            var center = field.SampleDistantElevation(At(direction, Radius));
            for (var height = center - 12; height < center + 12; height += 2)
            {
                var density = field.SampleDensity(At(direction, Radius + height));
                Assert.IsGreaterThan(previous, density, $"{direction} at {height}");
                previous = density;
            }
        }
    }

    [TestMethod]
    public void DistantElevationStaysCloseToTheGround()
    {
        var random = new Random(4);
        foreach (var field in Fields().Where(field => field.Landscape?.Shape != Narrow))
        {
            double worst = 0, sum = 0;
            for (var i = 0; i < 2000; i++)
            {
                var vertex = At(Direction(random), Radius);
                var ground = field.SampleLandform(vertex).Elevation / (double)PlanetDensityField.UnitsPerCell;
                var difference = Math.Abs(ground - field.SampleDistantElevation(vertex));
                worst = Math.Max(worst, difference);
                sum += difference;
            }
            Console.WriteLine($"mean {sum / 2000:F3}, worst {worst:F3}");
            Assert.IsTrue(sum / 2000 < .25 && worst < 4, $"mean {sum / 2000}, worst {worst}");
        }
    }

    [TestMethod]
    public void DistantElevationOfNarrowMountainsSeldomLeavesTheGround()
    {
        foreach (var seed in new ulong[] { 42, 7 })
        foreach (var shape in new[] { Narrow with { GullyDepthCells = 0, LedgeHeightCells = 0 }, Narrow })
        {
            var field = Field(seed, shape);
            var random = new Random(1);
            int places = 0, far = 0;
            double worst = 0;
            while (places < 3000)
            {
                var direction = Direction(random);
                if (field.SampleLandscape(At(direction, Radius)).Mountain < .5f)
                    continue;
                places++;
                var vertex = Surface(field, direction);
                var difference = Math.Abs(field.SampleLandform(vertex).Elevation / (double)PlanetDensityField.UnitsPerCell - field.SampleDistantElevation(vertex));
                worst = Math.Max(worst, difference);
                far += difference > 4 ? 1 : 0;
            }
            Console.WriteLine($"{seed}: {far} of {places} places differ by more than 4 cells, worst {worst:F1}");
            Assert.IsLessThan(places / 100, far);
        }
    }

    [TestMethod]
    public void DistantSlopesFollowTheTrianglesInSpiteOfChannels()
    {
        var smooth = Narrow with { GullyDepthCells = 0, LedgeHeightCells = 0 };
        var random = new Random(1);
        double before = 0, after = 0;
        for (var places = 0; places < 3;)
        {
            var direction = Direction(random);
            if (Field(42, smooth).SampleLandscape(At(direction, Radius)).Mountain < .9f)
                continue;
            places++;
            before += Turn(Field(42, smooth), direction) / 3;
            after += Turn(Field(42, Narrow), direction) / 3;
        }
        Console.WriteLine($"Normals turn {before:F2} degrees away from the triangles, with channels {after:F2}");
        Assert.IsLessThan(1.05 * before, after);

        // Mean angle between the normal of a vertex and the triangles around it.
        static double Turn(PlanetDensityField field, (double X, double Y, double Z) direction)
        {
            var place = Surface(field, direction);
            var length = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
            var selection = VolumeStreamingSelection.Select(field.Descriptor, new(place.X, place.Y, place.Z), new(direction.Y / length, -direction.X / length, 0));
            var around = new Dictionary<Vector3, (Vector3 Area, Vector3 Normal)>();
            foreach (ref readonly var triangle in PlanetDistantTerrain.Build(field, selection, 1000).Mesh.Triangles)
            {
                var area = Vector3.Cross(triangle.B.Position - triangle.A.Position, triangle.C.Position - triangle.A.Position);
                area *= MathF.Sign(Vector3.Dot(area, triangle.A.Normal));
                foreach (var vertex in new[] { triangle.A, triangle.B, triangle.C })
                    around[vertex.Position] = (around.GetValueOrDefault(vertex.Position).Area + area, vertex.Normal);
            }
            return around.Values.Average(static pair => double.RadiansToDegrees(Math.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(pair.Area), pair.Normal), -1f, 1f))));
        }
    }

    [TestMethod]
    public void TakingTurnsBetweenLandscapesChangesNoSample()
    {
        PlanetDensityField first = Field(42, Eroded), second = Field(43, Eroded);
        var random = new Random(603);
        // Places close together, so that both landscapes ask for the same cells of their noises.
        var places = Enumerable.Range(0, 40).Select(_ => At(Direction(random), Radius))
            .SelectMany(static place => Enumerable.Range(0, 10).Select(step => place with { X = place.X + step })).ToArray();
        var turns = places.Select(place => (first.SampleDistantElevation(place), second.SampleDistantElevation(place))).ToArray();
        var alone = places.Select(first.SampleDistantElevation).ToArray().Zip(places.Select(second.SampleDistantElevation).ToArray()).ToArray();
        CollectionAssert.AreEqual(alone, turns);
        Assert.IsTrue(turns.Any(static pair => pair.Item1 != pair.Item2));
    }

    [TestMethod]
    public void RoughDistantGroundGetsSmallerCellsUpToTheLimit()
    {
        var random = new Random(1);
        double plainError = 0, fineError = 0;
        for (var places = 0; places < 3;)
        {
            (double X, double Y, double Z) direction = Direction(random);
            var field = Field(42, Narrow);
            if (field.SampleLandscape(At(direction, Radius)).Mountain < .9f)
                continue;
            places++;
            var place = Surface(field, direction);
            var length = Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y);
            var selection = VolumeStreamingSelection.Select(field.Descriptor, new(place.X, place.Y, place.Z), new(direction.Y / length, -direction.X / length, 0));
            var plain = PlanetDistantTerrain.Build(field, selection, 1000).Mesh;
            CollectionAssert.AreEqual(plain.Triangles.ToArray(), PlanetDistantTerrain.Build(field, selection, 1000, 1).Mesh.Triangles.ToArray(),
                "A small limit must give the plain sheet.");
            var edges = Edges(plain);
            var open = edges.Count(static edge => edge.Value == 1);
            var all = PlanetDistantTerrain.Build(field, selection, 1000, int.MaxValue).Mesh.Triangles.Length;
            foreach (var limit in new[] { (2 * plain.Triangles.Length + all) / 3, (plain.Triangles.Length + 2 * all) / 3, all })
            {
                var mesh = PlanetDistantTerrain.Build(field, selection, 1000, limit).Mesh;
                Assert.IsLessThanOrEqualTo(limit, mesh.Triangles.Length);
                Assert.IsGreaterThan(limit - 16, mesh.Triangles.Length, "The sheet leaves triangles unused.");
                var used = Edges(mesh);
                Assert.IsTrue(used.Values.All(static uses => uses is 1 or 2));
                // Only the rim and the window have open edges. A halved cell at the rim has three of them instead of one or two.
                var rim = used.Where(static edge => edge.Value == 1).Select(static edge => edge.Key).ToArray();
                Assert.IsGreaterThanOrEqualTo(open, rim.Length);
                var center = new Vector3(selection.Width * PlanetDescriptor.BrickEdge / 2f);
                foreach (var (a, b) in rim)
                    Assert.IsTrue(edges.ContainsKey((a, b)) || Vector3.Distance((a + b) / 2, center) > 950, $"Gap at {a} {b}.");
                foreach (ref readonly var triangle in mesh.Triangles)
                {
                    var face = Vector3.Cross(triangle.B.Position - triangle.A.Position, triangle.C.Position - triangle.A.Position);
                    Assert.IsGreaterThan(0f, Vector3.Dot(face, new((float)direction.X, (float)direction.Y, (float)direction.Z)), "Triangles face outward.");
                }
                if (limit == all) fineError += Error(field, mesh) / 3;
            }
            plainError += Error(field, plain) / 3;
            Console.WriteLine($"{plain.Triangles.Length} triangles, at most {all}");
        }
        Console.WriteLine($"Middles of triangles lie {plainError:F2} cells off the ground, with halved cells {fineError:F2}");
        Assert.IsLessThan(.7 * plainError, fineError);

        static Dictionary<(Vector3, Vector3), int> Edges(PlanetVolumeMesh mesh)
        {
            var edges = new Dictionary<(Vector3, Vector3), int>();
            foreach (ref readonly var triangle in mesh.Triangles)
            {
                Count(triangle.A.Position, triangle.B.Position);
                Count(triangle.B.Position, triangle.C.Position);
                Count(triangle.C.Position, triangle.A.Position);
            }
            return edges;

            void Count(Vector3 a, Vector3 b)
            {
                var key = (a.X, a.Y, a.Z).CompareTo((b.X, b.Y, b.Z)) < 0 ? (a, b) : (b, a);
                edges[key] = edges.GetValueOrDefault(key) + 1;
            }
        }

        // Mean distance from the ground below the middles of the triangles, by area.
        static double Error(PlanetDensityField field, PlanetVolumeMesh mesh)
        {
            double sum = 0, total = 0;
            foreach (ref readonly var triangle in mesh.Triangles)
            {
                var middle = (triangle.A.Position + triangle.B.Position + triangle.C.Position) / 3;
                double x = mesh.Origin.X + (double)middle.X, y = mesh.Origin.Y + (double)middle.Y, z = mesh.Origin.Z + (double)middle.Z;
                var area = Vector3.Cross(triangle.B.Position - triangle.A.Position, triangle.C.Position - triangle.A.Position).Length();
                sum += area * Math.Abs(Math.Sqrt(x * x + y * y + z * z) - Radius - field.SampleDistantElevation(
                    new((long)Math.Round(x), (long)Math.Round(y), (long)Math.Round(z))));
                total += area;
            }
            return sum / total;
        }
    }

    [TestMethod]
    public void ParallelReorderedJobsRepeatTheSerialBricks()
    {
        var keys = SurfaceBricks(Field(42)).ToArray();
        var serial = keys.Select(key => Hash(Field(42), key)).ToArray();
        var shared = Field(42);
        var parallel = new string[keys.Length];
        Parallel.For(0, keys.Length, i => parallel[keys.Length - 1 - i] = Hash(shared, keys[keys.Length - 1 - i]));
        CollectionAssert.AreEqual(serial, parallel);
    }

    [TestMethod]
    public void WarmQueriesDoNotAllocate()
    {
        var field = Field(42);
        var vertex = Surface(field, (.3, .8, .5));
        var sum = Query();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 1000; i++)
            sum += Query();
        Assert.AreEqual(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.AreNotEqual(0, sum);

        long Query() => field.SampleDensity(vertex) + field.SampleMaterial(vertex) + field.SampleLandform(vertex).Elevation +
            (long)field.SampleLandscape(vertex).Height + (long)field.SampleDistantElevation(vertex) +
            field.GetLocalDensityInterval(vertex, new(vertex.X + 32, vertex.Y + 32, vertex.Z + 32)).Minimum;
    }

    [TestMethod]
    public void RecipeIdentityCoversEveryValueAndRefusesOthers()
    {
        var recipe = Recipe(Reference);
        var others = new[]
        {
            Recipe(Reference with { ContinentScaleCells = 6143 }), Recipe(Reference with { RangeScaleCells = 3071 }),
            Recipe(Reference with { RidgeScaleCells = 641 }), Recipe(Reference with { HillScaleCells = 321 }),
            Recipe(Reference with { SeaPermille = 521 }), Recipe(Reference with { MountainPermille = 351 }),
            Recipe(Reference with { SeaDepthCells = 61 }), Recipe(Reference with { PlainHeightCells = 21 }),
            Recipe(Reference with { HillHeightCells = 13 }), Recipe(Reference with { MountainHeightCells = 126 }),
            Recipe(Reference with { DetailHeightCells = 2 }), new(Reference, 96, 7, 19), new(Reference, 48, 8, 19), new(Reference, 48, 7, 18),
            Recipe(Rivers), Recipe(Rivers with { RiverScaleCells = 2561 }), Recipe(Rivers with { RiverWidthCells = 113 }),
            Recipe(Rivers with { RiverDepthCells = 11 }),
            Recipe(Lakes), Recipe(Lakes with { LakeScaleCells = 641 }), Recipe(Lakes with { LakeWidthCells = 159 }), Recipe(Lakes with { LakeDepthCells = 15 }),
            Recipe(Lakes with { RiverScaleCells = 0, RiverWidthCells = 0, RiverDepthCells = 0 }),
            Recipe(Eroded), Recipe(Eroded with { GullyDepthCells = 23 }), Recipe(Eroded with { LedgeHeightCells = 15 }),
            Recipe(Eroded with { GullyDepthCells = 0 }), Recipe(Eroded with { LedgeHeightCells = 0 }),
            Recipe(Reference with { GullyDepthCells = 24, LedgeHeightCells = 16 }),
        };
        Assert.HasCount(others.Length + 1, others.Append(recipe).Select(value => value.ParameterSha256).ToHashSet());
        foreach (var other in others)
            Assert.ThrowsExactly<ArgumentException>(() => new PlanetDensityField(Describe(42, recipe.ParameterSha256, Radius), other));
        Assert.ThrowsExactly<ArgumentException>(() => new PlanetDensityField(new PlanetDescriptor(World, Planet, 42, 1, 1, 1,
            recipe.ParameterSha256, Radius), recipe));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Recipe(Reference with { DetailHeightCells = 5 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Recipe(Reference with { SeaPermille = 951 }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PlanetLandscapeRecipe(Reference, 50, 7, 19));
        foreach (var rivers in new[] { Rivers with { RiverScaleCells = 1023 }, Rivers with { RiverWidthCells = 95 },
            Rivers with { RiverWidthCells = 321 }, Rivers with { RiverDepthCells = 3 }, Rivers with { RiverDepthCells = 73 } })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Recipe(rivers));
        foreach (var lakes in new[] { Lakes with { LakeScaleCells = 383 }, Lakes with { LakeWidthCells = 95 },
            Lakes with { LakeWidthCells = 161 }, Lakes with { LakeDepthCells = 3 }, Lakes with { LakeDepthCells = 41 } })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Recipe(lakes));
        foreach (var eroded in new[] { Eroded with { GullyDepthCells = -1 }, Eroded with { GullyDepthCells = 33 },
            Eroded with { LedgeHeightCells = 5 }, Eroded with { LedgeHeightCells = 49 } })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => Recipe(eroded));
        Assert.ThrowsExactly<ArgumentException>(() => Recipe(Rivers with { LakeWidthCells = 160 }));
        Assert.ThrowsExactly<ArgumentException>(() => Recipe(Reference with { RiverWidthCells = 112 }));
        Assert.ThrowsExactly<InvalidOperationException>(() => new PlanetDensityField(new PlanetDescriptor(World, Planet, 42, 1, 1, 1,
            recipe.Envelope.ParameterSha256, Radius), recipe.Envelope).SampleLandscape(default));
    }

    // Saved worlds depend on these values. A change needs a new generator version.
    [TestMethod]
    [DataRow(42UL, "b502208036cd996f4cb3ec69bfd305585e9cb1c00d883a7c79e70564bb564e6c")]
    [DataRow(20261111UL, "784c10a3a3531f103d1ea4d186389f98c1b244f80e19d8583b872f4b34d2c3f5")]
    [DataRow(ulong.MaxValue, "5ef9d574efda9eaf7d3c05cf278f0ff79bbc28bb4809c9ab40eefeddd9483279")]
    public void GroundOfTheReferenceRecipeIsFrozen(ulong seed, string expected)
    {
        var field = Field(seed);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var key in SurfaceBricks(field))
            hash.AppendData(Convert.FromHexString(Hash(field, key)));
        var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
        Assert.AreEqual(expected, actual);
    }

    [TestMethod]
    [DataRow(42UL, "e3bb469024776fc8a8282da339fc956794b74dc7fdf9a2791c0fa567636fda34")]
    [DataRow(7UL, "3219963844bb1d001ea838bc67863466b8409fab04b99c535eaf289ff2f2d477")]
    public void GroundOfTheErodedRecipeIsFrozen(ulong seed, string expected)
    {
        var field = Field(seed, Eroded);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var key in SurfaceBricks(field))
            hash.AppendData(Convert.FromHexString(Hash(field, key)));
        var actual = Convert.ToHexStringLower(hash.GetHashAndReset());
        Assert.AreEqual(expected, actual);
    }

    [TestMethod]
    public void ErosionShapesMountainsAndLeavesTheRest()
    {
        // Without lakes, because other slopes have lakes at other places.
        var shape = Rivers with { GullyDepthCells = Eroded.GullyDepthCells, LedgeHeightCells = Eroded.LedgeHeightCells };
        foreach (var seed in Seeds)
        {
            PlanetDensityField eroded = Field(seed, shape), smooth = Field(seed, Rivers);
            var random = new Random(6);
            int mountains = 0, changed = 0;
            double before = 0, after = 0, highest = 0, old = 0;
            for (var i = 0; i < 12_000; i++)
            {
                var direction = Direction(random);
                var place = At(direction, Radius);
                var landscape = smooth.SampleLandscape(place);
                double a = Ground(smooth, direction), b = Ground(eroded, direction);
                if (landscape.Mountain == 0)
                {
                    Assert.AreEqual(a, b, $"{seed} {place}");
                    continue;
                }
                Assert.IsLessThan(Eroded.GullyDepthCells + 2.5, Math.Abs(a - b), $"{seed} {place}");
                old = Math.Max(old, a);
                highest = Math.Max(highest, b);
                if (landscape.Mountain < .5f)
                    continue;
                mountains++;
                changed += Math.Abs(a - b) > 1 ? 1 : 0;
                before += Bend(smooth, direction, a);
                after += Bend(eroded, direction, b);
            }
            Console.WriteLine($"{seed}: {mountains} places, {100.0 * changed / mountains:F0} % changed, bend {before / mountains:F2} to {after / mountains:F2}, highest {old:F0} to {highest:F0}");
            Assert.IsGreaterThan(1.3 * before, after);
            Assert.IsGreaterThan(.9 * old, highest);
        }

        static double Ground(PlanetDensityField field, (double X, double Y, double Z) direction) =>
            field.SampleLandform(At(direction, Radius)).Elevation / (double)PlanetDensityField.UnitsPerCell;

        // Height of a place against the mean of two others 16 cells beside it.
        static double Bend(PlanetDensityField field, (double X, double Y, double Z) direction, double height)
        {
            var (x, y, z) = direction;
            var length = Math.Sqrt(x * x + y * y + z * z);
            var side = Math.Abs(y) < .7 * length ? (-z, 0d, x) : (0d, z, -y);
            var scale = 16d / Radius * length / Math.Sqrt(side.Item1 * side.Item1 + side.Item2 * side.Item2 + side.Item3 * side.Item3);
            var (sx, sy, sz) = (side.Item1 * scale, side.Item2 * scale, side.Item3 * scale);
            return Math.Abs(height - (Ground(field, (x + sx, y + sy, z + sz)) + Ground(field, (x - sx, y - sy, z - sz))) / 2);
        }
    }

    private static readonly PlanetLandscapeShape Small = new()
    {
        ContinentScaleCells = 256, RangeScaleCells = 256, RidgeScaleCells = 256, HillScaleCells = 64, SeaPermille = 500,
        MountainPermille = 500, SeaDepthCells = 10, PlainHeightCells = 5, HillHeightCells = 4, MountainHeightCells = 20, DetailHeightCells = 1,
    };

    internal static readonly PlanetLandscapeShape Rivers = Reference with
        { RiverScaleCells = 2560, RiverWidthCells = 112, RiverDepthCells = 10 };

    internal static readonly PlanetLandscapeShape Lakes = Rivers with
        { LakeScaleCells = 640, LakeWidthCells = 160, LakeDepthCells = 14 };

    internal static readonly PlanetLandscapeShape Eroded = Lakes with { GullyDepthCells = 24, LedgeHeightCells = 16 };

    // Mountains half as wide, and so twice as steep.
    private static readonly PlanetLandscapeShape Narrow = Eroded with { RidgeScaleCells = 300 };

    private static IEnumerable<PlanetDensityField> Fields() =>
        Seeds.Select(seed => Field(seed)).Append(Field(42, Rivers)).Append(Field(42, Lakes)).Append(Field(42, Eroded)).Append(Field(42, Narrow));

    internal static PlanetLandscapeRecipe Recipe(PlanetLandscapeShape shape) => new(shape, 48, 7, 19);

    internal static PlanetDensityField Field(ulong seed, PlanetLandscapeShape? shape = null, double radius = Radius)
    {
        var recipe = Recipe(shape ?? Reference);
        return PlanetTerrainGenerator.CreateLandscape(Describe(seed, recipe.ParameterSha256, radius), recipe);
    }

    private static PlanetDescriptor Describe(ulong seed, string digest, double radius) =>
        new(World, Planet, seed, PlanetDensityField.LandscapeGeneratorVersion, 1, 1, digest, radius);

    // Ground on the faces, on edges and corners of the cube, and in places without symmetry.
    private static IEnumerable<LatticeBrick> SurfaceBricks(PlanetDensityField field)
    {
        foreach (var direction in new (double, double, double)[]
        {
            (0, 1, 0), (1, 0, 0), (0, 0, -1), (1, 1, 0), (-1, 0, 1), (1, 1, 1), (-1, 1, -1), (.3, .8, .5), (-.7, -.2, .6),
        })
        {
            var ground = Surface(field, direction);
            yield return new(ground.X >> 5, ground.Y >> 5, ground.Z >> 5);
        }
        // The highest mountain of a fixed set of places, because the places above may all lie in plains and seas.
        var random = new Random(9);
        var peak = Enumerable.Range(0, 500).Select(_ => Direction(random)).MaxBy(d => field.SampleLandscape(At(d, Radius)).Mountain);
        var top = Surface(field, peak);
        yield return new(top.X >> 5, top.Y >> 5, top.Z >> 5);
    }

    internal static LatticeCoordinate Surface(PlanetDensityField field, (double X, double Y, double Z) direction) =>
        At(direction, field.Descriptor.RadiusMeters + field.SampleDistantElevation(At(direction, field.Descriptor.RadiusMeters)));

    internal static LatticeCoordinate At((double X, double Y, double Z) direction, double radius)
    {
        var scale = radius / Math.Sqrt(direction.X * direction.X + direction.Y * direction.Y + direction.Z * direction.Z);
        return new((long)Math.Round(direction.X * scale), (long)Math.Round(direction.Y * scale), (long)Math.Round(direction.Z * scale));
    }

    internal static (double, double, double) Direction(Random random)
    {
        while (true)
        {
            double x = random.NextDouble() * 2 - 1, y = random.NextDouble() * 2 - 1, z = random.NextDouble() * 2 - 1;
            if (x * x + y * y + z * z is > .01 and < 1)
                return (x, y, z);
        }
    }

    internal static string Hash(PlanetDensityField field, LatticeBrick key)
    {
        using var lease = Generate(new PlanetBrickStore(field, PlanetBrickStore.BrickPayloadBytes, 1), key);
        var bytes = new byte[8 * 33 * 33 * 33 + 2 * 32 * 32 * 32];
        var at = 0;
        for (var z = 0; z <= 32; z++)
        for (var y = 0; y <= 32; y++)
        for (var x = 0; x <= 32; x++, at += 8)
            BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(at), lease.ReadDensity(x, y, z));
        for (var z = 0; z < 32; z++)
        for (var y = 0; y < 32; y++)
        for (var x = 0; x < 32; x++, at += 2)
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), lease.ReadMaterial(x, y, z));
        return Convert.ToHexStringLower(SHA256.HashData(bytes));
    }

    internal static PlanetBrickStore.BrickLease Generate(PlanetBrickStore store, LatticeBrick key)
    {
        Assert.IsTrue(store.TryGenerate(key));
        return store.TryAcquire(key)!;
    }
}
