// Dust, sparks and chips. ParticleMotion is the CPU reference for the motion and the order, and ParticleFrame lays out the constants.
// Each frame runs ParticleStepCS, ParticleSumCS and ParticlePlaceCS over the live blocks, and then draws one quad for each visible part.
cbuffer ParticleFrame : register(b0)
{
    float4x4 ToClip;       // from the camera along the axes of the scene
    float3 Eye;            // from the anchor of all positions
    float Ahead;           // seconds since the last step
    float3 Shift;          // way of the anchor since the last frame, backwards
    uint StepCount;
    float3 Forward;
    uint BlockCount;
    float3 Right;          // times the half width of the image one metre away
    float PixelTangent;
    float3 Up;             // times the half height
    float LampRange;
    float4 DepthScale;     // near times far, far, far minus near
    float2 ImageSize;
    float InverseWaterDiameter; // zero without open water
    float FramePadding;
    float3 SunDirection;
    float FramePadding4;
    float3 SunDirect;
    float FramePadding5;
    float3 SunAmbient;
    float FramePadding2;
    float4 Water;          // the direction away from its centre, and the height of the camera above it
    float3 EyeLocal;       // the camera in the coordinates of the shadows
    float FramePadding3;
    float4 LightX;
    float4 LightY;
    float4 LightZ;
    float4 NearShadow;
    float4 FarShadow;
    float4 FogColorOpacity;
    float4 FogDepth;       // as in Cube.hlsl
};

struct ParticleBlock
{
    uint PlaceBurst;
    uint First;
};

struct ParticleState
{
    float3 Position;
    uint Owner;
    float3 Velocity;
    float Resting;
};

struct ParticleBurst
{
    float3 Position;
    float Radius;
    float3 Direction;
    float Spread;
    float3 Gravity;
    float Drag;
    float3 Wind;
    float Turbulence;
    float3 Color;
    float Opacity;
    float2 Speed;
    float2 Size;
    float Bounce;
    float Friction;
    int Age;
    uint Emission;
    uint LifeLow;
    uint LifeRange;
    uint KindCount;
    uint Serial;
    uint Seed;
    uint3 BurstPadding;
};

// What the image needs of one part. The color holds its light and the share that it covers.
struct DrawnParticle
{
    float3 Position;       // from the camera
    float Depth;
    float3 Along;          // half of the streak of a spark, or the two directions of a turned chip
    uint Kind;
    float4 Color;
    float Width;
    float Softness;
    float2 DrawnPadding;
};

static const uint BlockParts = 64;
static const uint Groups = 16;
static const uint MostBlocks = 1024;
static const uint Dust = 0;
static const uint Spark = 1;
static const uint Hidden = 0xffffffff;
static const float StepSeconds = 1.0 / 60;
static const float Turn = 6.28318531;

// The only place that reads the depth of the scene.
float SceneDepth(Texture2D<float> depth, int2 pixel)
{
    return DepthScale.x / (DepthScale.y - depth.Load(int3(pixel, 0)) * DepthScale.z);
}

#if defined(PARTICLE_COMPUTE)
StructuredBuffer<ParticleBlock> LiveBlocks : register(t0);
StructuredBuffer<ParticleBurst> Bursts : register(t1);
// The depth of the scene for the steps, and both shadow maps for the light.
Texture2D<float> MapA : register(t2);
Texture2D<float> MapB : register(t3);
RWStructuredBuffer<ParticleState> Parts : register(u0);
RWStructuredBuffer<uint> Keys : register(u1);
// Parts of each group in each block, and then the first place of every group and the number of all.
RWStructuredBuffer<uint> Counts : register(u2);
RWStructuredBuffer<DrawnParticle> Drawn : register(u3);

uint3 Hash(uint x, uint y, uint z)
{
    uint3 v = uint3(x, y, z) * 1664525u + 1013904223u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    v ^= v >> 16;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    return v;
}

float3 Unit(uint3 hash)
{
    return (float3)(hash >> 8) * (1.0 / 16777216);
}

float3 Ball(float height, float turn)
{
    float2 around;
    sincos(Turn * turn, around.y, around.x);
    return float3(sqrt(max(0, 1 - height * height)) * around, height);
}

void Time(ParticleBurst burst, uint index, out int age, out uint life)
{
    uint3 chance = Hash(index, burst.Seed, 0x54696d65);
    age = burst.Age - (int)((chance.x >> 16) * burst.Emission >> 16);
    life = burst.LifeLow + ((chance.y >> 16) * burst.LifeRange >> 16);
}

ParticleState Start(ParticleBurst burst, uint index, out float share)
{
    float3 first = Unit(Hash(index, burst.Seed, 0x5374617));
    float3 second = Unit(Hash(index, burst.Seed, 0x53746f70));
    share = second.z;
    float3 turned = Ball(1 - second.x * (1 - burst.Spread), second.y);
    float3 direction = burst.Direction;
    float3 side = normalize(abs(direction.z) < 0.7 ? float3(-direction.y, direction.x, 0) : float3(0, -direction.z, direction.y));
    float3 rise = cross(direction, side);
    ParticleState part;
    part.Position = burst.Position + Ball(first.x * 2 - 1, first.y) * (burst.Radius * pow(first.z, 1.0 / 3));
    part.Owner = burst.Serial;
    part.Velocity = (side * turned.x + rise * turned.y + direction * turned.z) *
        (burst.Speed.x + (burst.Speed.y - burst.Speed.x) * Unit(Hash(index, burst.Seed, 0x53706565)).x);
    part.Resting = 0;
    return part;
}

float3 Flow(float3 at)
{
    return sin(at.zxy) + cos(at.yzx);
}

// Two turned layers of a flow whose divergence is zero everywhere.
float3 Eddies(float3 place, float time, uint seed)
{
    float3 phase = Unit(Hash(seed, 0x45646479, 0)) * Turn;
    float3 wide = place * 0.7 + phase + float3(0.9, 0.7, 0.8) * time;
    float3 fine = place.yzx * 2.3 + 2 * phase - float3(1.9, 2.3, 2.1) * time;
    return 0.35 * Flow(wide) + 0.2 * Flow(fine).zxy;
}

float3 ScenePoint(int2 pixel)
{
    float2 at = (pixel + 0.5) / ImageSize * float2(2, -2) + float2(-1, 1);
    return SceneDepth(MapA, pixel) * (Forward + Right * at.x + Up * at.y);
}

// The surface of the image in front of a part. The flatter neighbours give its slope, so edges do not bend it.
bool FindSurface(float3 position, out float3 surface, out float3 normal)
{
    surface = normal = 0;
    float4 clip = mul(float4(position, 1), ToClip);
    if (!(clip.w > 0.05) || any(abs(clip.xy) >= clip.w))
        return false;
    int2 pixel = min(int2((clip.xy / clip.w * float2(0.5, -0.5) + 0.5) * ImageSize), int2(ImageSize) - 2);
    pixel = max(pixel, 1);
    // Most parts fly in front of everything.
    float depth = SceneDepth(MapA, pixel);
    if (clip.w < depth * 0.9 - 1 || depth >= DepthScale.y * 0.999)
        return false;
    surface = ScenePoint(pixel);
    float3 left = surface - ScenePoint(pixel - int2(1, 0));
    float3 right = ScenePoint(pixel + int2(1, 0)) - surface;
    float3 above = surface - ScenePoint(pixel - int2(0, 1));
    float3 below = ScenePoint(pixel + int2(0, 1)) - surface;
    float3 across = abs(dot(left, Forward)) < abs(dot(right, Forward)) ? left : right;
    float3 down = abs(dot(above, Forward)) < abs(dot(below, Forward)) ? above : below;
    normal = cross(down, across);
    float size = length(normal);
    if (!(size > 0))
        return false;
    normal /= size;
    return true;
}

// The depth of the scene holds the surface of the water too.
bool IsWater(float3 surface)
{
    float above = dot(surface, Water.xyz);
    float3 beside = surface - above * Water.xyz;
    return InverseWaterDiameter > 0 && abs(above + Water.w + dot(beside, beside) * InverseWaterDiameter) < 0.15;
}

void Move(inout ParticleState part, ParticleBurst burst, float time, float seconds)
{
    float3 air = burst.Wind;
    if (burst.Turbulence > 0)
        air += burst.Turbulence * Eddies(part.Position - burst.Position, time, burst.Seed);
    part.Velocity = air + (part.Velocity - air) * exp(-burst.Drag * seconds) + burst.Gravity * seconds;
    part.Position += part.Velocity * seconds;
    float3 surface, normal;
    [branch] if (!FindSurface(part.Position - Eye, surface, normal))
        return;
    // Only a thin layer behind the image counts. What is farther behind may be open space.
    float behind = dot(surface + Eye - part.Position, normal);
    float against = dot(part.Velocity, normal);
    if (!(behind > 0) || behind > 0.25 + 2 * StepSeconds * length(part.Velocity) || !(against < 0))
        return;
    // Sparks go out in water and chips sink.
    [branch] if ((burst.KindCount & 255) != Dust && IsWater(surface))
    {
        part.Owner = 0;
        return;
    }
    part.Position += normal * behind;
    part.Velocity = (part.Velocity - normal * against) * (1 - burst.Friction) - normal * (against * burst.Bounce);
    // Gravity of one step is not a movement. Dust stays in the wind.
    float slow = 0.2 + length(burst.Gravity) * StepSeconds;
    if ((burst.KindCount & 255) != Dust && dot(part.Velocity, part.Velocity) < slow * slow &&
        dot(burst.Gravity, normal) < -0.5 * length(burst.Gravity))
    {
        part.Velocity = 0;
        part.Resting = 1;
    }
}

groupshared uint BlockGroups[BlockParts];

[numthreads(64, 1, 1)]
void ParticleStepCS(uint3 group : SV_GroupID, uint thread : SV_GroupIndex)
{
    ParticleBlock block = LiveBlocks[group.x];
    ParticleBurst burst = Bursts[block.PlaceBurst >> 16];
    uint index = block.First + thread;
    uint place = (block.PlaceBurst & 0xffff) * BlockParts + thread;
    uint key = Hidden;
    [branch] if (index < burst.KindCount >> 8)
    {
        int age;
        uint life;
        Time(burst, index, age, life);
        ParticleState part = Parts[place];
        part.Position += Shift;
        [loop] for (int step = (int)StepCount - 1; step >= 0; step--)
        {
            int now = age - step;
            if (now < 1 || now >= (int)life)
                continue;
            float seconds = StepSeconds;
            if (now == 1)
            {
                float share;
                part = Start(burst, index, share);
                seconds *= share;
            }
            if (part.Owner == burst.Serial && part.Resting == 0)
                Move(part, burst, (now - 1) * StepSeconds, seconds);
        }
        Parts[place] = part;
        if (age > 0 && age < (int)life && part.Owner == burst.Serial)
        {
            float3 position = part.Position + part.Velocity * Ahead - Eye;
            float4 clip = mul(float4(position, 1), ToClip);
            float margin = max(burst.Size.x, burst.Size.y) + length(part.Velocity) * 0.02;
            // A part outside of the image takes no place.
            if (clip.w > 0.05 && all(abs(clip.xy) < clip.w + margin / float2(length(Right), length(Up))))
                key = Groups - 1 - (uint)clamp((int)(asuint(clip.w) >> 22) - (int)(asuint(0.5) >> 22), 0, (int)Groups - 1);
        }
    }
    BlockGroups[thread] = key;
    GroupMemoryBarrierWithGroupSync();
    // The rank keeps the order of the block, whichever thread runs first. Otherwise overlapping parts would flicker.
    uint rank = 0;
    uint count = 0;
    for (uint other = 0; other < BlockParts; other++)
    {
        rank += other < thread && BlockGroups[other] == key;
        count += BlockGroups[other] == thread;
    }
    Keys[group.x * BlockParts + thread] = key == Hidden ? Hidden : key | rank << 8;
    if (thread < Groups)
        Counts[thread * MostBlocks + group.x] = count;
}

groupshared uint Totals[Groups];

[numthreads(16, 1, 1)]
void ParticleSumCS(uint thread : SV_GroupIndex)
{
    uint sum = 0;
    [loop] for (uint block = 0; block < BlockCount; block++)
    {
        uint count = Counts[thread * MostBlocks + block];
        Counts[thread * MostBlocks + block] = sum;
        sum += count;
    }
    Totals[thread] = sum;
    GroupMemoryBarrierWithGroupSync();
    uint before = 0;
    for (uint other = 0; other < thread; other++)
        before += Totals[other];
    Counts[Groups * MostBlocks + thread] = before;
    if (thread == Groups - 1)
        Counts[Groups * MostBlocks + Groups] = before + sum;
}

// Bilinear share of the four texels around the place that see the sun.
float ReadShadow(Texture2D<float> map, float4 area, float3 receiver)
{
    float2 uv = (receiver.xy - area.xy) * area.z * float2(0.5, -0.5) + 0.5;
    if (any(uv < 0) || any(uv >= 1) || receiver.z <= 0 || receiver.z >= 1)
        return 1;
    float2 pixel = uv * 1024 - 0.5;
    int2 base = (int2)floor(pixel);
    float2 weight = pixel - base;
    float4 lit;
    [unroll] for (uint texel = 0; texel < 4; texel++)
        lit[texel] = map.Load(int3(clamp(base + int2(texel & 1, texel >> 1), 0, 1023), 0)) >= receiver.z;
    return lerp(lerp(lit.x, lit.y, weight.x), lerp(lit.z, lit.w, weight.x), weight.y);
}

float SunVisibility(float3 position, float depth)
{
    if (NearShadow.w + FarShadow.w == 0 || depth >= 64)
        return 1;
    float3 local = position + EyeLocal;
    float3 receiver = float3(dot(local, LightX.xyz), dot(local, LightY.xyz), (dot(local, LightZ.xyz) - LightX.w) * LightY.w);
    // Parts that rest lie on the surface that casts.
    receiver.z -= 0.05 * LightY.w;
    bool near = NearShadow.w > 0 && (depth < 24 || FarShadow.w == 0);
    float visible = near ? ReadShadow(MapA, NearShadow, receiver) : ReadShadow(MapB, FarShadow, receiver);
    return lerp(visible, 1, smoothstep(60, 64, depth));
}

[numthreads(64, 1, 1)]
void ParticlePlaceCS(uint3 group : SV_GroupID, uint thread : SV_GroupIndex)
{
    uint key = Keys[group.x * BlockParts + thread];
    if (key == Hidden)
        return;
    ParticleBlock block = LiveBlocks[group.x];
    ParticleBurst burst = Bursts[block.PlaceBurst >> 16];
    uint index = block.First + thread;
    ParticleState part = Parts[(block.PlaceBurst & 0xffff) * BlockParts + thread];
    int age;
    uint life;
    Time(burst, index, age, life);
    float spent = saturate((age * StepSeconds + Ahead) / (life * StepSeconds));
    float3 chance = Unit(Hash(index, burst.Seed, 0x4c6f6f6b));

    DrawnParticle drawn = (DrawnParticle)0;
    drawn.Position = part.Position + part.Velocity * Ahead - Eye;
    drawn.Depth = dot(drawn.Position, Forward);
    drawn.Kind = burst.KindCount & 255;
    float size = lerp(burst.Size.x, burst.Size.y, sqrt(spent)) * (0.75 + 0.5 * chance.x);
    float pixel = PixelTangent * drawn.Depth;
    // Never narrower than a pixel and a half, so a distant part does not flicker. It covers less instead.
    drawn.Width = max(size, 1.5 * pixel);
    float share = size / drawn.Width;
    float3 direction = drawn.Position / max(length(drawn.Position), 1e-4);
    float3 light = SunDirect;
    float3 toward = SunDirection;
    [branch] if (LampRange > 0)
    {
        light *= LampRange * LampRange / (LampRange * LampRange + dot(drawn.Position, drawn.Position));
        toward = -direction;
    }
    else if (drawn.Kind != Spark)
        light *= SunVisibility(drawn.Position, drawn.Depth);
    float cover;
    if (drawn.Kind == Dust)
    {
        // Fine dust shines most around the sun.
        float ahead = pow(saturate(dot(direction, toward)), 8);
        drawn.Color.rgb = burst.Color * (light * (0.4 + 0.6 * ahead) + SunAmbient);
        cover = burst.Opacity * share * share * saturate(spent * 10) * (1 - spent);
        drawn.Softness = 1 / (0.5 * drawn.Width);
    }
    else if (drawn.Kind == Spark)
    {
        // The eye and the camera see the way of a fiftieth of a second.
        drawn.Along = part.Velocity * 0.01;
        drawn.Color.rgb = burst.Color * exp(-4 * spent);
        cover = share * saturate(4 - 4 * spent);
    }
    else
    {
        float spin = Turn * (chance.y + (part.Resting > 0 ? 0 : (0.5 + 3 * chance.z) * age * StepSeconds));
        float3 normal = normalize(Ball(chance.y * 2 - 1, chance.z) + float3(sin(spin), cos(spin), 0));
        // A chip that turns away from the camera shows its other side.
        normal *= dot(normal, direction) > 0 ? -1 : 1;
        drawn.Color.rgb = burst.Color * (light * saturate(dot(normal, toward)) + SunAmbient);
        drawn.Along = float3(cos(spin), sin(spin), 0.45 + 0.55 * chance.x);
        cover = share * share * saturate(8 - 8 * spent);
    }
    // A puff around the camera must not cover the whole image at once.
    cover *= saturate(drawn.Depth / (0.5 * drawn.Width) - 0.5) * saturate(drawn.Depth * 4 - 0.5);
    float fog = FogColorOpacity.a * saturate((drawn.Depth * FogDepth.z - FogDepth.x) * FogDepth.y);
    drawn.Color.rgb = lerp(drawn.Color.rgb, drawn.Kind == Spark ? 0 : FogColorOpacity.rgb, fog);
    drawn.Color = float4(drawn.Color.rgb * cover, drawn.Kind == Spark ? 0 : cover);
    uint groupKey = key & 255;
    Drawn[Counts[Groups * MostBlocks + groupKey] + Counts[groupKey * MostBlocks + group.x] + (key >> 8)] = drawn;
}
#else
StructuredBuffer<DrawnParticle> Drawn : register(t0);
StructuredBuffer<uint> Counts : register(t1);
Texture2D<float> SceneDepthMap : register(t2);

struct ParticleVertex
{
    float4 Position : SV_Position;
    float2 Corner : TEXCOORD0;
    nointerpolation float4 Color : COLOR0;
    nointerpolation float2 DepthSoftness : TEXCOORD1;
    nointerpolation uint Kind : TEXCOORD2;
};

ParticleVertex ParticleVS(uint corner : SV_VertexID, uint instance : SV_InstanceID)
{
    ParticleVertex vertex = (ParticleVertex)0;
    // The CPU does not know how many parts the image shows, so the rest of the quads is empty.
    if (instance >= Counts[Groups * MostBlocks + Groups])
        return vertex;
    DrawnParticle part = Drawn[instance];
    float2 side = float2(corner & 1 ? 1 : -1, corner & 2 ? 1 : -1);
    float3 across = normalize(Right) * (0.5 * part.Width);
    float3 along = normalize(Up) * (0.5 * part.Width);
    if (part.Kind == Spark)
    {
        float reach = length(part.Along);
        float3 direction = reach > 1e-4 ? part.Along / reach : normalize(Up);
        across = cross(part.Position, direction);
        float size = length(across);
        across = (size > 1e-4 * length(part.Position) ? across / size : normalize(Right)) * (0.5 * part.Width);
        along = part.Along + direction * (0.5 * part.Width);
    }
    else if (part.Kind != Dust)
    {
        float3 turned = across * part.Along.x + along * part.Along.y;
        along = (along * part.Along.x - across * part.Along.y) * part.Along.z;
        across = turned;
    }
    vertex.Position = mul(float4(part.Position + across * side.x + along * side.y, 1), ToClip);
    // Beyond the far plane there may still be parts, and nothing else reads this value.
    vertex.Position.z = 0.5 * vertex.Position.w;
    vertex.Corner = side;
    vertex.Color = part.Color;
    vertex.DepthSoftness = float2(part.Depth, part.Softness);
    vertex.Kind = part.Kind;
    return vertex;
}

float4 ParticlePS(ParticleVertex input) : SV_Target
{
    float scene = SceneDepth(SceneDepthMap, int2(input.Position.xy));
    float free = scene - input.DepthSoftness.x;
    float shape;
    if (input.Kind == Dust)
    {
        float inside = saturate(1 - dot(input.Corner, input.Corner));
        shape = inside * inside * saturate(free * input.DepthSoftness.y);
    }
    else
    {
        float2 edge = 1 - input.Corner * input.Corner;
        // A part that rests lies as deep as the ground.
        shape = (input.Kind == Spark ? edge.x * edge.y : 1) * (free > -0.05);
    }
    return input.Color * shape;
}
#endif
