using System.Numerics;

namespace Groundwork.Rendering.Celestial;

/// <summary>J2000 equatorial directions: +X is RA 0 h, +Y north, +Z RA 18 h.
/// Increasing RA runs left in a north-up outward view with right = cross(forward, up).
/// These distant directions have no parallax, refraction, proper motion or observer translation.</summary>
public static class CelestialCoordinates
{
    public static bool TryDirection(double rightAscensionHours, double declinationDegrees, out Vector3 direction)
    {
        direction = default;
        if (!double.IsFinite(rightAscensionHours) || rightAscensionHours is < 0 or >= 24 ||
            !double.IsFinite(declinationDegrees) || declinationDegrees is < -90 or > 90)
            return false;
        var ra = rightAscensionHours * (Math.PI / 12);
        var dec = declinationDegrees * (Math.PI / 180);
        var cosine = Math.Cos(dec);
        direction = new((float)(cosine * Math.Cos(ra)), (float)Math.Sin(dec), (float)(-cosine * Math.Sin(ra)));
        return true;
    }

    /// <summary>Rotates a unit celestial direction into planet axes; translation/rebase is deliberately absent.
    /// Accepted length roundoff is normalized, as in the renderer's celestial inputs.</summary>
    public static bool TryToPlanet(Vector3 direction, Quaternion celestialToPlanet, out Vector3 planetDirection)
    {
        planetDirection = default;
        if (!IsUnit(direction) || !float.IsFinite(celestialToPlanet.LengthSquared()) ||
            MathF.Abs(celestialToPlanet.LengthSquared() - 1) > 0.0001f)
            return false;
        planetDirection = Vector3.Transform(Vector3.Normalize(direction), Quaternion.Normalize(celestialToPlanet));
        return true;
    }

    /// <summary>J2000 equatorial to conventional galactic Cartesian axes (+X centre, +Z north pole).</summary>
    public static bool TryToGalactic(Vector3 direction, out Vector3 galacticDirection)
    {
        galacticDirection = default;
        if (!IsUnit(direction))
            return false;
        galacticDirection = new(
            -0.0548755604f * direction.X - 0.4838350155f * direction.Y + 0.8734370902f * direction.Z,
             0.4941094279f * direction.X + 0.7469822445f * direction.Y + 0.4448296300f * direction.Z,
            -0.8676661490f * direction.X + 0.4559837762f * direction.Y + 0.1980763734f * direction.Z);
        return true;
    }

    internal static bool IsUnit(Vector3 value) => float.IsFinite(value.LengthSquared()) &&
        MathF.Abs(value.LengthSquared() - 1) <= 0.0001f;
}
