using System.Collections.Immutable;
using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>How the gas of a <see cref="RenderSmoke"/> moves.</summary>
public enum SmokeShape : byte
{
    /// <summary>One cloud that bursts out, slows down, rises and thins.</summary>
    Puff,
    /// <summary>A steady column above a source. New gas follows until <see cref="RenderSmoke.EmitSeconds"/>.</summary>
    Column,
}

/// <summary>One cloud of smoke. The same values always give the same cloud, so a paused <see cref="AgeSeconds"/> holds it still.</summary>
/// <param name="Position">The source in metres from the camera, along the world directions of the scene.</param>
/// <param name="RadiusMeters">Radius that the gas reaches at the end of its life.</param>
/// <param name="AgeSeconds">Time since the smoke began.</param>
/// <param name="LifeSeconds">Time in which one piece of gas grows, rises and vanishes.</param>
/// <param name="Seed">Chooses one of many similar clouds. Keep it for the whole life.</param>
public readonly record struct RenderSmoke(Vector3 Position, float RadiusMeters, float AgeSeconds, float LifeSeconds, uint Seed)
{
    public const float MinimumRadiusMeters = 0.05f, MaximumRadiusMeters = 500;
    public const float MaximumDistanceMeters = 20_000, MaximumSeconds = 1e6f, MaximumThickness = 200;
    /// <summary>A taller column would show its single pieces.</summary>
    public const float MaximumRiseRadii = 6;

    public SmokeShape Shape { get; init; }

    /// <summary>Unit vector against gravity. The gas rises along it, and light of the sky comes from there.</summary>
    public Vector3 Up { get; init; } = Vector3.UnitY;

    /// <summary>Metres that the gas rises in its life, up to <see cref="MaximumRiseRadii"/> radii.</summary>
    public float RiseMeters { get; init; }

    /// <summary>Metres in a second.</summary>
    public Vector3 Wind { get; init; }

    /// <summary>Linear part of the light that the gas passes on. White steam is near one and soot near 0.1.</summary>
    public Vector3 Albedo { get; init; } = new(0.6f);

    /// <summary>Optical depth through the middle of the young gas. 1 is a haze, and nothing shines through 5.</summary>
    public float Thickness { get; init; } = 14;

    /// <summary>How deep the billows cut, from 0 for smooth balls to 1.</summary>
    public float Roughness { get; init; } = 0.7f;

    /// <summary>How long the source of a column gives new gas.</summary>
    public float EmitSeconds { get; init; } = float.PositiveInfinity;

    /// <summary>The age after which nothing is left.</summary>
    public float EndSeconds => Shape == SmokeShape.Column ? EmitSeconds + LifeSeconds : LifeSeconds;

    internal bool IsVisible => AgeSeconds > 0 && AgeSeconds < EndSeconds && Thickness > 0;

    internal bool IsValid => Position.LengthSquared() <= MaximumDistanceMeters * MaximumDistanceMeters &&
        RadiusMeters is >= MinimumRadiusMeters and <= MaximumRadiusMeters && AgeSeconds is >= 0 and <= MaximumSeconds &&
        LifeSeconds is >= 0.01f and <= MaximumSeconds && Enum.IsDefined(Shape) &&
        MathF.Abs(Up.LengthSquared() - 1) <= 1e-4f && RiseMeters >= 0 && RiseMeters <= MaximumRiseRadii * RadiusMeters &&
        Wind.LengthSquared() <= 200 * 200 && Unit(Albedo.X) && Unit(Albedo.Y) && Unit(Albedo.Z) &&
        Thickness is >= 0 and <= MaximumThickness && Unit(Roughness) && EmitSeconds >= 0;

    private static bool Unit(float value) => value is >= 0 and <= 1;
}

/// <summary>The smoke of one frame. Without visible smoke the renderer adds no pass.</summary>
public sealed class RenderSmokes
{
    /// <summary>More clouds than this are refused.</summary>
    public const int Capacity = 256;

    /// <summary>A frame draws this many. The largest in the image stay.</summary>
    public const int Maximum = 32;

    public RenderSmokes(ReadOnlySpan<RenderSmoke> smokes)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(smokes.Length, Capacity, nameof(smokes));
        foreach (ref readonly var smoke in smokes)
        {
            if (!smoke.IsValid)
                throw new ArgumentException("Every value of a cloud of smoke must be finite and in its range.", nameof(smokes));
            if (smoke.IsVisible)
                Visible++;
        }
        Smokes = [.. smokes];
    }

    public ImmutableArray<RenderSmoke> Smokes { get; }

    internal int Visible { get; }
}
