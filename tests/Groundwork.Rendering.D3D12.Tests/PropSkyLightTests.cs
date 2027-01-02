using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static readonly Vector3 GroundReflectance = new(.3f, .2f, .1f);

    [TestMethod]
    public void PropSunlightSkyPackingKeepsDirectionAndLight()
    {
        var random = new Random(586);
        for (var index = 0; index < 2000; index++)
        {
            var up = index switch
            {
                0 => Vector3.UnitX, 1 => -Vector3.UnitX, 2 => Vector3.UnitY, 3 => -Vector3.UnitY, 4 => Vector3.UnitZ, 5 => -Vector3.UnitZ,
                _ => Vector3.Normalize(new(random.NextSingle() - .5f, random.NextSingle() - .5f, random.NextSingle() - .5f)),
            };
            var light = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle());
            light *= light * 8;
            var packed = PropSkyLight.Pack(up, light);
            Assert.IsLessThan(1 << 24, packed.X);
            Assert.IsLessThan(1 << 24, packed.Y);
            var (direction, ground) = PropSkyLight.Unpack(packed);
            Assert.IsLessThan(index < 6 ? 1e-6f : .0015f, Vector3.Distance(up, direction));
            for (var channel = 0; channel < 3; channel++)
                Assert.AreEqual(light[channel], ground[channel], .0001f + .001f * MathF.Sqrt(8 * light[channel]));
        }
    }

    [TestMethod]
    public void PropSunlightSkyFollowsSkyGroundAndLeaves()
    {
        var up = Vector3.UnitY;
        var noon = new RenderSunlight(up, new(1.3f), new(.4f));
        var ground = PropSkyLight.GroundLight(up, GroundReflectance, noon);
        // Level surfaces look like the ground beside them, as wood and as leaves.
        AreClose(new(1.7f), PropSkyLight.Evaluate(up, 0, up, ground, noon));
        AreClose(new(1.7f), PropSkyLight.Evaluate(up, 1, up, ground, noon));
        AreClose(1.7f * GroundReflectance, PropSkyLight.Evaluate(-up, 0, up, ground, noon));
        // A blade of grass gets no sun from straight above, but its neighbours do.
        AreClose(.5f * (ground + noon.Ambient) + new Vector3(.78f), PropSkyLight.Evaluate(Vector3.UnitX, 1, up, ground, noon));

        // The underside of a leaf stays darker than the side that the sun shines on.
        AreClose(ground + 1.3f * (new Vector3(.6f) + .4f * PropSkyLight.LeafThrough), PropSkyLight.Evaluate(-up, 1, up, ground, noon));

        var low = new RenderSunlight(Vector3.UnitX, new(1), new(.2f));
        var dark = PropSkyLight.GroundLight(up, GroundReflectance, low);
        AreClose(.2f * GroundReflectance, dark);
        AreClose(PropSkyLight.Evaluate(-Vector3.UnitX, 0, up, dark, low) + PropSkyLight.LeafThrough, PropSkyLight.Evaluate(-Vector3.UnitX, 1, up, dark, low));
        // Below the horizon the sun adds nothing from above.
        var night = new RenderSunlight(-up, Vector3.Zero, new(.18f));
        AreClose(.18f * GroundReflectance, PropSkyLight.GroundLight(up, GroundReflectance, night));

        static void AreClose(Vector3 expected, Vector3 actual) => Assert.IsLessThan(1e-5f, Vector3.Distance(expected, actual), $"{expected} {actual}");
    }

    [TestMethod]
    public void PropSunlightSkyRejectsInvalidReflectance()
    {
        foreach (var (value, valid) in new[] { (Vector3.Zero, true), (Vector3.One, true), (new(-.1f), false), (new(1.1f), false), (new(float.NaN), false) })
            Assert.AreEqual(valid, new RenderFrame(1, Vector4.Zero,
                new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 1, .1f, 100) { PropGroundReflectance = value }).IsValid);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void WarpVolumeAuroraForegroundPropsKeepTheLightFromSkyAndGround()
    {
        // The quad stands upright and the sun above it, so it gets the mean of both lights and no direct one.
        using var f = new PropUvFixture(true, foregroundReference: true, followingOpaque: true, includeLeadingMask: false);
        var sky = ForegroundPropSky();
        var sun = new RenderSunlight(Vector3.UnitY, new(.9f), new(.3f));
        Draw(sky with { Optical = null, Aurora = null }, sun, null);
        f.Gpu.ForegroundOpticalReplayForTests = true;
        var mean = .5f * (sun.Ambient + PropSkyLight.GroundLight(Vector3.UnitY, GroundReflectance, sun));
        var expected = Draw(sky, sun with { Ambient = mean }, null);
        var actual = Draw(sky, sun, GroundReflectance);
        var covered = 0;
        for (var y = 0; y < 64; y++)
        for (var x = 0; x < 64; x++)
        {
            if (expected.DepthAt(x, y) < 1 && expected.ColorAt(x, y)[2] > 20) covered++;
            for (var channel = 0; channel < 4; channel++)
                Assert.AreEqual(expected.ColorAt(x, y)[channel], actual.ColorAt(x, y)[channel], 1, $"Pixel {x},{y} channel {channel}.");
        }
        Assert.IsGreaterThan(100, covered);

        OffscreenFrame Draw(RenderSky background, RenderSunlight light, Vector3? reflectance)
        {
            var frame = f.CreateForegroundReferenceFrame(background);
            frame = frame with
            {
                Scene = frame.Scene!.Value with { Tint = Vector4.One, Sunlight = light, PropSunlight = true, PropGroundReflectance = reflectance },
            };
            var image = GpuDevice.RenderOffscreen(f.Gpu, 64, 64, frame);
            if (background.Aurora is not null) Assert.AreEqual(D3D12OpticalStatus.Ready, f.Gpu.OpticalStatusForTests);
            return image;
        }
    }

    [TestMethod]
    [DataRow(false, 255)]
    [DataRow(true, 255)]
    [DataRow(false, 102)]
    [DataRow(true, 0)]
    public void WarpPropSunlightSkyGroundAndLeavesMatchTheReference(bool preview, int opacity)
    {
        var colors = Enumerable.Repeat(0x00808080u | (uint)opacity << 24, 3).ToArray();
        // The triangle leans back, so sky and ground both count.
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(0, 1, -1)], [0, 1, 2], colors);
        var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1, [new(new(1, 1, 2, 40, 20, 24), mesh, mesh)]);
        var key = default(PropCellKey);
        props.Publish(new(Guid.NewGuid(), 1, 1, 1), [key]);
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 1, out var request));
        // Straight up lies between the axes of the planet.
        var place = new Vector3(0, 80, 60);
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(0, 80, 55),
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
        var gpu = new GpuDevice(true, enableDebugLayer: true, enableDred: true,
            region: new([new(RenderMesh.Create([], []), Vector3.Zero)]), twilightPreview: preview);
        using (gpu)
        {
            gpu.PropStream = props;
            var view = new VolumeViewIdentity(1, 1, PlanetLocalFrame.Create(default));
            gpu.PropTerrain = new(1, 1, view, default, 1, "props");
            var camera = new VolumeCamera(view, new(0, 80, 60), -Vector3.UnitZ, Vector3.UnitY,
                MathF.PI / 4, 0.1f, 200, Vector4.One, Vector4.Zero) { PropSunlight = true };
            var normal = Vector3.Normalize(Vector3.Cross(new(2, 0, 0), new(1, 2, -1)));
            var up = Vector3.Normalize(place);
            ulong sequence = 0;
            foreach (var direction in new[] { Vector3.UnitZ, -Vector3.UnitZ, up, Vector3.Normalize(new(1, .2f, -.4f)) })
            {
                var sun = new RenderSunlight(direction, new(.9f, .8f, .6f), new(.2f, .3f, .4f));
                var plain = Draw(camera with { Sunlight = sun });
                var lit = Draw(camera with { Sunlight = sun, PropGroundReflectance = GroundReflectance });
                Assert.AreEqual(opacity, plain[3], 1);
                Assert.AreEqual(255, lit[3]);
                var expected = 128 * PropSkyLight.Evaluate(normal, 1 - opacity / 255f, up, PropSkyLight.GroundLight(up, GroundReflectance, sun), sun);
                for (var channel = 0; channel < 3; channel++)
                    Assert.AreEqual(MathF.Min(expected[channel], 255), lit[channel], 1.5f, $"Sun {direction}, channel {channel}.");
            }
            // The light from the ground needs the sunlight of props.
            var still = camera with { Sunlight = new(up, new(.5f), new(.3f)), PropSunlight = false };
            Assert.IsTrue(Draw(still).SequenceEqual(Draw(still with { PropGroundReflectance = GroundReflectance })));
            Assert.IsNull(gpu.CaptureDred());

            byte[] Draw(VolumeCamera sample)
            {
                Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(sample, ++sequence, out var frame));
                var picture = GpuDevice.RenderOffscreen(gpu, 64, 64, frame);
                Assert.AreEqual(1, props.ReadStatistics().Draws);
                return picture.ColorAt(32, 32).ToArray();
            }
        }
        Assert.AreEqual(0L, props.ReadStatistics().NativeBytes);
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
    }
}
