using System.Numerics;
using System.Runtime.InteropServices;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12;

/// <summary>Root constants of Shaders/TemporalClouds.hlsli. Lengths are planet radii.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct TemporalCloudConstants(Vector4 EyeMotion, Vector4 Forward, Vector4 Right, Vector4 Up,
    Vector4 LowMotion, Vector4 MiddleMotion, Vector4 HighMotion, uint PlaceX, uint PlaceY, uint Reserved0, uint Reserved1)
{
    internal const int Dwords = 32;
}

/// <summary>Everything that one stored image of cloud layers depends on.</summary>
/// <param name="World">Empty for the orbital globe.</param>
/// <param name="Flash">Lightning shines in the clouds.</param>
internal readonly record struct TemporalCloudView(Guid World, bool SessionGlobe, int Width, int Height,
    float PlanetRadiusMeters, OpticalRasterRays Rays, CloudLayers Layers, CloudIllumination Lighting, bool Flash = false)
{
    // Changes within one frame. Slow weather and a slow sun stay below, a jump in time or a new scene does not.
    private const float ShapeLimit = 0.02f;
    private const float LightLimit = 0.05f;
    private const float SunLimit = 0.9998f; // about one degree
    private const float TurnLimit = 0.866f; // 30 degrees
    private const float LensLimit = 0.0001f;

    /// <summary>Marched pixel in each block of two by two. Diagonal neighbours follow each other.</summary>
    internal static (uint X, uint Y) Place(uint frame) => (frame & 3) switch { 0 => (0, 0), 1 => (1, 1), 2 => (1, 0), _ => (0, 1) };

    internal static TemporalCloudConstants WithoutHistory(uint frame)
    {
        var (x, y) = Place(frame);
        return new(default, default, default, default, default, default, default, x, y, 0, 0);
    }

    /// <summary>Describes the way from this view back to the last one. False if the last image must not be used at all.
    /// The shader still tests every pixel.</summary>
    internal bool TryContinue(in TemporalCloudView last, uint frame, out TemporalCloudConstants constants)
    {
        constants = WithoutHistory(frame);
        if (World != last.World || SessionGlobe != last.SessionGlobe ||
            Width != last.Width || Height != last.Height || PlanetRadiusMeters != last.PlanetRadiusMeters ||
            Rays.ScreenScale != last.Rays.ScreenScale || Rays.ScreenBias != last.Rays.ScreenBias ||
            Layers.Seed != last.Layers.Seed || Layers.WindAxis != last.Layers.WindAxis ||
            !Near(Layers.Detail, last.Layers.Detail, ShapeLimit) ||
            !SameLight(Lighting, last.Lighting) || !SameLens(Rays, last.Rays) ||
            Vector3.Dot(Vector3.Normalize(Rays.Forward), Vector3.Normalize(last.Rays.Forward)) < TurnLimit)
            return false;

        // One cell in one frame is a jump: other clouds stand there.
        var travel = Vector3.Distance(Rays.Eye, last.Rays.Eye);
        Span<Vector4> motion = stackalloc Vector4[CloudLayers.MaximumLayers];
        var reach = 0f;
        for (var index = 0; index < CloudLayers.MaximumLayers; index++)
        {
            var layer = Layers[index];
            var before = last.Layers[index];
            if (!SameShape(layer, before)) return false;
            if (!layer.IsPresent) continue;
            reach = MathF.Max(reach, layer.CellSizeMeters);
            var wind = WindMeters(layer, before, Layers.WindAxis);
            if (!(wind.Length() < layer.CellSizeMeters)) return false;
            motion[index] = new(wind / PlanetRadiusMeters, 0);
        }
        if (!(travel < reach)) return false;

        var (forward, right, up) = (last.Rays.Forward, last.Rays.Right, last.Rays.Up);
        var across = Vector3.Cross(right, up);
        var volume = Vector3.Dot(forward, across);
        if (!float.IsFinite(volume) || MathF.Abs(volume) < 1e-12f) return false;
        constants = constants with
        {
            EyeMotion = new((Rays.Eye - last.Rays.Eye) / PlanetRadiusMeters, Flash || last.Flash ? 2 : 1),
            Forward = new(across / volume, 0),
            Right = new(Vector3.Cross(up, forward) / volume, 0),
            Up = new(Vector3.Cross(forward, right) / volume, 0),
            LowMotion = motion[0], MiddleMotion = motion[1], HighMotion = motion[2],
        };
        return true;
    }

    /// <summary>Way of the clouds in metres. Inverts the chart in CloudLayers.hlsli, which is drawn out along the wind.</summary>
    internal static Vector3 WindMeters(in CloudLayer layer, in CloudLayer before, Vector3 axis)
    {
        var cells = layer.AdvectionOffsetCells - before.AdvectionOffsetCells;
        cells -= CloudLayers.PeriodCells * new Vector3(MathF.Round(cells.X / CloudLayers.PeriodCells),
            MathF.Round(cells.Y / CloudLayers.PeriodCells), MathF.Round(cells.Z / CloudLayers.PeriodCells));
        var stretch = 0.875f * layer.Streaks;
        return (cells + axis * (Vector3.Dot(cells, axis) * stretch / (1 - stretch))) * layer.CellSizeMeters;
    }

    private static bool SameShape(in CloudLayer layer, in CloudLayer before)
    {
        if (layer.IsPresent != before.IsPresent) return false;
        return !layer.IsPresent || layer.CellSizeMeters == before.CellSizeMeters &&
            Near(layer.Coverage, before.Coverage, ShapeLimit) && Near(layer.Convection, before.Convection, ShapeLimit) &&
            Near(layer.Streaks, before.Streaks, ShapeLimit) && Near(layer.Anvil, before.Anvil, ShapeLimit) &&
            Near(layer.OpticalDepth, before.OpticalDepth, ShapeLimit * MathF.Max(1, before.OpticalDepth)) &&
            Near(layer.BaseAltitudeMeters, before.BaseAltitudeMeters, ShapeLimit * before.ThicknessMeters) &&
            Near(layer.ThicknessMeters, before.ThicknessMeters, ShapeLimit * before.ThicknessMeters);
    }

    private static bool SameLight(in CloudIllumination light, in CloudIllumination before) =>
        Vector3.Dot(light.SunDirection, before.SunDirection) > SunLimit &&
        Near(light.SunRadiance, before.SunRadiance) && Near(light.SkyRadiance, before.SkyRadiance) &&
        light.SingleScatteringAlbedo == before.SingleScatteringAlbedo &&
        light.LightDistanceMeters == before.LightDistanceMeters && light.LightSampleCount == before.LightSampleCount;

    private static bool SameLens(in OpticalRasterRays rays, in OpticalRasterRays before) =>
        Near(rays.Right.Length(), before.Right.Length(), LensLimit * before.Right.Length()) &&
        Near(rays.Up.Length(), before.Up.Length(), LensLimit * before.Up.Length());

    private static bool Near(float a, float b, float limit) => MathF.Abs(a - b) <= limit;
    private static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) <= LightLimit * MathF.Max(a.Length(), b.Length());
}
