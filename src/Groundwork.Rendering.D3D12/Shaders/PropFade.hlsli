#ifndef GROUNDWORK_PROP_FADE
#define GROUNDWORK_PROP_FADE
// Interleaved gradient noise in [0, 1). It depends only on the pixel, so repeated draws discard the same pixels.
float PropFadeThreshold(float2 pixel)
{
    return frac(52.9829189 * frac(dot(floor(pixel), float2(0.06711056, 0.00583715))));
}

#if defined(PROP_FADE)
// Dissolves opaque props without blending. The frame constants of the including shader hold the fade.
void ClipPropFade(float2 pixel, float3 local)
{
    float remaining = 1 - saturate((distance(local, PropFadeEye) - PropFadeBegin) * PropFadeInverseLength);
    float shown = PropFadeProgress * remaining;
    float threshold = PropFadeThreshold(pixel);
    // Zero progress discards every pixel and full progress discards none. The near mesh of a blended prop ends at the
    // bound where its far mesh begins, so each of their common pixels shows exactly one of them.
    clip(shown * PropFadeUpper > threshold && shown * PropFadeLower <= threshold ? 1 : -1);
}
#endif
#endif
