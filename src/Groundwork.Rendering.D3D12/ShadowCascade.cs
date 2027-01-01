using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Rendering.D3D12;

internal readonly record struct ShadowCascade(Vector4 Area, bool Valid);

internal readonly record struct ShadowBasis(Vector3 X, Vector3 Y, Vector3 Z)
{
    // Spacing of the canonical places around which the texel grid turns.
    private const double AnchorMeters = 16;

    internal static ShadowBasis Create(Vector3 sun)
    {
        var z = -Vector3.Normalize(sun);
        var x = Vector3.Normalize(Vector3.Cross(MathF.Abs(z.Y) < 0.95f ? Vector3.UnitY : Vector3.UnitX, z));
        return new(x, Vector3.Cross(z, x), z);
    }

    internal Vector3 Project(Vector3 value) => new(Vector3.Dot(value, X), Vector3.Dot(value, Y), Vector3.Dot(value, Z));

    internal (ShadowCascade Near, ShadowCascade Far) FitCascades(in RenderScene scene, float aspect)
    {
        var nearStart = Math.Max(0, scene.NearPlane);
        var nearEnd = Math.Min(26, scene.FarPlane);
        var farStart = Math.Max(22, scene.NearPlane);
        var farEnd = Math.Min(64, scene.FarPlane);
        if (nearEnd <= nearStart && farEnd <= farStart)
            return default;
        var view = scene.View;
        var vx = new Vector3(view.M11, view.M21, view.M31);
        var vy = new Vector3(view.M12, view.M22, view.M32);
        var vz = new Vector3(view.M13, view.M23, view.M33);
        var eye = -view.M41 * vx - view.M42 * vy - view.M43 * vz;
        var origin = FromAnchor(scene.ShadowOrigin!.Value, eye);
        var prepared = new FitPreparation(eye, vz, X, Y, Math.Tan(scene.VerticalFieldOfView * 0.5),
            1 + (double)aspect * aspect, Offset(origin, X), Offset(origin, Y));
        return (prepared.Fit(nearStart, nearEnd), prepared.Fit(farStart, farEnd));
    }

    // The texel grid turns with the sun, so it must turn around a fixed place near the camera. Around the planet center,
    // the sun of a ten-minute day would move it by about 1.4 m in each frame, and every shadow edge would flicker.
    private static RenderShadowOrigin FromAnchor(RenderShadowOrigin origin, Vector3 eye)
    {
        return new(origin.X - Anchor(origin.X + eye.X), origin.Y - Anchor(origin.Y + eye.Y), origin.Z - Anchor(origin.Z + eye.Z));

        static double Anchor(double canonical) => Math.Round(canonical / AnchorMeters) * AnchorMeters;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Offset(RenderShadowOrigin origin, Vector3 axis) =>
        origin.X * axis.X + origin.Y * axis.Y + origin.Z * axis.Z;

    private readonly record struct FitPreparation(Vector3 Eye, Vector3 ViewZ, Vector3 X, Vector3 Y,
        double Tangent, double AspectFactor, double OffsetX, double OffsetY)
    {
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal ShadowCascade Fit(float start, float end)
        {
            if (end <= start)
                return default;
            var center = Eye - ViewZ * ((start + end) * 0.5f);
            var farSide = end * Tangent;
            var halfDepth = (end - start) * 0.5;
            var radius = Math.Sqrt(farSide * farSide * AspectFactor + halfDepth * halfDepth) * (1024d / 1020);
            var texel = radius / 512;
            return new(new((float)Snap(X, OffsetX, center, texel), (float)Snap(Y, OffsetY, center, texel),
                (float)(1 / radius), 1), true);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static double Snap(Vector3 axis, double offset, Vector3 center, double texel)
        {
            var canonical = offset + (double)center.X * axis.X + (double)center.Y * axis.Y + (double)center.Z * axis.Z;
            return Math.Round(canonical / texel, MidpointRounding.ToEven) * texel - offset;
        }
    }
}
