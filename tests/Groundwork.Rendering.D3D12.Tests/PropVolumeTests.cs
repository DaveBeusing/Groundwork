using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

// Far props as volumes (#618).
[TestClass]
public sealed class PropVolumeTests
{
    private const int Size = 72, Samples = 4;
    private static readonly RenderMesh Mesh = Crown();
    private static readonly RenderPropVolume Volume = RenderPropVolume.Create(Mesh);

    [TestMethod]
    [DataRow(.04f, .5f)]
    [DataRow(.04f, 3.1f)]
    [DataRow(.5f, 1.2f)]
    [DataRow(.9f, 4f)]
    public void VolumeKeepsTheCoverageAndColorOfTheNearMesh(float height, float turn)
    {
        // The far mesh of a tree appears at this size.
        var back = new Vector3(MathF.Cos(turn) * MathF.Sqrt(1 - height * height), height, MathF.Sin(turn) * MathF.Sqrt(1 - height * height));
        var middle = (Volume.Minimum + Volume.Maximum) / 2;
        var eye = middle + 26 * back;
        var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, back));
        var up = Vector3.Cross(back, right);
        const float pixel = 8f / 26 / Size;
        double near = 0, far = 0;
        Vector3 nearColor = default, farColor = default;
        // Several positions of the sun, because the cells only know its mean effect.
        for (var sunTurn = 0; sunTurn < 4; sunTurn++)
        {
            var sun = Vector3.Normalize(new(MathF.Cos(sunTurn * 1.6f), .8f, MathF.Sin(sunTurn * 1.6f)));
            for (var y = 0; y < Size; y++)
                for (var x = 0; x < Size; x++)
                {
                    if (Volume.Trace(eye, Ray(x + .5f, y + .5f), pixel, 7, sun) is { } hit)
                    {
                        far++;
                        farColor += hit.Color * (.25f + Math.Clamp(hit.Light, 0, 1));
                    }
                    if (sunTurn != 0 && (x + y) % 2 != 0) continue;
                    var weight = sunTurn == 0 ? 1f : 2f;
                    for (var sample = 0; sample < Samples; sample++)
                        if (TraceMesh(eye, Ray(x + (sample % 2 + .5f) / 2, y + (sample / 2 + .5f) / 2), sun) is { } color)
                        {
                            near += weight / Samples;
                            nearColor += color * (weight / Samples);
                        }
                }
        }
        Assert.IsGreaterThan(1000, near);
        Assert.AreEqual(1, far / near, .05, "Coverage");
        nearColor /= (float)near;
        farColor /= (float)far;
        for (var channel = 0; channel < 3; channel++)
            Assert.AreEqual(1, farColor[channel] / nearColor[channel], .05, $"Color {channel}: {farColor} instead of {nearColor}.");

        Vector3 Ray(float x, float y) => Vector3.Normalize(-back + pixel * ((x - Size / 2f) * right + (y - Size / 2f) * up));
    }

    [TestMethod]
    public void VolumeStaysInsideTheBoundsOfTheMesh()
    {
        var random = new Random(5);
        var hits = 0;
        for (var ray = 0; ray < 4000; ray++)
        {
            var eye = Volume.Minimum + new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * 40 - new Vector3(20);
            var target = Vector3.Lerp(Volume.Minimum, Volume.Maximum, random.NextSingle()) + new Vector3(random.NextSingle() - .5f);
            var direction = Vector3.Normalize(target - eye);
            // Rays along an axis never cross the sides next to them.
            if (ray % 5 == 0) direction = ray % 2 == 0 ? -Vector3.UnitY : Vector3.UnitZ;
            if (Volume.Trace(eye, direction, .02f / (1 + ray % 7), (uint)ray, Vector3.UnitY) is not { } hit) continue;
            hits++;
            var place = eye + direction * hit.Distance;
            var slack = new Vector3(1e-3f);
            Assert.IsGreaterThanOrEqualTo(0, hit.Distance);
            Assert.AreEqual(place, Vector3.Clamp(place, Volume.Minimum - slack, Volume.Maximum + slack));
            Assert.IsTrue(float.IsFinite(hit.Light) && hit.Light >= 0 && float.IsFinite(hit.Color.LengthSquared()));
        }
        Assert.IsGreaterThan(300, hits);
        Assert.IsNull(Volume.Trace(new(0, 50, 0), Vector3.UnitY, .002f, 1, Vector3.UnitY));
    }

    [TestMethod]
    public void VolumeDependsOnlyOnTheMeshAndFitsItsBudget()
    {
        var again = RenderPropVolume.Create(Mesh);
        Assert.AreEqual(Volume.CellSize, again.CellSize);
        for (var index = 0; index < RenderPropVolume.LevelCount; index++)
        {
            var (level, other) = (Volume.Levels[index], again.Levels[index]);
            Assert.IsTrue(level.Cover.AsSpan().SequenceEqual(other.Cover) && level.Color.AsSpan().SequenceEqual(other.Color) &&
                level.Lean.AsSpan().SequenceEqual(other.Lean));
            Assert.IsTrue(level.Fits.AsSpan().SequenceEqual(other.Fits));
            Assert.AreEqual(Volume.Levels[0].Width, level.Width << index);
            Assert.AreEqual(Volume.Levels[0].Height, level.Height << index);
            Assert.AreEqual(Volume.Levels[0].Depth, level.Depth << index);
        }
        Assert.AreEqual(RenderPropVolume.LongestSide, Volume.Levels[0].Height);
        // Nine bytes per cell, and the coarse levels add a seventh.
        Assert.IsLessThanOrEqualTo(48 * 48 * 48 * 9 * 8 / 7, Volume.ByteSize);
    }

    [TestMethod]
    public void VolumeIgnoresTheAlphaOfVertexColorsAndMissingColorsAreWhite()
    {
        Vector3[] positions = [new(-1, 0, .1f), new(1, 0, .1f), new(0, 2, .1f), new(-1, 0, -.1f), new(1, 0, -.1f), new(0, 2, -.1f)];
        uint[] indices = [0, 1, 2, 3, 4, 5];
        var plain = RenderPropVolume.Create(RenderMesh.Create(positions, indices));
        var clear = RenderPropVolume.Create(RenderMesh.Create(positions, indices, Enumerable.Repeat(0x00ffffffu, 6).ToArray()));
        Assert.IsTrue(plain.Levels[0].Color.AsSpan().SequenceEqual(clear.Levels[0].Color));
        var hit = plain.Trace(new(0, .7f, 10), -Vector3.UnitZ, .001f, 1, Vector3.UnitZ);
        Assert.IsNotNull(hit);
        Assert.AreEqual(1, hit.Value.Color.X, .1);
        Assert.AreEqual(1, hit.Value.Light, .1, "One plane that faces the sun gets all of its light.");
        Assert.AreEqual(9.9, hit.Value.Distance, .06);
    }

    [TestMethod]
    public void VolumeRefusesWhatItCannotHold()
    {
        Assert.ThrowsExactly<ArgumentNullException>(() => RenderPropVolume.Create(null!));
        Assert.ThrowsExactly<ArgumentException>(() => RenderPropVolume.Create(RenderMesh.Create([], [])));
        Assert.ThrowsExactly<ArgumentException>(() => RenderPropVolume.Create(RenderMesh.Create([default, default, default], [0, 1, 2])));
        Assert.ThrowsExactly<ArgumentException>(() => RenderPropVolume.Create(RenderMesh.Create([default, Vector3.UnitX, Vector3.UnitY], [0, 1, 2])));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.ThrowsExactly<OperationCanceledException>(() => RenderPropVolume.Create(Mesh, cancelled.Token));
    }

    [TestMethod]
    public void StreamTakesOneVolumePerModelThatFitsIt()
    {
        var other = RenderMesh.Create(Mesh.Positions, Mesh.Indices, Mesh.Colors);
        var props = Stream(new PropModel(3, 9, 5, 100, 20, 24), false);
        Assert.IsFalse(props.HasFarVolumes);
        Assert.ThrowsExactly<ArgumentNullException>(() => props.SetFarVolume(3, 9, null!));
        Assert.ThrowsExactly<ArgumentException>(() => props.SetFarVolume(3, 8, Volume));
        Assert.ThrowsExactly<ArgumentException>(() => Stream(new PropModel(3, 9, 5, 100, 20, 24), false, other).SetFarVolume(3, 9, Volume));
        Assert.ThrowsExactly<ArgumentException>(() => Stream(new PropModel(3, 9, 5, 100, 20, 24), true).SetFarVolume(3, 9, Volume));
        Assert.ThrowsExactly<ArgumentException>(() => Stream(new PropModel(3, 9, 5, 100, 9, 24), false).SetFarVolume(3, 9, Volume));
        Assert.IsFalse(props.HasFarVolumes);
        props.SetFarVolume(3, 9, Volume);
        Assert.IsTrue(props.HasFarVolumes);
        Assert.ThrowsExactly<InvalidOperationException>(() => props.SetFarVolume(3, 9, Volume));

        static D3D12PropCells Stream(PropModel model, bool transparent, RenderMesh? near = null) =>
            new(new(1, 1, 1, 1, 2), 1, 42, 1, [new(model, near ?? Mesh, near ?? Mesh) { Transparent = transparent }]);
    }

    /// <summary>A trunk and a round crown of thin leaves in all directions. Radius 5 encloses it.</summary>
    internal static RenderMesh Crown()
    {
        var random = new Random(618);
        List<Vector3> positions = [];
        List<uint> colors = [];
        for (var side = 0; side < 6; side++)
        {
            var (a, b) = (Around(side), Around(side + 1));
            Add(0xff203c58, a, b, b + new Vector3(0, 2.4f, 0));
            Add(0xff203c58, a, b + new Vector3(0, 2.4f, 0), a + new Vector3(0, 2.4f, 0));
        }
        for (var leaf = 0; leaf < 520; leaf++)
        {
            var direction = Vector3.Normalize(Random());
            var middle = new Vector3(0, 2.6f, 0) + direction * new Vector3(1.5f, 1.8f, 1.5f) * MathF.Sqrt(.25f + .75f * random.NextSingle());
            var along = Vector3.Normalize(Random()) * .34f;
            var across = Vector3.Normalize(Vector3.Cross(along, Random())) * .11f;
            var shade = (uint)random.Next(90, 170);
            Add(0xff000000 | 40 << 16 | shade << 8 | shade / 2, middle - along, middle + across, middle + along);
        }
        return RenderMesh.Create(positions.ToArray(), Enumerable.Range(0, positions.Count).Select(static index => (uint)index).ToArray(), colors.ToArray());

        static Vector3 Around(int side) => new(.16f * MathF.Cos(side * MathF.Tau / 6), 0, .16f * MathF.Sin(side * MathF.Tau / 6));

        Vector3 Random() => new(random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1, random.NextSingle() * 2 - 1);

        void Add(uint color, Vector3 a, Vector3 b, Vector3 c)
        {
            positions.AddRange([a, b, c]);
            colors.AddRange([color, color, color]);
        }
    }

    // The nearest triangle with the light of Shade in Cube.hlsl.
    private static Vector3? TraceMesh(Vector3 eye, Vector3 direction, Vector3 sun)
    {
        var nearest = float.MaxValue;
        Vector3? color = null;
        for (var triangle = 0; triangle < Mesh.Positions.Length; triangle += 3)
        {
            var (a, b, c) = (Mesh.Positions[triangle], Mesh.Positions[triangle + 1] - Mesh.Positions[triangle], Mesh.Positions[triangle + 2] - Mesh.Positions[triangle]);
            var p = Vector3.Cross(direction, c);
            var determinant = Vector3.Dot(b, p);
            if (MathF.Abs(determinant) < 1e-9f) continue;
            var s = eye - a;
            var u = Vector3.Dot(s, p) / determinant;
            if (u is < 0 or > 1) continue;
            var q = Vector3.Cross(s, b);
            var v = Vector3.Dot(direction, q) / determinant;
            var at = Vector3.Dot(c, q) / determinant;
            if (v < 0 || u + v > 1 || at <= 0 || at >= nearest) continue;
            nearest = at;
            var normal = Vector3.Normalize(Vector3.Cross(b, c));
            if (Vector3.Dot(normal, direction) > 0) normal = -normal;
            var packed = Mesh.Colors[triangle];
            color = new Vector3(packed & 255, packed >> 8 & 255, packed >> 16 & 255) / 255 * (.25f + MathF.Max(0, Vector3.Dot(normal, sun)));
        }
        return color;
    }
}
