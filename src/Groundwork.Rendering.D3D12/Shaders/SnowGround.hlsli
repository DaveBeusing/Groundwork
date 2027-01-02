// Transient albedo only. Unknown/open columns and surfaces away from the measured top stay unchanged.
cbuffer SnowGround : register(b2)
{
    float4 SnowGroundEastStrength;
    float4 SnowGroundNorthMinimum;
    float4 SnowGroundUpMinimum;
    float4 SnowGroundOrigin;
    uint4 SnowGroundTops[72];
    // Place of the eye and how wet the ground is. Light of the sky in a reflection and the curvature of the sea. The
    // direction away from the planet and the height of the eye above the sea. See WetGround.hlsli.
    float4 WetGroundEye;
    float4 WetGroundSky;
    float4 WetGroundSea;
};
float SnowGroundWeight(float3 local, float3 normal)
{
    [branch] if (SnowGroundEastStrength.w <= 0) return 0;
    float magnitude = dot(normal, normal);
    if (!(magnitude > 0) || !all(isfinite(local))) return 0;
    float3 position = float3(dot(local, SnowGroundEastStrength.xyz), dot(local, SnowGroundNorthMinimum.xyz),
        dot(local, SnowGroundUpMinimum.xyz)) + SnowGroundOrigin.xyz;
    float2 cell = position.xy - float2(SnowGroundNorthMinimum.w, SnowGroundUpMinimum.w);
    if (!all(isfinite(position)) || any(cell < 0) || any(cell >= 24)) return 0;
    uint index = (uint)cell.y * 24 + (uint)cell.x;
    uint packed = SnowGroundTops[index >> 3][(index >> 1) & 3];
    uint value = (packed >> ((index & 1) * 16)) & 65535;
    if (value == 0 || value == 65535) return 0;
    float height = (value - 1) * .01 - 256;
    float edge = min(min(cell.x, cell.y), min(24 - cell.x, 24 - cell.y));
    float slope = dot(normal * rsqrt(magnitude), SnowGroundUpMinimum.xyz);
    return SnowGroundEastStrength.w * smoothstep(0, 2, edge) * smoothstep(.5, .9, slope) *
        (1 - smoothstep(.25, .75, abs(position.z - height)));
}
float3 SnowGroundColor(float3 color, float3 local, float3 normal)
{
    float weight = SnowGroundWeight(local, normal);
    // Preserve the exact old arithmetic for every dry/default/unsupported pixel.
    [branch] if (weight <= 0) return color;
    return lerp(color, max(color, float3(.82, .88, .94)), weight);
}
