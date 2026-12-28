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
        Assert.AreEqual(values.Length * sizeof(float), depth.Length);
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

    private static void InDirectory(Action<string> test)
    {
        var directory = Directory.CreateTempSubdirectory("groundwork-int01-depth-").FullName;
        try { test(directory); }
        finally { Directory.Delete(directory, recursive: true); }
    }
}
