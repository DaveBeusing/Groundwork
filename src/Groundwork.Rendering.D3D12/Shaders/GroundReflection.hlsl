// What wet ground reflects: the scene, and the one color of the sky where the scene ends. SceneReflectionImage is the CPU
// reference and explains the steps.
#include "SceneReflection.hlsli"

cbuffer GroundReflection : register(b0)
{
    float2 Edge;
    float DepthOffset;
    float DepthScale;
    // The vertical axis and all others here are those of the camera.
    float3 Up;
    float Near;
    float3 Sky;
    // One where the image in the pyramid holds the fog already.
    float SceneFog;
    float3 Fog;
    // One where the target holds the fog already. Otherwise a later pass adds it.
    float TargetFog;
    int2 Size;
    float FogOpacity;
    float FogStart;
    float FogScale;
};
Texture2D<float> SceneDepth : register(t0);
Texture2D<float> MirrorDepth : register(t1);
Texture2D<float4> MirrorColor : register(t2);
Texture2D<float> Marks : register(t3);
SamplerState MirrorFilter : register(s0);

static const float SoilRoughness = 0.45;
static const float PuddleRoughness = 0.08;
static const float FaintShare = 0.02;
static const float ClearShare = 0.05;

struct GroundVertex
{
    float4 Position : SV_Position;
    float2 Screen : TEXCOORD0;
};

float InverseDepth(int2 pixel)
{
    float depth = SceneDepth.Load(int3(clamp(pixel, 0, Size - 1), 0));
    return depth < 1 ? (DepthScale - depth) / DepthOffset : 0;
}

// The side that bends less belongs to the same surface.
float InverseSlope(float middle, int2 pixel, int2 aside)
{
    float before = middle - InverseDepth(pixel - aside), after = InverseDepth(pixel + aside) - middle;
    return abs(before) < abs(after) ? before : after;
}

float FogAt(float viewDepth)
{
    return FogOpacity * saturate((viewDepth - FogStart) * FogScale);
}

// The blend adds the color and replaces the mark. The ground holds no part of this light yet.
float4 GroundReflectionPS(GroundVertex input) : SV_Target
{
    int2 pixel = int2(input.Position.xy);
    float mark = Marks.Load(int3(pixel, 0));
    if (!(mark <= -1))
        discard;
    float share = frac(-mark);
    float middle = InverseDepth(pixel);
    float near = FogAt(1 / middle);
    float4 sky = float4(Sky * (share * (TargetFog != 0 ? 1 - near : 1)), 1);
    // Almost all light of such ground is its own.
    [branch]
    if (share <= FaintShare)
        return sky;
    float puddle = (floor(-mark) - 1) / 3;
    MirrorView view;
    view.Edge = Edge;
    view.DepthOffset = DepthOffset;
    view.DepthScale = DepthScale;
    view.Near = Near;
    view.Size = Size;
    float2 place = float2(0.5 + 0.5 * input.Screen.x, 0.5 - 0.5 * input.Screen.y) * Size;
    float3 ray = MirrorRay(view, place);
    float3 origin = ray / middle;
    // On a plane 1 / view depth is linear over the image, so its slope gives the normal.
    float2 slope = float2(InverseSlope(middle, pixel, int2(1, 0)), -InverseSlope(middle, pixel, int2(0, 1))) * Size / (2 * Edge);
    float3 normal = normalize(lerp(normalize(float3(-slope, dot(slope, ray.xy) - middle)), Up, puddle));
    float3 direction = normalize(ray);
    // On a slope a level puddle can turn its back to the eye.
    float3 reflected = normalize(RaiseMirrorRay(reflect(direction, normal), normal));
    MirrorHit hit = TraceMirror(view, SceneDepth, MirrorDepth, place, origin, reflected, normal, Up);
    [branch]
    if (hit.Weight == 0)
        return sky;
    float rough = lerp(SoilRoughness, PuddleRoughness, puddle);
    float4 color = ReadMirror(view, MirrorColor, MirrorFilter, hit, origin, normal, max(-dot(direction, normal), 0), rough * rough * rough * rough);
    float whole = FogAt(hit.ViewDepth);
    // The reflected scene has the fog of its whole way. A later pass knows the way to the ground alone.
    if (SceneFog == 0)
        color.rgb = lerp(color.rgb, Fog * color.a, TargetFog != 0 ? whole : max(whole - near, 0) / max(1 - near, 0.001));
    float3 replaced = TargetFog != 0 ? lerp(Sky, Fog, near) : Sky;
    return sky + float4((color.rgb - color.a * replaced) * (share * smoothstep(FaintShare, ClearShare, share)), 0);
}
