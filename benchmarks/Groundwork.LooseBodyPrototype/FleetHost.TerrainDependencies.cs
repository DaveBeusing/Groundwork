using System.Text.Json;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

internal sealed partial class FleetHost
{
    // Opt-in source decorator. Ordinary Source sampling and normal Advance remain unchanged.
    internal sealed class TerrainDependencyObserver(string scenario) : IPlanetBrickSource
    {
        private readonly Source source = new(scenario);
        private long density, material;
        public PlanetDescriptor Descriptor => source.Descriptor;
        public long Density => Interlocked.Read(ref density);
        public long Material => Interlocked.Read(ref material);
        public long SampleDensity(LatticeCoordinate point)
        { Interlocked.Increment(ref density); return source.SampleDensity(point); }
        public ushort SampleMaterial(LatticeCoordinate point)
        { Interlocked.Increment(ref material); return source.SampleMaterial(point); }
    }

    internal static int RunTerrainDependencyProof(string output)
    {
        var path = Path.GetFullPath(output);
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException("Fresh dependency report required.");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(80));
        var cases = new List<object>();
        foreach (var scenario in new[] { "mixed-lod-plane", "mixed-lod-slope-wall" })
        {
            cancellation.Token.ThrowIfCancellationRequested();
            var provider = new TerrainDependencyObserver(scenario);
            using var host = new FleetHost(scenario, terrainDependencyObserver: provider);
            for (int i = 0; i < 256; i++)
            { cancellation.Token.ThrowIfCancellationRequested(); host.Advance(); }
            var journal = new LifecycleCaseReport(scenario, "terrain-dependency-observation");
            host.InitializeLifecycle(journal, cancellation.Token);
            long densityBefore = provider.Density, materialBefore = provider.Material;
            int journalBefore = journal.JournalCount;
            for (int i = 0; i < 8; i++)
                host.ApplyLifecycle(new(i, LifecycleInputKind.Step, default), journal, cancellation.Token);
            long densityDelta = provider.Density - densityBefore, materialDelta = provider.Material - materialBefore;
            var measuredEvents = journal.Journal.AsSpan(journalBefore, journal.JournalCount - journalBefore).ToArray();
            Check(densityDelta == 0 && materialDelta == 0, "Warmed physics accessed the observed terrain provider.");
            Check(!journal.JournalInvalid && measuredEvents.All(e => e.Kind != VolumeEventKind.Admitted),
                "Warmed physics admitted terrain work or lost journal evidence.");
            Check(journal.AcceptedSteps == 8 && host.Fleet.Statistics.Active == 128 && host.Fleet.Statistics.Sleeping == 1024,
                "Dependency observation lost the actual fleet workload.");
            // Positive control executes existing restoration with a fresh decorator over the same source recipe.
            host.Terrain.ChangeView(host.Terrain.View.Frame, host.Terrain.View.RendererEpoch);
            host.Drain();
            var controlProvider = new TerrainDependencyObserver(scenario);
            long controlDensity = controlProvider.Density, controlMaterial = controlProvider.Material;
            int controlJournal = journal.JournalCount;
            host.PublishLifecycleGeometry(journal, null, cancellation.Token, controlProvider);
            var controlEvents = journal.Journal.AsSpan(controlJournal, journal.JournalCount - controlJournal).ToArray();
            Check(controlProvider.Density > controlDensity && controlProvider.Material > controlMaterial &&
                controlEvents.Any(e => e.Kind == VolumeEventKind.Admitted) && !journal.JournalInvalid,
                "Actual restoration failed the provider/admission positive control.");
            cases.Add(new
            {
                scenario, warmupSteps = 256, observedSteps = 8, active = 128, sleeping = 1024,
                densityProviderDelta = densityDelta, materialProviderDelta = materialDelta,
                observedEvents = measuredEvents,
                positiveDensityDelta = controlProvider.Density - controlDensity,
                positiveMaterialDelta = controlProvider.Material - controlMaterial, positiveEvents = controlEvents,
                journalComplete = !journal.JournalInvalid,
                journal = journal.Journal.AsSpan(0, journal.JournalCount).ToArray(),
                scope = "Provider accesses and admitted work only; not all rejected attempts, historical timing attribution or an 8 MiB peak proof. CPU frame acknowledgement only, no native renderer."
            });
        }
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(file, new { schema = "wp18-terrain-dependency-observation-v1", cases },
            HashOptions);
        Console.WriteLine("PASS: both actual fleets, zero observed provider accesses/admitted work; real restoration positive controls.");
        return 0;
    }
}