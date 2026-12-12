using System.Numerics;
using Groundwork.Rendering.Materials;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public Task WarpPrecisePropPositionOrdinaryRealRadiusPreservesLegacyPixels() => VerifyPrecisePropPositionNative(true, false);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public Task WarpPrecisePropPositionMaterialRealRadiusPreservesLegacyPixels() => VerifyPrecisePropPositionNative(true, true);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public Task HardwarePrecisePropPositionOrdinaryRealRadiusPreservesLegacyPixels() => VerifyPrecisePropPositionNative(false, false);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public Task HardwarePrecisePropPositionMaterialRealRadiusPreservesLegacyPixels() => VerifyPrecisePropPositionNative(false, true);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public Task WarpPrecisePropPositionBoundsOrdinaryPreservesLegacyPixels() => VerifyPrecisePropPositionNative(true, false, true);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public Task WarpPrecisePropPositionBoundsMaterialPreservesLegacyPixels() => VerifyPrecisePropPositionNative(true, true, true);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public Task HardwarePrecisePropPositionBoundsOrdinaryPreservesLegacyPixels() => VerifyPrecisePropPositionNative(false, false, true);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public Task HardwarePrecisePropPositionBoundsMaterialPreservesLegacyPixels() => VerifyPrecisePropPositionNative(false, true, true);

    private static async Task VerifyPrecisePropPositionNative(bool warp, bool material, bool boundsSeparation = false)
    {
        // Missing or merely source-declared precision is a failed prerequisite,
        // never a reason to skip or inject an admission flag into the device.
        foreach (var variant in new[] { false, true })
        {
            using var shader = typeof(GpuDevice).Assembly.GetManifestResourceStream(
                variant ? "PropsMaterial.vs.dxil" : "Props.vs.dxil");
            Assert.IsNotNull(shader);
            var bytes = new byte[checked((int)shader.Length)];
            shader.ReadExactly(bytes);
            Assert.IsTrue(GpuPropPositionProfile.Matches(bytes, variant),
                "Both actual embedded vertex arrays require an admitted independently reviewed compiled profile.");
        }

        await using var run = await VolumeAuroraNativeRun.Start(warp, dormantGhosts: true, preciseMaterialProps: material);
        try
        {
            var props = run.Props!;
            var camera = run.Camera();
            var emptyFrame = await run.Draw(camera);
            var emptyPixels = emptyFrame.Pixels;
            // The true variant remains inside the radius2 precise sphere but puts the
            // actual authored XY triangle/square beyond the near ball along negative Z.
            // Dyadic offsets preserve the exact public placement representation.
            var center = new PropPoint(camera.Position.X, camera.Position.Y + (boundsSeparation ? 1.125 : 3),
                camera.Position.Z - (boundsSeparation ? 1.625 : 0));
            var eye = new PropPoint(camera.Position.X, camera.Position.Y, camera.Position.Z);
            Assert.AreEqual(boundsSeparation ? 3.90625d : 9d, center.RelativeTo(eye).LengthSquared);
            Assert.AreEqual(2f, props.Assets[0].Model.Radius);
            // Reconstruct the canonical frame from exactly the camera/sequence
            // just submitted, using the same actual factory as the renderer.
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, emptyFrame.Sequence, out var canonicalFrame));
            Assert.IsNotNull(canonicalFrame.Scene);
            var scene = canonicalFrame.Scene.Value;
            Assert.AreEqual(Matrix4x4.Identity, scene.World);
            Assert.IsNotNull(scene.PropOrigin);
            var actualSceneOrigin = scene.PropOrigin.Value;
            Assert.AreEqual(default(PropPoint), actualSceneOrigin);
            var cellOrigin = default(PropPoint);
            var translation = new Vector3((float)center.X, (float)center.Y, (float)center.Z);
            Assert.AreEqual(center, new PropPoint(cellOrigin.X + translation.X,
                cellOrigin.Y + translation.Y, cellOrigin.Z + translation.Z),
                "Changing the placement representation must preserve the exact physical actor center.");
            var actualOriginContext = new PropPrecisePositionContext(actualSceneOrigin);
            var oldRadius = Math.BitIncrement(4d * props.Assets[0].Model.Radius);
            Assert.IsFalse(actualOriginContext.TryRadius(center, eye, Vector3.Zero, 2, oldRadius, out _),
                "The retained center-origin representation remains outside the unchanged precise context; it cannot be used to bypass admission.");
            Assert.IsTrue(actualOriginContext.TryRadius(cellOrigin, eye, translation, 2, oldRadius, out var preciseRadius),
                "The corrected public placement must satisfy the unchanged domain with the actual frame origin.");
            // Rotate the actual authored XY mesh to face this Y-forward camera.
            // No camera, world, admission, matrix or radius override is involved.
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(default, 1, out var actor));
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(actor, cellOrigin,
                [new(0, 0, translation, Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2), 1, uint.MaxValue)]));
            PropInstanceData installedData = default;
            if (boundsSeparation)
            {
                // Observe the exact publicly staged payload before native upload; no test
                // supplies or changes a renderer admission/context/compiled-profile flag.
                lock (props.Gate)
                {
                    var staged = new PropInstanceData[1];
                    Assert.AreEqual(PropCellResult.Accepted, props.Admission.CopyStaged(actor, staged, out var count, out var stagedOrigin));
                    Assert.AreEqual(1, count);
                    Assert.AreEqual(cellOrigin, stagedOrigin);
                    installedData = staged[0];
                }
            }
            _ = await run.Draw(camera); // Actual native payload/geometry upload and install.
            var legacy = await run.Draw(camera);
            Assert.AreEqual(1, props.ReadStatistics().Draws);
            Assert.AreEqual(1, props.ReadStatistics().Instances);
            Assert.AreEqual(0, props.ReadStatistics().UploadBytes);
            Assert.IsFalse(props.TryGetOpticalOpaqueBoundsDiagnostic(run.Terrain.WorldIdentity, run.Installed,
                eye, 0, out _, out var broadRefusal));
            Assert.AreEqual(PropOpticalRefusalReason.CameraBoundsOverlap, broadRefusal,
                "This actual resident instance must reproduce the unchanged generic old4R refusal.");

            if (boundsSeparation)
            {
                var relative = cellOrigin.RelativeTo(eye);
                var t = installedData.Translation;
                var guard = Math.ScaleB(Math.Abs(relative.X) + Math.Abs(relative.Y) + Math.Abs(relative.Z) +
                    Math.Abs(t.X) + Math.Abs(t.Y) + Math.Abs(t.Z) + oldRadius + 1, -16);
                var distance = Math.Sqrt(center.RelativeTo(eye).LengthSquared);
                var inflated = Math.BitIncrement(preciseRadius + guard);
                Assert.IsLessThanOrEqualTo(Math.BitIncrement(inflated), distance,
                    "This true variant must fail the existing precise sphere, not merely the old4R sphere.");
                Assert.IsTrue(PropOpticalModelBounds.TryCreate(props.Assets[0].Near, props.Assets[0].Far, out var bounds));
                Assert.AreEqual(0f, bounds.Minimum.Z);
                Assert.AreEqual(0f, bounds.Maximum.Z, "Both actual authored meshes lie in the unchanged local XY plane.");
                Assert.IsTrue(PropPreciseBoundsSeparation.TryEnclose(bounds, actualOriginContext, cellOrigin, eye, installedData,
                    out var minimum, out var maximum));
                var eyeLocalZ = eye.Z - actualSceneOrigin.Z;
                Assert.IsGreaterThan(0.5d, eyeLocalZ - maximum.Z,
                    "The actual registered plane must have a certified negative-Z gap, not an assumed quaternion displacement allowance.");
                Assert.IsTrue(PropPreciseBoundsSeparation.TrySeparate(bounds, actualOriginContext, cellOrigin, eye, installedData, 0, guard));
                Assert.IsTrue(props.TryGetPreciseOpticalOpaqueBoundsDiagnostic(run.Terrain.WorldIdentity, run.Installed,
                    eye, 0, actualOriginContext, out _, out var separatedReason),
                    "The real registered stream must use the new fallback after this genuine sphere overlap.");
                Assert.AreEqual(PropOpticalRefusalReason.None, separatedReason);
                Console.WriteLine(FormattableString.Invariant(
                    $"Precise bounds native fixture material={material} distanceSquared=3.90625 radius=2 preciseRadius={preciseRadius:R} guard={guard:R} distance={distance:R} boxMinX={minimum.X:R} boxMinY={minimum.Y:R} boxMinZ={minimum.Z:R} boxMaxX={maximum.X:R} boxMaxY={maximum.Y:R} boxMaxZ={maximum.Z:R}"));
            }

            var active = await run.Draw(camera with { Sky = VolumeAuroraNativeRun.Sky() });
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterSky, active.Snapshot.OpticalStatus,
                $"Actual finite compiled-profile actor admission failed: {active.Snapshot.VolumeOpticalReason}.");
            Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.AdmittedRasterSamples, active.Snapshot.VolumeOpticalReason);
            Assert.IsTrue(active.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
            var actualActorPixels = 0;
            var changedSky = 0;
            for (var y = 0; y < legacy.Pixels.Height; y++)
            for (var x = 0; x < legacy.Pixels.Width; x++)
            {
                var depth = legacy.Pixels.DepthAt(x, y);
                Assert.AreEqual(depth, active.Pixels.DepthAt(x, y), "Canonical opaque depth must remain bit-identical.");
                if (depth != emptyPixels.DepthAt(x, y)) actualActorPixels++;
                if (depth != 1)
                    Assert.IsTrue(legacy.Pixels.ColorAt(x, y).SequenceEqual(active.Pixels.ColorAt(x, y)),
                        $"Opaque RGBA8 differs at ({x},{y}); material={material}.");
                else if (!legacy.Pixels.ColorAt(x, y).SequenceEqual(active.Pixels.ColorAt(x, y))) changedSky++;
            }
            Assert.IsGreaterThan(0, actualActorPixels, "The actor must really rasterize, not merely pass CPU admission offscreen.");
            Assert.IsGreaterThan(0, changedSky, "The optical path must really produce admitted emission.");
            var dormant = await run.Draw(camera with { Sky = VolumeAuroraNativeRun.Sky(activity: 0) });
            AssertVolumeAuroraSame(legacy.Pixels, dormant.Pixels);
            Assert.IsFalse(dormant.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
            Assert.AreEqual(1, run.Executions[active.Sequence]);

            // Real public request invalidates the previously installed empty second cell.
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(new(1, 0, 0), 1, out _));
            var pendingLegacy = await run.Draw(camera);
            var pending = await run.Draw(camera with { Sky = VolumeAuroraNativeRun.Sky() });
            Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.ActorInitialPendingWork, pending.Snapshot.VolumeOpticalReason);
            Assert.AreEqual(D3D12OpticalStatus.UnsupportedCoverage, pending.Snapshot.OpticalStatus);
            AssertVolumeAuroraSame(pendingLegacy.Pixels, pending.Pixels);
            Assert.IsFalse(pending.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
            Assert.AreEqual(1, run.Executions[pending.Sequence]);

            // A real mismatched publication cannot reuse the earlier bound/profile.
            _ = AdvancePreciseFixturePublication(props, [default, new(1, 0, 0)]);
            var mismatchLegacy = await run.Draw(camera);
            var mismatch = await run.Draw(camera with { Sky = VolumeAuroraNativeRun.Sky() });
            Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.ActorInitialPublicationMismatch, mismatch.Snapshot.VolumeOpticalReason);
            Assert.AreEqual(D3D12OpticalStatus.UnsupportedCoverage, mismatch.Snapshot.OpticalStatus);
            AssertVolumeAuroraSame(mismatchLegacy.Pixels, mismatch.Pixels);
            Assert.IsFalse(mismatch.Snapshot.TryGetPass(GpuPassPlan.OpticalComposite, out _));
            Assert.AreEqual(1, run.Executions[mismatch.Sequence]);
        }
        catch (Exception primary) { LogVolumeAuroraPrimaryFailure(primary); throw; }
        // Reused fixture disposes the retained session before the owner report and
        // asserts Optical Live=Retained=0 plus strict Debug/DRED live-object cleanup.
    }

    [TestMethod]
    public void PrecisePropFixturePublicationOrderingPreservesMismatchFallback()
    {
        var mesh = RenderMesh.Create([new Vector3(-1, 0, 0), new(1, 0, 0), new(0, 1, 0)], [0u, 1u, 2u]);
        var props = new D3D12PropCells(new(2, 2, 2, 2, 2), 1, 42, 1,
            [new(new(1, 1, 2, 40, 10, 15), mesh, mesh)]);
        var world = new Guid("a894f1ea-ddc4-48b2-bd56-f81c405e25c4");
        var original = new PropPublication(world, 1, 1, 1);
        PropCellKey[] coverage = [default, new(1, 0, 0)];
        props.Publish(original, coverage);
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(new(1, 0, 0), 1, out var pending));
        lock (props.Gate)
        {
            Assert.ThrowsExactly<ArgumentException>(() => props.Publish(
                original with { TerrainRevision = checked(original.TerrainRevision + 1) }, coverage));
            Assert.AreEqual(original, props.Publication,
                "A failed fixture mutation must not change the actual publication cut.");
        }
        var next = AdvancePreciseFixturePublication(props, coverage);
        Assert.AreEqual(original.World, next.World);
        Assert.AreEqual(original.RendererEpoch, next.RendererEpoch);
        Assert.AreEqual(checked(original.TerrainRevision + 1), next.TerrainRevision);
        Assert.AreEqual(checked(original.CoverageGeneration + 1), next.CoverageGeneration);
        Assert.AreEqual(PropCellResult.Stale, props.TryStage(pending, default, []));
        var installed = new VolumePublicationInfo(1, 1, new(1, 1, default), default, 2, new string('a', 64));
        Assert.IsFalse(props.TryGetPreciseOpticalOpaqueBoundsDiagnostic(world, installed, new(152, 0, 0), 0,
            new PropPrecisePositionContext(default), out _, out var reason));
        Assert.AreEqual(PropOpticalRefusalReason.PublicationMismatch, reason,
            "The valid newer actor cut must fail against the unchanged installed terrain cut.");
    }

    private static PropPublication AdvancePreciseFixturePublication(D3D12PropCells props,
        ReadOnlySpan<PropCellKey> coverage)
    {
        lock (props.Gate)
        {
            var current = props.Publication;
            var next = current with
            {
                TerrainRevision = checked(current.TerrainRevision + 1),
                CoverageGeneration = checked(current.CoverageGeneration + 1),
            };
            props.Publish(next, coverage);
            Assert.AreEqual(next, props.Publication);
            return next;
        }
    }
    private static D3D12PropAsset CreatePreciseMaterialNativeAsset()
    {
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)], [0, 1, 2, 0, 2, 3]);
        var attributes = PropUvAttributes(.25f, 1);
        return new(new(1, 1, 2, 40, 10, 15), mesh, mesh) { NearAttributes = attributes, FarAttributes = attributes };
    }

    private static void PublishPrecisePropNativePalette(D3D12TextureHandoff textures, Guid world, VolumePublicationInfo installed)
    {
        var view = new D3D12TextureView(world, installed.View, installed.TerrainRevision, installed.Generation);
        var descriptor = new PbrMaterialDescriptor(new(.7f, .2f, .1f), 0, .8f, 1, new(.05f), 1, new());
        Assert.IsTrue(textures.PublishMaterials(view, new(1, []), new(1, [new(1, descriptor)]), []));
    }
}
