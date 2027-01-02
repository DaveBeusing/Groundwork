#if defined(PROP_MATERIALS)
#include "PropsMaterial.hlsli"
#else
#include "DirectBrdf.hlsli"
#if !defined(TERRAIN_PBR) && !defined(NO_GROUND_SNOW)
#define TERRAIN_GROUND
#endif
cbuffer Frame : register(b0)
{
    row_major float4x4 WorldViewProjection;
#if defined(TERRAIN_PBR)
#if defined(TERRAIN_APPEARANCE)
    float3 PbrHalfEye;
    // Radius of the planet that hides the sun, or zero. See PlanetSunlight.
    float PbrPlanetRadius;
#else
    float3 PbrBaseColor;
    float PbrMetallic;
#endif
    float4 FogColorOpacity;
    float3 FogDepth;
    float PbrOcclusion;
    float3 SunDirection;
    float PbrRoughness;
    float3 SunDirect;
    float PbrEmissiveRed;
    float3 SunAmbient;
    float PbrEmissiveGreen;
    float4 LightX;
    float4 LightY;
    float3 LightZ;
    float PbrEmissiveBlue;
    float4 NearShadow;
    float4 FarShadow;
#if !defined(TERRAIN_APPEARANCE)
    float3 PbrHalfEye;
#endif
#else
    float4 Tint;
    float4 FogColorOpacity;
    float4 FogDepth;
    float4 SunDirection;
    float4 SunDirect;
    float4 SunAmbient;
#if defined(FLAT_TERRAIN_SKY)
    float4 FlatBackgroundClip;
    uint FlatFirstSkyVertex;
#endif
#if defined(PROP_FADE)
    float3 PropFadeEye;
    float PropFadeProgress;
    float PropFadeBegin;
    float PropFadeInverseLength;
    float PropFadeLower;
    float PropFadeUpper;
#endif
#if defined(PROP_SHADOWS)
#if !defined(PROP_FADE)
    float4 PropFadeUnused[2];
#endif
    // Center and scale of the near map and the far map, start of the depth range and its inverse length.
    float3 PropNearShadow;
    float PropShadowStart;
    float3 PropFarShadow;
    float PropShadowInverseDepth;
#endif
    float4 LightX;
    float4 LightY;
    float4 LightZ;
    float4 NearShadow;
    float4 FarShadow;
#endif
};

struct VertexOutput
{
    float4 Position : SV_Position;
    float4 Color : COLOR;
    float ViewDepth : TEXCOORD0;
    float3 Normal : NORMAL;
    float3 Local : TEXCOORD1;
#if defined(TERRAIN_APPEARANCE)
    float3 Texels : TEXCOORD2;
    nointerpolation uint MaterialKey : TEXCOORD3;
#elif defined(TERRAIN_GROUND)
    // Weights of the six ground kinds.
    float3 GroundLow : TEXCOORD2;
    float3 GroundHigh : TEXCOORD3;
#endif
};

#if defined(TERRAIN_GROUND) || defined(PROP_SURFACE)
#include "TerrainGrain.hlsli"
#include "TerrainGround.hlsli"
#endif

#if defined(TERRAIN_APPEARANCE)
static const uint TerrainMaterialCapacity = 32;
static const uint TerrainTextureCapacity = 32;
static const uint TerrainMappingBit = 0x10000;

struct TerrainMaterialRow
{
    float4 BaseColorMetallic;
    float4 EmissiveOcclusion;
    float Roughness;
    float NormalStrength;
    uint MaterialId;
#if defined(TWILIGHT_PREVIEW)
    uint RoughnessInNormalAlpha;
#else
    uint Padding;
#endif
    uint4 TextureSlots;
};

cbuffer TerrainAppearance : register(b1)
{
    // Native packet ABI: 16-byte header, one 64-byte fallback, then sorted 64-byte rows.
    uint TerrainMaterialCount;
    uint3 TerrainMaterialPadding;
    TerrainMaterialRow MissingTerrainMaterial;
    TerrainMaterialRow TerrainMaterials[TerrainMaterialCapacity];
};

uint FindTerrainMaterial(uint materialId)
{
    uint first = 0;
    uint last = min(TerrainMaterialCount, TerrainMaterialCapacity);
    while (first < last)
    {
        uint middle = (first + last) >> 1;
        uint id = TerrainMaterials[middle].MaterialId;
        if (id == materialId)
            return middle;
        if (id < materialId)
            first = middle + 1;
        else
            last = middle;
    }
    return TerrainMaterialCapacity;
}
#endif

VertexOutput VSMain(float3 position : POSITION, float4 color : COLOR)
{
    VertexOutput output;
    output.Position = mul(float4(position, 1.0), WorldViewProjection);
    output.Color = color;
    output.Normal = 0;
    output.Local = position;
#if defined(TERRAIN_APPEARANCE)
    output.Texels = 0;
    output.MaterialKey = TerrainMaterialCapacity;
#elif defined(TERRAIN_GROUND)
    output.GroundLow = output.GroundHigh = 0;
#endif
    // With the right-handed perspective projection, clip W is forward depth in metres.
    output.ViewDepth = output.Position.w;
    return output;
}

VertexOutput VSNormals(float3 position : POSITION, float4 color : COLOR, uint packed : NORMAL)
{
    VertexOutput output = VSMain(position, color);
    int x = (int)(packed << 22) >> 22;
    int y = (int)(packed << 12) >> 22;
    int z = (int)(packed << 2) >> 22;
    output.Normal = float3(x, y, z) / 511;
#if defined(TERRAIN_GROUND)
    // Only frames with ground textures select the routes four and five. See Shade for the other numbers in this lane.
    float route = fmod(SunDirection.w, 8);
    if (route == 4 || route == 5)
        DecodeGround(color.a, output.GroundLow, output.GroundHigh);
#endif
    return output;
}

#if defined(TERRAIN_APPEARANCE)
VertexOutput VSTerrainAppearance(float3 position : POSITION, float4 color : COLOR, uint packed : NORMAL,
    float3 texels : TEXCOORD0, uint tag : TEXCOORD1)
{
    VertexOutput output = VSNormals(position, color, packed);
    output.Texels = texels;
    output.MaterialKey = FindTerrainMaterial(tag & 0xffff) | (tag & TerrainMappingBit);
    return output;
}
#endif

#include "CloudShadow.hlsli"
#if defined(TERRAIN_PBR)
#define LAMP_BRDF
#endif
#include "Lamps.hlsli"

// Part of the sunlight that passes the body of a planet around the origin, as RenderSunlight.PassPlanet computes it.
float PlanetSunlight(float3 local, float radius, float3 toLight)
{
    [branch] if (radius <= 0)
        return 1;
    float inverse = rsqrt(max(dot(local, local), 1));
    float low = min(radius * inverse, 1);
    return smoothstep(0, 0.12, dot(local, toLight) * inverse + sqrt(1 - low * low));
}
#if !defined(NO_GROUND_SNOW)
#include "SnowGround.hlsli"
#else
float3 SnowGroundColor(float3 color, float3 local, float3 normal) { return color; }
#endif

#if !defined(TERRAIN_PBR)
#include "TerrainGrain.hlsli"
#include "TerrainCliffs.hlsli"
#include "WetGround.hlsli"

// Light of the sky above, of the ground below and through leaves. The class PropSkyLight is the CPU reference and explains
// the steps and the packed constants.
float2 SplitPropPair(float value)
{
    float high = floor(value / 4096);
    return float2(high, value - high * 4096);
}

float3 PropSkyLight(float3 normal, float leaf, float3 toLight, float3 direct, bool lamp)
{
    float2 flat = (SplitPropPair(FogDepth.w) - 2047) / 2047;
    float3 up = float3(flat, 1 - abs(flat.x) - abs(flat.y));
    if (up.z < 0)
        up.xy = (1 - abs(flat.yx)) * float2(flat.x < 0 ? -1 : 1, flat.y < 0 ? -1 : 1);
    up = normalize(up);
    float3 root = float3(SplitPropPair(SunDirect.w), SunAmbient.w) / 4095;
    float3 ambient = lerp(8 * root * root, SunAmbient.rgb, 0.5 + 0.5 * dot(normal, up));
    float facing = dot(normal, toLight);
    float3 front = saturate(facing);
    // A lamp at the eye lights only the seen side, so leaves share as much of it as that side takes.
    float spread = 0.6 * (lamp ? saturate(facing) : saturate(dot(up, toLight)));
    float3 through = spread + 0.4 * front + float3(0.48, 0.52, 0.20) * ((1 - spread) * saturate(-facing));
    return ambient + direct * lerp(front, through, leaf);
}

// Three lanes hold the origin of the fine structure, which repeats after 256 m. With cliffs they hold the whole origin.
float3 TerrainGrainOffset()
{
    float3 origin = float3(FogDepth.w, SunDirect.w, SunAmbient.w);
    return origin - 256 * floor(origin / 256);
}

float4 Shade(VertexOutput input, float visibility, float4 albedo)
{
#if defined(PROP_SURFACE)
    // VSPropsMaterial has applied the tint of the scene.
    float4 color = input.Color * albedo;
#else
    float4 color = Tint * input.Color * albedo;
#endif
    color.rgb = SnowGroundColor(color.rgb, input.Local, input.Normal);
#if defined(TERRAIN_GROUND)
    float wet = WetGroundWeight(input.Local, input.Normal);
    // Derivatives run before every branch that depends on the pixel.
    float3 wetAcross = ddx(input.Local);
    float3 wetDown = ddy(input.Local);
    [branch] if (wet > 0)
        color.rgb = WetGroundColor(color.rgb, wet);
#endif
    // Lamps see the surface before the sun has colored it.
    float3 surfaceColor = color.rgb;
    float magnitude = dot(input.Normal, input.Normal);
    float3 lampNormal = input.Normal * rsqrt(max(magnitude, 1e-20));
    // Meshes without normals take the one of the drawn triangle, on the side of the eye. Across times down points away from the eye.
    float3 plane = cross(ddy(input.Local), ddx(input.Local));
    float size = dot(plane, plane);
    if (magnitude == 0)
        lampNormal = plane * rsqrt(max(size, 1e-30));
    float3 faceNormal = lampNormal;
    float sunlight = CloudSunlight(input.Local);
    visibility *= sunlight;
    float3 toLight = SunDirection.xyz;
    float3 direct = SunDirect.rgb;
    bool structured = false;
    // A color without separate sunlight holds it already.
    if (SunDirection.w <= 0)
        color.rgb *= 1 - CloudShadowLight.rgb * (1 - sunlight);
    else
    {
        // The lane holds the route from one to seven, plus 8 for rock, plus 16 for each metre of an eye light's range.
        // Terrain takes one, two for grain and four for ground textures. With cliffs these two are six and five.
        // Untextured props take three and seven.
        float range = floor(SunDirection.w / 16);
        float route = SunDirection.w - 16 * range;
        bool rock = route >= 8;
        route -= rock ? 8 : 0;
        bool cliffs = route == 5 || route == 6;
        route = cliffs ? (route == 5 ? 4 : 2) : route;
        structured = route > 1;
        [branch] if (range > 0)
        {
            // The other lanes then hold the place of the light instead of a direction.
            toLight -= input.Local;
            float squared = dot(toLight, toLight);
            toLight *= rsqrt(max(squared, 0.000001));
            direct *= range * range / (range * range + squared);
        }
#if defined(TERRAIN_GROUND)
        [branch] if (route == 4 && magnitude > 0)
        {
            float3 surface = input.Normal * rsqrt(magnitude);
            float3 normal = surface;
            float3 wall = surface;
            [branch] if (cliffs)
            {
                float3 across = ddx(input.Local);
                float3 down = ddy(input.Local);
                float footprint = sqrt(max(dot(across, across), dot(down, down)));
                // Only rock has cliffs. The footprint leaves out what the texture and its larger copy show, up to 8 m.
                ApplyTerrainCliffs(float3(FogDepth.w, SunDirect.w, SunAmbient.w) + input.Local, Tint.w, max(footprint, 6),
                    input.GroundLow.z, color.rgb, wall);
            }
            // The texture keeps the projection of the smooth surface, so both tilts add up.
            ApplyGround(input.Local, TerrainGrainOffset(), input.GroundLow, input.GroundHigh, rock, toLight, range <= 0,
                color.rgb, normal, visibility);
            normal = normalize(normal + wall - surface);
            surfaceColor = color.rgb;
            lampNormal = normal;
            color.a = 1;
            float facing = saturate(8 * dot(surface, toLight));
            color.rgb *= SunAmbient.rgb + direct * visibility * facing * saturate(dot(normal, toLight));
        }
        else
#endif
        // Ground without a normal keeps route four and is no prop.
        [branch] if (route > 2 && route != 4)
        {
            // Only untextured props set this lane to three or more. Their meshes have no normals, so the drawn triangle gives one.
            // It always faces the eye, because thin leaves need both sides.
            [branch] if (route > 4)
            {
                // Opaque props that take light from sky and ground set the lane to seven. Their opacity marks leaves.
                float3 normal = size > 0 ? plane * rsqrt(size) : 0;
#if defined(PROP_SURFACE)
                if (magnitude > 0)
                    normal = input.Normal;
#endif
                color.rgb *= PropSkyLight(normal, 1 - color.a, toLight, direct * visibility, range > 0);
                color.a = 1;
            }
            else
            {
                float light = size > 0 ? saturate(dot(plane, toLight) * rsqrt(size)) : 0;
#if defined(PROP_SURFACE)
                if (magnitude > 0)
                {
                    light = saturate(dot(input.Normal, toLight));
                    color.a = 1;
                }
#endif
                color.rgb *= SunAmbient.rgb + direct * (light * visibility);
            }
        }
        // Only sunlit terrain frames that ask for grain set this lane to two. The lanes behind it hold the offset.
        // With cliffs they hold the whole origin, and the opacity of the tint holds the ground radius.
        else [branch] if (route > 1 && magnitude > 0)
        {
            float3 surface = input.Normal * rsqrt(magnitude);
            float3 normal = surface;
            // The opacity of the vertex color carries the strength. It must not reach the opaque scene.
            float3 origin = float3(FogDepth.w, SunDirect.w, SunAmbient.w);
            float3 across = ddx(input.Local);
            float3 down = ddy(input.Local);
            float footprint = sqrt(max(dot(across, across), dot(down, down)));
            [branch] if (cliffs)
                ApplyTerrainCliffs(origin + input.Local, Tint.w, footprint, input.Color.a, color.rgb, normal);
            ApplyTerrainGrain(input.Local, TerrainGrainOffset(), footprint, input.Color.a, rock, color.rgb, normal);
            surfaceColor = color.rgb;
            lampNormal = normal;
            color.a = 1;
            // A tilted grain normal must not collect sunlight on a face that points away from the sun.
            float facing = saturate(8 * dot(surface, toLight));
            color.rgb *= SunAmbient.rgb + direct * visibility * facing * saturate(dot(normal, toLight));
        }
        else if (magnitude > 0)
        {
            // Props without their own sunlight also take route one, but have no normals.
            visibility *= route == 1 ? PlanetSunlight(input.Local, FogDepth.w, toLight) : 1;
            color.rgb *= SunAmbient.rgb + direct * visibility * saturate(dot(input.Normal * rsqrt(magnitude), toLight));
        }
        else
            color.rgb *= SunAmbient.rgb;
        color.a = cliffs ? 1 : color.a;
    }
    [branch] if (LampsShine())
        color.rgb += surfaceColor * LampLight(input.Position.xy, input.ViewDepth, input.Local, lampNormal, faceNormal);
#if defined(TERRAIN_GROUND)
    // Water lies over all light that the ground scatters. The fine structure moves with the render origin through the lanes of
    // the grain. Without it the ground has no puddles.
    [branch] if (wet > 0 && SunDirection.w > 0)
        color.rgb = WetGroundLight(color.rgb, input.Local, TerrainGrainOffset(),
            sqrt(max(dot(wetAcross, wetAcross), dot(wetDown, wetDown))), structured, input.Normal, lampNormal, wet, toLight, direct * visibility);
#endif
    if (FogColorOpacity.a > 0.0)
    {
        float amount = FogColorOpacity.a * saturate((input.ViewDepth * FogDepth.z - FogDepth.x) * FogDepth.y);
        color.rgb = lerp(color.rgb, FogColorOpacity.rgb, amount);
    }
    return color;
}
#endif

Texture2D<float> NearDepth : register(t0);
Texture2D<float> FarDepth : register(t1);
SamplerState ShadowSampler : register(s0);
SamplerState MaterialSampler : register(s1);
#if defined(TERRAIN_APPEARANCE)
Texture2D<float4> TerrainMaps[TerrainTextureCapacity] : register(t4);
#else
Texture2D<float4> MaterialTexture : register(t4);
#endif

float4 VSDepth(float3 position : POSITION) : SV_Position
{
    return mul(float4(position, 1), WorldViewProjection);
}

// Weighted comparison of the 2-by-2 texels that start at first. Weights are left, right, top, bottom.
float CompareShadowQuad(Texture2D<float> map, float2 first, float depth, float2 depthPerTexel, float4 weights)
{
    // Sample the exact center of the four-texel footprint. Hardware returns BL, BR, TR, TL.
    float4 depths = map.Gather(ShadowSampler, (first + 1) / 1024).wzxy;
    float4 receiver = depth + float4(0, depthPerTexel.x, depthPerTexel.y, depthPerTexel.x + depthPerTexel.y);
    float4 x = first.x + float4(0, 1, 0, 1);
    float4 y = first.y + float4(0, 0, 1, 1);
    float4 inside = step(0, x) * (1 - step(1024, x)) * step(0, y) * (1 - step(1024, y));
    float4 lit = max(step(receiver, depths), 1 - inside);
    return dot(lit, weights.xyxy * weights.zzww);
}

float CompareShadow(Texture2D<float> map, float4 area, float3 local, float3 normal, float normalLight,
    float tilt, float bias)
{
    // Terrain triangles bend within one shadow texel. Lift the receiver by up to one texel along
    // its normal, so that a texel sampled on the neighbouring triangle does not shadow this one.
    // Coarse steep shapes bend more. The angle between their triangle and the normal adds up to another texel.
    float texel = 2 / (1024 * area.z);
    local += normal * (texel * (sqrt(saturate(1 - normalLight * normalLight)) + min(3 * tilt, 1)));
    float3 receiver = float3(dot(local, LightX.xyz), dot(local, LightY.xyz),
        (dot(local, LightZ.xyz) - LightX.w) * LightY.w);
    float2 uv = (receiver.xy - area.xy) * area.z * float2(0.5, -0.5) + 0.5;
    if (any(uv < 0) || any(uv >= 1) || receiver.z <= 0 || receiver.z >= 1)
        return 1;
    float2 pixel = uv * 1024 - 0.5;
    float2 base = floor(pixel);
    float2 weight = pixel - base;
    // Depth of the tangent plane per texel. LightZ points away from the sun, so dot(normal, LightZ) is -normalLight.
    float2 depthPerTexel = float2(dot(normal, LightX.xyz), dot(normal, LightY.xyz)) *
        (LightY.w / normalLight) * float2(texel, -texel);
    float depth = receiver.z - bias - dot(weight + 1, depthPerTexel);
    // A tent over 4 by 4 texels. The weights of each axis add up to one.
    float4 x = float4(1 - weight.x, 2 - weight.x, 1 + weight.x, weight.x) * 0.25;
    float4 y = float4(1 - weight.y, 2 - weight.y, 1 + weight.y, weight.y) * 0.25;
    float2 across = float2(2, 0);
    return CompareShadowQuad(map, base - 1, depth, depthPerTexel, float4(x.xy, y.xy)) +
        CompareShadowQuad(map, base - 1 + across, depth + 2 * depthPerTexel.x, depthPerTexel, float4(x.zw, y.xy)) +
        CompareShadowQuad(map, base - 1 + across.yx, depth + 2 * depthPerTexel.y, depthPerTexel, float4(x.xy, y.zw)) +
        CompareShadowQuad(map, base + 1, depth + 2 * (depthPerTexel.x + depthPerTexel.y), depthPerTexel, float4(x.zw, y.zw));
}

float ShadowVisibility(VertexOutput input)
{
    float depth = input.ViewDepth;
    float visibility = 1;
    float normalLength = dot(input.Normal, input.Normal);
    // Derivatives must run before the varying cascade branches.
    float3 plane = cross(ddx(input.Local), ddy(input.Local));
    if (depth < 64 && normalLength > 0)
    {
        // The interpolated normal follows the curvature between triangles, unlike the plane of one triangle.
        float3 normal = input.Normal / sqrt(normalLength);
        float normalLight = dot(normal, SunDirection.xyz);
        // Below this the direct light is under one display step, and the tangent plane has no stable depth slope.
        if (normalLight > 0.003)
        {
            // Sine of the angle between the triangle and the interpolated normal, whichever way the triangle faces.
            float facing = dot(plane, normal);
            float tilt = sqrt(saturate(1 - facing * facing / max(dot(plane, plane), 1e-20)));
            // Receiver bias converts a fixed metre offset and a slope term to shadow depth.
            float bias = (0.012 + 0.04 * (1 - saturate(normalLight))) * LightY.w;
            if (NearShadow.w > 0 && (depth < 26 || FarShadow.w == 0))
                visibility = CompareShadow(NearDepth, NearShadow, input.Local, normal, normalLight, tilt, bias);
            if (FarShadow.w > 0 && (depth > 22 || NearShadow.w == 0))
            {
                float farVisibility = CompareShadow(FarDepth, FarShadow, input.Local, normal, normalLight, tilt, bias);
                visibility = NearShadow.w > 0 ? lerp(visibility, farVisibility, smoothstep(22, 26, depth)) : farVisibility;
            }
            visibility = lerp(visibility, 1, smoothstep(60, 64, depth));
        }
    }
    return visibility;
}

#if defined(TERRAIN_PBR)

float3 UnitOrZero(float3 vector)
{
    float scale = max(max(abs(vector.x), abs(vector.y)), abs(vector.z));
    if (scale == 0)
        return 0;
    return normalize(vector / scale);
}

#if defined(TERRAIN_APPEARANCE)
struct TerrainProjection
{
    float2 X;
    float2 Y;
    float2 Z;
    float3 Weights;
    float3 Signs;
};

TerrainProjection ProjectTerrain(float3 texels, float3 normal)
{
    const float TexelsPerRepeat = 256;
    TerrainProjection projection;
    projection.Signs = float3(normal.x < 0 ? -1 : 1, normal.y < 0 ? -1 : 1, normal.z < 0 ? -1 : 1);
    float3 axisWeights = abs(normal);
    projection.Weights = axisWeights / (axisWeights.x + axisWeights.y + axisWeights.z);
    // Start from interpolated Cartesian coordinates. The anchor is a whole repeat on each axis.
    projection.X = frac(float2(projection.Signs.x * texels.y, texels.z) / TexelsPerRepeat);
    projection.Y = frac(float2(projection.Signs.y * texels.z, texels.x) / TexelsPerRepeat);
    projection.Z = frac(float2(projection.Signs.z * texels.x, texels.y) / TexelsPerRepeat);
    return projection;
}

#if defined(TERRAIN_FILTERED)
// Opt-in: complete mip tails, trilinear sampling and at most two projection planes.
struct TerrainPlane
{
    float2 Uv;
    // Base-two logarithm of the larger screen-space footprint in repeats.
    float Footprint;
    float Sign;
    uint Axis;
};

struct TerrainPlaneMaps
{
    float3 BaseColor;
    float Metallic;
    float Roughness;
    float3 Normal;
};

// Rotates the projection axis into x and its cyclic tangent/bitangent axes into yz.
float3 ToTerrainPlane(float3 value, uint axis)
{
    return axis == 0 ? value.xyz : axis == 1 ? value.yzx : value.zxy;
}

float3 FromTerrainPlane(float3 value, uint axis)
{
    return axis == 0 ? value.xyz : axis == 1 ? value.zxy : value.yzx;
}

// Returns the major axis, the median axis and the median weight.
void SelectTerrainAxes(float3 normal, out uint major, out uint median, out float medianWeight)
{
    const float MinimumWeight = 1.0 / 16;
    float3 squared = normal * normal;
    major = squared.x >= squared.y && squared.x >= squared.z ? 0 : squared.y >= squared.z ? 1 : 2;
    uint minor = squared.z <= squared.x && squared.z <= squared.y ? 2 : squared.y <= squared.x ? 1 : 0;
    // Equal components choose x as major and z as minor, so the axes always differ.
    median = 3 - major - minor;
    float smallest = ToTerrainPlane(squared, minor).x;
    float second = ToTerrainPlane(squared, median).x - smallest;
    float total = ToTerrainPlane(squared, major).x - smallest + second;
    // The weight reaches zero before the median and minor axes exchange places. Remapping
    // both ends keeps the major/median exchange continuous and lets one plane suffice elsewhere.
    float weight = total > 0 ? second / total : 0.5;
    medianWeight = saturate((weight - MinimumWeight) / (1 - 2 * MinimumWeight));
}

TerrainPlane MakeTerrainPlane(float3 texels, float3 texelsDx, float3 texelsDy, float3 normal, uint axis)
{
    const float TexelsPerRepeat = 256;
    TerrainPlane plane;
    plane.Axis = axis;
    plane.Sign = ToTerrainPlane(normal, axis).x < 0 ? -1 : 1;
    // Only the first tangent flips on a negative axis, exactly as in ProjectTerrain.
    plane.Uv = frac(ToTerrainPlane(texels, axis).yz * float2(plane.Sign, 1) / TexelsPerRepeat);
    float2 dx = ToTerrainPlane(texelsDx, axis).yz / TexelsPerRepeat;
    float2 dy = ToTerrainPlane(texelsDy, axis).yz / TexelsPerRepeat;
    plane.Footprint = 0.5 * log2(max(max(dot(dx, dx), dot(dy, dy)), 1e-30));
    return plane;
}

// Filtered material rows carry the descriptor in the low byte and log2(edge) in 1/256 steps above it.
bool HasTerrainMap(uint slot)
{
    return (slot & 0xff) < TerrainTextureCapacity;
}

float4 SampleTerrainPlane(uint slot, TerrainPlane plane)
{
    // One footprint serves every map of the plane, so no fetch has to carry gradients.
    float level = plane.Footprint + (slot >> 8) / 256.0;
    return TerrainMaps[NonUniformResourceIndex(slot & 0xff)].SampleLevel(MaterialSampler, plane.Uv, level);
}

float3 DecodeTerrainPlaneNormal(float3 encoded, TerrainPlane plane, float strength)
{
    float3 mapped = encoded * 2 - 1;
    mapped = UnitOrZero(float3(mapped.xy * min(strength, 1), mapped.z / max(strength, 1)));
    // Tangent and normal flip together on a negative axis. Positive green follows the bitangent.
    return FromTerrainPlane(float3(mapped.z * plane.Sign, mapped.x * plane.Sign, mapped.y), plane.Axis);
}

TerrainPlaneMaps ReadTerrainPlane(TerrainMaterialRow surface, TerrainPlane plane, float3 normal, bool evaluateDirect)
{
    TerrainPlaneMaps maps;
    maps.BaseColor = surface.BaseColorMetallic.rgb;
    maps.Metallic = surface.BaseColorMetallic.a;
    maps.Roughness = surface.Roughness;
    maps.Normal = normal;
    if (HasTerrainMap(surface.TextureSlots.x))
        maps.BaseColor = SampleTerrainPlane(surface.TextureSlots.x, plane).rgb;
    if (HasTerrainMap(surface.TextureSlots.w))
        maps.Metallic = SampleTerrainPlane(surface.TextureSlots.w, plane).r;
    // Ambient and emissive light consume neither roughness nor the perturbed normal.
    [branch] if (evaluateDirect)
    {
        bool packed = surface.RoughnessInNormalAlpha != 0;
        if (HasTerrainMap(surface.TextureSlots.z))
            maps.Roughness = SampleTerrainPlane(surface.TextureSlots.z, plane).r;
        if (HasTerrainMap(surface.TextureSlots.y) && (packed || surface.NormalStrength > 0))
        {
            float4 value = SampleTerrainPlane(surface.TextureSlots.y, plane);
            if (packed)
                maps.Roughness = value.a;
            if (surface.NormalStrength > 0)
                maps.Normal = DecodeTerrainPlaneNormal(value.rgb, plane, surface.NormalStrength);
        }
    }
    return maps;
}

TerrainMaterialRow ReadTerrainSurface(VertexOutput input, inout float3 normal, bool evaluateDirect)
{
    // Derivatives must run before any varying branch. Whole-repeat anchors are constant
    // within a primitive, so they cancel here.
    float3 texelsDx = ddx(input.Texels);
    float3 texelsDy = ddy(input.Texels);
    uint row = input.MaterialKey & 0xffff;
    TerrainMaterialRow surface = MissingTerrainMaterial;
    if (row < TerrainMaterialCapacity)
        surface = TerrainMaterials[row];
    if ((input.MaterialKey & TerrainMappingBit) == 0 || !any(normal) ||
        !any((surface.TextureSlots & 0xff) < TerrainTextureCapacity))
        return surface;

    uint major, median;
    float medianWeight;
    SelectTerrainAxes(normal, major, median, medianWeight);
    TerrainPlaneMaps maps = ReadTerrainPlane(surface,
        MakeTerrainPlane(input.Texels, texelsDx, texelsDy, normal, major), normal, evaluateDirect);
    // One branch covers the whole second plane, including its setup.
    [branch] if (medianWeight > 0)
    {
        TerrainPlaneMaps second = ReadTerrainPlane(surface,
            MakeTerrainPlane(input.Texels, texelsDx, texelsDy, normal, median), normal, evaluateDirect);
        maps.BaseColor = lerp(maps.BaseColor, second.BaseColor, medianWeight);
        maps.Metallic = lerp(maps.Metallic, second.Metallic, medianWeight);
        maps.Roughness = lerp(maps.Roughness, second.Roughness, medianWeight);
        maps.Normal = UnitOrZero(lerp(maps.Normal, second.Normal, medianWeight));
    }
    surface.BaseColorMetallic = saturate(float4(maps.BaseColor, maps.Metallic));
    surface.Roughness = saturate(maps.Roughness);
    // A mapped normal must not face away from the surface.
    if (dot(maps.Normal, normal) > 0)
        normal = maps.Normal;
    return surface;
}
#elif defined(TWILIGHT_PREVIEW)
struct TerrainAxisSamples
{
    float4 X;
    float4 Y;
    float4 Z;
};

TerrainAxisSamples ReadTerrainAxes(uint slot, TerrainProjection projection)
{
    uint index = NonUniformResourceIndex(slot);
    TerrainAxisSamples samples;
#if defined(TERRAIN_SINGLE_AXIS)
    // The uploaded geometry certifies one constant canonical axis per triangle.
    float2 uv = projection.Weights.x != 0 ? projection.X :
        projection.Weights.y != 0 ? projection.Y : projection.Z;
    float4 value = TerrainMaps[index].SampleLevel(MaterialSampler, uv, 0);
    samples.X = value;
    samples.Y = value;
    samples.Z = value;
#else
    samples.X = TerrainMaps[index].SampleLevel(MaterialSampler, projection.X, 0);
    samples.Y = TerrainMaps[index].SampleLevel(MaterialSampler, projection.Y, 0);
    samples.Z = TerrainMaps[index].SampleLevel(MaterialSampler, projection.Z, 0);
#endif
    return samples;
}

float3 BlendTerrainRgb(TerrainAxisSamples samples, float3 weights)
{
    return saturate(samples.X.rgb * weights.x + samples.Y.rgb * weights.y + samples.Z.rgb * weights.z);
}

float3 SampleTerrainMap(uint slot, TerrainProjection projection)
{
    return BlendTerrainRgb(ReadTerrainAxes(slot, projection), projection.Weights);
}

float BlendTerrainAlpha(TerrainAxisSamples samples, float3 weights)
{
    return saturate(samples.X.a * weights.x + samples.Y.a * weights.y + samples.Z.a * weights.z);
}

void ApplyTerrainNormal(TerrainAxisSamples samples, TerrainProjection projection, float strength, inout float3 normal)
{
    float tangent = min(strength, 1);
    float vertical = max(strength, 1);
    float3 x = samples.X.rgb * 2 - 1;
    float3 y = samples.Y.rgb * 2 - 1;
    float3 z = samples.Z.rgb * 2 - 1;
    x = UnitOrZero(float3(x.xy * tangent, x.z / vertical));
    y = UnitOrZero(float3(y.xy * tangent, y.z / vertical));
    z = UnitOrZero(float3(z.xy * tangent, z.z / vertical));

    // Tangent and normal flip together on a negative axis. Positive green follows the bitangent.
    float3 worldX = float3(x.z * projection.Signs.x, x.x * projection.Signs.x, x.y);
    float3 worldY = float3(y.y, y.z * projection.Signs.y, y.x * projection.Signs.y);
    float3 worldZ = float3(z.x * projection.Signs.z, z.y, z.z * projection.Signs.z);
    float3 mapped = UnitOrZero(worldX * projection.Weights.x + worldY * projection.Weights.y + worldZ * projection.Weights.z);
    if (dot(mapped, normal) > 0)
        normal = mapped;
}

TerrainMaterialRow ReadTerrainSurface(VertexOutput input, inout float3 normal, bool evaluateDirect)
{
    uint row = input.MaterialKey & 0xffff;
    TerrainMaterialRow surface = MissingTerrainMaterial;
    if (row < TerrainMaterialCapacity)
        surface = TerrainMaterials[row];
    if ((input.MaterialKey & TerrainMappingBit) == 0 || !any(normal) ||
        !any(surface.TextureSlots < TerrainTextureCapacity))
        return surface;

    TerrainProjection projection = ProjectTerrain(input.Texels, normal);
    bool packed = surface.RoughnessInNormalAlpha != 0;
    // Issue the independent normal and albedo reads before consuming either result.
    [branch] if (evaluateDirect && packed && surface.TextureSlots.x < TerrainTextureCapacity &&
        surface.TextureSlots.y < TerrainTextureCapacity && surface.TextureSlots.w >= TerrainTextureCapacity)
    {
        TerrainAxisSamples baseColor = ReadTerrainAxes(surface.TextureSlots.x, projection);
        TerrainAxisSamples normalRoughness = ReadTerrainAxes(surface.TextureSlots.y, projection);
        surface.BaseColorMetallic.rgb = BlendTerrainRgb(baseColor, projection.Weights);
        surface.Roughness = BlendTerrainAlpha(normalRoughness, projection.Weights);
        if (surface.NormalStrength > 0)
            ApplyTerrainNormal(normalRoughness, projection, surface.NormalStrength, normal);
        return surface;
    }

    if (surface.TextureSlots.x < TerrainTextureCapacity)
        surface.BaseColorMetallic.rgb = SampleTerrainMap(surface.TextureSlots.x, projection);
    if (surface.TextureSlots.w < TerrainTextureCapacity)
        surface.BaseColorMetallic.a = SampleTerrainMap(surface.TextureSlots.w, projection).r;

    // The ambient and emissive terms do not consume roughness or the
    // perturbed normal. Keep their three-axis reads on the direct path.
    [branch] if (evaluateDirect)
    {
        if (surface.TextureSlots.z < TerrainTextureCapacity)
            surface.Roughness = SampleTerrainMap(surface.TextureSlots.z, projection).r;
        if (surface.TextureSlots.y < TerrainTextureCapacity && (packed || surface.NormalStrength > 0))
        {
            TerrainAxisSamples samples = ReadTerrainAxes(surface.TextureSlots.y, projection);
            if (packed)
                surface.Roughness = BlendTerrainAlpha(samples, projection.Weights);
            if (surface.NormalStrength > 0)
                ApplyTerrainNormal(samples, projection, surface.NormalStrength, normal);
        }
    }
    return surface;
}
#else
float3 SampleTerrainMap(uint slot, TerrainProjection projection)
{
    uint index = NonUniformResourceIndex(slot);
    float3 x = TerrainMaps[index].SampleLevel(MaterialSampler, projection.X, 0).rgb;
    float3 y = TerrainMaps[index].SampleLevel(MaterialSampler, projection.Y, 0).rgb;
    float3 z = TerrainMaps[index].SampleLevel(MaterialSampler, projection.Z, 0).rgb;
    return saturate(x * projection.Weights.x + y * projection.Weights.y + z * projection.Weights.z);
}

float3 DecodeTerrainNormal(float3 encoded, float strength)
{
    float3 normal = encoded * 2 - 1;
    // This is proportional to multiplying the tangent components by strength, including finite large strengths.
    return UnitOrZero(float3(normal.xy * min(strength, 1), normal.z / max(strength, 1)));
}

float3 SampleTerrainNormal(uint slot, TerrainProjection projection, float strength)
{
    uint index = NonUniformResourceIndex(slot);
    float3 x = DecodeTerrainNormal(TerrainMaps[index].SampleLevel(MaterialSampler, projection.X, 0).rgb, strength);
    float3 y = DecodeTerrainNormal(TerrainMaps[index].SampleLevel(MaterialSampler, projection.Y, 0).rgb, strength);
    float3 z = DecodeTerrainNormal(TerrainMaps[index].SampleLevel(MaterialSampler, projection.Z, 0).rgb, strength);

    // Tangent and normal flip together on a negative axis. Positive green follows the bitangent.
    float3 worldX = float3(x.z * projection.Signs.x, x.x * projection.Signs.x, x.y);
    float3 worldY = float3(y.y, y.z * projection.Signs.y, y.x * projection.Signs.y);
    float3 worldZ = float3(z.x * projection.Signs.z, z.y, z.z * projection.Signs.z);
    return UnitOrZero(worldX * projection.Weights.x + worldY * projection.Weights.y + worldZ * projection.Weights.z);
}

TerrainMaterialRow ReadTerrainSurface(VertexOutput input, inout float3 normal)
{
    uint row = input.MaterialKey & 0xffff;
    TerrainMaterialRow surface = MissingTerrainMaterial;
    if (row < TerrainMaterialCapacity)
        surface = TerrainMaterials[row];
    if ((input.MaterialKey & TerrainMappingBit) == 0 || !any(normal) ||
        !any(surface.TextureSlots < TerrainTextureCapacity))
        return surface;

    TerrainProjection projection = ProjectTerrain(input.Texels, normal);
    if (surface.TextureSlots.x < TerrainTextureCapacity)
        surface.BaseColorMetallic.rgb = SampleTerrainMap(surface.TextureSlots.x, projection);
    if (surface.TextureSlots.z < TerrainTextureCapacity)
        surface.Roughness = SampleTerrainMap(surface.TextureSlots.z, projection).r;
    if (surface.TextureSlots.w < TerrainTextureCapacity)
        surface.BaseColorMetallic.a = SampleTerrainMap(surface.TextureSlots.w, projection).r;
    if (surface.TextureSlots.y < TerrainTextureCapacity && surface.NormalStrength > 0)
    {
        float3 sampled = SampleTerrainNormal(surface.TextureSlots.y, projection, surface.NormalStrength);
        if (dot(sampled, normal) > 0)
            normal = sampled;
    }
    return surface;
}
#endif

#endif

float3 DirectBrdf(float3 normal, float3 view, float normalLight, float normalView
#if defined(TERRAIN_APPEARANCE)
    , TerrainMaterialRow surface
#else
    , float3 groundBaseColor
#endif
)
{
#if defined(TERRAIN_APPEARANCE)
    float3 groundBaseColor = surface.BaseColorMetallic.rgb;
    float PbrMetallic = surface.BaseColorMetallic.a;
    float PbrRoughness = surface.Roughness;
#endif
    return EvaluateDirectBrdf(normal, view, normalLight, normalView,
        groundBaseColor, PbrMetallic, PbrRoughness, SunDirection);
}

#if defined(TWILIGHT_PREVIEW)
float4 ShadeTerrainPbr(VertexOutput input, float shadow)
{
    shadow *= CloudSunlight(input.Local);
#if defined(TERRAIN_APPEARANCE)
    shadow *= PlanetSunlight(input.Local, PbrPlanetRadius, SunDirection);
#endif
    // The final cascade visibility already includes PCF, blends and distance fade.
    // Ambient/emissive/fog do not consume the direct BRDF or its material maps.
    float3 geometricNormal = UnitOrZero(input.Normal);
    bool evaluateDirect = shadow != 0 && any(SunDirect > 0);
    bool lamps = LampsShine();
    float3 view = 0;
    [branch] if (evaluateDirect || lamps)
        view = UnitOrZero(PbrHalfEye - 0.5 * input.Local);

    float3 normal = UnitOrZero(input.Normal);
#if defined(TERRAIN_APPEARANCE)
    // A perturbed normal cannot expose a back-facing geometric
    // hemisphere to direct light. Check this before reading its maps.
    evaluateDirect = evaluateDirect && dot(normal, SunDirection) > 0 && dot(normal, view) > 0;
    TerrainMaterialRow surface = ReadTerrainSurface(input, normal, evaluateDirect || lamps);
    surface.BaseColorMetallic.rgb = SnowGroundColor(surface.BaseColorMetallic.rgb, input.Local, geometricNormal);
    float3 color = surface.BaseColorMetallic.rgb * (1 - surface.BaseColorMetallic.a) *
        surface.EmissiveOcclusion.a * SunAmbient + surface.EmissiveOcclusion.rgb;
#else
    // Ambient is a diffuse approximation. AO acts here only. The specular
    // lobe comes from the directional light; there is no environment specular input.
    float3 groundBaseColor = SnowGroundColor(PbrBaseColor, input.Local, input.Normal);
    float3 color = groundBaseColor * (1 - PbrMetallic) * PbrOcclusion * SunAmbient +
        float3(PbrEmissiveRed, PbrEmissiveGreen, PbrEmissiveBlue);
#endif
    [branch] if (evaluateDirect)
    {
        float normalLight = saturate(dot(normal, SunDirection));
        float normalView = saturate(dot(normal, view));
        // Two-sided rasterization does not expose the other hemisphere
        // to direct light. Ambient and emissive remain visible there.
        if (normalLight > 0 && normalView > 0)
        {
#if defined(TERRAIN_APPEARANCE)
            color += DirectBrdf(normal, view, normalLight, normalView, surface) * SunDirect * (normalLight * shadow);
#else
            color += DirectBrdf(normal, view, normalLight, normalView, groundBaseColor) * SunDirect * (normalLight * shadow);
#endif
        }
    }
    [branch] if (lamps)
    {
#if defined(TERRAIN_APPEARANCE)
        color += LampLight(input.Position.xy, input.ViewDepth, input.Local, normal, geometricNormal, view,
            surface.BaseColorMetallic.rgb, surface.BaseColorMetallic.a, surface.Roughness);
#else
        color += LampLight(input.Position.xy, input.ViewDepth, input.Local, normal, normal, view,
            groundBaseColor, PbrMetallic, PbrRoughness);
#endif
    }
    if (FogColorOpacity.a > 0)
    {
        float amount = FogColorOpacity.a * saturate((input.ViewDepth * FogDepth.z - FogDepth.x) * FogDepth.y);
        // Preserve the fog endpoint even when linear emissive radiance dwarfs the fog color.
        precise float3 blended = color * (1 - amount) + FogColorOpacity.rgb * amount;
        color = blended;
    }
    return float4(color, 1);
}
#else
float4 ShadeTerrainPbr(VertexOutput input, float shadow)
{
    shadow *= CloudSunlight(input.Local);
#if defined(TERRAIN_APPEARANCE)
    shadow *= PlanetSunlight(input.Local, PbrPlanetRadius, SunDirection);
#endif
#if defined(TERRAIN_APPEARANCE)
    float3 normal = UnitOrZero(input.Normal);
    float3 geometricNormal = normal;
    TerrainMaterialRow surface = ReadTerrainSurface(input, normal);
    surface.BaseColorMetallic.rgb = SnowGroundColor(surface.BaseColorMetallic.rgb, input.Local, geometricNormal);
    float3 color = surface.BaseColorMetallic.rgb * (1 - surface.BaseColorMetallic.a) *
        surface.EmissiveOcclusion.a * SunAmbient + surface.EmissiveOcclusion.rgb;
#else
    // Ambient is a diffuse approximation. AO acts here only. The specular
    // lobe comes from the directional light; there is no environment specular input.
    float3 groundBaseColor = SnowGroundColor(PbrBaseColor, input.Local, input.Normal);
    float3 color = groundBaseColor * (1 - PbrMetallic) * PbrOcclusion * SunAmbient +
        float3(PbrEmissiveRed, PbrEmissiveGreen, PbrEmissiveBlue);
    float3 normal = UnitOrZero(input.Normal);
#endif
    float3 view = UnitOrZero(PbrHalfEye - 0.5 * input.Local);
    float normalLight = saturate(dot(normal, SunDirection));
    float normalView = saturate(dot(normal, view));
    // The terrain keeps its two-sided rasterization. Direct reflection uses the hemisphere
    // of the packed normal, while diffuse ambient and emissive remain visible from either side.
#if defined(TERRAIN_APPEARANCE)
    // A perturbed normal cannot expose a back-facing geometric hemisphere to direct light.
    if (normalLight > 0 && normalView > 0 && dot(geometricNormal, SunDirection) > 0 && dot(geometricNormal, view) > 0)
        color += DirectBrdf(normal, view, normalLight, normalView, surface) * SunDirect * (normalLight * shadow);
#else
    if (normalLight > 0 && normalView > 0)
        color += DirectBrdf(normal, view, normalLight, normalView, groundBaseColor) * SunDirect * (normalLight * shadow);
#endif
    [branch] if (LampsShine())
    {
#if defined(TERRAIN_APPEARANCE)
        color += LampLight(input.Position.xy, input.ViewDepth, input.Local, normal, geometricNormal, view,
            surface.BaseColorMetallic.rgb, surface.BaseColorMetallic.a, surface.Roughness);
#else
        color += LampLight(input.Position.xy, input.ViewDepth, input.Local, normal, normal, view,
            groundBaseColor, PbrMetallic, PbrRoughness);
#endif
    }
    if (FogColorOpacity.a > 0)
    {
        float amount = FogColorOpacity.a * saturate((input.ViewDepth * FogDepth.z - FogDepth.x) * FogDepth.y);
        // Preserve the fog endpoint even when linear emissive radiance dwarfs the fog color.
        precise float3 blended = color * (1 - amount) + FogColorOpacity.rgb * amount;
        color = blended;
    }
    return float4(color, 1);
}
#endif

float4 PSPbrTerrain(VertexOutput input) : SV_Target
{
    return ShadeTerrainPbr(input, 1);
}

float4 PSPbrShadowTerrain(VertexOutput input) : SV_Target
{
    return ShadeTerrainPbr(input, ShadowVisibility(input));
}

#else

float4 PSShadow(VertexOutput input) : SV_Target
{
    return Shade(input, ShadowVisibility(input), 1);
}

#if defined(PROP_SHADOWS)
// One gather per map. Leaves and bark hide the coarser edge, and the wide filter of the terrain would cost four.
float ComparePropShadow(Texture2D<float> map, float3 area, float3 local, float3 normal, float normalLight,
    float3 right, float3 up)
{
    if (area.z == 0)
        return 1;
    float texel = 2 / (1024 * area.z);
    local += normal * (texel * sqrt(saturate(1 - normalLight * normalLight)));
    float2 uv = (float2(dot(local, right), dot(local, up)) - area.xy) * area.z * float2(0.5, -0.5) + 0.5;
    float depth = (-dot(local, SunDirection.xyz) - PropShadowStart) * PropShadowInverseDepth;
    if (any(uv < 0) || any(uv >= 1) || depth <= 0)
        return 1;
    // Casters behind all terrain lie at the end of the range, and so does a prop there.
    depth = min(depth, 1);
    float2 pixel = uv * 1024 - 0.5;
    float2 base = floor(pixel);
    float2 weight = pixel - base;
    // A steep plane is cut off, because one texel of such a leaf would span metres of depth.
    float2 depthPerTexel = float2(dot(normal, right), dot(normal, up)) *
        (PropShadowInverseDepth / max(normalLight, 0.2)) * float2(texel, -texel);
    // A tenth of a metre keeps a prop out of its own shadow while its two meshes blend in the map.
    depth -= 0.1 * PropShadowInverseDepth + dot(weight, depthPerTexel);
    return CompareShadowQuad(map, base, depth, depthPerTexel, float4(1 - weight.x, weight.x, 1 - weight.y, weight.y));
}

// The same bands as ShadowVisibility. Props have no normals, so the plane of the triangle replaces them.
float PropShadowVisibility(VertexOutput input)
{
    float3 plane = cross(ddy(input.Local), ddx(input.Local));
    float size = dot(plane, plane);
    float distance = input.ViewDepth;
    if (distance >= 64 || size == 0)
        return 1;
    // Light can pass through a leaf from its other side, so the lit side counts.
    float3 normal = plane * rsqrt(size);
    float normalLight = dot(normal, SunDirection.xyz);
    normal = normalLight < 0 ? -normal : normal;
    normalLight = abs(normalLight);
    // The axes of ShadowBasis.
    float3 right = normalize(cross(abs(SunDirection.y) < 0.95 ? float3(0, 1, 0) : float3(1, 0, 0), -SunDirection.xyz));
    float3 up = cross(-SunDirection.xyz, right);
    float visibility = 1;
    [branch] if (PropNearShadow.z > 0 && (distance < 26 || PropFarShadow.z == 0))
        visibility = ComparePropShadow(NearDepth, PropNearShadow, input.Local, normal, normalLight, right, up);
    [branch] if (PropFarShadow.z > 0 && (distance > 22 || PropNearShadow.z == 0))
    {
        float farVisibility = ComparePropShadow(FarDepth, PropFarShadow, input.Local, normal, normalLight, right, up);
        visibility = PropNearShadow.z > 0 ? lerp(visibility, farVisibility, smoothstep(22, 26, distance)) : farVisibility;
    }
    return lerp(visibility, 1, smoothstep(60, 64, distance));
}
#endif

#if defined(PROP_SURFACE)
// The output of VSPropsMaterial, so textured props need no vertex shader and no position profile of their own.
struct PropSurfaceVertex
{
    float4 Position : SV_Position;
    float4 Color : COLOR;
    float3 Local : TEXCOORD0;
    float3 Normal : NORMAL;
    // Repeats of the texture.
    float2 Uv : TEXCOORD1;
    // Direction of the first coordinate. The fourth lane holds the number of the texture plus one, and 16 times the same for
    // leaves, with the sign of the second direction. Zero names none.
    float4 Tangent : TANGENT;
    float ViewDepth : TEXCOORD2;
};
#if defined(PROP_FADE)
#include "PropFade.hlsli"
#endif

// Tilts the normal and changes the lightness by one texture.
void ApplyPropTexture(uint kind, float4 texel, float strength, float3 surface, float4 tangent, inout VertexOutput output)
{
    float3 value = GroundSigned(texel.rgb) - GroundMean[kind].xyz;
    float2 slope = value.xy * (GroundTone[kind].w * strength);
    float3 second = cross(surface, tangent.xyz) * (tangent.w < 0 ? -1 : 1);
    float3 gradient = tangent.xyz * slope.x + second * slope.y;
    output.Normal = normalize(surface - gradient + surface * dot(gradient, surface));
    output.Color.rgb *= max(0.1, 1 + value.z * strength * GroundTone[kind].rgb);
}

// Rock and bark on props. The color of the vertex stays, as on terrain. Opacity marks leaves. Without a texture of their own they
// keep the plane of their triangle.
float4 PSPropsSurface(PropSurfaceVertex input) : SV_Target
{
#if defined(PROP_FADE)
    ClipPropFade(input.Position.xy, input.Local);
#endif
    VertexOutput output;
    output.Position = input.Position;
    output.Color = input.Color;
    output.ViewDepth = input.ViewDepth;
    output.Normal = 0;
    output.Local = input.Local;
    float2 across = ddx(input.Uv);
    float2 down = ddy(input.Uv);
    uint numbers = (uint)(abs(input.Tangent.w) + 0.5);
    float size = dot(input.Normal, input.Normal);
#if defined(PROP_LEAVES)
    [branch] if (numbers >= 16 && 255 * input.Color.a < 128.5)
    {
        uint leaf = min(numbers / 16, GroundTextures) - 1;
        float4 texel = GroundLayers.SampleGrad(GroundSampler, float3(input.Uv, leaf), across, down);
        clip(255 * texel.a - 127.5);
        // The normals of a whole crown make its light soft. The plane of each small leaf would give noise.
        if (size > 0)
            ApplyPropTexture(leaf, texel, 1, input.Normal * rsqrt(size), input.Tangent, output);
    }
#endif
    numbers &= 15;
    float visibility = 1;
#if defined(PROP_SHADOWS)
    visibility = PropShadowVisibility(output);
#endif
    // One half is 128 of 255 after rounding. It must give exactly zero, because any rest would select the normal of the corner below.
    float wood = saturate((255 * input.Color.a - 128.5) / 126.5);
    [branch] if (wood > 0 && size > 0 && numbers > 0)
    {
        float3 surface = input.Normal * rsqrt(size);
        uint kind = min(numbers, GroundTextures) - 1;
        ApplyPropTexture(kind, GroundLayers.SampleGrad(GroundSampler, float3(input.Uv, kind), across, down), wood, surface, input.Tangent, output);
        // A tilted normal must not collect sunlight on a side that points away from the sun. The lamp at the eye sees no such side.
        if (SunDirection.w < 16)
            visibility *= lerp(1, saturate(8 * dot(surface, SunDirection.xyz)), wood);
    }
    return Shade(output, visibility, 1);
}
#endif

float4 PSMain(VertexOutput input) : SV_Target
{
#if defined(PROP_SHADOWS)
    return Shade(input, PropShadowVisibility(input), 1);
#else
    return Shade(input, 1, 1);
#endif
}

#if defined(PROP_FADE)
#include "PropFade.hlsli"

float4 PSPropsFade(VertexOutput input) : SV_Target
{
    ClipPropFade(input.Position.xy, input.Local);
    return PSMain(input);
}
#endif

float4 SampleMaterial(VertexOutput input)
{
    // Static TEX-02 test route. Planet-canonical mapping belongs to INT-01.
    return MaterialTexture.SampleLevel(MaterialSampler, input.Local.xy + 0.5, 0);
}

float4 PSTexture(VertexOutput input) : SV_Target
{
    return Shade(input, 1, SampleMaterial(input));
}

float4 PSShadowTexture(VertexOutput input) : SV_Target
{
    return Shade(input, ShadowVisibility(input), SampleMaterial(input));
}

#endif

struct PropReference
{
    float3 CellOffset;
    uint Payload;
};
ByteAddressBuffer PropPayloads : register(t2);
StructuredBuffer<PropReference> PropReferences : register(t3);

#include "PropPosition.hlsli"
#if defined(PROP_WIND)
#include "PropWind.hlsli"
#endif

VertexOutput VSProps(float3 position : POSITION, float4 color : COLOR,
#if defined(PROP_WIND)
    uint4 wind : WIND,
#endif
    uint instance : SV_InstanceID)
{
    PropReference reference = PropReferences[instance];
    uint offset = reference.Payload * 32;
    float3 translation = asfloat(PropPayloads.Load3(offset));
    uint2 rotation = PropPayloads.Load2(offset + 12);
    int4 packedRotation = int4((int)(rotation.x << 16) >> 16, (int)rotation.x >> 16,
        (int)(rotation.y << 16) >> 16, (int)rotation.y >> 16);
    precise float4 q = PropPositionQuaternion(packedRotation);
#if defined(PROP_WIND)
    position = PropWindPosition(position, wind, translation, reference.CellOffset, q);
#endif
    precise float3 local = PropPositionLocal(position, asfloat(PropPayloads.Load(offset + 20)), q, translation, reference.CellOffset);
    uint rgba = PropPayloads.Load(offset + 24);
    float4 tint = float4(rgba & 255, (rgba >> 8) & 255, (rgba >> 16) & 255, rgba >> 24) / 255;
    VertexOutput output = VSMain(local, color * tint);
    precise float4 clip = PropPositionClip(local, WorldViewProjection);
    output.Position = clip;
    output.ViewDepth = clip.w;
    return output;
}

#endif // PROP_MATERIALS
