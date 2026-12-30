using System.Numerics;
using System.Runtime.CompilerServices;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class CloudColumnViewTests
{
    private const float Radius = 4096;
    private const float LightDistance = 400;
    private static readonly CloudLayers Fair = new(7, Vector3.UnitX, new(90, 20, .3f, 15, 55, 1, 0, 0),
        new(122, 4.5f, .1f, 3, 80, .6f, 0, 0), new(140, 4, .3f, .4f, 60, 0, 1, 0));
    private static readonly Vector3[] Ups = [Vector3.UnitY, -Vector3.UnitX, Vector3.Normalize(new(.3f, .69f, -.4f)), Vector3.Normalize(new(-1, 1, 1))];

    [TestMethod]
    public void ConstantsFitTheUnusedCloudValues() => Assert.AreEqual(32, Unsafe.SizeOf<CloudColumnView>());

    [TestMethod]
    [DataRow(0f)]
    [DataRow(60f)]
    [DataRow(100f)]
    [DataRow(300f)]
    [DataRow(4000f)]
    [DataRow(400000f)]
    public void EveryVisibleCloudLiesInsideTheMap(float altitude)
    {
        foreach (var up in Ups)
        {
            var view = CloudColumnView.Create(Fair, Radius, up * (Radius + altitude), LightDistance);
            var side = Vector3.Normalize(Vector3.Cross(up, new(.1f, .2f, .9f)));
            // The tangent from the eye over the nominal ground up to the highest cloud, and the way of its light.
            var angle = MathF.Acos(Radius / (Radius + altitude)) + MathF.Acos(Radius / (Radius + 144)) + LightDistance / Radius;
            for (var turn = 0; turn < 16; turn++)
            for (var step = 0; step <= 20; step++)
            {
                var level = Vector3.Transform(side, Quaternion.CreateFromAxisAngle(up, turn * MathF.PI / 8));
                var (sin, cos) = MathF.SinCos(angle * step / 20);
                var direction = up * cos + level * sin;
                var place = view.Place(direction);
                Assert.IsLessThanOrEqualTo(1, (2 * place - Vector2.One).Length(), $"{altitude} m, step {step}");
                Assert.IsLessThan(1e-5f, Vector3.Distance(direction, view.Direction(place)));
            }
        }
    }

    [TestMethod]
    [DataRow(20f)]
    [DataRow(100f)]
    public void TexelsAreFineNearTheCameraAndGrowWithTheDistance(float altitude)
    {
        var up = Ups[2];
        var view = CloudColumnView.Create(Fair, Radius, up * (Radius + altitude), LightDistance);
        var side = Vector3.Normalize(Vector3.Cross(up, Vector3.UnitZ));
        foreach (var distance in new[] { 1f, 50, 200, 800, 1500 })
        {
            var (sin, cos) = MathF.SinCos(distance / Radius);
            var place = view.Place(up * cos + side * sin);
            var texel = Radius * Vector3.Distance(view.Direction(place), view.Direction(place + new Vector2(1f / CloudColumnView.Texels, 0)));
            Assert.IsLessThan(MathF.Max(1.2f, .012f * distance), texel, $"{distance} m");
        }
    }

    [TestMethod]
    public void MapRestsOnThePlanetWhileTheCameraMovesALittle()
    {
        var places = new HashSet<CloudColumnView>();
        var up = Ups[2];
        var side = Vector3.Normalize(Vector3.Cross(up, Vector3.UnitZ));
        // 50 m on the ground with a climb of 5 m, in steps of 0.1 m.
        for (var step = 0; step < 500; step++)
            places.Add(CloudColumnView.Create(Fair, Radius, up * (Radius + 20 + .01f * step) + side * (.1f * step), LightDistance));
        Assert.IsLessThan(12, places.Count);
    }
}
