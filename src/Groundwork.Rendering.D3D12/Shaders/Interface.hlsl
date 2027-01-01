// Panels, text and icons over the finished image. InterfaceRasterizer is the CPU reference.
cbuffer InterfaceFrame : register(b0)
{
    float2 ToClip;      // two over the extent of the window
    float2 InverseAtlas;
};

// InterfaceInstance in Groundwork.Rendering has the same layout.
struct Quad
{
    float4 Bounds;
    uint2 Pixels;
    uint2 Source;
    uint Color;
    uint EndColor;
    float CornerRadius;
    float Border;
    uint Flags;
    float DistanceRange;
};
StructuredBuffer<Quad> Quads : register(t0);
Texture2D<float4> Atlas : register(t1);
SamplerState LinearClamp : register(s0);

static const uint KindMask = 3, Mask = 2, Gradient = 4, Vertical = 8;

struct InterfaceVertex
{
    float4 Position : SV_Position;
    nointerpolation float4 Bounds : BOUNDS;
    nointerpolation float4 Source : SOURCE;
    nointerpolation float4 Color : COLOR;
    nointerpolation float4 EndColor : ENDCOLOR;
    nointerpolation float3 Shape : SHAPE; // corner radius, border, distance range
    nointerpolation uint Flags : FLAGS;
};

float4 UnpackEdges(uint2 value) { return float4(value.x & 0xffff, value.x >> 16, value.y & 0xffff, value.y >> 16); }

float4 UnpackColor(uint value) { return float4(value & 255, value >> 8 & 255, value >> 16 & 255, value >> 24) / 255.0; }

InterfaceVertex InterfaceVS(uint id : SV_VertexID)
{
    Quad quad = Quads[id / 6];
    uint corner = id % 6;
    bool right = corner == 1 || corner == 2 || corner == 4;
    bool bottom = corner == 2 || corner == 4 || corner == 5;
    float4 pixels = UnpackEdges(quad.Pixels);
    float2 position = float2(right ? pixels.z : pixels.x, bottom ? pixels.w : pixels.y);
    InterfaceVertex vertex;
    vertex.Position = float4(position.x * ToClip.x - 1, 1 - position.y * ToClip.y, 0, 1);
    vertex.Bounds = quad.Bounds;
    vertex.Source = UnpackEdges(quad.Source);
    vertex.Color = UnpackColor(quad.Color);
    vertex.EndColor = UnpackColor(quad.EndColor);
    vertex.Shape = float3(quad.CornerRadius, quad.Border, quad.DistanceRange);
    vertex.Flags = quad.Flags;
    return vertex;
}

// The part of the pixel inside the rectangle. Edges between two pixels are exact.
float Area(float4 bounds, float2 position)
{
    float2 span = saturate(min(position + 0.5, bounds.zw) - max(position - 0.5, bounds.xy));
    return span.x * span.y;
}

float Rounded(float4 bounds, float radius, float2 position)
{
    // Distance of the pixel beyond the center of the nearest corner circle.
    float2 beyond = max(bounds.xy + radius - position, position - (bounds.zw - radius));
    return radius > 0 && beyond.x > 0 && beyond.y > 0 ? saturate(radius + 0.5 - length(beyond)) : Area(bounds, position);
}

float4 InterfacePS(InterfaceVertex input) : SV_Target
{
    float2 position = input.Position.xy;
    float4 bounds = input.Bounds;
    float2 place = (position - bounds.xy) / (bounds.zw - bounds.xy);
    float4 color = input.Color;
    if (input.Flags & Gradient)
        color = lerp(color, input.EndColor, saturate(input.Flags & Vertical ? place.y : place.x));

    float coverage;
    uint kind = input.Flags & KindMask;
    [branch] if (kind == 0)
    {
        float radius = input.Shape.x, border = input.Shape.y;
        coverage = Rounded(bounds, radius, position);
        float4 inner = bounds + float4(border, border, -border, -border);
        if (border > 0 && all(inner.zw > inner.xy))
            coverage = max(0, coverage - Rounded(inner, max(0, radius - border), position));
    }
    else
    {
        // The region bounds the filter, so neighbours in the atlas never show.
        float2 texel = clamp(lerp(input.Source.xy, input.Source.zw, place), input.Source.xy + 0.5, input.Source.zw - 0.5);
        float4 field = Atlas.SampleLevel(LinearClamp, texel * InverseAtlas, 0);
        float median = max(min(field.r, field.g), min(max(field.r, field.g), field.b));
        coverage = (kind == Mask ? field.a : saturate((median - 0.5) * input.Shape.z + 0.5)) * Area(bounds, position);
    }
    return color * coverage;
}
