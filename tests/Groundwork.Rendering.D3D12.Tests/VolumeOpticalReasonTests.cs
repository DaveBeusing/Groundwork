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
    public void PreciseAndGenericObservationsReuseTheActualContextAndClearOnEarlierFailures()
    {
        var world = Guid.NewGuid();
        var publication = new PropPublication(world, 1, 1, 1);
        var cell = new PropCellKey(0, 0, 0);
        var owner = new PropCellAdmission(new(1, 1, 1, 1, 2), 42, 1, [new(17, 3, 2, 40, 10, 15)], new(1, 0));
        owner.Publish(publication, [cell]);
        Assert.IsFalse(owner.TryGetPreciseOpticalOpaqueBoundsDiagnostic(default, 0, new(default),
            out _, out _, out var missing, out _, out var unavailable));
        Assert.AreEqual(PropOpticalRefusalReason.MissingCoveredDisposition, missing);
        Assert.AreEqual(default, unavailable);
        Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(cell, 1, out var request));
        Assert.IsFalse(owner.TryGetPreciseOpticalOpaqueBoundsDiagnostic(default, 0, new(default),
            out _, out _, out var pending, out _, out unavailable));
        Assert.AreEqual(PropOpticalRefusalReason.PendingWork, pending);
        Assert.AreEqual(default, unavailable);
        Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, new(100, 0, 0),
            [new(7, 0, Vector3.Zero, Quaternion.Identity, 1, 0x12345678)]));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(request));
        var camera = new PropPoint(101, 0, 0);
        Assert.IsFalse(owner.TryGetOpticalOpaqueBoundsDiagnostic(camera, 0, out var genericOuter, out var genericExtent,
            out var genericReason, out var genericKey, out var generic));
        Assert.IsNull(generic.PreciseSceneOrigin);
        Assert.AreEqual(generic.FourRRadius, generic.GeometricRadius);
        var preciseOrigin = new PropPoint(90, 0, 0);
        var context = new PropPrecisePositionContext(preciseOrigin);
        Assert.IsFalse(owner.TryGetPreciseOpticalOpaqueBoundsDiagnostic(camera, 0, context, out var preciseOuter, out var preciseExtent,
            out var preciseReason, out var preciseKey, out var precise));
        Assert.AreEqual(preciseOrigin, precise.PreciseSceneOrigin);
        Assert.AreEqual(generic.InstanceId, precise.InstanceId);
        Assert.AreEqual(generic.InstanceData, precise.InstanceData);
        Assert.AreEqual(generic.Guard, precise.Guard);
        Assert.IsLessThan(generic.GeometricRadius, precise.GeometricRadius);
        Assert.AreEqual(Math.BitIncrement((1 + Math.ScaleB(1d, -12)) * 2), precise.GeometricRadius);
        Assert.IsFalse(owner.TryGetPreciseOpticalOpaqueBoundsDiagnostic(camera, 0, context,
            out var oldOuter, out var oldExtent, out var oldReason, out var oldKey));
        Assert.AreEqual(preciseOuter, oldOuter);
        Assert.AreEqual(preciseExtent, oldExtent);
        Assert.AreEqual(preciseReason, oldReason);
        Assert.AreEqual(preciseKey, oldKey);
        Assert.IsFalse(owner.TryGetOpticalOpaqueBoundsDiagnostic(camera, 0, out oldOuter, out oldExtent, out oldReason, out oldKey));
        Assert.AreEqual(genericOuter, oldOuter);
        Assert.AreEqual(genericExtent, oldExtent);
        Assert.AreEqual(genericReason, oldReason);
        Assert.AreEqual(genericKey, oldKey);
        Assert.IsTrue(owner.TryGetPreciseOpticalOpaqueBoundsDiagnostic(new(110, 0, 0), 0, context,
            out _, out _, out _, out var successKey, out unavailable));
        Assert.AreEqual(0U, successKey);
        Assert.AreEqual(default, unavailable);
        Assert.IsFalse(owner.TryGetPreciseOpticalOpaqueBoundsDiagnostic(camera, 0, new(new(double.NaN, 0, 0)),
            out _, out _, out var invalid, out var invalidKey, out unavailable));
        Assert.AreEqual(PropOpticalRefusalReason.InvalidGeometry, invalid);
        Assert.AreEqual(0U, invalidKey);
        Assert.AreEqual(default, unavailable);
    }

    [TestMethod]
    public void FullObservationStaysPairedWithActualDrawAndLegacySettersNeverFabricateIt()
    {
        var observation = new PropOpticalOverlapObservation(new(42, 1, new(2, 3, 4), 7), 1,
            new(17, 9, 2, 40, 10, 15), new(new(1, 2, 3), 0x123456789abcdef0UL, 2, 0x12345678, 4),
            new(10, 20, 30), new(11, 22, 33), new(7, 8, 9), new(Guid.NewGuid(), 1, 2, 3),
            4, 4, 16, 4.1, 0.01, 4.11, 0.25, 0.5);
        var diagnostics = new ResourceDiagnostics();
        ulong sequence = 1, fence = 1;
        foreach (var phase in new[] { D3D12VolumeOpticalAdmissionReason.ActorInitialCameraBoundsOverlap,
            D3D12VolumeOpticalAdmissionReason.ActorNearCameraBoundsOverlap })
        {
            diagnostics.SetOpticalStatus(D3D12OpticalStatus.UnsupportedCoverage);
            diagnostics.SetVolumeOpticalReason(phase, 17, observation);
            diagnostics.BeginDraw(sequence, fence);
            Assert.IsTrue(diagnostics.TryRead(out var before));
            Assert.AreEqual(sequence - 1, before.FrameSequence);
            diagnostics.Signal(fence, draw: true);
            Assert.IsTrue(diagnostics.TryRead(out var actual));
            Assert.AreEqual(observation, actual.VolumeOpticalOverlapObservation);
            Assert.AreEqual(phase, actual.VolumeOpticalReason);
            Assert.AreEqual(17U, actual.VolumeOpticalOverlapModel);
            Assert.AreEqual(sequence, actual.FrameSequence);
            Assert.AreEqual(fence, actual.DrawFence);
            diagnostics.SetOpticalStatus(D3D12OpticalStatus.Disabled);
            diagnostics.BeginTextureCopy(++fence, 0, 0);
            diagnostics.SignalTextureCopy(fence);
            diagnostics.Presented(fence, 123);
            diagnostics.Complete(fence);
            diagnostics.Track((nint)123, D3D12ResourceOwner.Props, 64);
            Assert.IsTrue(diagnostics.TryRead(out var retained));
            Assert.AreEqual(actual.FrameSequence, retained.FrameSequence);
            Assert.AreEqual(actual.DrawFence, retained.DrawFence);
            Assert.AreEqual(actual.VolumeOpticalReason, retained.VolumeOpticalReason);
            Assert.AreEqual(observation, retained.VolumeOpticalOverlapObservation);
            sequence++;
            fence++;
        }
        foreach (var reason in Enum.GetValues<D3D12VolumeOpticalAdmissionReason>())
        {
            diagnostics.SetVolumeOpticalReason(reason, 17, observation);
            diagnostics.BeginDraw(sequence++, fence);
            diagnostics.Signal(fence++, draw: true);
            Assert.IsTrue(diagnostics.TryRead(out var actual));
            Assert.AreEqual(reason is D3D12VolumeOpticalAdmissionReason.ActorInitialCameraBoundsOverlap
                or D3D12VolumeOpticalAdmissionReason.ActorNearCameraBoundsOverlap ? observation : default,
                actual.VolumeOpticalOverlapObservation);
        }
        diagnostics.SetVolumeOpticalReason(D3D12VolumeOpticalAdmissionReason.ActorNearCameraBoundsOverlap, 18, observation);
        diagnostics.BeginDraw(sequence++, fence);
        diagnostics.Signal(fence++, draw: true);
        Assert.IsTrue(diagnostics.TryRead(out var mismatch));
        Assert.AreEqual(default, mismatch.VolumeOpticalOverlapObservation);
        diagnostics.SetVolumeOpticalReason(D3D12VolumeOpticalAdmissionReason.ActorNearCameraBoundsOverlap, 17);
        diagnostics.BeginDraw(sequence++, fence);
        diagnostics.Signal(fence++, draw: true);
        Assert.IsTrue(diagnostics.TryRead(out var legacy));
        Assert.AreEqual(17U, legacy.VolumeOpticalOverlapModel);
        Assert.AreEqual(default, legacy.VolumeOpticalOverlapObservation);
        diagnostics.SetVolumeOpticalReason(D3D12VolumeOpticalAdmissionReason.ActorNearCameraBoundsOverlap, 17, observation);
        diagnostics.SetOpticalStatus(D3D12OpticalStatus.Disabled);
        diagnostics.BeginDraw(sequence, fence);
        Assert.IsTrue(diagnostics.TryRead(out var unassigned));
        Assert.AreEqual(legacy.FrameSequence, unassigned.FrameSequence);
        Assert.AreEqual(legacy.VolumeOpticalOverlapObservation, unassigned.VolumeOpticalOverlapObservation);
        diagnostics.Signal(fence, draw: true);
        Assert.IsTrue(diagnostics.TryRead(out var reset));
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.Unspecified, reset.VolumeOpticalReason);
        Assert.AreEqual(0U, reset.VolumeOpticalOverlapModel);
        Assert.AreEqual(default, reset.VolumeOpticalOverlapObservation);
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
            out _, out var mismatch, out var mismatchModel, out var mismatchObservation));
        Assert.AreEqual(PropOpticalRefusalReason.PublicationMismatch, mismatch);
        Assert.AreEqual(0U, mismatchModel);
        Assert.AreEqual(default, mismatchObservation);
        Assert.IsFalse(stream.TryGetPreciseOpticalOpaqueBoundsDiagnostic(world, terrain, default, 0, null,
            out _, out var missing, out var missingModel, out var missingObservation));
        Assert.AreEqual(PropOpticalRefusalReason.MissingCoveredDisposition, missing);
        Assert.AreEqual(0U, missingModel);
        Assert.AreEqual(default, missingObservation);
    }

}
