using System.Numerics;
using Groundwork.Rendering;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class VolumeOpticalReasonTests
{
    [TestMethod]
    public void ActorRefusalMappingPreservesPhaseAndUnknownAggregate()
    {
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.ActorInitialMissingDisposition,
            GpuDevice.VolumeActorRefusalReason(PropOpticalRefusalReason.MissingCoveredDisposition, false));
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.ActorNearMissingDisposition,
            GpuDevice.VolumeActorRefusalReason(PropOpticalRefusalReason.MissingCoveredDisposition, true));
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.ActorInitialCameraBoundsOverlap,
            GpuDevice.VolumeActorRefusalReason(PropOpticalRefusalReason.CameraBoundsOverlap, false));
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.ActorNearCameraBoundsOverlap,
            GpuDevice.VolumeActorRefusalReason(PropOpticalRefusalReason.CameraBoundsOverlap, true));
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.ActorInitialPendingWork,
            GpuDevice.VolumeActorRefusalReason(PropOpticalRefusalReason.PendingWork, false));
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.ActorCoverageUnavailable,
            GpuDevice.VolumeActorRefusalReason(PropOpticalRefusalReason.None, false));
    }

    [TestMethod]
    public void AdmissionReasonPublishesWithItsActualDrawAndDoesNotLeakIntoAnotherProfile()
    {
        var diagnostics = new ResourceDiagnostics();
        diagnostics.SetOpticalStatus(D3D12OpticalStatus.UnsupportedCoverage);
        diagnostics.SetVolumeOpticalReason(D3D12VolumeOpticalAdmissionReason.ActorNearCameraBoundsOverlap, 17);
        diagnostics.BeginDraw(7, 1);
        Assert.IsTrue(diagnostics.TryRead(out var unassigned));
        Assert.AreEqual(0UL, unassigned.FrameSequence);
        Assert.AreEqual(0UL, unassigned.DrawFence);
        Assert.AreEqual(7UL, unassigned.UnassignedFrameSequence);
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.Unspecified, unassigned.VolumeOpticalReason,
            "Unassigned work must not publish the pending reason as an actual draw.");
        Assert.AreEqual(0U, unassigned.VolumeOpticalOverlapModel);
        diagnostics.Signal(1, draw: true);
        Assert.IsTrue(diagnostics.TryRead(out var denied));
        Assert.AreEqual(7UL, denied.FrameSequence);
        Assert.AreEqual(D3D12OpticalStatus.UnsupportedCoverage, denied.OpticalStatus);
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.ActorNearCameraBoundsOverlap, denied.VolumeOpticalReason);
        Assert.AreEqual(17U, denied.VolumeOpticalOverlapModel);
        diagnostics.SetOpticalStatus(D3D12OpticalStatus.Disabled);
        diagnostics.BeginDraw(8, 2);
        Assert.IsTrue(diagnostics.TryRead(out var previous));
        Assert.AreEqual(7UL, previous.FrameSequence);
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.ActorNearCameraBoundsOverlap, previous.VolumeOpticalReason,
            "Until the new signal, any retained reason still belongs to the old actual frame.");
        Assert.AreEqual(17U, previous.VolumeOpticalOverlapModel);
        diagnostics.Signal(2, draw: true);
        Assert.IsTrue(diagnostics.TryRead(out var legacy));
        Assert.AreEqual(8UL, legacy.FrameSequence);
        Assert.AreEqual(0U, legacy.VolumeOpticalOverlapModel);
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.Unspecified, legacy.VolumeOpticalReason);
    }

    [TestMethod]
    public void OnlyOverlapReasonsAcceptKeysAndNonDrawPublicationsRetainActualTuple()
    {
        var diagnostics = new ResourceDiagnostics();
        diagnostics.SetOpticalStatus(D3D12OpticalStatus.UnsupportedCoverage);
        diagnostics.SetVolumeOpticalReason(D3D12VolumeOpticalAdmissionReason.ActorInitialCameraBoundsOverlap, uint.MaxValue);
        diagnostics.BeginDraw(20, 10);
        diagnostics.Signal(10, draw: true);
        ulong sequence = 20, fence = 10;
        var previousReason = D3D12VolumeOpticalAdmissionReason.ActorInitialCameraBoundsOverlap;
        var previousModel = uint.MaxValue;
        foreach (var reason in Enum.GetValues<D3D12VolumeOpticalAdmissionReason>())
        {
            diagnostics.SetVolumeOpticalReason(reason, 23);
            diagnostics.BeginTextureCopy(++fence, 0, 0);
            diagnostics.SignalTextureCopy(fence);
            diagnostics.Complete(fence);
            Assert.IsTrue(diagnostics.TryRead(out var retained));
            Assert.AreEqual(sequence, retained.FrameSequence);
            Assert.AreEqual(fence - 1, retained.DrawFence);
            Assert.AreEqual(previousReason, retained.VolumeOpticalReason);
            Assert.AreEqual(previousModel, retained.VolumeOpticalOverlapModel);
            diagnostics.BeginDraw(++sequence, ++fence);
            diagnostics.Signal(fence, draw: true);
            Assert.IsTrue(diagnostics.TryRead(out var actual));
            Assert.AreEqual(reason, actual.VolumeOpticalReason);
            Assert.AreEqual(reason is D3D12VolumeOpticalAdmissionReason.ActorInitialCameraBoundsOverlap
                or D3D12VolumeOpticalAdmissionReason.ActorNearCameraBoundsOverlap ? 23U : 0U,
                actual.VolumeOpticalOverlapModel);
            previousReason = actual.VolumeOpticalReason;
            previousModel = actual.VolumeOpticalOverlapModel;
        }
        diagnostics.SetOpticalStatus(D3D12OpticalStatus.Disabled);
        diagnostics.SetVolumeOpticalReason(D3D12VolumeOpticalAdmissionReason.DormantEmission);
        diagnostics.BeginDraw(++sequence, ++fence);
        diagnostics.Signal(fence, draw: true);
        Assert.IsTrue(diagnostics.TryRead(out var dormant));
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.DormantEmission, dormant.VolumeOpticalReason);
        Assert.AreEqual(0U, dormant.VolumeOpticalOverlapModel);
    }

    [TestMethod]
    public void PublicationMismatchAndMissingDispositionNeverReturnAnOverlapKey()
    {
        var world = Guid.NewGuid();
        var terrain = new VolumePublicationInfo(1, 1, new(1, 1, default), default, 2, new string('a', 64));
        var mesh = RenderMesh.Create([new Vector3(-1, 0, 0), new(1, 0, 0), new(0, 1, 0)], [0u, 1u, 2u]);
        var stream = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
            [new(new(17, 1, 2, 40, 10, 15), mesh, mesh)]);
        stream.Publish(new(world, 1, 1, 1), [new(0, 0, 0)]);
        Assert.IsFalse(stream.TryGetOpticalOpaqueBoundsDiagnostic(Guid.NewGuid(), terrain, default, 0,
            out _, out var mismatch, out var mismatchModel));
        Assert.AreEqual(PropOpticalRefusalReason.PublicationMismatch, mismatch);
        Assert.AreEqual(0U, mismatchModel);
        Assert.IsFalse(stream.TryGetPreciseOpticalOpaqueBoundsDiagnostic(world, terrain, default, 0, null,
            out _, out var missing, out var missingModel));
        Assert.AreEqual(PropOpticalRefusalReason.MissingCoveredDisposition, missing);
        Assert.AreEqual(0U, missingModel);
    }

}
