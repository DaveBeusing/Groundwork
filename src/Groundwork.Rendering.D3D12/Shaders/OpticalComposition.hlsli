// Scene-linear coefficient integration shared by finite optical media.
// Local coextensive media sum sigma and j before this step. No exposure/tonemap here.
#ifndef GROUNDWORK_OPTICAL_COMPOSITION
#define GROUNDWORK_OPTICAL_COMPOSITION
struct OpticalSegment
{
    float3 radiance;
    float3 transmission;
};
OpticalSegment OpticalIdentity()
{
    OpticalSegment value;
    value.radiance = 0;
    value.transmission = 1;
    return value;
}
float OpticalSourceIntegral(float sigma, float distance)
{
    float tau = sigma * distance;
    // Stable continuous limit through pure emission; no division by zero.
    if (tau < 0.0001)
        return distance * (1 - tau * (0.5 - tau * (1.0 / 6 - tau / 24)));
    return (1 - exp(-tau)) / sigma;
}
OpticalSegment OpticalHomogeneous(float3 sigma, float3 source, float distance)
{
    OpticalSegment value;
    value.transmission = exp(-sigma * distance);
    value.radiance = source * float3(OpticalSourceIntegral(sigma.x, distance),
        OpticalSourceIntegral(sigma.y, distance), OpticalSourceIntegral(sigma.z, distance));
    return value;
}
void OpticalAccumulate(inout OpticalSegment front, OpticalSegment back)
{
    front.radiance += front.transmission * back.radiance;
    front.transmission *= back.transmission;
}
#endif
