using Groundwork.Rendering;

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
        diagnostics.SetVolumeOpticalReason(D3D12VolumeOpticalAdmissionReason.ActorNearCameraBoundsOverlap);
        diagnostics.BeginDraw(7, 1);
        Assert.IsTrue(diagnostics.TryRead(out var unassigned));
        Assert.AreEqual(0UL, unassigned.FrameSequence);
        Assert.AreEqual(0UL, unassigned.DrawFence);
        Assert.AreEqual(7UL, unassigned.UnassignedFrameSequence);
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.Unspecified, unassigned.VolumeOpticalReason,
            "Unassigned work must not publish the pending reason as an actual draw.");
        diagnostics.Signal(1, draw: true);
        Assert.IsTrue(diagnostics.TryRead(out var denied));
        Assert.AreEqual(7UL, denied.FrameSequence);
        Assert.AreEqual(D3D12OpticalStatus.UnsupportedCoverage, denied.OpticalStatus);
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.ActorNearCameraBoundsOverlap, denied.VolumeOpticalReason);
        diagnostics.SetOpticalStatus(D3D12OpticalStatus.Disabled);
        diagnostics.BeginDraw(8, 2);
        Assert.IsTrue(diagnostics.TryRead(out var previous));
        Assert.AreEqual(7UL, previous.FrameSequence);
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.ActorNearCameraBoundsOverlap, previous.VolumeOpticalReason,
            "Until the new signal, any retained reason still belongs to the old actual frame.");
        diagnostics.Signal(2, draw: true);
        Assert.IsTrue(diagnostics.TryRead(out var legacy));
        Assert.AreEqual(8UL, legacy.FrameSequence);
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.Unspecified, legacy.VolumeOpticalReason);
    }
}
