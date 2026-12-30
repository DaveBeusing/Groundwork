// Dissolves opaque props without blending. The frame constants of the including shader hold the fade.
void ClipPropFade(float2 pixel, float3 local)
{
    float remaining = 1 - saturate((distance(local, PropFadeEye) - PropFadeBegin) * PropFadeInverseLength);
    // Interleaved gradient noise in [0, 1). It depends only on the pixel, so repeated draws discard the same pixels.
    float threshold = frac(52.9829189 * frac(dot(floor(pixel), float2(0.06711056, 0.00583715))));
    // Zero progress discards every pixel and full progress discards none.
    clip(PropFadeProgress * remaining > threshold ? 1 : -1);
}
