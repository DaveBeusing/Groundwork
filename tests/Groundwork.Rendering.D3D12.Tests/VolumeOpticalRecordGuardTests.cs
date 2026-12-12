using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using TerraFX.Interop.DirectX;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private const BindingFlags VolumeGuardFlags = BindingFlags.Instance | BindingFlags.NonPublic;
    private unsafe delegate int VolumeGuardDrawGroups(GpuDevice gpu, ID3D12GraphicsCommandList* commands,
        D3D12PropCells stream, int count, ulong references, bool transparent,
        in GpuDevice.DrawConstants constants, RenderScene? materialScene);

    [TestMethod]
    public unsafe void MissingAlphaMaskActualGroupSkipInvalidatesOnlyVolumeOpticalRecording()
    {
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)], [0, 1, 2, 0, 2, 3]);
        var stream = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
            [new(new(1, 65_537, 2, 40, 20, 24), mesh, mesh)
            {
                AlphaMaskRequired = true,
                NearAttributes = PropMaskAttributes(false), FarAttributes = PropMaskAttributes(true),
            }]);
        var selected = SelectVolumeGuardProps(stream, 65_537);
        var draw = typeof(GpuDevice).GetMethod("DrawPropGroups", VolumeGuardFlags)!.CreateDelegate<VolumeGuardDrawGroups>();
        try
        {
            foreach (var volume in new[] { false, true })
            {
                // This exact missing-binding branch must return before any command or
                // native resource access. No device, queue or GPU work is constructed.
                var gpu = (GpuDevice)RuntimeHelpers.GetUninitializedObject(typeof(GpuDevice));
                VolumeGuardField("_visibleProps").SetValue(gpu, selected);
                VolumeGuardField("_recordingVolumeOptical").SetValue(gpu, volume);
                var constants = default(GpuDevice.DrawConstants);
                Assert.AreEqual(0, draw(gpu, null, stream, selected.Length, 0, false, constants, null));
                Assert.AreEqual(volume, VolumeGuardField("_volumeOpticalPreparationFailed").GetValue(gpu));
                VolumeGuardField("_propReportReady").SetValue(gpu, true);
                VolumeGuardField("_requiredPropDrawIncluded").SetValue(gpu, true);
                Assert.AreEqual(!volume, VolumeGuardComplete(gpu, hasProps: true));
            }
        }
        finally { stream.Admission.AbortFrame(); }
    }

    [TestMethod]
    public unsafe void ActualTransparentGroupCanNeverBeSilentlyOmittedFromVolumeRecording()
    {
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)], [0, 1, 2, 0, 2, 3]);
        var stream = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
            [new(new(1, 1, 2, 40, 20, 24), mesh, mesh) { Transparent = true }]);
        var selected = SelectVolumeGuardProps(stream, 1);
        try
        {
            var gpu = (GpuDevice)RuntimeHelpers.GetUninitializedObject(typeof(GpuDevice));
            VolumeGuardField("_visibleProps").SetValue(gpu, selected);
            VolumeGuardField("_recordingVolumeOptical").SetValue(gpu, true);
            var draw = typeof(GpuDevice).GetMethod("DrawPropGroups", VolumeGuardFlags)!.CreateDelegate<VolumeGuardDrawGroups>();
            var constants = default(GpuDevice.DrawConstants);
            Assert.AreEqual(0, draw(gpu, null, stream, selected.Length, 0, false, constants, null));
            Assert.IsFalse(VolumeGuardComplete(gpu, hasProps: false));
        }
        finally { stream.Admission.AbortFrame(); }
    }

    [TestMethod]
    public void AbortedOrIncompletePropPassCannotPassVolumePostrecordGuard()
    {
        foreach (var state in new[] { (Ready: false, Required: false), (Ready: false, Required: true), (Ready: true, Required: false) })
        {
            var gpu = (GpuDevice)RuntimeHelpers.GetUninitializedObject(typeof(GpuDevice));
            VolumeGuardField("_propReportReady").SetValue(gpu, state.Ready);
            VolumeGuardField("_requiredPropDrawIncluded").SetValue(gpu, state.Required);
            Assert.IsFalse(VolumeGuardComplete(gpu, hasProps: true));
            Assert.IsTrue((bool)VolumeGuardField("_volumeOpticalPreparationFailed").GetValue(gpu)!);
        }
        var noProps = (GpuDevice)RuntimeHelpers.GetUninitializedObject(typeof(GpuDevice));
        Assert.IsTrue(VolumeGuardComplete(noProps, hasProps: false));
    }

    private static VisibleProp[] SelectVolumeGuardProps(D3D12PropCells stream, uint material)
    {
        var admission = stream.Admission;
        PropCellKey key = default;
        admission.Publish(new(new Guid("680c5d31-ef8b-420b-866d-9e80d245636d"), 1, 1, 1), [key]);
        Assert.AreEqual(PropCellResult.Accepted, admission.TryRequest(key, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, admission.TryStage(request, default,
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
        Assert.AreEqual(PropCellResult.Accepted, admission.TryInstall(request));
        admission.BeginFrame();
        PropFrustumPlane[] planes = [new(Vector3.UnitX, 64), new(-Vector3.UnitX, 64),
            new(Vector3.UnitY, 64), new(-Vector3.UnitY, 64), new(Vector3.UnitZ, 64), new(-Vector3.UnitZ, 64)];
        var selected = new VisibleProp[1];
        Assert.AreEqual(1, admission.SelectFrame(default, planes, selected));
        Assert.AreEqual(1u, selected[0].Model);
        Assert.AreEqual(material, selected[0].Material);
        Assert.AreEqual((byte)0, selected[0].Lod);
        Assert.AreEqual(2, admission.SelectedGroupCounts.Length);
        Assert.AreEqual(1, admission.SelectedGroupCounts[0]);
        Assert.AreEqual(0, admission.SelectedGroupCounts[1]);
        return selected;
    }

    private static FieldInfo VolumeGuardField(string name) => typeof(GpuDevice).GetField(name, VolumeGuardFlags)!;
    private static bool VolumeGuardComplete(GpuDevice gpu, bool hasProps) =>
        (bool)typeof(GpuDevice).GetMethod("VolumeOpticalOpaqueRecordIsComplete", VolumeGuardFlags)!.Invoke(gpu, [hasProps])!;
}
