using System.Numerics;
using System.Runtime.InteropServices;
using Groundwork.Rendering.Optics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12;

/// <summary>128-byte codec only, not terrain, depth or frame authority. The caller
/// must bind the copied heights to the exact admitted registration before use.
/// Blend weights use zero or normal FP32 values; subnormals are unsupported so
/// native FTZ cannot silently replace an authored blend with the valley endpoint.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly struct GroundFogNativeConstants
{
    internal readonly Vector4 Radial, Extinction, Source, Chart;
    internal readonly Vector4 Heights0, Heights1, Heights2, Heights3;

    private GroundFogNativeConstants(Vector4 radial, Vector4 extinction, Vector4 source, Vector4 chart,
        ReadOnlySpan<float> heights)
    {
        Radial = radial; Extinction = extinction; Source = source; Chart = chart;
        Heights0 = new(heights[0], heights[1], heights[2], heights[3]);
        Heights1 = new(heights[4], heights[5], heights[6], heights[7]);
        Heights2 = new(heights[8], heights[9], heights[10], heights[11]);
        Heights3 = new(heights[12], heights[13], heights[14], heights[15]);
    }

    internal static bool IsEmpty(in GroundFogProfile profile) => profile.Density == 0 ||
        profile.ExtinctionPerMeter == Vector3.Zero && profile.SourceRadiancePerMeter == Vector3.Zero;

    internal static bool TryCreate(in GroundFogProfile profile, float radius,
        in NorthGroundFogFootprint footprint, ReadOnlySpan<float> upperAltitudes,
        ushort validMask, out GroundFogNativeConstants constants)
    {
        constants = default;
        if (!profile.IsValid(radius) || !NormalOrZero(profile.Density) ||
            !NormalOrZero(profile.EffectiveMountainHazeBlend)) return false;
        if (IsEmpty(profile)) return true; // An empty medium requires no terrain lookup.
        if (upperAltitudes.Length < 16 || validMask == 0 ||
            !ExactChart(footprint.MinimumU, out var u0) || !ExactChart(footprint.MaximumU, out var u1) ||
            !ExactChart(footprint.MinimumV, out var v0) || !ExactChart(footprint.MaximumV, out var v1) ||
            !(u0 < u1 && v0 < v1)) return false;
        float uStep = (u1 - u0) * .25f, vStep = (v1 - v0) * .25f;
        if (!float.IsNormal(uStep) || !float.IsNormal(vStep)) return false;
        var radial = new Vector4(DirectedRatio(profile.MinimumRadialAltitudeMeters, radius, upper: true),
            DirectedRatio(profile.MaximumRadialAltitudeMeters, radius, upper: false),
            DirectedRatio(profile.MaximumHeightAboveTerrainMeters, radius, upper: false), profile.Density);
        if (!NormalOrZero(radial.X) || !NormalOrZero(radial.Y) || !float.IsNormal(radial.Z) ||
            !(radial.X < radial.Y) || !float.IsNormal(radial.Y - radial.X)) return false;
        var extinction = profile.ExtinctionPerMeter * radius;
        var source = profile.SourceRadiancePerMeter * radius;
        if (!ScaledCoefficients(profile.ExtinctionPerMeter, extinction) ||
            !ScaledCoefficients(profile.SourceRadiancePerMeter, source)) return false;
        Span<float> heights = stackalloc float[16];
        heights.Clear();
        ushort supported = validMask;
        for (int n = 0; n < 16; n++)
        {
            if ((validMask & (1 << n)) == 0) continue;
            float altitude = upperAltitudes[n];
            if (!float.IsFinite(altitude) || altitude <= -radius || altitude > radius)
            { supported &= (ushort)~(1 << n); continue; }
            double upper = (double)altitude / radius;
            // Division is outward before conversion. Exact zero/one need no widening.
            if (altitude != 0 && altitude != radius) upper = Math.BitIncrement(upper);
            float converted = (float)upper;
            if ((double)converted < upper) converted = MathF.BitIncrement(converted);
            if (float.IsSubnormal(converted)) converted = converted > 0 ? BitConverter.Int32BitsToSingle(0x00800000) : 0;
            if (!NormalOrZero(converted) || converted < -1 || converted > 1)
            { supported &= (ushort)~(1 << n); continue; }
            heights[n] = converted;
        }
        if (supported == 0) return false;
        // All 16 mask bits are exactly representable as this finite F32 integer.
        constants = new(radial, new(extinction, profile.EffectiveMountainHazeBlend), new(source, supported),
            new(u0, u1, v0, v1), heights);
        return true;
    }

    private static bool ExactChart(double value, out float converted)
    {
        converted = (float)value;
        return value is >= -1 and <= 1 && (double)converted == value && NormalOrZero(converted);
    }
    // Both factors in the comparison are F32, so their F64 product is exact
    // (at most 48 significant bits). Compare the rounded ratio against the
    // original numerator rather than assuming the intermediate division exact.
    private static float DirectedRatio(float numerator, float denominator, bool upper)
    {
        float result = (float)((double)numerator / denominator);
        double product = (double)result * denominator;
        return upper && product < numerator ? MathF.BitIncrement(result) :
            !upper && product > numerator ? MathF.BitDecrement(result) : result;
    }
    private static bool NormalOrZero(float value) => value == 0 || float.IsNormal(value);
    private static bool ScaledCoefficients(Vector3 original, Vector3 scaled) =>
        Component(original.X, scaled.X) && Component(original.Y, scaled.Y) && Component(original.Z, scaled.Z);
    private static bool Component(float original, float scaled) =>
        float.IsFinite(scaled) && (original == 0 ? scaled == 0 : scaled > 0 && float.IsNormal(scaled));
}
