// Rain between the clouds and the ground. RainStreaks is the CPU reference for the placement.
cbuffer RainFrame : register(b0)
{
    float4x4 ToClip;
    float3 Light;
    float PixelTangent;
    float4 Offset[2];
    float4 Fall[2];
    float3 Eye;
    float FramePadding;
    int2 GroundMinimum;
    int2 GroundPadding;
    uint4 Ground[72];
};
cbuffer RainDraw : register(b1)
{
    uint Volume;
    float Count;
};

struct RainShape
{
    float Size;
    float Streak;
    float Width;
    float4 Fade;
};
static const RainShape Shapes[2] = { { 8, 0.4, 0.004, { 0.3, 0.8, 3, 4 } }, { 24, 0.9, 0.012, { 3, 4, 9, 11 } } };
static const float Opacity = 0.3;
static const uint GroundWidth = 24;
static const uint Covered = 0xffff;

struct RainVertex
{
    float4 Position : SV_Position;
    float Along : TEXCOORD0;
    nointerpolation float4 Color : COLOR0;
};

uint3 Hash(uint3 v)
{
    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    v ^= v >> 16;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    return v;
}

float Smooth(float low, float high, float value)
{
    float t = saturate((value - low) / (high - low));
    return t * t * (3 - 2 * t);
}

RainVertex RainVS(uint id : SV_VertexID)
{
    RainVertex vertex;
    vertex.Position = 0;
    vertex.Along = 0;
    vertex.Color = 0;
    uint index = id / 6;
    uint corner = id % 6;
    RainShape shape = Shapes[Volume];
    uint3 hash = Hash(uint3(index, Volume, 0x5261696e));
    float3 position = (float3)(hash >> 8) * (1.0 / 16777216) - float3(Offset[Volume].xy, Fall[Volume][hash.x & 3]);
    position = (position - floor(position)) * shape.Size - shape.Size / 2;
    float distance = length(position);
    float opacity = Opacity * Smooth(shape.Fade.x, shape.Fade.y, distance) * (1 - Smooth(shape.Fade.z, shape.Fade.w, distance)) *
        saturate((Count - index) / max(Count / 16, 1));
    int2 cell = int2(floor(Eye.xy + position.xy)) - GroundMinimum;
    // All corners of an invisible streak meet in one point, so it covers no pixel.
    if (!(opacity > 0) || any(cell < 0) || any(cell >= (int)GroundWidth))
        return vertex;
    uint column = (uint)cell.y * GroundWidth + (uint)cell.x;
    uint top = Ground[column >> 3][(column >> 1) & 3] >> ((column & 1) * 16) & 0xffff;
    if (top == Covered)
        return vertex;
    float low = position.z;
    float high = position.z + shape.Streak;
    if (top != 0)
        low = max(low, (float)(top - 1) / 100 - 256 - Eye.z);
    if (low >= high)
        return vertex;

    bool upper = corner == 1 || corner == 2 || corner == 4;
    bool right = corner == 2 || corner == 4 || corner == 5;
    float3 at = float3(position.xy, upper ? high : low);
    // The quad turns about the fall line towards the camera.
    float2 side = float2(-position.y, position.x);
    side /= max(length(side), 1e-4);
    float4 middle = mul(float4(at, 1), ToClip);
    // At least one pixel wide. The lower opacity keeps the light of the thin streak.
    float width = max(shape.Width, PixelTangent * middle.w);
    at.xy += side * (right ? 0.5 : -0.5) * width;
    vertex.Position = mul(float4(at, 1), ToClip);
    vertex.Along = (at.z - position.z) / shape.Streak;
    vertex.Color = float4(Light, 1) * (opacity * shape.Width / width);
    return vertex;
}

float4 RainPS(RainVertex input) : SV_Target
{
    float edge = 2 * input.Along - 1;
    return input.Color * (1 - edge * edge);
}
