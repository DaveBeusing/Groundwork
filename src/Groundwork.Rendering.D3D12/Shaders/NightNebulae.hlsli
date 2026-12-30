// Nebulae and galaxies for RenderCelestialCatalogue.BrightStarsJ2000V3. Apache-2.0.
// Centres, sizes and position angles are real. Shapes, colours and brightness are authored.
#ifndef GROUNDWORK_NIGHT_NEBULAE
#define GROUNDWORK_NIGHT_NEBULAE

#include "NightNebulae.generated.hlsli"

// Like NightFractal, but octaves below the pixel size fade to their mean instead of flickering.
float NightFilteredFractal(float3 p, float footprint, uint octaves)
{
    const float3x3 turn = float3x3(0.00, 0.80, 0.60, -0.80, 0.36, -0.48, -0.60, -0.48, 0.64);
    float sum = 0;
    float weight = 0.5;
    float total = 0;
    [loop] for (uint i = 0; i < octaves; ++i)
    {
        float sharp = saturate(2 - 4 * footprint);
        [branch] if (sharp > 0)
            sum += weight * sharp * (NightNoise(p) - 0.5);
        total += weight;
        weight *= 0.55;
        p = mul(turn, p) * 2.07 + 17.3;
        footprint *= 2.07;
    }
    return 0.5 + sum / total;
}

float3 NightNebula(float3 ray, float pixelRadius, uint index)
{
    float4 major = NightNebulaRows[index * 4];
    float4 minor = NightNebulaRows[index * 4 + 1];
    float2 p = float2(dot(ray, major.xyz), dot(ray, minor.xyz));
    float squared = dot(p, p);
    // The cell masks only list objects of this hemisphere.
    [branch] if (squared >= 1)
        return 0;
    float4 light = NightNebulaRows[index * 4 + 2];
    float4 ring = NightNebulaRows[index * 4 + 3];
    float window = (1 - squared) * (1 - squared);
    float radius = sqrt(squared);
    [branch] if (major.w == 3)
    {
        // Inclined disc: a warm core, a bluish disc and one dust ring.
        // The core never gets smaller than a pixel. It keeps its flux, so it does not flicker.
        float spread = 1.0 / 90 + 2 * dot(minor.xyz, minor.xyz) * pixelRadius * pixelRadius;
        float core = exp(-squared / spread) / (90 * spread);
        float disc = exp(-radius * 4.2);
        float lane = 1 - 0.45 * exp(-(radius - 0.36) * (radius - 0.36) * 180);
        return window * (light.rgb * (0.42 * disc * lane) + float3(0.62, 0.50, 0.36) * (light.g * core));
    }
    // Noise lives on the sphere, scaled to the object.
    float3 q = ray * minor.w;
    float footprint = pixelRadius * minor.w;
    float warp = NightFilteredFractal(q * 1.6 + light.w, footprint * 1.6, 3) - 0.5;
    float detail = NightFilteredFractal(q * 4.3 + light.w * 3 + 2.2 * warp, footprint * 4.3, 5);
    [branch] if (major.w == 1)
    {
        // Uneven displacement and thinning keep the shell from reading as a drawn circle.
        float offset = (radius + 0.42 * warp + 0.10 * (detail - 0.5) - ring.x) * ring.y;
        // Without a bright side the direction is zero.
        float side = any(ring.zw != 0) ? saturate(0.5 + 0.5 * dot(p, ring.zw) / max(radius, 0.4)) : 0.9;
        float shell = exp(-offset * offset) * (0.12 + 2.3 * smoothstep(0.40, 0.70, detail));
        // Thin gas trails off outwards and fills the inside.
        float haze = (offset < 0 ? 0.10 + 0.14 * exp(1.5 * offset) : 0.24 * exp(-0.55 * offset)) * (0.3 + 1.4 * detail);
        float arc = side * side * side * smoothstep(-0.26, 0.10, warp + 0.5 * (side - 0.5));
        return light.rgb * (window * (shell + haze) * (0.05 + 0.95 * arc));
    }
    float body = saturate(1 - radius * 1.12 - 1.5 * warp);
    [branch] if (major.w == 2)
        return light.rgb * (window * body * body * (0.45 + 1.1 * detail));
    // Ridges of the same noise cut dark lanes into the gas.
    float lanes = smoothstep(0.02, 0.16, abs(detail - 0.47));
    float gas = body * body * (0.30 + 1.9 * smoothstep(0.34, 0.68, detail)) * (0.40 + 0.60 * lanes);
    // Dense gas turns paler, like overexposed hydrogen light.
    gas += 0.10 * body;
    return window * gas * lerp(light.rgb, dot(light.rgb, 1.0 / 3).xxx * float3(1.25, 0.95, 1.0), 0.45 * saturate(gas));
}

float3 NightNebulae(float3 ray, float pixelRadius)
{
    float3 a = abs(ray);
    uint axis = a.x >= max(a.y, a.z) ? 0 : (a.y >= a.z ? 1 : 2);
    float primary = axis == 0 ? ray.x : (axis == 1 ? ray.y : ray.z);
    float2 uv = axis == 0 ? ray.yz : (axis == 1 ? ray.xz : ray.xy);
    uint2 cell = (uint2)clamp((uv / abs(primary) * 0.5 + 0.5) * 8, 0, 7);
    uint mask = NightNebulaCells[(axis * 2 + (primary < 0 ? 1 : 0)) * 64 + cell.y * 8 + cell.x];
    float3 light = 0;
    [loop] while (mask != 0)
    {
        light += NightNebula(ray, pixelRadius, firstbitlow(mask));
        mask &= mask - 1;
    }
    return light;
}
#endif
