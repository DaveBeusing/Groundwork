using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>The hot jet behind one engine.</summary>
/// <param name="Nozzle">Middle of the nozzle exit in metres from the camera, along the world directions of the scene.</param>
/// <param name="Direction">Unit vector in which the gas leaves.</param>
/// <param name="RadiusMeters">Radius of the nozzle exit.</param>
/// <param name="Throttle">0 draws nothing and 1 is full thrust.</param>
/// <param name="OutsidePressure">Pressure of the air as a part of the gas pressure at the nozzle exit at full throttle. 0 is space,
/// and with 1 the jet neither widens nor narrows at the exit.</param>
public readonly record struct RenderPlume(Vector3 Nozzle, Vector3 Direction, float RadiusMeters, float Throttle, float OutsidePressure)
{
    public const float MaximumDistanceMeters = 1e6f;
    public const float MinimumRadiusMeters = 0.001f, MaximumRadiusMeters = 100;
    public const float MaximumOutsidePressure = 100;
    public const float MaximumBrightness = 1024;
    public const float MaximumThickness = 16;

    /// <summary>Temperature of the gas in the middle of the nozzle exit.</summary>
    public float TemperatureKelvin { get; init; } = 2600;
    /// <summary>Luminance of an opaque flame at <see cref="BlackBody.ReferenceKelvin"/> in units of the scene.</summary>
    public float Brightness { get; init; } = 1;
    /// <summary>Optical depth across the nozzle exit. Soot is thick with about 2, and a clean flame thin with about 0.2.</summary>
    public float Thickness { get; init; } = 1;
    /// <summary>Linear color that the glow is multiplied with, for gas that does not shine like soot.</summary>
    public Vector3 Tint { get; init; } = Vector3.One;

    internal bool IsValid => RenderMesh.IsFinite(Nozzle) && Nozzle.Length() <= MaximumDistanceMeters &&
        MathF.Abs(Direction.LengthSquared() - 1) <= 0.0001f && RadiusMeters is >= MinimumRadiusMeters and <= MaximumRadiusMeters &&
        Throttle is >= 0 and <= 1 && OutsidePressure is >= 0 and <= MaximumOutsidePressure &&
        TemperatureKelvin is >= BlackBody.MinimumKelvin and <= BlackBody.MaximumKelvin && Brightness is >= 0 and <= MaximumBrightness &&
        Thickness is >= 0 and <= MaximumThickness && Tint.X is >= 0 and <= 1 && Tint.Y is >= 0 and <= 1 && Tint.Z is >= 0 and <= 1;

    internal bool IsVisible => Throttle > 0 && Brightness > 0 && Thickness > 0 && Tint != Vector3.Zero;
}

/// <summary>Engine plumes of one frame. Immutable. Only the scene color output draws them.</summary>
public sealed class RenderPlumes
{
    public const int Maximum = 16;
    public const double MaximumSeconds = 1e9;
    private readonly RenderPlume[] _plumes;

    /// <param name="seconds">Time of the scene. The turbulence stands still while it does.</param>
    public RenderPlumes(ReadOnlySpan<RenderPlume> plumes, double seconds)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(plumes.Length, Maximum, nameof(plumes));
        if (!(seconds is >= 0 and <= MaximumSeconds))
            throw new ArgumentOutOfRangeException(nameof(seconds));
        foreach (ref readonly var plume in plumes)
        {
            if (!plume.IsValid)
                throw new ArgumentException("A plume has a value outside its limits.", nameof(plumes));
            if (plume.IsVisible)
                Visible++;
        }
        _plumes = plumes.ToArray();
        Seconds = seconds;
    }

    public ReadOnlySpan<RenderPlume> Plumes => _plumes;
    public double Seconds { get; }
    /// <summary>Plumes that can change a pixel. Without any the frame has no pass.</summary>
    internal int Visible { get; }
}
