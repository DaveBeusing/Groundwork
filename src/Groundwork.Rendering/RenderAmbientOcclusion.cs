namespace Groundwork.Rendering;

/// <summary>Darkens corners, gaps and contact lines that get less light from the sky. Only the scene color output draws it.</summary>
/// <param name="RadiusMeters">How far a surface can take light from another, from 0.05 to 8. Plants and rocks suit 1.5.</param>
/// <param name="Strength">0 adds no pass, 1 is the full effect.</param>
public readonly record struct RenderAmbientOcclusion(float RadiusMeters, float Strength)
{
    public const float MinimumRadiusMeters = 0.05f;
    public const float MaximumRadiusMeters = 8;

    internal bool IsValid => RadiusMeters is >= MinimumRadiusMeters and <= MaximumRadiusMeters && Strength is >= 0 and <= 1;
}
