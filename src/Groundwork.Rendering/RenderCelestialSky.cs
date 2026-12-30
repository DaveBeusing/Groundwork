using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>Immutable built-in bright-star catalogue and authored galactic-background preview.</summary>
/// <param name="CelestialToPlanet">Unit quaternion rotating J2000 celestial directions into planet axes.
/// Celestial +X is right ascension zero, +Y the north pole and +Z right ascension eighteen hours.
/// Translation and camera rebase never enter this transform; the consumer supplies observer orientation.</param>
/// <param name="StarRadiance">Independent scene-linear stellar radiance multiplier, between zero and sixteen.</param>
/// <param name="BackgroundRadiance">Independent scene-linear galactic radiance multiplier, between zero and four.</param>
/// <param name="Catalogue">Exact built-in catalogue and background version. Unknown identities are rejected.</param>
/// <remarks>This sky-only preview composes before the existing sky output transform. It does not
/// introduce common HDR composition for opaque geometry, image-based lighting or temporal history.</remarks>
public readonly record struct RenderCelestialSky(Quaternion CelestialToPlanet, float StarRadiance,
    float BackgroundRadiance, RenderCelestialCatalogue Catalogue = RenderCelestialCatalogue.BrightStarsJ2000V1)
{
    internal bool IsValid =>
        Catalogue is (RenderCelestialCatalogue.BrightStarsJ2000V1 or RenderCelestialCatalogue.BrightStarsJ2000V2 or
            RenderCelestialCatalogue.BrightStarsJ2000V3) &&
        MathF.Abs(CelestialToPlanet.LengthSquared() - 1) <= 0.0001f &&
        StarRadiance is >= 0 and <= 16 && BackgroundRadiance is >= 0 and <= 4;
}

/// <summary>Versioned, immutable renderer-prepared celestial content identities.</summary>
public enum RenderCelestialCatalogue : byte
{
    /// <summary>Bright-star J2000 subset v1 and separately authored galactic-background model v1.</summary>
    BrightStarsJ2000V1 = 1,

    /// <summary>The same bright-star subset with sharper filtering and glare, a seeded fainter star field and
    /// a separately authored galactic model v2 with dust lanes, star clouds and nebulae.</summary>
    BrightStarsJ2000V2 = 2,

    /// <summary>The stars and galactic band of v2. A table of nebulae and galaxies with real J2000 centres, sizes and
    /// position angles replaces its six emission patches.</summary>
    BrightStarsJ2000V3 = 3,
}
