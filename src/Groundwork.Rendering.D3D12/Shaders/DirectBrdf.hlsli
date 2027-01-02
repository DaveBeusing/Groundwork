float3 DirectBrdfUnit(float3 vector)
{
    float scale = max(max(abs(vector.x), abs(vector.y)), abs(vector.z));
    if (scale == 0)
        return 0;
    return normalize(vector / scale);
}

// Shared directional GGX math. Material sampling and frame policy remain in each caller.
float3 EvaluateDirectBrdf(float3 normal, float3 view, float normalLight, float normalView,
    float3 PbrBaseColor, float PbrMetallic, float PbrRoughness, float3 SunDirection)
{
    const float Pi = 3.141592653589793;
    const float DielectricF0 = 0.04;
    const float MinimumRoughness = 0.08;
    float3 halfway = DirectBrdfUnit(view + SunDirection);
    float normalHalf = saturate(dot(normal, halfway));
    float viewHalf = saturate(dot(view, halfway));

    // Perceptual roughness is squared to give alpha. This expansion stays nonzero at N.H = 1.
    float roughness = max(PbrRoughness, MinimumRoughness);
    float alpha = roughness * roughness;
    float alphaSquared = alpha * alpha;
    float normalHalfSquared = normalHalf * normalHalf;
    float denominator = (1 - normalHalfSquared) + alphaSquared * normalHalfSquared;
    float distribution = alphaSquared / (Pi * denominator * denominator);

    // Exact, separable Smith GGX. Evaluate G/(4 N.L N.V) with the cosines cancelled.
    float viewTerm = normalView + sqrt(alphaSquared + (1 - alphaSquared) * normalView * normalView);
    float lightTerm = normalLight + sqrt(alphaSquared + (1 - alphaSquared) * normalLight * normalLight);
    float visibility = 1 / (viewTerm * lightTerm);

    float3 f0 = lerp(DielectricF0, PbrBaseColor, PbrMetallic);
    float edge = 1 - viewHalf;
    float edgeSquared = edge * edge;
    float3 fresnel = f0 + (1 - f0) * edgeSquared * edgeSquared * edge;
    float3 diffuse = (1 - fresnel) * (1 - PbrMetallic) * PbrBaseColor / Pi;
    return diffuse + distribution * visibility * fresnel;
}

// Light on a surface whose roughness holds bumps that its normal map no longer shows. Plain GGX lets them hide each other and
// loses their light at a flat view. BumpLight.cs is the CPU reference and explains the steps. Holds the cosine of the light.
float3 EvaluateBumpLight(float3 normal, float3 view, float3 baseColor, float metallic, float roughness, float fine, float3 light)
{
    const float Pi = 3.141592653589793;
    float3 halfway = DirectBrdfUnit(view + light);
    float normalHalf = dot(normal, halfway);
    if (normalHalf <= 0.01)
        return 0;
    float2 alpha = max(float2(roughness, fine), 0.08);
    alpha *= alpha;
    float wide = alpha.x * alpha.x;
    float own = min(alpha.y * alpha.y, wide);

    float square = normalHalf * normalHalf;
    float power = min(2 * wide / own, 64);
    float lost = 1 - own / wide;
    float mixed = wide * (1 + 0.5 * lost * (1 - lost));
    float distribution = pow(1 + (1 - square) / (square * (power - 1) * mixed), -power) / (Pi * mixed * square * square);

    float3 bump = normalize(lerp(normal, halfway / normalHalf, lost));
    float bumpLight = dot(bump, light);
    float bumpView = dot(bump, view);
    if (bumpLight <= 0 || bumpView <= 0)
        return 0;
    float visibility = dot(normal, bump) * bumpLight /
        ((bumpView + sqrt(own + (1 - own) * bumpView * bumpView)) * (bumpLight + sqrt(own + (1 - own) * bumpLight * bumpLight)));

    float3 f0 = lerp(0.04, baseColor, metallic);
    float edge = 1 - saturate(dot(view, halfway));
    float edgeSquared = edge * edge;
    float3 fresnel = f0 + (1 - f0) * edgeSquared * edgeSquared * edge;
    return (1 - fresnel) * (1 - metallic) * baseColor * (saturate(dot(normal, light)) / Pi) + distribution * visibility * fresnel;
}
