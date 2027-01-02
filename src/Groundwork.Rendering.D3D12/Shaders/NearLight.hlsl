// Light between near surfaces, from the depth and the color of the scene. The class NearLightPass is the CPU twin and explains
// the steps. Places and directions are in the axes of the camera: right, up and along the view.
cbuffer NearLightFrame : register(b0)
{
    float2 Ray;
    float DepthOffset;
    float DepthScale;
    float3 Sun;
    float Strength;
    float3 Ambient;
    float Radius;
    float3 Direct;
    float Thickness;
    float RadiusPixels;
    float MaximumPixels;
    float FogStart;
    float FogScale;
    float FogOpacity;
    int2 Size;
    float EyeRange;
    float4 ShadowX;
    float4 ShadowY;
    float4 ShadowZ;
    float4 NearArea;
    float4 FarArea;
};
Texture2D<float> SceneDepth : register(t0);
Texture2D<float4> SceneColor : register(t1);
Texture2D<float> NearShadow : register(t2);
Texture2D<float> FarShadow : register(t3);
Texture2D<float4> Factors : register(t4); // And the view depth they belong to.
SamplerState Nearest : register(s0);

static const int Steps = 8;
static const float FadeStart = 40;
static const float FadeEnd = 80;
static const float MostLight = 8;
static const float EdgeMeters = 0.05;
static const float EdgePerMeter = 0.02;
static const float FarthestDepth = 1e4; // A target with 16 bits holds this.
static const float OtherDepth = 0.01; // Weight of a value at another depth. It counts only without one at the same depth.
static const float Pi = 3.14159265;
static const uint Pattern[16] = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };

float ViewDepth(float depth)
{
    return depth < 1 ? DepthOffset / (DepthScale - depth) : 1e6;
}

float3 Position(float2 pixel, float depth)
{
    return float3((2 * pixel / Size - 1) * float2(1, -1) * Ray, 1) * ViewDepth(depth);
}

float3 Pixel(int2 pixel)
{
    pixel = clamp(pixel, 0, Size - 1);
    return Position(pixel + 0.5, SceneDepth.Load(int3(pixel, 0)));
}

// Outside of the image lies the edge pixel again. Its difference is zero in every axis and says nothing.
float3 Nearer(float3 first, float3 second)
{
    return !any(second) || (any(first) && abs(first.z) < abs(second.z)) ? first : second;
}

// A direction by the cosine around the normal. After Duff and others, "Building an Orthonormal Basis, Revisited" (2017).
float3 ByCosine(float3 normal, float first, float second)
{
    float sine, cosine;
    sincos(2 * Pi * second, sine, cosine);
    float flat = sqrt(first);
    float side = normal.z < 0 ? -1 : 1;
    float a = -1 / (side + normal.z);
    float b = normal.x * normal.y * a;
    return flat * cosine * float3(1 + side * normal.x * normal.x * a, side * b, -side * normal.x) +
        flat * sine * float3(b, side + normal.y * normal.y * a, -normal.y) + sqrt(1 - first) * normal;
}

struct Slice
{
    float3 ToEye;
    float3 Aside;
    float Sine; // Of the angle between the eye and the normal.
    float Cosine;
    float First;
    float InverseAll;
};

// u and v are the cosine and the sine of the angle from the eye.
float Part(float u, float v, float angle, float sine, float cosine)
{
    return 0.5 * sign(angle) * (v * (v * cosine - u * sine) + angle * sine);
}

// Share of the light of the slice that comes from below a way.
float Share(Slice slice, float3 way)
{
    float2 flat = float2(dot(way, slice.ToEye), dot(way, slice.Aside));
    flat /= max(length(flat), 1e-20);
    if (flat.x * slice.Cosine + flat.y * slice.Sine <= 0)
        return flat.y > 0 ? 1 : 0;
    return saturate((Part(flat.x, flat.y, atan2(flat.y, flat.x), slice.Sine, slice.Cosine) - slice.First) * slice.InverseAll);
}

uint Below(float share, float chance)
{
    uint count = (uint)clamp(ceil(share * 32 - chance), 0, 32);
    return count >= 32 ? 0xffffffff : (1u << count) - 1;
}

float MapLight(Texture2D<float> map, float4 area, float3 middle, float3 normal)
{
    // The surface may bend within a texel, so the place moves off it by that much.
    float4 place = float4(middle + normal * (3 / (1024 * area.z)), 1);
    float2 at = (float2(dot(place, ShadowX), dot(place, ShadowY)) - area.xy) * area.z * float2(0.5, -0.5) + 0.5;
    float depth = dot(place, ShadowZ);
    [branch] if (any(at < 0) || any(at >= 1) || depth <= 0 || depth >= 1)
        return 1;
    return map.Load(int3(at * 1024, 0)) >= depth - 0.03 * length(ShadowZ.xyz) ? 1 : 0;
}

// One texel is enough: the mean over the pattern follows.
float SunlightAt(float3 middle, float3 normal)
{
    [branch] if (middle.z >= 64)
        return 1;
    [branch] if (NearArea.w > 0 && (middle.z < 24 || FarArea.w == 0))
        return MapLight(NearShadow, NearArea, middle, normal);
    [branch] if (FarArea.w > 0)
        return MapLight(FarShadow, FarArea, middle, normal);
    return 1;
}

// The target has half the width and height. Each value belongs to the upper left pixel of its four.
float4 NearLightPS(float4 position : SV_Position) : SV_Target
{
    int2 target = int2(position.xy);
    int2 pixel = 2 * target;
    float2 center = pixel + 0.5;
    float start = SceneDepth.Load(int3(pixel, 0));
    float3 middle = Position(center, start);
    if (!(middle.z < FadeEnd))
        return float4(1, 1, 1, min(middle.z, FarthestDepth));
    float3 across = Nearer(Pixel(pixel + int2(1, 0)) - middle, middle - Pixel(pixel - int2(1, 0)));
    float3 down = Nearer(Pixel(pixel + int2(0, 1)) - middle, middle - Pixel(pixel - int2(0, 1)));
    float3 normal = cross(across, down);
    normal *= (dot(normal, middle) > 0 ? -1 : 1) / max(length(normal), 1e-20);

    uint index = Pattern[(target.y & 3) * 4 + (target.x & 3)];
    float3 chance = (float3(index, reversebits(index) >> 28, index * 5 & 15) + 0.5) / 16;
    Slice slice;
    slice.ToEye = -normalize(middle);
    float3 direction = ByCosine(normal, chance.x, chance.y);
    slice.Aside = direction - slice.ToEye * dot(direction, slice.ToEye);
    slice.Aside /= max(length(slice.Aside), 1e-6);
    float2 leaning = float2(max(dot(normal, slice.ToEye), 0), dot(normal, slice.Aside));
    float lean = atan2(leaning.y, leaning.x);
    leaning /= max(length(leaning), 1e-6);
    slice.Cosine = leaning.x;
    slice.Sine = leaning.y;
    slice.First = Part(slice.Sine, -slice.Cosine, lean - Pi / 2, slice.Sine, slice.Cosine);
    slice.InverseAll = 1 / (Part(-slice.Sine, slice.Cosine, lean + Pi / 2, slice.Sine, slice.Cosine) - slice.First);

    // Where the slice lies in the image.
    float3 ahead = middle + slice.Aside * (0.001 * middle.z);
    float2 flat = (ahead.xy / (ahead.z * Ray) * float2(1, -1) + 1) * 0.5 * Size - center;
    flat /= max(length(flat), 1e-20);
    float pixels = min(RadiusPixels / middle.z, MaximumPixels);
    uint mask = 0;
    float3 light = 0;
    [loop] for (int side = -1; side <= 1; side += 2)
    {
        float before = -1;
        float beforeDepth = 0;
        [loop] for (int number = 0; number < Steps; number++)
        {
            float share = (number + chance.z) / Steps;
            float2 at = center + flat * (side * max(share * share * pixels, 1.5));
            if (any(at < 0) || any(at >= Size))
                break;
            float2 corner = clamp(at - 0.5, 0, Size - 1.001);
            float2 first = floor(corner);
            float2 weight = corner - first;
            // Left and right above, then left and right below.
            float4 four = SceneDepth.GatherRed(Nearest, (first + 1) / Size).wzxy;
            float nearest = min(min(four.x, four.y), min(four.z, four.w));
            float farthest = max(max(four.x, four.y), max(four.z, four.w));
            bool whole = farthest < 1 && ViewDepth(farthest) < 1.1 * ViewDepth(nearest);
            float2 rows = whole ? lerp(four.xz, four.yw, weight.x) : weight.x < 0.5 ? four.xz : four.yw;
            float value = whole ? lerp(rows.x, rows.y, weight.y) : weight.y < 0.5 ? rows.x : rows.y;
            float3 other = Position(at, value);
            float3 toward = other - middle;
            if (!(value < 1) || dot(toward, toward) > Radius * Radius)
            {
                before = -1;
                continue;
            }
            float front = Share(slice, toward);
            float back = Share(slice, toward + normalize(other) * Thickness);
            float low = min(front, back);
            float high = max(front, back);
            // The surface goes on between two steps unless its depth jumps by more than it is thick.
            bool rises = false;
            if (before >= 0 && abs(other.z - beforeDepth) < Thickness)
            {
                rises = side * (front - before) < 0;
                low = min(low, before);
                high = max(high, before);
            }
            before = front;
            beforeDepth = other.z;
            uint found = Below(high, chance.z) & ~Below(low, chance.z) & ~mask;
            mask |= found;
            // The camera sees the other side of a surface that turns away, and its color is not known. Depth is linear along a plane,
            // so the plane of the four pixels goes on to the middle. It faces the middle if it lies behind it there.
            float2 slope = 0.5 * float2(four.y - four.x + four.w - four.z, four.z - four.x + four.w - four.y);
            [branch] if (found != 0 && (rises || !whole || value + dot(slope, center - at) > start))
                light += SceneColor.Load(int3(at, 0)).rgb * countbits(found);
        }
    }
    light /= 32;
    float open = 1 - countbits(mask) / 32.0;

    float3 toLight = Sun;
    float3 direct = Direct;
    if (EyeRange > 0)
    {
        float squared = dot(middle, middle);
        toLight = -middle / sqrt(max(squared, 1e-6));
        direct *= EyeRange * EyeRange / (EyeRange * EyeRange + squared);
    }
    float facing = saturate(dot(normal, toLight));
    [branch] if (facing > 0)
        facing *= SunlightAt(middle, normal);
    direct *= facing;
    // No surface shows more light than it gets. So its own color tells of light that the pass does not know, such as a plant at night.
    float3 before = max(max(Ambient + direct, SceneColor.Load(int3(pixel, 0)).rgb), 1e-6);
    float3 factor = min(1 + (light - Ambient * (1 - open)) / before, MostLight);
    float away = smoothstep(FadeStart, FadeEnd, middle.z);
    float fog = FogOpacity * saturate((middle.z - FogStart) * FogScale);
    return float4(1 + (factor - 1) * (Strength * (1 - away) * (1 - fog)), middle.z);
}

// The blend multiplies the scene with this. Scene color alpha carries the point source mark of the sky and stays.
float4 NearLightApplyPS(float4 position : SV_Position) : SV_Target
{
    int2 pixel = int2(position.xy);
    float middle = ViewDepth(SceneDepth.Load(int3(pixel, 0)));
    if (!(middle < FadeEnd))
        discard;
    float weights = 0;
    float3 sum = 0;
    int2 places = (Size + 1) >> 1;
    // At the edge of the image, the pattern moves inwards and stays complete.
    int2 first = min(max((pixel >> 1) + (pixel & 1) - 2, 0), places - 4);
    [unroll] for (int index = 0; index < 16; index++)
    {
        float4 value = Factors.Load(int3(clamp(first + int2(index & 3, index >> 2), 0, places - 1), 0));
        float weight = max(1 - abs(value.w - middle) / (EdgeMeters + EdgePerMeter * middle), OtherDepth);
        weights += weight;
        sum += weight * value.rgb;
    }
    return float4(sum / weights, 1);
}
