// Light of a planet on the objects around it. RenderPlanetLight.cs is the twin. The rows follow those of the cloud shadow in
// the same buffer, and without a planet all of them are zero.
#ifndef PLANET_LIGHT_INCLUDED
#define PLANET_LIGHT_INCLUDED

float3 PlanetLight(float3 normal)
{
    [branch] if (PlanetLightSquares.w <= 0) return 0;
    float4 one = float4(normal, 1);
    float4 products = float4(normal.xyz * normal.yzx, normal.x * normal.x);
    return max(0, float3(dot(PlanetLightLinear[0], one) + dot(PlanetLightProducts[0], products),
        dot(PlanetLightLinear[1], one) + dot(PlanetLightProducts[1], products),
        dot(PlanetLightLinear[2], one) + dot(PlanetLightProducts[2], products)) +
        PlanetLightSquares.rgb * (normal.y * normal.y));
}
#endif
