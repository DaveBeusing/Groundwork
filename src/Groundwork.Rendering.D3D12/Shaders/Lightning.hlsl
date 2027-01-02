// Bolts, and the light of their flashes on the ground. LightningBolt is the CPU reference.
struct LightningPoint
{
    float3 Place;
    float Width;
    float3 Along;
    float Light;
};
struct LightningGlow
{
    float3 Middle;
    float SquaredReach;
    float3 Light;
    float Unused;
};
cbuffer LightningFrame : register(b0)
{
    float4x4 ToClip;
    float3 Right;
    float NearTimesFar;
    float3 Rise;
    float Far;
    float3 Forward;
    float DepthRange;
    float2 Size;
    // Size of a pixel at a distance of one.
    float PixelTangent;
    uint GlowCount;
    float3 SunDirection;
    // How far a place moves with one step of the depth, for the square of its distance.
    float DepthStep;
    float3 SunDirect;
    float FogStart;
    float3 SunAmbient;
    float FogScale;
    float3 Up;
    float FogOpacity;
    LightningGlow Glows[4];
};
cbuffer LightningDraw : register(b1)
{
    float3 Radiance;
    uint First;
};
StructuredBuffer<LightningPoint> Points : register(t0);
Texture2D<float> SceneDepth : register(t1);

static const float MaximumGain = 1000;
// The ribbon is wider than the channel and leaves room for a faint glow.
static const float Halo = 6;

struct BoltVertex
{
    float4 Position : SV_Position;
    float Across : TEXCOORD0;
    float Depth : TEXCOORD1;
    float Light : TEXCOORD3;
};

// One quad for each pair of corners. Neighbours share their side, so the joints neither gap nor overlap.
BoltVertex BoltVS(uint corner : SV_VertexID, uint instance : SV_InstanceID)
{
    BoltVertex vertex = (BoltVertex)0;
    LightningPoint start = Points[First + instance];
    if (start.Light < 0)
        return vertex;
    LightningPoint here = start;
    if ((corner & 1) != 0)
        here = Points[First + instance + 1];
    float side = (corner & 2) != 0 ? 1 : -1;
    float depth = dot(here.Place, Forward);
    float width = max(here.Width, 1.5 * PixelTangent * max(depth, 0));
    float3 across = cross(here.Place, here.Along);
    across /= max(length(across), 1e-6);
    vertex.Position = mul(float4(here.Place + across * (side * 0.5 * Halo * width), 1), ToClip);
    // A bolt can strike beyond the far plane, and nothing else reads this value.
    vertex.Position.z = 0.5 * vertex.Position.w;
    vertex.Across = side;
    vertex.Depth = depth;
    vertex.Light = abs(here.Light) * here.Width / width;
    return vertex;
}

float Distance(float depth)
{
    return NearTimesFar / (Far - depth * DepthRange);
}

float4 BoltPS(BoltVertex input) : SV_Target
{
    float depth = SceneDepth.Load(int3(input.Position.xy, 0));
    // The bolt ends in the ground, which may hide its last centimetres.
    if (depth < 1 && Distance(depth) < input.Depth - 0.5)
        discard;
    float place = input.Across * Halo;
    float glow = 1 - input.Across * input.Across;
    float fog = FogOpacity * saturate((input.Depth - FogStart) * FogScale);
    return float4(Radiance * (input.Light * (1 - fog) * (exp(-place * place) + 0.02 * glow * glow)), 0);
}

float4 GlowVS(uint id : SV_VertexID) : SV_Position
{
    return float4(id == 1 ? 3 : -1, id == 2 ? 3 : -1, 0, 1);
}

float3 Place(int2 pixel, out float depth)
{
    depth = SceneDepth.Load(int3(clamp(pixel, 0, (int2)Size - 1), 0));
    float2 image = (pixel + 0.5) / Size * float2(2, -2) + float2(-1, 1);
    return (Forward + Right * image.x + Rise * image.y) * (depth < 1 ? Distance(depth) : 1e8);
}

// The shorter of the two ways to the neighbours stays on the same surface at an edge.
float3 Slope(float3 middle, float3 before, float3 after)
{
    float3 back = middle - before;
    float3 ahead = after - middle;
    return dot(back, back) < dot(ahead, ahead) ? back : ahead;
}

// The blending multiplies the image with this, plus one.
float4 Glow(float4 position)
{
    int2 pixel = (int2)position.xy;
    float depth;
    float other;
    float3 place = Place(pixel, depth);
    if (depth >= 1)
        discard;
    float3 across = Slope(place, Place(pixel - int2(1, 0), other), Place(pixel + int2(1, 0), other));
    float3 down = Slope(place, Place(pixel - int2(0, 1), other), Place(pixel + int2(0, 1), other));
    float3 normal = cross(down, across);
    float size = length(normal);
    normal = size > 0 ? normal / size : Up;
    normal *= dot(normal, place) > 0 ? -1 : 1;
    // Far away the steps of the depth are larger than a pixel, and the surface counts as level.
    float away = dot(place, Forward);
    float rough = DepthStep * away * away / max(PixelTangent * away, 1e-6);
    normal = normalize(lerp(normal, Up, saturate(8 * rough)) + 1e-5 * Up);
    float3 light = 0;
    [loop] for (uint index = 0; index < GlowCount; index++)
    {
        LightningGlow glow = Glows[index];
        float3 toward = glow.Middle - place;
        float squared = dot(toward, toward);
        float direct = max(dot(normal, toward), 0) / sqrt(max(squared, 1e-6));
        light += glow.Light * (glow.SquaredReach / (glow.SquaredReach + squared) * (0.75 * direct + 0.25 * (0.5 + 0.5 * dot(normal, Up))));
    }
    float3 before = SunDirect * max(dot(normal, SunDirection), 0) + SunAmbient;
    return float4(min(light / max(before, 1e-4), MaximumGain), 0);
}

#if defined(LIGHTNING_BOTH)
struct GlowImages
{
    float4 First : SV_Target0;
    float4 Second : SV_Target1;
};
GlowImages GlowPS(float4 position : SV_Position)
{
    GlowImages images;
    images.First = images.Second = Glow(position);
    return images;
}
#else
float4 GlowPS(float4 position : SV_Position) : SV_Target { return Glow(position); }
#endif
