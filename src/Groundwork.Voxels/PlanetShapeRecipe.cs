using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Groundwork.Voxels;

/// <summary>Validated and versioned identity of a landscape with shapes that the host placed in it.</summary>
public sealed class PlanetShapeRecipe
{
    public const int MaximumShapes = 65_536;
    /// <summary>Most shapes whose effect comes closer than 112 cells to that of one shape, with itself.</summary>
    public const int MaximumNearbyShapes = 32;

    /// <summary>Uses <see cref="PlanetDensityField.ShapeGeneratorVersion"/>.</summary>
    public PlanetShapeRecipe(PlanetLandscapeRecipe landscape, IEnumerable<PlanetShape> shapes)
        : this(landscape ?? throw new ArgumentNullException(nameof(landscape)), null, shapes) { }

    /// <summary>Uses <see cref="PlanetDensityField.ShapeDepositGeneratorVersion"/>.</summary>
    public PlanetShapeRecipe(PlanetDepositRecipe deposits, IEnumerable<PlanetShape> shapes)
        : this((deposits ?? throw new ArgumentNullException(nameof(deposits))).Landscape, deposits, shapes) { }

    private PlanetShapeRecipe(PlanetLandscapeRecipe landscape, PlanetDepositRecipe? deposits, IEnumerable<PlanetShape> shapes)
    {
        ArgumentNullException.ThrowIfNull(shapes);
        var ordered = shapes.ToArray();
        if (ordered.Length is 0 or > MaximumShapes)
            throw new ArgumentException($"Expected 1 to {MaximumShapes} shapes. A landscape without shapes has a recipe of its own.", nameof(shapes));
        if (ordered.Contains(null!))
            throw new ArgumentException("A shape is missing.", nameof(shapes));
        // The ground must not depend on the order of the list.
        Array.Sort(ordered, static (a, b) => a.Id.CompareTo(b.Id));
        for (var index = 1; index < ordered.Length; index++)
            if (ordered[index].Id == ordered[index - 1].Id)
                throw new ArgumentException($"Two shapes have the number {ordered[index].Id}.", nameof(shapes));
        (Landscape, Deposits, Shapes) = (landscape, deposits, Array.AsReadOnly(ordered));

        // PSH1, the version of the generator and the number of shapes as Int32, the digest of the recipe below, then each shape.
        var canonical = new byte[44 + PlanetShape.CanonicalBytes * ordered.Length];
        "PSH1"u8.CopyTo(canonical);
        BinaryPrimitives.WriteInt32LittleEndian(canonical.AsSpan(4), (int)GeneratorVersion);
        BinaryPrimitives.WriteInt32LittleEndian(canonical.AsSpan(8), ordered.Length);
        Convert.FromHexString(deposits?.ParameterSha256 ?? landscape.ParameterSha256).CopyTo(canonical.AsSpan(12));
        for (var index = 0; index < ordered.Length; index++)
            ordered[index].Write(canonical.AsSpan(44 + PlanetShape.CanonicalBytes * index));
        ParameterSha256 = Convert.ToHexStringLower(SHA256.HashData(canonical));
    }

    public PlanetLandscapeRecipe Landscape { get; }
    public PlanetDepositRecipe? Deposits { get; }
    /// <summary>In the order of their numbers.</summary>
    public IReadOnlyList<PlanetShape> Shapes { get; }
    /// <summary>The version that a matching <see cref="PlanetDescriptor"/> needs.</summary>
    public uint GeneratorVersion => Deposits is null ? PlanetDensityField.ShapeGeneratorVersion : PlanetDensityField.ShapeDepositGeneratorVersion;
    public string ParameterSha256 { get; }
}
