using System.Numerics;

namespace Groundwork.Rendering.Materials;

/// <summary>CPU reference of EvaluateBumpLight in DirectBrdf.hlsli: sunlight on a surface whose roughness holds the bumps that
/// its normal map no longer shows.</summary>
/// <remarks>Plain GGX takes wide slopes for bumps that hide each other and loses their light at a flat view. But the bumps of a
/// normal map are in full light as long as they are drawn, so they must stay so when a mip averages them.
/// Of all normals in the pixel those near <c>bump</c> send the light to the eye. It is the most likely slope of the map
/// when the halfway vector is known, and lies between the normal and that vector by the part of the spread that came from bumps.
/// The fine roughness hides light around this bump, not around the mean normal.</remarks>
internal static class BumpLight
{
    private const double LeastRoughness = 0.08, Dielectric = 0.04;
    // Above it the tail of the highlight is already as short as that of a normal distribution.
    private const double LongestPower = 64;

    /// <summary>Reflected light for a light of one, with the cosine of the mean normal.</summary>
    /// <param name="roughness">Roughness with the lost bumps.</param>
    /// <param name="fine">Roughness of the surface on the bumps, at most the one above.</param>
    internal static Vector3 Evaluate(Vector3 normal, Vector3 view, Vector3 light, Vector3 baseColor, float metallic, double roughness, double fine)
    {
        var half = Vector3.Normalize(view + light);
        double normalHalf = Vector3.Dot(normal, half), normalLight = Math.Max(Vector3.Dot(normal, light), 0);
        // No bump is that steep, and its slope would leave the range of single precision.
        if (normalHalf <= 0.01)
            return Vector3.Zero;
        var wide = Math.Pow(Math.Max(roughness, LeastRoughness), 4);
        var own = Math.Min(Math.Pow(Math.Max(fine, LeastRoughness), 4), wide);

        // GGX for a surface without bumps. The more of its spread comes from bumps, the shorter its tail gets. A mix of both is
        // flatter in its middle than each of them alone.
        var lost = 1 - own / wide;
        var mixed = wide * (1 + 0.5 * lost * (1 - lost));
        var square = normalHalf * normalHalf;
        var power = Math.Min(2 * wide / own, LongestPower);
        var distribution = Math.Pow(1 + (1 - square) / (square * (power - 1) * mixed), -power) / (Math.PI * mixed * square * square);

        var bump = Vector3.Normalize(Vector3.Lerp(normal, half / (float)normalHalf, (float)lost));
        double bumpLight = Vector3.Dot(bump, light), bumpView = Vector3.Dot(bump, view);
        // The mean normal can turn away while bumps around it do not.
        if (bumpLight <= 0 || bumpView <= 0)
            return Vector3.Zero;
        var visibility = Vector3.Dot(normal, bump) * bumpLight /
            ((bumpView + Math.Sqrt(own + (1 - own) * bumpView * bumpView)) * (bumpLight + Math.Sqrt(own + (1 - own) * bumpLight * bumpLight)));

        var zero = Vector3.Lerp(new((float)Dielectric), baseColor, metallic);
        var fresnel = zero + (Vector3.One - zero) * (float)Math.Pow(1 - Vector3.Dot(view, half), 5);
        return (Vector3.One - fresnel) * (1 - metallic) * baseColor * (float)(normalLight / Math.PI) + fresnel * (float)(distribution * visibility);
    }
}
