// Local medium only. Missing/uncertain prepared height data contributes ZERO fog;
// it grants no depth, raster, residency, publication or empty-space authority.
float GroundFogCellUpper(uint column, uint row)
{
    // All root-CBV vector addresses are fixed, including dynamic cell selection.
    float4 values = row == 0 ? GroundFogHeights0 : row == 1 ? GroundFogHeights1 :
        row == 2 ? GroundFogHeights2 : GroundFogHeights3;
    return column == 0 ? values.x : column == 1 ? values.y : column == 2 ? values.z : values.w;
}
bool GroundFogCellKnown(uint column, uint row)
{
    return (((uint)GroundFogSource.w >> (row * 4 + column)) & 1u) != 0;
}
float GroundFogVertexUpper(int2 vertex)
{
    float upper = -1;
    [unroll] for (int dy = -1; dy <= 0; dy++)
    [unroll] for (int dx = -1; dx <= 0; dx++)
    {
        int2 cell = vertex + int2(dx, dy);
        if (all(cell >= 0) && all(cell < 4) && GroundFogCellKnown((uint)cell.x, (uint)cell.y))
            upper = max(upper, GroundFogCellUpper((uint)cell.x, (uint)cell.y));
    }
    return upper;
}
float GroundFogSmooth(float value)
{
    float t = saturate(value);
    return t * t * (3 - 2 * t);
}
float GroundFogDensity(float3 position)
{
    if (GroundFogRadial.w <= 0 || !ForegroundPoint3(position) || position.y <= 0) return 0;
    float2 u = ForegroundDivide(position.xx, position.yy);
    float2 v = ForegroundDivide(position.zz, position.yy);
    float2 uWidth = ForegroundSubtract(GroundFogChart.yy, GroundFogChart.xx);
    float2 vWidth = ForegroundSubtract(GroundFogChart.ww, GroundFogChart.zz);
    float2 cu = ForegroundMultiply(ForegroundDivide(ForegroundSubtract(u, GroundFogChart.xx), uWidth), float2(4,4));
    float2 cv = ForegroundMultiply(ForegroundDivide(ForegroundSubtract(v, GroundFogChart.zz), vWidth), float2(4,4));
    if (!ForegroundFinite(cu) || !ForegroundFinite(cv) || cu.x <= 0 || cu.y >= 4 || cv.x <= 0 || cv.y >= 4) return 0;
    float upper = -1;
    float distanceToUnknown = min(min(cu.x, 4 - cu.y), min(cv.x, 4 - cv.y));
    [unroll] for (uint row = 0; row < 4; row++)
    [unroll] for (uint column = 0; column < 4; column++)
    {
        bool overlaps = cu.x <= column + 1 && cu.y >= column && cv.x <= row + 1 && cv.y >= row;
        bool known = GroundFogCellKnown(column, row);
        if (overlaps)
        {
            if (!known) return 0;
            upper = max(upper, GroundFogCellUpper(column, row));
        }
        if (!known)
        {
            // Minimum L-infinity distance of the entire uncertain sample chart
            // to this missing rectangle. No cbuffer array/vector indexing.
            float du = max(0, max(column - cu.y, cu.x - (column + 1)));
            float dv = max(0, max(row - cv.y, cv.x - (row + 1)));
            distanceToUnknown = min(distanceToUnknown, max(du, dv));
        }
    }
    if (upper <= -1) return 0;
    precise float2 chart = float2(cu.x * .5 + cu.y * .5, cv.x * .5 + cv.y * .5);
    chart = clamp(chart, float2(cu.x, cv.x), float2(cu.y, cv.y));
    uint2 cell = min((uint2)floor(chart), uint2(3,3));
    float2 fraction = saturate(chart - cell);
    // A vertex maximum includes every incident known cell. Neighbouring cells
    // share identical edge endpoints, so the proxy is continuous across them.
    float h00 = GroundFogVertexUpper(int2(cell));
    float h10 = GroundFogVertexUpper(int2(cell) + int2(1,0));
    float h01 = GroundFogVertexUpper(int2(cell) + int2(0,1));
    float h11 = GroundFogVertexUpper(int2(cell) + int2(1,1));
    precise float terrainUpper = lerp(lerp(h00, h10, fraction.x), lerp(h01, h11, fraction.x), fraction.y);
    terrainUpper = ForegroundUp(max(terrainUpper, upper));
    float2 radialAltitude = ForegroundSubtract(ForegroundSqrt(ForegroundDot(position, position)), float2(1,1));
    if (!ForegroundFinite(radialAltitude) || radialAltitude.x <= GroundFogRadial.x ||
        radialAltitude.y >= GroundFogRadial.y || radialAltitude.x < terrainUpper) return 0;
    float2 heightAboveTerrain = ForegroundSubtract(radialAltitude, terrainUpper.xx);
    if (!ForegroundFinite(heightAboveTerrain) || heightAboveTerrain.x < 0 ||
        heightAboveTerrain.y >= GroundFogRadial.z) return 0;
    float radialRange = GroundFogRadial.y - GroundFogRadial.x;
    float radialHeight = (radialAltitude.x - GroundFogRadial.x) / radialRange;
    float above = heightAboveTerrain.x / GroundFogRadial.z;
    if (above < 0 || above >= 1) return 0;
    float terrainHeight = saturate((terrainUpper - GroundFogRadial.x) / radialRange);
    float regional = GroundFogExtinction.w == 0 ? 1 - GroundFogSmooth(terrainHeight) : GroundFogSmooth(terrainHeight);
    float vertical = (1 - above) * (1 - above);
    if (GroundFogExtinction.w == 0) vertical *= exp(-4 * above);
    float envelope = GroundFogSmooth(radialHeight * 10) * GroundFogSmooth((1 - radialHeight) * 10);
    // One eighth of a prepared cell fades inward near the field or missing data.
    float density = GroundFogRadial.w * regional * vertical * envelope * GroundFogSmooth(distanceToUnknown * 8);
    if (GroundFogExtinction.w > 0 && GroundFogExtinction.w < 1)
    {
        // Blend complete formations; multiplying blended factors creates cross terms.
        float valley = GroundFogRadial.w * (1 - GroundFogSmooth(terrainHeight)) *
            (vertical * exp(-4 * above)) * envelope * GroundFogSmooth(distanceToUnknown * 8);
        density = (1 - GroundFogExtinction.w) * valley + GroundFogExtinction.w * density;
    }
    return isfinite(density) ? saturate(density) : 0;
}
