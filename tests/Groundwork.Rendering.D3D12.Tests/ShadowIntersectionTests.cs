using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpShadowDepthPreservesInclusiveCascadeBoundariesAndFarAdmission()
    {
        // A nondegenerate triangle with analytically exact bounds [-1, 1] on every axis.
        var mesh = RenderMesh.Create(
            [new(-1, -1, -1), new(1, 1, -1), new(-1, 1, 1)], [0, 1, 2], []);
        var region = new RenderMeshRegion([new RenderMeshInstance(mesh, Vector3.Zero)]);
        using var gpu = new GpuDevice(true, region: region);
        AssertPlanetAdapter(gpu.Adapter, true);
        var geometry = gpu.ActiveMeshGeometry;
        Assert.IsNotNull(geometry);
        var basis = new ShadowBasis(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ);
        var absent = default(ShadowCascade);

        Verify(new(new(0, 0, 1, 1), true), true, "Interior");
        foreach (var axis in new[] { 0, 1 })
        foreach (var sign in new[] { -1f, 1f })
        {
            var touching = sign * 2;
            var inward = sign > 0 ? MathF.BitDecrement(touching) : MathF.BitIncrement(touching);
            var outward = sign > 0 ? MathF.BitIncrement(touching) : MathF.BitDecrement(touching);
            Verify(Cascade(axis, touching), true, $"Axis {axis}, touching {touching}");
            Verify(Cascade(axis, inward), true, $"Axis {axis}, adjacent inward {inward:R}");
            Verify(Cascade(axis, outward), false, $"Axis {axis}, adjacent outward {outward:R}");
        }

        Verify(new(new(0, 0, 1, 1), false), false, "Invalid cascade");
        Verify(new(new(float.NaN, 0, 1, 1), true), false, "NaN X");
        Verify(new(new(0, float.NaN, 1, 1), true), false, "NaN Y");
        Verify(new(new(0, 0, float.NaN, 1), true), false, "NaN inverse radius");

        // A rejected near cascade must not prevent admission by the far cascade.
        var farAdmitted = geometry.ShadowDepth(basis, Cascade(0, 4), Cascade(1, 2));
        Assert.AreEqual(-1f, farAdmitted.Min, "Far cascade supplies the minimum depth.");
        Assert.AreEqual(1f, farAdmitted.Max, "Far cascade supplies the maximum depth.");

        foreach (var near in new[] { Cascade(1, 4), Cascade(1, float.NaN), absent })
        {
            var depth = geometry.ShadowDepth(basis, near, Cascade(0, 0));
            Assert.AreEqual(-1f, depth.Min, "Far admission after near Y/invalid rejection.");
            Assert.AreEqual(1f, depth.Max, "Far admission after near Y/invalid rejection.");
        }
        var neither = geometry.ShadowDepth(basis, absent, absent);
        Assert.AreEqual(float.PositiveInfinity, neither.Min);
        Assert.AreEqual(float.NegativeInfinity, neither.Max);

        static ShadowCascade Cascade(int axis, float center) =>
            new(axis == 0 ? new Vector4(center, 0, 1, 1) : new Vector4(0, center, 1, 1), true);

        void Verify(ShadowCascade cascade, bool admitted, string context)
        {
            var depth = geometry.ShadowDepth(basis, cascade, absent);
            Assert.AreEqual(admitted ? -1f : float.PositiveInfinity, depth.Min, context + " minimum");
            Assert.AreEqual(admitted ? 1f : float.NegativeInfinity, depth.Max, context + " maximum");
        }
    }
}
