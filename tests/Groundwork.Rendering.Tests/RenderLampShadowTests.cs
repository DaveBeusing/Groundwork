using System.Numerics;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class RenderLampShadowTests
{
    [TestMethod]
    public void TheShaderFindsThePlaceThatTheMatrixDraws()
    {
        var random = new Random(624);
        var faces = new HashSet<int>();
        for (var round = 0; round < 20_000; round++)
        {
            var shadow = RenderLampShadow.Create(new(Vector(random) * 50, Vector3.One, 12) { CastsShadow = true });
            var point = shadow.Position + Vector(random) * 6;
            var (face, texel, depth) = shadow.Find(point);
            faces.Add(face);
            var clip = Vector4.Transform(new Vector4(point, 1), shadow.Matrix(face));
            if (clip.W < 0.2f)
                continue;
            Assert.AreEqual((clip.X / clip.W * 0.5f + 0.5f) * RenderLampShadow.Edge, texel.X, 0.05f);
            Assert.AreEqual((0.5f - clip.Y / clip.W * 0.5f) * RenderLampShadow.Edge, texel.Y, 0.05f);
            Assert.AreEqual(clip.Z / clip.W, depth, 1e-4f);
            // The filter reaches one and a half texels.
            Assert.IsTrue(texel.X is >= 1.5f and <= RenderLampShadow.Edge - 1.5f && texel.Y is >= 1.5f and <= RenderLampShadow.Edge - 1.5f);
            Assert.IsTrue(shadow.Reaches(face, point, default));
            // A box reaches every face that one of its points lies in.
            Assert.IsTrue(shadow.Reaches(face, point + new Vector3(0.9f, -0.9f, 0.9f), Vector3.One));
        }
        Assert.HasCount(6, faces);

        var near = RenderLampShadow.Create(new(default, Vector3.One, 10) { ShadowStartMeters = 0.25f });
        Assert.AreEqual(0, near.Find(new(0, 0.25f, 0)).Depth, 1e-6f);
        Assert.AreEqual(1, near.Find(new(0, 10, 0)).Depth, 1e-6f);
        Assert.IsFalse(near.Reaches(2, new(0, 0.1f, 0), new(0.1f)), "The body of the lamp casts no shadow.");
        Assert.IsFalse(near.Reaches(2, new(0, 12, 0), new(1)));
        Assert.IsFalse(near.Reaches(2, new(0, -3, 0), new(1)));
        Assert.IsFalse(near.Reaches(2, new(5, 2, 0), new(1)));
    }

    /// <summary>All texels of the filter must hold the plane behind the lifted place, also beside the edges of the cube, where a
    /// wall that faces the lamp is steep for the map.</summary>
    [TestMethod]
    public void AWallDoesNotShadeItself()
    {
        var random = new Random(670);
        var shadow = RenderLampShadow.Create(new(new(3, -2, 1), Vector3.One, 20) { CastsShadow = true });
        var checkedTexels = 0;
        for (var round = 0; round < 20_000; round++)
        {
            // Every second wall lies at an edge or a corner of the cube.
            var way = Vector(random);
            if (round % 2 == 0)
                way = new(MathF.CopySign(1, way.X), MathF.CopySign(1, way.Y) * (1 - 0.01f * random.NextSingle()), round % 4 == 0 ? way.Z : MathF.CopySign(1, way.Z));
            way = Vector3.Normalize(way) * (0.5f + 15 * random.NextSingle());
            var normal = round % 3 == 0 ? -Vector3.Normalize(way) : Vector3.Normalize(Vector(random));
            if (Vector3.Dot(normal, way) > 0)
                normal = -normal;
            if (Vector3.Dot(normal, -Vector3.Normalize(way)) < 0.05f)
                continue;
            var (face, texel, _) = shadow.Find(shadow.Lift(shadow.Position + way, normal));
            Assert.IsTrue(Matrix4x4.Invert(shadow.Matrix(face), out var inverse));
            var distance = Distance(shadow.Lift(shadow.Position + way, normal), face);
            for (var y = -1; y <= 1; y++)
            for (var x = -1; x <= 1; x++)
            {
                var place = (new Vector2(MathF.Floor(texel.X) + x + 0.5f, MathF.Floor(texel.Y) + y + 0.5f) / RenderLampShadow.Edge - new Vector2(0.5f)) * new Vector2(2, -2);
                var clip = Vector4.Transform(new Vector4(place, 0.5f, 1), inverse);
                var ray = new Vector3(clip.X, clip.Y, clip.Z) / clip.W - shadow.Position;
                var along = Vector3.Dot(ray, normal);
                if (along >= 0)
                    continue; // This ray never meets the wall.
                ray *= Vector3.Dot(way, normal) / along;
                checkedTexels++;
                Assert.IsLessThanOrEqualTo(Distance(shadow.Position + ray, face) + 1e-4f * distance, distance, $"{way} {normal}");
            }
        }
        Assert.IsGreaterThan(100_000, checkedTexels);

        float Distance(Vector3 position, int face) => MathF.Abs((position - shadow.Position)[face / 2]);
    }

    [TestMethod]
    public void ConesNeedOnlyTheFacesThatTheyReach()
    {
        var random = new Random(503);
        for (var round = 0; round < 2_000; round++)
        {
            var direction = Vector3.Normalize(Vector(random));
            var degrees = 10 + 350 * random.NextSingle();
            var shadow = RenderLampShadow.Create(new(default, Vector3.One, 10) { Direction = direction, ConeDegrees = degrees });
            for (var index = 0; index < 20; index++)
            {
                var way = Vector3.Normalize(Vector(random));
                if (Vector3.Dot(way, direction) >= MathF.Cos(degrees * (MathF.PI / 360)))
                    Assert.AreNotEqual(0u, shadow.Faces >> shadow.Find(way).Face & 1);
            }
        }
        var down = RenderLampShadow.Create(new(default, Vector3.One, 10) { Direction = -Vector3.UnitY, ConeDegrees = 60 });
        Assert.AreEqual(0b001000u, down.Faces, "A narrow cone along an axis needs one face.");
        Assert.AreEqual(0b111111u, RenderLampShadow.Create(new(default, Vector3.One, 10)).Faces);
    }

    [TestMethod]
    public void LampsKeepTheirRowWhileTheyKeepTheirShadow()
    {
        var grid = new RenderLampGrid();
        RenderLamp[] lamps = [.. Enumerable.Range(0, 8).Select(index =>
            new RenderLamp(new(index - 4, 0, -10), new(index + 1), 20) { CastsShadow = index != 7, Id = (uint)index + 1 })];
        Build();
        CollectionAssert.AreEquivalent(Enumerable.Range(3, 4).ToArray(), Rows(), "The strongest four that ask for a shadow get one.");
        var before = Rows();

        // A lamp that moves and one that changes its color keep their rows.
        lamps[5] = lamps[5] with { Position = new(1, 1, -10) };
        lamps[4] = lamps[4] with { Color = new(5.5f) };
        Build();
        CollectionAssert.AreEqual(before, Rows());

        // A little stronger is not enough to take a shadow away, much stronger is. The others stay.
        lamps[2] = lamps[2] with { Color = new(5) };
        Build();
        CollectionAssert.AreEqual(before, Rows());
        lamps[2] = lamps[2] with { Color = new(50) };
        Build();
        CollectionAssert.AreEqual(before.Select(index => index == 3 ? 2 : index).ToArray(), Rows());

        // Out of the image and back again: the row still holds the map.
        before = Rows();
        var all = lamps;
        lamps = [all[6]];
        Build();
        Assert.AreEqual(1, Rows().Count(index => index >= 0));
        lamps = all;
        Build();
        CollectionAssert.AreEqual(before, Rows());

        // An image without a choice leaves it alone and reads no map.
        grid.Build(lamps, Matrix4x4.CreatePerspectiveFieldOfView(1, 1, 0.1f, 100), default, 64, 64);
        CollectionAssert.AreEqual(before, Rows());
        Assert.AreEqual(0, BitConverter.ToSingle(grid.Bytes[12..]));

        void Build()
        {
            grid.Build(lamps, Matrix4x4.CreatePerspectiveFieldOfView(1, 1, 0.1f, 100), default, 64, 64, shadows: true);
            Assert.AreEqual(1, BitConverter.ToSingle(grid.Bytes[12..]));
            for (var row = 0; row < RenderScene.MaximumLampShadows; row++)
            {
                // The table names the lamp by its place in the buffer.
                var number = BitConverter.ToInt32(grid.Bytes[(RenderLampGrid.ByteLength - 48 + row * 4)..]);
                Assert.AreEqual(grid.Shadow(row) is not null, number >= 0);
                if (number >= 0)
                    Assert.AreEqual(grid.Shadow(row)!.Value.Position.X, BitConverter.ToSingle(grid.Bytes[(1600 + number * 48)..]));
            }
        }

        int[] Rows() => [.. Enumerable.Range(0, RenderScene.MaximumLampShadows).Select(row =>
            grid.Shadow(row) is { } shadow ? Array.FindIndex(lamps, lamp => lamp.Position == shadow.Position) : -1)];
    }

    private static Vector3 Vector(Random random) =>
        new(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1);
}
