using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class OpticalRasterCoverageTests
{
    private static Matrix4x4 Projection(float far = 100, float aspect = 16f / 9) =>
        Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3, aspect, .08f, far);

    private static Matrix4x4 OutwardView(float eye = 9) =>
        Matrix4x4.CreateLookAt(new Vector3(0, 0, eye), new Vector3(0, 0, eye + 1), Vector3.UnitY);

    private static bool Create(Matrix4x4 view, Matrix4x4 projection, uint[] words,
        out OpticalRasterRays rays, PropPoint origin = default,
        PropPoint? min = null, PropPoint? max = null, double radius = 10,
        int width = 320, int height = 180) =>
        GpuOpticalRasterCoverage.TryCreate(view, projection, origin,
            min ?? new PropPoint(-64, -64, -64), max ?? new PropPoint(64, 64, 64),
            radius, width, height, words, out rays,
            vertexMinimum: min ?? new PropPoint(-64, -64, -64),
            vertexMaximum: max ?? new PropPoint(64, 64, 64));

    [TestMethod]
    public void ElevatedInwardGrazingTilesRequireGlobalSphereMissRatherThanNominalBodyMiss()
    {
        var view = Matrix4x4.CreateLookAt(new(0, 0, 20), new(1, 0, 19.9f), Vector3.UnitY);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(.1f, 1, .08f, 100);
        var words = new uint[18];
        bool Run(double radius, out D3D12VolumeOpticalRasterTrace trace) =>
            GpuOpticalRasterCoverage.TryCreate(view, projection, default, new(-1,-1,-1), new(1,1,1),
                radius, 319, 179, words, out _, out trace);
        Assert.IsTrue(Run(10, out var miss));
        Assert.AreEqual(576, miss.Counts.AcceptedGlobalSphereMiss);
        Assert.IsTrue(miss.Counts.IsComplete);
        Assert.IsTrue(words.All(word => word == uint.MaxValue));
        Assert.AreEqual(0, miss.Counts.AcceptedOutsideSupport);
        foreach (double actualEnvelope in new[] { 19.99, 20.0, 20.1 })
        {
            Assert.IsTrue(Run(actualEnvelope, out var hit));
            Assert.AreEqual(0, hit.Counts.AcceptedGlobalSphereMiss,
                "An enlarged terrain/actor envelope must replace the nominal-body miss.");
            Assert.IsTrue(words.All(word => word == 0));
            Assert.IsTrue(hit.Counts.IsComplete);
        }
        // A short far plane cannot hide a future global sphere intersection.
        projection = Matrix4x4.CreatePerspectiveFieldOfView(.1f, 1, .08f, .2f);
        Assert.IsTrue(Run(19.99, out var beyondFar));
        Assert.AreEqual(0, beyondFar.Counts.Accepted);
    }

    [TestMethod]
    public void GlobalSphereMissUsesWorldEyeAcrossSceneOriginRebases()
    {
        var words = new uint[18];
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(.1f, 1, .08f, 100);
        foreach (var origin in new[] { Vector3.Zero, new Vector3(30, -27, 11), new Vector3(-128, 64, -256) })
        {
            var eye = new Vector3(0, 0, 20) - origin;
            var view = Matrix4x4.CreateLookAt(eye, eye + new Vector3(1, 0, -.1f), Vector3.UnitY);
            Assert.IsTrue(GpuOpticalRasterCoverage.TryCreate(view, projection,
                new(origin.X, origin.Y, origin.Z), new(-1,-1,-1), new(1,1,1),
                10, 319, 179, words, out _, out var trace));
            Assert.AreEqual(576, trace.Counts.AcceptedGlobalSphereMiss);
            Assert.IsTrue(trace.Counts.IsComplete);
            Assert.IsTrue(words.All(word => word == uint.MaxValue));
        }
    }

    [TestMethod]
    public void GrazingTangencyFailsClosedAndEveryAcceptedPixelMissesActualEnvelope()
    {
        var eye = new Vector3(0, 0, 20);
        var projection = Projection(100, 1);
        var tangent = Matrix4x4.CreateLookAt(eye, eye + new Vector3(.5f, 0, -MathF.Sqrt(.75f)), Vector3.UnitY);
        var words = new uint[18];
        Assert.IsTrue(GpuOpticalRasterCoverage.TryCreate(tangent, projection, default, new(-1,-1,-1),
            new(1,1,1), 10, 1, 1, words, out _, out var tangentTrace));
        Assert.AreEqual(0, tangentTrace.Counts.AcceptedGlobalSphereMiss);
        Assert.AreEqual(575, tangentTrace.Counts.EmptyPixelTile);
        var view = Matrix4x4.CreateLookAt(eye, eye + new Vector3(1, 0, -1), Vector3.UnitY);
        foreach (float normalization in new[] { 1f, 10f, 4096f })
        {
            Assert.IsTrue(GpuOpticalRasterCoverage.TryCreate(view, projection, default, new(-1,-1,-1),
                new(1,1,1), 10, 319, 179, words, out var rays, out var trace, normalization));
            Assert.IsTrue(trace.Counts.IsComplete);
            Assert.IsGreaterThan(0, trace.Counts.AcceptedGlobalSphereMiss);
            Assert.IsGreaterThan(0, trace.Counts.DirectionRejected);
            for (int y = 0; y < 179; y++)
            for (int x = 0; x < 319; x++)
            {
                int bit = y * 18 / 179 * 32 + x * 32 / 319;
                if ((words[bit >> 5] & (1u << (bit & 31))) == 0) continue;
                float sx = (x + .5f) * rays.ScreenScale.X + rays.ScreenBias.X;
                float sy = (y + .5f) * rays.ScreenScale.Y + rays.ScreenBias.Y;
                var q = (rays.Forward + sx * rays.Right) + sy * rays.Up;
                double a = (double)q.X*q.X + (double)q.Y*q.Y + (double)q.Z*q.Z;
                double b = (double)rays.Eye.X*q.X + (double)rays.Eye.Y*q.Y + (double)rays.Eye.Z*q.Z;
                double c = (double)rays.Eye.X*rays.Eye.X + (double)rays.Eye.Y*rays.Eye.Y + (double)rays.Eye.Z*rays.Eye.Z - 100;
                Assert.IsTrue(b >= 0 || b*b-a*c < 0, "A granted pixel has a future opaque-envelope intersection.");
                foreach (float distance in new[] { 0f, .0001f, .01f, 1f, 7f, 30f, 100f, 10000f })
                {
                    var product = q * (distance / normalization);
                    var point = rays.Eye * (1f / normalization) + product;
                    double px = (double)point.X*normalization, py = (double)point.Y*normalization, pz = (double)point.Z*normalization;
                    Assert.IsGreaterThan(100.0, px*px+py*py+pz*pz, "Rounded transport sample entered the authenticated sphere.");
                }
            }
        }
    }

    [TestMethod]
    public void GlobalSphereCounterPreservesPositionalShapeAndCompletePartition()
    {
        var counts = new D3D12VolumeOpticalRasterCounts(0,0,0,0,0,0,0,0)
            { AcceptedGlobalSphereMiss = 576 };
        Assert.IsTrue(counts.IsComplete);
        Assert.AreEqual(576, counts.Accepted);
        Assert.IsFalse((counts with { AcceptedGlobalSphereMiss = -1 }).IsComplete);
        Assert.IsFalse((counts with { AcceptedGlobalSphereMiss = 577 }).IsComplete);
        Assert.IsFalse((counts with { DirectionRejected = 1 }).IsComplete);
    }

    [TestMethod]
    public void CompleteOutwardPrefixCoversEveryNonemptyTile()
    {
        var words = new uint[18];
        Assert.IsTrue(Create(OutwardView(), Projection(), words, out var rays));
        Assert.IsTrue(words.All(word => word == uint.MaxValue));
        Assert.IsGreaterThan(0f, rays.Forward.Z);
        Assert.IsLessThan(0f, rays.ScreenScale.Y);
        Assert.IsGreaterThan(0f, rays.Right.Length());
        Assert.IsGreaterThan(0f, rays.Up.Length());
    }

    [TestMethod]
    public void HorizonViewCanGrantSkyTilesWithoutGrantingTheWholeFrame()
    {
        var eye = new Vector3(0, 0, 1);
        var view = Matrix4x4.CreateLookAt(eye, eye + Vector3.UnitX, Vector3.UnitZ);
        var words = new uint[18];
        Assert.IsTrue(Create(view, Projection(500), words, out _,
            origin: new PropPoint(0, 0, 4096),
            min: new(-128, -128, 3969), max: new(128, 128, 4225), radius: 4154));
        Assert.IsTrue(words.Any(word => word != 0));
        Assert.IsTrue(words.Any(word => word != uint.MaxValue));
        Assert.AreEqual(0u, words[^1], "Inward rays cannot borrow upward sky coverage.");
    }

    [TestMethod]
    public void EveryGrantedTileContainsAllItsPixelSphereExitPrefixes()
    {
        const int width = 319, height = 179;
        var eye = new Vector3(0, 0, 1);
        var view = Matrix4x4.CreateLookAt(eye, eye + Vector3.UnitX, Vector3.UnitZ);
        PropPoint min = new(-128, -128, 3969), max = new(128, 128, 4225);
        var words = new uint[18];
        Assert.IsTrue(Create(view, Projection(500), words, out var rays,
            origin: new PropPoint(0, 0, 4096),
            min: min, max: max, radius: 4154, width: width, height: height));
        int grantedPixels = 0;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int tile = (y * 18 / height) * 32 + x * 32 / width;
            if ((words[tile >> 5] & (1u << (tile & 31))) == 0) continue;
            grantedPixels++;
            // Independent per-pixel double sphere intersection, not the tile
            // support-plane algorithm. This is a regression oracle, not the proof.
            double sx = 2 * (x + .5) / width - 1, sy = 1 - 2 * (y + .5) / height;
            double qx = rays.Forward.X + sx * rays.Right.X + sy * rays.Up.X;
            double qy = rays.Forward.Y + sx * rays.Right.Y + sy * rays.Up.Y;
            double qz = rays.Forward.Z + sx * rays.Right.Z + sy * rays.Up.Z;
            double a = qx * qx + qy * qy + qz * qz;
            double b = rays.Eye.X * qx + rays.Eye.Y * qy + rays.Eye.Z * qz;
            double c = (double)rays.Eye.X * rays.Eye.X + (double)rays.Eye.Y * rays.Eye.Y +
                (double)rays.Eye.Z * rays.Eye.Z - 4154.0 * 4154;
            double t = -c / (b + Math.Sqrt(b * b - a * c));
            double px = rays.Eye.X + t * qx, py = rays.Eye.Y + t * qy, pz = rays.Eye.Z + t * qz;
            Assert.IsTrue(px > min.X && px < max.X && py > min.Y && py < max.Y &&
                pz > min.Z && pz < max.Z, $"Pixel {x},{y}, tile {tile}");
        }
        Assert.IsGreaterThan(0, grantedPixels);
    }

    [TestMethod]
    public void ActualFarPlaneCanDenyOtherwiseCoveredPrefixes()
    {
        var words = new uint[18];
        Assert.IsTrue(Create(OutwardView(), Projection(.5f), words, out _));
        Assert.IsTrue(words.All(word => word == 0));
    }

    [TestMethod]
    public void StrictFineBoundaryNeverGrantsRoundedEnvelopeContact()
    {
        var words = new uint[18];
        Assert.IsTrue(Create(OutwardView(), Projection(), words, out _,
            max: new PropPoint(64, 64, 10)));
        Assert.IsTrue(words.All(word => word == 0));
    }

    [TestMethod]
    public void OutsideSupportPlaneMovingAwayNeedsNoUnrelatedFineBox()
    {
        var words = new uint[18];
        Assert.IsTrue(Create(OutwardView(11), Projection(), words, out _,
            min: new PropPoint(-1, -1, -1), max: new PropPoint(1, 1, 1)));
        Assert.IsTrue(words.All(word => word == uint.MaxValue));
    }

    [TestMethod]
    public void RebasedActualViewReturnsTheSameCanonicalEyeAndCoverage()
    {
        var first = new uint[18];
        var rebased = new uint[18];
        Assert.IsTrue(Create(OutwardView(), Projection(), first, out var a));
        Assert.IsTrue(Create(OutwardView(1), Projection(), rebased, out var b,
            origin: new PropPoint(0, 0, 8)));
        CollectionAssert.AreEqual(first, rebased);
        Assert.AreEqual(a.Eye, b.Eye);
        Assert.AreEqual(a.Forward, b.Forward);
        Assert.AreEqual(a.Right, b.Right);
        Assert.AreEqual(a.Up, b.Up);
    }

    [TestMethod]
    public void ProjectionAspectChangesTheReturnedActualRayScale()
    {
        var a = new uint[18];
        var b = new uint[18];
        Assert.IsTrue(Create(OutwardView(), Projection(aspect: 1), a, out var square));
        Assert.IsTrue(Create(OutwardView(), Projection(aspect: 2), b, out var wide));
        Assert.IsGreaterThan(square.Right.Length(), wide.Right.Length());
        Assert.AreEqual(square.Up, wide.Up);
    }

    [TestMethod]
    public void TinyTargetLeavesEmptyTilesFalseAndMapsItsActualPixel()
    {
        var words = new uint[18];
        Assert.IsTrue(Create(OutwardView(), Projection(), words, out _, width: 1, height: 1));
        Assert.AreEqual(1u, words[0]);
        Assert.IsTrue(words.Skip(1).All(word => word == 0));
    }

    [TestMethod]
    public void InvalidInputAlwaysClearsTheWholeDestination()
    {
        var invalidView = Matrix4x4.Identity;
        invalidView.M11 = 0;
        var skew = Projection();
        skew.M31 = .001f;
        var nan = Matrix4x4.Identity;
        nan.M12 = float.NaN;
        foreach (var pair in new[] { (invalidView, Projection()), (nan, Projection()),
                     (OutwardView(), skew), (OutwardView(), Matrix4x4.Identity) })
        {
            var words = Enumerable.Repeat(uint.MaxValue, 20).ToArray();
            Assert.IsFalse(Create(pair.Item1, pair.Item2, words, out var rays));
            Assert.AreEqual(default, rays);
            Assert.IsTrue(words.All(word => word == 0));
        }
    }

    [TestMethod]
    public void DeniesUnsupportedFiniteProfilesWithoutGuessingAMargin()
    {
        foreach (var radius in new[] { double.NaN, double.PositiveInfinity, 0, -1, 32769 })
        {
            var words = Enumerable.Repeat(uint.MaxValue, 18).ToArray();
            Assert.IsFalse(Create(OutwardView(), Projection(), words, out _, radius: radius));
            Assert.IsTrue(words.All(word => word == 0));
        }
        var outside = new uint[18];
        Assert.IsFalse(Create(OutwardView(), Projection(), outside, out _,
            origin: new PropPoint(1e12, 0, 0)));
        Assert.IsFalse(Create(OutwardView(), Projection(), new uint[17], out _));
        Assert.IsFalse(Create(OutwardView(), Projection(), outside, out _, width: 0));
    }

    [TestMethod]
    public void CentreEyeWithoutNonzeroSupportNormalFailsClosed()
    {
        var words = new uint[18];
        Assert.IsFalse(Create(OutwardView(0), Projection(), words, out _));
        Assert.IsTrue(words.All(word => word == 0));
    }

    [TestMethod]
    public void EyeRadiusUpperBoundContainsExactInverseAndRoundedShaderEye()
    {
        // The inverse of this diagonal matrix is known independently; M33 is an
        // exact binary32 value whose inverse is not representable in binary32.
        var view = Matrix4x4.Identity;
        view.M11 = 1.125f;
        view.M22 = .875f;
        view.M33 = -MathF.BitIncrement(1);
        view.M41 = .125f;
        view.M42 = -.25f;
        view.M43 = 9;
        var words = new uint[18];
        Assert.IsTrue(Create(view, Projection(), words, out var rays));
        var combined = Matrix4x4.Identity * view * Projection();
        // This diagonal (clipX,clipY,clipW) map has an independent scalar inverse.
        double ex = -(double)combined.M41 / combined.M11;
        double ey = -(double)combined.M42 / combined.M22;
        double ez = -(double)combined.M44 / combined.M34;
        double exactInverseRadius = Math.Sqrt(ex * ex + ey * ey + ez * ez);
        double shaderRadius = Math.Sqrt((double)rays.Eye.X * rays.Eye.X +
            (double)rays.Eye.Y * rays.Eye.Y + (double)rays.Eye.Z * rays.Eye.Z);
        Assert.IsTrue(double.IsFinite(rays.EyeRadiusUpperBound));
        Assert.IsGreaterThanOrEqualTo(exactInverseRadius, rays.EyeRadiusUpperBound);
        Assert.IsGreaterThan(shaderRadius, rays.EyeRadiusUpperBound);
        // A shell on the actual eye cannot pass the caller's strict inner-shell
        // test merely because the shader eye was rounded down.
        Assert.IsGreaterThanOrEqualTo(exactInverseRadius, rays.EyeRadiusUpperBound);
    }

    [TestMethod]
    public void ObliqueNonorthogonalActualViewRaysReprojectIntoTheirOriginalPixels()
    {
        var eye = new Vector3(1, 2, 9);
        var view = Matrix4x4.CreateLookAt(eye, eye + Vector3.Normalize(eye), Vector3.UnitY);
        // Deliberately break exact orthogonality. Using a transpose instead of the
        // actual inverse, or a separately supplied sky basis, fails this check.
        view.M12 += 1f / 64;
        view.M23 -= 1f / 128;
        var projection = Projection(aspect: 319f / 179);
        var words = new uint[18];
        Assert.IsTrue(Create(view, projection, words, out var rays, width: 319, height: 179));
        foreach (var pixel in new[] { (0, 0), (318, 0), (0, 178), (318, 178), (159, 89), (91, 137) })
        {
            var q = ShaderRay(rays, pixel.Item1, pixel.Item2, fused: false);
            var position = rays.Eye + q * 4;
            var combined = Matrix4x4.Identity * view * projection;
            var clip = Vector4.Transform(new Vector4(position, 1), combined);
            Assert.IsGreaterThan(0f, clip.W);
            double expectedX = 2 * (pixel.Item1 + .5) / 319 - 1;
            double expectedY = 1 - 2 * (pixel.Item2 + .5) / 179;
            // This tolerance verifies reprojection, not coverage admission. The
            // production admission uses outward intervals rather than this tolerance.
            Assert.AreEqual(expectedX, (double)clip.X / clip.W, 0.00002);
            Assert.AreEqual(expectedY, (double)clip.Y / clip.W, 0.00002);
        }
    }

    [TestMethod]
    public void GrantedNondivisibleTilesEncloseReturnedFloatScreenAndFusedRayPaths()
    {
        const int width = 319, height = 179;
        var eye = new Vector3(0, 0, 1);
        var view = Matrix4x4.CreateLookAt(eye, eye + Vector3.UnitX, Vector3.UnitZ);
        PropPoint min = new(-128, -128, 3969), max = new(128, 128, 4225);
        var words = new uint[18];
        Assert.IsTrue(Create(view, Projection(500), words, out var rays,
            origin: new PropPoint(0, 0, 4096),
            min: min, max: max, radius: 4154, width: width, height: height));
        int granted = 0;
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int tile = (y * 18 / height) * 32 + x * 32 / width;
            if ((words[tile >> 5] & (1u << (tile & 31))) == 0) continue;
            granted++;
            foreach (bool fused in new[] { false, true })
            {
                var q = ShaderRay(rays, x, y, fused);
                double a = (double)q.X * q.X + (double)q.Y * q.Y + (double)q.Z * q.Z;
                double b = (double)rays.Eye.X * q.X + (double)rays.Eye.Y * q.Y + (double)rays.Eye.Z * q.Z;
                double c = (double)rays.Eye.X * rays.Eye.X + (double)rays.Eye.Y * rays.Eye.Y +
                    (double)rays.Eye.Z * rays.Eye.Z - 4154.0 * 4154;
                double t = -c / (b + Math.Sqrt(b * b - a * c));
                double px = rays.Eye.X + t * q.X, py = rays.Eye.Y + t * q.Y, pz = rays.Eye.Z + t * q.Z;
                Assert.IsTrue(px > min.X && px < max.X && py > min.Y && py < max.Y &&
                    pz > min.Z && pz < max.Z, $"F32 pixel {x},{y}, fused={fused}");
            }
        }
        Assert.IsGreaterThan(0, granted);
    }

    private static Vector3 ShaderRay(OpticalRasterRays rays, int x, int y, bool fused)
    {
        float sx = fused ? MathF.FusedMultiplyAdd(x + .5f, rays.ScreenScale.X, rays.ScreenBias.X) :
            Add(Multiply(x + .5f, rays.ScreenScale.X), rays.ScreenBias.X);
        float sy = fused ? MathF.FusedMultiplyAdd(y + .5f, rays.ScreenScale.Y, rays.ScreenBias.Y) :
            Add(Multiply(y + .5f, rays.ScreenScale.Y), rays.ScreenBias.Y);
        return new(Component(rays.Forward.X, rays.Right.X, rays.Up.X),
            Component(rays.Forward.Y, rays.Right.Y, rays.Up.Y),
            Component(rays.Forward.Z, rays.Right.Z, rays.Up.Z));

        float Component(float forward, float right, float up) => fused ?
            MathF.FusedMultiplyAdd(sy, up, MathF.FusedMultiplyAdd(sx, right, forward)) :
            Add(Add(forward, Multiply(sx, right)), Multiply(sy, up));
        static float Multiply(float a, float b) => (float)((double)a * b);
        static float Add(float a, float b) => (float)((double)a + b);
    }


    [TestMethod]
    public void NonPowerOfTwoNormalizationEnclosesTheEffectiveShaderEye()
    {
        const float radius = 7;
        var words = new uint[18];
        Assert.IsTrue(GpuOpticalRasterCoverage.TryCreate(OutwardView(), Projection(), default,
            new PropPoint(-64, -64, -64), new PropPoint(64, 64, 64),
            10, 320, 180, words, out var rays, normalizationRadius: radius));
        float reciprocal = 1f / radius;
        float normalizedZ = (float)((double)rays.Eye.Z * reciprocal);
        double effectiveZ = (double)normalizedZ * radius;
        Assert.IsGreaterThan((double)rays.Eye.Z, effectiveZ,
            "This fixture must exercise the outward shift caused by actual F32 normalisation.");
        double normalizedX = (float)((double)rays.Eye.X * reciprocal);
        double normalizedY = (float)((double)rays.Eye.Y * reciprocal);
        double effectiveRadius = radius * Math.Sqrt(normalizedX * normalizedX +
            normalizedY * normalizedY + (double)normalizedZ * normalizedZ);
        Assert.IsGreaterThanOrEqualTo(effectiveRadius, rays.EyeRadiusUpperBound);
        Assert.IsGreaterThanOrEqualTo(effectiveZ, rays.EyeRadiusUpperBound,
            "The shifted shader eye must not pass a strict shell boundary at effectiveZ.");
    }

    [TestMethod]
    public void InvalidNormalizationRadiusFailsClosedAndClearsTiles()
    {
        foreach (float radius in new[] { 0f, -1f, float.NaN, float.PositiveInfinity, 32769f, float.Epsilon })
        {
            var words = Enumerable.Repeat(uint.MaxValue, 18).ToArray();
            Assert.IsFalse(GpuOpticalRasterCoverage.TryCreate(OutwardView(), Projection(), default,
                new PropPoint(-64, -64, -64), new PropPoint(64, 64, 64),
                10, 320, 180, words, out var rays, normalizationRadius: radius));
            Assert.IsTrue(words.All(word => word == 0));
            Assert.AreEqual(default, rays);
        }
    }


    [TestMethod]
    public void SubnormalEyeOperandMayFlushEvenWhenScaledResultWouldBeNormal()
    {
        var view = OutwardView();
        view.M41 = MathF.ScaleB(1, -127);
        // In this view the canonical eye X is positive. Without input-FTZ
        // enclosure, some outward/right prefixes could wrongly fit X>eyeX/2.
        double positiveMinimum = (double)view.M41 / 2;
        var words = new uint[18];
        Assert.IsTrue(GpuOpticalRasterCoverage.TryCreate(view, Projection(), default,
            new PropPoint(positiveMinimum, -64, -64), new PropPoint(64, 64, 64),
            10, 320, 180, words, out _, normalizationRadius: 1f / 64));
        Assert.IsTrue(words.All(word => word == 0),
            "An F32 subnormal eye operand may flush to X=0 before multiplication by64.");
    }


    [TestMethod]
    public void CameraComesFromTheRoundedCombinedUniformNotTheSeparateViewInverse()
    {
        var view = Matrix4x4.Identity;
        view.M11 = 3;
        view.M33 = -1;
        view.M41 = 5;
        view.M43 = 9;
        var projection = Projection();
        projection.M11 = 1f / 3;
        var combined = Matrix4x4.Identity * view * projection;
        // 3*(1/3f) rounds to1, whereas 5*(1/3f) rounds upward. Therefore
        // the combined raster camera differs from inverse(View)'s -5/3.
        Assert.AreEqual(1f, combined.M11);
        var words = new uint[18];
        Assert.IsTrue(Create(view, projection, words, out var rays));
        Assert.AreEqual(-combined.M41, rays.Eye.X);
        Assert.AreNotEqual((float)(-5.0 / 3), rays.Eye.X);
    }


    [TestMethod]
    public void ActualNearClearanceIncludesTinyNearPlaneTranslationCancellation()
    {
        const float requestedNear = .00001f;
        var view = OutwardView(15000);
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3, 16f / 9,
            requestedNear, 1);
        var combined = Matrix4x4.Identity * view * projection;
        var words = new uint[18];
        Assert.IsTrue(Create(view, projection, words, out var rays,
            min: new PropPoint(-64, -64, 14936), max: new PropPoint(64, 64, 15064), radius: 15001));
        // Independent scalar near intersection for this diagonal combined map.
        double eyeZ = -(double)combined.M44 / combined.M34;
        double clipZAtEye = eyeZ * combined.M33 + combined.M43;
        double actualNearDistance = Math.Max(0, -clipZAtEye / combined.M33);
        Assert.IsGreaterThan((double)requestedNear * 4, actualNearDistance,
            "The fixture must exercise actual projection-cancellation displacement.");
        Assert.IsGreaterThanOrEqualTo(actualNearDistance, rays.NearClearanceRadiusMeters);
        Assert.IsTrue(double.IsFinite(rays.NearClearanceRadiusMeters));
    }


    [TestMethod]
    public void FullVertexDomainBoundsBothEarlyFarClipAndNearClearance()
    {
        var tightWords = new uint[18];
        var wideWords = new uint[18];
        Assert.IsTrue(GpuOpticalRasterCoverage.TryCreate(OutwardView(), Projection(), default,
            new PropPoint(-64, -64, -64), new PropPoint(64, 64, 64),
            10, 320, 180, tightWords, out var tight,
            vertexMinimum: new PropPoint(-10, -10, -10), vertexMaximum: new PropPoint(10, 10, 10)));
        Assert.IsTrue(GpuOpticalRasterCoverage.TryCreate(OutwardView(), Projection(), default,
            new PropPoint(-64, -64, -64), new PropPoint(64, 64, 64),
            10, 320, 180, wideWords, out var wide,
            vertexMinimum: new PropPoint(-32000, -32000, -32000), vertexMaximum: new PropPoint(32000, 32000, 32000)));
        Assert.IsTrue(tightWords.Any(word => word != 0));
        Assert.IsTrue(wideWords.All(word => word == 0),
            "Far clipping error must use all VS operands, not only the narrow ray prefix.");
        Assert.IsGreaterThan(tight.NearClearanceRadiusMeters, wide.NearClearanceRadiusMeters,
            "The same vertex-domain clipping uncertainty enlarges the pre-near obligation.");
    }

    [TestMethod]
    public void PartialOrInvalidVertexDomainFailsClosed()
    {
        var words = Enumerable.Repeat(uint.MaxValue, 18).ToArray();
        Assert.IsFalse(GpuOpticalRasterCoverage.TryCreate(OutwardView(), Projection(), default,
            new PropPoint(-64, -64, -64), new PropPoint(64, 64, 64),
            10, 320, 180, words, out _, vertexMinimum: new PropPoint(-10, -10, -10)));
        Assert.IsTrue(words.All(word => word == 0));
        Assert.IsFalse(GpuOpticalRasterCoverage.TryCreate(OutwardView(), Projection(), default,
            new PropPoint(-64, -64, -64), new PropPoint(64, 64, 64),
            10, 320, 180, words, out _, vertexMinimum: new PropPoint(1, 1, 1),
            vertexMaximum: new PropPoint(-1, -1, -1)));
        Assert.IsTrue(words.All(word => word == 0));
    }

    [TestMethod]
    public void TerminalBranchCountsPartitionActualMaskAndRetainReplayOperands()
    {
        foreach (var scenario in new[] { "covered", "outside", "fine", "far", "tiny", "direction" })
        {
            var view = OutwardView(scenario == "outside" ? 11 : 9);
            if (scenario == "direction")
                view = Matrix4x4.CreateLookAt(new Vector3(0, 0, 9), Vector3.Zero, Vector3.UnitY);
            var projection = Projection(scenario == "far" ? .5f : 100);
            PropPoint min = new(-64, -64, -64);
            PropPoint max = new(64, 64, scenario == "fine" ? 10 : 64);
            int width = scenario == "tiny" ? 1 : 319, height = scenario == "tiny" ? 1 : 179;
            var words = new uint[18];
            Assert.IsTrue(GpuOpticalRasterCoverage.TryCreate(view, projection, default, min, max,
                10, width, height, words, out var rays, out var trace,
                vertexMinimum: min, vertexMaximum: max), scenario);
            Assert.IsTrue(trace.Available && trace.Counts.IsComplete, scenario);
            Assert.AreEqual(words.Sum(word => BitOperations.PopCount(word)), trace.Counts.Accepted, scenario);
            Assert.AreEqual(view, trace.View);
            Assert.AreEqual(projection, trace.Projection);
            Assert.AreEqual(min, trace.VertexMinimum);
            Assert.AreEqual(max, trace.VertexMaximum);
            Assert.AreEqual(rays, trace.Rays);
            Assert.IsTrue(trace.ActualEyeMinimum.Z <= rays.Eye.Z && trace.ActualEyeMaximum.Z >= rays.Eye.Z);
            switch (scenario)
            {
                case "covered": Assert.AreEqual(576, trace.Counts.AcceptedCoveredPrefix); break;
                case "outside": Assert.AreEqual(576, trace.Counts.AcceptedOutsideSupport); break;
                case "fine": Assert.AreEqual(576, trace.Counts.FinePrefixRejected); break;
                case "far": Assert.AreEqual(576, trace.Counts.FarPrefixRejected); break;
                case "direction": Assert.AreEqual(576, trace.Counts.DirectionRejected); break;
                case "tiny":
                    Assert.AreEqual(575, trace.Counts.EmptyPixelTile);
                    Assert.AreEqual(1, trace.Counts.AcceptedCoveredPrefix);
                    Assert.AreEqual(1u, words[0]);
                    break;
            }
        }
    }

    [TestMethod]
    public void FailedClassifierNeverPublishesPartialTrace()
    {
        var words = Enumerable.Repeat(uint.MaxValue, 18).ToArray();
        Assert.IsFalse(GpuOpticalRasterCoverage.TryCreate(OutwardView(0), Projection(), default,
            new(-64, -64, -64), new(64, 64, 64), 10, 320, 180, words, out var rays, out var trace));
        Assert.AreEqual(default, rays);
        Assert.AreEqual(default, trace);
        Assert.IsFalse(trace.Available);
        Assert.IsFalse(trace.Counts.IsComplete);
        Assert.IsTrue(words.All(word => word == 0));
    }

    [TestMethod]
    public void CounterValidationRejectsMissingNegativeAndOverflowingPartitions()
    {
        Assert.IsFalse(default(D3D12VolumeOpticalRasterCounts).IsComplete);
        Assert.IsFalse(new D3D12VolumeOpticalRasterCounts(-1, 577, 0, 0, 0, 0, 0, 0).IsComplete);
        Assert.IsFalse(new D3D12VolumeOpticalRasterCounts(int.MaxValue, int.MaxValue, 0, 0, 0, 0, 0, 2).IsComplete);
        Assert.IsTrue(new D3D12VolumeOpticalRasterCounts(0, 0, 0, 0, 0, 576, 0, 0).IsComplete);
    }

    [TestMethod]
    public void NoTilesObservationRequiresSuccessfulConsistentPairAndPreservesBothEnvelopes()
    {
        var words = new uint[18];
        Assert.IsTrue(GpuOpticalRasterCoverage.TryCreate(OutwardView(), Projection(.5f), default,
            new(-64, -64, -64), new(64, 64, 64), 10, 320, 180, words, out _, out var first));
        Assert.IsTrue(GpuOpticalRasterCoverage.TryCreate(OutwardView(), Projection(.5f), default,
            new(-64, -64, -64), new(64, 64, 64), 12, 320, 180, words, out _, out var final));
        var observation = D3D12VolumeOpticalRasterObservation.Create(first, final, true, 12);
        Assert.IsTrue(observation.Available && observation.IsValidNoTiles);
        Assert.AreEqual(first.Counts, observation.FirstCounts);
        Assert.AreEqual(final.Counts, observation.FinalCounts);
        Assert.AreEqual(10d, observation.TerrainOuterRadius);
        Assert.AreEqual(12d, observation.PropOuterRadius);
        Assert.AreEqual(12d, observation.FinalOuterRadius);
        Assert.AreEqual(first.VertexMinimum, observation.FirstVertexMinimum);
        Assert.AreEqual(final.VertexMinimum, observation.VertexMinimum);
        Assert.AreEqual(first.Rays.NearClearanceRadiusMeters, observation.FirstNearClearanceRadiusMeters);
        Assert.AreEqual(final.Rays.ClipUniform, observation.ClipUniform);
        Assert.IsFalse(D3D12VolumeOpticalRasterObservation.Create(default, final, true, 12).Available);
        Assert.IsFalse(D3D12VolumeOpticalRasterObservation.Create(first, final, false, 0).Available);
        Assert.IsFalse(D3D12VolumeOpticalRasterObservation.Create(first, final, true, double.NaN).Available);
        var inconsistent = final with { Width = 1 };
        Assert.IsFalse(D3D12VolumeOpticalRasterObservation.Create(first, inconsistent, true, 12).Available);
        var accepted = final with { Counts = new(0, 0, 0, 0, 0, 575, 0, 1) };
        // Admitted diagnostics are now available too, but may never be labelled NoTiles.
        Assert.IsFalse(D3D12VolumeOpticalRasterObservation.Create(first, accepted, true, 12).IsValidNoTiles);
    }

    [TestMethod]
    public void CompletedEmptyPropEnvelopeRemainsAnAvailableNoTilesObservation()
    {
        var words = new uint[18];
        Assert.IsTrue(GpuOpticalRasterCoverage.TryCreate(OutwardView(), Projection(.5f), default,
            new(-64, -64, -64), new(64, 64, 64), 10, 320, 180, words, out _, out var trace));
        var observation = D3D12VolumeOpticalRasterObservation.Create(trace, trace, true, 0);
        Assert.IsTrue(observation.Available && observation.IsValidNoTiles);
        Assert.IsTrue(observation.HasPropEnvelope);
        Assert.AreEqual(0d, observation.PropOuterRadius);
        Assert.AreEqual(10d, observation.FinalOuterRadius);
    }

    [TestMethod]
    public void MalformedTraceNumericsAndShapesNeverBecomeAvailableObservations()
    {
        var words = new uint[18];
        Assert.IsTrue(GpuOpticalRasterCoverage.TryCreate(OutwardView(), Projection(.5f), default,
            new(-64, -64, -64), new(64, 64, 64), 10, 320, 180, words, out _, out var trace));
        var invalidMatrix = trace.Rays.ClipUniform;
        invalidMatrix.M11 = float.NaN;
        var invalidView = trace.View;
        invalidView.M14 = 1;
        var invalidProjection = trace.Projection;
        invalidProjection.M22 = float.PositiveInfinity;
        foreach (var malformed in new[]
        {
            trace with { NearMinimum = double.NaN },
            trace with { FarMaximum = double.PositiveInfinity },
            trace with { Width = 0 }, trace with { Height = 16385 },
            trace with { NormalizationRadius = float.Epsilon },
            trace with { OuterOpaqueRadius = 32769 },
            trace with { SceneOrigin = new(double.NaN, 0, 0) },
            trace with { FineMinimum = trace.FineMaximum },
            trace with { VertexMinimum = new(11, 0, 0), VertexMaximum = new(10, 0, 0) },
            trace with { ActualEyeMinimum = new(0, 0, 10), ActualEyeMaximum = new(0, 0, 9) },
            trace with { SupportMinimum = trace.SupportMaximum + 1 },
            trace with { EyeSupportMaximum = double.NegativeInfinity },
            trace with { NearMaximum = trace.FarMaximum + 1 },
            trace with { SupportNormalX = long.MinValue },
            trace with { SupportLength = 0 },
            trace with { NearClipError = -1 },
            trace with { FarClipError = double.NaN },
            trace with { View = invalidView }, trace with { Projection = invalidProjection },
            trace with { Rays = trace.Rays with { ClipUniform = invalidMatrix } },
            trace with { Rays = trace.Rays with { Eye = new(float.NaN, 0, 0) } },
            trace with { Rays = trace.Rays with { Forward = new(0, 0, 65) } },
            trace with { Rays = trace.Rays with { ScreenScale = new(float.PositiveInfinity, -1) } },
            trace with { Rays = trace.Rays with { ScreenBias = Vector2.Zero } },
            trace with { Rays = trace.Rays with { EyeRadiusUpperBound = double.PositiveInfinity } },
            trace with { Rays = trace.Rays with { NearClearanceRadiusMeters = double.NaN } },
        })
        {
            Assert.IsFalse(malformed.IsValid);
            Assert.IsFalse(D3D12VolumeOpticalRasterObservation.Create(malformed, trace, false, 0).Available);
            Assert.IsFalse(D3D12VolumeOpticalRasterObservation.Create(trace, malformed, false, 0).Available);
            Assert.IsFalse(D3D12VolumeOpticalRasterObservation.Create(malformed, malformed, false, 0).IsValidNoTiles);
        }
        foreach (var different in new[]
        {
            trace with { Width = 1 }, trace with { Height = 1 },
            trace with { NormalizationRadius = 2 },
            trace with { SceneOrigin = new(1, 0, 0) },
            trace with { FineMinimum = new(-63, -64, -64) },
            trace with { View = OutwardView(8) }, trace with { Projection = Projection(.6f) },
        })
        {
            Assert.IsTrue(different.IsValid);
            Assert.IsFalse(D3D12VolumeOpticalRasterObservation.Create(trace, different, false, 0).Available);
        }
    }

}
