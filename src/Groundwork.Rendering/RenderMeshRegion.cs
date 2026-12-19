namespace Groundwork.Rendering;

/// <summary>The complete, ordered mesh instances for one bounded region handoff.</summary>
public sealed class RenderMeshRegion
{
    public const int MaximumInstanceCount = 9;

    public const int FixedOrbitalTileCount = 96;
    private const int FixedOrbitalTriangleCount = 49_152;

    private readonly RenderMeshInstance[] _instances;
    internal bool IsFixedOrbital { get; }
    /// <summary>Whether camera-frustum bounds rejection is enabled. False is an explicit fixed-orbit reference mode.</summary>
    public bool UsesFrustumCulling { get; } = true;
    /// <summary>Whether the supplied immutable shell admitted horizon testing.</summary>
    public bool UsesOrbitalHorizon => OrbitalShell.HasValue;
    internal (double Inner, double Outer)? OrbitalShell { get; }
    /// <summary>Whether back-facing groups are rejected by their normal cone. Effective only with an admitted horizon.</summary>
    public bool UsesNormalConeCulling { get; }

    public RenderMeshRegion(ReadOnlySpan<RenderMeshInstance> instances)
    {
        if (instances.Length is < 1 or > MaximumInstanceCount)
            throw new ArgumentOutOfRangeException(nameof(instances), $"A region requires one to {MaximumInstanceCount} mesh instances.");

        _instances = instances.ToArray();
        foreach (var instance in _instances)
        {
            if (instance.Mesh is null)
                throw new ArgumentException("Every instance must contain a mesh.", nameof(instances));
        }
    }

    private RenderMeshRegion(RenderMeshInstance[] instances, (double Inner, double Outer)? shell, bool enableFrustumCulling,
        bool enableNormalConeCulling)
    {
        _instances = instances;
        IsFixedOrbital = true;
        OrbitalShell = shell;
        UsesFrustumCulling = enableFrustumCulling;
        UsesNormalConeCulling = enableNormalConeCulling && shell.HasValue;
    }

    /// <summary>Creates an immutable fixed-resolution orbital surface with a separate, uncullable-by-horizon marker.</summary>
    /// <remarks>Horizon testing verifies exact-position edge closure and outward planet-centred triangles on this
    /// immutable snapshot. The caller must still establish opacity for its material/rendering policy. Missing or
    /// uncertain geometric proof retains grouped-only rendering; no seam welding is performed.</remarks>
    public static RenderMeshRegion CreateFixedOrbital(ReadOnlySpan<RenderMeshInstance> tiles, RenderMeshInstance marker,
        bool enableHorizonCulling) => CreateFixedOrbital(tiles, marker, enableHorizonCulling, enableFrustumCulling: true);

    /// <summary>Creates the fixed-resolution orbital surface with explicit camera-frustum policy.</summary>
    /// <remarks>Disable both culling options only for the grouping-only comparison. Raster clipping,
    /// damage/scissor rejection and shadow visibility remain unchanged. Horizon admission still requires
    /// the geometric proof and caller-established current opaque coverage described by the other overload.</remarks>
    public static RenderMeshRegion CreateFixedOrbital(ReadOnlySpan<RenderMeshInstance> tiles, RenderMeshInstance marker,
        bool enableHorizonCulling, bool enableFrustumCulling) =>
        CreateFixedOrbital(tiles, marker, enableHorizonCulling, enableFrustumCulling, double.MaxValue);

    /// <summary>Creates a fixed orbital region bounded by the current world's proven opaque core.</summary>
    /// <remarks>The caller must bind the proof to the actual world, generator, edit snapshot and publication,
    /// and establish material opacity and drawn coverage before enabling horizon rejection. This radius is
    /// in the same planet-centred units as the mesh positions. It can only reduce the geometric inner radius.
    /// Missing, nonfinite or nonpositive proof fails open without changing geometry or frustum policy.</remarks>
    public static RenderMeshRegion CreateFixedOrbital(ReadOnlySpan<RenderMeshInstance> tiles, RenderMeshInstance marker,
        bool enableHorizonCulling, bool enableFrustumCulling, double guaranteedOpaqueRadius) =>
        CreateFixedOrbital(tiles, marker, enableHorizonCulling, enableFrustumCulling, guaranteedOpaqueRadius,
            enableNormalConeCulling: false);

    /// <summary>Creates a fixed orbital region with opt-in back-facing group rejection (#212).</summary>
    /// <remarks>Normal-cone rejection is an unqualified opt-in preview. It applies only where the horizon is admitted
    /// for a frame, under the same closed-shell, opacity and proof obligations, and never to the marker. Without an
    /// admitted shell it is disabled; default regions keep their previous behavior.</remarks>
    public static RenderMeshRegion CreateFixedOrbital(ReadOnlySpan<RenderMeshInstance> tiles, RenderMeshInstance marker,
        bool enableHorizonCulling, bool enableFrustumCulling, double guaranteedOpaqueRadius, bool enableNormalConeCulling)
    {
        if (tiles.Length != FixedOrbitalTileCount)
            throw new ArgumentOutOfRangeException(nameof(tiles), "A fixed orbital region requires 96 chart tiles.");
        var source = new RenderMeshInstance[FixedOrbitalTileCount + 1];
        tiles.CopyTo(source);
        const int tileIndices = FixedOrbitalTriangleCount * 3 / FixedOrbitalTileCount;
        foreach (ref readonly var tile in source.AsSpan(0, tiles.Length))
        {
            if (tile.Translation != default || tile.Mesh is null || tile.Mesh.Indices.Length != tileIndices ||
                tile.Mesh.Positions.Length > tileIndices)
                throw new ArgumentException("Each orbital tile must be a bounded planet-centred chart patch.", nameof(tiles));
        }

        if (marker.Translation != default || marker.Mesh is null || marker.Mesh.Indices.Length != 6 ||
            marker.Mesh.Positions.Length > 6)
            throw new ArgumentException("The orbital marker must have two planet-centred triangles.", nameof(marker));
        source[^1] = marker;

        (double Inner, double Outer)? shell = null;
        if (enableHorizonCulling && double.IsFinite(guaranteedOpaqueRadius) && guaranteedOpaqueRadius > 0 &&
            OrbitalShellCertificate.IsClosedOutwardShell(source.AsSpan(0, tiles.Length)) &&
            OrbitalHorizon.TryGetClosedShellRadiusBounds(
            source.AsSpan(0, tiles.Length), default, out var inner, out var outer))
            shell = (Math.Min(inner, guaranteedOpaqueRadius), outer);
        return new RenderMeshRegion(source, shell, enableFrustumCulling, enableNormalConeCulling);
    }

    public ReadOnlySpan<RenderMeshInstance> Instances => _instances;
}
