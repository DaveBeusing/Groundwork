// Hot jets behind engines. EnginePlume and BlackBody are the CPU references.
struct Plume
{
    float3 Nozzle;
    float Radius;
    float3 Axis;
    float Length;
    float3 Side;
    float Spread;
    float3 Rise;
    float Bulge;
    float BulgeLength;
    float HullStart;
    float KnotSpacing;
    float Knots;
    float Air;
    float Throttle;
    float Opacity;
    float Temperature;
    float3 Light;
    float Visibility;
    float2 Phase;
    float2 Padding;
};
static const uint Entries = 128;
cbuffer PlumeFrame : register(b0)
{
    float4x4 ToClip;
    float3 Forward;
    float NearTimesFar;
    float Far;
    float DepthRange;
    float TableStart;
    float TableScale;
    float4 Heat[Entries];
    Plume Plumes[16];
};
cbuffer PlumeDraw : register(b1)
{
    uint Index;
    // Logarithm of the luminance at the temperature that the brightness refers to.
    float Reference;
};
Texture2D<float> SceneDepth : register(t0);

// A ray across the jet needs the fewest steps, and one along its knots or into its widening end the most.
static const int FewestSteps = 6;
static const int MostSteps = 32;
static const float StepsPerKnot = 3;
static const float StepsPerDoubling = 4;
static const uint Sides = 8;
static const float MaximumRadiance = 16384;
static const float Turn = 6.28318531;

struct PlumeVertex
{
    float4 Position : SV_Position;
    float3 Place : TEXCOORD0;
};

// A prism around the cone that encloses the jet. Its outer faces turn counterclockwise.
PlumeVertex PlumeVS(uint id : SV_VertexID)
{
    Plume plume = Plumes[Index];
    uint primitive = id / 3;
    uint corner = id % 3;
    uint side;
    bool end;
    if (primitive < 2 * Sides)
    {
        // Two triangles for each side: start, start of the next, end of the next, then start, end of the next, end.
        bool second = (primitive & 1) != 0;
        side = primitive / 2 + (corner == (second ? 1u : 2u) || (!second && corner == 1) ? 1 : 0);
        end = corner == 2 || (second && corner == 1);
    }
    else
    {
        uint fan = primitive - 2 * Sides;
        end = fan >= Sides - 2;
        fan = end ? fan - (Sides - 2) : fan;
        side = corner == 0 ? 0 : fan + (end == (corner == 1) ? 1 : 2);
    }
    float2 direction;
    sincos(Turn / Sides * (side % Sides), direction.y, direction.x);
    float along = end ? plume.Length : 0;
    // The corners lie so far outside that the sides touch the cone.
    float radius = (plume.HullStart + plume.Spread * along) * (1.001 / 0.92387953);
    PlumeVertex vertex;
    vertex.Place = plume.Nozzle + plume.Radius * (plume.Axis * along + (plume.Side * direction.x + plume.Rise * direction.y) * radius);
    vertex.Position = mul(float4(vertex.Place, 1), ToClip);
    return vertex;
}

float3 Glow(float kelvin)
{
    float place = (1 / clamp(kelvin, 500, 12000) - TableStart) * TableScale;
    int index = clamp((int)place, 0, (int)Entries - 2);
    float4 entry = lerp(Heat[index], Heat[index + 1], place - index);
    return entry.rgb * exp(entry.a - Reference);
}

float3 Local(Plume plume, float3 direction)
{
    return float3(dot(direction, plume.Side), dot(direction, plume.Rise), dot(direction, plume.Axis));
}

float GasRadius(Plume plume, float along)
{
    return 1 + plume.Bulge * (1 - exp(-along / plume.BulgeLength)) + plume.Spread * along;
}

// Density and temperature.
float2 Sample(Plume plume, float3 place)
{
    float along = clamp(place.z, 0, plume.Length);
    float radius = GasRadius(plume, along);
    float2 across = place.xy / radius;
    float turbulence = 0.5 + 0.5 * sin(3 * across.x + 2 * sin(0.9 * along - plume.Phase.x)) *
        sin(3 * across.y + 2 * sin(0.63 * along - plume.Phase.y));
    float outer = dot(across, across) * (1 + plume.Air * turbulence * min(along / 6, 1));
    if (outer >= 1)
        return float2(0, plume.Temperature);
    float core = (1 - outer) * (1 - outer);
    float wave = 0.5 - 0.5 * cos(Turn * along / plume.KnotSpacing);
    float knot = wave * wave * wave * core * exp(-along / (3 * plume.KnotSpacing));
    float rest = along / plume.Length;
    float fade = saturate((1 - rest) / 0.7);
    return float2(plume.Throttle * core * (1 + plume.Knots * knot) * fade * fade * (3 - 2 * fade) / (radius * radius),
        plume.Temperature * pow(radius, -0.08) * (1 - 0.25 * outer) * (1 - 0.35 * plume.Air * rest) * (1 + 0.08 * plume.Knots * knot));
}

float4 PlumePS(PlumeVertex input) : SV_Target
{
    Plume plume = Plumes[Index];
    float3 direction = normalize(input.Place);
    float depth = SceneDepth.Load(int3(input.Position.xy, 0));
    // The sky has no distance.
    float limit = depth < 1 ? NearTimesFar / (Far - depth * DepthRange) / dot(direction, Forward) : 1e30;

    // Lengths in radii of the nozzle. The ray starts at its point next to the nozzle, so a distant plume keeps its precision.
    float3 d = Local(plume, direction);
    float middle = dot(plume.Nozzle, direction) / plume.Radius;
    float3 o = Local(plume, plume.Nozzle) / -plume.Radius + d * middle;
    float3 ray = d;
    if (abs(d.z) < 1e-5)
        d.z = d.z < 0 ? -1e-5 : 1e-5;
    float first = -o.z / d.z;
    float second = (plume.Length - o.z) / d.z;
    float from = min(first, second);
    float to = max(first, second);
    float hull = plume.HullStart + plume.Spread * o.z;
    float a = dot(d.xy, d.xy) - plume.Spread * plume.Spread * d.z * d.z;
    float b = dot(o.xy, d.xy) - plume.Spread * hull * d.z;
    float c = dot(o.xy, o.xy) - hull * hull;
    if (abs(a) < 1e-6)
        a = a < 0 ? -1e-6 : 1e-6;
    float inside = b * b - a * c;
    if (inside < 0)
    {
        if (a > 0)
            discard;
    }
    else
    {
        // This sum never cancels, so both ends stay exact for a ray along the side of the cone.
        float sum = -(b + (b < 0 ? -sqrt(inside) : sqrt(inside)));
        float one = sum / a;
        float two = sum == 0 ? 0 : c / sum;
        if (a > 0)
        {
            from = max(from, min(one, two));
            to = min(to, max(one, two));
        }
        else if (d.z > 0)
            from = max(from, max(one, two));
        else
            to = min(to, min(one, two));
    }
    from = max(from, -middle);
    to = min(to, limit / plume.Radius - middle);
    if (!(to > from))
        discard;

    // The steps grow with the radius of the cone along the ray.
    float start = plume.HullStart + plume.Spread * (o.z + from * ray.z);
    float ratio = (plume.HullStart + plume.Spread * (o.z + to * ray.z)) / start;
    bool even = abs(ratio - 1) < 0.01;
    // In thin air the cone is much wider than the gas behind the nozzle, and the steps have to find the narrow core there.
    float center = o.z + (from + to) / 2 * ray.z;
    int steps = (int)min(MostSteps, (FewestSteps + StepsPerKnot * abs((to - from) * ray.z) / plume.KnotSpacing + StepsPerDoubling * abs(log2(ratio))) *
        (plume.HullStart + plume.Spread * center) / GasRadius(plume, center));
    float growth = pow(ratio, 1.0 / steps);
    float near = 0;
    float grown = 1;
    float passes = 1;
    float3 light = 0;
    for (int step = 1; step <= steps; step++)
    {
        grown *= growth;
        float far = even ? (float)step / steps : (grown - 1) / (ratio - 1);
        float2 gas = Sample(plume, o + ray * (from + (to - from) * 0.5 * (near + far)));
        // Turbulence leaves many places at the edge without gas.
        [branch] if (gas.x > 0)
        {
            float stays = exp(-plume.Opacity * gas.x * (to - from) * (far - near));
            light += passes * (1 - stays) * Glow(gas.y);
            passes *= stays;
        }
        near = far;
    }
    return float4(min(light * plume.Light, MaximumRadiance), 1 - passes) * plume.Visibility;
}
