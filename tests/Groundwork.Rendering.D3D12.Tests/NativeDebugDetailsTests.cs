using System.Numerics;
using System.Text;
using System.Text.Json;
using Groundwork.Core;
using Groundwork.Voxels;
using TerraFX.Interop.DirectX;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class NativeDebugDetailsTests
{
    [TestMethod]
    public unsafe void NativeDescriptionCopyValidatesBoundsAndSanitizesControls()
    {
        byte* buffer = stackalloc byte[8192];
        var message = (D3D12_MESSAGE*)buffer;
        *message = default;
        message->ID = D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_UNKNOWN;
        message->Severity = D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_WARNING;
        var bytes = Encoding.UTF8.GetBytes("first\nsecond\0ignored");
        bytes.CopyTo(new Span<byte>(buffer + sizeof(D3D12_MESSAGE), bytes.Length));
        message->pDescription = (sbyte*)(buffer + sizeof(D3D12_MESSAGE));
        message->DescriptionByteLength = (nuint)bytes.Length;
        var detail = GpuDevice.CopyDebugMessage(message, 8192);
        Assert.IsNotNull(detail);
        Assert.AreEqual("first second", detail.Description);
        Assert.AreEqual(D3D12DebugMessageSeverity.Warning, detail.Severity);
        Assert.IsFalse(detail.DescriptionUnavailable);
        Assert.IsNull(GpuDevice.CopyDebugMessage(message, (nuint)sizeof(D3D12_MESSAGE) - 1));
        message->DescriptionByteLength = nuint.MaxValue;
        Assert.IsTrue(GpuDevice.CopyDebugMessage(message, 8192)!.DescriptionUnavailable);
        message->pDescription = (sbyte*)(buffer - 1);
        Assert.IsTrue(GpuDevice.CopyDebugMessage(message, 8192)!.DescriptionUnavailable);
    }

    [TestMethod]
    public unsafe void NativeDescriptionCopyReportsBoundedTruncation()
    {
        byte* buffer = stackalloc byte[8192];
        new Span<byte>(buffer, 8192).Fill((byte)'a');
        var message = (D3D12_MESSAGE*)buffer;
        *message = default;
        message->pDescription = (sbyte*)(buffer + sizeof(D3D12_MESSAGE));
        message->DescriptionByteLength = 7000;
        var detail = GpuDevice.CopyDebugMessage(message, 8192)!;
        Assert.AreEqual(1024, detail.Description.Length);
        Assert.IsTrue(detail.DescriptionTruncated);
        Assert.IsFalse(detail.DescriptionUnavailable);
        Assert.IsFalse(default(D3D12DiagnosticsOptions).EnablePropMeasurements);
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    [TestCategory("WindowsDesktopSmoke")]
    public void NativePropWarningClassification(bool warp)
    {
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0)], [0, 1, 2]);
        var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
            [new(new(1, 1, 2, 40, 20, 24), mesh, mesh)]);
        var key = default(PropCellKey);
        props.Publish(new(Guid.NewGuid(), 1, 1, 1), [key]);
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(0, 0, -5),
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
        var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
            region: new([new(RenderMesh.Create([], []), Vector3.Zero)]));
        using (gpu)
        {
            Assert.IsTrue(gpu.DebugLayerEnabled);
            gpu.PropStream = props;
            var view = new VolumeViewIdentity(1, 1, PlanetLocalFrame.Create(default));
            gpu.PropTerrain = new(1, 1, view, default, 1, "props");
            var camera = new VolumeCamera(view, default, -Vector3.UnitZ, Vector3.UnitY,
                MathF.PI / 4, 0.1f, 100, new(0.8f, 0.8f, 0.8f, 0.6f), Vector4.Zero);
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, 1, out var frame));
            GpuDevice.RenderOffscreen(gpu, 64, 64, frame);
            GpuDevice.RenderOffscreen(gpu, 64, 64, frame with { Sequence = 2 });
        }
        var summary = gpu.FinalDebugSummary;
        Assert.IsNotNull(summary);
        Console.WriteLine(JsonSerializer.Serialize(new { gpu.Adapter, Summary = summary }));
        Assert.AreEqual(0UL, summary.Errors);
        Assert.AreEqual(0UL, summary.Corruption);
        Assert.AreEqual(0UL, summary.Discarded);
        Assert.AreEqual(summary.Warnings + summary.Errors + summary.Corruption,
            (ulong)summary.Details.Count + summary.DetailsOmitted);
        Assert.IsTrue(summary.Details.All(detail => !detail.DescriptionUnavailable));
    }
}

