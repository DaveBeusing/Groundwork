namespace Groundwork.Voxels.Tests;

// Common immutable fixture data only; collision/reference algorithms stay separate.
internal sealed class UniformCollisionTestSource : IPlanetBrickSource
{
    public PlanetDescriptor Descriptor { get; } = new(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
        new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"), 42, 1, 1, 1, new string('a', 64), 128);
    public long SampleDensity(LatticeCoordinate point) => 1;
    public ushort SampleMaterial(LatticeCoordinate point) => 1;
}
