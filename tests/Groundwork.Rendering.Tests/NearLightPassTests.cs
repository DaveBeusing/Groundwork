using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Rendering.Tests;

[TestClass]
public sealed class NearLightPassTests
{
    private const int Width = 640, Height = 360;
    private const float Near = 0.1f, Far = 1000, FieldOfView = 1, EyeHeight = 1.7f, Wall = 5;
    private static readonly RenderNearLight Full = new(4, 0.5f, 1);

    private static NearLightConstants Prepare(RenderNearLight? light = null, RenderSunlight? sun = null, RenderFog? fog = null) =>
        NearLightPass.Prepare(light ?? Full, Matrix4x4.Identity, FieldOfView, Width, Height, Near, Far, sun, fog);

    // Flat ground below the camera and a wall across the view.
    private static float Distance(int y, float wall)
    {
        var down = (2 * (y + 0.5f) / Height - 1) * MathF.Tan(FieldOfView / 2);
        return down > 0 ? MathF.Min(EyeHeight / down, wall) : wall;
    }

    private static Func<int, int, float> Corner(float wall) => (_, y) => Depth(Distance(y, wall));
    private static float Depth(float distance) => distance >= Far ? 1 : (float)(Far / (Far - (double)Near) * (1 - Near / (double)distance));
    private static bool IsWall(int y) => Distance(y, Wall) == Wall;

    /// <summary>Flat ground and a bare wall change nowhere, up to the edges of the image, whatever their color.</summary>
    [TestMethod]
    public void OpenSurfacesKeepTheirColor()
    {
        var constants = Prepare();
        foreach (var depth in new[] { Corner(float.PositiveInfinity), (_, _) => Depth(3), (x, _) => Depth(2 + x * 0.004f) })
            for (var y = 0; y < Height / 2; y += 3)
            for (var x = 0; x < Width / 2; x += x is < 8 or > Width / 2 - 8 ? 1 : 7)
                Assert.AreEqual(Vector3.One, NearLightPass.Factor(constants, depth, (_, _) => Vector3.One, x, y), $"Place {x},{y}.");
    }

    /// <summary>A ball on the ground gives light by its share of the sky. Eight steps and the 16 slices of a pattern come close to it.</summary>
    [TestMethod]
    public void ABallLightsTheGroundByItsShareOfTheSky()
    {
        const float radius = 0.5f;
        Vector3 eye = new(0, 1.5f, 4), middle = new(0, radius, 0), ahead = Vector3.Normalize(new Vector3(0, 0.3f, 0) - eye);
        Vector3 right = Vector3.UnitX, up = Vector3.Cross(right, ahead);
        var top = MathF.Tan(FieldOfView / 2);
        var depth = new float[Width * Height];
        var ball = new bool[Width * Height];
        for (var y = 0; y < Height; y++)
        for (var x = 0; x < Width; x++)
        {
            var ray = Ray(x, y);
            var away = eye - middle;
            float square = ray.LengthSquared(), half = Vector3.Dot(ray, away), root = half * half - square * (away.LengthSquared() - radius * radius);
            var ground = ray.Y < 0 ? -eye.Y / ray.Y : float.PositiveInfinity;
            var hit = root > 0 ? (-half - MathF.Sqrt(root)) / square : float.PositiveInfinity;
            ball[y * Width + x] = hit < ground;
            depth[y * Width + x] = Depth(MathF.Min(hit, ground));
        }
        var constants = Prepare();
        double light = 0, cover = 0, exact = 0;
        var places = 0;
        for (var y = 0; y < Height / 2; y++)
        for (var x = 0; x < Width / 2; x++)
        {
            var ray = Ray(2 * x, 2 * y);
            if (ball[2 * y * Width + 2 * x] || ray.Y >= 0) continue;
            var place = eye - ray * (eye.Y / ray.Y);
            if (MathF.Abs(place.X) > 0.4f || place.Z is < 0.55f or > 1.3f) continue;
            var found = NearLightPass.Gather(constants, (i, j) => depth[j * Width + i], (i, j) => ball[j * Width + i] ? Vector3.One : default, x, y, out _, out _);
            light += found.X;
            cover += 1 - found.W;
            exact += radius * radius * radius / MathF.Pow((place - middle).Length(), 3);
            Assert.IsLessThanOrEqualTo(1.0001f, found.X + found.W);
            places++;
        }
        Assert.IsGreaterThan(500, places);
        Assert.AreEqual(1, light / exact, 0.05, $"Light over {places} places.");
        Assert.AreEqual(1, cover / exact, 0.05, $"Cover over {places} places.");

        Vector3 Ray(int x, int y) => ahead + (2 * (x + 0.5f) / Width - 1) * top * Width / Height * right + (1 - 2 * (y + 0.5f) / Height) * top * up;
    }

    /// <summary>A lit red wall tints the ground before it. In the shade the same light counts for more, and without light it darkens like a corner.</summary>
    [TestMethod]
    public void ALitWallTintsTheGroundBeforeIt()
    {
        var sun = new RenderSunlight(Vector3.Normalize(new(0, 1, 1)), new(0.8f), new(0.2f));
        var constants = Prepare(sun: sun);
        var row = Enumerable.Range(0, Height).Last(IsWall) + 9;
        Vector3 Color(int x, int y) => IsWall(y) ? new Vector3(0.7f, 0.05f, 0.05f) : default;
        var lit = Mean(constants, Color, null, row);
        var shaded = Mean(constants, Color, (_, _) => 0, row);
        var dark = Mean(constants, (_, _) => default, (_, _) => 0, row);
        Assert.IsGreaterThan(lit.Y + 0.1f, lit.X);
        Assert.IsGreaterThan(1.3f, shaded.X);
        Assert.IsGreaterThan(lit.X + 0.2f, shaded.X);
        Assert.IsLessThan(0.9f, dark.X);
        Assert.AreEqual(dark.X, dark.Y, 1e-6f);
        // Half of the strength is half of the change, and fog takes its own share.
        var half = Mean(Prepare(Full with { Strength = 0.5f }, sun), Color, null, row);
        var fogged = Mean(Prepare(sun: sun, fog: new(Vector3.One, 1, 2, 0.6f)), Color, null, row);
        Assert.AreEqual(1 + (lit.X - 1) / 2, half.X, 1e-4f);
        Assert.AreEqual(1 + (lit.X - 1) * 0.4f, fogged.X, 1e-4f);

        // A lamp at the eye takes the place of the sun.
        var lamp = Mean(Prepare(sun: sun with { EyeRangeMeters = 4 }), Color, null, row);
        Assert.IsGreaterThan(lit.X, lamp.X);

        static Vector3 Mean(NearLightConstants constants, Func<int, int, Vector3> color, Func<Vector3, Vector3, float>? sunlight, int row) =>
            NearLightPass.Filter(constants, Corner(Wall), (x, y) => NearLightPass.Factor(constants, Corner(Wall), color, x, y, sunlight), Width / 2, row);
    }

    /// <summary>At night a lamp that the pass does not know lights wall and ground. The ground itself shows how bright it is there.</summary>
    [TestMethod]
    public void UnknownLightDoesNotBlowUpTheGround()
    {
        const float ambient = 0.01f, lamp = 0.3f, albedo = 0.5f;
        var constants = Prepare(sun: new(Vector3.UnitY, Vector3.Zero, new(ambient)));
        var row = Enumerable.Range(0, Height).Last(IsWall) + 9;
        Vector3 Lit(int x, int y) => new(albedo * (ambient + lamp));
        var found = Mean((x, y) => NearLightPass.Gather(constants, Corner(Wall), Lit, x, y, out _, out _).AsVector3());
        var exact = 1 + (found.X - ambient * Mean((x, y) => Vector3.One - new Vector3(NearLightPass.Gather(constants, Corner(Wall), Lit, x, y, out _, out _).W)).X) / (ambient + lamp);
        var factor = Mean((x, y) => NearLightPass.Factor(constants, Corner(Wall), Lit, x, y)).X;
        Assert.IsGreaterThan(exact, factor);
        // Too strong by the inverse of the albedo at most.
        Assert.IsLessThanOrEqualTo(1 + (exact - 1) / albedo + 0.001f, factor);
        Assert.IsLessThan(1.6f, factor);

        Vector3 Mean(Func<int, int, Vector3> value) => NearLightPass.Filter(constants, Corner(Wall), value, Width / 2, row);
    }

    /// <summary>The effect ends before the depth gets coarse, and no wrong guess of a dark place blows up.</summary>
    [TestMethod]
    public void FarPlacesAndDarkPlacesStayBounded()
    {
        var far = Corner(81);
        Assert.AreEqual(Vector3.One, NearLightPass.Factor(Prepare(Full with { RadiusMeters = 8 }), far, (_, _) => Vector3.One, 40, 20));
        var night = Prepare(sun: new(Vector3.UnitY, Vector3.Zero, Vector3.Zero));
        var row = (Enumerable.Range(0, Height).Last(IsWall) + 9) / 2;
        for (var x = 40; x < 48; x++)
        {
            var factor = NearLightPass.Factor(night, Corner(Wall), (_, _) => new(5), x, row);
            Assert.IsTrue(factor.X is >= 0 and <= 8.001f, $"{factor}");
        }
    }

    [TestMethod]
    public void ShadowAxesAgreeWithThePlaceInTheWorld()
    {
        var view = Matrix4x4.CreateLookAt(new(3, 2, 1), new(7, 1, -4), Vector3.UnitY);
        Vector3 place = new(6, 1.5f, -2), axis = Vector3.Normalize(new(0.3f, -0.8f, 0.2f));
        var seen = Vector3.Transform(place, view) * new Vector3(1, 1, -1);
        var turned = NearLightPass.ShadowAxis(axis, 2.5f, 0.1f, view);
        Assert.AreEqual((Vector3.Dot(axis, place) - 2.5f) * 0.1f, Vector4.Dot(new(seen, 1), turned), 1e-6f);
    }

    [TestMethod]
    public void InvalidInputIsRejected()
    {
        // The shader packs these into rows of four values.
        Assert.AreEqual(44 * sizeof(float), Unsafe.SizeOf<NearLightConstants>());
        foreach (var valid in new RenderNearLight[] { new(0.05f, 0.05f, 0), new(8, 4, 1), Full })
            Assert.IsTrue(Frame(valid).IsValid);
        foreach (var invalid in new RenderNearLight[] { default, new(9, 1, 1), new(1, 5, 1), new(1, 1, 1.1f), new(float.NaN, 1, 1), new(1, float.NaN, 1), new(1, 1, float.NaN) })
            Assert.IsFalse(Frame(invalid).IsValid);

        static RenderFrame Frame(RenderNearLight value) => new(1, Vector4.Zero,
            new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, FieldOfView, Near, Far) { NearLight = value });
    }
}
