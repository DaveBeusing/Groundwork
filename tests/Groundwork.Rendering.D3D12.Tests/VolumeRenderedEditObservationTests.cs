using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using Groundwork.Core;
using Groundwork.Core.Tests;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static readonly JsonSerializerOptions RenderedEditJsonOptions = new() { IncludeFields = true };

    // Selected by the existing WarpVolumeAurora CI route. One owner, one edit; no performance gate.
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraCommittedEditRecordsRealOwnerPreparation()
    {
        var trace = new GpuVolumeUploadTrace();
        await using var run = await VolumeAuroraNativeRun.Start(true, naturalProfile: true,
            naturalWidth: 4, naturalSelectionCenter: new(16, 4136.744680851064, 16), volumeUploadTrace: trace);
        var terrain = run.Terrain;
        var renderer = run.Renderer;
        var selection = ObserveField<VolumeStreamingSelection>(run, "_selection");
        var unit = ObserveField<VolumeResources>(run, "_unit");
        Assert.AreEqual(64, selection.Requests.Length);
        Assert.IsTrue(selection.Requests.ToArray().All(request => request.Stride == 1));
        Assert.AreEqual(32L * 1024 * 1024, ObserveField<long>(run, "_meshBytes"));
        Assert.IsTrue(trace.TryRead(out var initialUpload));
        Assert.IsTrue(initialUpload.Valid && initialUpload.Complete && initialUpload.Ready);
        Assert.AreEqual(run.Installed.Generation, initialUpload.Generation);
        Assert.AreEqual(run.Installed.View.RendererEpoch, initialUpload.RendererEpoch);
        Assert.IsTrue(trace.TryReadPreparation(out var initialPreparation));
        Assert.IsTrue(initialPreparation.Valid && initialPreparation.Complete && !initialPreparation.Empty);
        Assert.IsTrue(renderer.TryReadVolumeTerrainPreparation(out var initialWork));
        Assert.AreEqual(run.Installed.Generation, initialWork.Generation);
        Assert.AreEqual(0L, initialWork.SavedBytes);
        while (terrain.TryReadEvent(out _)) { }
        var events = new List<VolumeStreamingEvent>();
        using var old = terrain.TryRead();
        Assert.IsNotNull(old);
        var oldInfo = old.Info;
        var initialPackedBytes = run.Gpu.ActiveMeshGeometry!.PackedBytes;
        var initialAlignedBytes = run.Gpu.LiveMeshBytes;
        Assert.IsTrue(renderer.TryReadResourceDiagnostics(out var initialResources));
        var begin = await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(run.World, 2, BarrierKind.BeginTick);
        Assert.IsTrue(terrain.BeginTick(begin));
        var eye = run.NaturalCamera().Position;
        var center = new LatticeCoordinate((long)Math.Round(eye.X), (long)Math.Floor(eye.Y) - 2, (long)Math.Round(eye.Z));
        var edit = new VolumeBrushIntent(begin.Tick, 1, oldInfo.TerrainRevision,
            new(center.X - 1, center.Y - 1, center.Z - 1), new(center.X + 1, center.Y + 1, center.Z + 1), VolumeBrushOperation.Remove);
        Assert.AreEqual(VolumeAdmission.Accepted, terrain.SealEditTick(begin.Tick, selection.Descriptor, [edit]));
        var view = terrain.ChangeView(terrain.View.Frame, terrain.View.RendererEpoch);
        Assert.AreEqual(RenderSubmissionResult.Accepted, renderer.TrySubmitVolumeMask(view, 3, Vector4.Zero));
        await AwaitStatus(renderer, state => state.LastPresentedSequence == 3, run.Token);
        Assert.IsTrue(terrain.Statistics.MovementHeld);
        Assert.AreEqual(VolumeAdmission.Accepted, terrain.TryStageEdit(begin.Tick, edit.Id, selection,
            32L * 1024 * 1024, unit, out var work));
        Assert.IsNotNull(work);
        using (work)
        {
            var executeStart = Stopwatch.GetTimestamp();
            Assert.IsTrue(work.ExecuteReusingCommittedEditBase(run.Token));
            var executeEnd = Stopwatch.GetTimestamp();
            var packStart = Stopwatch.GetTimestamp();
            Assert.AreEqual(MeshReplacementSubmissionResult.Accepted, renderer.TryStageVolumeTerrain(work.Generation));
            var packEnd = Stopwatch.GetTimestamp();
            await AwaitStatus(renderer, _ => renderer.IsVolumeTerrainReady(work.Generation), run.Token);
            Assert.IsTrue(trace.TryRead(out var upload));
            Assert.IsTrue(upload.Valid && upload.Complete && upload.Ready);
            Assert.AreEqual(work.Generation, upload.Generation);
            Assert.AreEqual(view.RendererEpoch, upload.RendererEpoch);
            Assert.IsTrue(trace.TryReadPreparation(out var preparation));
            Assert.IsTrue(preparation.Valid && preparation.Complete && !preparation.Empty);
            var privateAlignedBytes = run.Gpu.LiveMeshBytes;
            Assert.IsTrue(renderer.TryReadVolumeTerrainPreparation(out var editWork));
            Assert.AreEqual(work.Generation, editWork.Generation);
            Assert.IsTrue(editWork.PackedTriangles > 0 && editWork.UploadedBytes > 0);
            Assert.IsLessThan(0.7 * (editWork.UploadedBytes + editWork.SavedBytes), editWork.UploadedBytes,
                "A small edit must upload at least 30 percent less than a full build.");
            // Edits first seal their overlay; final geometry is eligible at the following BeginTick.
            var sealedEdit = await CoreRuntimeFixture.SealAsync(run.World, 2, BarrierKind.CommitResults);
            Assert.IsNull(renderer.TryPrepareVolumePublication(work.Generation, sealedEdit, [], out _));
            var unchanged = run.World.Publication.Finalization.TryFinalize(CoreRuntimeFixture.Prepare(run.World, sealedEdit, []));
            Assert.AreEqual(BarrierStatus.Unchanged, unchanged.Status);
            CoreRuntimeFixture.PublishObserver(run.World, unchanged.Stamp!.Value, 2);
            var next = await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(run.World, 3, BarrierKind.BeginTick);
            // A valid Core barrier does not open movement while only the mask is presented.
            Assert.IsFalse(terrain.BeginTick(next));
            Assert.IsTrue(terrain.Statistics.MovementHeld);
            var candidates = await CoreRuntimeFixture.SealAsync(run.World, 3, BarrierKind.CommitResults);
            var prepared = renderer.TryPrepareVolumePublication(work.Generation, candidates, [], out var admission);
            Assert.AreEqual(MeshReplacementSubmissionResult.Accepted, admission);
            Assert.IsNotNull(prepared);
            var committed = run.World.Publication.Finalization.TryFinalize(prepared);
            Assert.AreEqual(BarrierStatus.Committed, committed.Status);
            CoreRuntimeFixture.PublishObserver(run.World, committed.Stamp!.Value, 3);
            long reusedTriangles = 0, rebuiltTriangles = 0;
            VolumePublicationInfo published;
            using (var current = terrain.TryRead())
            {
                Assert.IsNotNull(current);
                published = current.Info;
                Assert.AreEqual(oldInfo.TerrainRevision + 1, published.TerrainRevision);
                foreach (var mesh in current.Meshes)
                {
                    var reused = false;
                    foreach (var prior in old.Meshes)
                        if (mesh.Triangles.Length > 0 && prior.Triangles.Length == mesh.Triangles.Length &&
                            mesh.Triangles.Overlaps(prior.Triangles, out var offset) && offset == 0) { reused = true; break; }
                    if (reused) reusedTriangles += mesh.Triangles.Length; else rebuiltTriangles += mesh.Triangles.Length;
                }
            }
            Assert.IsGreaterThan(0L, reusedTriangles, "This fixture must observe real unchanged backing, not merely request reuse.");
            Assert.IsGreaterThan(0L, rebuiltTriangles, "This fixture must include actual rebuilt geometry.");
            old.Dispose(); // End diagnostic donor observation before native installation/retirement.
            Assert.AreEqual(MeshReplacementSubmissionResult.Accepted,
                renderer.TrySubmitVolumeTerrain(published.Generation, 4, run.NaturalCamera() with { View = published.View }));
            await AwaitStatus(renderer, state => state.LastPresentedSequence == 4, run.Token);
            var following = await CoreRuntimeFixture.AdvanceEmptyBarrierAsync(run.World, 4, BarrierKind.BeginTick);
            Assert.IsTrue(terrain.BeginTick(following));
            Assert.IsFalse(terrain.Statistics.MovementHeld);
            D3D12ResourceSnapshot finalResources;
            while (!renderer.TryReadResourceDiagnostics(out finalResources) || finalResources.FrameSequence != 4)
                await Task.Delay(1, run.Token);
            while (terrain.TryReadEvent(out var entry)) events.Add(entry);
            Console.WriteLine("VOLUME_RENDERED_EDIT_OBSERVATION " + JsonSerializer.Serialize(new
            {
                schema = "volume-rendered-edit-observation-v1", adapter = "WARP", oldInfo, published,
                qpcFrequency = Stopwatch.Frequency, executeStart, executeEnd, packStart, packEnd,
                initialUpload, initialPreparation, upload, preparation, initialPackedBytes, initialAlignedBytes, privateAlignedBytes, initialWork, editWork,
                finalPackedBytes = run.Gpu.ActiveMeshGeometry!.PackedBytes, finalAlignedBytes = run.Gpu.LiveMeshBytes,
                reusedTriangles, rebuiltTriangles, events, initialResources, finalResources,
                scope = "One real owner edit. Host QPC and mapped-resource bytes only; no GPU timestamps, bandwidth, savings or qualification. Initial and edit preparation observed through the pre-initialization test hook."
            }, RenderedEditJsonOptions));
        }
        // Existing fixture disposal asserts owner/native release and closes only its own window.
    }

    private static T ObserveField<T>(object source, string name) =>
        (T)source.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(source)!;
}
