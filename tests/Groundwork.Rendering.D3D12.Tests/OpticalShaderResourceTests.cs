namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class OpticalShaderResourceTests
{
    [TestMethod]
    public void BothDistinctOpticalProfilesAreEmbeddedAsShaderContainers()
    {
        var assembly = typeof(GpuDevice).Assembly;
        using var reference = assembly.GetManifestResourceStream("Optical.ps.dxil");
        using var volume = assembly.GetManifestResourceStream("VolumeOptical.ps.dxil");
        Assert.IsNotNull(reference, "The standalone HDR optical shader must remain embedded.");
        Assert.IsNotNull(volume, "Compiling the Volume shader is insufficient: the runtime loads this exact manifest resource.");
        using var referenceBytes = new MemoryStream();
        using var volumeBytes = new MemoryStream();
        reference.CopyTo(referenceBytes);
        volume.CopyTo(volumeBytes);
        var oldProfile = referenceBytes.ToArray();
        var newProfile = volumeBytes.ToArray();
        Assert.IsTrue(oldProfile.AsSpan().StartsWith("DXBC"u8));
        Assert.IsTrue(newProfile.AsSpan().StartsWith("DXBC"u8));
        Assert.IsFalse(oldProfile.AsSpan().SequenceEqual(newProfile),
            "The No-Hit Volume profile must not accidentally embed the standalone reference shader under its new name.");
    }

    [TestMethod]
    [DataRow("VolumeOptical.ps.dxil")]
    [DataRow("VolumeCloudOptical.ps.dxil")]
    [DataRow("VolumeForegroundOptical.ps.dxil")]
    public void SceneOutputEmbedsALinearPeerForEveryVolumeProfile(string name)
    {
        var display = Read(name);
        var linear = Read("SceneColor." + name);
        Assert.IsTrue(linear.AsSpan().StartsWith("DXBC"u8));
        Assert.IsFalse(display.AsSpan().SequenceEqual(linear), "The linear peer must not apply the display mapping.");
    }

    [TestMethod]
    [DataRow("SceneColor.VolumeCloudOptical")]
    [DataRow("SceneColor.VolumeForegroundOptical")]
    public void ReducedCloudsEmbedTheirPassAndEveryComposite(string name)
    {
        Assert.IsTrue(Read("SceneColor.ReducedCloud.ps.dxil").AsSpan().StartsWith("DXBC"u8));
        var reduced = Read(name + "Reduced.ps.dxil");
        Assert.IsTrue(reduced.AsSpan().StartsWith("DXBC"u8));
        Assert.IsFalse(Read(name + ".ps.dxil").AsSpan().SequenceEqual(reduced));
    }

    [TestMethod]
    [DataRow("SceneColor.VolumeCloudOptical")]
    [DataRow("SceneColor.VolumeForegroundOptical")]
    public void CloudLayersEmbedTheirNoisePassesAndEveryComposite(string name)
    {
        Assert.IsTrue(Read("CloudColumns.cs.dxil").AsSpan().StartsWith("DXBC"u8));
        Assert.IsTrue(Read("CloudBulges.cs.dxil").AsSpan().StartsWith("DXBC"u8));
        Assert.IsTrue(Read("CloudShadow.cs.dxil").AsSpan().StartsWith("DXBC"u8));
        var layered = Read(name + "Layered.ps.dxil");
        Assert.IsTrue(layered.AsSpan().StartsWith("DXBC"u8));
        Assert.IsFalse(Read(name + ".ps.dxil").AsSpan().SequenceEqual(layered));
        AssertDetailIsACopy(name + "Layered");
    }

    [TestMethod]
    [DataRow("SceneColor.VolumeCloudOptical")]
    [DataRow("SceneColor.VolumeForegroundOptical")]
    public void TemporalCloudsEmbedTheirPassesAndEveryComposite(string name)
    {
        Assert.IsTrue(Read("SceneColor.TemporalCloudTrace.ps.dxil").AsSpan().StartsWith("DXBC"u8));
        Assert.IsTrue(Read("SceneColor.TemporalCloudTraceGround.ps.dxil").AsSpan().StartsWith("DXBC"u8));
        Assert.IsFalse(Read("SceneColor.TemporalCloudTrace.ps.dxil").AsSpan().SequenceEqual(Read("SceneColor.TemporalCloudTraceGround.ps.dxil")));
        AssertDetailIsACopy("SceneColor.TemporalCloudTrace");
        AssertDetailIsACopy("SceneColor.TemporalCloudTraceGround");
        AssertDetailIsACopy(name + "Temporal");
        Assert.IsTrue(Read("SceneColor.TemporalCloudResolve.ps.dxil").AsSpan().StartsWith("DXBC"u8));
        var temporal = Read(name + "Temporal.ps.dxil");
        Assert.IsTrue(temporal.AsSpan().StartsWith("DXBC"u8));
        Assert.IsFalse(Read(name + "Layered.ps.dxil").AsSpan().SequenceEqual(temporal));
    }

    [TestMethod]
    public void BouncedLightEmbedsBothPasses()
    {
        Assert.IsTrue(Read("BouncedLight.cs.dxil").AsSpan().StartsWith("DXBC"u8));
        Assert.IsTrue(Read("BouncedLightStore.cs.dxil").AsSpan().StartsWith("DXBC"u8));
    }

    private static void AssertDetailIsACopy(string name)
    {
        var detail = Read(name + "Detail.ps.dxil");
        Assert.IsTrue(detail.AsSpan().StartsWith("DXBC"u8));
        Assert.IsFalse(Read(name + ".ps.dxil").AsSpan().SequenceEqual(detail));
    }

    private static byte[] Read(string resource)
    {
        using var stream = typeof(GpuDevice).Assembly.GetManifestResourceStream(resource);
        Assert.IsNotNull(stream, resource);
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }
}
