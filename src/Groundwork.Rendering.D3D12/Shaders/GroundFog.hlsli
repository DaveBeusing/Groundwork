// Local medium only. Missing/uncertain prepared height data contributes ZERO fog;
// it grants no depth, raster, residency, publication or empty-space authority.
bool GroundFogCellKnown(uint column, uint row)
{
    return (((uint)GroundFogSource.w >> (row * 4 + column)) & 1u) != 0;
}
// Heights of a prepared row at the columns before, at and after the given one.
// -1 marks a missing cell or one outside the prepared field. Real heights are far above it.
float3 GroundFogRowUpper(int row, uint column)
{
    if (row < 0 || row > 3) return -1;
    // All root-CBV vector addresses are fixed, including dynamic cell selection.
    float4 heights = row == 0 ? GroundFogHeights0 : row == 1 ? GroundFogHeights1 :
        row == 2 ? GroundFogHeights2 : GroundFogHeights3;
    bool4 known = (((uint)GroundFogSource.w >> ((uint)row * 4)) & uint4(1, 2, 4, 8)) != 0;
    heights = select(known, max(heights, -1), float4(-1, -1, -1, -1));
    return column == 0 ? float3(-1, heights.xy) : column == 1 ? heights.xyz :
        column == 2 ? heights.yzw : float3(heights.zw, -1);
}
float GroundFogSmooth(float value)
{
    float t = saturate(value);
    return t * t * (3 - 2 * t);
}
// Clip the ray to the convex region that holds all fog: the prepared chart, below the
// highest fog column. The margin exceeds the rounding of this plain arithmetic, so
// GroundFogDensity is zero outside the returned range.
bool TryGroundFogRange(float3 eye, float3 ray, float farDistance, out float2 range)
{
    range = 0;
    if (GroundFogRadial.w <= 0) return false;
    const float margin = 0.00001;
    float4 heights = max(max(GroundFogHeights0, GroundFogHeights1), max(GroundFogHeights2, GroundFogHeights3));
    float terrain = max(max(heights.x, heights.y), max(heights.z, heights.w));
    float2 roots;
    if (!OpticalSphere(eye, ray, 1 + margin + min(GroundFogRadial.y, terrain + GroundFogRadial.z), roots)) return false;
    float low = max(0, roots.x);
    float high = min(farDistance, roots.y);
    // Each chart side is a plane through the planet centre. Inside values are positive.
    float4 sides = GroundFogChart + float4(-margin, margin, -margin, margin);
    float4 atEye = float4(eye.x - sides.x * eye.y, sides.y * eye.y - eye.x,
        eye.z - sides.z * eye.y, sides.w * eye.y - eye.z);
    float4 along = float4(ray.x - sides.x * ray.y, sides.y * ray.y - ray.x,
        ray.z - sides.z * ray.y, sides.w * ray.y - ray.z);
    [unroll] for (uint side = 0; side < 4; side++)
    {
        if (along[side] == 0)
        {
            if (atEye[side] <= 0) return false;
            continue;
        }
        float crossing = -atEye[side] / along[side];
        if (along[side] > 0) low = max(low, crossing);
        else high = min(high, crossing);
    }
    range = float2(low, high);
    return low < high;
}
float GroundFogDensity(float3 position)
{
    if (GroundFogRadial.w <= 0 || !ForegroundPoint3(position) || position.y <= 0) return 0;
    // One plain division per axis with a fixed margin replaces the interval division.
    // |u| and |v| are at most 1 in the prepared chart. The margin is twice the relative
    // error SM6 permits for rcp, which a driver may use for the quotient.
    const float margin = 0.00000095367431640625;
    float2 uv = position.xz / position.y;
    float2 origin = GroundFogChart.xz;
    float2 cellsPerUnit = 4 / (GroundFogChart.yw - origin);
    float2 centre = (uv - origin) * cellsPerUnit;
    float2 spread = margin * cellsPerUnit + 0.000002;
    float2 cu = float2(centre.x - spread.x, centre.x + spread.x);
    float2 cv = float2(centre.y - spread.y, centre.y + spread.y);
    if (!all(isfinite(float4(cu, cv))) || cu.x <= 0 || cu.y >= 4 || cv.x <= 0 || cv.y >= 4) return 0;
    float distanceToUnknown = min(min(cu.x, 4 - cu.y), min(cv.x, 4 - cv.y));
    // The sample chart is far smaller than a cell and touches at most two per axis.
    uint2 firstCell = (uint2)float2(cu.x, cv.x);
    uint2 lastCell = (uint2)float2(cu.y, cv.y);
    // The touched cells and the four vertices of the cell share these nine heights. Reading each once
    // keeps the shader small: a driver has to compile this function for every place that samples fog.
    uint2 cell = min((uint2)centre, uint2(3,3));
    float3 before = GroundFogRowUpper((int)cell.y - 1, cell.x);
    float3 middle = GroundFogRowUpper((int)cell.y, cell.x);
    float3 after = GroundFogRowUpper((int)cell.y + 1, cell.x);
    float3 firstRow = firstCell.y < cell.y ? before : middle;
    float3 lastRow = lastCell.y > cell.y ? after : middle;
    float4 touched = float4(firstCell.x < cell.x ? firstRow.x : firstRow.y, lastCell.x > cell.x ? firstRow.z : firstRow.y,
        firstCell.x < cell.x ? lastRow.x : lastRow.y, lastCell.x > cell.x ? lastRow.z : lastRow.y);
    if (any(touched <= -1)) return 0;
    float upper = max(max(touched.x, touched.y), max(touched.z, touched.w));
    [branch] if (GroundFogSource.w != 65535)
    {
        [loop] for (uint row = 0; row < 4; row++)
        [loop] for (uint column = 0; column < 4; column++)
        {
            if (GroundFogCellKnown(column, row)) continue;
            // Minimum L-infinity distance of the entire uncertain sample chart
            // to this missing rectangle. No cbuffer array/vector indexing.
            float du = max(0, max(column - cu.y, cu.x - (column + 1)));
            float dv = max(0, max(row - cv.y, cv.x - (row + 1)));
            distanceToUnknown = min(distanceToUnknown, max(du, dv));
        }
    }
    float2 fraction = saturate(centre - cell);
    // A vertex maximum includes every incident known cell. Neighbouring cells
    // share identical edge endpoints, so the proxy is continuous across them.
    float3 lowRow = max(before, middle);
    float3 highRow = max(middle, after);
    float h00 = max(lowRow.x, lowRow.y), h10 = max(lowRow.y, lowRow.z);
    float h01 = max(highRow.x, highRow.y), h11 = max(highRow.y, highRow.z);
    precise float terrainUpper = lerp(lerp(h00, h10, fraction.x), lerp(h01, h11, fraction.x), fraction.y);
    terrainUpper = ForegroundUp(max(terrainUpper, upper));
    // The squared length is below 5 inside the chart. The margin exceeds twelve rounding steps of its root.
    float altitude = length(position) - 1;
    float2 radialAltitude = float2(altitude - 0.0000015, altitude + 0.0000015);
    if (!ForegroundFinite(radialAltitude) || radialAltitude.x <= GroundFogRadial.x ||
        radialAltitude.y >= GroundFogRadial.y) return 0;
    float2 heightAboveTerrain = ForegroundSubtract(radialAltitude, terrainUpper.xx);
    if (!ForegroundFinite(heightAboveTerrain) || heightAboveTerrain.y >= GroundFogRadial.z) return 0;
    float radialRange = GroundFogRadial.y - GroundFogRadial.x;
    float radialHeight = (radialAltitude.x - GroundFogRadial.x) / radialRange;
    // The prepared height is the highest ground of a wide cell, so most real ground lies
    // below it. Fog keeps its full density down to one profile height below, then fades out
    // over the next one. Scene depth clips the ray at the real ground.
    float above = heightAboveTerrain.x / GroundFogRadial.z;
    if (above <= -2 || above >= 1) return 0;
    float below = 1 - GroundFogSmooth(-1 - above);
    above = max(above, 0);
    float terrainHeight = saturate((terrainUpper - GroundFogRadial.x) / radialRange);
    float regional = GroundFogExtinction.w == 0 ? 1 - GroundFogSmooth(terrainHeight) : GroundFogSmooth(terrainHeight);
    float vertical = (1 - above) * (1 - above);
    if (GroundFogExtinction.w == 0) vertical *= exp(-4 * above);
    float envelope = GroundFogSmooth(radialHeight * 10) * GroundFogSmooth((1 - radialHeight) * 10);
    // The fog fades over one whole prepared cell near the field edge or missing data.
    envelope *= below * GroundFogSmooth(distanceToUnknown);
    float density = GroundFogRadial.w * regional * vertical * envelope;
    if (GroundFogExtinction.w > 0 && GroundFogExtinction.w < 1)
    {
        // Blend complete formations; multiplying blended factors creates cross terms.
        float valley = GroundFogRadial.w * (1 - GroundFogSmooth(terrainHeight)) *
            (vertical * exp(-4 * above)) * envelope;
        density = (1 - GroundFogExtinction.w) * valley + GroundFogExtinction.w * density;
    }
    return isfinite(density) ? saturate(density) : 0;
}
#if defined(SCENE_COLOR_OUTPUT)
// Fog in front of a pixel that has no proof for the other media. The prepared chart lies
// inside the fine terrain box and the depth buffer holds the nearest surface, so this short
// part of the ray needs neither the sky proof nor an opaque hit inside the box.
// Returns premultiplied radiance and transmission.
OpticalSegment GroundFogInFront(float depth, float3 eye, float3 ray, float rayLength)
{
    OpticalSegment result = OpticalIdentity();
    if (GroundFogRadial.w <= 0 || VolumeDepthProjection.z == 2 || !(VolumeDepthProjection.y > 0)) return result;
    float surface = 1e10;
    if (depth < 1 && VolumeDepthProjection.z == 3)
        surface = VolumeDepthProjection.y / (depth + VolumeDepthProjection.x);
    else if (depth < 1)
    {
        float delta = depth - VolumeDepthProjection.x;
        float2 origin = float2(VolumeDepthOrigin.x + VolumeDepthOrigin.y, VolumeDepthOrigin.z + VolumeDepthOrigin.w) * 0.5;
        float2 direction = float2(VolumeDepthDirection.x + VolumeDepthDirection.y,
            VolumeDepthDirection.z + VolumeDepthDirection.w) * 0.5;
        surface = (origin.x - delta * origin.y) / (delta * direction.y - direction.x) / VolumeDepthProjection.y;
        if (!(surface > 0)) return result;
    }
    float2 range;
    if (!TryGroundFogRange(eye, ray, surface, range)) return result;
#if defined(LAYERED_CLOUDS)
    // Six midpoints stay within two display steps of 64 at the 99.9th percentile.
    const uint steps = 6;
#else
    const uint steps = 12;
#endif
    float stepSize = (range.y - range.x) / steps;
    [loop] for (uint sample = 0; sample < steps; sample++)
    {
        float density = GroundFogDensity(eye + ray * (range.x + (sample + 0.5) * stepSize));
        OpticalAccumulate(result, OpticalHomogeneous(density * GroundFogExtinction.rgb,
            density * GroundFogSource.rgb, stepSize * rayLength));
    }
    return result;
}
// The blend unit has one coverage, so coloured extinction uses its mean.
float4 GroundFogCoverage(OpticalSegment fog, float share)
{
    float3 radiance = fog.radiance * OpticalParameters.z;
    if (!all(isfinite(radiance)) || any(radiance < 0)) return 0;
    return float4(min(radiance, 65504), 1 - dot(fog.transmission, 1.0 / 3)) * share;
}
#endif
