using System.Diagnostics;
using System.Numerics;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class RenderLampGridTests
{
    private const int Width = 1920, Height = 1080;

    [TestMethod]
    public void CellsGiveTheLightOfAllLamps()
    {
        var random = new Random(624);
        var grid = new RenderLampGrid();
        long lit = 0, computed = 0;
        for (var round = 0; round < 60; round++)
        {
            var (view, projection, eye) = Camera(random);
            var lamps = Enumerable.Range(0, 200).Select(_ => Lamp(random, eye)).ToArray();
            Assert.IsTrue(lamps.All(static lamp => lamp.IsValid));
            grid.Build(lamps, view * projection, eye, Width, Height);
            Assert.AreEqual(0, grid.Dropped);
            Assert.IsTrue(Matrix4x4.Invert(view * projection, out var back));
            for (var number = 0; number < 2000; number++)
            {
                // Half of the pixels lie close to a lamp, and some lie at the border between two cells.
                var pixel = new Vector2(random.Next(Width) + 0.5f, random.Next(Height) + 0.5f);
                if (number % 4 == 0)
                    pixel = new(random.Next(1, 16) * 120 + random.Next(2) - 0.5f, random.Next(1, 9) * 120 + random.Next(2) - 0.5f);
                var depth = MathF.Exp(random.NextSingle() * 8 - 2);
                var near = Vector4.Transform(new Vector4(2 * pixel.X / Width - 1, 1 - 2 * pixel.Y / Height, 0.5f, 1), back);
                var ray = new Vector3(near.X, near.Y, near.Z) / near.W - eye;
                var forward = -new Vector3(view.M13, view.M23, view.M33);
                var position = eye + ray * (depth / Vector3.Dot(ray, forward));
                var normal = Direction(random);
                var all = grid.LightOfAll(position, normal);
                Assert.AreEqual(all, grid.Light(pixel, depth, position, normal));
                lit += all != Vector3.Zero ? 1 : 0;
                computed++;
            }
        }
        // Otherwise the test compares darkness.
        Assert.IsGreaterThan(computed / 10, lit);
    }

    [TestMethod]
    public void OnlyTheWeakestLampsAreDropped()
    {
        var (view, projection, eye) = (Matrix4x4.Identity, Matrix4x4.CreatePerspectiveFieldOfView(1, 16f / 9, 0.1f, 1000), Vector3.Zero);
        // Two are behind the camera and one is dark. None of them may take a place.
        var lamps = new List<RenderLamp> { new(new(0, 0, 50), Vector3.One, 10), new(new(0, 0, 20), Vector3.One, 10), new(new(0, 0, -5), Vector3.Zero, 10) };
        for (var number = 0; number < 300; number++)
            lamps.Add(new(new(0, 0, -5), new Vector3(1 + number % 100), 30));
        var grid = new RenderLampGrid();
        grid.Build(lamps.ToArray(), view * projection, eye, Width, Height);
        Assert.AreEqual(256, grid.Count);
        Assert.AreEqual(44, grid.Dropped);
        // Three lamps of each strength: the strongest 85 whole groups and the first lamp of the next one.
        var expected = Vector3.Zero;
        foreach (var lamp in lamps.Skip(3).Select(static (lamp, index) => (lamp, index)).OrderByDescending(static pair => pair.lamp.Color.X).ThenBy(static pair => pair.index).Take(256))
            expected += lamp.lamp.Color;
        var single = new RenderLampGrid();
        single.Build([new(new(0, 0, -5), Vector3.One, 30)], view * projection, eye, Width, Height);
        var place = new Vector3(0, 0, -7);
        Assert.AreEqual(expected.X * single.LightOfAll(place, Vector3.UnitZ).X, grid.LightOfAll(place, Vector3.UnitZ).X, 0.01f);
        var bytes = grid.Bytes.ToArray();
        grid.Build(lamps.ToArray(), view * projection, eye, Width, Height);
        Assert.IsTrue(grid.Bytes.SequenceEqual(bytes));
        grid.Build([], view * projection, eye, Width, Height);
        Assert.AreEqual(Vector3.Zero, grid.Light(new(5, 5), 5, new(0, 0, -5), Vector3.UnitZ));
    }

    [TestMethod]
    public void LightFallsWithTheSquareAndEndsAtTheRange()
    {
        var grid = Single(new(new(0, 0, -10), new(2, 1, 0.5f), 10));
        Assert.AreEqual(2, At(1).X, 0.001f);
        Assert.AreEqual(0.5f, At(2).X, 0.005f);
        Assert.AreEqual(At(2).X / 4, At(2).Z, 0.0001f);
        Assert.AreEqual(Vector3.Zero, At(10));
        Assert.IsGreaterThan(0, At(9.5f).X);
        // No light on the side away from the lamp, and no infinite light in it.
        Assert.AreEqual(Vector3.Zero, grid.LightOfAll(new(0, 0, -12), -Vector3.UnitZ));
        Assert.AreEqual(Vector3.Zero, grid.LightOfAll(new(0, 0, -10), Vector3.UnitZ));
        Assert.AreEqual(200, At(0.01f).X, 0.01f);

        // A cone of 120 degrees with the full light in its inner 60.
        grid = Single(new(new(0, 0, -10), Vector3.One, 10) { Direction = -Vector3.UnitY, ConeDegrees = 120, InnerConeDegrees = 60 });
        Assert.AreEqual(1, Cone(0), 0.001f);
        Assert.AreEqual(1, Cone(29), 0.001f);
        Assert.IsTrue(Cone(45) is > 0.1f and < 0.9f);
        Assert.AreEqual(0, Cone(61));
        Assert.AreEqual(0, Cone(180));
        // The whole angle has no dark spot behind the lamp.
        grid = Single(new(new(0, 0, -10), Vector3.One, 10) { Direction = -Vector3.UnitY, ConeDegrees = 360, InnerConeDegrees = 360 });
        Assert.AreEqual(1, Cone(180), 0.001f);

        Vector3 At(float distance) => grid.LightOfAll(new(0, 0, -10 - distance), Vector3.UnitZ);

        float Cone(float degrees)
        {
            var (sine, cosine) = MathF.SinCos(degrees * MathF.PI / 180);
            var way = new Vector3(sine, -cosine, 0);
            return grid.LightOfAll(new Vector3(0, 0, -10) + way, -way).X;
        }
    }

    [TestMethod]
    public void WrongLampsAreNoticed()
    {
        var lamp = new RenderLamp(Vector3.One, Vector3.One, 10);
        Assert.IsTrue(lamp.IsValid);
        Assert.IsTrue((lamp with { ConeDegrees = 90, Direction = Vector3.UnitX, Id = 7 }).IsValid);
        foreach (var wrong in new[]
        {
            lamp with { Position = new(float.NaN, 0, 0) }, lamp with { Color = new(-1, 0, 0) }, lamp with { Color = new(0, 5000, 0) },
            lamp with { RangeMeters = 0 }, lamp with { RangeMeters = float.NaN }, lamp with { RangeMeters = 201 }, lamp with { ConeDegrees = 90 },
            lamp with { ConeDegrees = 361, Direction = Vector3.UnitX }, lamp with { ConeDegrees = 60, InnerConeDegrees = 61, Direction = Vector3.UnitX },
        })
            Assert.IsFalse(wrong.IsValid, wrong.ToString());
    }

    [TestMethod]
    public void AFrameAllocatesNothing()
    {
        var random = new Random(7);
        var (view, projection, eye) = Camera(random);
        var grid = new RenderLampGrid();
        foreach (var count in new[] { 64, 256, 1024 })
        {
            var lamps = Enumerable.Range(0, count).Select(_ => Lamp(random, eye)).ToArray();
            for (var round = 0; round < 200; round++)
                grid.Build(lamps, view * projection, eye, Width, Height);
            var before = GC.GetAllocatedBytesForCurrentThread();
            var clock = Stopwatch.GetTimestamp();
            for (var round = 0; round < 500; round++)
                grid.Build(lamps, view * projection, eye, Width, Height);
            var time = Stopwatch.GetElapsedTime(clock).TotalMicroseconds / 500;
            Assert.AreEqual(before, GC.GetAllocatedBytesForCurrentThread());
            Console.WriteLine(FormattableString.Invariant($"{count} lamps, {grid.Count} visible: {time:F1} us"));
        }
    }

    private static RenderLampGrid Single(RenderLamp lamp)
    {
        var grid = new RenderLampGrid();
        grid.Build([lamp], Matrix4x4.CreatePerspectiveFieldOfView(1, 16f / 9, 0.1f, 1000), Vector3.Zero, Width, Height);
        Assert.AreEqual(1, grid.Count);
        return grid;
    }

    [TestMethod]
    public void OnlyScenesWithValidLampsAreValid()
    {
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 1, 0.1f, 1000);
        var lamp = new RenderLamp(new(1, 2, 3), new(4), 10);
        Assert.IsTrue(scene.IsValid);
        Assert.IsTrue((scene with { Lamps = [] }).IsValid);
        Assert.IsTrue((scene with { Lamps = [lamp] }).IsValid);
        Assert.IsFalse((scene with { Lamps = [lamp, lamp with { RangeMeters = 0 }] }).IsValid);
        Assert.IsFalse((scene with { Lamps = [lamp], World = Matrix4x4.CreateTranslation(1, 0, 0) }).IsValid);
        Assert.IsTrue((scene with { Lamps = [.. Enumerable.Repeat(lamp, RenderScene.MaximumLamps)] }).IsValid);
        Assert.IsFalse((scene with { Lamps = [.. Enumerable.Repeat(lamp, RenderScene.MaximumLamps + 1)] }).IsValid);
    }

    private static (Matrix4x4 View, Matrix4x4 Projection, Vector3 Eye) Camera(Random random)
    {
        var eye = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * 200;
        return (Matrix4x4.CreateLookTo(eye, Direction(random), Direction(random)),
            Matrix4x4.CreatePerspectiveFieldOfView(0.5f + random.NextSingle(), (float)Width / Height, 0.08f, 5000), eye);
    }

    // Small and large ones, around the camera and far away, also with the camera inside.
    private static RenderLamp Lamp(Random random, Vector3 eye) => new(eye + Direction(random) * MathF.Exp(random.NextSingle() * 6 - 1),
        new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * 20, MathF.Exp(random.NextSingle() * 5))
    {
        Direction = Direction(random), ConeDegrees = random.Next(2) * random.Next(20, 300), InnerConeDegrees = 10,
    };

    private static Vector3 Direction(Random random)
    {
        while (true)
        {
            var value = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * 2 - Vector3.One;
            if (value.LengthSquared() is > 0.01f and < 1)
                return Vector3.Normalize(value);
        }
    }
}
