using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class CapturedOpticalCloudPrefixCoverageTests
{
    // Actual foreground draw frame3724, 2026-12-21 14:53-14:56 UTC, client221 / engine ec389.
    // Retained stderr SHA256: 020AE668700A75A5E5749DDC052F4C021A27EE0D3AD0AAAC7C0F0F34E8461D5F.
    // This captures classifier inputs, not a certificate for new pixels or a visual fix.
    // Float literals preserve the retained F32 round-trip values; positions remain binary64.
    [TestMethod]
    public void CapturedCloudViewRetainsItsActualFinePrefixRejectionPartition()
    {
        var view = new Matrix4x4(
            0.57491076f, -0.56974494f, -0.58725506f, 0f,
            -0.0053968495f, 0.71507f, -0.6990321f, 0f,
            0.8181984f, 0.40505043f, 0.40802658f, 0f,
            0.011549238f, -2.5046284f, 2.4502513f, 1f);
        var projection = new Matrix4x4(
            1.0296494f, 0f, 0f, 0f,
            0f, 1.8304877f, 0f, 0f,
            0f, 0f, -1.0005336f, -1f,
            0f, 0f, -0.08004268f, 0f);
        var sceneOrigin = new PropPoint(16d, 4128d, 16d);
        var fineMinimum = new PropPoint(-30.999999999999996d, 4065.0000000000005d, -30.999999999999996d);
        var fineMaximum = new PropPoint(94.99999999999999d, 4190.999999999999d, 94.99999999999999d);
        var vertexMinimum = new PropPoint(-45.05567087974597d, 4055.9999999999995d, -45.05567087974597d);
        var vertexMaximum = new PropPoint(104.00000000000001d, 4200.000000000001d, 104.00000000000001d);
        Span<uint> words = stackalloc uint[GpuOpticalRasterCoverage.WordCount];
        Assert.IsTrue(GpuOpticalRasterCoverage.TryCreate(view, projection, sceneOrigin,
            fineMinimum, fineMaximum, 4162.003906250003d, 960, 540, words, out var rays, out var trace, out var prefixPlanes,
            normalizationRadius: 4096f, vertexMinimum: vertexMinimum, vertexMaximum: vertexMaximum));
        Assert.AreEqual(new D3D12VolumeOpticalRasterCounts(0, 0, 0, 0, 160, 0, 0, 416), trace.Counts);
        Assert.AreEqual(0, trace.Counts.AcceptedGlobalSphereMiss);
        Assert.AreEqual(416, trace.Counts.Accepted);
        Assert.IsTrue(trace.IsValid);
        Assert.IsTrue(prefixPlanes.IsValid, "The captured whole-fine-box far-safe profile must produce planes.");
        Span<uint> legacyWords = stackalloc uint[GpuOpticalRasterCoverage.WordCount];
        Assert.IsTrue(GpuOpticalRasterCoverage.TryCreate(view, projection, sceneOrigin,
            fineMinimum, fineMaximum, 4162.003906250003d, 960, 540, legacyWords, out var legacyRays,
            out var legacyTrace, normalizationRadius: 4096f, vertexMinimum: vertexMinimum, vertexMaximum: vertexMaximum));
        Assert.AreEqual(legacyRays, rays);
        Assert.AreEqual(legacyTrace, trace);
        Assert.IsTrue(words.SequenceEqual(legacyWords), "Optional certificate construction cannot alter the existing mask.");
        uint[] retainedWords = [0xffffffff, 0xffffffff, 0xffffffff, 0xffffffff,
            0xffffffff, 0xffffffff, 0xffffffff, 0xfffffffe, 0xfffffff8,
            0xffffffe0, 0xffffff80, 0xffffff00, 0xfffffc00, 0x3ffff000,
            0x01ffc000, 0x001f0000, 0, 0];
        Assert.IsTrue(words.SequenceEqual(retainedWords));
        Assert.AreEqual(new Vector3(16.005283f, 4131.504f, 16.005283f), rays.Eye);
        Assert.AreEqual(new Vector3(0.58725494f, 0.69903207f, -0.4080265f), rays.Forward);
        Assert.AreEqual(new Vector3(0.55835575f, -0.0052414136f, 0.7946378f), rays.Right);
        Assert.AreEqual(new Vector3(-0.31125298f, 0.39064443f, 0.22128f), rays.Up);
        Assert.AreEqual(4097L, trace.SupportNormalX);
        Assert.AreEqual(1057665L, trace.SupportNormalY);
        Assert.AreEqual(4097L, trace.SupportNormalZ);
        Assert.AreEqual(1057681L, trace.SupportLength);
        Assert.AreEqual(4402072453.566408d, trace.SupportMinimum);
        Assert.AreEqual(4402072453.56641d, trace.SupportMaximum);
        Assert.AreEqual(4369877709.842102d, trace.EyeSupportMinimum);
        Assert.AreEqual(4369878742.749344d, trace.EyeSupportMaximum);
        Assert.AreEqual(0.07999999612776422d, trace.NearMinimum);
        Assert.AreEqual(0.07999999612776426d, trace.NearMaximum);
        Assert.AreEqual(150.01043063002675d, trace.FarMinimum);
        Assert.AreEqual(150.0104306300269d, trace.FarMaximum);
        Assert.AreEqual(0.002144169422535937d, trace.NearClipError);
        Assert.AreEqual(0.004285974668164298d, trace.FarClipError);
        // Independent point-prefix checks, using the retained support and eye
        // endpoints rather than the plane producer's inequalities or counters.
        Span<Vector4> packed = stackalloc Vector4[6] { prefixPlanes.UpperX, prefixPlanes.LowerX,
            prefixPlanes.UpperY, prefixPlanes.LowerY, prefixPlanes.UpperZ, prefixPlanes.LowerZ };
        int additional = 0;
        for (int y = 0; y < 540; y += 5)
        for (int x = 0; x < 960; x += 5)
        {
            float sx = (x + .5f) * rays.ScreenScale.X + rays.ScreenBias.X;
            float sy = (y + .5f) * rays.ScreenScale.Y + rays.ScreenBias.Y;
            bool inside = true;
            foreach (var p in packed)
                inside &= (p.X * sx + p.Y * sy) + p.Z > p.W;
            if (!inside) continue;
            if ((words[y * 18 / 540] & (1u << (x * 32 / 960))) == 0) additional++;
            var q = (rays.Forward + sx * rays.Right) + sy * rays.Up;
            double direction = 4097d * q.X + 1057665d * q.Y + 4097d * q.Z;
            Assert.IsGreaterThan(0d, direction);
            for (int corner = 0; corner < 8; corner++)
            {
                var lo = trace.ActualEyeMinimum; var hi = trace.ActualEyeMaximum;
                double ex = (corner & 1) == 0 ? lo.X : hi.X;
                double ey = (corner & 2) == 0 ? lo.Y : hi.Y;
                double ez = (corner & 4) == 0 ? lo.Z : hi.Z;
                double t = (trace.SupportMaximum - (4097 * ex + 1057665 * ey + 4097 * ez)) / direction;
                Assert.IsGreaterThan(0d, t);
                Assert.IsTrue(ex + t * q.X > fineMinimum.X && ex + t * q.X < fineMaximum.X);
                Assert.IsTrue(ey + t * q.Y > fineMinimum.Y && ey + t * q.Y < fineMaximum.Y);
                Assert.IsTrue(ez + t * q.Z > fineMinimum.Z && ez + t * q.Z < fineMaximum.Z);
            }
        }
        Assert.IsGreaterThan(0, additional, "The captured regression must gain proved pixels inside old rejected tiles.");
        Console.WriteLine($"Captured frame3724 additional sampled prefix pixels={additional}; oldmask416/576 unchanged.");
    }
}
