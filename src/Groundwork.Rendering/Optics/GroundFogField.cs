using System.Numerics;

namespace Groundwork.Rendering.Optics;

/// <summary>Allocation-free local fog coefficients for the shared optical integration.
/// No terrain queries, brick requests, retained state, resources or exposure are introduced.</summary>
public static class GroundFogField
{
    /// <summary>Evaluate canonical planet position, never global Y or a rebased position.
    /// The caller must supply terrain for this footprint from its admitted immutable terrain snapshot.
    /// Missing or stale coverage returns an empty medium; it does not certify empty space or request terrain.
    /// Invalid profiles/coordinates or malformed current terrain return false with zero output.</summary>
    public static bool TryDensity(in GroundFogProfile profile, float planetRadiusMeters,
        Vector3 planetPositionMeters, in GroundFogTerrainSample terrain, ulong expectedTerrainRevision,
        out float density)
    {
        density = 0;
        if (!profile.IsValid(planetRadiusMeters) || !Finite(planetPositionMeters))
            return false;
        if (!terrain.IsCovered || terrain.Revision != expectedTerrainRevision)
            return true;
        if (!double.IsFinite(terrain.TerrainAltitudeMeters) ||
            terrain.TerrainAltitudeMeters <= -planetRadiusMeters ||
            terrain.TerrainAltitudeMeters > planetRadiusMeters)
            return false;

        var x = (double)planetPositionMeters.X;
        var y = (double)planetPositionMeters.Y;
        var z = (double)planetPositionMeters.Z;
        var radialAltitude = Math.Sqrt(x * x + y * y + z * z) - planetRadiusMeters;
        var radialRange = (double)profile.MaximumRadialAltitudeMeters - profile.MinimumRadialAltitudeMeters;
        var radialHeight = (radialAltitude - profile.MinimumRadialAltitudeMeters) / radialRange;
        var heightAboveTerrain = radialAltitude - terrain.TerrainAltitudeMeters;
        if (profile.Density == 0 || radialHeight <= 0 || radialHeight >= 1 ||
            heightAboveTerrain < 0 || heightAboveTerrain >= profile.MaximumHeightAboveTerrainMeters)
            return true;

        var terrainHeight = Math.Clamp(
            (terrain.TerrainAltitudeMeters - profile.MinimumRadialAltitudeMeters) / radialRange, 0, 1);
        var blend = profile.EffectiveMountainHazeBlend;
        var regionalWeight = blend == 0
            ? 1 - SmoothStep(terrainHeight)
            : SmoothStep(terrainHeight);
        var height = heightAboveTerrain / profile.MaximumHeightAboveTerrainMeters;
        var verticalWeight = (1 - height) * (1 - height);
        if (blend == 0)
            verticalWeight *= Math.Exp(-4 * height);
        // Finite radial support fades continuously; terrain height independently shapes local vertical density.
        var radialEnvelope = SmoothStep(radialHeight / 0.1) * SmoothStep((1 - radialHeight) / 0.1);
        if (blend is > 0 and < 1)
        {
            // Interpolate complete endpoint densities, not their independent factors.
            var mountain = profile.Density * SmoothStep(terrainHeight) * verticalWeight * radialEnvelope;
            var valley = profile.Density * (1 - SmoothStep(terrainHeight)) *
                (verticalWeight * Math.Exp(-4 * height)) * radialEnvelope;
            density = (float)((1 - blend) * valley + blend * mountain);
        }
        else
            density = (float)(profile.Density * regionalWeight * verticalWeight * radialEnvelope);
        return true;
    }

    /// <summary>Return local fog-only coefficients. Sum coextensive atmosphere, cloud and aurora coefficients
    /// before the common optical step; this function performs no integration or depth admission.</summary>
    public static bool TrySample(in GroundFogProfile profile, float planetRadiusMeters,
        Vector3 planetPositionMeters, in GroundFogTerrainSample terrain, ulong expectedTerrainRevision,
        out OpticalMedium medium)
    {
        medium = default;
        if (!TryDensity(profile, planetRadiusMeters, planetPositionMeters, terrain, expectedTerrainRevision, out var density))
            return false;
        medium = new(profile.ExtinctionPerMeter * density, profile.SourceRadiancePerMeter * density);
        return true;
    }

    private static double SmoothStep(double value)
    {
        var t = Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static bool Finite(Vector3 point) =>
        float.IsFinite(point.X) && float.IsFinite(point.Y) && float.IsFinite(point.Z);
}
