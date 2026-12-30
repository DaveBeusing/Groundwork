// Authored night-sky content for RenderCelestialCatalogue.BrightStarsJ2000V2 and V3. Apache-2.0.
// Bright stars come from the generated HYG catalogue. The fainter field, the galactic band and
// the nebulae below are authored presentation in the same J2000 frame, not observational data.
#ifndef GROUNDWORK_NIGHT_SKY_V2
#define GROUNDWORK_NIGHT_SKY_V2

// Magnitude zero reaches five times reference white, so magnitude 4.5 stays visible.
static const float NightStarGain = 5;

float NightLattice(int3 cell)
{
    uint h = (uint)cell.x * 0x8da6b343u ^ (uint)cell.y * 0xd8163841u ^ (uint)cell.z * 0xcb1ab31fu;
    h = (h ^ (h >> 15)) * 0x846ca68bu;
    return ((h ^ (h >> 16)) & 0xffff) / 65535.0;
}

// Value noise in [0, 1] on the unit sphere's 3D embedding: no chart seams or poles.
float NightNoise(float3 p)
{
    float3 base = floor(p);
    float3 t = p - base;
    t = t * t * t * (t * (t * 6 - 15) + 10);
    int3 c = (int3)base;
    float4 low = float4(NightLattice(c), NightLattice(c + int3(1, 0, 0)),
        NightLattice(c + int3(0, 1, 0)), NightLattice(c + int3(1, 1, 0)));
    float4 high = float4(NightLattice(c + int3(0, 0, 1)), NightLattice(c + int3(1, 0, 1)),
        NightLattice(c + int3(0, 1, 1)), NightLattice(c + int3(1, 1, 1)));
    float4 plane = lerp(low, high, t.z);
    float2 edge = lerp(plane.xz, plane.yw, t.x);
    return lerp(edge.x, edge.y, t.y);
}

// Rotating each octave hides the lattice axes.
float NightFractal(float3 p, uint octaves)
{
    const float3x3 turn = float3x3(0.00, 0.80, 0.60, -0.80, 0.36, -0.48, -0.60, -0.48, 0.64);
    float sum = 0;
    float weight = 0.5;
    float total = 0;
    [loop] for (uint i = 0; i < octaves; ++i)
    {
        sum += weight * NightNoise(p);
        total += weight;
        weight *= 0.55;
        p = mul(turn, p) * 2.07 + 17.3;
    }
    return sum / total;
}

float3 NightGalactic(float3 ray)
{
    // Same conventional J2000 (+Y north) to galactic (+X centre, +Z north) rotation as V1.
    return float3(dot(ray, float3(-0.0548755604, -0.4838350155,  0.8734370902)),
                  dot(ray, float3( 0.4941094279,  0.7469822445,  0.4448296300)),
                  dot(ray, float3(-0.8676661490,  0.4559837762,  0.1980763734)));
}

float3 NightCatalogueStars(float3 ray, float sigma, float energy)
{
    float3 a = abs(ray);
    uint axis = a.x >= max(a.y, a.z) ? 0 : (a.y >= a.z ? 1 : 2);
    float primary = axis == 0 ? ray.x : (axis == 1 ? ray.y : ray.z);
    float2 uv = axis == 0 ? ray.yz : (axis == 1 ? ray.xz : ray.xy);
    uint2 cell = (uint2)clamp((uv / abs(primary) * 0.5 + 0.5) * 16, 0, 15);
    uint face = axis * 2 + (primary < 0 ? 1 : 0);
    uint2 range = CelestialBins[face * 256 + cell.y * 16 + cell.x];
    // The bins cover 0.06 radians around each star. Both terms end inside that support.
    const float glareSupportSquared = 0.024 * 0.024;
    float supportSquared = max(glareSupportSquared, 9 * sigma * sigma);
    float3 radiance = 0;
    [loop] for (uint j = 0; j < range.y; ++j)
    {
        uint entry = range.x + j;
        uint index = (CelestialIndices[entry >> 1] >> ((entry & 1) * 16)) & 65535;
        float4 star = CelestialStars[index];
        float3 delta = ray - star.xyz;
        float distanceSquared = dot(delta, delta);
        if (distanceSquared < supportSquared)
        {
            float core = distanceSquared < 9 * sigma * sigma ?
                energy * exp(-0.5 * distanceSquared / (sigma * sigma)) : 0;
            // A fixed share of the flux forms the glare, so only bright stars look larger.
            float window = saturate(1 - distanceSquared / glareSupportSquared);
            float falloff = 1 + distanceSquared / (0.0022 * 0.0022);
            float glare = 0.035 * window * window / (falloff * sqrt(falloff));
            radiance += CelestialColours[index].rgb * (star.w * (core + glare));
        }
    }
    return radiance;
}

#include "NightNebulae.hlsli"

struct NightCell
{
    float3 Star;
    float InverseLength;
    uint Hash;
};

// One jittered direction per cube cell.
NightCell NightCubeCell(float3 ray, float cells, uint seed)
{
    float3 a = abs(ray);
    uint axis = a.x >= max(a.y, a.z) ? 0 : (a.y >= a.z ? 1 : 2);
    float primary = axis == 0 ? ray.x : (axis == 1 ? ray.y : ray.z);
    float2 uv = axis == 0 ? ray.yz : (axis == 1 ? ray.xz : ray.xy);
    float2 index = min(floor((uv / abs(primary) * 0.5 + 0.5) * cells), cells - 1);
    uint face = axis * 2 + (primary < 0 ? 1 : 0);
    NightCell cell;
    cell.Hash = Hash((uint)index.x + 256 * (uint)index.y + 65536 * face + seed);
    // Keep the star inside the cell. Its filter then needs no neighbour cells.
    float2 offset = 0.2 + 0.6 * float2(cell.Hash & 1023, (cell.Hash >> 10) & 1023) / 1023;
    float2 chart = (index + offset) / cells * 2 - 1;
    float side = primary < 0 ? -1 : 1;
    cell.InverseLength = rsqrt(1 + dot(chart, chart));
    cell.Star = cell.InverseLength * (axis == 0 ? float3(side, chart) :
        (axis == 1 ? float3(chart.x, side, chart.y) : float3(chart, side)));
    return cell;
}

// Seeded stars between the catalogue limit (magnitude 4.5) and about magnitude 7.2.
// One candidate per cube cell. Occupancy follows solid angle, so face corners do not look denser.
float3 NightFaintStars(float3 ray, float sigma, float energy, float cells, uint seed)
{
    NightCell cell = NightCubeCell(ray, cells, seed);
    float3 star = cell.Star;
    float inverseLength = cell.InverseLength;
    float3 delta = ray - star;
    float distanceSquared = dot(delta, delta);
    [branch] if (distanceSquared >= 9 * sigma * sigma)
        return 0;
    uint k = Hash(cell.Hash ^ 0x9e3779b9u);
    float latitude = dot(star, float3(-0.8676661490, 0.4559837762, 0.1980763734));
    float occupancy = (0.34 + 0.66 * exp(-abs(latitude) * 5)) * inverseLength * inverseLength * inverseLength;
    if ((k & 1023) / 1024.0 >= occupancy)
        return 0;
    // Star counts grow by about 10^(0.5 m). The cap keeps the catalogue stars dominant.
    float flux = min(0.00132 * pow(max(((k >> 10) & 1023) / 1023.0, 0.001), -0.8), 0.0159);
    float tint = ((k >> 20) & 255) / 255.0;
    float3 colour = lerp(float3(0.82, 0.96, 1.42), float3(1.35, 0.93, 0.62), tint * tint);
    return colour * (flux * energy * exp(-0.5 * distanceSquared / (sigma * sigma)));
}

// Dense points relative to the band brightness. They fade out before the grid falls below the filter.
float3 NightStarDust(float3 ray, float sigma, float cells, uint seed)
{
    NightCell cell = NightCubeCell(ray, cells, seed);
    float3 delta = ray - cell.Star;
    float falloff = exp(-0.5 * dot(delta, delta) / (sigma * sigma));
    uint k = Hash(cell.Hash ^ 0x9e3779b9u);
    float size = (k & 1023) / 1023.0;
    float tint = ((k >> 10) & 1023) / 1023.0;
    // Three filter widths must fit into the margin around the star.
    float visible = saturate(2 - 7 * sigma * cells);
    return lerp(float3(0.85, 0.97, 1.35), float3(1.3, 0.94, 0.65), tint) *
        (visible * falloff * (4.5 * size * size * size * size * size * size));
}

// Elliptical source: unit centre, unit major axis, inverse squared radii.
float NightEllipse(float3 g, float3 centre, float3 major, float2 inverseSquared)
{
    float3 delta = g - centre;
    float along = dot(delta, major);
    float across = max(dot(delta, delta) - along * along, 0);
    return exp(-along * along * inverseSquared.x - across * inverseSquared.y);
}

float3 NightGalaxy(float3 g, bool emission)
{
    float latitude = g.z;
    float3 light = 0;
    [branch] if (abs(latitude) < 0.45)
    {
        float inPlane = sqrt(max(1 - latitude * latitude, 0.0001));
        float centre = g.x / inPlane;
        float3 warp = float3(NightNoise(g * 6 + 3.1), NightNoise(g * 6 + 41.7), NightNoise(g * 6 + 83.9)) - 0.5;
        float3 q = g + 0.11 * warp;
        float height = latitude + 0.05 * warp.z;

        // Thin and thick disk, brighter towards the centre than towards the outer rim.
        float disk = (0.36 + 0.64 * smoothstep(-0.9, 0.95, centre)) *
            (0.72 * exp(-height * height * 230) + 0.33 * exp(-abs(height) * 9.5));
        float bulge = exp(-max(1 - centre, 0) * 15 - abs(height) * 9);
        float clouds = NightFractal(q * 11, 5);
        float patches = 0.42 + 1.35 * smoothstep(0.34, 0.70, clouds);

        // Dust concentrates near the plane. The lane splits the inner band like the Great Rift.
        float fibres = NightFractal(q * float3(9, 9, 17) + 57.3, 5);
        float ridge = 1 - abs(2 * fibres - 1);
        float inner = smoothstep(-0.1, 0.8, centre);
        float lane = height - 0.018;
        float dust = exp(-lane * lane * 330) * (0.45 + 0.75 * inner) * smoothstep(0.55, 0.98, ridge) +
            0.8 * exp(-lane * lane * 2600) * inner * smoothstep(0.34, 0.66, fibres) +
            exp(-height * height * 60) * 0.5 * smoothstep(0.66, 0.98, ridge);
        float3 transmission = exp(-dust * 1.9 * float3(0.78, 1.0, 1.32));

        light = (float3(0.135, 0.155, 0.200) * disk * patches + float3(0.330, 0.240, 0.150) * bulge *
            (0.55 + 0.45 * patches)) * transmission;
        light *= 1 - smoothstep(0.30, 0.45, abs(latitude));

        // Emission nebulae: Lagoon/Eagle, Carina, North America, Rosette and Orion.
        float glow = !emission ? 0 : 0.8 * NightEllipse(g, float3(0.9943, 0.1045, -0.0209), float3(-0.1045, 0.9945, 0), float2(900, 2600)) +
            0.7 * NightEllipse(g, float3(0.9563, 0.2924, 0.0140), float3(0, 0, 1), float2(2200, 3600)) +
            1.4 * NightEllipse(g, float3(0.2985, -0.9544, -0.0105), float3(0.9545, 0.2985, 0), float2(1300, 2400)) +
            0.7 * NightEllipse(g, float3(0.0871, 0.9961, -0.0105), float3(0, 0, 1), float2(900, 1800)) +
            0.4 * NightEllipse(g, float3(-0.8956, -0.4434, -0.0349), float3(0, 0, 1), float2(2200, 2200)) +
            0.65 * NightEllipse(g, float3(-0.8249, -0.4573, -0.3322), float3(0, 0, 1), float2(5200, 9000));
        [branch] if (glow > 0.004)
        {
            // Raising the soft ellipse to a noisy threshold gives filaments instead of a disc.
            float filaments = NightFractal(g * 70, 4);
            float body = glow * smoothstep(0.62 - 0.45 * saturate(glow), 0.95 - 0.25 * saturate(glow), filaments + 0.25 * saturate(glow));
            light += body * lerp(float3(0.26, 0.055, 0.085), float3(0.30, 0.20, 0.24), smoothstep(0.55, 1.1, body));
        }
    }
    else
    {
        // Both Magellanic Clouds lie outside the band.
        float large = NightEllipse(g, float3(0.1530, -0.8256, -0.5432), float3(0.9832, 0.1822, 0), float2(260, 520));
        float small = NightEllipse(g, float3(0.3877, -0.6016, -0.6984), float3(0, -0.7577, 0.6526), float2(900, 1900));
        [branch] if (large + small > 0.002)
            light = float3(0.070, 0.077, 0.094) * (large + 0.7 * small) *
                (0.35 + 1.3 * smoothstep(0.3, 0.75, NightFractal(g * 34, 3)));
    }
    return light;
}

// Version 3 replaces the six emission patches of version 2 with the nebula table.
float4 NightSkyV2Radiance(float3 ray, float pixelRadius, float starStrength, float backgroundStrength, bool nebulae)
{
    // Sharper than V1 but wide enough that a moving camera does not make stars flicker.
    float sigma = clamp(0.85 * pixelRadius, 0.0005, 0.02);
    // Preserve integrated point-source brightness as the pixel footprint changes.
    float energy = min(1.0, 0.0000007 / (sigma * sigma));
    float3 stars = 0;
    [branch] if (starStrength > 0)
        stars = starStrength * NightStarGain * (NightCatalogueStars(ray, sigma, energy) +
            NightFaintStars(ray, sigma, energy, 96, 0x51a7u) + NightFaintStars(ray, sigma, energy, 71, 0x2c9e35u));
    float3 background = 0;
    [branch] if (backgroundStrength > 0)
    {
        background = NightGalaxy(NightGalactic(ray), !nebulae);
        // The brightest unresolved stars sparkle inside the band. Dust dims them with the band itself.
        [branch] if (background.g > 0.002)
            background += background * (NightStarDust(ray, sigma, 157, 0x7f4a11u) +
                NightStarDust(ray, sigma, 211, 0x13c6e9u));
        [branch] if (nebulae)
            background += NightNebulae(ray, pixelRadius);
    }
    return float4(stars + backgroundStrength * background, dot(stars, float3(0.2126, 0.7152, 0.0722)));
}
#endif
