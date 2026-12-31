// A sea around a planet, computed for each pixel. WaterSurface is the CPU reference and explains the steps.
static const uint WaveCount = 16;

cbuffer WaterFrame : register(b0)
{
    float3 Right;
    float Radius;
    float3 Top;
    float Altitude;
    float3 Forward;
    float PixelAngle;
    float3 Up;
    float DepthScale;
    float3 Sun;
    float DepthOffset;
    float3 SunLight;
    float SlopeVariance;
    float3 Extinction;
    float FogStart;
    float3 Deep;
    float FogScale;
    float3 Zenith;
    float FogOpacity;
    float3 Horizon;
    float Padding;
    float3 Fog;
    float Padding2;
    // From the camera to the middle of a lake, and how far its surface reaches. A reach of zero is the sea.
    float3 Middle;
    float Reach;
    float4 Waves[WaveCount];
    float4 Slopes[WaveCount / 4];
};
cbuffer WaterDraw : register(b1)
{
    // Zero where a later pass adds the fog in front of the water.
    float FogAmount;
};
Texture2D<float> SceneDepth : register(t0);

static const float Normal = 0.02;
static const float SmoothVariance = 0.0006;
static const float Push = 0.9;
static const float WaterIndex = 1.33;
static const float LastDepth = 0.99999994;
static const float Pi = 3.14159265;

struct WaterVertex
{
    float4 Position : SV_Position;
    float2 Screen : TEXCOORD0;
};

// The blend adds Color and keeps this part of the scene.
struct WaterPixel
{
    float4 Color : SV_Target0;
    float4 Keep : SV_Target1;
};

WaterVertex WaterVS(uint id : SV_VertexID)
{
    WaterVertex vertex;
    vertex.Screen = float2((id << 1) & 2, id & 2) * float2(2, -2) + float2(-1, 1);
    vertex.Position = float4(vertex.Screen, 0, 1);
    return vertex;
}

float Smooth(float low, float high, float value)
{
    float t = saturate((value - low) / (high - low));
    return t * t * (3 - 2 * t);
}

// Nearest crossing in front of the camera. This form stays exact close to the surface of a large planet.
bool TryHit(float3 direction, out float distance)
{
    float middle = (Radius + Altitude) * dot(Up, direction);
    float rest = Altitude * (2 * Radius + Altitude);
    float root = middle * middle - rest;
    distance = 0;
    if (Altitude >= 0)
    {
        if (!(root >= 0) || !(middle < 0))
            return false;
        distance = rest / (sqrt(root) - middle);
        float3 aside = direction * distance - Middle;
        return Reach == 0 || dot(aside, aside) <= Reach * Reach;
    }
    distance = middle > 0 ? -rest / (middle + sqrt(root)) : sqrt(root) - middle;
    return true;
}

// Distance along the ray for a view depth of one. A cleared depth has nothing behind the water.
float Behind(float depth, float rayLength)
{
    return depth < 1 ? DepthOffset / (DepthScale - depth) * rayLength : 1e30;
}

float3 SurfaceNormal(float3 direction, float distance)
{
    return normalize(Up * (Radius + Altitude) + direction * distance);
}

// Sum of the waves that a pixel resolves, and the variance of all others.
float3 Slope(float3 direction, float distance, float3 normal, float facing, float strength, out float variance)
{
    float pixel = distance * PixelAngle;
    float3 along = direction - normal * dot(direction, normal);
    float stretch = 1 / (facing * facing);
    float3 slope = 0;
    float kept = 0;
    float push = 0;
    [unroll]
    for (int index = WaveCount - 1; index >= 0; index--)
    {
        float4 wave = Waves[index];
        float3 flat = wave.xyz - normal * dot(wave.xyz, normal);
        float view = dot(wave.xyz, along);
        float footprint = pixel * pixel * (dot(flat, flat) + view * view * stretch);
        float weight = exp(-0.25 * footprint) * Slopes[index / 4][index % 4];
        float phase = wave.w + dot(wave.xyz, direction) * distance + push;
        float sine, cosine;
        sincos(phase, sine, cosine);
        slope += flat * (weight * rsqrt(dot(wave.xyz, wave.xyz)) * cosine);
        push += Push * sine;
        kept += weight * weight;
    }
    variance = SmoothVariance + max(SlopeVariance - kept / 3, 0) * strength * strength;
    return slope * strength;
}

float Fresnel(float cosine, float variance)
{
    float deviation = sqrt(variance);
    return Normal + (1 - Normal) * pow(1 - cosine, 5 * exp(-2.69 * deviation)) / (1 + 22.7 * deviation * sqrt(deviation));
}

float3 Glint(float3 direction, float3 normal, float3 surface, float variance)
{
    float height = dot(Sun, normal);
    if (!(height > -0.02))
        return 0;
    float3 middle = normalize(Sun - direction);
    float cosine = max(dot(middle, surface), 0.0001);
    float square = cosine * cosine;
    float density = exp((1 - 1 / square) / variance) / (Pi * variance * square * square);
    float view = max(-dot(direction, surface), 0.05);
    float fresnel = Normal + (1 - Normal) * pow(1 - saturate(dot(middle, Sun)), 5);
    return SunLight * (min(fresnel * density / (4 * view), 64) * Smooth(-0.02, 0.04, height));
}

WaterPixel WaterPS(WaterVertex input)
{
    float3 ray = Forward + input.Screen.x * Right + input.Screen.y * Top;
    float rayLength = length(ray);
    float3 direction = ray / rayLength;
    float depth = SceneDepth.Load(int3(input.Position.xy, 0));
    float behind = Behind(depth, rayLength);
    float distance;
    if (!TryHit(direction, distance) || behind <= distance)
        discard;

    float viewDepth = distance / rayLength;
    float3 normal = SurfaceNormal(direction, distance);
    float facing = max(-dot(direction, normal), 0.0001);
    float way = behind - distance;
    float bottom = way * facing;
    float shore = Smooth(0, 0.12 + distance * distance * (6e-8 / DepthOffset), bottom);
    float variance;
    float3 slope = Slope(direction, distance, normal, facing, 0.3 + 0.7 * Smooth(0, 3, bottom), variance);
    float3 surface = normalize(normal - slope);
    float cosine = clamp(-dot(direction, surface), 0.0001, 1);
    float fresnel = Fresnel(cosine, variance) * shore;

    float3 reflected = direction + 2 * cosine * surface;
    float3 sky = lerp(Horizon, Zenith, sqrt(saturate(dot(reflected, normal))));
    float3 through = depth < 1 ? exp(-Extinction * (way + bottom)) : 0;
    float3 keep = through * (1 - fresnel);
    float3 color = Deep * (1 - through) * (1 - fresnel) + sky * fresnel + Glint(direction, normal, surface, variance) * shore;

    // The scene behind already carries the fog of its own distance, which is close to this one where it shows.
    float fog = FogAmount * FogOpacity * saturate((viewDepth - FogStart) * FogScale);
    WaterPixel pixel;
    pixel.Color = float4(color * (1 - fog) + Fog * fog * (1 - keep), 0);
    pixel.Keep = float4(keep, 1);
    return pixel;
}

// The surface as an opaque depth. Sky, clouds, fog and rain then end at the water.
float WaterDepthPS(WaterVertex input) : SV_Depth
{
    float3 ray = Forward + input.Screen.x * Right + input.Screen.y * Top;
    float rayLength = length(ray);
    float distance;
    if (!TryHit(ray / rayLength, distance))
        discard;
    return clamp(DepthScale - DepthOffset / (distance / rayLength), 0, LastDepth);
}

// The water between the scene and a camera below the surface.
WaterPixel UnderwaterPS(WaterVertex input)
{
    float3 ray = Forward + input.Screen.x * Right + input.Screen.y * Top;
    float rayLength = length(ray);
    float3 direction = ray / rayLength;
    float behind = Behind(SceneDepth.Load(int3(input.Position.xy, 0)), rayLength);
    float distance;
    TryHit(direction, distance);
    float3 through = exp(-Extinction * min(behind, distance));
    float3 deep = Deep * (1 + 0.8 * dot(direction, Up));
    float fresnel = 0;
    if (behind > distance)
    {
        float3 normal = SurfaceNormal(direction, distance);
        float facing = max(dot(direction, normal), 0.0001);
        float variance;
        float3 slope = Slope(direction, distance, normal, facing, 1, variance);
        float cosine = clamp(dot(direction, normalize(normal - slope)), 0.0001, 1);
        // Outside of a cone of 49 degrees the surface is a mirror.
        float outside = 1 - WaterIndex * WaterIndex * (1 - cosine * cosine);
        fresnel = outside > 0 ? Fresnel(sqrt(max(outside, 0)), variance) : 1;
    }
    WaterPixel pixel;
    pixel.Color = float4(deep * (1 - through * (1 - fresnel)), 0);
    pixel.Keep = float4(through * (1 - fresnel), 1);
    return pixel;
}
