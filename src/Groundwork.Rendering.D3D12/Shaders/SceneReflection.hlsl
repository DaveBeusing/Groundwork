// The scene before its water and its wet ground, prepared for reflections. SceneReflectionImage is the CPU reference. Each group writes all levels
// of 64 x 64 pixels at once, so no level waits for another one.
cbuffer MirrorFrame : register(b0)
{
    int2 Size;
    float DepthOffset;
    float DepthScale;
    // The sky that wet ground already reflects, and the fog in front of it.
    float3 Sky;
    float FogOpacity;
    float FogStart;
    float FogScale;
};
Texture2D<float> SceneDepth : register(t0);
Texture2D<float4> SceneColor : register(t1);
// Each pass binds its own levels, or the marks.
RWTexture2D<float> DepthLevels[6] : register(u0);
RWTexture2D<float4> ColorLevels[6] : register(u0);
RWTexture2D<float> Marks : register(u0);

groupshared float s_depth[32 * 32];
groupshared float4 s_color[32 * 32];

// Over the edge of the image its last pixel repeats. It lies in the same cell, so no cell gets a nearer depth.
int2 Inside(int2 pixel)
{
    return min(pixel, Size - 1);
}

#define NEXT_LEVEL(level) \
    GroupMemoryBarrierWithGroupSync(); \
    if (all((local & ((1u << level) - 1)) == 0)) \
    { \
        uint near = local.y * 32 + local.x, aside = 1u << (level - 1); \
        uint4 cells = uint4(near, near + aside, near + 32 * aside, near + 33 * aside); \
        value = COMBINE; \
        STORE[near] = value; \
        LEVELS[level][id >> level] = value; \
    }

[numthreads(32, 32, 1)]
void MirrorDepthCS(uint2 id : SV_DispatchThreadID, uint2 local : SV_GroupThreadID)
{
    int2 corner = 2 * int2(id);
    float value = min(min(SceneDepth.Load(int3(Inside(corner), 0)), SceneDepth.Load(int3(Inside(corner + int2(1, 0)), 0))),
        min(SceneDepth.Load(int3(Inside(corner + int2(0, 1)), 0)), SceneDepth.Load(int3(Inside(corner + int2(1, 1)), 0))));
    s_depth[local.y * 32 + local.x] = value;
    DepthLevels[0][id] = value;
#define STORE s_depth
#define LEVELS DepthLevels
#define COMBINE min(min(s_depth[cells.x], s_depth[cells.y]), min(s_depth[cells.z], s_depth[cells.w]))
    NEXT_LEVEL(1)
    NEXT_LEVEL(2)
    NEXT_LEVEL(3)
    NEXT_LEVEL(4)
    NEXT_LEVEL(5)
#undef STORE
#undef LEVELS
#undef COMBINE
}

[numthreads(32, 32, 1)]
void MirrorColorCS(uint2 id : SV_DispatchThreadID, uint2 local : SV_GroupThreadID)
{
    float4 value = 0;
    [unroll]
    for (int part = 0; part < 4; part++)
    {
        int3 pixel = int3(Inside(2 * int2(id) + int2(part & 1, part >> 1)), 0);
        float4 scene = SceneColor.Load(pixel);
        float depth = SceneDepth.Load(pixel);
        float3 color = scene.rgb;
        // Wet ground appears without its own reflection of the sky, which something else may hide there.
        [branch]
        if (scene.a <= -1)
            color = max(color - frac(-scene.a) * Sky * (1 - FogOpacity * saturate((DepthOffset / (DepthScale - depth) - FogStart) * FogScale)), 0);
        // The sky comes later. A color without a number would spread over all levels.
        if (depth < 1 && all(isfinite(color)))
            value += float4(color, 1);
    }
    value *= 0.25;
    s_color[local.y * 32 + local.x] = value;
    ColorLevels[0][id] = value;
#define STORE s_color
#define LEVELS ColorLevels
#define COMBINE 0.25 * (s_color[cells.x] + s_color[cells.y] + s_color[cells.z] + s_color[cells.w])
    NEXT_LEVEL(1)
    NEXT_LEVEL(2)
    NEXT_LEVEL(3)
    NEXT_LEVEL(4)
    NEXT_LEVEL(5)
#undef STORE
#undef LEVELS
#undef COMBINE
}

// The pass that changes the scene color cannot read its alpha.
[numthreads(8, 8, 1)]
void MirrorMarkCS(uint2 id : SV_DispatchThreadID)
{
    Marks[id] = SceneColor.Load(int3(id, 0)).a;
}
