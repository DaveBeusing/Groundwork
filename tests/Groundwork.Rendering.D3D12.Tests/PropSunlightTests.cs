using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    public void WarpPropSunlightFollowsTheDirectionOfTheTriangle(bool preview, bool mirrored)
    {
        // The triangle faces the eye. Both windings must look the same, because leaves are thin.
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0)], mirrored ? [0, 2, 1] : [0, 1, 2]);
        var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1, [new(new(1, 1, 2, 40, 20, 24), mesh, mesh)]);
        var key = default(PropCellKey);
        props.Publish(new(Guid.NewGuid(), 1, 1, 1), [key]);
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(0, 0, -5),
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
        var gpu = new GpuDevice(true, enableDebugLayer: true, enableDred: true,
            region: new([new(RenderMesh.Create([], []), Vector3.Zero)]), twilightPreview: preview);
        using (gpu)
        {
            gpu.PropStream = props;
            var view = new VolumeViewIdentity(1, 1, PlanetLocalFrame.Create(default));
            gpu.PropTerrain = new(1, 1, view, default, 1, "props");
            var camera = new VolumeCamera(view, default, -Vector3.UnitZ, Vector3.UnitY,
                MathF.PI / 4, 0.1f, 100, Vector4.One, Vector4.Zero);
            ulong sequence = 0;

            AreClose(255, Read(Vector3.UnitZ, true), "A prop that faces the sun must get all of its light.");
            AreClose(0.6 * 255, Read(new(0, 0.8660254f, 0.5f), true), "Half of the direct light must reach a prop at 60 degrees.");
            AreClose(0.6 * 255, Read(new(-0.8660254f, 0, 0.5f), true), "The light must not depend on the side.");
            AreClose(0.2 * 255, Read(-Vector3.UnitZ, true), "A prop with the sun behind it must keep only the ambient light.");
            AreClose(255, Read(-Vector3.UnitZ, false), "Without the option every side keeps the full light.");
            // The prop is 5 m away. At a range of 5 m half of the light is left.
            AreClose((0.2 + 0.8 * 0.995 * 0.4985) * 255, Draw(camera with
            {
                Sunlight = new(Vector3.UnitZ, new(0.8f), new(0.2f)) { EyeRangeMeters = 5 }, PropSunlight = true,
            }), "A prop must get the light of a lamp at the eye.");
            Assert.AreEqual(255, Draw(camera with { PropSunlight = true }), "The option needs sunlight.");
            Assert.IsNull(gpu.CaptureDred());

            int Read(Vector3 sun, bool enabled) =>
                Draw(camera with { Sunlight = new(sun, new(0.8f), new(0.2f)), PropSunlight = enabled });

            int Draw(VolumeCamera sample)
            {
                Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(sample, ++sequence, out var frame));
                var picture = GpuDevice.RenderOffscreen(gpu, 64, 64, frame);
                Assert.AreEqual(1, props.ReadStatistics().Draws);
                return picture.ColorAt(32, 32)[0];
            }
        }
        Assert.AreEqual(0L, props.ReadStatistics().NativeBytes);
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);

        static void AreClose(double expected, int actual, string message) => Assert.AreEqual(expected, actual, 2.0, message);
    }
}
