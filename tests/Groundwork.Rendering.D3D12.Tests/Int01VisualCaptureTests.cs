using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text.Json;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class Int01VisualCaptureTests
{
    [TestMethod]
    public void CaptureArchivesExactDepthBitsWithColorAndExtentIdentity() => InDirectory(directory =>
    {
        float[] values = [-0f, .25f, .75f, 1f];
        Int01VisualCapture.Write(directory, 2, 2, new { Seed = 42 },
            ("control", new(2, new byte[16], values)));
        var depth = File.ReadAllBytes(Path.Combine(directory, "control.depth.f32le"));
        Assert.HasCount(values.Length * sizeof(float), depth);
        for (var i = 0; i < values.Length; i++)
            Assert.AreEqual(BitConverter.SingleToInt32Bits(values[i]),
                BinaryPrimitives.ReadInt32LittleEndian(depth.AsSpan(i * sizeof(float))));
        using var manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(directory, "manifest.json")));
        var root = manifest.RootElement;
        Assert.AreEqual(2, root.GetProperty("Extent").GetProperty("Width").GetInt32());
        Assert.AreEqual(2, root.GetProperty("Extent").GetProperty("Height").GetInt32());
        StringAssert.Contains(root.GetProperty("DepthEncoding").GetString(), "D32_FLOAT");
        var image = root.GetProperty("Images")[0];
        Assert.AreEqual("control.bmp", image.GetProperty("Name").GetString());
        Assert.AreEqual("control.depth.f32le", image.GetProperty("Depth").GetProperty("Name").GetString());
        Assert.AreEqual(depth.LongLength, image.GetProperty("Depth").GetProperty("Bytes").GetInt64());
        Assert.AreEqual(Convert.ToHexStringLower(SHA256.HashData(depth)),
            image.GetProperty("Depth").GetProperty("Sha256").GetString());
        Assert.IsTrue(File.Exists(Path.Combine(directory, "control.bmp")));
    });

    [TestMethod]
    [DataRow(float.NaN)]
    [DataRow(float.PositiveInfinity)]
    [DataRow(float.NegativeInfinity)]
    [DataRow(-float.Epsilon)]
    [DataRow(1.0001f)]
    public void InvalidNativeDepthCannotProduceAnAcceptanceManifest(float value) => InDirectory(directory =>
    {
        Assert.ThrowsExactly<InvalidDataException>(() => Int01VisualCapture.Write(directory, 2, 2, 42,
            ("control", new(2, new byte[16], [0, .5f, value, 1]))));
        Assert.IsEmpty(Directory.GetFiles(directory));
    });

    [TestMethod]
    [DataRow(0, 2)]
    [DataRow(2, 0)]
    [DataRow(1, 2)]
    [DataRow(2, 1)]
    public void ExtentMismatchCannotProduceAnAcceptanceManifest(int width, int height) => InDirectory(directory =>
    {
        Assert.ThrowsExactly<ArgumentException>(() => Int01VisualCapture.Write(directory, width, height, 42,
            ("control", new(2, new byte[16], [0, .25f, .75f, 1]))));
        Assert.IsEmpty(Directory.GetFiles(directory));
    });

    [TestMethod]
    public void MaterialReadbackCopiesOwnedBitsAndSuppressesCompletedRedraws()
    {
        D3D12MaterialFrame? result = null;
        var readback = new D3D12Renderer.MaterialReadback(1, sequence => sequence == 7, frame => result = frame);
        byte[] color = [1, 2, 3, 255, 4, 5, 6, 255];
        float[] depth = [-0f, .75f];
        Assert.IsFalse(readback.Requests(0, 2, 1));
        Assert.IsFalse(readback.Requests(6, 2, 1));
        Assert.IsTrue(readback.Requests(7, 2, 1));
        readback.Submitted();
        readback.Complete(7, new(2, color, depth));
        Assert.IsNotNull(result);
        Assert.AreEqual(7UL, result.Sequence);
        Assert.AreEqual(2, result.Width);
        Assert.AreEqual(1, result.Height);
        CollectionAssert.AreEqual(color, result.Color.ToArray());
        Assert.AreEqual(BitConverter.SingleToInt32Bits(-0f), BitConverter.SingleToInt32Bits(result.Depth.Span[0]));
        color[0] = 100;
        depth[1] = 1;
        Assert.AreEqual((byte)1, result.Color.Span[0]);
        Assert.AreEqual(.75f, result.Depth.Span[1]);
        Assert.IsFalse(readback.Requests(7, 2, 1));
    }

    [TestMethod]
    public void MaterialReadbackCountsSubmittedAttemptsAndRejectsOversize()
    {
        var readback = new D3D12Renderer.MaterialReadback(1, _ => true, _ => Assert.Fail("No completed frame expected."));
        Assert.ThrowsExactly<InvalidOperationException>(() => readback.Requests(1, 1921, 1080));
        Assert.ThrowsExactly<InvalidOperationException>(() => readback.Requests(1, 1920, 1081));
        Assert.IsTrue(readback.Requests(1, 1920, 1080));
        readback.Submitted();
        Assert.ThrowsExactly<InvalidOperationException>(() => readback.Requests(2, 1920, 1080));
    }

    [TestMethod]
    public void InvalidMaterialDepthDoesNotInvokeCompletion()
    {
        var readback = new D3D12Renderer.MaterialReadback(1, _ => true, _ => Assert.Fail("Invalid depth escaped."));
        Assert.ThrowsExactly<InvalidDataException>(() => readback.Complete(1, new(1, new byte[4], [float.NaN])));
    }

    [TestMethod]
    public void MaterialCompletionPropagatesCallbackFailure()
    {
        var readback = new D3D12Renderer.MaterialReadback(1, _ => true, _ => throw new IOException("Completion rejected."));
        Assert.ThrowsExactly<IOException>(() => readback.Complete(1, new(1, new byte[4], [.5f])));
    }

    [TestMethod]
    public void MaterialRetirementRejectsResizeStaleOwnerAndDeviceLoss()
    {
        var evidence = new D3D12ResourceSnapshot { FrameSequence = 7, DrawFence = 10, PresentedSequence = 7,
            PresentFence = 11, RetiredPresentSequence = 7, RetiredPresentFence = 11, CompletedFence = 11 };
        Assert.IsTrue(D3D12Renderer.ValidateMaterialRetirement(7, 1, 2, 1, 2, evidence));
        Assert.ThrowsExactly<InvalidOperationException>(() => D3D12Renderer.ValidateMaterialRetirement(7, 1, 2, 1, 3, evidence));
        Assert.ThrowsExactly<InvalidOperationException>(() => D3D12Renderer.ValidateMaterialRetirement(7, 1, 2, 2, 2, evidence));
        Assert.ThrowsExactly<InvalidOperationException>(() => D3D12Renderer.ValidateMaterialRetirement(8, 1, 2, 1, 2, evidence));
        evidence.Custody = D3D12CustodyStatus.ConfirmedRemoval;
        Assert.ThrowsExactly<InvalidOperationException>(() => D3D12Renderer.ValidateMaterialRetirement(7, 1, 2, 1, 2, evidence));
    }

    [TestMethod]
    public void MaterialRetirementDoesNotAcceptDeclinedOrUnretiredPresent()
    {
        var evidence = new D3D12ResourceSnapshot { FrameSequence = 7, DrawFence = 10, PresentedSequence = 6,
            PresentFence = 9, RetiredPresentSequence = 6, RetiredPresentFence = 9, CompletedFence = 10 };
        Assert.IsFalse(D3D12Renderer.ValidateMaterialRetirement(7, 1, 2, 1, 2, evidence));
        evidence.PresentedSequence = 7;
        evidence.PresentFence = 11;
        Assert.IsFalse(D3D12Renderer.ValidateMaterialRetirement(7, 1, 2, 1, 2, evidence));
    }

    [TestMethod]
    public async Task MaterialReadbackConfigurationRejectsInvalidBudgetsAndMissingDiagnostics()
    {
        using var fixture = new Groundwork.Core.Tests.CoreRuntimeFixture();
        var runtime = fixture.Runtime;
        await using var window = new Groundwork.Platform.Windows.WindowsHostModule(
            new("Material readback admission", 100, 100, 32), runtime.UiWake, runtime.RuntimeOwnership);
        await using var renderer = new D3D12Renderer(window, runtime.RuntimeOwnership);
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => renderer.ConfigureMaterialPresentReadback(0, _ => true, _ => { }));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => renderer.ConfigureMaterialPresentReadback(22, _ => true, _ => { }));
        Assert.ThrowsExactly<ArgumentNullException>(() => renderer.ConfigureMaterialPresentReadback(1, null!, _ => { }));
        Assert.ThrowsExactly<ArgumentNullException>(() => renderer.ConfigureMaterialPresentReadback(1, _ => true, null!));
        Assert.ThrowsExactly<InvalidOperationException>(() => renderer.ConfigureMaterialPresentReadback(1, _ => true, _ => { }));
    }

    private static void InDirectory(Action<string> test)
    {
        var directory = Directory.CreateTempSubdirectory("groundwork-int01-depth-").FullName;
        try { test(directory); }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
