using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>Immutable procedural aurora inputs. Simulation time is caller-owned and independent of display frames.</summary>
/// <param name="MagneticToPlanet">Unit quaternion rotating magnetic +Y north and +X zero longitude into planet axes.</param>
/// <param name="SimulationTimeSeconds">Finite nonnegative simulation seconds; equal values preserve the paused field.</param>
/// <param name="Seed">Stable recipe seed, independent of camera position and rebase.</param>
/// <param name="Activity">Emission and oval activity between zero and one; zero emits no light.</param>
/// <param name="BaseAltitudeMeters">Finite shell base above the spherical planet surface.</param>
/// <param name="ThicknessMeters">Finite shell thickness. Base and thickness are at least 0.0001 planet radii.</param>
/// <param name="EmissionRadiance">Independent scene-linear emission scale between zero and sixteen.
/// This is a source scale, not a limit on integrated radiance along grazing rays.</param>
public readonly record struct RenderAurora(Quaternion MagneticToPlanet, double SimulationTimeSeconds, uint Seed,
    float Activity, float BaseAltitudeMeters, float ThicknessMeters, float EmissionRadiance = 2)
{
    internal bool IsValid(float planetRadiusMeters) => planetRadiusMeters is >= 1 and <= 1e9f &&
        MathF.Abs(MagneticToPlanet.LengthSquared() - 1) <= 0.0001f &&
        double.IsFinite(SimulationTimeSeconds) && SimulationTimeSeconds >= 0 &&
        Activity is >= 0 and <= 1 && EmissionRadiance is >= 0 and <= 16 &&
        BaseAltitudeMeters / planetRadiusMeters is >= 0.0001f and <= 1 &&
        ThicknessMeters / planetRadiusMeters is >= 0.0001f and <= 0.5f &&
        (double)BaseAltitudeMeters + ThicknessMeters <= planetRadiusMeters;
}
