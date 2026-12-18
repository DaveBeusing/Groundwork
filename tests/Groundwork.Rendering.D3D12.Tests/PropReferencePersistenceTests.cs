using System.Numerics;
using System.Security.Cryptography;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropReferencePersistenceTests
{
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void IdentityAndGeneralPackedRotationProduceStablePixelControls(bool warp)
    {
        Span<byte> depth = stackalloc byte[4];
        foreach (var rotation in new[] { Quaternion.Identity, Quaternion.CreateFromYawPitchRoll(.3f, .4f, .7f) })
        {
            var mesh = RenderMesh.Create([new(-1, -.7f, 0), new(.8f, -.4f, 0), new(.2f, 1, 0)], [0, 1, 2],
                [0xff0000ff, 0xff00ff00, 0xffff0000]);
            var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1, [new(new(1, 1, 2, 40, 20, 24), mesh, mesh)]);
            props.Publish(new(Guid.NewGuid(), 1, 1, 1), [default]);
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(default, 1, out var request));
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(0, 0, -5),
                [new(0, 0, Vector3.Zero, rotation, .8f, uint.MaxValue)]));
            using var gpu = new GpuDevice(warp, enableDebugLayer: true, region: new([new(RenderMesh.Create([], []), Vector3.Zero)]));
            gpu.PropStream = props;
            var view = new VolumeViewIdentity(1, 1, PlanetLocalFrame.Create(default));
            gpu.PropTerrain = new(1, 1, view, default, 1, "props");
            var camera = new VolumeCamera(view, default, -Vector3.UnitZ, Vector3.UnitY,
                MathF.PI / 4, .1f, 100, Vector4.One, Vector4.Zero);
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, 1, out var frame));
            var image = GpuDevice.RenderOffscreen(gpu, 64, 64, frame);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            for (var y = 0; y < 64; y++)
                for (var x = 0; x < 64; x++)
                {
                    hash.AppendData(image.ColorAt(x, y));
                    BitConverter.TryWriteBytes(depth, image.DepthAt(x, y));
                    hash.AppendData(depth);
                }
            Console.WriteLine($"PROP ROTATION PIXELS: warp={warp}; identity={rotation == Quaternion.Identity}; sha256={Convert.ToHexString(hash.GetHashAndReset())}");
        }
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void RetiredMappedReferencesSurviveSequencesAndUpdateOnRebaseWithoutPixelChanges(bool warp)
    {
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0)], [0, 1, 2]);
        var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1, [new(new(1, 1, 2, 40, 20, 24), mesh, mesh)]);
        props.Publish(new(Guid.NewGuid(), 1, 1, 1), [default]);
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(default, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(0, 0, -5),
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
        var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
            region: new([new(mesh, new(0, 0, -10))]));
        using (gpu)
        {
            Assert.IsTrue(gpu.DebugLayerEnabled && gpu.DredEnabled);
            gpu.PropStream = props;
            var baseline = Draw(1, 0);
            Assert.AreEqual(16, props.ReadStatistics().MetadataBytes);
            var repeat = Draw(2, 0);
            Assert.AreEqual(0, props.ReadStatistics().MetadataBytes);
            Assert.AreEqual(0, props.ReadStatistics().PayloadBytes);
            var rebased = Draw(3, 8);
            Assert.AreEqual(16, props.ReadStatistics().MetadataBytes);
            for (var y = 0; y < 64; y++)
                for (var x = 0; x < 64; x++)
                {
                    Assert.IsTrue(baseline.ColorAt(x, y).SequenceEqual(repeat.ColorAt(x, y)));
                    Assert.AreEqual(baseline.DepthAt(x, y), repeat.DepthAt(x, y));
                    Assert.IsTrue(baseline.ColorAt(x, y).SequenceEqual(rebased.ColorAt(x, y)));
                    Assert.AreEqual(baseline.DepthAt(x, y), rebased.DepthAt(x, y));
                }
            Draw(4, 8);
            Assert.AreEqual(0, props.ReadStatistics().MetadataBytes);
        }
        Assert.IsNotNull(gpu.FinalDebugSummary);
        Console.WriteLine($"PROP NATIVE: warp={warp}; {gpu.FinalDebugSummary}");
        // Offscreen targets now carry matching optimized clear metadata.
        // Retain diagnostics and reject every warning, including historical ID820.
        foreach (var detail in gpu.FinalDebugSummary.Details) Console.WriteLine($"PROP WARNING: {detail.Id} {detail.Name}: {detail.Description}");
        Assert.AreEqual(0UL, gpu.FinalDebugSummary.Warnings);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary.Discarded);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary.DetailsOmitted);
        Assert.IsEmpty(gpu.FinalDebugSummary.Details);
        Assert.AreEqual(0, gpu.FinalDebugSummary.LiveObjectReportResult);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary.Errors);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary.Corruption);
        Assert.AreEqual(0, gpu.FinalDebugSummary.LiveChildObjects);

        OffscreenFrame Draw(ulong sequence, long originX)
        {
            var view = new VolumeViewIdentity(1, sequence, PlanetLocalFrame.Create(new(originX, 0, 0)));
            gpu.PropTerrain = new(1, 1, view, default, 1, "props");
            var camera = new VolumeCamera(view, default, -Vector3.UnitZ, Vector3.UnitY,
                MathF.PI / 4, .1f, 100, Vector4.One, Vector4.Zero);
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, sequence, out var frame));
            return GpuDevice.RenderOffscreen(gpu, 64, 64, frame);
        }
    }
}
