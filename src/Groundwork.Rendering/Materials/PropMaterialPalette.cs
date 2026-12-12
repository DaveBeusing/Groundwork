namespace Groundwork.Rendering.Materials;

/// <summary>Maps an existing canonical prop batch material key (including zero) to its visual descriptor.</summary>
public readonly record struct PropMaterialPaletteEntry(uint MaterialId, PbrMaterialDescriptor Descriptor)
{
    /// <summary>Optional prop-only alpha threshold. Null preserves opaque rendering. Requires a base-colour texture.</summary>
    public float? AlphaMaskCutoff { get; init; }
}

/// <summary>An immutable visual snapshot indexed by canonical prop batch material key.</summary>
public sealed class PropMaterialPalette : IEquatable<PropMaterialPalette>
{
    private readonly PropMaterialPaletteEntry[] _entries;

    public PropMaterialPalette(ulong visualRevision, ReadOnlySpan<PropMaterialPaletteEntry> entries)
    {
        ArgumentOutOfRangeException.ThrowIfZero(visualRevision);

        _entries = entries.ToArray();
        Array.Sort(_entries, static (left, right) => left.MaterialId.CompareTo(right.MaterialId));

        uint? previousId = null;
        foreach (var entry in _entries)
        {
            if (entry.MaterialId == previousId)
                throw new ArgumentException($"Material ID {entry.MaterialId} appears more than once.", nameof(entries));
            if (entry.Descriptor is null)
                throw new ArgumentException($"Material ID {entry.MaterialId} requires a descriptor.", nameof(entries));

            if (entry.AlphaMaskCutoff is { } cutoff &&
                (!float.IsFinite(cutoff) || cutoff is < 0 or > 1 || entry.Descriptor.Textures.BaseColor is null))
                throw new ArgumentException($"Material ID {entry.MaterialId} requires a finite mask cutoff in [0,1] and a base-colour texture.", nameof(entries));

            previousId = entry.MaterialId;
        }

        VisualRevision = visualRevision;
    }

    /// <summary>A visible, untextured magenta material for absent keys.</summary>
    public static PbrMaterialDescriptor MissingMaterial => MaterialPalette.MissingMaterial;

    /// <summary>A positive presentation revision scoped to this palette's sequence of replacements.</summary>
    public ulong VisualRevision { get; }

    /// <summary>The entries in ascending canonical prop material key order.</summary>
    public ReadOnlySpan<PropMaterialPaletteEntry> Entries => _entries;

    /// <summary>Resolves a full-width canonical key, including zero, using the missing material when the palette has no entry.</summary>
    public PbrMaterialDescriptor Resolve(uint materialId)
    {

        var start = 0;
        var end = _entries.Length - 1;
        while (start <= end)
        {
            var middle = start + (end - start) / 2;
            var entry = _entries[middle];
            if (entry.MaterialId == materialId)
                return entry.Descriptor;
            if (entry.MaterialId < materialId)
                start = middle + 1;
            else
                end = middle - 1;
        }

        return MissingMaterial;
    }

    /// <summary>Accepts a newer snapshot or retains this snapshot when an identical revision is replayed.</summary>
    /// <exception cref="ArgumentException">The candidate is stale or reuses this revision with different entries.</exception>
    public PropMaterialPalette AcceptReplacement(PropMaterialPalette candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.VisualRevision < VisualRevision)
            throw new ArgumentException("The candidate palette revision is stale.", nameof(candidate));
        if (candidate.VisualRevision > VisualRevision)
            return candidate;
        if (!Equals(candidate))
            throw new ArgumentException("The candidate palette conflicts with the current visual revision.", nameof(candidate));

        return this;
    }

    public bool Equals(PropMaterialPalette? other) => ReferenceEquals(this, other) ||
        (other is not null && VisualRevision == other.VisualRevision && Entries.SequenceEqual(other.Entries));

    public override bool Equals(object? obj) => Equals(obj as PropMaterialPalette);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(VisualRevision);
        foreach (var entry in _entries)
            hash.Add(entry);
        return hash.ToHashCode();
    }

    public static bool operator ==(PropMaterialPalette? left, PropMaterialPalette? right) => Equals(left, right);

    public static bool operator !=(PropMaterialPalette? left, PropMaterialPalette? right) => !Equals(left, right);
}
