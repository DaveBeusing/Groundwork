namespace Groundwork.Rendering.Assets;

/// <summary>Explicit material JSON and per-texture declared file byte bounds.</summary>
public readonly record struct CookedMaterialLimits
{
    public const int MaximumSourceBytes = 64 * 1024;

    public CookedMaterialLimits(int maxSourceBytes, int maxTextureBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSourceBytes);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxSourceBytes, MaximumSourceBytes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxTextureBytes);
        MaxSourceBytes = maxSourceBytes;
        MaxTextureBytes = maxTextureBytes;
    }

    public int MaxSourceBytes { get; }
    public int MaxTextureBytes { get; }
}
