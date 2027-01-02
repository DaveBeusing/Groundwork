using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

/// <summary>CPU reference of SkyHaze.hlsl in double precision, and a fine integral of the same air.</summary>
internal static class SkyHazeReference
{
    private static readonly double[] Nodes = [0.0694318442, 0.3300094782, 0.6699905218, 0.9305681558];
    private static readonly double[] Weights = [0.1739274226, 0.3260725774, 0.3260725774, 0.1739274226];

    internal readonly record struct Air(Vector3 Light, Vector3 Keep);

    /// <summary>The value of the shader. <paramref name="twilight"/> selects the sky with a soft edge of the planet shadow.</summary>
    internal static Air Drawn(in RenderSky sky, Vector3 ray, double surfaceMeters, bool twilight = true)
    {
        if (sky.Haze is { ClearMeters: > 0 } haze)
        {
            var share = Math.Clamp(surfaceMeters / haze.ClearMeters, 0, 1);
            surfaceMeters *= share * share * (3 - 2 * share);
        }
        return Integrate(sky, ray, surfaceMeters, null, twilight);
    }

    internal static Air Exact(in RenderSky sky, Vector3 ray, double surfaceMeters) => Integrate(sky, ray, surfaceMeters, 600, true);

    internal static int Samples(in RenderSky sky, double spanMeters)
    {
        var density = 1.0 / Math.Min(sky.RayleighHeightMeters, sky.AerosolHeightMeters);
        var loss = sky.RayleighExtinction + sky.AerosolExtinction;
        var reach = spanMeters * Math.Max(density, Math.Max(loss.X, Math.Max(loss.Y, loss.Z)));
        return reach < .5 ? 2 : reach < 2 ? 4 : 8;
    }

    private static Air Integrate(in RenderSky sky, Vector3 ray, double surface, int? fine, bool twilight)
    {
        double ex = sky.EyeMeters.X, ey = sky.EyeMeters.Y, ez = sky.EyeMeters.Z;
        double planet = sky.PlanetRadiusMeters, top = sky.AtmosphereRadiusMeters;
        var eyeRadius = Math.Sqrt(ex * ex + ey * ey + ez * ez);
        if (eyeRadius < planet)
            (ex, ey, ez, eyeRadius) = (ex * planet / eyeRadius, ey * planet / eyeRadius, ez * planet / eyeRadius, planet);
        double rx = ray.X, ry = ray.Y, rz = ray.Z;
        var unit = 1 / Math.Sqrt(rx * rx + ry * ry + rz * rz);
        (rx, ry, rz) = (rx * unit, ry * unit, rz * unit);
        double sx = sky.SunDirection.X, sy = sky.SunDirection.Y, sz = sky.SunDirection.Z;
        unit = 1 / Math.Sqrt(sx * sx + sy * sy + sz * sz);
        (sx, sy, sz) = (sx * unit, sy * unit, sz * unit);

        var along = ex * rx + ey * ry + ez * rz;
        var inside = along * along - eyeRadius * eyeRadius + top * top;
        if (inside <= 0)
            return new(Vector3.Zero, Vector3.One);
        var start = Math.Max(-along - Math.Sqrt(inside), 0);
        var span = Math.Max(0, Math.Min(-along + Math.Sqrt(inside), surface) - start);
        var samples = fine ?? Samples(sky, span);
        var step = span / samples;
        var mu = rx * sx + ry * sy + rz * sz;
        var phaseR = .0596831 * (1 + mu * mu);
        var phaseA = .0286479 * Math.Pow(Math.Max(1.64 - 1.6 * mu, .04), -1.5);
        double depthR = 0, depthA = 0, red = 0, green = 0, blue = 0;
        for (var index = 0; index < samples; index++)
        {
            var distance = start + (index + .5) * step;
            double x = ex + rx * distance, y = ey + ry * distance, z = ez + rz * distance;
            var radius = Math.Sqrt(x * x + y * y + z * z);
            var toSun = x * sx + y * sy + z * sz;
            var densityR = Density(radius, sky.RayleighHeightMeters) * step;
            var densityA = Density(radius, sky.AerosolHeightMeters) * step;
            var horizon = Math.Sqrt(Math.Max(radius * radius - planet * planet, 0));
            double visibility;
            if (twilight)
            {
                var disk = Math.Sin(sky.SunAngularRadius);
                var share = Math.Clamp(((toSun + horizon) / radius + disk) / (2 * disk), 0, 1);
                visibility = share * share * (3 - 2 * share);
            }
            else
                visibility = toSun < 0 && radius * radius - toSun * toSun < planet * planet ? 0 : 1;
            if (visibility > 0)
            {
                var exit = -toSun + Math.Sqrt(Math.Max(toSun * toSun - radius * radius + top * top, 0));
                double sunR = 0, sunA = 0;
                var nodes = fine is null ? 4 : 100;
                for (var node = 0; node < nodes; node++)
                {
                    var middle = fine is null && twilight ? Nodes[node] : (node + .5) / nodes;
                    var weight = (fine is null && twilight ? Weights[node] : 1.0 / nodes) * exit;
                    var travel = middle * exit;
                    var height = Math.Sqrt(Math.Max(radius * radius + travel * (2 * toSun + travel), 0));
                    sunR += Density(height, sky.RayleighHeightMeters) * weight;
                    sunA += Density(height, sky.AerosolHeightMeters) * weight;
                }
                double passR = depthR + densityR / 2 + sunR, passA = depthA + densityA / 2 + sunA;
                red += visibility * Math.Exp(-(passR * sky.RayleighExtinction.X + passA * sky.AerosolExtinction.X)) *
                    (densityR * sky.RayleighScattering.X * phaseR + densityA * sky.AerosolScattering.X * phaseA);
                green += visibility * Math.Exp(-(passR * sky.RayleighExtinction.Y + passA * sky.AerosolExtinction.Y)) *
                    (densityR * sky.RayleighScattering.Y * phaseR + densityA * sky.AerosolScattering.Y * phaseA);
                blue += visibility * Math.Exp(-(passR * sky.RayleighExtinction.Z + passA * sky.AerosolExtinction.Z)) *
                    (densityR * sky.RayleighScattering.Z * phaseR + densityA * sky.AerosolScattering.Z * phaseA);
            }
            depthR += densityR;
            depthA += densityA;
        }
        return new(new Vector3((float)red, (float)green, (float)blue) * sky.SunRadiance, new(
            (float)Math.Exp(-(depthR * sky.RayleighExtinction.X + depthA * sky.AerosolExtinction.X)),
            (float)Math.Exp(-(depthR * sky.RayleighExtinction.Y + depthA * sky.AerosolExtinction.Y)),
            (float)Math.Exp(-(depthR * sky.RayleighExtinction.Z + depthA * sky.AerosolExtinction.Z))));

        double Density(double radius, double height) => Math.Exp(-Math.Max(radius - planet, 0) / height);
    }
}
