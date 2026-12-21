using System.Numerics;

namespace Groundwork.Rendering.D3D12;

/// <summary>
/// Draw-derived, unnormalised rays in canonical metres. The shader must compute screen from
/// integer pixel centres with ScreenScale/ScreenBias, then q = Forward + screen.x * Right +
/// screen.y * Up. Right/Up already contain the actual projection scales.
/// </summary>
internal readonly record struct OpticalRasterRays(
    Vector3 Eye, Vector3 Forward, Vector3 Right, Vector3 Up,
    Vector2 ScreenScale, Vector2 ScreenBias)
{
    // CPU-only outward bound including the exact inverse eye and rounded shader eye.
    internal double EyeRadiusUpperBound { get; init; }
    internal double NearClearanceRadiusMeters { get; init; }
    internal Matrix4x4 ClipUniform { get; init; }
    // Same outward source-vertex far-clip ledger used by the sky classifier.
    internal double FarClipError { get; init; }
}

/// <summary>
/// Bounded geometric classifier for the existing single-sample, non-jittered canonical raster.
/// This helper authenticates NO source, publication, actor, residency, empty disposition or
/// pre-near clearance. The caller must validate those against the actual frame before using
/// these bits; negative density vertices alone are not a mesh/actor envelope.
/// </summary>
/// <remarks>
/// A bit proves coverage of the entire eye-to-enclosing-source-exit prefix, independently
/// of depth. It does NOT prove that a nearby continuous ray is empty because a depth sample
/// is NoHit. In particular it cannot qualify MSAA, VRS, a filtered depth lookup, silhouette
/// tolerances or a different sky camera. The supported consumer uses the same canonical
/// raster sample and returns untouched legacy colour for every opaque/uncertified pixel.
/// </remarks>
internal static partial class GpuOpticalRasterCoverage
{
    internal const int Columns = 32;
    internal const int Rows = 18;
    internal const int WordCount = Columns * Rows / 32;

    // Explicit finite profile, not a roundoff allowance.
    private const double CoordinateLimit = 32768;

    internal static bool TryCreate(Matrix4x4 view, Matrix4x4 projection,
        PropPoint sceneOrigin, PropPoint fineMin, PropPoint fineMax, double outerOpaqueRadius,
        int width, int height, Span<uint> words, out OpticalRasterRays rays, float normalizationRadius = 1,
        PropPoint? vertexMinimum = null, PropPoint? vertexMaximum = null)
        => TryCreate(view, projection, sceneOrigin, fineMin, fineMax, outerOpaqueRadius,
            width, height, words, out rays, out _, normalizationRadius, vertexMinimum, vertexMaximum);

    internal static bool TryCreate(Matrix4x4 view, Matrix4x4 projection,
        PropPoint sceneOrigin, PropPoint fineMin, PropPoint fineMax, double outerOpaqueRadius,
        int width, int height, Span<uint> words, out OpticalRasterRays rays,
        out D3D12VolumeOpticalRasterTrace trace, float normalizationRadius = 1,
        PropPoint? vertexMinimum = null, PropPoint? vertexMaximum = null)
        => TryCreateCore(view, projection, sceneOrigin, fineMin, fineMax, outerOpaqueRadius,
            width, height, words, out rays, out trace, out _, false,
            normalizationRadius, vertexMinimum, vertexMaximum);

    internal static bool TryCreate(Matrix4x4 view, Matrix4x4 projection,
        PropPoint sceneOrigin, PropPoint fineMin, PropPoint fineMax, double outerOpaqueRadius,
        int width, int height, Span<uint> words, out OpticalRasterRays rays,
        out D3D12VolumeOpticalRasterTrace trace, out OpticalRasterPrefixPlanes prefixPlanes,
        float normalizationRadius = 1, PropPoint? vertexMinimum = null, PropPoint? vertexMaximum = null)
        => TryCreateCore(view, projection, sceneOrigin, fineMin, fineMax, outerOpaqueRadius,
            width, height, words, out rays, out trace, out prefixPlanes, true,
            normalizationRadius, vertexMinimum, vertexMaximum);

    private static bool TryCreateCore(Matrix4x4 view, Matrix4x4 projection,
        PropPoint sceneOrigin, PropPoint fineMin, PropPoint fineMax, double outerOpaqueRadius,
        int width, int height, Span<uint> words, out OpticalRasterRays rays,
        out D3D12VolumeOpticalRasterTrace trace, out OpticalRasterPrefixPlanes prefixPlanes,
        bool computePrefixPlanes, float normalizationRadius,
        PropPoint? vertexMinimum, PropPoint? vertexMaximum)
    {
        prefixPlanes = default;
        words.Clear();
        rays = default;
        trace = default;
        if (words.Length < WordCount || width < 1 || height < 1 || width > 16384 || height > 16384 ||
            !Point(sceneOrigin) || !Point(fineMin) || !Point(fineMax) ||
            !(normalizationRadius > 0 && normalizationRadius <= CoordinateLimit) ||
            !float.IsFinite(1f / normalizationRadius) ||
            !(fineMin.X < fineMax.X && fineMin.Y < fineMax.Y && fineMin.Z < fineMax.Z) ||
            !(outerOpaqueRadius > 0 && outerOpaqueRadius <= CoordinateLimit) ||
            !Affine(view) || !Perspective(projection))
            return false;

        if (vertexMinimum.HasValue != vertexMaximum.HasValue) return false;
        var vertexMin = vertexMinimum ?? new PropPoint(-outerOpaqueRadius, -outerOpaqueRadius, -outerOpaqueRadius);
        var vertexMax = vertexMaximum ?? new PropPoint(outerOpaqueRadius, outerOpaqueRadius, outerOpaqueRadius);
        if (!Point(vertexMin) || !Point(vertexMax) || vertexMin.X > vertexMax.X ||
            vertexMin.Y > vertexMax.Y || vertexMin.Z > vertexMax.Z) return false;
        // Invert the actual FLOAT combined uniform, matching the World=Identity
        // opaque draw expression. Inverting View and Projection separately would
        // lose the rounding of their product. A maps world to (clipX,clipY,clipW).
        var combined = Matrix4x4.Identity * view * projection;
        if (!AllFinite(combined)) return false;
        I a = (I)combined.M11, b = (I)combined.M12, c = (I)combined.M14;
        I d = (I)combined.M21, e = (I)combined.M22, f = (I)combined.M24;
        I g = (I)combined.M31, h = (I)combined.M32, j = (I)combined.M34;
        var aa = e * j - f * h;
        var ab = c * h - b * j;
        var ac = b * f - c * e;
        var ba = f * g - d * j;
        var bb = a * j - c * g;
        var bc = c * d - a * f;
        var ca = d * h - e * g;
        var cb = b * g - a * h;
        var cc = a * e - b * d;
        var determinant = a * aa + b * ba + c * ca;
        if (!determinant.Finite || determinant.ContainsZero) return false;
        var x = new V(aa / determinant, ab / determinant, ac / determinant);
        var y = new V(ba / determinant, bb / determinant, bc / determinant);
        var z = new V(ca / determinant, cb / determinant, cc / determinant);
        var origin = new V(sceneOrigin);
        // Caller-supplied bounds must enclose ALL actual terrain/actor VS vertices.
        // They are operands for rounding analysis, never source/residency authority.
        var vertexLocal = new V(new I(vertexMin.X, vertexMax.X), new I(vertexMin.Y, vertexMax.Y),
            new I(vertexMin.Z, vertexMax.Z)) - origin;
        var nearClipError = ClipError(vertexLocal, combined, includeW: false);
        var farClipError = ClipError(vertexLocal, combined, includeW: true);
        if (!double.IsFinite(nearClipError) || !double.IsFinite(farClipError)) return false;
        var eye = origin - (x * (I)combined.M41 + y * (I)combined.M42 + z * (I)combined.M44);
        var forward = z;
        var right = x;
        var up = y;
        if (!eye.Bounded(CoordinateLimit) || !forward.Bounded(64) ||
            !right.Bounded(64) || !up.Bounded(64))
            return false;

        var result = new OpticalRasterRays(eye.Midpoint, forward.Midpoint, right.Midpoint, up.Midpoint,
            new Vector2(2f / width, -2f / height), new Vector2(-1, 1))
            { ClipUniform = combined, FarClipError = farClipError };
        // Include canonical inverse-matrix rays AND the concrete shader's rounded constants.
        // The shader stores canonical F32 metres, multiplies by its rounded F32
        // reciprocal radius, and integrates in normalised coordinates. Enclose
        // that concrete conversion, mapped back to exact-radius metres, as well
        // as the ideal inverse-combined-uniform and unconverted canonical eyes.
        var normalizedShaderEye = V.FloatMultiply(new V(result.Eye), (I)(1f / normalizationRadius));
        var effectiveShaderEye = normalizedShaderEye * (I)normalizationRadius;
        var actualEye = eye.Hull(new V(result.Eye)).Hull(effectiveShaderEye);
        if (!actualEye.Bounded(CoordinateLimit)) return false;
        var eyeSquared = actualEye.X * actualEye.X + actualEye.Y * actualEye.Y + actualEye.Z * actualEye.Z;
        if (!eyeSquared.Finite || eyeSquared.Hi < 0) return false;
        result = result with { EyeRadiusUpperBound = Math.BitIncrement(Math.Sqrt(eyeSquared.Hi)) };
        var far = (I)projection.M43 / ((I)1 + (I)projection.M33);
        var near = (I)projection.M43 / (I)projection.M33;
        if (!far.Finite || !near.Finite || !(near.Lo > 0 && far.Lo > near.Hi)) return false;

        // Bound the actual combined uniform's near plane, not the requested
        // NearPlane scalar: translation/product rounding can move that plane.
        I fullScreen = new(-1, 1);
        var shaderForward = new V(result.Forward);
        var shaderRight = new V(result.Right);
        var shaderUp = new V(result.Up);
        var shaderFrustum = V.FloatAdd(V.FloatAdd(shaderForward,
            V.FloatMultiply(shaderRight, fullScreen)), V.FloatMultiply(shaderUp, fullScreen));
        var wholeFrustum = (forward + right * fullScreen + up * fullScreen).Hull(shaderFrustum);
        var depthAxis = new Vector3(combined.M13, combined.M23, combined.M33);
        // Preserve the affine correlations of the ideal rays. Dotting the q AABB
        // directly would spuriously deny ordinary oblique cameras.
        var idealDepthDirection = Dot(forward, depthAxis) + fullScreen * Dot(right, depthAxis) +
            fullScreen * Dot(up, depthAxis);
        var shaderDepthDirection = Dot(shaderForward, depthAxis) + fullScreen * Dot(shaderRight, depthAxis) +
            fullScreen * Dot(shaderUp, depthAxis);
        // Four precise component mul/add operations, including input/output FTZ.
        // Two adjacent FLOAT spacings per operation dominate the Direct3D 1ULP
        // fused-expansion allowance as well as ordinary 0.5ULP operations.
        var error = new V((I)ComponentRoundoff(result.Forward.X, result.Right.X, result.Up.X),
            (I)ComponentRoundoff(result.Forward.Y, result.Right.Y, result.Up.Y),
            (I)ComponentRoundoff(result.Forward.Z, result.Right.Z, result.Up.Z));
        var depthError = Dot(error, Vector3.Abs(depthAxis));
        shaderDepthDirection += new I(-depthError.Hi, depthError.Hi);
        var nearDirection = idealDepthDirection.Hull(shaderDepthDirection);
        var eyeDepth = Dot(actualEye - origin, depthAxis) + (I)combined.M43;
        if (!nearDirection.Finite || !(nearDirection.Lo > 0) || !eyeDepth.Finite) return false;
        var nearNumerator = (I)nearClipError - (I)eyeDepth.Lo;
        var nearTime = (I)Math.Max(0, nearNumerator.Hi) / (I)nearDirection.Lo;
        if (!nearTime.Finite) return false;
        var clearance = actualEye + wholeFrustum * new I(0, nearTime.Hi) - new V(result.Eye);
        var clearanceSquared = clearance.X * clearance.X + clearance.Y * clearance.Y + clearance.Z * clearance.Z;
        if (!clearanceSquared.Finite || clearanceSquared.Hi < 0) return false;
        result = result with { NearClearanceRadiusMeters = Math.BitIncrement(Math.Sqrt(clearanceSquared.Hi)) };
        // Integer support normal avoids a square-root rounding assumption. CeilSqrt
        // produces an OUTWARD sphere support plane; n need not be exactly radial.
        long nx = (long)Math.Round(eye.X.Middle * 256);
        long ny = (long)Math.Round(eye.Y.Middle * 256);
        long nz = (long)Math.Round(eye.Z.Middle * 256);
        if (nx == 0 && ny == 0 && nz == 0) return false;
        var supportLength = CeilingSqrt(nx * nx + ny * ny + nz * nz);
        var support = (I)outerOpaqueRadius * (I)supportLength;
        var eyeSupport = Dot(actualEye, nx, ny, nz);

        int emptyPixelTile = 0, directionRejected = 0, remainingNonfinite = 0, boundRejected = 0,
            finePrefixRejected = 0, farPrefixRejected = 0, acceptedOutsideSupport = 0, acceptedCoveredPrefix = 0,
            acceptedGlobalSphereMiss = 0;
        for (var ty = 0; ty < Rows; ty++)
        for (var tx = 0; tx < Columns; tx++)
        {
            // Exact inverse of tile=floor(pixel*count/extent), including non-divisible
            // extents. Tiles with no pixels deliberately remain false.
            int firstX = (tx * width + Columns - 1) / Columns;
            int lastX = ((tx + 1) * width + Columns - 1) / Columns - 1;
            int firstY = (ty * height + Rows - 1) / Rows;
            int lastY = ((ty + 1) * height + Rows - 1) / Rows - 1;
            if (firstX > lastX || firstY > lastY) { emptyPixelTile++; continue; }
            var px = new I(firstX + .5, lastX + .5);
            var py = new I(firstY + .5, lastY + .5);
            var sx = px * ((I)2 / (I)width) - (I)1;
            var sy = (I)1 - py * ((I)2 / (I)height);
            var ideal = forward + right * sx + up * sy;
            // Each FloatOut enclosure contains both exact and rounded operation results:
            // this also encloses contraction of adjacent multiply/add instructions.
            var fsx = I.FloatAdd(I.FloatMultiply(px, (I)result.ScreenScale.X), (I)result.ScreenBias.X);
            var fsy = I.FloatAdd(I.FloatMultiply(py, (I)result.ScreenScale.Y), (I)result.ScreenBias.Y);
            var shader = V.FloatAdd(V.FloatAdd(new V(result.Forward),
                V.FloatMultiply(new V(result.Right), fsx)), V.FloatMultiply(new V(result.Up), fsy));
            var q = ideal.Hull(shader);
            var direction = Dot(q, nx, ny, nz);
            if (!direction.Finite || !(direction.Lo > 0))
            {
                if (TryProveGlobalSphereMiss(actualEye, q, outerOpaqueRadius, normalizationRadius))
                {
                    acceptedGlobalSphereMiss++;
                    Set(words, tx, ty);
                }
                else directionRejected++;
                continue;
            }
            var remaining = support - eyeSupport;
            if (!remaining.Finite) { remainingNonfinite++; continue; }
            if (remaining.Hi <= 0)
            {
                // Already outside a supporting half-space, all rays moving away.
                // The authenticated global envelope alone excludes future opaque work.
                acceptedOutsideSupport++;
                Set(words, tx, ty);
                continue;
            }
            var bound = remaining / new I(direction.Lo, direction.Lo);
            if (!bound.Finite || !(bound.Hi > 0)) { boundRejected++; continue; }
            var prefix = actualEye + q * new I(0, bound.Hi);
            if (!prefix.StrictlyInside(fineMin, fineMax)) { finePrefixRejected++; continue; }

            // Evaluate the actual uniform's homogeneous far plane W-Z over the
            // FULL prefix. Near clipping remains a separate clearance obligation.
            var local = prefix - origin;
            var farPlane = local.X * ((I)combined.M14 - (I)combined.M13) +
                local.Y * ((I)combined.M24 - (I)combined.M23) +
                local.Z * ((I)combined.M34 - (I)combined.M33) +
                ((I)combined.M44 - (I)combined.M43);
            if (!farPlane.Finite || !(farPlane.Lo > farClipError)) { farPrefixRejected++; continue; }
            acceptedCoveredPrefix++;
            Set(words, tx, ty);
        }
        if (computePrefixPlanes)
            TryCreatePrefixPlanes(actualEye, forward, right, up, fineMin, fineMax, origin,
                combined, farClipError, outerOpaqueRadius, normalizationRadius, nx, ny, nz,
                supportLength, width, height, result, out prefixPlanes);
        rays = result;
        trace = new(true, new(emptyPixelTile, directionRejected, remainingNonfinite, boundRejected,
            finePrefixRejected, farPrefixRejected, acceptedOutsideSupport, acceptedCoveredPrefix)
                { AcceptedGlobalSphereMiss = acceptedGlobalSphereMiss },
            view, projection, sceneOrigin, fineMin, fineMax, vertexMin, vertexMax,
            outerOpaqueRadius, width, height, normalizationRadius, result,
            new(actualEye.X.Lo, actualEye.Y.Lo, actualEye.Z.Lo),
            new(actualEye.X.Hi, actualEye.Y.Hi, actualEye.Z.Hi),
            nx, ny, nz, supportLength, support.Lo, support.Hi, eyeSupport.Lo, eyeSupport.Hi,
            near.Lo, near.Hi, far.Lo, far.Hi, nearClipError, farClipError);
        return true;
    }

    private static bool TryProveGlobalSphereMiss(V eye, V q, double radius, float normalizationRadius)
    {
        // Protect actual F32 transport samples, not only the mathematical ray.
        // Requires the shader position graph to retain E + q*t (one multiply
        // and add, optionally contracted); recursive position stepping is not
        // covered. q itself is already enclosed by the tile's rounded-ray hull.
        // If a rounded sample is inside R, its exact counterpart differs per
        // component by e <= g*(R/r + 2*|E/r| + e) + f, g=8u.
        // Solve this self-consistent inequality outward and enlarge R by the
        // L1 error (which bounds Euclidean displacement). The FTZ term covers
        // subnormal t operands multiplied by the entire bounded q interval.
        I r = (I)normalizationRadius, g = (I)Math.ScaleB(8, -24);
        I Error(I e, I direction) =>
            (g * ((I)radius / r + (I)2 * MaximumMagnitude(e) / r) +
             (I)Math.ScaleB(16, -126) * ((I)1 + MaximumMagnitude(direction))) / ((I)1 - g);
        var inflation = (Error(eye.X, q.X) + Error(eye.Y, q.Y) + Error(eye.Z, q.Z)) * r;
        var expanded = (I)radius + inflation;
        var c = eye.X * eye.X + eye.Y * eye.Y + eye.Z * eye.Z - expanded * expanded;
        var a = q.X * q.X + q.Y * q.Y + q.Z * q.Z;
        var b = eye.X * q.X + eye.Y * q.Y + eye.Z * q.Z;
        if (!inflation.Finite || inflation.Lo < 0 || !expanded.Finite || !c.Finite || c.Lo <= 0 ||
            !a.Finite || a.Lo <= 0 || !b.Finite) return false;
        if (b.Lo >= 0) return true;
        var discriminant = b * b - a * c;
        return discriminant.Finite && discriminant.Hi < 0;
    }

    /// <summary>
    /// Bounds the intersection of an authenticated unnormalised raster ray with an exact
    /// stored D32 value under the actual combined uniform. This does not bound the original
    /// unsnapped triangle or authenticate opaque, source, frame or prefix coverage.
    /// </summary>
    internal static bool TryCreateForegroundDepthBounds(in OpticalRasterRays rays,
        PropPoint origin, in Matrix4x4 projection, float radius, PropPoint fineMin,
        PropPoint fineMax, int width, int height, out VolumeForegroundDepthConstants result)
    {
        result = default;
        if (width < 1 || height < 1 || width > 16384 || height > 16384 ||
            !Point(origin) || !Point(fineMin) || !Point(fineMax) ||
            !(radius > 0 && radius <= CoordinateLimit) || !float.IsFinite(1f / radius) ||
            !Perspective(projection) || !AllFinite(rays.ClipUniform) ||
            !double.IsFinite(rays.FarClipError) || rays.FarClipError < 0 ||
            rays.ScreenScale != new Vector2(2f / width, -2f / height) ||
            rays.ScreenBias != new Vector2(-1, 1)) return false;

        // Same cofactor operation graph as TryCreate; no repeated tile classification.
        var m = rays.ClipUniform;
        I a = (I)m.M11, b = (I)m.M12, c = (I)m.M14;
        I d = (I)m.M21, e = (I)m.M22, f = (I)m.M24;
        I g = (I)m.M31, h = (I)m.M32, j = (I)m.M34;
        var aa = e * j - f * h;
        var ab = c * h - b * j;
        var ac = b * f - c * e;
        var ba = f * g - d * j;
        var bb = a * j - c * g;
        var bc = c * d - a * f;
        var ca = d * h - e * g;
        var cb = b * g - a * h;
        var cc = a * e - b * d;
        var determinant = a * aa + b * ba + c * ca;
        if (!determinant.Finite || determinant.ContainsZero) return false;
        var right = new V(aa / determinant, ab / determinant, ac / determinant);
        var up = new V(ba / determinant, bb / determinant, bc / determinant);
        var forward = new V(ca / determinant, cb / determinant, cc / determinant);
        var canonicalOrigin = new V(origin);
        var eye = canonicalOrigin - (right * (I)m.M41 + up * (I)m.M42 + forward * (I)m.M44);
        var shaderEye = new V(rays.Eye);
        var shaderForward = new V(rays.Forward);
        var shaderRight = new V(rays.Right);
        var shaderUp = new V(rays.Up);
        if (!eye.Bounded(CoordinateLimit) || !shaderEye.Bounded(CoordinateLimit) ||
            !right.Bounded(64) || !up.Bounded(64) || !forward.Bounded(64) ||
            !shaderForward.Bounded(64) || !shaderRight.Bounded(64) || !shaderUp.Bounded(64)) return false;
        var actualEye = eye.Hull(shaderEye).Hull(
            V.FloatMultiply(shaderEye, (I)(1f / radius)) * (I)radius);
        if (!actualEye.Bounded(CoordinateLimit)) return false;

        // Integer centres and the actual F32 screen constants. Verify the [-1,1]
        // precondition of ComponentRoundoff rather than assuming it at large extents.
        var px = new I(.5, width - .5);
        var py = new I(.5, height - .5);
        var sx = px * ((I)2 / (I)width) - (I)1;
        var sy = (I)1 - py * ((I)2 / (I)height);
        var fsx = I.FloatAdd(I.FloatMultiply(px, (I)rays.ScreenScale.X), (I)rays.ScreenBias.X);
        var fsy = I.FloatAdd(I.FloatMultiply(py, (I)rays.ScreenScale.Y), (I)rays.ScreenBias.Y);
        if (!sx.Bounded(1) || !sy.Bounded(1) || !fsx.Bounded(1) || !fsy.Bounded(1)) return false;
        var error = new V((I)ComponentRoundoff(rays.Forward.X, rays.Right.X, rays.Up.X),
            (I)ComponentRoundoff(rays.Forward.Y, rays.Right.Y, rays.Up.Y),
            (I)ComponentRoundoff(rays.Forward.Z, rays.Right.Z, rays.Up.Z));

        // Form residual columns before dotting: Ze and We must not be independently
        // widened and then subtracted for every d. With the checked M34=-1,
        // the asymptotic ClipZ/ClipW ratio is -M33, not M33.
        float asymptoticDepth = -projection.M33;
        I k = (I)asymptoticDepth;
        var wAxis = new V((I)m.M14, (I)m.M24, (I)m.M34);
        var residualAxis = new V((I)m.M13, (I)m.M23, (I)m.M33) - wAxis * k;
        var residualTranslation = (I)m.M43 - k * (I)m.M44;
        var localEye = actualEye - canonicalOrigin;
        var re = Dot(localEye, residualAxis) + residualTranslation;
        var we = Dot(localEye, wAxis) + (I)m.M44;
        var rq = AffineDirection(residualAxis);
        var wq = AffineDirection(wAxis);
        if (!re.Finite || !we.Finite || !rq.Finite || !wq.Finite || !(wq.Lo > 0)) return false;

        var minimum = new V(fineMin) / (I)radius;
        var maximum = new V(fineMax) / (I)radius;
        var lo = new Vector3(InwardLow(minimum.X), InwardLow(minimum.Y), InwardLow(minimum.Z));
        var hi = new Vector3(InwardHigh(maximum.X), InwardHigh(maximum.Y), InwardHigh(maximum.Z));
        if (!float.IsFinite(lo.X) || !float.IsFinite(lo.Y) || !float.IsFinite(lo.Z) ||
            !float.IsFinite(hi.X) || !float.IsFinite(hi.Y) || !float.IsFinite(hi.Z) ||
            !(lo.X < hi.X && lo.Y < hi.Y && lo.Z < hi.Z)) return false;
        var packedOrigin = new Vector4(PackDown(re.Lo), PackUp(re.Hi), PackDown(we.Lo), PackUp(we.Hi));
        var packedDirection = new Vector4(PackDown(rq.Lo), PackUp(rq.Hi), PackDown(wq.Lo), PackUp(wq.Hi));
        if (!Finite(packedOrigin) || !Finite(packedDirection)) return false;
        float farError = PackUp(rays.FarClipError);
        if (!float.IsFinite(farError) || farError < 0) return false;
        // The shader finally rounds eye + q*t in normalized planet coordinates.
        // Fine-prefix admission bounds its exact position and its eye, hence the
        // product magnitude. Include both arithmetic rounding and operand/result
        // FTZ, including a subnormal t multiplied by a bounded ray component.
        var normalizedEye = actualEye / (I)radius;
        var qMagnitude = new V(
            MaximumMagnitude(shaderForward.X) + MaximumMagnitude(shaderRight.X) + MaximumMagnitude(shaderUp.X) + error.X,
            MaximumMagnitude(shaderForward.Y) + MaximumMagnitude(shaderRight.Y) + MaximumMagnitude(shaderUp.Y) + error.Y,
            MaximumMagnitude(shaderForward.Z) + MaximumMagnitude(shaderRight.Z) + MaximumMagnitude(shaderUp.Z) + error.Z);
        var positionError = new V(PositionError(minimum.X, maximum.X, normalizedEye.X, qMagnitude.X),
            PositionError(minimum.Y, maximum.Y, normalizedEye.Y, qMagnitude.Y),
            PositionError(minimum.Z, maximum.Z, normalizedEye.Z, qMagnitude.Z)) * (I)radius;
        var residualError = Dot(positionError, new V(MaximumMagnitude(residualAxis.X),
            MaximumMagnitude(residualAxis.Y), MaximumMagnitude(residualAxis.Z)));
        var wError = Dot(positionError, new V(MaximumMagnitude(wAxis.X),
            MaximumMagnitude(wAxis.Y), MaximumMagnitude(wAxis.Z)));
        float packedResidualError = PackUp(residualError.Hi), packedWError = PackUp(wError.Hi);
        if (!residualError.Finite || !wError.Finite || !float.IsFinite(packedResidualError) ||
            !float.IsFinite(packedWError) || packedResidualError < 0 || packedWError < 0) return false;
        result = new(packedOrigin, packedDirection, new(asymptoticDepth, radius, 1, packedResidualError),
            new(lo, packedWError), new(hi, farError));
        return true;

        static I PositionError(I lower, I upper, I eye, I ray)
        {
            I fine = (I)Math.Max(MaximumMagnitude(lower).Hi, MaximumMagnitude(upper).Hi);
            return (I)Math.ScaleB(8, -24) * (fine + (I)2 * MaximumMagnitude(eye)) +
                (I)Math.ScaleB(16, -126) * ((I)1 + ray);
        }

        I AffineDirection(V axis)
        {
            // Preserve a single screen coordinate in every component of each dot.
            // A dot of the full vector-AABB spuriously denies oblique views.
            var ideal = Dot(forward, axis) + sx * Dot(right, axis) + sy * Dot(up, axis);
            var concrete = Dot(shaderForward, axis) + fsx * Dot(shaderRight, axis) + fsy * Dot(shaderUp, axis);
            var absoluteAxis = new V(MaximumMagnitude(axis.X), MaximumMagnitude(axis.Y), MaximumMagnitude(axis.Z));
            var roundoff = Dot(error, absoluteAxis);
            return ideal.Hull(concrete + new I(-roundoff.Hi, roundoff.Hi));
        }
    }

    private static I Dot(V value, V coefficients) =>
        value.X * coefficients.X + value.Y * coefficients.Y + value.Z * coefficients.Z;

    private const float SmallestNormal = 1.17549435082228750796873653722224568e-38f;
    private static float PackDown(double value)
    {
        float result = (float)value;
        if (result > value) result = MathF.BitDecrement(result);
        // F32 endpoints themselves must survive native input FTZ outwardly.
        return result < 0 && result > -SmallestNormal ? -SmallestNormal :
            result > 0 && result < SmallestNormal ? 0 : result;
    }
    private static float PackUp(double value)
    {
        float result = (float)value;
        if (result < value) result = MathF.BitIncrement(result);
        return result > 0 && result < SmallestNormal ? SmallestNormal :
            result < 0 && result > -SmallestNormal ? 0 : result;
    }
    private static float InwardLow(I value) => value.Finite ? PackUp(value.Hi) : float.NaN;
    private static float InwardHigh(I value) => value.Finite ? PackDown(value.Lo) : float.NaN;
    private static bool Finite(Vector4 v) =>
        float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z) && float.IsFinite(v.W);

    private static void Set(Span<uint> words, int x, int y)
    {
        int bit = y * Columns + x;
        words[bit >> 5] |= 1u << (bit & 31);
    }

    private static I Dot(V value, long x, long y, long z) =>
        value.X * (I)x + value.Y * (I)y + value.Z * (I)z;

    private static I Dot(V value, Vector3 coefficients) => value.X * (I)coefficients.X +
        value.Y * (I)coefficients.Y + value.Z * (I)coefficients.Z;

    private static double ClipError(V localVertices, Matrix4x4 combined, bool includeW)
    {
        // Two four-term dots, including the worst permitted fused expansion.
        // u=2^-24. 256u deliberately exceeds their normal arithmetic error.
        I x = (I)Math.Abs((double)combined.M13), y = (I)Math.Abs((double)combined.M23);
        I z = (I)Math.Abs((double)combined.M33), t = (I)Math.Abs((double)combined.M43);
        if (includeW)
        {
            x += (I)Math.Abs((double)combined.M14);
            y += (I)Math.Abs((double)combined.M24);
            z += (I)Math.Abs((double)combined.M34);
            t += (I)Math.Abs((double)combined.M44);
        }
        I ax = MaximumMagnitude(localVertices.X), ay = MaximumMagnitude(localVertices.Y);
        I az = MaximumMagnitude(localVertices.Z);
        var sumAbs = ax * x + ay * y + az * z + t;
        var normalError = sumAbs * (I)(256.0 / 16777216);
        // FTZ is absolute, not relative: a subnormal input coefficient can be
        // flushed before multiplication by a normal vertex operand.
        var ftzError = (I)Math.ScaleB(32, -126) * ((I)1 + ax + ay + az + x + y + z + t);
        var error = normalError + ftzError;
        return error.Finite ? error.Hi : double.PositiveInfinity;
    }

    private static I MaximumMagnitude(I value) => (I)Math.Max(Math.Abs(value.Lo), Math.Abs(value.Hi));
    private static double ComponentRoundoff(float forward, float right, float up)
    {
        double maximum = Math.BitIncrement(Math.Abs((double)forward) + Math.Abs((double)right) + Math.Abs((double)up));
        float represented = (float)maximum;
        if (represented < maximum) represented = MathF.BitIncrement(represented);
        double spacing = (double)MathF.BitIncrement(represented) - represented;
        const double smallestNormal = 1.17549435082228750796873653722224568e-38;
        return Math.BitIncrement(8 * spacing + 16 * smallestNormal * Math.Max(1, maximum));
    }
    private static long CeilingSqrt(long value)
    {
        // Integer binary search, bounded by the validated coordinate profile.
        long low = 0, high = 1L << 25;
        while (low + 1 < high)
        {
            long middle = (low + high) / 2;
            if (middle * middle >= value) high = middle;
            else low = middle;
        }
        return high;
    }

    private static bool Point(PropPoint value) =>
        double.IsFinite(value.X) && double.IsFinite(value.Y) && double.IsFinite(value.Z) &&
        Math.Abs(value.X) <= CoordinateLimit && Math.Abs(value.Y) <= CoordinateLimit &&
        Math.Abs(value.Z) <= CoordinateLimit;

    private static bool Affine(Matrix4x4 m) =>
        AllFinite(m) && m.M14 == 0 && m.M24 == 0 && m.M34 == 0 && m.M44 == 1 &&
        Math.Abs(m.M11) <= 4 && Math.Abs(m.M12) <= 4 && Math.Abs(m.M13) <= 4 &&
        Math.Abs(m.M21) <= 4 && Math.Abs(m.M22) <= 4 && Math.Abs(m.M23) <= 4 &&
        Math.Abs(m.M31) <= 4 && Math.Abs(m.M32) <= 4 && Math.Abs(m.M33) <= 4 &&
        Math.Abs(m.M41) <= CoordinateLimit && Math.Abs(m.M42) <= CoordinateLimit &&
        Math.Abs(m.M43) <= CoordinateLimit;

    private static bool Perspective(Matrix4x4 m) =>
        AllFinite(m) && m.M11 >= 1f / 64 && m.M11 <= 64 && m.M22 >= 1f / 64 && m.M22 <= 64 &&
        m.M33 < -1 && m.M34 == -1 && m.M43 < 0 && m.M44 == 0 &&
        m.M12 == 0 && m.M13 == 0 && m.M14 == 0 && m.M21 == 0 && m.M23 == 0 &&
        m.M24 == 0 && m.M31 == 0 && m.M32 == 0 && m.M41 == 0 && m.M42 == 0;

    private static bool AllFinite(Matrix4x4 m) =>
        float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M13) && float.IsFinite(m.M14) &&
        float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M23) && float.IsFinite(m.M24) &&
        float.IsFinite(m.M31) && float.IsFinite(m.M32) && float.IsFinite(m.M33) && float.IsFinite(m.M34) &&
        float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43) && float.IsFinite(m.M44);

    private readonly record struct V(I X, I Y, I Z)
    {
        internal V(PropPoint p) : this((I)p.X, (I)p.Y, (I)p.Z) { }
        internal V(Vector3 p) : this((I)p.X, (I)p.Y, (I)p.Z) { }
        internal Vector3 Midpoint => new((float)X.Middle, (float)Y.Middle, (float)Z.Middle);
        internal bool Bounded(double limit) => X.Bounded(limit) && Y.Bounded(limit) && Z.Bounded(limit);
        internal bool StrictlyInside(PropPoint lo, PropPoint hi) => X.Finite && Y.Finite && Z.Finite &&
            X.Lo > lo.X && X.Hi < hi.X && Y.Lo > lo.Y && Y.Hi < hi.Y && Z.Lo > lo.Z && Z.Hi < hi.Z;
        internal V Hull(V other) => new(X.Hull(other.X), Y.Hull(other.Y), Z.Hull(other.Z));
        internal static V FloatAdd(V a, V b) => new(I.FloatAdd(a.X, b.X), I.FloatAdd(a.Y, b.Y), I.FloatAdd(a.Z, b.Z));
        internal static V FloatMultiply(V a, I b) => new(I.FloatMultiply(a.X, b), I.FloatMultiply(a.Y, b), I.FloatMultiply(a.Z, b));
        public static V operator +(V a, V b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static V operator -(V a, V b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static V operator -(V a) => new(-a.X, -a.Y, -a.Z);
        public static V operator *(V a, I b) => new(a.X * b, a.Y * b, a.Z * b);
        public static V operator /(V a, I b) => new(a.X / b, a.Y / b, a.Z / b);
    }

    /// <summary>Outward binary64 arithmetic, enclosing exact real operations on finite inputs.</summary>
    private readonly record struct I(double Lo, double Hi)
    {
        internal bool Finite => double.IsFinite(Lo) && double.IsFinite(Hi) && Lo <= Hi;
        internal bool ContainsZero => Lo <= 0 && Hi >= 0;
        internal double Middle => Lo + (Hi - Lo) * .5;
        internal bool Bounded(double limit) => Finite && Lo >= -limit && Hi <= limit;
        internal I Hull(I other) => new(Math.Min(Lo, other.Lo), Math.Max(Hi, other.Hi));
        public static explicit operator I(double value) => new(value, value);
        public static explicit operator I(float value) => new(value, value);
        public static explicit operator I(int value) => new(value, value);
        public static explicit operator I(long value) => new(value, value);
        public static I operator +(I a, I b) => new(Down(a.Lo + b.Lo), Up(a.Hi + b.Hi));
        public static I operator -(I a, I b) => new(Down(a.Lo - b.Hi), Up(a.Hi - b.Lo));
        public static I operator -(I a) => new(-a.Hi, -a.Lo);
        public static I operator *(I a, I b)
        {
            double p = a.Lo * b.Lo, q = a.Lo * b.Hi, r = a.Hi * b.Lo, s = a.Hi * b.Hi;
            return new(Down(Math.Min(Math.Min(p, q), Math.Min(r, s))),
                Up(Math.Max(Math.Max(p, q), Math.Max(r, s))));
        }
        public static I operator /(I a, I b)
        {
            if (b.ContainsZero) return new(double.NegativeInfinity, double.PositiveInfinity);
            return a * new I(Down(1 / b.Hi), Up(1 / b.Lo));
        }
        internal static I FloatOut(I value)
        {
            // These deliberately include the unrounded real result as well as either
            // adjacent FLOAT, and so cover fused and unfused multiply/add evaluation.
            float lo = (float)value.Lo, hi = (float)value.Hi;
            return FlushSubnormals(new(MathF.BitDecrement(lo), MathF.BitIncrement(hi)));
        }
        internal static I FloatAdd(I a, I b) => FloatOut(FlushSubnormals(a) + FlushSubnormals(b));
        internal static I FloatMultiply(I a, I b) => FloatOut(FlushSubnormals(a) * FlushSubnormals(b));
        private static I FlushSubnormals(I value)
        {
            // Direct3D flushes subnormal mathematical operands AND results to zero.
            // Keep the original interval as well, so fused evaluations are enclosed.
            const double smallestNormal = 1.17549435082228750796873653722224568e-38;
            return value.Lo < smallestNormal && value.Hi > -smallestNormal ?
                value.Hull(new I(0, 0)) : value;
        }
        private static double Down(double value) => Math.BitDecrement(value);
        private static double Up(double value) => Math.BitIncrement(value);
    }
}
