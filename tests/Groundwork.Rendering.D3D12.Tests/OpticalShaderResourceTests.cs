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
}
