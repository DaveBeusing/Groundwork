using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering;

/// <summary>Fixed-size CPU reference and native packet for transient terrain coloration.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct SnowGroundConstants(Vector4 EastStrength, Vector4 NorthMinimum,
    Vector4 UpMinimum, Vector4 Origin)
{
    internal static SnowGroundConstants Prepare(in RenderRain rain, in Matrix4x4 view)
    {
        var east = rain.East;
        var up = rain.Up;
        var north = Vector3.Cross(up, east);
        var eye = -Vector3.TransformNormal(view.Translation, Matrix4x4.Transpose(view));
        var origin = rain.EyeMeters - new Vector3(Vector3.Dot(eye, east), Vector3.Dot(eye, north), Vector3.Dot(eye, up));
        return new(new(east, rain.GroundSnow * rain.Strength * rain.Snow), new(north, rain.Ground.MinimumX),
            new(up, rain.Ground.MinimumY), new(origin, 0));
    }

    internal float Weight(RenderRainGround ground, Vector3 local, Vector3 normal)
    {
        if (!(EastStrength.W > 0) || !float.IsFinite(local.X + local.Y + local.Z) || normal.LengthSquared() <= 0) return 0;
        var east = new Vector3(EastStrength.X, EastStrength.Y, EastStrength.Z);
        var north = new Vector3(NorthMinimum.X, NorthMinimum.Y, NorthMinimum.Z);
        var up = new Vector3(UpMinimum.X, UpMinimum.Y, UpMinimum.Z);
        var position = new Vector3(Vector3.Dot(local, east), Vector3.Dot(local, north), Vector3.Dot(local, up)) +
            new Vector3(Origin.X, Origin.Y, Origin.Z);
        var x = position.X - NorthMinimum.W;
        var y = position.Y - UpMinimum.W;
        if (!(x >= 0 && y >= 0 && x < RenderRainGround.Width && y < RenderRainGround.Width)) return 0;
        var top = ground.Tops[(int)y * RenderRainGround.Width + (int)x];
        if (top is RenderRainGround.Open or RenderRainGround.Covered) return 0;
        var height = (top - 1) / RenderRainGround.StepsPerMeter - RenderRainGround.MaximumHeightMeters;
        var edge = Math.Min(Math.Min(x, y), Math.Min(RenderRainGround.Width - x, RenderRainGround.Width - y));
        var slope = Vector3.Dot(Vector3.Normalize(normal), up);
        return EastStrength.W * Smooth(edge * .5f) * Smooth((slope - .5f) / .4f) *
            (1 - Smooth((MathF.Abs(position.Z - height) - .25f) * 2));
    }

    private static float Smooth(float value)
    {
        var t = Math.Clamp(value, 0, 1);
        return t * t * (3 - 2 * t);
    }
}
