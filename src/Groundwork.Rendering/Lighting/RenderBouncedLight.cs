namespace Groundwork.Rendering;

/// <summary>Light that the ground around gives back, and less light from the sky where rock covers it. It replaces the even
/// ambient light of <see cref="RenderSunlight.Ambient"/> on terrain without a material and on props without one. Caves darken
/// behind their mouth, and sunlit walls color the shade beside them. Open flat ground keeps its light.</summary>
/// <param name="Strength">0 keeps the even ambient light, 1 is the full effect.</param>
/// <remarks>Unqualified opt-in preview. Needs a volume renderer whose device was created with
/// <c>D3D12DiagnosticsOptions.BouncedLight</c>, and sunlight. Without them the frame keeps the even light.
/// The scope and the limits are in docs/architecture/bounced-light.md.</remarks>
public readonly record struct RenderBouncedLight(float Strength)
{
    internal bool IsValid => Strength is >= 0 and <= 1;
}
