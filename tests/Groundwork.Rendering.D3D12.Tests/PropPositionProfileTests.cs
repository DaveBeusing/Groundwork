using System.Text;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropPositionProfileTests
{
    [TestMethod]
    public void LoadedByteIdentityRejectsUnknownMissingAndAlteredProfiles()
    {
        var shader = Encoding.ASCII.GetBytes("abc");
        var identity = Convert.FromHexString("BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD");
        Assert.IsTrue(GpuPropPositionProfile.MatchesIdentity(shader, identity));
        Assert.IsFalse(GpuPropPositionProfile.MatchesIdentity(shader, new byte[32]));
        Assert.IsFalse(GpuPropPositionProfile.MatchesIdentity(shader, []));
        Assert.IsFalse(GpuPropPositionProfile.MatchesIdentity(shader, identity.AsSpan(1)));
        shader[0] ^= 1;
        Assert.IsFalse(GpuPropPositionProfile.MatchesIdentity(shader, identity));
    }

    [TestMethod]
    public void BothActualEmbeddedVariantsRejectAlteredLoadedBytes()
    {
        foreach (var material in new[] { false, true })
        {
            var name = material ? "PropsMaterial.vs.dxil" : "Props.vs.dxil";
            using var resource = typeof(GpuDevice).Assembly.GetManifestResourceStream(name);
            Assert.IsNotNull(resource);
            var bytes = new byte[checked((int)resource.Length)];
            resource.ReadExactly(bytes);
            Assert.IsGreaterThan(32, bytes.Length);
            bytes[bytes.Length / 2] ^= 1;
            Assert.IsFalse(GpuPropPositionProfile.Matches(bytes, material), name);
        }
    }
}
