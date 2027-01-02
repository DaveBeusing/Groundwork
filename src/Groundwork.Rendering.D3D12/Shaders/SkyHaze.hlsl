#include "Sky.hlsl"

// The air between the camera and opaque surfaces, with the samples and the sun of the sky behind them.
// Where a surface lies at the end of the air, both are the same value.
cbuffer SkyHaze : register(b1)
{
    // Surface distance along the view axis in planet radii: HazeDepth.x / (1 - depth + HazeDepth.y).
    float2 HazeDepth;
    // Surfaces nearer than this stay clearer than in real air. Zero for real air.
    float HazeClear;
};
Texture2D<float> HazeSceneDepth : register(t0);

struct HazeOutput
{
    float4 Light : SV_Target0;
    // Part of the surface color that stays, for each color.
    float4 Keep : SV_Target1;
};

// Short rays through thin air need fewer samples. SkyHazeReference holds the error.
uint HazeSamples(float span)
{
#if defined(TWILIGHT_PREVIEW)
    float density = max(RayleighInverseHeight.w, AerosolInverseHeight.w);
#else
    float density = 1 / min(RayleighHeight.w, AerosolHeight.w);
#endif
    float3 loss = RayleighLoss.rgb + AerosolLoss.rgb;
    float reach = span * max(density, max(loss.r, max(loss.g, loss.b)));
    return reach < 0.5 ? 2 : reach < 2 ? 4 : 8;
}

HazeOutput HazePS(SkyVertex input)
{
    float depth = HazeSceneDepth.Load(int3(input.Position.xy, 0));
    // The sky holds its own air.
    if (depth >= 1)
        discard;
    float3 direction = ForwardTan.xyz + ForwardTan.w *
        (input.Screen.x * RightAspect.w * RightAspect.xyz + input.Screen.y * UpDisk.xyz);
    float rayLength = length(direction);
    float3 ray = direction / rayLength;
    float surface = HazeDepth.x / (1 - depth + HazeDepth.y) * rayLength;
    if (HazeClear > 0)
        surface *= smoothstep(0, HazeClear, surface);

    float3 eye = EyeOuter.xyz;
    if (dot(eye, eye) < 1)
        eye = normalize(eye);
    float3 light = 0;
    float2 viewDepth = 0;
    float2 segment;
    if (Sphere(eye, ray, EyeOuter.w, segment))
    {
        // The surface ends the ray, not the sphere below it: valleys lie lower and mountains higher.
        float start = max(segment.x, 0);
        float span = max(0, min(segment.y, surface) - start);
        uint samples = HazeSamples(span);
        float stepSize = span / samples;
        float mu = dot(ray, SunEnergy.xyz);
        float rayleighPhase = 0.0596831 * (1 + mu * mu);
        float aerosolPhase = 0.0286479 * pow(max(1.64 - 1.6 * mu, 0.04), -1.5);
#if defined(TWILIGHT_PREVIEW)
        float sunLengthSquared = dot(SunEnergy.xyz, SunEnergy.xyz);
#endif
        [loop] for (uint i = 0; i < samples; ++i)
        {
            float3 samplePosition = eye + ray * (start + (i + 0.5) * stepSize);
#if defined(TWILIGHT_PREVIEW)
            float radiusSquared = dot(samplePosition, samplePosition);
            float radius = sqrt(radiusSquared);
            float alongSun = dot(samplePosition, SunEnergy.xyz);
            float2 density = DensityAtRadius(radius) * stepSize;
            float visibility = SunEnergy.w > 0 ? SolarVisibility(radius, alongSun) : 0;
            float solarExit;
            [branch] if (visibility > 0 && SolarExit(samplePosition, radiusSquared, alongSun, sunLengthSquared, solarExit))
            {
                float2 solarDepth = SolarDepth(radiusSquared, alongSun, sunLengthSquared, solarExit);
                light += Transmission(viewDepth + density * 0.5 + solarDepth) * visibility *
                    (density.x * RayleighInverseHeight.rgb * rayleighPhase + density.y * AerosolInverseHeight.rgb * aerosolPhase);
            }
#else
            float2 density = Density(samplePosition) * stepSize;
            float2 solar;
            [branch] if (SunEnergy.w > 0 && Sphere(samplePosition, SunEnergy.xyz, EyeOuter.w, solar) &&
                Ground(samplePosition, SunEnergy.xyz) >= solar.y)
            {
                float sunStep = solar.y / 4;
                float2 solarDepth = 0;
                [unroll] for (uint j = 0; j < 4; ++j)
                    solarDepth += Density(samplePosition + SunEnergy.xyz * ((j + 0.5) * sunStep)) * sunStep;
                light += Transmission(viewDepth + density * 0.5 + solarDepth) *
                    (density.x * RayleighHeight.rgb * rayleighPhase + density.y * AerosolHeight.rgb * aerosolPhase);
            }
#endif
            viewDepth += density;
        }
    }
    HazeOutput output;
    output.Light = float4(min(light * SunEnergy.w, 65504), 0);
    output.Keep = float4(Transmission(viewDepth), 1);
    return output;
}
