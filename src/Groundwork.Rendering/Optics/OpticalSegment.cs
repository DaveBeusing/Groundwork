using System.Numerics;

namespace Groundwork.Rendering.Optics;

/// <summary>Integrated, premultiplied linear HDR RGB radiance and RGB transmittance for one ray interval.
/// Transmittance is not alpha. Values contain no exposure or display transfer.</summary>
public readonly record struct OpticalSegment(Vector3 Radiance, Vector3 Transmittance)
{
    public static OpticalSegment Identity => new(Vector3.Zero, Vector3.One);

    public bool IsValid => OpticalComposition.IsNonnegativeFinite(Radiance) &&
        OpticalComposition.IsNonnegativeFinite(Transmittance) &&
        Transmittance.X <= 1 && Transmittance.Y <= 1 && Transmittance.Z <= 1;
}
