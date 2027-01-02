#include "DirectBrdf.hlsli"
#include "PropPosition.hlsli"
#include "CloudShadow.hlsli"
#if defined(PROP_WIND)
#include "PropWind.hlsli"
#endif
#define LAMP_BRDF
#include "Lamps.hlsli"
#include "PlanetLight.hlsli"

cbuffer PropFrame : register(b0)
{
    row_major float4x4 WorldViewProjection;
    float4 Tint;
    float4 FogColorOpacity;
    float4 FogDepth;
    float4 SunDirection;
    float4 SunDirect;
    float4 SunAmbient;
    float3 HalfEye;
    uint MaterialRow;
#if defined(PROP_FADE)
    float3 PropFadeEye;
    float PropFadeProgress;
    float PropFadeBegin;
    float PropFadeInverseLength;
    float PropFadeLower;
    float PropFadeUpper;
#endif
};

#if defined(PROP_FADE)
#include "PropFade.hlsli"
#endif

static const uint PropMaterialCapacity = 32;
static const uint PropTextureCapacity = 32;
struct PropMaterialRow
{
    float4 BaseColorMetallic;
    float4 EmissiveOcclusion;
    float Roughness;
    float NormalStrength;
    uint MaterialId;
    uint RoughnessInNormalAlpha;
    uint4 TextureSlots;
    uint EmissiveSlot;
    uint OcclusionSlot;
    float OcclusionStrength;
    uint AlphaMaskBits;
};
cbuffer PropAppearance : register(b1)
{
    uint PropMaterialCount;
    uint PropBumpLightRows; // one bit for each row
    uint2 PropMaterialPadding;
    PropMaterialRow MissingPropMaterial;
    PropMaterialRow PropMaterials[PropMaterialCapacity];
};
Texture2D<float4> PropMaps[PropTextureCapacity] : register(t4);
SamplerState PropSampler : register(s1);
struct PropReference
{
    float3 CellOffset;
    uint Payload;
};
ByteAddressBuffer PropPayloads : register(t2);
StructuredBuffer<PropReference> PropReferences : register(t3);

struct PropMaterialVertex
{
    float4 Position : SV_Position;
    float4 Color : COLOR;
    float3 Local : TEXCOORD0;
    float3 Normal : NORMAL;
    float2 Uv : TEXCOORD1;
    float4 Tangent : TANGENT;
    float ViewDepth : TEXCOORD2;
};
float3 PropUnit(float3 value)
{
    float scale = max(max(abs(value.x), abs(value.y)), abs(value.z));
    return scale == 0 ? 0 : normalize(value / scale);
}
float3 PropRotate(float3 value, float4 q)
{
    float3 crossTerm = 2 * cross(q.xyz, value);
    return value + q.w * crossTerm + cross(q.xyz, crossTerm);
}
PropMaterialVertex VSPropsMaterial(float3 position : POSITION, float4 color : COLOR,
    float3 normal : NORMAL, float2 uv : TEXCOORD0, float4 tangent : TANGENT,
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
    // The normals stay as they are at rest, because the wind turns most parts only a little.
    position = PropWindPosition(position, wind, translation, reference.CellOffset, q);
#endif
    uint rgba = PropPayloads.Load(offset + 24);
    float4 tint = float4(rgba & 255, (rgba >> 8) & 255, (rgba >> 16) & 255, rgba >> 24) / 255;
    PropMaterialVertex output;
    precise float3 local = PropPositionLocal(position, asfloat(PropPayloads.Load(offset + 20)), q, translation, reference.CellOffset);
    output.Local = local;
    precise float4 clip = PropPositionClip(local, WorldViewProjection);
    output.Position = clip;
    output.ViewDepth = output.Position.w;
    output.Color = color * tint * Tint;
    output.Normal = PropRotate(normal, q);
    output.Tangent = float4(PropRotate(tangent.xyz, q), tangent.w);
    output.Uv = uv;
    return output;
}
float4 PSPropsMaterial(PropMaterialVertex input) : SV_Target
{
#if defined(PROP_FADE)
    ClipPropFade(input.Position.xy, input.Local);
#endif
    PropMaterialRow surface = MissingPropMaterial;
    if (MaterialRow < min(PropMaterialCount, PropMaterialCapacity))
        surface = PropMaterials[MaterialRow];
    float3 baseColor = surface.BaseColorMetallic.rgb;
    float metallic = surface.BaseColorMetallic.a;
    float roughness = surface.Roughness;
    float3 emissive = surface.EmissiveOcclusion.rgb;
    float occlusion = surface.EmissiveOcclusion.a;
    float4 baseSample = 1;
    if (surface.TextureSlots.x < PropTextureCapacity)
        baseSample = PropMaps[surface.TextureSlots.x].SampleLevel(PropSampler, input.Uv, 0);
    if ((surface.AlphaMaskBits & 0x80000000u) != 0)
        clip(baseSample.a - asfloat(surface.AlphaMaskBits & 0x7fffffffu));
    baseColor *= baseSample.rgb;
    if (surface.TextureSlots.w < PropTextureCapacity)
        metallic *= PropMaps[surface.TextureSlots.w].SampleLevel(PropSampler, input.Uv, 0).r;
    if (surface.EmissiveSlot < PropTextureCapacity)
        emissive *= PropMaps[surface.EmissiveSlot].SampleLevel(PropSampler, input.Uv, 0).rgb;
    if (surface.OcclusionSlot < PropTextureCapacity)
        occlusion *= lerp(1, PropMaps[surface.OcclusionSlot].SampleLevel(PropSampler, input.Uv, 0).r,
            surface.OcclusionStrength);
    float3 normal = PropUnit(input.Normal);
    float3 geometricNormal = normal;
    if (surface.TextureSlots.y < PropTextureCapacity)
    {
        float4 mapped = PropMaps[surface.TextureSlots.y].SampleLevel(PropSampler, input.Uv, 0);
        if (surface.RoughnessInNormalAlpha != 0)
            roughness *= mapped.a;
        if (surface.NormalStrength > 0)
        {
            float3 tangent = PropUnit(input.Tangent.xyz - normal * dot(normal, input.Tangent.xyz));
            float3 bitangent = input.Tangent.w * cross(normal, tangent);
            float3 tangentNormal = PropUnit(float3((mapped.xy * 2 - 1) * surface.NormalStrength, mapped.z * 2 - 1));
            normal = PropUnit(tangentNormal.x * tangent + tangentNormal.y * bitangent + tangentNormal.z * normal);
        }
    }
    if (surface.RoughnessInNormalAlpha == 0 && surface.TextureSlots.z < PropTextureCapacity)
        roughness *= PropMaps[surface.TextureSlots.z].SampleLevel(PropSampler, input.Uv, 0).r;
    baseColor *= input.Color.rgb;
    float3 color = baseColor * (1 - metallic) * occlusion * (SunAmbient.rgb + PlanetLight(normal)) + emissive;
    float3 view = PropUnit(HalfEye - 0.5 * input.Local);
    float normalLight = saturate(dot(normal, SunDirection.xyz));
    float normalView = saturate(dot(normal, view));
    if (normalLight > 0 && normalView > 0 && dot(geometricNormal, SunDirection.xyz) > 0 && dot(geometricNormal, view) > 0)
        color += EvaluateDirectBrdf(normal, view, normalLight, normalView, baseColor, metallic, roughness,
            SunDirection.xyz) * SunDirect.rgb * (normalLight * CloudSunlight(input.Local));
    [branch] if (LampsShine())
        color += LampLight(input.Position.xy, input.ViewDepth, input.Local, normal, geometricNormal, view,
            baseColor, metallic, roughness);
    if (FogColorOpacity.a > 0)
    {
        float amount = FogColorOpacity.a * saturate((input.ViewDepth * FogDepth.z - FogDepth.x) * FogDepth.y);
        precise float3 blended = color * (1 - amount) + FogColorOpacity.rgb * amount;
        color = blended;
    }
    return float4(color, input.Color.a);
}

// Separate opt-in entry keeps the legacy pixel shader body and sampler unchanged.
float4 PSPropsMaterialMipTail(PropMaterialVertex input) : SV_Target
{
    // Derivatives must be evaluated before any material branch or alpha discard.
    float2 uvDx = ddx(input.Uv);
    float2 uvDy = ddy(input.Uv);
#if defined(PROP_FADE)
    ClipPropFade(input.Position.xy, input.Local);
#endif
    PropMaterialRow surface = MissingPropMaterial;
    if (MaterialRow < min(PropMaterialCount, PropMaterialCapacity))
        surface = PropMaterials[MaterialRow];
    float3 baseColor = surface.BaseColorMetallic.rgb;
    float metallic = surface.BaseColorMetallic.a;
    float roughness = surface.Roughness;
    float3 emissive = surface.EmissiveOcclusion.rgb;
    float occlusion = surface.EmissiveOcclusion.a;
    float4 baseSample = 1;
    if (surface.TextureSlots.x < PropTextureCapacity)
        baseSample = PropMaps[surface.TextureSlots.x].SampleGrad(PropSampler, input.Uv, uvDx, uvDy);
    if ((surface.AlphaMaskBits & 0x80000000u) != 0)
        clip(baseSample.a - asfloat(surface.AlphaMaskBits & 0x7fffffffu));
    baseColor *= baseSample.rgb;
    if (surface.TextureSlots.w < PropTextureCapacity)
        metallic *= PropMaps[surface.TextureSlots.w].SampleGrad(PropSampler, input.Uv, uvDx, uvDy).r;
    if (surface.EmissiveSlot < PropTextureCapacity)
        emissive *= PropMaps[surface.EmissiveSlot].SampleGrad(PropSampler, input.Uv, uvDx, uvDy).rgb;
    if (surface.OcclusionSlot < PropTextureCapacity)
        occlusion *= lerp(1, PropMaps[surface.OcclusionSlot].SampleGrad(PropSampler, input.Uv, uvDx, uvDy).r,
            surface.OcclusionStrength);
    float3 normal = PropUnit(input.Normal);
    float3 geometricNormal = normal;
    if (surface.TextureSlots.y < PropTextureCapacity)
    {
        float4 mapped = PropMaps[surface.TextureSlots.y].SampleGrad(PropSampler, input.Uv, uvDx, uvDy);
        if (surface.RoughnessInNormalAlpha != 0)
            roughness *= mapped.a;
        if (surface.NormalStrength > 0)
        {
            float3 tangent = PropUnit(input.Tangent.xyz - normal * dot(normal, input.Tangent.xyz));
            float3 bitangent = input.Tangent.w * cross(normal, tangent);
            float3 tangentNormal = PropUnit(float3((mapped.xy * 2 - 1) * surface.NormalStrength, mapped.z * 2 - 1));
            normal = PropUnit(tangentNormal.x * tangent + tangentNormal.y * bitangent + tangentNormal.z * normal);
        }
    }
    // Roughness without the bumps that this mip lost.
    float fine = roughness;
    if (surface.RoughnessInNormalAlpha == 0 && surface.TextureSlots.z < PropTextureCapacity)
    {
        float2 rough = PropMaps[surface.TextureSlots.z].SampleGrad(PropSampler, input.Uv, uvDx, uvDy).rg;
        roughness *= rough.r;
        fine *= rough.g;
    }
    bool bumpy = MaterialRow < min(PropMaterialCount, PropMaterialCapacity) && (PropBumpLightRows >> MaterialRow & 1) != 0 && fine < roughness;
    baseColor *= input.Color.rgb;
    float3 color = baseColor * (1 - metallic) * occlusion * (SunAmbient.rgb + PlanetLight(normal)) + emissive;
    float3 view = PropUnit(HalfEye - 0.5 * input.Local);
    float normalLight = saturate(dot(normal, SunDirection.xyz));
    float normalView = saturate(dot(normal, view));
    [branch] if (bumpy)
    {
        if (dot(geometricNormal, SunDirection.xyz) > 0 && dot(geometricNormal, view) > 0)
            color += EvaluateBumpLight(normal, view, baseColor, metallic, roughness, fine, SunDirection.xyz) *
                SunDirect.rgb * CloudSunlight(input.Local);
    }
    else if (normalLight > 0 && normalView > 0 && dot(geometricNormal, SunDirection.xyz) > 0 && dot(geometricNormal, view) > 0)
        color += EvaluateDirectBrdf(normal, view, normalLight, normalView, baseColor, metallic, roughness,
            SunDirection.xyz) * SunDirect.rgb * (normalLight * CloudSunlight(input.Local));
    [branch] if (LampsShine())
        color += LampLight(input.Position.xy, input.ViewDepth, input.Local, normal, geometricNormal, view,
            baseColor, metallic, roughness);
    if (FogColorOpacity.a > 0)
    {
        float amount = FogColorOpacity.a * saturate((input.ViewDepth * FogDepth.z - FogDepth.x) * FogDepth.y);
        precise float3 blended = color * (1 - amount) + FogColorOpacity.rgb * amount;
        color = blended;
    }
    return float4(color, input.Color.a);
}
