using System.Collections.Immutable;
using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>One discharge. The same values always give the same bolt and the same brightness.</summary>
/// <param name="Start">Where it begins in the cloud, in metres from the camera along the world directions of the scene.</param>
/// <param name="End">Where it strikes, or where it ends in the cloud.</param>
/// <param name="AgeSeconds">Time since the first stroke. After <see cref="DurationSeconds"/> nothing is left.</param>
/// <param name="Seed">Chooses the way of the bolt and the order of its strokes.</param>
public readonly record struct RenderFlash(Vector3 Start, Vector3 End, float AgeSeconds, uint Seed)
{
    public const float DurationSeconds = 0.9f;
    public const float MaximumDistanceMeters = 100_000, MaximumLengthMeters = 20_000, MaximumLight = 1024;

    /// <summary>Draws the bolt. Without it, the flash only lights the ground and the rain, as one inside a cloud does.</summary>
    public bool Bolt { get; init; } = true;

    /// <summary>The first part of the way that the cloud hides, from 0 to 1.</summary>
    public float HiddenPart { get; init; }

    /// <summary>Linear light on a surface close by that faces the flash, in the unit of <see cref="RenderSunlight.Direct"/>.
    /// At the distance of its own length half of it is left. Zero where no light gets in, such as in a cave.</summary>
    public Vector3 Light { get; init; } = new(1.6f, 1.8f, 2.2f);

    /// <summary>Linear radiance of the middle of the bolt.</summary>
    public Vector3 Radiance { get; init; } = new(40, 46, 60);

    /// <summary>Width of the bright channel. In the image it is never narrower than a pixel and a half, and fainter instead.</summary>
    public float WidthMeters { get; init; } = 0.3f;

    internal bool IsVisible => AgeSeconds < DurationSeconds && (Light != Vector3.Zero || Bolt && Radiance != Vector3.Zero);

    internal bool IsValid => Start.LengthSquared() <= MaximumDistanceMeters * MaximumDistanceMeters &&
        End.LengthSquared() <= MaximumDistanceMeters * MaximumDistanceMeters &&
        (End - Start).LengthSquared() is >= 1 and <= MaximumLengthMeters * MaximumLengthMeters &&
        AgeSeconds is >= 0 and <= 1e6f && HiddenPart is >= 0 and <= 1 && Within(Light) && Within(Radiance) && WidthMeters is >= 0.001f and <= 100;

    private static bool Within(Vector3 value) => value.X is >= 0 and <= MaximumLight && value.Y is >= 0 and <= MaximumLight && value.Z is >= 0 and <= MaximumLight;
}

/// <summary>The flashes of one frame. Without a visible one the renderer adds no pass.</summary>
public sealed class RenderLightning
{
    public const int Maximum = 4;

    /// <param name="flashes">Up to <see cref="Maximum"/>.</param>
    /// <param name="brightness">Scales the change of brightness for players who are sensitive to flashes: 1 is natural, 0 leaves the image as it is.</param>
    /// <param name="calm">One slow and soft swell instead of several fast strokes.</param>
    public RenderLightning(ReadOnlySpan<RenderFlash> flashes, float brightness = 1, bool calm = false)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(flashes.Length, Maximum, nameof(flashes));
        if (!(brightness is >= 0 and <= 1))
            throw new ArgumentOutOfRangeException(nameof(brightness), brightness, "The brightness must lie between 0 and 1.");
        (Flashes, Brightness, Calm) = ([.. flashes], brightness, calm);
        foreach (ref readonly var flash in flashes)
        {
            if (!flash.IsValid)
                throw new ArgumentException("Every value of a flash must be finite and in its range.", nameof(flashes));
            Visible |= flash.IsVisible && Level(flash) > 0;
        }
    }

    /// <summary>Unit vector against gravity near the camera. Lit clouds shine from there, and far ground counts as level.</summary>
    public Vector3 Up
    {
        get;
        init => field = MathF.Abs(value.LengthSquared() - 1) <= 1e-4f ? value : throw new ArgumentOutOfRangeException(nameof(value), value, "The axis must have the length one.");
    } = Vector3.UnitY;

    public ImmutableArray<RenderFlash> Flashes { get; }
    public float Brightness { get; }
    public bool Calm { get; }

    /// <summary>At least one flash changes the image.</summary>
    public bool Visible { get; }

    /// <summary>Brightness of a flash now, from 0 to 1. A host can use it for its own lights and for the sound.</summary>
    public float Level(in RenderFlash flash) => Brightness * (Calm ? LightningBolt.Swell(flash.AgeSeconds) : LightningBolt.Strokes(flash.Seed, flash.AgeSeconds).All);

    internal float BranchLevel(in RenderFlash flash) => Brightness * (Calm ? LightningBolt.Swell(flash.AgeSeconds) : LightningBolt.Strokes(flash.Seed, flash.AgeSeconds).First);
}
