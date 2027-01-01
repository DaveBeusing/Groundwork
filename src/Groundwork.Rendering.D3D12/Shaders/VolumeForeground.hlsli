// Only VOLUME_FOREGROUND_OPTICS includes this file. Endpoints are normal or zero;
// every elementary operation widens outward, including possible native FTZ.
static const float ForegroundMinimumNormal = 1.1754943508222875e-38;

float ForegroundDown(float value)
{
    if (!isfinite(value)) return value;
    if (value == 0) return -ForegroundMinimumNormal;
    uint bits = asuint(value);
    float result = asfloat(value > 0 ? bits - 1u : bits + 1u);
    return abs(result) < ForegroundMinimumNormal ? (result < 0 ? -ForegroundMinimumNormal : 0) : result;
}
float ForegroundUp(float value)
{
    if (!isfinite(value)) return value;
    if (value == 0) return ForegroundMinimumNormal;
    uint bits = asuint(value);
    float result = asfloat(value > 0 ? bits + 1u : bits - 1u);
    return abs(result) < ForegroundMinimumNormal ? (result > 0 ? ForegroundMinimumNormal : 0) : result;
}
float2 ForegroundInvalid() { return asfloat(uint2(0x7fc00000u, 0x7fc00000u)); }
bool ForegroundFinite(float2 value) { return all(isfinite(value)) && value.x <= value.y; }
bool ForegroundPoint(float value)
{
    // Classification itself must not perform an FP operation which could FTZ
    // the raw input before testing it (notably a stored subnormal D32 sample).
    uint magnitude = asuint(value) & 0x7fffffffu;
    return magnitude == 0 || (magnitude >= 0x00800000u && magnitude < 0x7f800000u);
}
bool ForegroundPoint3(float3 value) { return ForegroundPoint(value.x) && ForegroundPoint(value.y) && ForegroundPoint(value.z); }
float2 ForegroundAdd(float2 a, float2 b)
{
    precise float lo = a.x + b.x;
    precise float hi = a.y + b.y;
    if (!ForegroundFinite(a) || !ForegroundFinite(b) || !isfinite(lo) || !isfinite(hi)) return ForegroundInvalid();
    return float2(ForegroundDown(lo), ForegroundUp(hi));
}
float2 ForegroundSubtract(float2 a, float2 b) { return ForegroundAdd(a, -b.yx); }
float2 ForegroundMultiply(float2 a, float2 b)
{
    precise float4 products = float4(a.x * b.x, a.x * b.y, a.y * b.x, a.y * b.y);
    if (!ForegroundFinite(a) || !ForegroundFinite(b) || !all(isfinite(products))) return ForegroundInvalid();
    return float2(ForegroundDown(min(min(products.x, products.y), min(products.z, products.w))),
        ForegroundUp(max(max(products.x, products.y), max(products.z, products.w))));
}
float2 ForegroundReciprocalPoint(float value)
{
    // SM6 rcp has <=2^-21 relative error. A 2^-20 correction is deliberately
    // larger; widen its multiplication/subtraction too, never assume exact '/'.
    if (!isfinite(value) || abs(value) < ForegroundMinimumNormal) return ForegroundInvalid();
    precise float reciprocal = rcp(value);
    if (!isfinite(reciprocal) || abs(reciprocal) < ForegroundMinimumNormal) return ForegroundInvalid();
    precise float correction = abs(reciprocal) * 0.00000095367431640625;
    correction = ForegroundUp(max(correction, ForegroundMinimumNormal));
    precise float lo = reciprocal - correction;
    precise float hi = reciprocal + correction;
    return float2(ForegroundDown(lo), ForegroundUp(hi));
}
float2 ForegroundDivide(float2 a, float2 b)
{
    if (!ForegroundFinite(a) || !ForegroundFinite(b) || (b.x <= 0 && b.y >= 0)) return ForegroundInvalid();
    float2 low = ForegroundReciprocalPoint(b.y);
    float2 high = ForegroundReciprocalPoint(b.x);
    if (!ForegroundFinite(low) || !ForegroundFinite(high)) return ForegroundInvalid();
    return ForegroundMultiply(a, float2(low.x, high.y));
}
float2 ForegroundSqrt(float2 value)
{
    if (!ForegroundFinite(value) || value.x < 0) return ForegroundInvalid();
    precise float lo = sqrt(value.x);
    precise float hi = sqrt(value.y);
    // SM6 sqrt permits one ULP error. Two represented outward steps also cover
    // the unequal adjacent spacings at a power-of-two binade boundary.
    return float2(max(0, ForegroundDown(ForegroundDown(lo))), ForegroundUp(ForegroundUp(hi)));
}
float2 ForegroundDot(float3 a, float3 b)
{
    return ForegroundAdd(ForegroundAdd(ForegroundMultiply(a.xx, b.xx),
        ForegroundMultiply(a.yy, b.yy)), ForegroundMultiply(a.zz, b.zz));
}

bool TryForegroundSphereExit(float3 eye, float3 ray, float radius, out float distance)
{
    distance = 0;
    if (!ForegroundPoint3(eye) || !ForegroundPoint3(ray) || !ForegroundPoint(radius) || radius <= 0) return false;
    float2 a = ForegroundDot(ray, ray);
    float2 b = ForegroundDot(eye, ray);
    float2 c = ForegroundSubtract(ForegroundDot(eye, eye), ForegroundMultiply(radius.xx, radius.xx));
    float2 discriminant = ForegroundSubtract(ForegroundMultiply(b, b), ForegroundMultiply(a, c));
    float2 root = ForegroundSqrt(discriminant);
    float2 far = ForegroundDivide(ForegroundAdd(-b.yx, root), a);
    if (!ForegroundFinite(far) || far.x <= 0) return false;
    // Never transport beyond the represented lower bound of the outer exit.
    distance = far.x;
    return true;
}

bool TryForegroundOpaqueDistance(float depth, float3 eye, float3 ray, out float distance, out float supportWeight)
{
    distance = 1e10;
    supportWeight = 1;
    // The globe of an orbital session (2) and terrain with ground to the horizon (3) are the whole scene.
    // Their depth is every occluder, with nothing left to prove.
    if (VolumeDepthProjection.z >= 2)
    {
        if (depth < 1) distance = VolumeDepthProjection.y / (depth + VolumeDepthProjection.x);
        return distance > 0;
    }
    if (VolumeDepthProjection.z != 1 || !ForegroundPoint(depth) || depth < 0 || depth > 1 ||
        !ForegroundPoint3(eye) || !ForegroundPoint3(ray) ||
        !ForegroundPoint(VolumeDepthProjection.x) || !ForegroundPoint(VolumeDepthProjection.y) ||
        VolumeDepthProjection.y <= 0) return false;
    if (depth == 1) return true;
    // k=-M33. RE/RQ are the CPU-bounded residual Z-kW columns. Retain the
    // represented D32 value; no resampling, depth-neighbour search or linearisation.
    float2 delta = ForegroundSubtract(depth.xx, VolumeDepthProjection.xx);
    float2 numerator = ForegroundSubtract(VolumeDepthOrigin.xy,
        ForegroundMultiply(delta, VolumeDepthOrigin.zw));
    float2 denominator = ForegroundSubtract(ForegroundMultiply(delta, VolumeDepthDirection.zw),
        VolumeDepthDirection.xy);
    if (!ForegroundFinite(denominator) || denominator.y >= 0 ||
        !ForegroundPoint(VolumeDepthProjection.w) || VolumeDepthProjection.w < 0 ||
        !ForegroundPoint(VolumeFineMinimum.w) || VolumeFineMinimum.w < 0) return false;
    // Protect the final rounded F32 sample position, not merely its parameter.
    // CPU derives these clip-space errors from the authenticated fine domain,
    // rounded eye/ray and native arithmetic; no guessed world-space gap is used.
    float2 magnitudeD = float2(max(0, min(abs(delta.x), abs(delta.y))), max(abs(delta.x), abs(delta.y)));
    float2 sampleError = ForegroundAdd(VolumeDepthProjection.ww,
        ForegroundMultiply(magnitudeD, VolumeFineMinimum.ww));
    numerator = ForegroundAdd(numerator, sampleError.yy);
    float2 parameter = ForegroundDivide(numerator, denominator);
    float2 normalized = ForegroundDivide(parameter, VolumeDepthProjection.yy);
    if (!ForegroundFinite(normalized) || normalized.x <= 0) return false;
    float2 homogeneousW = ForegroundAdd(VolumeDepthOrigin.zw,
        ForegroundMultiply(parameter, VolumeDepthDirection.zw));
    if (!ForegroundFinite(homogeneousW) || homogeneousW.x <= 0) return false;
    // The full represented prefix must remain strictly behind the homogeneous
    // far plane too. Depth<1 alone is not an interval proof under cancellation.
    float2 oneMinusK = ForegroundSubtract(float2(1,1), VolumeDepthProjection.xx);
    float2 farOrigin = ForegroundSubtract(ForegroundMultiply(oneMinusK, VolumeDepthOrigin.zw), VolumeDepthOrigin.xy);
    float2 farDirection = ForegroundSubtract(ForegroundMultiply(oneMinusK, VolumeDepthDirection.zw), VolumeDepthDirection.xy);
    float2 farPrefix = ForegroundAdd(farOrigin, ForegroundMultiply(float2(0, parameter.y), farDirection));
    if (!ForegroundFinite(farPrefix) || !ForegroundPoint(VolumeFineMaximum.w) ||
        VolumeFineMaximum.w < 0 || farPrefix.x <= VolumeFineMaximum.w) return false;
    // Opaque foreground requires its entire eye-to-endpoint prefix inside fine
    // support, including the shader's rounded canonical eye and q arithmetic.
    // The existing no-hit outside-envelope tile proof cannot grant this prefix.
    float2 prefix = float2(0, normalized.y);
    float2 x = ForegroundAdd(eye.xx, ForegroundMultiply(ray.xx, prefix));
    float2 y = ForegroundAdd(eye.yy, ForegroundMultiply(ray.yy, prefix));
    float2 z = ForegroundAdd(eye.zz, ForegroundMultiply(ray.zz, prefix));
    if (!ForegroundFinite(x) || !ForegroundFinite(y) || !ForegroundFinite(z) ||
        x.x <= VolumeFineMinimum.x || x.y >= VolumeFineMaximum.x ||
        y.x <= VolumeFineMinimum.y || y.y >= VolumeFineMaximum.y ||
        z.x <= VolumeFineMinimum.z || z.y >= VolumeFineMaximum.z) return false;
    // Presentation-only inward fade. This never expands the independently
    // proved opaque prefix and never borrows authority from the sky tile mask.
    float clearance = min(min(ForegroundSubtract(x.xx, VolumeFineMinimum.xx).x,
        ForegroundSubtract(VolumeFineMaximum.xx, x.yy).x),
        min(min(ForegroundSubtract(y.xx, VolumeFineMinimum.yy).x,
            ForegroundSubtract(VolumeFineMaximum.yy, y.yy).x),
            min(ForegroundSubtract(z.xx, VolumeFineMinimum.zz).x,
                ForegroundSubtract(VolumeFineMaximum.zz, z.yy).x)));
    float2 fadeWidth = ForegroundDivide(float2(.5,.5), VolumeDepthProjection.yy);
    if (!ForegroundFinite(fadeWidth) || fadeWidth.y <= 0 || !isfinite(clearance) || clearance <= 0) return false;
    supportWeight = smoothstep(0, fadeWidth.y, clearance);
    if (!(supportWeight > 0)) return false;
    distance = normalized.x;
    return true;
}
