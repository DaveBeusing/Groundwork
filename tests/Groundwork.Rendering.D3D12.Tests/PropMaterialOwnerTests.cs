using System.Numerics;
using Groundwork.Core;
using Groundwork.Platform.Windows;
using Groundwork.Rendering.Materials;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public Task WarpPublicPropMaterialOwnerLatchesWithoutTerrainAppearance() => VerifyPublicPropMaterialOwner(true);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public Task HardwarePublicPropMaterialOwnerLatchesWithoutTerrainAppearance() => VerifyPublicPropMaterialOwner(false);

    private static async Task VerifyPublicPropMaterialOwner(bool warp)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var token = timeout.Token;
        // openFloor is applied by VolumeRun only when an editable fixture source is installed.
        // Otherwise its default closed slab extends to z=8 and occludes the prop at z=3.
        using var run = new VolumeRun(editable: true, openFloor: true);
        var runtime = run.Fixture.Runtime;
        var limit = TimeSpan.FromSeconds(10);
        var context = new EngineModuleContext(run.Fixture.Clock, new RuntimeTimingLimits(limit, limit, limit),
            runtime.Reporter, runtime.StopControl);
        await using var window = new WindowsHostModule(new WindowsHostOptions($"Groundwork prop material owner {Guid.NewGuid():N}",
            TerrainWidth, TerrainHeight, 32), runtime.UiWake, runtime.RuntimeOwnership);
        var pendingFrame = new TaskCompletionSource<OffscreenFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        var residentFrame = new TaskCompletionSource<OffscreenFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var renderer = new D3D12Renderer(window, runtime.RuntimeOwnership, run.Terrain, 1,
            QualificationDiagnostics with { EnableResourceSnapshots = true, ObservedPropModel = 1, ObservedPropMaterial = 65537 },
            warp, TimeSpan.FromSeconds(15), null, null)
        {
            VolumePresentReadbackForTests = (sequence, _, pixels) =>
            {
                if (sequence == 2) pendingFrame.TrySetResult(pixels);
                if (sequence == 3) residentFrame.TrySetResult(pixels);
            },
        };
        // Plain volume terrain has no terrain appearance vertex stream. Only the prop has GWVA inputs.
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)], [0, 1, 2, 0, 2, 3]);
        var attributes = PropUvAttributes(.25f, 1);
        var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
            [new(new(1, 65537, 2, 40, 20, 24), mesh, mesh) { NearAttributes = attributes, FarAttributes = attributes }]);
        var textures = new D3D12TextureHandoff(new(4, 4, 4096, 4096, 4096, 512 * 1024, 1024 * 1024, 4));
        renderer.AttachPropCells(props);
        renderer.AttachTextureHandoff(textures);
        try
        {
            await window.InitializeAsync(context, token);
            await window.StartAsync(token);
            await renderer.InitializeAsync(context, token);
            await renderer.StartAsync(token);
            var view = run.Terrain.View;
            Assert.AreEqual(RenderSubmissionResult.Accepted, renderer.TrySubmitVolumeMask(view, 1, Vector4.Zero));
            await AwaitStatus(renderer, state => state.LastPresentedSequence == 1, token);
            await run.Publish(1, cut: false, renderer);
            using var terrain = run.Terrain.TryRead();
            Assert.IsNotNull(terrain);
            var cut = new D3D12TextureView(run.Terrain.WorldIdentity, terrain.Info.View, terrain.Info.TerrainRevision, terrain.Info.Generation);
            var texture = PropUvTexture(MaterialTextureSemantic.BaseColor, [255, 0, 0, 255]);
            var reference = new MaterialTextureReference(MaterialTextureSemantic.BaseColor, texture.AssetId);
            var target = new D3D12TextureTarget(D3D12TextureSlot.ForProp(65537, reference.Semantic), 1, reference);
            var descriptor = new PbrMaterialDescriptor(Vector3.One, 0, .8f, 1, Vector3.Zero, 1, new(baseColor: reference));
            Assert.IsTrue(textures.PublishMaterials(cut, new(1, []), new(1, [new(65537, descriptor)]), [target]));
            Assert.AreEqual(D3D12TextureResult.Accepted, textures.TryRequest(cut, target,
                new(256, 256, 4096, 128 * 1024, 128 * 1024), out var ticket));
            props.Publish(new(cut.World, 1, cut.TerrainRevision, cut.CoverageGeneration), [default]);
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(default, 1, out var request));
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(32, 32, 3),
                [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
            var camera = VolumeCameraAt(view, 32, 7);
            Assert.AreEqual(MeshReplacementSubmissionResult.Accepted,
                renderer.TrySubmitVolumeTerrain(terrain.Info.Generation, 2, camera));
            var pending = await pendingFrame.Task.WaitAsync(token);
            Assert.IsFalse(textures.TryGetResident(cut, target.Slot, out _));
            Assert.AreEqual(0UL, renderer.ReadTextureDiagnostics().UploadedBytes);
            Assert.AreEqual(1, props.ReadStatistics().Draws);
            Assert.IsTrue(renderer.TryReadResourceDiagnostics(out var initialResources));
            var viewport = renderer.Read();
            var x = viewport.AppliedWidth / 2; var y = viewport.AppliedHeight / 2;
            var sampleLocation = $"Viewport {viewport.AppliedWidth}x{viewport.AppliedHeight}, center ({x},{y}), depth {pending.DepthAt(x, y):R}";
            var numeric = pending.ColorAt(x, y).ToArray();
            Assert.IsLessThan(1f, pending.DepthAt(x, y));
            Assert.IsTrue(Math.Abs(numeric[0] - numeric[1]) <= 1 && numeric[1] > 16,
                $"Pending texture must retain numeric white material: {Convert.ToHexString(numeric)}. {sampleLocation}.");

            Assert.AreEqual(D3D12TextureResult.Accepted, textures.TryComplete(ticket, texture));
            while (!textures.TryGetResident(cut, target.Slot, out _)) await Task.Delay(10, token);
            Assert.AreEqual(RenderSubmissionResult.Accepted,
                renderer.TrySubmitVolumeCamera(terrain.Info.Generation, 3, camera));
            var resident = await residentFrame.Task.WaitAsync(token);
            var sampled = resident.ColorAt(x, y).ToArray();
            Assert.IsTrue(sampled[0] > sampled[1] + 16 && sampled[0] > sampled[2] + 16,
                $"Resident prop texture must reach the next frame: {Convert.ToHexString(sampled)}. {sampleLocation}.");
            Assert.AreEqual(pending.DepthAt(x, y), resident.DepthAt(x, y));
            Assert.AreEqual(0, props.ReadStatistics().UploadBytes);
            Assert.AreEqual(1, props.ReadStatistics().Draws);
            Assert.IsTrue(renderer.TryReadResourceDiagnostics(out var finalResources));
            Assert.AreEqual(initialResources.GetBalance(D3D12ResourceOwner.Props), finalResources.GetBalance(D3D12ResourceOwner.Props));
            Assert.AreEqual(initialResources.GetBalance(D3D12ResourceOwner.Terrain), finalResources.GetBalance(D3D12ResourceOwner.Terrain));
            Assert.AreEqual(65537u, finalResources.ObservedNearPropDraw.Material);
            Assert.IsGreaterThan(0UL, renderer.ReadTextureDiagnostics().UploadedBytes);
            await renderer.StopAsync(token);
            Assert.AreEqual(default(D3D12TextureUsage), textures.ReadUsage());
            Assert.AreEqual(0L, props.ReadStatistics().NativeBytes);
            var diagnostics = renderer.ReadDiagnostics();
            AssertPlanetAdapter(diagnostics.Adapter, warp);
            AssertCleanDiagnostics(diagnostics, diagnosticsRequested: true);
        }
        finally
        {
            runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
        }
    }
}
