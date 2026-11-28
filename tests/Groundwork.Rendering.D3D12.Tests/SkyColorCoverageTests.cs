using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpOpaqueAndSkyReplaceClearWithIdenticalPixels() => VerifySkyColorCoverage(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaOpaqueAndSkyReplaceClearWithIdenticalPixels() => VerifySkyColorCoverage(false);

    [TestMethod]
    public void WarpOpaqueAndSkyRetrySkipsRejectedTransparentPropCut()
    {
        var mesh = RenderMesh.Create([new(-.5f, -.5f, 0), new(.5f, -.5f, 0), new(0, .5f, 0)], [0, 1, 2]);
        var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
            [new(new(1, 1, 1, 40, 6, 8), mesh, mesh) { Transparent = true }]);
        var publication = new PropPublication(Guid.NewGuid(), 1, 1, 1);
        var key = new PropCellKey(0, 0, 0);
        props.Publish(publication, [key]);
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(0, 0, -5),
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, 0x800000ff)]));
        var attempts = new List<int>();
        var hooks = new GpuRetirementTestHooks(BeforeValidateRecordedBindings: (sequence, attempt) =>
        {
            if (sequence != 2)
                return;

            attempts.Add(attempt);
            if (attempt == 0)
                props.Publish(publication with { CoverageGeneration = 2 }, []);
        });
        var ledger = new ResourceDiagnostics();
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            region: new([new(RenderMesh.Create([], []), Vector3.Zero)]), retirementHooks: hooks,
            resourceDiagnostics: ledger, twilightPreview: true, skySolarTable: true);
        gpu.PropStream = props;
        Draw(1);
        Assert.IsTrue(ledger.TryRead(out var before));
        Assert.IsTrue(before.TryGetPass(GpuPassPlan.TransparentProps, out var transparent));
        Assert.AreEqual(1, transparent.Barriers);
        Draw(2);
        Assert.HasCount(2, attempts);
        Assert.AreEqual(0, attempts[0]);
        Assert.AreEqual(1, attempts[1]);
        Assert.IsTrue(ledger.TryRead(out var after));
        Assert.AreEqual(2UL, after.FrameSequence);
        Assert.IsTrue(after.TryGetPass(GpuPassPlan.Sky, out var sky));
        Assert.AreEqual(2, sky.Barriers);
        Assert.IsFalse(after.TryGetPass(GpuPassPlan.Props, out _));
        Assert.IsFalse(after.TryGetPass(GpuPassPlan.TransparentProps, out _));
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);

        void Draw(ulong sequence)
        {
            var view = new VolumeViewIdentity(1, sequence, PlanetLocalFrame.Create(default));
            gpu.PropTerrain = new(1, 1, view, default, 1, "props");
            var camera = new VolumeCamera(view, default, -Vector3.UnitZ, Vector3.UnitY,
                MathF.PI / 4, 0.1f, 100, Vector4.One, Vector4.Zero) { Sky = SkyFixture() };
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, sequence, out var frame));
            GpuDevice.RenderOffscreen(gpu, 64, 64, frame);
        }
    }

    private static void VerifySkyColorCoverage(bool warp)
    {
        using var clear = new GpuDevice(warp: warp, enableDebugLayer: true, enableDred: true,
            twilightPreview: true, skySolarTable: true, replaceSkyColorClear: false);
        using var covered = new GpuDevice(warp: warp, enableDebugLayer: true, enableDred: true,
            twilightPreview: true, skySolarTable: true);
        AssertPlanetAdapter(covered.Adapter, warp);
        var sky = SkyFixture() with
        {
            EyeMeters = new(0, 4097, 0),
            AtmosphereRadiusMeters = 4208,
            RayleighHeightMeters = 40,
            AerosolHeightMeters = 14,
            SunDirection = Vector3.Normalize(new(0, -.02f, -1)),
        };
        var scene = new RenderScene(Matrix4x4.CreateScale(1.25f, 0.8f, 0.7f) *
            Matrix4x4.CreateTranslation(-0.35f, 0, -2.8f),
            new(0.2f, 0.4f, 0.6f, 1), Matrix4x4.Identity, 1, 0.1f, 15);

        var comparedFallback = false;
        var comparedAtlas = false;
        for (ulong sequence = 1; sequence <= 12; sequence++)
        {
            var width = sequence % 2 == 0 ? 161 : 163;
            var height = width == 161 ? 97 : 99;
            var frame = new RenderFrame(sequence, new Vector4(1, 0, 1, .125f), scene) { Sky = sky };
            var clearDraws = clear.SkySolarTableDrawsForTests;
            var coveredDraws = covered.SkySolarTableDrawsForTests;
            var expected = GpuDevice.RenderOffscreen(clear, width, height, frame);
            var actual = GpuDevice.RenderOffscreen(covered, width, height, frame);
            var clearUsedAtlas = clear.SkySolarTableDrawsForTests != clearDraws;
            var coveredUsedAtlas = covered.SkySolarTableDrawsForTests != coveredDraws;
            // One owner may complete the shared upload in the middle of a pair.
            if (clearUsedAtlas != coveredUsedAtlas)
                continue;
            comparedFallback |= !coveredUsedAtlas;
            comparedAtlas |= coveredUsedAtlas;
            var foreground = 0;
            var background = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                Assert.IsTrue(actual.ColorAt(x, y).SequenceEqual(expected.ColorAt(x, y)),
                    $"RGBA mismatch at {x},{y} in frame {sequence}.");
                Assert.AreEqual(expected.DepthAt(x, y), actual.DepthAt(x, y));
                if (expected.DepthAt(x, y) < 1)
                    foreground++;
                else
                    background++;
            }
            Assert.IsGreaterThan(0, foreground);
            Assert.IsGreaterThan(0, background);
        }
        Assert.IsTrue(comparedFallback, "No matched exact fallback frames.");
        Assert.IsTrue(comparedAtlas, "No matched atlas frames.");
        Assert.IsNull(clear.CaptureDred());
        Assert.IsNull(covered.CaptureDred());
        clear.Dispose();
        // The two renderer owners share the native device. Check its live
        // object report after closing the final owner of the comparison.
        covered.Dispose();
        AssertCleanDiagnostics(new(covered.Adapter, covered.DebugLayerEnabled, covered.DredEnabled,
            covered.FinalDebugSummary, null), true);
    }
}
