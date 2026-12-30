namespace Groundwork.Voxels.Tests;

/// <summary>Bounded walks through real V2 and V3 terrain with the recipes and the Cave limits of the game (#329).</summary>
/// <remarks>The sites come from the generator definition: the shaft mouth and the chamber of one geology cell, and
/// the frozen crest and valley floor of <see cref="PlanetConnectedTransectTests"/>. V2 has no relief at the last two
/// sites, so its walks are the flat control.</remarks>
[TestClass]
public sealed class WalkingGeologyRouteTests
{
    private const double Radius = 4148;
    private const int Steps = 120;
    private const double Diagonal = 0.70710678118654752;
    private static readonly VolumeQueryLimits Limits = new(16_000_000, 256);
    private static readonly PlanetGeologyRecipe Geology = new(
        new PlanetLandformRecipe(61, 0, 0, new(17, 0), new(11, 0), new(5, 0), 13, 7, 19),
        4, 92, 19, 1, 7, 0, 8, 104, 65536, 65536, 21, 22, 24, 26);
    private static readonly PlanetConnectedRecipe Connected = new(Geology, 2, 512, 384, 256, 128);
    private static readonly (double Forward, double Right)[] Inputs =
    [
        (0, 0), (1, 0), (-1, 0), (0, 1), (0, -1),
        (Diagonal, Diagonal), (Diagonal, -Diagonal), (-Diagonal, Diagonal), (-Diagonal, -Diagonal),
    ];

    public TestContext TestContext { get; set; } = null!;

    // A route starts on the first floor below the given point.
    [TestMethod]
    [DataRow(2u, 42ul, "entrance", 4152d, 55d, 35d)]
    [DataRow(2u, 42ul, "chamber", 4128d, 37d, 37d)]
    [DataRow(2u, 42ul, "ridge", -108d, 0d, -370d)]
    [DataRow(2u, 42ul, "valley", 8d, 0d, -370d)]
    [DataRow(3u, 42ul, "entrance", 4152d, 55d, 35d)]
    [DataRow(3u, 42ul, "chamber", 4128d, 37d, 37d)]
    [DataRow(3u, 42ul, "ridge", -108d, 0d, -370d)]
    [DataRow(3u, 42ul, "valley", 8d, 0d, -370d)]
    [DataRow(3u, 20261111ul, "entrance", 4152d, 55d, 35d)]
    [DataRow(3u, 20261111ul, "chamber", 4128d, 37d, 37d)]
    [DataRow(3u, 20261111ul, "ridge", -174d, 0d, -94d)]
    [DataRow(3u, 20261111ul, "valley", -58d, 0d, -94d)]
    public void EveryStepOfTheFixedRoutesIsAnswered(uint version, ulong seed, string site, double x, double y, double z)
    {
        // Relief sites name only their column on the +Y side. The body starts 4 m above the mean surface.
        if (y == 0)
            y = Math.Sqrt(Radius * Radius - x * x - z * z) + 4;
        using var window = new Window(version, seed, new(x, y, z));
        var start = window.Start;
        int exhausted = 0, frozen = 0;
        var farthest = 0d;
        foreach (var (forward, right) in Inputs)
        {
            var state = start;
            for (var step = 0; step < Steps; step++)
            {
                var label = $"V{version} seed {seed} {site}, input {forward:F1},{right:F1}, step {step}";
                var result = VolumeWalker.Step(window.Generation, state, forward, right, Limits, out var status);
                if (status != VolumeQueryStatus.Clear)
                {
                    // Out of budget, or in contact at the final clearance. Both leave the state unchanged, so the
                    // same input would fail again on every later tick. The exact step has to answer, and it has to
                    // release a body that the final clearance would freeze.
                    Assert.IsTrue(status is VolumeQueryStatus.BudgetExceeded or VolumeQueryStatus.Contact, $"{label}: {status}");
                    Assert.AreEqual(state, result.State, label);
                    var freezes = status == VolumeQueryStatus.Contact;
                    if (freezes)
                        frozen++;
                    else
                        exhausted++;
                    result = VolumeWalker.StepWithExactSlide(window.Generation, state, forward, right, Limits, out status);
                    Assert.AreEqual(VolumeQueryStatus.Clear, status, label);
                    if (freezes)
                        Assert.AreNotEqual(state, result.State, label);
                }
                Assert.AreEqual(VolumeQueryStatus.Clear,
                    VolumeWalker.Validate(window.Generation, result.State, Limits).Status, label);
                // The game can save after every step, and a restored world answers with the default limits.
                Assert.IsTrue(VolumeWalker.ValidateRestore(window.Generation, result.State, VolumeQueryLimits.Default),
                    $"{label}: the state cannot be restored.");
                state = result.State;
            }
            farthest = Math.Max(farthest, Distance(start.Position, state.Position));
        }
        TestContext.WriteLine($"V{version} seed {seed} {site}: {exhausted} exhausted and {frozen} frozen of {Inputs.Length * Steps} steps, farthest {farthest:F2} m");
        Assert.IsGreaterThan(1d, farthest, "The route never left its start.");
        Assert.IsGreaterThan(0, exhausted + frozen, "The route no longer covers the exact step.");
    }

    // Movement needs fine terrain for its downward support probe. The body leans, so close to a coarse brick
    // the probe reaches into it while the body itself still stays outside.
    [TestMethod]
    public void RestoreNeedsFineTerrainForTheSupportProbe()
    {
        var above = new PlanetVector(8, Math.Sqrt(Radius * Radius - 8 * 8 - 370 * 370) + 4, -370);
        using var window = new Window(2, 42, above);
        var selection = window.Generation.Selection;
        var origin = selection.Minimum.Vertex(0, 0, 0);
        var refused = 0;
        for (var brick = 1; brick <= selection.Width; brick++)
        {
            var edge = origin.Z + brick * 32d;
            // The lower cap is the part that reaches farthest toward +Z here.
            PlanetWalkState At(double gap) => window.Start with
            {
                Position = above with
                {
                    Z = (edge - gap - PlanetSurfaceWalker.BodyRadius) / (1 + PlanetSurfaceWalker.BodyRadius / (Radius + 4)),
                },
            };
            if (VolumeWalker.Validate(window.Generation, At(0.0009), VolumeQueryLimits.Default).Status != VolumeQueryStatus.Clear ||
                VolumeWalker.ValidateRestore(window.Generation, At(0.0009), VolumeQueryLimits.Default))
                continue;
            refused++;
            Assert.IsTrue(VolumeWalker.ValidateRestore(window.Generation, At(0.01), VolumeQueryLimits.Default));
        }
        Assert.AreEqual(1, refused, "Exactly one brick face must separate fine from coarse terrain.");
    }

    private static double Distance(PlanetVector a, PlanetVector b) =>
        (new CollisionVector(a) - new CollisionVector(b)).Length;

    private sealed class Window : IDisposable
    {
        private readonly VolumeArtifacts _artifacts;
        internal VolumeGeneration Generation { get; }
        internal PlanetWalkState Start { get; }

        internal Window(uint version, ulong seed, PlanetVector above)
        {
            var descriptor = new PlanetDescriptor(new("00112233-4455-6677-8899-aabbccddeeff"),
                new("a15674a1-cc47-49fc-8c0a-abd0ae90e036"), seed, version, PlanetDensityField.TerrainSchemaVersion, 2,
                version == PlanetGeologyField.ConnectedGeneratorVersion ? Connected.ParameterSha256 : Geology.ParameterSha256, Radius);
            var field = version == PlanetGeologyField.ConnectedGeneratorVersion
                ? PlanetTerrainGenerator.CreateConnected(descriptor, Connected) : new PlanetGeologyField(descriptor, Geology);
            var up = new CollisionVector(above) / new CollisionVector(above).Length;
            var heading = Math.Abs(up.X) > 0.9 ? new CollisionVector(0, -1, 0) : new CollisionVector(1, 0, 0);
            heading -= up * CollisionVector.Dot(heading, up);
            var selection = VolumeStreamingSelection.SelectCave(descriptor, above, heading.Planet,
                new(above, (new CollisionVector(above) + up).Planet, PlanetSurfaceWalker.BodyRadius),
                (heading * 18).Planet, supportCells: 12);
            var store = new PlanetBrickStore(field, (long)selection.Requests.Length * PlanetBrickStore.BrickPayloadBytes,
                selection.Requests.Length);
            foreach (var request in selection.Requests)
                Assert.IsTrue(store.TryGenerate(request.Brick));
            var plan = VolumeMeshPlan.TryCreate(store, selection.Requests, 1, long.MaxValue);
            Assert.IsNotNull(plan);
            var meshes = new List<PlanetVolumeMesh>();
            for (var bz = 0; bz < plan.Depth; bz += 2)
            for (var by = 0; by < plan.Height; by += 2)
            for (var bx = 0; bx < plan.Width; bx += 2)
                meshes.Add(PlanetVolumeMesher.Build(plan, new(plan.Minimum.X + bx, plan.Minimum.Y + by, plan.Minimum.Z + bz),
                    32L * 1024 * 1024)!);
            _artifacts = new(store, plan, [.. meshes]);
            Generation = new(1, VolumeWorkClass.Movement, selection, 0, 1, default, 32L * 1024 * 1024, default, field) { Artifacts = _artifacts };

            var foot = new CollisionVector(above);
            const double radius = PlanetSurfaceWalker.BodyRadius, drop = 16;
            var body = new VolumeCapsule((foot + up * radius).Planet, (foot + up * (PlanetSurfaceWalker.BodyHeight - radius)).Planet, radius);
            var floor = VolumeCollision.Sweep(Generation, body, (up * -drop).Planet, Limits);
            Assert.AreEqual(VolumeQueryStatus.Contact, floor.Status, "No floor below the site.");
            foot -= up * (floor.Fraction * drop - 0.01);
            Start = new(foot.Planet, heading.Planet, default);
            Assert.AreEqual(VolumeQueryStatus.Clear, VolumeWalker.Validate(Generation, Start, Limits).Status, "The site is too narrow for the body.");
        }

        public void Dispose() => _artifacts.Dispose();
    }
}
