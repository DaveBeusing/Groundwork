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
