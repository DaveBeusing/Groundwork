using System.Numerics;
using System.Runtime.CompilerServices;
using static Groundwork.Rendering.D3D12.Tests.PropWindPlant;

namespace Groundwork.Rendering.D3D12.Tests;

// The CPU reference of the wind in plants (#617). WarpPropMaterialWind tests compare it with the shader.
public sealed partial class PropMaterialPlanTests
{
    private static readonly PropModel WindModel = new(1, 1, 5, 400, 40, 50);
    private static readonly Plant WindTree = Create();

    private static Vector3[] MovedTree(in RenderWind wind, Vector3 place = default, PropPoint origin = default) =>
        Moved(WindTree, wind, WindModel, default, origin, default, place, Quaternion.Identity);

    [TestMethod]
    public void PropWindConstantsMatchTheShaderLayout() => Assert.AreEqual(PropWind.ConstantBytes, Unsafe.SizeOf<PropWindConstants>());

    [TestMethod]
    public void PropWindKeepsTheLengthOfEveryPart()
    {
        var rest = WindTree.Mesh.Positions;
        float leafError = 0, branchError = 0, swing = 0, flutter = 0;
        for (var step = 0; step < 200; step++)
        {
            var moved = MovedTree(Storm with { Seconds = step * .37, TravelMeters = new(step * 3, 0, 0) });
            for (var first = 0; first < moved.Length; first += 3)
            {
                // Each triangle is a rigid leaf or a rigid stretch of a branch. The trunk bends instead.
                if (WindTree.Vertices[first].BranchFlexibility == 0) continue;
                for (var side = 0; side < 3; side++)
                    leafError = MathF.Max(leafError, MathF.Abs(Vector3.Distance(moved[first + side], moved[first + (side + 1) % 3]) -
                        Vector3.Distance(rest[first + side], rest[first + (side + 1) % 3])));
            }
            // The first corner of a leaf is its root, so the roots of a branch keep their distance to each other.
            for (var branch = 180; branch < moved.Length; branch += 21)
            {
                branchError = MathF.Max(branchError, MathF.Abs(Vector3.Distance(moved[branch + 3], moved[branch + 18]) -
                    Vector3.Distance(rest[branch + 3], rest[branch + 18])));
                swing = MathF.Max(swing, Vector3.Distance(moved[branch + 2], rest[branch + 2]));
                flutter = MathF.Max(flutter, Vector3.Distance(moved[branch + 20] - moved[branch + 18], rest[branch + 20] - rest[branch + 18]));
            }
        }
        Assert.IsLessThan(1e-4f, leafError);
        Assert.IsLessThan(1e-4f, branchError);
        Assert.IsGreaterThan(.3f, swing);
        Assert.IsGreaterThan(.15f, flutter);
    }

    [TestMethod]
    public void PropWindBendsTheTrunkAsAnArcOfTheSameLength()
    {
        const int parts = 64;
        var line = Enumerable.Range(0, parts + 1).Select(static index => new Vector3(0, index * 20f / parts, 0)).ToArray();
        var mesh = RenderMesh.Create(line, [0, 1, 2]);
        var plant = new Plant(mesh, line.Select(PropWindVertex.Trunk).ToArray());
        var weights = PropWindWeights.Create(mesh, plant.Vertices, new(PropWindBend.Maximum, 0, 0));
        float largest = 0;
        for (var step = 0; step < 200; step++)
        {
            var constants = PropWind.Constants(Storm with { Seconds = step * 1.7 }, weights, WindModel, default, default);
            var moved = Enumerable.Range(0, line.Length)
                .Select(vertex => PropWind.Bend(constants, weights, vertex, default, default, Quaternion.Identity)).ToArray();
            Assert.AreEqual(Vector3.Zero, moved[0], "The foot stays in the ground.");
            var length = 0f;
            for (var part = 0; part < parts; part++) length += Vector3.Distance(moved[part], moved[part + 1]);
            Assert.AreEqual(20, length, 2e-3f);
            // The trunk leans with the wind.
            Assert.IsGreaterThan(0f, Vector3.Dot(moved[parts], Storm.Direction));
            largest = MathF.Max(largest, Vector3.Distance(moved[parts], line[parts]));
        }
        Assert.IsGreaterThan(5f, largest);
    }

    [TestMethod]
    public void PropWindRadiusHoldsForAnyWeights()
    {
        var random = new Random(9);
        for (var plant = 0; plant < 300; plant++)
        {
            var positions = Enumerable.Range(0, 9).Select(_ => Place()).ToArray();
            positions[0].Y = .5f;
            var extent = positions.Max(static place => MathF.Max(MathF.Abs(place.X), MathF.Max(MathF.Abs(place.Y), MathF.Abs(place.Z))));
            var height = positions.Max(static place => place.Y);
            var vertices = positions.Select(position => new PropWindVertex(Vector3.Min(Place() * extent, new(extent, height, extent)), Vector3.Normalize(Place() + new Vector3(0, .01f, 0)),
                random.Next(3) == 0 ? 0 : random.NextSingle(), Place() * extent)).ToArray();
            var mesh = RenderMesh.Create(positions, [0, 1, 2, 3, 4, 5, 6, 7, 8]);
            var weights = PropWindWeights.Create(mesh, vertices, new(.8f * random.NextSingle(), .8f * random.NextSingle(), .8f * random.NextSingle()));
            for (var step = 0; step < 50; step++)
            {
                var wind = Storm with { Seconds = random.NextDouble() * 1e5, TravelMeters = new(random.NextDouble() * 1e5, 0, 0) };
                var constants = PropWind.Constants(wind, weights, WindModel, default, default);
                for (var vertex = 0; vertex < positions.Length; vertex++)
                    Assert.IsLessThanOrEqualTo(weights.Radius,
                        PropWind.Bend(constants, weights, vertex, default, default, Quaternion.CreateFromAxisAngle(Vector3.UnitY, step)).Length());
            }
        }

        Vector3 Place() => new(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1);
    }

    [TestMethod]
    public void PropWindNeverLeavesTheRadiusOfTheWeights()
    {
        var random = new Random(3);
        float farthest = 0;
        for (var step = 0; step < 400; step++)
        {
            var direction = Vector3.Normalize(new(random.NextSingle() - .5f, random.NextSingle() - .5f, random.NextSingle() - .5f));
            var rotation = Quaternion.Normalize(new(random.NextSingle() - .5f, random.NextSingle() - .5f, random.NextSingle() - .5f, random.NextSingle() - .5f));
            foreach (var place in Moved(WindTree, Storm with { Direction = direction, Seconds = random.NextDouble() * 1e6, TravelMeters = new(random.NextDouble() * 1e6, 0, 0) },
                WindModel, default, default, default, new(random.NextSingle() * 20, 0, 0), rotation))
                farthest = MathF.Max(farthest, place.Length());
        }
        Assert.IsLessThanOrEqualTo(WindTree.Weights.Radius, farthest);
        // All layers rarely reach their largest turn together, so the bound is a little wider than what happens.
        Assert.IsLessThan(farthest * 1.2f, WindTree.Weights.Radius);
        Assert.IsGreaterThan(WindTree.Mesh.Positions.ToArray().Max(static place => place.Length()), WindTree.Weights.Radius);
    }

    [TestMethod]
    public void PropWindOfNoStrengthIsExactlyRest() =>
        CollectionAssert.AreEqual(WindTree.Mesh.Positions.ToArray(), MovedTree(Storm with { Strength = 0 }));

    [TestMethod]
    public void PropWindDoesNotDependOnTheLocalOrigin()
    {
        // A place on a planet with a radius of 6000 km.
        PropPoint cell = new(6_000_000.25, 12_345.5, -2_000.75), eye = new(6_000_000, 12_347, -1_990);
        var first = Moved(WindTree, Storm, WindModel, eye, cell, cell, new(3, 0, 4), Quaternion.Identity);
        var second = Moved(WindTree, Storm, WindModel, eye, new(6_000_512, 12_000, -2_500), cell, new(3, 0, 4), Quaternion.Identity);
        for (var vertex = 0; vertex < first.Length; vertex++)
            Assert.IsLessThan(1e-4f, Vector3.Distance(first[vertex], second[vertex]));
    }

    [TestMethod]
    public void PropWindGustsTravelWithTheAir()
    {
        static float Lean(Vector3 cell, double travel) => Vector3.Distance(default, Moved(WindTree, Storm with { TravelMeters = new(travel, 0, 0) },
            WindModel with { NearEnter = 1e6f, NearExit = 1e6f }, default, default, new(cell.X, 0, 0), default, Quaternion.Identity)[179] - WindTree.Mesh.Positions[179]);
        float least = float.MaxValue, most = 0;
        for (var place = 0; place < 400; place += 5)
        {
            var lean = Lean(new(place, 0, 0), 0);
            (least, most) = (MathF.Min(least, lean), MathF.Max(most, lean));
            Assert.AreEqual(lean, Lean(new(place + 25, 0, 0), 25), 1e-4f, "The gust of this place is there 25 m later.");
        }
        Assert.IsGreaterThan(least * 1.8f, most, "Some plants stand in a gust and others do not.");
    }

    [TestMethod]
    public void PropWindGustIsTheOneThatBendsThePlants()
    {
        // Only the trunk bends, and its angle is a fixed share of the strength at the place of the plant.
        var mesh = RenderMesh.Create([default, new(0, 10, 0), new(0, 5, 0)], [0, 1, 2]);
        var weights = PropWindWeights.Create(mesh, mesh.Positions.ToArray().Select(PropWindVertex.Trunk).ToArray(), new(.01f, 0, 0));
        // All places have the same local translation and with it the same swing.
        var model = WindModel with { NearEnter = 1e6f, NearExit = 1e6f };
        float Lean(PropPoint place, double travel) => PropWind.Bend(
            PropWind.Constants(Storm with { TravelMeters = new(travel, 3, -7) }, weights, model, new(6_000_000, 0, 0), new(6_000_000, 0, 0)), weights, 1,
            default, new((float)(place.X - 6_000_000), (float)place.Y, (float)place.Z), Quaternion.Identity).X;
        float least = 1, most = 0, scale = 0;
        for (var step = 0; step < 400; step++)
        {
            PropPoint place = new(6_000_000 + step * 3, step % 7, step * -2);
            var gust = (Storm with { TravelMeters = new(step * .5, 3, -7) }).Gust(place);
            var bend = Lean(place, step * .5) / (.25f + .75f * gust);
            scale = step == 0 ? bend : scale;
            Assert.AreEqual(scale, bend, MathF.Abs(scale) * 2e-3f);
            (least, most) = (MathF.Min(least, gust), MathF.Max(most, gust));
        }
        Assert.IsGreaterThanOrEqualTo(0, least);
        Assert.IsLessThanOrEqualTo(1, most);
        Assert.IsGreaterThan(.6f, most - least);
    }

    [TestMethod]
    public void PropWindMovesSmoothlyAndRestsBeforeTheFarMesh()
    {
        var before = MovedTree(Storm);
        for (var frame = 1; frame <= 600; frame++)
        {
            var time = frame / 60.0;
            var now = MovedTree(Storm with { Seconds = Storm.Seconds + time, TravelMeters = new(40 + 12 * time, 0, 30) });
            for (var vertex = 0; vertex < now.Length; vertex++)
                Assert.IsLessThan(.12f, Vector3.Distance(before[vertex], now[vertex]));
            before = now;
        }

        // The far mesh is never shown closer than NearEnter.
        CollectionAssert.AreEqual(WindTree.Mesh.Positions.ToArray(), MovedTree(Storm, new(WindModel.NearEnter, 0, 0)));
        var last = 0f;
        for (var distance = WindModel.NearEnter; distance > WindModel.NearEnter * (1 - PropWind.FadeShare); distance -= .25f)
        {
            // The same plant, seen from another place.
            var shift = Vector3.Distance(Moved(WindTree, Storm, WindModel, new(distance, 0, 0), default, default, default, Quaternion.Identity)[179], WindTree.Mesh.Positions[179]);
            Assert.IsGreaterThanOrEqualTo(last, shift);
            Assert.IsLessThan(last + .05f, shift);
            last = shift;
        }
    }

    [TestMethod]
    public void PropWindAsksForShadowMapsOnlyWhereAPlantMoves()
    {
        double near = Tree.NearEnter;
        var owner = Owner([new(0, 0, 0)], [Place(0, 0, 0, 0)]);
        Assert.IsTrue(owner.HasSwayingShadowCaster(default, default, Column, new(1, 0)));
        Assert.IsTrue(owner.HasSwayingShadowCaster(new(0, near - .1, 0), default, Column, new(1, 0)));
        Assert.IsFalse(owner.HasSwayingShadowCaster(new(0, near + .1, 0), default, Column, new(1, 0)), "Plants beyond NearEnter stand still.");
        Assert.IsFalse(owner.HasSwayingShadowCaster(default, default, Column, new(2, 0)), "The other model is not here.");
        Assert.IsFalse(owner.HasSwayingShadowCaster(default, default, Column with { CenterX = 40 }, new(1, 0)), "The light of this map does not reach the plant.");
    }

    [TestMethod]
    public void PropWindWaveStaysWithinOne()
    {
        for (var phase = -3f; phase < 3; phase += .0007f)
            Assert.IsLessThanOrEqualTo(1f, MathF.Abs(PropWind.Wave(new(phase)).X));
        Assert.AreEqual(1, PropWind.Wave(default).X);
        Assert.AreEqual(-1, PropWind.Wave(new(.5f)).X);
    }

    [TestMethod]
    public void PropWindWeightsRejectWrongValues()
    {
        // A wide and low plant, where a root can be inside of the extent of the mesh and still above it.
        var mesh = RenderMesh.Create(WindTree.Mesh.Positions.ToArray().Select(static place => place * new Vector3(1, .1f, 1)).ToArray(), WindTree.Mesh.Indices);
        var height = mesh.Positions.ToArray().Max(static place => place.Y);
        var still = mesh.Positions.ToArray().Select(PropWindVertex.Trunk).ToArray();
        Assert.ThrowsExactly<ArgumentException>(() => PropWindWeights.Create(mesh, still.AsSpan(1), Bend));
        PropWindWeights.Create(mesh, [new(new(0, height, 0), Vector3.UnitX, 1, default), .. still.AsSpan(1)], Bend);
        foreach (var bend in new PropWindBend[] { new(-.1f, 0, 0), new(0, .9f, 0), new(0, 0, float.NaN) })
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => PropWindWeights.Create(mesh, still, bend));
        foreach (var wrong in new PropWindVertex[] { new(default, Vector3.UnitX, 1.1f, default), new(default, Vector3.UnitX, float.NaN, default),
            new(default, default, 1, default), new(new(0, 90, 0), Vector3.UnitX, 1, default), new(new(0, height + .01f, 0), Vector3.UnitX, 1, default),
            new(default, Vector3.UnitX, 1, new(float.NaN)) })
            Assert.ThrowsExactly<ArgumentException>(() => PropWindWeights.Create(mesh, [wrong, .. still.AsSpan(1)], Bend));
        foreach (var wind in new[] { Storm with { Direction = default }, Storm with { Strength = 1.1f }, Storm with { Seconds = -1 },
            Storm with { TravelMeters = new(double.NaN, 0, 0) } })
            Assert.IsFalse(wind.IsValid);
        Assert.IsTrue(Storm.IsValid);
    }

    [TestMethod]
    public void PropWindGrowsTheModelSphereOfItsPropsOnly()
    {
        var (rest, radius) = (WindTree.Mesh.Positions.ToArray().Max(static place => place.Length()) + .001f, WindTree.Weights.Radius);
        var asset = new D3D12PropAsset(new(1, 1, rest, 90, 40, 50), WindTree.Mesh, WindTree.Mesh);
        Assert.IsGreaterThan(rest + .1f, radius);
        var still = Cells(asset);
        Assert.AreEqual((rest, default(PropModelSet)), (still.Assets[0].Model.Radius, still.WindModels));
        var moving = Cells(asset with { NearWind = WindTree.Weights });
        Assert.AreEqual((radius, PropModelSet.Of(0)), (moving.Assets[0].Model.Radius, moving.WindModels));
        Assert.AreEqual(WindTree.Mesh.Positions.Length * 16, moving.GeometryBytes - still.GeometryBytes);
        Assert.AreEqual(9, Cells(asset with { Model = asset.Model with { Radius = 9 }, NearWind = WindTree.Weights }).Assets[0].Model.Radius);

        var other = RenderMesh.Create(WindTree.Mesh.Positions, WindTree.Mesh.Indices);
        Assert.ThrowsExactly<ArgumentException>(() => Cells(asset with { Near = other, NearWind = WindTree.Weights }));
        Assert.ThrowsExactly<ArgumentException>(() => Cells(asset with { Transparent = true, NearWind = WindTree.Weights }));
        // Textures of the ground set move with the plant, a material does not.
        var attributes = WindTree.Attributes();
        var material = asset with { NearAttributes = attributes, FarAttributes = attributes, NearWind = WindTree.Weights };
        Assert.ThrowsExactly<ArgumentException>(() => Cells(material));
        Assert.AreEqual(PropModelSet.Of(0), Cells(material with { LeafSurface = 7 }).WindModels);
        Assert.AreEqual(PropModelSet.Of(0), Cells(material with { Surface = 6 }).WindModels);

        static D3D12PropCells Cells(D3D12PropAsset asset) => new(new(1, 1, 1, 1, 2), 1, 42, 1, [asset]);
    }
}
