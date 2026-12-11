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
        var draw = typeof(GpuDevice).GetMethod("DrawPropGroups", VolumeGuardFlags)!.CreateDelegate<VolumeGuardDrawGroups>();
        foreach (var volume in new[] { false, true })
        {
            // This exact missing-binding branch must return before any command or
            // native resource access. No device, queue or GPU work is constructed.
            var gpu = (GpuDevice)RuntimeHelpers.GetUninitializedObject(typeof(GpuDevice));
            VolumeGuardField("_visibleProps").SetValue(gpu, new VisibleProp[] { new(default, 1, 65_537, 0, 0, 0) });
            VolumeGuardField("_recordingVolumeOptical").SetValue(gpu, volume);
            var constants = default(GpuDevice.DrawConstants);
            Assert.AreEqual(0, draw(gpu, null, stream, 1, 0, false, constants, null));
            Assert.AreEqual(volume, VolumeGuardField("_volumeOpticalPreparationFailed").GetValue(gpu));
            VolumeGuardField("_propReportReady").SetValue(gpu, true);
            VolumeGuardField("_requiredPropDrawIncluded").SetValue(gpu, true);
            Assert.AreEqual(!volume, VolumeGuardComplete(gpu, hasProps: true));
        }
    }

    [TestMethod]
    public unsafe void ActualTransparentGroupCanNeverBeSilentlyOmittedFromVolumeRecording()
    {
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)], [0, 1, 2, 0, 2, 3]);
        var stream = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
            [new(new(1, 1, 2, 40, 20, 24), mesh, mesh) { Transparent = true }]);
        var gpu = (GpuDevice)RuntimeHelpers.GetUninitializedObject(typeof(GpuDevice));
        VolumeGuardField("_visibleProps").SetValue(gpu, new VisibleProp[] { new(default, 1, 1, 0, 0, 0) });
        VolumeGuardField("_recordingVolumeOptical").SetValue(gpu, true);
        var draw = typeof(GpuDevice).GetMethod("DrawPropGroups", VolumeGuardFlags)!.CreateDelegate<VolumeGuardDrawGroups>();
        var constants = default(GpuDevice.DrawConstants);
        Assert.AreEqual(0, draw(gpu, null, stream, 1, 0, false, constants, null));
        Assert.IsFalse(VolumeGuardComplete(gpu, hasProps: false));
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

    private static FieldInfo VolumeGuardField(string name) => typeof(GpuDevice).GetField(name, VolumeGuardFlags)!;
    private static bool VolumeGuardComplete(GpuDevice gpu, bool hasProps) =>
        (bool)typeof(GpuDevice).GetMethod("VolumeOpticalOpaqueRecordIsComplete", VolumeGuardFlags)!.Invoke(gpu, [hasProps])!;
}
