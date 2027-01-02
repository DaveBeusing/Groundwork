#if defined(TERRAIN_GROUND)
// Wet ground in rain. The class WetGround is the CPU reference and explains the numbers.
float WetGroundWeight(float3 local, float3 normal)
{
    [branch] if (WetGroundEye.w <= 0) return 0;
    // Two more ask for the mark of the ground that reflects the scene.
    float amount = WetGroundEye.w - (WetGroundEye.w >= 2 ? 2 : 0);
    float magnitude = dot(normal, normal);
    if (!(magnitude > 0) || !all(isfinite(local))) return 0;
    float slope = dot(normal * rsqrt(magnitude), SnowGroundUpMinimum.xyz);
    float3 away = local - WetGroundEye.xyz;
    float along = dot(away, WetGroundSea.xyz);
    float aboveSea = WetGroundSea.w + along + WetGroundSky.w * (dot(away, away) - along * along);
    float wet = amount * smoothstep(-0.1, 0.3, slope) * smoothstep(0, 0.5, aboveSea);
    float3 position = float3(dot(local, SnowGroundEastStrength.xyz), dot(local, SnowGroundNorthMinimum.xyz),
        dot(local, SnowGroundUpMinimum.xyz)) + SnowGroundOrigin.xyz;
    float2 cell = position.xy - float2(SnowGroundNorthMinimum.w, SnowGroundUpMinimum.w);
    [branch] if (wet > 0 && all(cell >= 0) && all(cell < 24))
    {
        uint index = (uint)cell.y * 24 + (uint)cell.x;
        uint value = SnowGroundTops[index >> 3][(index >> 1) & 3] >> ((index & 1) * 16) & 65535;
        float open = 1;
        if (value == 65535)
            open = 0;
        else if (value != 0)
        {
            // One height stands for a square metre, so steep ground may lie far below it.
            float below = (value - 1) * 0.01 - 256 - position.z;
            float tolerance = 0.5 + 1.5 * min(sqrt(saturate(1 - slope * slope)) / max(slope, 0.1), 1);
            open = 1 - smoothstep(tolerance, tolerance + 0.5, below);
        }
        float edge = min(min(cell.x, cell.y), min(24 - cell.x, 24 - cell.y));
        wet *= lerp(1, open, smoothstep(0, 2, edge));
    }
    return wet;
}

float3 WetGroundColor(float3 color, float wet)
{
    return color * lerp(1, 0.55 + 0.45 * saturate(dot(color, float3(0.2126, 0.7152, 0.0722))), wet);
}

float3 WetGroundLight(float3 color, float3 local, float3 offset, float footprint, bool structured, float3 surface, float3 normal, float wet,
    float3 toLight, float3 direct, inout float mark)
{
    float3 up = SnowGroundUpMinimum.xyz;
    surface = normalize(surface);
    // Like the light that the ground scatters, the glint ends where the ground turns away from the sun.
    direct *= saturate(8 * dot(surface, toLight));
    normal = normalize(normal);
    float puddle = smoothstep(0.985, 0.997, dot(surface, up)) * smoothstep(0.3, 0.9, wet);
    [branch] if (structured && puddle > 0)
    {
        // The coarse layer of the fine structure is the height of the ground, so water stands in its hollows.
        float3 turned = TurnTerrainGrain(local + offset);
        turned -= 256 * floor(turned / 256);
        float4 unused = 0;
        float height = AddTerrainGrain(turned, footprint, 1, 0.5, 0, 0, false, unused);
        puddle *= smoothstep(0.2, 0.35, -height);
    }
    else
        puddle = 0;
    normal = normalize(lerp(normal, up, puddle));
    float rough = lerp(0.45, 0.08, puddle);
    float cover = lerp(0.7 * wet, 1, puddle);
    float3 view = normalize(WetGroundEye.xyz - local);
    float facing = saturate(dot(normal, view));
    float turn = 1 - facing;
    float square = turn * turn;
    float mirror = cover * (0.02 + (0.98 - rough) * square * square * turn);
    // A direction that points into the ground sees the ground.
    float sky = saturate(1 + 4 * dot(reflect(-view, normal), up));
    float share = mirror * sky;
    // GroundReflection.hlsl adds the reflection, so nothing in between shades it like light of the ground. The mark holds its share
    // after the point, and before it how much of a puddle this is. Here stays what a half float cannot hold.
    if (WetGroundEye.w >= 2)
    {
        float level = round(3 * puddle), steps = level == 0 ? 1024 : 256;
        float held = min(floor(share * steps), steps - 1) / steps;
        mark = -(1 + level + held);
        share -= held;
    }
    color = color * (1 - 0.4 * puddle) * (1 - mirror) + WetGroundSky.rgb * share;
    float lit = saturate(dot(normal, toLight));
    [branch] if (lit > 0 && facing > 0 && any(direct > 0))
    {
        float3 middle = normalize(view + toLight);
        float aligned = saturate(dot(normal, middle));
        float along = saturate(dot(toLight, middle));
        float narrow = rough * rough * rough * rough;
        float spread = aligned * aligned * (narrow - 1) + 1;
        float away = 1 - along;
        float fresnel = 0.02 + 0.98 * away * away * away * away * away;
        float glint = narrow * fresnel / (4 * spread * spread * max(along * along, 0.1) * (rough * rough + 0.5));
        color += direct * (cover * lit * min(glint, 16));
    }
    return color;
}
#endif
