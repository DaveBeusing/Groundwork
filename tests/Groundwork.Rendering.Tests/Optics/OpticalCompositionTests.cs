using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.Tests.Optics;

[TestClass]
public sealed class OpticalCompositionTests
{
    [TestMethod]
    public void EmptyAndZeroLengthIntervalsPreserveBackground()
    {
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous([], 123, out var empty));
        Assert.AreEqual(OpticalSegment.Identity, empty);
        OpticalMedium[] media = [new(new(2), new(5))];
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous(media, 0, out var zero));
        Assert.AreEqual(OpticalSegment.Identity, zero);
        Assert.IsTrue(OpticalComposition.TryApplyBackground(empty, new(8, 2, 4), out var result));
        Assert.AreEqual(new Vector3(8, 2, 4), result);
    }

    [TestMethod]
    public void AbsorptionAndEmissionMatchAnalyticSolutionPerChannel()
    {
        OpticalMedium[] media = [new(new(0, 0.5f, 2), new(3, 4, 0))];
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous(media, 2, out var segment));
        Near(new(6, (float)(8 * (1 - Math.Exp(-1))), 0), segment.Radiance);
        Near(new(1, (float)Math.Exp(-1), (float)Math.Exp(-4)), segment.Transmittance);
        Assert.IsTrue(OpticalComposition.TryApplyBackground(segment, new(10), out var result));
        Near(segment.Radiance + segment.Transmittance * 10, result);
    }

    [TestMethod]
    public void CoextensiveMediaSumCoefficientsBeforeOneIntegration()
    {
        OpticalMedium[] overlap = [new(new(1), new(2)), new(new(3), new(5))];
        OpticalMedium[] combined = [new(new(4), new(7))];
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous(overlap, 2, out var actual));
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous(combined, 2, out var expected));
        Assert.AreEqual(expected, actual);
        Near(new((float)(1.75 * (1 - Math.Exp(-8)))), actual.Radiance);
        Array.Reverse(overlap);
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous(overlap, 2, out var reversed));
        Assert.AreEqual(reversed, actual);
    }

    [TestMethod]
    public void ThinSegmentsRetainEmissionInsteadOfCancellation()
    {
        OpticalMedium[] media = [new(new(1e-20f), new(1e20f))];
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous(media, 1e-20, out var segment));
        Near(Vector3.One, segment.Radiance);
        Assert.AreEqual(Vector3.One, segment.Transmittance);
    }

    [TestMethod]
    public void DisjointSegmentSplitMatchesSingleIntervalAndCompositionIsOrdered()
    {
        OpticalMedium[] media = [new(new(0.1f, 0.2f, 0.3f), new(1, 2, 4))];
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous(media, 8, out var whole));
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous(media, 3, out var near));
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous(media, 5, out var far));
        Assert.IsTrue(OpticalComposition.TryComposeFrontToBack(near, far, out var split));
        Near(whole.Radiance, split.Radiance);
        Near(whole.Transmittance, split.Transmittance);

        var a = new OpticalSegment(new(2), new(0.5f));
        var b = new OpticalSegment(new(4), new(0.25f));
        Assert.IsTrue(OpticalComposition.TryComposeFrontToBack(a, b, out var ab));
        Assert.IsTrue(OpticalComposition.TryComposeFrontToBack(b, a, out var ba));
        Assert.AreEqual(new Vector3(4), ab.Radiance);
        Assert.AreEqual(new Vector3(4.5f), ba.Radiance);
        Assert.AreEqual(new Vector3(0.125f), ab.Transmittance);
    }

    [TestMethod]
    public void CompositionIsAssociativeAndIdentityPreservesHdr()
    {
        var a = new OpticalSegment(new(8, 4, 2), new(0.5f));
        var b = new OpticalSegment(new(4, 3, 1), new(0.25f));
        var c = new OpticalSegment(new(2, 1, 3), new(0.75f));
        Assert.IsTrue(OpticalComposition.TryComposeFrontToBack(a, b, out var ab));
        Assert.IsTrue(OpticalComposition.TryComposeFrontToBack(ab, c, out var left));
        Assert.IsTrue(OpticalComposition.TryComposeFrontToBack(b, c, out var bc));
        Assert.IsTrue(OpticalComposition.TryComposeFrontToBack(a, bc, out var right));
        Assert.AreEqual(left, right);
        Assert.IsTrue(OpticalComposition.TryComposeFrontToBack(OpticalSegment.Identity, a, out var identity));
        Assert.AreEqual(a, identity);
    }

    [TestMethod]
    public void OpaqueLimitIsFiniteAndDoesNotLeakBackground()
    {
        OpticalMedium[] media = [new(new(float.MaxValue), new(float.MaxValue))];
        Assert.IsTrue(OpticalComposition.TryIntegrateHomogeneous(media, double.MaxValue, out var segment));
        Assert.AreEqual(new OpticalSegment(Vector3.One, Vector3.Zero), segment);
        Assert.IsTrue(OpticalComposition.TryApplyBackground(segment, new(float.MaxValue), out var result));
        Assert.AreEqual(Vector3.One, result);
    }

    [TestMethod]
    public void InvalidAndUnrepresentableInputsFailWithoutPublishingPartialValues()
    {
        foreach (var bad in new[] { -1f, float.NaN, float.NegativeInfinity, float.PositiveInfinity })
        {
            Assert.IsFalse(OpticalComposition.TryIntegrateHomogeneous([new(new(bad, 0, 0), Vector3.Zero)], 0, out var segment));
            Assert.AreEqual(OpticalSegment.Identity, segment);
            Assert.IsFalse(OpticalComposition.TryIntegrateHomogeneous([new(Vector3.Zero, new(0, bad, 0))], 1, out _));
            Assert.IsFalse(OpticalComposition.TryApplyBackground(OpticalSegment.Identity, new(0, 0, bad), out _));
            Assert.IsFalse(OpticalComposition.TryComposeFrontToBack(new(new(bad), Vector3.One), OpticalSegment.Identity, out _));
        }
        foreach (var bad in new[] { -1d, double.NaN, double.NegativeInfinity, double.PositiveInfinity })
            Assert.IsFalse(OpticalComposition.TryIntegrateHomogeneous([], bad, out _));
        Assert.IsFalse(OpticalComposition.TryIntegrateHomogeneous([new(Vector3.Zero, new(float.MaxValue))], 2, out _));
        Assert.IsFalse(OpticalComposition.TryComposeFrontToBack(new(Vector3.Zero, new(1.01f)), OpticalSegment.Identity, out _));
        var maximal = new OpticalSegment(new(float.MaxValue), Vector3.One);
        Assert.IsFalse(OpticalComposition.TryApplyBackground(maximal, new(float.MaxValue), out var rejected));
        Assert.AreEqual(Vector3.Zero, rejected);
        Assert.IsFalse(OpticalComposition.TryComposeFrontToBack(maximal, maximal, out _));
    }

    [TestMethod]
    public void WarmReferenceArithmeticAllocatesNoManagedMemory()
    {
        OpticalMedium[] media = [new(new(0.1f), new(1)), new(new(0.2f), new(2))];
        static void Run(OpticalMedium[] inputs)
        {
            for (var i = 0; i < 1000; i++)
            {
                OpticalComposition.TryIntegrateHomogeneous(inputs, 10, out var segment);
                OpticalComposition.TryComposeFrontToBack(segment, segment, out var composed);
                OpticalComposition.TryApplyBackground(composed, Vector3.One, out _);
            }
        }
        Run(media);
        var before = GC.GetAllocatedBytesForCurrentThread();
        Run(media);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.AreEqual(0L, allocated);
    }

    private static void Near(Vector3 expected, Vector3 actual)
    {
        Assert.AreEqual(expected.X, actual.X, 2e-6f * MathF.Max(1, MathF.Abs(expected.X)));
        Assert.AreEqual(expected.Y, actual.Y, 2e-6f * MathF.Max(1, MathF.Abs(expected.Y)));
        Assert.AreEqual(expected.Z, actual.Z, 2e-6f * MathF.Max(1, MathF.Abs(expected.Z)));
    }
}

