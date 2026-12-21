using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class OpticalRasterPrefixPlaneTests
{
    [TestMethod]
    public void PrefixPlanePayloadIsFixedAndRejectsDisabledOrMalformedPlanes()
    {
        Assert.AreEqual(96, Unsafe.SizeOf<OpticalRasterPrefixPlanes>());
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<OpticalRasterPrefixPlanes>());
        Assert.IsFalse(default(OpticalRasterPrefixPlanes).IsValid);
        var p = new Vector4(0, 0, 1, .001f);
        var valid = new OpticalRasterPrefixPlanes(p, p, p, p, p, p);
        Assert.IsTrue(valid.IsValid);
        foreach (var bad in new[] { Vector4.Zero, new Vector4(float.NaN, 0, 1, 1),
            new Vector4(0, float.PositiveInfinity, 1, 1), new Vector4(0, 0, 1, -1) })
            Assert.IsFalse((valid with { UpperX = bad }).IsValid);
    }

    [TestMethod]
    public void PrefixPlanesDisableForNonFarSafeBoxAndOutsideSupportingPlane()
    {
        Assert.IsFalse(Create(.5f, 9, out _).IsValid);
        Assert.IsFalse(Create(100, 11, out _).IsValid);
        Assert.IsTrue(Create(100, 9, out _).IsValid);
    }

    [TestMethod]
    public void PrefixPlanesBoundCanonicalScreenAtTinyUnevenAndMaximumExtents()
    {
        Span<uint> words = stackalloc uint[GpuOpticalRasterCoverage.WordCount];
        foreach (var (width, height) in new[] { (1, 1), (17, 9), (321, 181), (16384, 16384) })
        {
            var view = Matrix4x4.CreateLookAt(new(0, 0, 9), new(0, 0, 10), Vector3.UnitY);
            var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3, 16f / 9, .08f, 100);
            Assert.IsTrue(GpuOpticalRasterCoverage.TryCreate(view, projection, default,
                new(-64, -64, -64), new(64, 64, 64), 10, width, height, words,
                out _, out _, out var planes, vertexMinimum: new(-64, -64, -64), vertexMaximum: new(64, 64, 64)));
            Assert.IsTrue(planes.IsValid, $"Valid canonical {width}x{height} must remain bounded.");
        }
    }

    [TestMethod]
    public void PackedPlanesRespectIndependentAlignedPrefixGeometryWithFusedAndUnfusedEvaluation()
    {
        var planes = Create(100, 9, out var rays);
        Assert.IsTrue(planes.IsValid);
        var values = new[] { planes.UpperX, planes.LowerX, planes.UpperY, planes.LowerY, planes.UpperZ, planes.LowerZ };
        int accepted = 0;
        for (int y = 0; y < 180; y += 7)
        for (int x = 0; x < 320; x += 7)
        {
            float sx = (x + .5f) * rays.ScreenScale.X + rays.ScreenBias.X;
            float sy = (y + .5f) * rays.ScreenScale.Y + rays.ScreenBias.Y;
            bool inside = true;
            foreach (var p in values)
            {
                float separate = (p.X * sx + p.Y * sy) + p.Z;
                float fused = MathF.FusedMultiplyAdd(p.X, sx, MathF.FusedMultiplyAdd(p.Y, sy, p.Z));
                inside &= separate > p.W && fused > p.W;
            }
            if (!inside) continue;
            accepted++;
            // Independent analytic aligned camera: the source-support plane is z=10.
            // No tile counters, coefficient builder or diagnostic trace participates.
            double qx = rays.Forward.X + (double)sx * rays.Right.X + (double)sy * rays.Up.X;
            double qy = rays.Forward.Y + (double)sx * rays.Right.Y + (double)sy * rays.Up.Y;
            double qz = rays.Forward.Z + (double)sx * rays.Right.Z + (double)sy * rays.Up.Z;
            Assert.IsGreaterThan(0d, qz);
            double t = (10 - rays.Eye.Z) / qz;
            Assert.IsGreaterThan(0d, t);
            Assert.IsLessThan(64d, Math.Abs(rays.Eye.X + qx * t));
            Assert.IsLessThan(64d, Math.Abs(rays.Eye.Y + qy * t));
            Assert.IsLessThan(64d, Math.Abs(rays.Eye.Z + qz * t));
        }
        Assert.IsGreaterThan(0, accepted);
    }

    private static OpticalRasterPrefixPlanes Create(float far, float eyeZ, out OpticalRasterRays rays)
    {
        var view = Matrix4x4.CreateLookAt(new Vector3(0, 0, eyeZ), new Vector3(0, 0, eyeZ + 1), Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3, 16f / 9, .08f, far);
        Span<uint> words = stackalloc uint[GpuOpticalRasterCoverage.WordCount];
        Assert.IsTrue(GpuOpticalRasterCoverage.TryCreate(view, projection, default,
            new(-64, -64, -64), new(64, 64, 64), 10, 320, 180, words,
            out rays, out _, out var planes, vertexMinimum: new(-64, -64, -64), vertexMaximum: new(64, 64, 64)));
        return planes;
    }
}
