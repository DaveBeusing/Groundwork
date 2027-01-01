using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SceneOutputAmbientOcclusionReferenceTests
{
    private const int Width = 160, Height = 90;
    private const float Near = .08f, Far = 4000, FieldOfView = 1;
    private const float EyeHeight = 1.7f;
    private static readonly RenderAmbientOcclusion Full = new(1.5f, 1);

    // The camera looks along -Z from 1.7 m above flat ground, with a wall ahead.
    private static AmbientOcclusionConstants Prepare(RenderAmbientOcclusion? occlusion = null, RenderSunlight? sun = null, RenderFog? fog = null) =>
        AmbientOcclusion.Prepare(occlusion ?? Full, Matrix4x4.Identity, FieldOfView, Width, Height, Near, Far, sun, fog);

    private static Func<int, int, float> Corner(float wall) => (x, y) =>
    {
        var down = (2 * (y + .5f) / Height - 1) * MathF.Tan(FieldOfView / 2);
        var distance = down > 0 ? MathF.Min(EyeHeight / down, wall) : wall;
        return distance >= Far ? 1 : Far / (Far - Near) * (1 - Near / distance);
    };

    private static float[] Column(in AmbientOcclusionConstants constants, Func<int, int, float> depth)
    {
        var copy = constants;
        var column = new float[Height];
        for (var y = 0; y < Height; y++)
            column[y] = AmbientOcclusion.Filter(copy, depth, (px, py) => AmbientOcclusion.Visibility(copy, depth, px, py), Width / 2, y);
        return column;
    }

    [TestMethod]
    public void SceneOutputAmbientOcclusionKeepsOpenSurfaces()
    {
        var constants = Prepare();
        // Ground alone up to the horizon, and a bare wall.
        foreach (var depth in new[] { Corner(float.PositiveInfinity), (_, _) => Corner(3)(0, 0) })
            for (var y = 0; y < Height / 2; y++)
            for (var x = 0; x < Width / 2; x++)
                Assert.AreEqual(1f, AmbientOcclusion.Visibility(constants, depth, x, y), $"Pixel {x},{y}.");
    }

    [TestMethod]
    public void SceneOutputAmbientOcclusionDarkensTheContactLineWithinItsRadius()
    {
        const float wall = 6;
        var column = Column(Prepare(), Corner(wall));
        var darkest = Array.IndexOf(column, column.Min());
        var contact = (int)((EyeHeight / wall / MathF.Tan(FieldOfView / 2) + 1) / 2 * Height);
        Assert.AreEqual(contact, darkest, 2);
        Assert.IsGreaterThan(.3f, column[darkest]);
        Assert.IsLessThan(.75f, column[darkest]);
        for (var y = 0; y < Height; y++)
        {
            var down = (2 * (y + .5f) / Height - 1) * MathF.Tan(FieldOfView / 2);
            var fromCorner = down * wall > EyeHeight ? wall - EyeHeight / down : EyeHeight - down * wall;
            if (fromCorner > 1.7f) Assert.AreEqual(1f, column[y], .001f, $"Row {y} is {fromCorner} m from the corner.");
        }

        var half = Column(Prepare(Full with { Strength = .5f }), Corner(wall));
        for (var y = 0; y < Height; y++)
            Assert.AreEqual(1 - (1 - column[y]) / 2, half[y], 1e-5f);
    }

    [TestMethod]
    public void SceneOutputAmbientOcclusionReachesTheEdgeOfTheImage()
    {
        var constants = Prepare();
        var level = Corner(6);
        var row = Array.IndexOf(Column(constants, level), Column(constants, level).Min());
        // The contact line runs from the left to the right edge.
        foreach (var (x, inside) in new[] { (0, 4), (1, 5), (Width - 2, Width - 6), (Width - 1, Width - 5) })
            Assert.AreEqual(Filter(level, inside, row), Filter(level, x, row), .05f, $"Column {x}.");
        // The lowest row sees ground that meets a wall close by.
        Assert.IsLessThan(.95f, AmbientOcclusion.Visibility(constants, Corner(3.2f), Width / 4, Height / 2 - 1));

        float Filter(Func<int, int, float> depth, int x, int y) => AmbientOcclusion.Filter(constants, depth,
            (px, py) => AmbientOcclusion.Visibility(constants, depth, px, py), x, y);
    }

    [TestMethod]
    public void SceneOutputAmbientOcclusionSparesDirectSunlightAndFog()
    {
        const float wall = 6;
        var plain = Column(Prepare(), Corner(wall));
        // The sun stands behind the camera and lights the wall alone.
        var sunny = Column(Prepare(sun: new(Vector3.UnitZ, new(3), new(.3f))), Corner(wall));
        var shaded = Column(Prepare(sun: new(-Vector3.UnitZ, new(3), new(.3f))), Corner(wall));
        var fogged = Column(Prepare(fog: new(Vector3.One, 1, 2, .6f)), Corner(wall));
        var row = Array.IndexOf(plain, plain.Min()) - 6;
        Assert.IsLessThan(.95f, plain[row]);
        Assert.AreEqual(1 - (1 - plain[row]) * (.5f + .5f / 11), sunny[row], .001f);
        Assert.AreEqual(plain[row], shaded[row], .001f);
        Assert.AreEqual(1 - (1 - plain[row]) * .4f, fogged[row], .001f);
    }

    [TestMethod]
    public void SceneOutputAmbientOcclusionFadesWithDistance()
    {
        Assert.IsLessThan(.95f, Column(Prepare(Full with { RadiusMeters = 8 }), Corner(30)).Min());
        Assert.AreEqual(1f, Column(Prepare(Full with { RadiusMeters = 8 }), Corner(81)).Min());
    }

    [TestMethod]
    public void SceneOutputAmbientOcclusionRejectsInvalidInput()
    {
        Assert.AreEqual(20 * sizeof(float), Unsafe.SizeOf<AmbientOcclusionConstants>());
        foreach (var valid in new RenderAmbientOcclusion[] { new(.05f, 0), new(8, 1), Full })
            Assert.IsTrue(Frame(valid).IsValid);
        foreach (var invalid in new RenderAmbientOcclusion[] { default, new(9, 1), new(1, 1.1f), new(1, -.1f), new(float.NaN, 1), new(1, float.NaN) })
            Assert.IsFalse(Frame(invalid).IsValid);

        static RenderFrame Frame(RenderAmbientOcclusion value) => new(1, Vector4.Zero,
            new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, FieldOfView, Near, Far) { AmbientOcclusion = value });
    }
}
