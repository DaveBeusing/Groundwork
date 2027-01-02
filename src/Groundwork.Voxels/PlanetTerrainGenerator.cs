namespace Groundwork.Voxels;

/// <summary>Resolves a planet's exact generator and recipe before brick work is admitted.</summary>
public static class PlanetTerrainGenerator
{
    public static IPlanetBrickSource Create(PlanetDescriptor descriptor, PlanetLandformRecipe? landform = null,
        PlanetGeologyRecipe? geology = null)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        return descriptor.GeneratorVersion switch
        {
            PlanetDensityField.GeneratorVersion when landform is not null && geology is null =>
                new PlanetDensityField(descriptor, landform),
            PlanetGeologyField.GeneratorVersion when geology is not null && landform is null =>
                new PlanetGeologyField(descriptor, geology),
            _ => throw new ArgumentException("The generator version requires its matching recipe.", nameof(descriptor)),
        };
    }

    public static PlanetDensityField CreateLandscape(PlanetDescriptor descriptor, PlanetLandscapeRecipe landscape) =>
        new(descriptor, landscape);

    public static PlanetDensityField CreateLandscape(PlanetDescriptor descriptor, PlanetDepositRecipe deposits) =>
        new(descriptor, deposits);

    public static PlanetDensityField CreateLandscape(PlanetDescriptor descriptor, PlanetShapeRecipe shapes) =>
        new(descriptor, shapes);

    public static PlanetGeologyField CreateConnected(PlanetDescriptor descriptor, PlanetConnectedRecipe connected)
    {
        ArgumentNullException.ThrowIfNull(connected);
        return PlanetGeologyField.CreateConnected(descriptor, connected);
    }

    public static PlanetGeologyField CreateSeamed(PlanetDescriptor descriptor, PlanetSeamRecipe seam)
    {
        ArgumentNullException.ThrowIfNull(seam);
        return PlanetGeologyField.CreateSeamed(descriptor, seam);
    }
}
