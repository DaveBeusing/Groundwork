using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using Groundwork.Rendering.Materials;
using Groundwork.Rendering.Textures;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpOpticalTexturePartialPipelineFailureCanRetryAndDispose()
    {
        const int unsupported = unchecked((int)0x887A0004);
        var selectMode = typeof(GpuDevice).GetMethod("SetOpticalPipelineMode", BindingFlags.Instance | BindingFlags.NonPublic)!;
        foreach (var selected in new[] { false, true })
        {
            var diagnostics = new ResourceDiagnostics();
            using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
                opticalPreview: true, twilightPreview: true, resourceDiagnostics: diagnostics);
            Assert.IsTrue(gpu.DebugLayerEnabled);
            var texture = OpticalFailureTexture();
            Assert.IsTrue(gpu.TryGetTextureRequirements(texture, out var requirements));
            var failures = 0;
            gpu.TexturePreparationFailureForTests = step =>
            {
                if (step != GpuTexturePreparationStep.Pipeline) return null;
                failures++;
                return unsupported;
            };
            // Exercise the real texture-preparation rollback after the first original/peer pair.
            // The format-mode seam changes no queue state; failed preparation cannot submit.
            selectMode.Invoke(gpu, [selected]);
            try
            {
                Assert.IsFalse(gpu.TrySubmitTexture(texture, 1, requirements, out var unsubmitted));
                Assert.AreEqual(default, unsubmitted);
                Assert.IsFalse(gpu.HasTextureCopy);
                Assert.IsTrue(gpu.IsIdle);
            }
            finally { selectMode.Invoke(gpu, [false]); }
            Assert.AreEqual(1, failures);
            gpu.TexturePreparationFailureForTests = null;
            Assert.IsTrue(gpu.TrySubmitTexture(texture, 1, requirements, out var ticket));
            Assert.AreEqual(ticket, OpticalFailureAwaitTexture(gpu));
            Assert.IsTrue(gpu.SetFrameTexture(ticket, 1));
            var scene = new RenderScene(Matrix4x4.CreateTranslation(0, 0, -3), Vector4.One,
                Matrix4x4.Identity, 1, .2f, 20);
            var legacy = GpuDevice.RenderOffscreen(gpu, 64, 64, new RenderFrame(1, Vector4.Zero, scene));
            Assert.AreEqual((byte)255, legacy.ColorAt(32, 32)[0]);
            Assert.AreEqual((byte)0, legacy.ColorAt(32, 32)[1]);
            Assert.IsLessThan(1f, legacy.DepthAt(32, 32));
            Assert.IsTrue(gpu.TryReleaseTexture(ticket));
            var sky = OpticalFailureSky();
            GpuDevice.RenderOffscreen(gpu, 64, 64, new RenderFrame(2, Vector4.Zero) { Sky = sky });
            Assert.AreEqual(D3D12OpticalStatus.Ready, gpu.OpticalStatusForTests);
            Assert.IsNull(gpu.CaptureDred());
            gpu.Dispose();
            AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
            Assert.IsTrue(diagnostics.TryRead(out var released));
            Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.Optical).Live);
            Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.Optical).Retained);
        }
    }

    [TestMethod]
    public void WarpOpticalPeerExhaustionSubmitsSameFrameThroughLegacyFallback()
    {
        const int outOfMemory = unchecked((int)0x8007000E);
        var diagnostics = new ResourceDiagnostics();
        var executed = new List<ulong>();
        using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true,
            opticalPreview: true, twilightPreview: true, resourceDiagnostics: diagnostics,
            retirementHooks: new(BeforeExecute: executed.Add), region: OpticalFailurePlane());
        Assert.IsTrue(gpu.DebugLayerEnabled);
        var sky = OpticalFailureSky();
        var eye = sky.EyeMeters;
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One,
            Matrix4x4.CreateLookAt(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY), 1, .2f, 2000)
        {
            PropOrigin = new(eye.X, eye.Y, eye.Z),
            PropEye = new(eye.X, eye.Y, eye.Z),
            TerrainMaterial = new PbrMaterialDescriptor(Vector3.One, 0, 1, 1, Vector3.Zero, 1),
            Fog = new(new(.1f, .2f, .3f), 1, 20, .25f),
        };
        var failures = 0;
        gpu.OpticalPipelineCreationFailureForTests = () => { failures++; return outOfMemory; };
        var requested = new RenderFrame(1, Vector4.Zero, scene) { Sky = sky };
        var fallback = GpuDevice.RenderOffscreen(gpu, 64, 64, requested);
        Assert.AreEqual(1, failures, "The cold terrain-PBR HDR peer must reach the injected preparation failure.");
        Assert.AreEqual(D3D12OpticalStatus.LegacyFallback, gpu.OpticalStatusForTests);
        Assert.IsTrue(diagnostics.TryRead(out var submitted));
        Assert.AreEqual(requested.Sequence, submitted.FrameSequence);
        Assert.AreEqual(D3D12OpticalStatus.LegacyFallback, submitted.OpticalStatus);
        CollectionAssert.AreEqual(new[] { requested.Sequence }, executed);
        gpu.OpticalPipelineCreationFailureForTests = null;
        var legacy = GpuDevice.RenderOffscreen(gpu, 64, 64,
            new RenderFrame(2, Vector4.Zero, scene) { Sky = sky with { Optical = null, Aurora = null } });
        for (var y = 0; y < 64; y++)
        for (var x = 0; x < 64; x++)
        {
            Assert.IsTrue(fallback.ColorAt(x, y).SequenceEqual(legacy.ColorAt(x, y)),
                "Fallback must preserve legacy material/fog output rather than optical draw constants.");
            Assert.AreEqual(legacy.DepthAt(x, y), fallback.DepthAt(x, y));
        }
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
        Assert.IsTrue(diagnostics.TryRead(out var released));
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.Optical).Live);
        Assert.AreEqual(0, released.GetBalance(D3D12ResourceOwner.Optical).Retained);
    }

    private static RenderSky OpticalFailureSky() => new(new(0, 0, 4396), -Vector3.UnitZ, Vector3.UnitY,
        1, 4096, 4440, 64, 32, Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.Zero,
        Vector3.UnitX, 0, .01f, 7)
    {
        Celestial = new(Quaternion.Identity, 0, 0),
        Aurora = new(Quaternion.Identity, 0, 7, 1, 64, 96, 4),
        Optical = new(1),
    };

    private static RenderMeshRegion OpticalFailurePlane()
    {
        var normal = PackedTerrainNormal.Encode(Vector3.UnitZ);
        var mesh = RenderMesh.CreateWithTerrainNormals(
            [new(-400, -400, -300), new(400, -400, -300), new(400, 400, -300), new(-400, 400, -300)],
            [0, 1, 2, 0, 2, 3], [], [normal, normal, normal, normal]);
        return new([new(mesh, Vector3.Zero)]);
    }

    private static GpuTextureIdentity OpticalFailureAwaitTexture(GpuDevice gpu)
    {
        var started = Stopwatch.GetTimestamp();
        GpuTextureIdentity identity;
        while (!gpu.TryRetireTextureCopy(out identity))
        {
            Assert.IsLessThan(TimeSpan.FromSeconds(10), Stopwatch.GetElapsedTime(started));
            Thread.Sleep(1);
        }
        return identity;
    }

    private static CookedTexture OpticalFailureTexture()
    {
        var tga = new byte[18 + 4 * 4 * 4];
        tga[2] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(tga.AsSpan(12), 4);
        BinaryPrimitives.WriteUInt16LittleEndian(tga.AsSpan(14), 4);
        tga[16] = 32;
        tga[17] = 0x28;
        for (var offset = 18; offset < tga.Length; offset += 4)
        {
            tga[offset + 2] = 255;
            tga[offset + 3] = 255;
        }
        var limits = new TextureLimits(4_000_000, 4_000_000, 4_000_000, 16_384, 16);
        Assert.AreEqual(TextureCookError.None, TextureCooker.CookTga32(tga,
            new(TextureColorSpace.Linear, TextureSemantic.Color, 1), limits, out var texture));
        Assert.IsNotNull(texture);
        return texture;
    }
}
