using System.Numerics;

namespace Groundwork.Rendering.Optics;

/// <summary>Homogeneous extinction in inverse metres and emitted/in-scattered linear RGB radiance per metre.
/// Source includes lighting and phase evaluation; extinction includes both absorption and scattering.</summary>
public readonly record struct OpticalMedium(Vector3 ExtinctionPerMeter, Vector3 SourceRadiancePerMeter)
{
    public bool IsValid => OpticalComposition.IsNonnegativeFinite(ExtinctionPerMeter) &&
        OpticalComposition.IsNonnegativeFinite(SourceRadiancePerMeter);
}
