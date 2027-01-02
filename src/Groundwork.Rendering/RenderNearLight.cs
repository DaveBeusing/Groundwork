namespace Groundwork.Rendering;

/// <summary>Lets near surfaces light each other, and darkens corners, gaps and contact lines. It takes the place of
/// <see cref="RenderAmbientOcclusion"/>. Only the scene color output draws it.</summary>
/// <param name="RadiusMeters">How far light travels between two surfaces, from 0.05 to 8.</param>
/// <param name="ThicknessMeters">How far a surface reaches behind what the camera sees of it, from 0.05 to 4.</param>
/// <param name="Strength">0 adds no pass, 1 is the full effect.</param>
public readonly record struct RenderNearLight(float RadiusMeters, float ThicknessMeters, float Strength)
{
    public const float MinimumMeters = 0.05f;
    public const float MaximumRadiusMeters = 8;
    public const float MaximumThicknessMeters = 4;

    internal bool IsValid => RadiusMeters is >= MinimumMeters and <= MaximumRadiusMeters &&
        ThicknessMeters is >= MinimumMeters and <= MaximumThicknessMeters && Strength is >= 0 and <= 1;
}
