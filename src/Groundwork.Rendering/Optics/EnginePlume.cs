using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering;

/// <summary>One plume in EnginePlume.hlsl. Lengths without a unit are in radii of the nozzle exit.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct PlumeConstants(
    Vector3 Nozzle, float Radius,
    Vector3 Axis, float Length,
    Vector3 Side, float Spread,
    Vector3 Rise, float Bulge,
    float BulgeLength, float HullStart, float KnotSpacing, float Knots,
    float Air, float Throttle, float Opacity, float Temperature,
    Vector3 Light, float Visibility,
    Vector2 Phase, Vector2 Padding)
{
    internal float HullRadius(float along) => HullStart + Spread * along;
}

/// <summary>The head of the constant buffer in EnginePlume.hlsl. The table of <see cref="BlackBody"/> and the plumes follow.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct PlumeView(Matrix4x4 ToClip, Vector3 Forward, float NearTimesFar, float Far, float Depth,
    float TableStart, float TableScale);

/// <summary>Shape and light of an engine plume. EnginePlume.hlsl repeats it.</summary>
/// <remarks>
/// The jet is a cone with a bulge at the nozzle. Its density falls with its cross section, so the mass that flows stays the same.
/// Low outside pressure lets it bulge and spread, and moves the bright knots apart until none is left in space.
/// A ray is cut to the cone that encloses the jet and to the depth of the scene, then split into a few steps.
/// The steps grow with the radius of the cone along the ray, so they are fine where the jet is narrow and dense.
/// </remarks>
internal static class EnginePlume
{
    /// <summary>A ray across the jet needs the fewest steps, and one along its knots or into its widening end the most.</summary>
    internal const int FewestSteps = 6, MostSteps = 32;
    private const float StepsPerKnot = 3, StepsPerDoubling = 4;
    /// <summary>Radii of the nozzle that the turbulence moves in one second at most.</summary>
    internal const double FastestFlow = 60;
    internal const int Sides = 8;
    /// <summary>Triangles of the prism around the cone: its sides and its two ends.</summary>
    internal const int Vertices = 3 * (2 * Sides + 2 * (Sides - 2));
    internal const float MaximumRadiance = 16_384;

    internal static PlumeView PrepareView(in RenderScene scene, float aspect)
    {
        var view = scene.View;
        view.Translation = Vector3.Zero;
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView, aspect, scene.NearPlane, scene.FarPlane);
        const float cold = 1 / BlackBody.MinimumKelvin, hot = 1 / BlackBody.MaximumKelvin;
        return new(view * projection, -new Vector3(view.M13, view.M23, view.M33), scene.NearPlane * scene.FarPlane, scene.FarPlane,
            scene.FarPlane - scene.NearPlane, hot, (BlackBody.Entries - 1) / (cold - hot));
    }

    /// <summary>Writes the visible plumes, the farthest first, and returns their number.</summary>
    internal static int Prepare(RenderPlumes plumes, in Vector3 forward, RenderFog? fog, Span<PlumeConstants> result)
    {
        Span<float> distances = stackalloc float[RenderPlumes.Maximum];
        var count = 0;
        foreach (ref readonly var plume in plumes.Plumes)
        {
            if (!plume.IsVisible)
                continue;
            var constants = Prepare(plume, plumes.Seconds, forward, fog);
            // The middle of the bright part decides the order.
            var distance = (plume.Nozzle + plume.Direction * (plume.RadiusMeters * constants.Length / 4)).LengthSquared();
            var place = count++;
            for (; place > 0 && distances[place - 1] < distance; place--)
                (distances[place], result[place]) = (distances[place - 1], result[place - 1]);
            (distances[place], result[place]) = (distance, constants);
        }
        return count;
    }

    internal static PlumeConstants Prepare(in RenderPlume plume, double seconds, in Vector3 forward = default, RenderFog? fog = null)
    {
        // How much the gas wants to expand, and how much of the air is there to hold it together.
        var expansion = Math.Clamp(plume.Throttle / MathF.Max(plume.OutsidePressure, 1e-4f), 0.25f, 1e4f);
        var air = plume.OutsidePressure / (plume.OutsidePressure + 0.05f * plume.Throttle);
        var bulge = Math.Clamp(MathF.Sqrt(expansion) - 1, -0.3f, 3);
        var spread = float.Lerp(0.75f, 0.05f, air);
        var length = float.Lerp(70, 28, air) * (0.3f + 0.7f * plume.Throttle);
        var spacing = 2.4f * MathF.Sqrt(expansion);
        // Air denser than the gas mixes with it before many knots form.
        var knots = 2.5f * air / MathF.Max(plume.OutsidePressure, 1);
        var side = Vector3.Normalize(Vector3.Cross(MathF.Abs(plume.Direction.Y) < 0.7f ? Vector3.UnitY : Vector3.UnitX, plume.Direction));
        // The turbulence moves with the gas. That of a small engine would pass so far between two images that it seems to run
        // back to the nozzle, so its speed has a limit.
        var flow = seconds * Math.Min(40 / plume.RadiusMeters, FastestFlow);
        var visibility = 1f;
        if (fog is { } haze)
        {
            var depth = Vector3.Dot(plume.Nozzle, forward);
            visibility -= haze.MaxOpacity * Math.Clamp((depth - haze.StartDepthMeters) / (haze.EndDepthMeters - haze.StartDepthMeters), 0, 1);
        }
        return new(plume.Nozzle, plume.RadiusMeters, plume.Direction, length, side, spread, Vector3.Cross(plume.Direction, side), bulge,
            2 + 2 * MathF.Abs(bulge), 1 + MathF.Max(bulge, 0), spacing, knots, air, plume.Throttle, plume.Thickness / 2,
            plume.TemperatureKelvin, plume.Tint * plume.Brightness, visibility,
            new((float)Math.IEEERemainder(flow * 0.9, Math.Tau), (float)Math.IEEERemainder(flow * 0.63, Math.Tau)), default);
    }

    /// <summary>The part of a ray inside the cone around the jet, in metres, or an empty part.</summary>
    /// <param name="direction">Unit vector from the camera.</param>
    internal static (float From, float To) Cross(in PlumeConstants plume, Vector3 direction, float limit)
    {
        var d = Local(plume, direction);
        var (o, middle) = Origin(plume, direction, d);
        if (MathF.Abs(d.Z) < 1e-5f)
            d.Z = d.Z < 0 ? -1e-5f : 1e-5f;
        float first = -o.Z / d.Z, second = (plume.Length - o.Z) / d.Z;
        var (from, to) = (MathF.Min(first, second), MathF.Max(first, second));
        var radius = plume.HullRadius(o.Z);
        var a = d.X * d.X + d.Y * d.Y - plume.Spread * plume.Spread * d.Z * d.Z;
        var b = o.X * d.X + o.Y * d.Y - plume.Spread * radius * d.Z;
        var c = o.X * o.X + o.Y * o.Y - radius * radius;
        if (MathF.Abs(a) < 1e-6f)
            a = a < 0 ? -1e-6f : 1e-6f;
        var inside = b * b - a * c;
        if (inside < 0)
        {
            if (a > 0)
                return (0, 0);
        }
        else
        {
            // This sum never cancels, so both ends stay exact for a ray along the side of the cone.
            var sum = -(b + (b < 0 ? -MathF.Sqrt(inside) : MathF.Sqrt(inside)));
            var (one, two) = (sum / a, sum == 0 ? 0 : c / sum);
            var (low, high) = (MathF.Min(one, two), MathF.Max(one, two));
            if (a > 0)
                (from, to) = (MathF.Max(from, low), MathF.Min(to, high));
            else if (d.Z > 0)
                from = MathF.Max(from, high);
            else
                to = MathF.Min(to, low);
        }
        from = MathF.Max((from + middle) * plume.Radius, 0);
        to = MathF.Min((to + middle) * plume.Radius, limit);
        return to > from ? (from, to) : (0, 0);
    }

    /// <summary>Light of the plume toward the camera, and the part of the light behind it that passes.</summary>
    /// <param name="limit">Distance to the scene behind the plume in metres.</param>
    internal static (Vector3 Radiance, float Transmittance) Integrate(in PlumeConstants plume, Vector3 direction, float limit, int steps = 0)
    {
        var (from, to) = Cross(plume, direction, limit);
        if (to <= from)
            return (default, 1);
        var d = Local(plume, direction);
        var (o, middle) = Origin(plume, direction, d);
        (from, to) = (from / plume.Radius - middle, to / plume.Radius - middle);
        var start = plume.HullRadius(o.Z + from * d.Z);
        var ratio = plume.HullRadius(o.Z + to * d.Z) / start;
        var even = MathF.Abs(ratio - 1) < 0.01f;
        if (steps == 0)
            steps = Steps(plume, (to - from) * d.Z, ratio, o.Z + (from + to) / 2 * d.Z);
        var growth = MathF.Pow(ratio, 1f / steps);
        var (near, grown) = (0f, 1f);
        var (light, passes) = (Vector3.Zero, 1f);
        for (var step = 1; step <= steps; step++)
        {
            grown *= growth;
            var far = even ? (float)step / steps : (grown - 1) / (ratio - 1);
            var at = from + (to - from) * 0.5f * (near + far);
            var (density, kelvin) = Sample(plume, o + d * at);
            var stays = MathF.Exp(-plume.Opacity * density * (to - from) * (far - near));
            light += passes * (1 - stays) * BlackBody.Glow(kelvin);
            passes *= stays;
            near = far;
        }
        light = Vector3.Min(light * plume.Light, new(MaximumRadiance)) * plume.Visibility;
        return (light, 1 - (1 - passes) * plume.Visibility);
    }

    /// <param name="along">Length of the ray inside the cone along the axis.</param>
    /// <param name="ratio">Radius of the cone where the ray leaves it as a part of that where it enters.</param>
    /// <param name="middle">Place along the axis of the middle of the ray inside the cone. In thin air the cone is much wider than
    /// the gas behind the nozzle, and the steps have to find the narrow core there.</param>
    internal static int Steps(in PlumeConstants plume, float along, float ratio, float middle) => (int)MathF.Min(MostSteps, (FewestSteps +
        StepsPerKnot * MathF.Abs(along) / plume.KnotSpacing + StepsPerDoubling * MathF.Abs(MathF.Log2(ratio))) *
        plume.HullRadius(middle) / GasRadius(plume, middle));

    private static float GasRadius(in PlumeConstants plume, float along) =>
        1 + plume.Bulge * (1 - MathF.Exp(-along / plume.BulgeLength)) + plume.Spread * along;

    /// <summary>Density of the gas as a part of that at the nozzle exit, and its temperature.</summary>
    internal static (float Density, float Kelvin) Sample(in PlumeConstants plume, Vector3 place)
    {
        var along = Math.Clamp(place.Z, 0, plume.Length);
        var radius = GasRadius(plume, along);
        var (x, y) = (place.X / radius, place.Y / radius);
        var turbulence = 0.5f + 0.5f * MathF.Sin(3 * x + 2 * MathF.Sin(0.9f * along - plume.Phase.X)) *
            MathF.Sin(3 * y + 2 * MathF.Sin(0.63f * along - plume.Phase.Y));
        var out2 = (x * x + y * y) * (1 + plume.Air * turbulence * MathF.Min(along / 6, 1));
        if (out2 >= 1)
            return (0, plume.Temperature);
        var core = (1 - out2) * (1 - out2);
        var wave = 0.5f - 0.5f * MathF.Cos(MathF.Tau * along / plume.KnotSpacing);
        var knot = wave * wave * wave * core * MathF.Exp(-along / (3 * plume.KnotSpacing));
        var rest = along / plume.Length;
        var fade = Math.Clamp((1 - rest) / 0.7f, 0, 1);
        var density = plume.Throttle * core * (1 + plume.Knots * knot) * fade * fade * (3 - 2 * fade) / (radius * radius);
        var kelvin = plume.Temperature * MathF.Pow(radius, -0.08f) * (1 - 0.25f * out2) * (1 - 0.35f * plume.Air * rest) *
            (1 + 0.08f * plume.Knots * knot);
        return (density, kelvin);
    }

    private static Vector3 Local(in PlumeConstants plume, Vector3 direction) =>
        new(Vector3.Dot(direction, plume.Side), Vector3.Dot(direction, plume.Rise), Vector3.Dot(direction, plume.Axis));

    // The ray starts at its point next to the nozzle, so a distant plume keeps its precision.
    private static (Vector3 Place, float Middle) Origin(in PlumeConstants plume, Vector3 direction, Vector3 local)
    {
        var middle = Vector3.Dot(plume.Nozzle, direction) / plume.Radius;
        return (Local(plume, plume.Nozzle) / -plume.Radius + local * middle, middle);
    }
}
