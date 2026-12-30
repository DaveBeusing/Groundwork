// Fills the two textures that the density of CloudLayers.hlsli reads.
#define OPTICAL_COMPOSITE 1
#define CLOUD_NOISE_PASS 1
#include "Sky.hlsl"

RWTexture2D<unorm float4> CloudColumnOutput : register(u0);
RWTexture3D<unorm float> CloudBulgeOutput : register(u1);

// Once per frame: wind, weather and camera change the columns.
[numthreads(8, 8, 1)]
void CloudColumnsCS(uint2 texel : SV_DispatchThreadID)
{
    float2 place = (float2(texel) + 0.5) / CLOUD_COLUMN_TEXELS;
    float4 columns = 0;
    // The corners lie outside the map. Two texels more serve the filter.
    if (length(2 * place - 1) < 1 + 4.0 / CLOUD_COLUMN_TEXELS)
    {
        float3 direction = CloudColumnDirection(CloudColumns, place);
        [unroll] for (uint layer = 0; layer < CLOUD_LAYER_COUNT; layer++)
            [branch] if (CloudStack.Shell[layer].z > 0) columns[layer] = CloudColumnField(CloudStack, layer, direction);
    }
    CloudColumnOutput[texel] = columns;
}

// Once for each device: no input at all.
[numthreads(4, 4, 4)]
void CloudBulgesCS(uint3 texel : SV_DispatchThreadID)
{
    CloudBulgeOutput[texel] = CloudBulgeField((float3(texel) + 0.5) * CLOUD_BULGE_PERIOD / CLOUD_BULGE_TEXELS);
}
