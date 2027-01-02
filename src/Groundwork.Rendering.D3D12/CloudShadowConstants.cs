using System.Numerics;
using System.Runtime.InteropServices;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12;

/// <summary>Input of Shaders/CloudShadow.hlsli. Lengths are planet radii.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct CloudShadowConstants(Vector4 X, Vector4 Y, Vector4 Z, Vector4 Sun, CloudShadowChart Chart, Vector4 Light,
    Vector4 Tops, Vector4 Thin)
{
    /// <summary>The caller validates the sky, its layers and its light first.</summary>
    internal static CloudShadowConstants Create(in RenderScene scene, in RenderSky sky, in RenderCloudShadows shadows)
    {
        var layers = sky.CloudLayers!.Value;
        var radius = sky.PlanetRadiusMeters;
        var forward = Vector3.Normalize(sky.Forward);
        var right = Vector3.Normalize(Vector3.Cross(forward, sky.Up));
        var up = Vector3.Cross(right, forward);
        // View space looks along negative z. The camera is the only place that the scene and the sky share.
        var planet = scene.World * scene.View * new Matrix4x4(right.X, right.Y, right.Z, 0, up.X, up.Y, up.Z, 0,
            -forward.X, -forward.Y, -forward.Z, 0, sky.EyeMeters.X, sky.EyeMeters.Y, sky.EyeMeters.Z, 1);
        var sun = Vector3.Normalize(sky.SunDirection);
        return new(new Vector4(planet.M11, planet.M21, planet.M31, planet.M41) / radius,
            new Vector4(planet.M12, planet.M22, planet.M32, planet.M42) / radius,
            new Vector4(planet.M13, planet.M23, planet.M33, planet.M43) / radius,
            new(sun, 1 + layers.BaseAltitudeMeters / radius),
            CloudShadowChart.Create(layers, radius, sky.EyeMeters, sun, sky.CloudLighting!.Value.LightDistanceMeters),
            new(shadows.SunlightInColor, shadows.Strength),
            new(Top(layers.Low), Top(layers.Middle), Top(layers.High), 0), new(Thin(layers.Low), Thin(layers.Middle), Thin(layers.High), 0));

        float Top(in CloudLayer layer) => 1 + (layer.BaseAltitudeMeters + layer.ThicknessMeters) / radius;
        float Thin(in CloudLayer layer) => layer.IsPresent ? radius / layer.ThicknessMeters : 0;
    }
}

/// <summary>What the image can show, for the pass that writes the map. It follows <see cref="CloudShadowConstants"/> in the
/// same buffer and has the same axes and lengths. A side is the inner normal of a plane through the eye.</summary>
/// <param name="Eye">The camera, and how far outside of the image ground can still count: for the middle of spray.</param>
/// <param name="Range">Radius of the lowest ground, highest top of the layers over the lowest base as a share of its radius,
/// square of the radius of the lowest ground, which stops the light.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct CloudShadowView(Vector4 Eye, Vector4 Left, Vector4 Right, Vector4 Bottom, Vector4 Top, Vector4 Range)
{
    private const float MarginMeters = 4;
    // Far below valleys. Deeper ground counts from the eye, for a camera in a cave.
    private const float LowestGround = .98f;

    internal static CloudShadowView Create(in RenderScene scene, in RenderSky sky, float aspect)
    {
        var layers = sky.CloudLayers!.Value;
        var radius = sky.PlanetRadiusMeters;
        var forward = Vector3.Normalize(sky.Forward);
        var right = Vector3.Normalize(Vector3.Cross(forward, sky.Up));
        var up = Vector3.Cross(right, forward);
        var high = MathF.Tan(scene.VerticalFieldOfView / 2);
        var wide = high * aspect;
        var eye = sky.EyeMeters / radius;
        var lowest = MathF.Min(LowestGround, eye.Length() + LowestGround - 1);
        var thick = (layers.TopAltitudeMeters - layers.BaseAltitudeMeters) / (radius + layers.BaseAltitudeMeters);
        return new(new(eye, MarginMeters / radius), Side(right, wide), Side(-right, wide), Side(up, high), Side(-up, high),
            new(lowest, thick, lowest * lowest, 0));

        Vector4 Side(Vector3 aside, float tangent) => new(Vector3.Normalize(aside + forward * tangent), 0);
    }

    /// <summary>Whether the image can show ground that reads this texel. The twin is CloudShadow.hlsl.</summary>
    /// <param name="position">The texel on the lowest cloud base.</param>
    /// <param name="size">Side of the texel.</param>
    internal bool Sees(Vector3 position, Vector3 sun, float size)
    {
        // The light comes from the highest top and goes on to the lowest ground, or leaves the layers again when the sun stands
        // below the horizon. Light that never reaches the base reads the texel below its lowest place, so both ends count above too.
        var b = Vector3.Dot(position, sun);
        var passing = position.LengthSquared() - b * b;
        var top = position.Length() * (1 + Range.Y);
        var up = MathF.Max(0, MathF.Sqrt(MathF.Max(0, top * top - passing)) - b);
        var way = MathF.Max(0, passing < Range.Z ? b - MathF.Sqrt(Range.Z - passing) : 2 * b + up);
        var eye = new Vector3(Eye.X, Eye.Y, Eye.Z);
        var (near, far) = (position - eye + sun * up, position - eye - sun * way);
        var (above, beyond) = (near + position * Range.Y, far + position * Range.Y);
        var margin = -Eye.W - 3 * size;
        return Inside(Left) && Inside(Right) && Inside(Bottom) && Inside(Top);

        bool Inside(Vector4 side)
        {
            var normal = new Vector3(side.X, side.Y, side.Z);
            return MathF.Max(MathF.Max(Vector3.Dot(normal, near), Vector3.Dot(normal, far)),
                MathF.Max(Vector3.Dot(normal, above), Vector3.Dot(normal, beyond))) >= margin;
        }
    }
}

/// <summary>Nested squares around the place where the light of the ground below the camera passes the clouds. Each has texels
/// twice as large as the one inside it. All texels lie on a grid that is fixed to the planet: a moving camera adds new ones at
/// the border and never changes one in use. The shade of resting clouds therefore rests too. The twin is CloudShadow.hlsli.</summary>
/// <param name="Centre">Place on the chart, size of the finest texels (a power of two), share of the way to the next size.</param>
/// <param name="Axis">Index of the planet axis in the middle of the chart, its sign, share of the middle layer in the depth of the upper two.</param>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct CloudShadowChart(Vector4 Centre, Vector4 Axis)
{
    internal const int Texels = 256;
    internal const int Levels = 5;
    // Distance in its own texels up to which a square serves. The rest is for the filter and for rounding the centre.
    private const double Reach = Texels / 2 - 2;
    private const double TexelsPerCell = 32;
    // Valleys lie a little below the nominal radius, and the eye sees farther across them.
    private const double LowestGround = 0.99;

    internal static CloudShadowChart Create(in CloudLayers layers, float planetRadiusMeters, Vector3 eyeMeters, Vector3 sun, float lightDistanceMeters)
    {
        var smallestCell = float.MaxValue;
        for (var index = 0; index < CloudLayers.MaximumLayers; index++)
            if (layers[index].IsPresent) smallestCell = MathF.Min(smallestCell, layers[index].CellSizeMeters);
        double radius = planetRadiusMeters;
        var eye = eyeMeters.Length() / radius;
        var low = 1 + layers.BaseAltitudeMeters / radius;
        var top = 1 + layers.TopAltitudeMeters / radius;
        var up = Vector3.Normalize(eyeMeters);
        var level = Math.Max(0, (double)Vector3.Dot(up, sun));
        var through = Vector3.Normalize(up + sun * (float)(Math.Sqrt(level * level - 1 + low * low) - level));

        var size = Vector3.Abs(through);
        var axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
        var chart = new CloudShadowChart(default, new(axis, through[axis] < 0 ? -1 : 1, MiddleShare(layers), 0));
        var centre = chart.Place(through);

        // The last visible ground and the way of its light through the clouds.
        var behind = Math.Acos(LowestGround / top);
        var angle = Math.Acos(Math.Min(1, LowestGround / eye)) + Math.Min(lightDistanceMeters / radius, 2 * behind) + behind;
        // Texels of the chart grow away from its middle, so the far side counts.
        var middle = Math.Acos(Math.Min(1, size[axis]));
        var range = 2 * Math.Tan(Math.Min(middle + angle, 2.8) / 2) - 2 * Math.Tan(middle / 2);

        // The finest squares fade out before the texel size doubles, so the change is not visible.
        var wanted = Math.Log2(Math.Max(smallestCell / (TexelsPerCell * radius), 2 * range / (Reach * (1 << (Levels - 1)))));
        var finest = Math.Floor(wanted);
        return chart with { Centre = new(centre, (float)Math.Pow(2, finest), (float)(wanted - finest)) };
    }

    private static float MiddleShare(in CloudLayers layers)
    {
        var (middle, high) = (Depth(layers.Middle), Depth(layers.High));
        return middle > 0 ? middle / (middle + high) : 0;

        static float Depth(in CloudLayer layer) => layer.IsPresent ? layer.Coverage * layer.OpticalDepth : 0;
    }

    /// <summary>Place of a direction from the planet centre on the stereographic chart.</summary>
    internal Vector2 Place(Vector3 direction)
    {
        var turned = (int)Axis.X switch
        {
            0 => new Vector3(direction.Y, direction.Z, direction.X),
            1 => new Vector3(direction.Z, direction.X, direction.Y),
            _ => direction,
        };
        return new Vector2(turned.X, turned.Y) * (2 / (1 + turned.Z * Axis.Y));
    }

    /// <summary>Inverse of <see cref="Place"/>.</summary>
    internal Vector3 Direction(Vector2 place)
    {
        var square = 0.25f * place.LengthSquared();
        var turned = new Vector3(place.X, place.Y, Axis.Y * (1 - square)) / (1 + square);
        return (int)Axis.X switch
        {
            0 => new(turned.Z, turned.X, turned.Y),
            1 => new(turned.Y, turned.Z, turned.X),
            _ => turned,
        };
    }
}
