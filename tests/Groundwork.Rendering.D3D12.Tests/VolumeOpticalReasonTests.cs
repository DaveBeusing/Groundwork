namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class VolumeOpticalReasonTests
{
    [TestMethod]
    public void AdmissionReasonPublishesWithItsActualDrawAndDoesNotLeakIntoAnotherProfile()
    {
        var diagnostics = new ResourceDiagnostics();
        diagnostics.SetOpticalStatus(D3D12OpticalStatus.UnsupportedCoverage);
        diagnostics.SetVolumeOpticalReason(D3D12VolumeOpticalAdmissionReason.NearClipCoverageUnavailable);
        diagnostics.BeginDraw(7, 1);
        diagnostics.Signal(1, draw: true);
        Assert.IsTrue(diagnostics.TryRead(out var denied));
        Assert.AreEqual(7UL, denied.FrameSequence);
        Assert.AreEqual(D3D12OpticalStatus.UnsupportedCoverage, denied.OpticalStatus);
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.NearClipCoverageUnavailable, denied.VolumeOpticalReason);
        diagnostics.SetOpticalStatus(D3D12OpticalStatus.Disabled);
        diagnostics.BeginDraw(8, 2);
        diagnostics.Signal(2, draw: true);
        Assert.IsTrue(diagnostics.TryRead(out var legacy));
        Assert.AreEqual(8UL, legacy.FrameSequence);
        Assert.AreEqual(D3D12VolumeOpticalAdmissionReason.Unspecified, legacy.VolumeOpticalReason);
    }
}
