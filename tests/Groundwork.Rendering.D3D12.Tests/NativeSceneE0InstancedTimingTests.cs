using System.Buffers.Binary;
using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed unsafe partial class NativeSceneE0Tests
{
    private const int InstanceReferenceStride = 16;
    private const int InstanceReferencePayload = 96 * InstanceReferenceStride;
    private const int InstanceReferenceBytes = InstanceReferencePayload + 64;
    private const int InstanceArgumentBytes = 20 + 64;
    private const int InstanceArgsOffset = InstanceReferenceBytes;
    private const int InstanceStatusOffset = InstanceArgsOffset + InstanceArgumentBytes;
    private const int InstanceSceneOffset = InstanceStatusOffset + IndirectStatusBytes;
    private const int InstanceBlankOffset = InstanceSceneOffset + IndirectSceneBytes;
    private const int InstanceUploadBytes = InstanceBlankOffset + InstanceReferenceBytes;
    private const int InstanceReadbackBytes = 2 * InstanceReferenceBytes + InstanceArgumentBytes + IndirectStatusBytes + IndirectGeometryBytes;
    private const int InstanceQueries = 6;
    private static readonly uint[] InstanceCounts = [1, 24, 48, 96];
    private static readonly int[] InstanceArms = [0, 1, 2, 3];
    private static readonly int[] InstanceKernels = [0, 1];
    private static readonly string[] InstanceChallenges = ["empty", "all-rejected", "overflow", "saturated", "unsafe-bounds", "revision-mismatch"];
    private static readonly int[][] InstanceOrders = [[0, 1, 3, 2], [1, 2, 0, 3], [3, 0, 2, 1], [2, 3, 1, 0]];
    private static readonly int[][] InstanceKernelOrders = [[0, 1], [1, 0], [1, 0], [0, 1]];
    private static readonly int[] InstanceFusedKernels = [1, 2];
    private static readonly int[][] InstanceFusedKernelOrders = [[1, 2], [2, 1], [2, 1], [1, 2]];

    private static IEnumerable<(int Arm, int Kernel, int Variant, int Block, int Phase)> InstanceSchedule(bool full)
    {
        foreach (var kernel in InstanceKernels)
            foreach (var arm in InstanceArms)
                for (var warm = 0; warm < (full ? 4 : 2); warm++) yield return (arm, kernel, warm % 2, -1, 0);
        if (!full) yield break;
        foreach (var kernel in InstanceKernels) yield return (0, kernel, 0, -1, 2);
        for (var block = 0; block < InstanceOrders.Length; block++)
            foreach (var kernel in InstanceKernelOrders[block])
                foreach (var arm in InstanceOrders[block])
                    for (var variant = 0; variant < 2; variant++) yield return (arm, kernel, variant, block, 1);
        foreach (var kernel in InstanceKernels) yield return (0, kernel, 0, 4, 2);
    }

    private static int InstanceChallengePhase(string challenge) => challenge switch
    {
        "empty" or "all-rejected" => 5, // Valid ordinary visibility inputs, not injected faults.
        "overflow" or "saturated" or "unsafe-bounds" or "revision-mismatch" => 3,
        _ => throw new InvalidOperationException("Unknown instance correctness case."),
    };

    private static IEnumerable<(int Arm, int Kernel, int Variant, int Block, int Phase)> InstanceFusedSchedule(bool full)
    {
        foreach (var kernel in InstanceFusedKernels)
            foreach (var arm in InstanceArms)
                for (var warm = 0; warm < (full ? 4 : 2); warm++) yield return (arm, kernel, warm % 2, -1, 0);
        if (!full) yield break;
        foreach (var kernel in InstanceFusedKernels) yield return (0, kernel, 0, -1, 2);
        for (var block = 0; block < InstanceOrders.Length; block++)
            foreach (var kernel in InstanceFusedKernelOrders[block])
                foreach (var arm in InstanceOrders[block])
                    for (var variant = 0; variant < 2; variant++) yield return (arm, kernel, variant, block, 1);
        foreach (var kernel in InstanceFusedKernels) yield return (0, kernel, 0, 4, 2);
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void WarpInstancedSelectionTimestampsAndFallbackAreValid()
        => RunInstancedExperiment(warp: true, full: false, TestContext.WriteLine);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void HardwareInstancedSelectionExploratoryTimings()
        => RunInstancedExperiment(warp: false, full: true, TestContext.WriteLine);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void WarpFusedInstancedSelectionTimestampsAndFallbackAreValid()
        => RunInstancedExperiment(warp: true, full: false, TestContext.WriteLine, fusedComparison: true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void HardwareFusedInstancedSelectionExploratoryTimings()
        => RunInstancedExperiment(warp: false, full: true, TestContext.WriteLine, fusedComparison: true);

    [TestMethod]
    public void FusedInstancedTimingContractsBoundWorkAndSelection()
    {
        var schedule = InstanceCounts.SelectMany(_ => InstanceFusedSchedule(true)).ToArray();
        Assert.HasCount(400, schedule);
        Assert.IsFalse(schedule.Any(row => row.Kernel == 0));
        foreach (var kernel in InstanceFusedKernels)
        foreach (var arm in InstanceArms)
        foreach (var variant in new[] { 0, 1 })
            Assert.AreEqual(16, schedule.Count(row => row.Phase == 1 && row.Kernel == kernel && row.Arm == arm && row.Variant == variant));
        foreach (var order in InstanceFusedKernelOrders) CollectionAssert.AreEquivalent(InstanceFusedKernels, order);
        var challenges = InstanceChallenges.SelectMany(challenge => InstanceFusedKernels.SelectMany(kernel =>
            InstanceArms.Select(arm => (Arm: arm, Kernel: kernel, Phase: InstanceChallengePhase(challenge))))).ToArray();
        Assert.HasCount(48, challenges);
        Assert.AreEqual(32, challenges.Count(row => row.Phase == 3));
        Assert.AreEqual(16, challenges.Count(row => row.Phase == 5));
        foreach (var arm in InstanceArms)
            Assert.AreEqual(arm == 0 ? 116 : 100, schedule.Count(row => row.Arm == arm) + challenges.Count(row => row.Arm == arm && row.Phase == 5));
        Assert.IsLessThanOrEqualTo(488, schedule.Length + challenges.Length + 10);
        Assert.AreEqual(16, InstanceFusedSchedule(false).Count());
        Assert.IsLessThanOrEqualTo(71, InstanceFusedSchedule(false).Count() + challenges.Length + 7);
        CheckInstanceFusedSelection();
    }

    [TestMethod]
    public void InstancedTimingContractsBoundSamplesReferencesAndQueries()
    {
        Assert.AreEqual(16, Marshal.SizeOf<InstanceReference>());
        var schedule = InstanceCounts.SelectMany(_ => InstanceSchedule(true)).ToArray();
        Assert.HasCount(400, schedule);
        Assert.AreEqual(112, schedule.Count(row => row.Arm == 0));
        foreach (var arm in InstanceArms.Skip(1)) Assert.AreEqual(96, schedule.Count(row => row.Arm == arm));
        foreach (var kernel in InstanceKernels)
            foreach (var arm in InstanceArms)
                foreach (var variant in new[] { 0, 1 })
                    Assert.AreEqual(16, schedule.Count(row => row.Phase == 1 && row.Kernel == kernel && row.Arm == arm && row.Variant == variant));
        var challenges = InstanceChallenges.SelectMany(challenge => InstanceKernels.SelectMany(kernel =>
            InstanceArms.Select(arm => (Arm: arm, Kernel: kernel, Phase: InstanceChallengePhase(challenge))))).ToArray();
        Assert.HasCount(48, challenges);
        Assert.AreEqual(32, challenges.Count(row => row.Phase == 3));
        Assert.AreEqual(16, challenges.Count(row => row.Phase == 5));
        foreach (var arm in InstanceArms)
        {
            var ordinary = schedule.Count(row => row.Arm == arm) + challenges.Count(row => row.Arm == arm && row.Phase == 5);
            Assert.AreEqual(arm == 0 ? 116 : 100, ordinary);
            Assert.IsLessThanOrEqualTo(120, ordinary);
        }
        Assert.IsLessThanOrEqualTo(488, schedule.Length + challenges.Length + 10); // All primes/edge/fault submissions count.
        Assert.ThrowsExactly<InvalidOperationException>(() => InstanceChallengePhase("not-a-declared-case"));
        Assert.IsLessThan(1024 * 1024, Marshal.SizeOf<InstanceSample>() * 488 + 2 * 64 * 64 * 8 + 65536);
        Assert.IsNull(InstanceGpuDuration(2, 1, 100));
        Assert.IsNull(InstanceGpuDuration(1, 2, 0));
        Assert.AreEqual(500_000d, InstanceGpuDuration(1, 2, 2));
        foreach (var count in new uint[] { 0, 1, 24, 48, 96 })
        {
            var fixture = InstanceFixture(count);
            var refs = new InstanceReference[96];
            var selected = SelectInstanceReferences(fixture, refs);
            Assert.AreEqual((uint)Enumerable.Range(0, (int)count).Count(fixture.Visible), selected);
            for (var i = 0; i < selected; i++)
            {
                Assert.IsTrue(fixture.Visible((int)refs[i].Payload));
                if (i > 0) Assert.IsGreaterThan(refs[i - 1].Payload, refs[i].Payload);
            }
        }
        Assert.ThrowsExactly<InvalidOperationException>(() => InstanceFixture(97));
        Assert.ThrowsExactly<InvalidOperationException>(() => InstanceFixture(uint.MaxValue));
        foreach (var order in InstanceOrders) CollectionAssert.AreEquivalent(InstanceArms, order);
        var target = new InstanceReference[96]; var written = new InstanceReference[96]; var desired = new InstanceReference[96]; var writtenCount = 0;
        desired[0] = new(Vector3.Zero, 3); desired[1] = new(Vector3.Zero, 9);
        Assert.AreEqual(32, WriteChangedInstanceReferences(target, desired, written, 2, ref writtenCount));
        Assert.AreEqual(0, WriteChangedInstanceReferences(target, desired, written, 2, ref writtenCount));
        Assert.AreEqual(0, WriteChangedInstanceReferences(target, desired, written, 0, ref writtenCount));
        Assert.AreEqual(0, WriteChangedInstanceReferences(target, desired, written, 2, ref writtenCount));
        desired[0] = new(Vector3.Zero, 9);
        Assert.AreEqual(16, WriteChangedInstanceReferences(target, desired, written, 1, ref writtenCount));
        var moving = InstanceFixture(96); var before = SelectInstanceReferences(moving, desired); moving.CameraX = .5f;
        Assert.IsLessThan(before, SelectInstanceReferences(moving, desired));
        Assert.ThrowsExactly<InvalidOperationException>(() => SelectInstanceReferences(moving, new InstanceReference[95]));
        CheckInstanceParallelPrefix();
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct InstanceReference(Vector3 Offset, uint Payload);

    // Fixed-size raw rows are buffered; JSON formatting and I/O occur only after the schedule.
    [StructLayout(LayoutKind.Sequential)]
    private struct InstanceSample
    {
        public int Attempt, Arm, Kernel, Count, Variant, Block, Phase, SceneCopies, ChangedReferenceBytes;
        public uint Selected;
        public long CpuStart, Prepared, Recorded, Submitted, Retired, ReadbackComplete, AllocatedBytes;
        public ulong Fence, G0, G1, G2, G3, G4, G5;
        public int SignalResult;
        public bool Executed, GpuValid, Fallback;
    }

    private static double? InstanceGpuDuration(ulong start, ulong end, ulong frequency)
        => frequency == 0 || end < start ? null : (end - start) * 1_000_000d / frequency;

    private static IndirectFixture InstanceFixture(uint count)
    {
        var fixture = new IndirectFixture("instanced-sparse", count);
        for (var i = 0; i < (int)count; i++)
        {
            if (count > 1 && i % 4 == 0) fixture.Word(i, 44, 1); // Reject actual on-screen geometry.
            if (i % 4 == 1) { fixture.Float(i, 0, 4); fixture.Float(i, 16, 4); }
        }
        return fixture;
    }

    private static uint SelectInstanceReferences(IndirectFixture fixture, Span<InstanceReference> references)
    {
        fixture.Validate();
        if (references.Length < 96) throw new InvalidOperationException("Complete instance fallback does not fit.");
        uint count = 0;
        for (var i = 0; i < (int)fixture.Count; i++)
            if (fixture.Visible(i)) references[(int)count++] = new(Vector3.Zero, (uint)i);
        return count;
    }

    private static void CheckInstanceParallelPrefix()
    {
        // Independent expected ranks are the existing scalar CPU visibility/selection oracle.
        foreach (var active in new uint[] { 0, 1, 24, 48, 96 })
        foreach (var allVisible in new[] { false, true })
        {
            var fixture = InstanceFixture(active); var selected = new InstanceReference[96];
            if (allVisible) for (var lane = 0; lane < active; lane++) fixture.Float(lane, 16, float.NaN);
            var total = SelectInstanceReferences(fixture, selected); var prefix = new uint[128]; var previous = new uint[128];
            for (var lane = 0; lane < 128; lane++) prefix[lane] = lane < active && fixture.Visible(lane) ? 1u : 0u;
            for (var offset = 1; offset < 128; offset <<= 1)
            {
                prefix.CopyTo(previous, 0); // All reads complete before the shader's write phase.
                for (var lane = 0; lane < 128; lane++) prefix[lane] = previous[lane] + (lane >= offset ? previous[lane - offset] : 0);
            }
            Assert.AreEqual(total, prefix[127]);
            for (var lane = 0; lane < active; lane++)
                if (fixture.Visible(lane)) Assert.AreEqual((uint)lane, selected[prefix[lane] - 1].Payload);
            foreach (var capacity in new uint[] { 0, 1, 2, 96 })
            {
                var accepted = 0u;
                for (var lane = 0; lane < active; lane++) if (fixture.Visible(lane) && prefix[lane] - 1 < capacity) accepted++;
                Assert.AreEqual(Math.Min(total, capacity), accepted);
            }
        }
    }

    private static void CheckInstanceFusedSelection()
    {
        // CPU contract model, not shader execution: compare rank writes and complete fallback to the scalar oracle.
        foreach (var active in new uint[] { 0, 1, 24, 48, 96 })
        foreach (var allVisible in new[] { false, true })
        foreach (var capacity in new uint[] { 0, 1, 2, 96 })
        foreach (var saturated in new[] { false, true })
        {
            var fixture = InstanceFixture(active);
            if (allVisible) for (var lane = 0; lane < active; lane++) fixture.Float(lane, 16, float.NaN);
            var fallback = new InstanceReference[96];
            Array.Fill(fallback, new InstanceReference(Vector3.Zero, uint.MaxValue));
            var total = SelectInstanceReferences(fixture, fallback);
            var compact = new InstanceReference[96]; var final = new InstanceReference[96];
            Array.Fill(compact, new InstanceReference(Vector3.Zero, uint.MaxValue));
            Array.Fill(final, new InstanceReference(Vector3.Zero, uint.MaxValue));
            var prefix = new uint[128]; var previous = new uint[128];
            for (var lane = 0; lane < 128; lane++) prefix[lane] = lane < active && fixture.Visible(lane) ? 1u : 0u;
            for (var offset = 1; offset < 128; offset <<= 1)
            {
                prefix.CopyTo(previous, 0);
                for (var lane = 0; lane < 128; lane++) prefix[lane] = previous[lane] + (lane >= offset ? previous[lane - offset] : 0);
            }
            Assert.AreEqual(total, prefix[127]);
            var full = prefix[127] > capacity || saturated;
            for (var lane = 0; lane < 128; lane++)
            {
                if (lane < active && fixture.Visible(lane))
                {
                    var rank = prefix[lane] - 1;
                    if (rank < capacity) compact[rank] = new(Vector3.Zero, (uint)lane);
                    if (!full) final[rank] = new(Vector3.Zero, (uint)lane);
                }
                if (full && lane < 96) final[lane] = fallback[lane];
            }
            CollectionAssert.AreEqual(fallback, final);
            for (var i = 0; i < Math.Min(total, capacity); i++) Assert.AreEqual(fallback[i], compact[i]);
            for (var i = Math.Min(total, capacity); i < 96; i++) Assert.AreEqual(uint.MaxValue, compact[i].Payload);
            Assert.AreEqual(total > capacity || saturated, full);
        }
    }

    private static int WriteChangedInstanceReferences(Span<InstanceReference> target, ReadOnlySpan<InstanceReference> desired,
        Span<InstanceReference> written, int selected, ref int writtenCount)
    {
        var bytes = 0;
        for (var i = 0; i < selected; i++)
        {
            if (i < writtenCount && desired[i] == written[i]) continue;
            target[i] = desired[i]; written[i] = desired[i]; bytes += InstanceReferenceStride;
        }
        writtenCount = Math.Max(writtenCount, selected);
        return bytes;
    }

    private static string InstanceHash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void RunInstancedExperiment(bool warp, bool full, Action<string> evidence, bool fusedComparison = false)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("GROUNDWORK_E0_NATIVE_WINDOW")))
            Assert.Inconclusive("Instanced E0 requires its reviewed coordinated native window.");
        lock (AdmissionGate)
        {
            if (_running) throw new InvalidOperationException("E0 already has an active admission.");
            if (_quarantine is { } held)
            {
                if (!held.CanSettle) throw new InvalidOperationException("E0 retains unresolved native custody.");
                _quarantine = null; held.Settle();
            }
            _running = true;
        }
        try { RunInstancedOwned(warp, full, evidence, fusedComparison); }
        finally { lock (AdmissionGate) { _running = false; } }
    }

    private static void RunInstancedOwned(bool warp, bool full, Action<string> evidence, bool fusedComparison = false)
    {
        if (fusedComparison)
        {
            var originalEvidence = evidence;
            evidence = line => originalEvidence(line.Replace("E0 instanced ", "E0 fused ", StringComparison.Ordinal));
            evidence("E0 fused schema=instanced-fused-paired-v1 kernels=1:parallel128-two-dispatch,2:fused128-one-dispatch; distinct paired dataset");
        }
        var hostClock = Stopwatch.StartNew();
        var triangle = RenderMesh.Create([new(-.04f, -.04f, 0), new(.04f, -.04f, 0), new(0, .04f, 0)], [0, 1, 2]);
        var ledger = new ResourceDiagnostics();
        var owner = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
            region: new RenderMeshRegion([new(triangle, Vector3.Zero)]), resourceDiagnostics: ledger,
            skyLookupPrototype: false, skyLookupResourceReuse: false, twilightPreview: false, skySolarTable: false,
            fuseTerrainSky: false, skyAtlasPrefilter: false, flatFusedSky: false, skyFallbackAtlas: false, parallelSkyChart: false, opticalPreview: false);
        var context = new InstancedContext(owner, triangle, hostClock, evidence, fusedComparison);
        var rows = new InstanceSample[488];
        var rowCount = 0;
        var complete = false;
        try
        {
            Assert.IsTrue(owner.DebugLayerEnabled && owner.DredEnabled);
            Assert.AreEqual(warp, owner.Adapter.IsSoftware);
            if (!warp) Assert.IsFalse(string.IsNullOrWhiteSpace(owner.Adapter.DriverVersion));
            evidence($"E0 adapter {owner.Adapter}, DebugLayer={owner.DebugLayerEnabled}, DRED={owner.DredEnabled}, window={Environment.GetEnvironmentVariable("GROUNDWORK_E0_NATIVE_WINDOW")}, experiment={(fusedComparison ? "instanced-fused-paired-v1" : "instanced-selection-timing")}, hostedPerformanceConclusion=False");
            using (var process = Process.GetCurrentProcess())
            {
                evidence($"E0 instanced host pid={Environment.ProcessId} runtime={RuntimeInformation.FrameworkDescription} os={RuntimeInformation.OSDescription} cpuCount={Environment.ProcessorCount} affinity={process.ProcessorAffinity} priority={process.PriorityClass} cpuFrequency={Stopwatch.Frequency} background={Environment.GetEnvironmentVariable("GROUNDWORK_E0_CPU_BACKGROUND") ?? "not supplied; CPU background not excluded"}");
                if (process.MainModule?.FileName is { } executable) evidence($"E0 instanced executable={executable} sha256={InstanceHash(executable)}");
            }
            foreach (var assembly in new[] { typeof(NativeSceneE0Tests).Assembly, typeof(GpuDevice).Assembly, typeof(RenderMesh).Assembly })
                evidence($"E0 instanced assembly={assembly.Location} sha256={InstanceHash(assembly.Location)} version={assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}");
            evidence("E0 instanced quality=64x64 RGBA8 D32 one opaque triangle/group; auxiliary48B scene is not persistent ABI1; arms=A/B/C0/C; CPU full fallback retained; no CPU visibility elimination; no installed/production/reference qualification");
            var initializationStart = Stopwatch.GetTimestamp();
            context.Initialize(ledger);
            evidence($"E0 instanced initializationQpc={Stopwatch.GetTimestamp() - initializationStart} hostElapsedMs={hostClock.Elapsed.TotalMilliseconds}; includes resource/pipeline/shader/query creation, outside sample timings");
            foreach (var count in full ? InstanceCounts : new uint[] { 24 })
            {
                var fixture = InstanceFixture(count);
                var kernelDescription = fusedComparison
                    ? "kernelVersion=stable-prefix128-fused-v1 kernel1=parallel128-two-dispatch kernel2=fused128-one-dispatch kernelOrder=1,2/2,1/2,1/1,2"
                    : "kernelVersion=stable-prefix128-v1 kernel0=original-scalar kernel1=parallel128 kernelOrder=0,1/1,0/1,0/0,1";
                evidence($"E0 instanced workload count={count} sceneSha256={Convert.ToHexString(SHA256.HashData(fixture.Bytes))} revision={fixture.Revision} cameraBits=0,0x3f000000 order=0,1,3,2/1,2,0,3/3,0,2,1/2,3,1,0 {kernelDescription} measuredPerVariant={(full ? 4 : 0)}");
                context.Prime(fixture); // Every real prime is charged against the same submission ceiling.
                byte[]?[] expected = new byte[2][];
                void Sample(int arm, int kernel, int variant, int block, int phase)
                {
                    if (rowCount >= rows.Length) throw new InvalidOperationException("E0 sample capacity exhausted.");
                    fixture.CameraX = variant == 0 ? 0 : .5f;
                    var row = new InstanceSample { Attempt = rowCount, Arm = arm, Kernel = kernel, Count = (int)count, Variant = variant, Block = block, Phase = phase };
                    try
                    {
                        var image = context.RecordAndRead(fixture, ref row);
                        CheckIndirectPixels(image, fixture);
                        if (arm == 0 && expected[variant] is null) expected[variant] = image;
                        else { Assert.IsNotNull(expected[variant]); CollectionAssert.AreEqual(expected[variant]!, image); }
                    }
                    finally { rows[rowCount++] = row; }
                }
                foreach (var item in fusedComparison ? InstanceFusedSchedule(full) : InstanceSchedule(full)) Sample(item.Arm, item.Kernel, item.Variant, item.Block, item.Phase);
            }
            // Both valid edge controls and injected faults are excluded from measured Phase1.
            foreach (var fault in InstanceChallenges)
            {
                var fixture = InstanceFixture(fault == "empty" ? 0u : 96u);
                if (fault == "all-rejected") for (var i = 0; i < 96; i++) fixture.Word(i, 44, 1);
                if (fault == "overflow") fixture.CompactCapacity = 2;
                fixture.ForceSaturatedCount = fault == "saturated";
                if (fault == "unsafe-bounds") for (var i = 0; i < 96; i++) fixture.Float(i, 16, float.NaN); // All96 fail open; geometry stays finite.
                if (fault == "revision-mismatch") fixture.Word(0, 40, fixture.Revision + 1); // Masked rejection must fail open.
                if (fault is "unsafe-bounds" or "revision-mismatch") Assert.IsTrue(fixture.Visible(0));
                context.Prime(fixture);
                byte[]? expected = null;
                foreach (var kernel in fusedComparison ? InstanceFusedKernels : InstanceKernels)
                for (var arm = 0; arm < 4; arm++)
                {
                    var row = new InstanceSample { Attempt = rowCount, Arm = arm, Kernel = kernel, Count = (int)fixture.Count, Block = -2, Phase = InstanceChallengePhase(fault) };
                    try
                    {
                        var image = context.RecordAndRead(fixture, ref row); CheckIndirectPixels(image, fixture);
                        if (expected is null) expected = image; else CollectionAssert.AreEqual(expected, image);
                    }
                    finally { rows[rowCount++] = row; }
                }
                evidence($"E0 instanced correctnessCase={fault} phase={InstanceChallengePhase(fault)} passed controls=A/B/C0/C kernels={(fusedComparison ? "parallel/fused" : "scalar/parallel")}");
            }
            complete = true;
        }
        finally
        {
            try { context.Dispose(); }
            finally
            {
                var logStart = Stopwatch.GetTimestamp();
                evidence($"E0 instanced complete={complete} rows={rowCount} actualSubmissions={context.Submissions} gpuFrequency={context.Frequency} cpuFrequency={Stopwatch.Frequency} fullSchedule={full} rawLimitBytes=16777216 bufferedLimitBytes=1048576");
                for (var i = 0; i < rowCount; i++) evidence("E0 instanced row=" + JsonSerializer.Serialize(rows[i], InstanceJsonOptions));
                var stages = fusedComparison
                    ? "kernel1 G1..2=compact+ordering,G2..3=selector+ordering; kernel2 G1..2=cull+prefix+selection+args,G2..3=postdispatch-barriers-only; no separate fused selector timing; both G0..1=init,G3..4=graphics,G4..5=readback and directly enclosing0..4,0..5"
                    : "GPU stages init/compact/select/graphics/readback and enclosing0..4,0..5";
                evidence($"E0 instanced rowSerializationQpc={Stopwatch.GetTimestamp() - logStart}; phases0=warmup,1=measured,2=A-drift,3=fault,4=scene-prime,5=ordinary-visibility-edge; CPU timestamps include instrumentation; {stages}; do not sum quantiles");
            }
        }
    }

    private static readonly JsonSerializerOptions InstanceJsonOptions = new() { IncludeFields = true };

    private sealed class InstancedContext(GpuDevice owner, RenderMesh triangle, Stopwatch hostClock, Action<string> evidence, bool fusedComparison = false) : IDisposable
    {
        private readonly List<nint> _native = [];
        private readonly Dictionary<nint, D3D12_RESOURCE_STATES> _states = [];
        private readonly InstanceReference[] _scratch = new InstanceReference[96], _written = new InstanceReference[96];
        private int _writtenCount;
        private bool _disposed;
        private AutoResetEvent? _wake;
        private ID3D12Resource* _upload, _scene, _compact, _finalReferences, _arguments, _status, _color, _depth, _pixels, _diagnostics, _queryResults, _geometry;
        private byte* _mapped;
        private ID3D12QueryHeap* _queries;
        private ID3D12RootSignature* _computeRoot, _graphicsRoot;
        private ID3D12PipelineState* _computePipeline, _parallelPipeline, _fusedPipeline, _graphicsPipeline;
        private ID3D12CommandSignature* _signature;
        private ID3D12CommandAllocator* _allocator;
        private ID3D12GraphicsCommandList* _commands;
        private D3D12_CPU_DESCRIPTOR_HANDLE _rtv, _dsv;
        private D3D12_PLACED_SUBRESOURCE_FOOTPRINT _colorFootprint, _depthFootprint;
        private ulong _pixelBytes;
        private byte[]? _sceneBytes;
        internal int Submissions { get; private set; }
        internal ulong Frequency { get; private set; }

        private void Budget()
        {
            if (hostClock.Elapsed >= TimeSpan.FromMinutes(9) || Submissions >= 488)
                throw new InvalidOperationException("E0 instanced admission stopped before work/cleanup reserve expires.");
        }

        private ID3D12Resource* Resource(D3D12_RESOURCE_DESC description, D3D12_HEAP_TYPE heap, D3D12_RESOURCE_STATES state, D3D12_CLEAR_VALUE* clear = null)
        {
            var result = CreateResource(owner.Device, heap, description, state, clear);
            _native.Add((nint)result); _states.Add((nint)result, state); return result;
        }

        private void Change(ID3D12Resource* resource, D3D12_RESOURCE_STATES state)
        {
            var before = _states[(nint)resource];
            if (state == before) return;
            Transition(_commands, resource, before, state); _states[(nint)resource] = state;
        }

        private ID3D12DescriptorHeap* Heap(D3D12_DESCRIPTOR_HEAP_TYPE type)
        {
            var desc = new D3D12_DESCRIPTOR_HEAP_DESC { Type = type, NumDescriptors = 1 };
            ID3D12DescriptorHeap* heap = null;
            Check(owner.Device->CreateDescriptorHeap(&desc, __uuidof<ID3D12DescriptorHeap>(), (void**)&heap), "Instanced attachment heap");
            _native.Add((nint)heap); return heap;
        }

        internal void Initialize(ResourceDiagnostics ledger)
        {
            Budget();
            var device = owner.Device;
            var sm = new D3D12_FEATURE_DATA_SHADER_MODEL { HighestShaderModel = D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_0 };
            Check(device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_SHADER_MODEL, &sm, (uint)sizeof(D3D12_FEATURE_DATA_SHADER_MODEL)), "Instanced shader capability");
            Assert.IsGreaterThanOrEqualTo((uint)D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_0, (uint)sm.HighestShaderModel);
            var options = new D3D12_FEATURE_DATA_D3D12_OPTIONS16();
            var gpuUpload = device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_D3D12_OPTIONS16, &options, (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS16)).Value >= 0 && options.GPUUploadHeapSupported;
            var heapType = gpuUpload ? D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_GPU_UPLOAD : D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD;
            evidence($"E0 instanced referenceHeap={heapType} persistentlyMapped=True defaultCopyForCpuReferences=False");
            ulong frequency = 0; Check(owner.Queue->GetTimestampFrequency(&frequency), "Instanced queue frequency");
            if (frequency == 0) throw new InvalidOperationException("Instanced queue frequency unavailable.");
            Frequency = frequency;
            Assert.IsNotNull(owner.ActiveMeshGeometry); Assert.AreEqual(IndirectGeometryBytes, owner.ActiveMeshGeometry.PackedBytes);
            _geometry = owner.ActiveMeshGeometry.Resource;
            CheckIndirectRange(3, 24, 0, 0, 0, 8, IndirectArgsBytes, IndirectStatusBytes);
            var color = Texture(64, 64, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET);
            var depth = Texture(64, 64, DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL);
            D3D12_PLACED_SUBRESOURCE_FOOTPRINT cf, df; ulong cb, db;
            device->GetCopyableFootprints(&color, 0, 1, 0, &cf, null, null, &cb);
            var depthOffset = (cb + 511) & ~511UL;
            device->GetCopyableFootprints(&depth, 0, 1, depthOffset, &df, null, null, &db);
            _colorFootprint = cf; _depthFootprint = df; _pixelBytes = depthOffset + db;
            var descriptions = new[] { Buffer(InstanceUploadBytes), Buffer(IndirectSceneBytes), Buffer(InstanceReferenceBytes), Buffer(InstanceReferenceBytes), Buffer(InstanceArgumentBytes), Buffer(IndirectStatusBytes), color, depth, Buffer(_pixelBytes), Buffer(InstanceReadbackBytes), Buffer(InstanceQueries * 8) };
            for (var i = 2; i <= 5; i++) descriptions[i].Flags = D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            Assert.IsTrue(ledger.TryRead(out var baseline)); Assert.IsFalse(baseline.LedgerOverflowed || baseline.LedgerHasUnknownSizes);
            ulong reserved = 0;
            foreach (var kind in Enum.GetValues<D3D12ResourceOwner>()) { var balance = baseline.GetBalance(kind); reserved = checked(reserved + balance.LiveBytes + balance.RetainedBytes); }
            foreach (var value in descriptions) { var desc = value; reserved = checked(reserved + device->GetResourceAllocationInfo(0, 1, &desc).SizeInBytes); }
            // Conservative logical precharge for two one-entry attachment heaps and the tiny query heap.
            reserved = checked(reserved + 3 * 65536UL);
            if (reserved > NativeLimit || InstanceUploadBytes + _pixelBytes + 1048576 > NativeLimit) throw new InvalidOperationException("Instanced native/CPU quota exceeded before allocation.");
            _upload = Resource(descriptions[0], heapType, gpuUpload ? D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON : D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            _scene = Resource(descriptions[1], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _compact = Resource(descriptions[2], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _finalReferences = Resource(descriptions[3], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _arguments = Resource(descriptions[4], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _status = Resource(descriptions[5], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            var colorClear = new D3D12_CLEAR_VALUE { Format = color.Format }; colorClear.Color[3] = 1;
            var depthClear = new D3D12_CLEAR_VALUE { Format = depth.Format, DepthStencil = new() { Depth = 1 } };
            _color = Resource(color, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET, &colorClear);
            _depth = Resource(depth, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE, &depthClear);
            _pixels = Resource(descriptions[8], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _diagnostics = Resource(descriptions[9], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _queryResults = Resource(descriptions[10], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            void* mapped = null; var noRead = new D3D12_RANGE(); Check(_upload->Map(0, &noRead, &mapped), "Instanced persistent reference map"); _mapped = (byte*)mapped;
            new Span<byte>(_mapped, InstanceUploadBytes).Clear();
            for (var i = 0; i < 96; i++) { Word(12 + i * 16, uint.MaxValue); Word(InstanceBlankOffset + 12 + i * 16, uint.MaxValue); }
            for (var i = InstanceReferencePayload; i < InstanceReferenceBytes; i += 4) { Word(i, Sentinel); Word(InstanceBlankOffset + i, Sentinel); }
            for (var i = 20; i < InstanceArgumentBytes; i += 4) Word(InstanceArgsOffset + i, Sentinel);
            for (var i = 96; i < 128; i++) Word(InstanceStatusOffset + 16 + i * 4, Sentinel);
            _rtv = Heap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV)->GetCPUDescriptorHandleForHeapStart();
            _dsv = Heap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_DSV)->GetCPUDescriptorHandleForHeapStart();
            device->CreateRenderTargetView(_color, null, _rtv); device->CreateDepthStencilView(_depth, null, _dsv);
            var qdesc = new D3D12_QUERY_HEAP_DESC { Type = D3D12_QUERY_HEAP_TYPE.D3D12_QUERY_HEAP_TYPE_TIMESTAMP, Count = InstanceQueries };
            ID3D12QueryHeap* query = null; Check(device->CreateQueryHeap(&qdesc, __uuidof<ID3D12QueryHeap>(), (void**)&query), "Instanced query heap"); _queries = query; _native.Add((nint)query);
            _computeRoot = CreateInstancedRoot(device, true); _native.Add((nint)_computeRoot);
            _graphicsRoot = CreateInstancedRoot(device, false); _native.Add((nint)_graphicsRoot);
            ID3DBlob* cs = null; ID3DBlob* parallel = null; ID3DBlob* fused = null; ID3DBlob* vs = null; ID3DBlob* ps = null;
            try
            {
                cs = CompileIndirect(InstanceComputeSource, "main", "cs_5_1");
                parallel = CompileIndirect(InstanceParallelComputeSource, "main", "cs_5_1");
                if (fusedComparison) fused = CompileIndirect(InstanceFusedComputeSource, "main", "cs_5_1");
                vs = CompileIndirect(InstanceGraphicsSource, "vsMain", "vs_5_1"); ps = CompileIndirect(InstanceGraphicsSource, "psMain", "ps_5_1");
                var cdesc = new D3D12_COMPUTE_PIPELINE_STATE_DESC { pRootSignature = _computeRoot, CS = new() { pShaderBytecode = cs->GetBufferPointer(), BytecodeLength = cs->GetBufferSize() } };
                ID3D12PipelineState* pipeline = null; Check(device->CreateComputePipelineState(&cdesc, __uuidof<ID3D12PipelineState>(), (void**)&pipeline), "Instanced compute pipeline"); _computePipeline = pipeline; _native.Add((nint)pipeline);
                cdesc.CS = new() { pShaderBytecode = parallel->GetBufferPointer(), BytecodeLength = parallel->GetBufferSize() };
                pipeline = null; Check(device->CreateComputePipelineState(&cdesc, __uuidof<ID3D12PipelineState>(), (void**)&pipeline), "Instanced parallel compute pipeline"); _parallelPipeline = pipeline; _native.Add((nint)pipeline);
                if (fusedComparison)
                {
                    cdesc.CS = new() { pShaderBytecode = fused->GetBufferPointer(), BytecodeLength = fused->GetBufferSize() };
                    pipeline = null; Check(device->CreateComputePipelineState(&cdesc, __uuidof<ID3D12PipelineState>(), (void**)&pipeline), "Instanced fused compute pipeline"); _fusedPipeline = pipeline; _native.Add((nint)pipeline);
                    evidence("E0 instanced fusedPsoCount=1 retainedBy=existing-custody setupOutsideSamples=True committedResourceLedgerUnchanged=True driverPrivateAllocationBytes=unknown");
                }
                _graphicsPipeline = CreateInstancedGraphics(device, _graphicsRoot, vs, ps); _native.Add((nint)_graphicsPipeline);
            }
            finally { Release(ps); Release(vs); Release(fused); Release(parallel); Release(cs); }
            D3D12_INDIRECT_ARGUMENT_DESC argument = new() { Type = D3D12_INDIRECT_ARGUMENT_TYPE.D3D12_INDIRECT_ARGUMENT_TYPE_DRAW_INDEXED };
            var signatureDesc = new D3D12_COMMAND_SIGNATURE_DESC { ByteStride = 20, NumArgumentDescs = 1, pArgumentDescs = &argument };
            ID3D12CommandSignature* signature = null; Check(device->CreateCommandSignature(&signatureDesc, null, __uuidof<ID3D12CommandSignature>(), (void**)&signature), "Instanced signature"); _signature = signature; _native.Add((nint)signature);
            ID3D12CommandAllocator* allocator = null; Check(device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT, __uuidof<ID3D12CommandAllocator>(), (void**)&allocator), "Instanced allocator"); _allocator = allocator; _native.Add((nint)allocator);
            ID3D12GraphicsCommandList* commands = null; Check(device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT, allocator, null, __uuidof<ID3D12GraphicsCommandList>(), (void**)&commands), "Instanced commands"); _commands = commands; _native.Add((nint)commands); Check(commands->Close(), "Instanced initial close");
            _wake = new AutoResetEvent(false);
        }

        private void Word(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(new Span<byte>(_mapped + offset, 4), value);

        private void Reset()
        {
            Budget(); Assert.IsTrue(owner.IsIdle);
            Check(_allocator->Reset(), "Instanced retired allocator reset"); Check(_commands->Reset(_allocator, null), "Instanced retired command reset");
        }

        private void Submit(ref InstanceSample row)
        {
            Budget();
            row.Fence = owner.BeginQueueWork(); ID3D12CommandList* list = (ID3D12CommandList*)_commands;
            Submissions++; owner.Queue->ExecuteCommandLists(1, &list); row.Executed = true;
            row.SignalResult = owner.SignalQueueWork(row.Fence).Value; Check(row.SignalResult, "Instanced existing owner signal");
        }

        private void Retire()
        {
            Assert.IsNotNull(_wake); Assert.IsTrue(owner.WakeOnQueueRetirement(_wake));
            var start = Stopwatch.StartNew(); var remaining = TimeSpan.FromMinutes(10) - hostClock.Elapsed - TimeSpan.FromSeconds(30);
            var limit = remaining < TimeSpan.FromSeconds(30) ? remaining : TimeSpan.FromSeconds(30);
            while (!owner.IsIdle && !owner.IsRemoved && start.Elapsed < limit) _wake.WaitOne(10);
            if (!owner.IsIdle) throw new InvalidOperationException("Instanced execution did not retire; retain custody.");
        }

        internal void Prime(IndirectFixture fixture)
        {
            fixture.Validate();
            if (_sceneBytes is not null && _sceneBytes.AsSpan().SequenceEqual(fixture.Bytes)) return;
            var prime = new InstanceSample { Phase = 4, CpuStart = Stopwatch.GetTimestamp(), SceneCopies = 1, SignalResult = int.MinValue };
            try
            {
                Reset(); fixture.Bytes.CopyTo(new Span<byte>(_mapped + InstanceSceneOffset, IndirectSceneBytes));
                Change(_scene, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
                _commands->CopyBufferRegion(_scene, 0, _upload, InstanceSceneOffset, IndirectSceneBytes);
                Change(_scene, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
                Check(_commands->Close(), "Instanced prime close"); prime.Recorded = Stopwatch.GetTimestamp();
                Submit(ref prime); prime.Submitted = Stopwatch.GetTimestamp();
                Retire(); prime.Retired = Stopwatch.GetTimestamp(); _sceneBytes = (byte[])fixture.Bytes.Clone();
            }
            finally { evidence("E0 instanced prime=" + JsonSerializer.Serialize(prime, InstanceJsonOptions)); }
        }

        private uint Prepare(IndirectFixture fixture, out int writtenBytes)
        {
            if (_sceneBytes is null || !_sceneBytes.AsSpan().SequenceEqual(fixture.Bytes)) throw new InvalidOperationException("Unprimed instance scene revision.");
            var selected = SelectInstanceReferences(fixture, _scratch);
            writtenBytes = WriteChangedInstanceReferences(new Span<InstanceReference>(_mapped, 96), _scratch, _written, (int)selected, ref _writtenCount);
            Word(InstanceArgsOffset, 3); Word(InstanceArgsOffset + 4, selected); Word(InstanceArgsOffset + 8, 24); Word(InstanceArgsOffset + 12, 0); Word(InstanceArgsOffset + 16, 0);
            new Span<byte>(_mapped + InstanceStatusOffset, 16 + 96 * 4).Clear();
            return selected;
        }

        private void Stamp(uint index) => _commands->EndQuery(_queries, D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_TIMESTAMP, index);

        internal byte[] RecordAndRead(IndirectFixture fixture, ref InstanceSample row)
        {
            if (fusedComparison ? row.Kernel is not (1 or 2) : row.Kernel is not (0 or 1))
                throw new InvalidOperationException("Kernel is outside this experiment's reviewed pair.");
            row.SignalResult = int.MinValue;
            row.CpuStart = Stopwatch.GetTimestamp(); var allocated = GC.GetAllocatedBytesForCurrentThread();
            Budget(); Assert.IsTrue(owner.IsIdle);
            row.Selected = Prepare(fixture, out row.ChangedReferenceBytes); row.Prepared = Stopwatch.GetTimestamp();
            Reset(); Stamp(0);
            if (row.Arm is 1 or 3)
            {
                Change(_compact, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST); Change(_finalReferences, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
                Change(_arguments, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST); Change(_status, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
                _commands->CopyBufferRegion(_compact, 0, _upload, InstanceBlankOffset, InstanceReferenceBytes);
                _commands->CopyBufferRegion(_finalReferences, 0, _upload, InstanceBlankOffset, InstanceReferenceBytes);
                _commands->CopyBufferRegion(_arguments, 0, _upload, InstanceArgsOffset, InstanceArgumentBytes);
                _commands->CopyBufferRegion(_status, 0, _upload, InstanceStatusOffset, IndirectStatusBytes);
                Change(_compact, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS); Change(_finalReferences, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
                Change(_arguments, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS); Change(_status, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
            }
            Stamp(1);
            uint* constants = stackalloc uint[7] { fixture.CompactCapacity, fixture.Count, fixture.Revision, 0, BitConverter.SingleToUInt32Bits(fixture.CameraX), row.Selected, fixture.ForceSaturatedCount ? 1u : 0u };
            if (row.Arm is 1 or 3)
            {
                _commands->SetPipelineState(row.Kernel == 0 ? _computePipeline : row.Kernel == 1 ? _parallelPipeline : _fusedPipeline); _commands->SetComputeRootSignature(_computeRoot);
                _commands->SetComputeRootShaderResourceView(0, _scene->GetGPUVirtualAddress()); _commands->SetComputeRootShaderResourceView(1, _upload->GetGPUVirtualAddress());
                _commands->SetComputeRootUnorderedAccessView(2, _compact->GetGPUVirtualAddress()); _commands->SetComputeRootUnorderedAccessView(3, _finalReferences->GetGPUVirtualAddress());
                _commands->SetComputeRootUnorderedAccessView(4, _arguments->GetGPUVirtualAddress()); _commands->SetComputeRootUnorderedAccessView(5, _status->GetGPUVirtualAddress());
                _commands->SetComputeRoot32BitConstants(6, 7, constants, 0); _commands->Dispatch(row.Kernel == 0 ? 2u : 1u, 1, 1);
                if (row.Kernel != 2) { IndirectUavBarrier(_commands, _compact); IndirectUavBarrier(_commands, _status); }
            }
            Stamp(2);
            if (row.Arm is 1 or 3)
            {
                if (row.Kernel != 2)
                {
                    constants[3] = 1; _commands->SetComputeRoot32BitConstants(6, 7, constants, 0); _commands->Dispatch(row.Kernel == 0 ? 2u : 1u, 1, 1);
                }
                else IndirectUavBarrier(_commands, _compact);
                IndirectUavBarrier(_commands, _finalReferences); IndirectUavBarrier(_commands, _arguments); IndirectUavBarrier(_commands, _status);
                Change(_finalReferences, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
                Change(_arguments, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_INDIRECT_ARGUMENT);
            }
            Stamp(3);
            Change(_color, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET); Change(_depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);
            float* clear = stackalloc float[4] { 0, 0, 0, 1 }; _commands->ClearRenderTargetView(_rtv, clear, 0, null); _commands->ClearDepthStencilView(_dsv, D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_DEPTH, 1, 0, 0, null);
            var rtv = _rtv; var dsv = _dsv; _commands->OMSetRenderTargets(1, &rtv, false, &dsv);
            var viewport = new D3D12_VIEWPORT { Width = 64, Height = 64, MaxDepth = 1 }; RECT scissor = new() { right = 64, bottom = 64 };
            _commands->RSSetViewports(1, &viewport); _commands->RSSetScissorRects(1, &scissor);
            _commands->SetPipelineState(_graphicsPipeline); _commands->SetGraphicsRootSignature(_graphicsRoot);
            _commands->SetGraphicsRootShaderResourceView(0, _scene->GetGPUVirtualAddress()); _commands->SetGraphicsRootShaderResourceView(1, row.Arm == 3 ? _finalReferences->GetGPUVirtualAddress() : _upload->GetGPUVirtualAddress());
            _commands->SetGraphicsRoot32BitConstant(2, BitConverter.SingleToUInt32Bits(fixture.CameraX), 0);
            var vertices = new D3D12_VERTEX_BUFFER_VIEW { BufferLocation = _geometry->GetGPUVirtualAddress(), SizeInBytes = 48, StrideInBytes = 16 };
            var indices = new D3D12_INDEX_BUFFER_VIEW { BufferLocation = _geometry->GetGPUVirtualAddress(), SizeInBytes = IndirectGeometryBytes, Format = DXGI_FORMAT.DXGI_FORMAT_R16_UINT };
            _commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST); _commands->IASetVertexBuffers(0, 1, &vertices); _commands->IASetIndexBuffer(&indices);
            if (row.Arm is 0 or 1) _commands->DrawIndexedInstanced(3, row.Selected, 24, 0, 0);
            else _commands->ExecuteIndirect(_signature, 1, row.Arm == 2 ? _upload : _arguments, row.Arm == 2 ? InstanceArgsOffset : 0u, null, 0);
            Stamp(4);
            Change(_color, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE); Change(_depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE);
            IndirectCopyTexture(_commands, _color, _pixels, _colorFootprint); IndirectCopyTexture(_commands, _depth, _pixels, _depthFootprint);
            var gpu = row.Arm is 1 or 3;
            if (gpu) { Change(_finalReferences, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE); Change(_arguments, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE); Change(_status, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE); Change(_compact, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE); }
            _commands->CopyBufferRegion(_diagnostics, 0, gpu ? _finalReferences : _upload, 0, InstanceReferenceBytes);
            _commands->CopyBufferRegion(_diagnostics, InstanceReferenceBytes, gpu ? _compact : _upload, gpu ? 0u : InstanceBlankOffset, InstanceReferenceBytes);
            _commands->CopyBufferRegion(_diagnostics, 2 * InstanceReferenceBytes, gpu ? _arguments : _upload, gpu ? 0u : InstanceArgsOffset, InstanceArgumentBytes);
            _commands->CopyBufferRegion(_diagnostics, 2 * InstanceReferenceBytes + InstanceArgumentBytes, gpu ? _status : _upload, gpu ? 0u : InstanceStatusOffset, IndirectStatusBytes);
            _commands->CopyBufferRegion(_diagnostics, InstanceReadbackBytes - IndirectGeometryBytes, _geometry, 0, IndirectGeometryBytes);
            Stamp(5); _commands->ResolveQueryData(_queries, D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_TIMESTAMP, 0, InstanceQueries, _queryResults, 0);
            Check(_commands->Close(), "Instanced command close");
            row.Recorded = Stopwatch.GetTimestamp(); Submit(ref row); row.Submitted = Stopwatch.GetTimestamp();
            row.AllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
            Retire(); row.Retired = Stopwatch.GetTimestamp();
            CheckReadback(fixture, ref row); ReadQueries(ref row);
            var image = ReadIndirectPixels(_pixels, _pixelBytes, _colorFootprint, _depthFootprint);
            row.ReadbackComplete = Stopwatch.GetTimestamp(); return image;
        }

        private void ReadQueries(ref InstanceSample row)
        {
            Assert.IsTrue(owner.IsIdle); void* data = null; var range = new D3D12_RANGE { End = InstanceQueries * 8 };
            Check(_queryResults->Map(0, &range, &data), "Instanced retired query readback");
            try
            {
                var ticks = new ReadOnlySpan<ulong>(data, InstanceQueries);
                row.G0 = ticks[0]; row.G1 = ticks[1]; row.G2 = ticks[2]; row.G3 = ticks[3]; row.G4 = ticks[4]; row.G5 = ticks[5];
                row.GpuValid = Frequency != 0;
                for (var i = 1; i < ticks.Length; i++) row.GpuValid &= ticks[i] >= ticks[i - 1];
                Assert.IsTrue(row.GpuValid, "Unavailable/backward GPU timestamps are invalid, never zero samples.");
            }
            finally { var noWrite = new D3D12_RANGE(); _queryResults->Unmap(0, &noWrite); }
        }

        private void CheckReadback(IndirectFixture fixture, ref InstanceSample row)
        {
            void* data = null; var range = new D3D12_RANGE { End = InstanceReadbackBytes }; Check(_diagnostics->Map(0, &range, &data), "Instanced guarded readback");
            try
            {
                var bytes = new ReadOnlySpan<byte>(data, InstanceReadbackBytes);
                for (var offset = InstanceReferencePayload; offset < InstanceReferenceBytes; offset += 4) { Assert.AreEqual(Sentinel, IndirectWord(bytes, offset)); Assert.AreEqual(Sentinel, IndirectWord(bytes, InstanceReferenceBytes + offset)); }
                var args = 2 * InstanceReferenceBytes; var status = args + InstanceArgumentBytes;
                for (var offset = 20; offset < InstanceArgumentBytes; offset += 4) Assert.AreEqual(Sentinel, IndirectWord(bytes, args + offset));
                for (var i = 96; i < 128; i++) Assert.AreEqual(Sentinel, IndirectWord(bytes, status + 16 + i * 4));
                Assert.AreEqual(3u, IndirectWord(bytes, args)); Assert.AreEqual(row.Selected, IndirectWord(bytes, args + 4));
                Assert.AreEqual(24u, IndirectWord(bytes, args + 8)); Assert.AreEqual(0u, IndirectWord(bytes, args + 12)); Assert.AreEqual(0u, IndirectWord(bytes, args + 16));
                for (var i = 0; i < row.Selected; i++)
                {
                    for (var component = 0; component < 3; component++) Assert.AreEqual(0u, IndirectWord(bytes, i * 16 + component * 4));
                    Assert.AreEqual(_scratch[i].Payload, IndirectWord(bytes, i * 16 + 12));
                }
                if (row.Arm is 1 or 3)
                {
                    for (var i = 0; i < Math.Min(row.Selected, fixture.CompactCapacity); i++)
                    {
                        for (var component = 0; component < 3; component++) Assert.AreEqual(0u, IndirectWord(bytes, InstanceReferenceBytes + i * 16 + component * 4));
                        Assert.AreEqual(_scratch[i].Payload, IndirectWord(bytes, InstanceReferenceBytes + i * 16 + 12));
                    }
                    row.Fallback = row.Selected > fixture.CompactCapacity || fixture.ForceSaturatedCount;
                    Assert.AreEqual(row.Fallback ? 1u : 0u, IndirectWord(bytes, status));
                    Assert.AreEqual(fixture.ForceSaturatedCount ? uint.MaxValue : Math.Min(row.Selected, fixture.CompactCapacity), IndirectWord(bytes, status + 4));
                    Assert.AreEqual(row.Selected, IndirectWord(bytes, status + 8));
                    for (var i = 0; i < 96; i++) Assert.AreEqual(i < fixture.Count && fixture.Visible(i) ? 1u : 0u, IndirectWord(bytes, status + 16 + i * 4));
                }
                var geometry = bytes[(InstanceReadbackBytes - IndirectGeometryBytes)..];
                for (var vertex = 0; vertex < 3; vertex++)
                {
                    var p = triangle.Positions[vertex]; Assert.AreEqual(BitConverter.SingleToUInt32Bits(p.X), IndirectWord(geometry, vertex * 16)); Assert.AreEqual(BitConverter.SingleToUInt32Bits(p.Y), IndirectWord(geometry, vertex * 16 + 4)); Assert.AreEqual(BitConverter.SingleToUInt32Bits(p.Z), IndirectWord(geometry, vertex * 16 + 8));
                    Assert.AreEqual((ushort)vertex, BinaryPrimitives.ReadUInt16LittleEndian(geometry.Slice(48 + vertex * 2, 2)));
                }
            }
            finally { var noWrite = new D3D12_RANGE(); _diagnostics->Unmap(0, &noWrite); }
        }

        public void Dispose()
        {
            if (_disposed) return; _disposed = true;
            _native.Reverse(); var custody = new Custody(owner, _wake, _native.ToArray());
            if (!custody.CanSettle) { lock (AdmissionGate) { _quarantine = custody; } return; }
            IndirectDebugGroups? groups = null;
            try { groups = ReadIndirectDebugGroups(owner); }
            finally
            {
                try { custody.Settle(); }
                finally
                {
                    if (owner.FinalDebugSummary is { } summary) evidence($"E0 instanced final warnings={summary.Warnings} errors={summary.Errors} corruption={summary.Corruption} discarded={summary.Discarded} liveChildren={summary.LiveChildObjects}");
                    WriteIndirectDebugGroups(groups, owner.FinalDebugSummary, evidence);
                }
            }
            if (hostClock.Elapsed >= TimeSpan.FromMinutes(10)) throw new InvalidOperationException("E0 instanced host deadline exceeded.");
        }
    }

    private static ID3D12RootSignature* CreateInstancedRoot(ID3D12Device* device, bool compute)
    {
        D3D12_ROOT_PARAMETER* p = stackalloc D3D12_ROOT_PARAMETER[7];
        for (uint i = 0; i < 2; i++) p[i] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV, Descriptor = new() { ShaderRegister = i } };
        if (compute) for (uint i = 2; i < 6; i++) p[i] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_UAV, Descriptor = new() { ShaderRegister = i - 2 } };
        p[compute ? 6 : 2] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS, Constants = new() { Num32BitValues = compute ? 7u : 1u } };
        var desc = new D3D12_ROOT_SIGNATURE_DESC { NumParameters = compute ? 7u : 3u, pParameters = p, Flags = compute ? D3D12_ROOT_SIGNATURE_FLAGS.D3D12_ROOT_SIGNATURE_FLAG_NONE : D3D12_ROOT_SIGNATURE_FLAGS.D3D12_ROOT_SIGNATURE_FLAG_ALLOW_INPUT_ASSEMBLER_INPUT_LAYOUT };
        ID3DBlob* bytes = null; ID3D12RootSignature* root = null;
        try { Check(SerializeRootSignature(&desc, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1, &bytes, null), "Instanced root serialization"); Check(device->CreateRootSignature(0, bytes->GetBufferPointer(), bytes->GetBufferSize(), __uuidof<ID3D12RootSignature>(), (void**)&root), "Instanced root"); return root; }
        finally { Release(bytes); }
    }

    private static ID3D12PipelineState* CreateInstancedGraphics(ID3D12Device* device, ID3D12RootSignature* root, ID3DBlob* vs, ID3DBlob* ps)
    {
        fixed (byte* semantic = "POSITION\0"u8)
        {
            var element = new D3D12_INPUT_ELEMENT_DESC { SemanticName = (sbyte*)semantic, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32_FLOAT };
            var desc = new D3D12_GRAPHICS_PIPELINE_STATE_DESC { pRootSignature = root,
                VS = new() { pShaderBytecode = vs->GetBufferPointer(), BytecodeLength = vs->GetBufferSize() }, PS = new() { pShaderBytecode = ps->GetBufferPointer(), BytecodeLength = ps->GetBufferSize() },
                InputLayout = new() { NumElements = 1, pInputElementDescs = &element }, SampleMask = uint.MaxValue,
                RasterizerState = new() { FillMode = D3D12_FILL_MODE.D3D12_FILL_MODE_SOLID, CullMode = D3D12_CULL_MODE.D3D12_CULL_MODE_NONE, DepthClipEnable = true },
                DepthStencilState = new() { DepthEnable = true, DepthWriteMask = D3D12_DEPTH_WRITE_MASK.D3D12_DEPTH_WRITE_MASK_ALL, DepthFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_LESS },
                PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE.D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE, NumRenderTargets = 1, DSVFormat = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT, SampleDesc = new() { Count = 1 } };
            desc.RTVFormats[0] = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;
            desc.BlendState.RenderTarget[0] = new() { SrcBlend = D3D12_BLEND.D3D12_BLEND_ONE, DestBlend = D3D12_BLEND.D3D12_BLEND_ZERO, BlendOp = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD, SrcBlendAlpha = D3D12_BLEND.D3D12_BLEND_ONE, DestBlendAlpha = D3D12_BLEND.D3D12_BLEND_ZERO, BlendOpAlpha = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD, LogicOp = D3D12_LOGIC_OP.D3D12_LOGIC_OP_NOOP, RenderTargetWriteMask = 15 };
            ID3D12PipelineState* result = null; Check(device->CreateGraphicsPipelineState(&desc, __uuidof<ID3D12PipelineState>(), (void**)&result), "Instanced graphics pipeline"); return result;
        }
    }

    private const string InstanceGraphicsSource = """
        ByteAddressBuffer scene : register(t0);
        ByteAddressBuffer references : register(t1);
        cbuffer Camera : register(b0) { float cameraX; };
        struct Vertex { float4 position : SV_Position; nointerpolation float4 color : COLOR0; };
        Vertex vsMain(float3 position : POSITION, uint instance : SV_InstanceID) {
            Vertex v; v.position=float4(2,2,2,1); v.color=0;
            if(instance>=96) return v;
            uint slot=references.Load(instance*16+12);
            if(slot>=96 || scene.Load(slot*48+32)!=slot+1 || scene.Load(slot*48+36)!=1) return v;
            float3 offset=asfloat(references.Load3(instance*16));
            v.position=float4(position+asfloat(scene.Load3(slot*48))+offset-float3(cameraX,0,0),1);
            v.color=float4(1,(slot&1)!=0?1:0,(slot&2)!=0?1:0,1); return v;
        }
        float4 psMain(Vertex v) : SV_Target { return v.color; }
        """;

    private const string InstanceComputeSource = """
        ByteAddressBuffer scene : register(t0);
        ByteAddressBuffer fallback : register(t1);
        RWByteAddressBuffer compact : register(u0);
        RWByteAddressBuffer finalReferences : register(u1);
        RWByteAddressBuffer arguments : register(u2);
        RWByteAddressBuffer status : register(u3);
        cbuffer Limits : register(b0) { uint capacity; uint active; uint revision; uint mode; uint cameraBits; uint cpuCount; uint saturated; };
        bool visible(uint i) {
            float4 b=asfloat(scene.Load4(i*48+16)); b.x-=asfloat(cameraBits);
            uint4 identity=scene.Load4(i*48+32);
            if(!all(isfinite(b)) || b.w<0 || identity.x!=i+1 || identity.y!=1 || identity.z!=revision) return true;
            return (identity.w&1)==0 && all(abs(b.xy)<=1+b.w) && b.z>=-b.w && b.z<=1+b.w;
        }
        [numthreads(64,1,1)]
        void main(uint3 id : SV_DispatchThreadID) {
            if(id.x!=0) return;
            if(active>96 || capacity>96 || cpuCount>96) { status.Store(0,1); arguments.Store(4,0); return; }
            if(mode==0) {
                uint count=0; uint overflow=0;
                for(uint i=0;i<active;i++) {
                    bool keep=visible(i); status.Store(16+i*4,keep?1:0);
                    if(keep) { if(count<capacity) { compact.Store4(count*16,uint4(0,0,0,i)); count++; } else overflow=1; }
                }
                status.Store(0,overflow); status.Store(4,saturated!=0?0xffffffff:count);
            } else {
                uint count=status.Load(4); bool full=status.Load(0)!=0 || count>capacity;
                uint selected=full?cpuCount:count;
                for(uint i=0;i<96;i++) finalReferences.Store4(i*16,full?fallback.Load4(i*16):compact.Load4(i*16));
                arguments.Store4(0,uint4(3,selected,24,0)); arguments.Store(16,0);
                status.Store(0,full?1:0); status.Store(8,selected);
            }
        }
        """;

    // CS5.1 fused cull/prefix/selection/args: no UAV reads or cross-group synchronization.
    // All lanes take the uniform guard together and otherwise reach every scan barrier.
    private const string InstanceFusedComputeSource = """
        ByteAddressBuffer scene : register(t0);
        ByteAddressBuffer fallback : register(t1);
        RWByteAddressBuffer compact : register(u0);
        RWByteAddressBuffer finalReferences : register(u1);
        RWByteAddressBuffer arguments : register(u2);
        RWByteAddressBuffer status : register(u3);
        cbuffer Limits : register(b0) { uint capacity; uint active; uint revision; uint mode; uint cameraBits; uint cpuCount; uint saturated; };
        groupshared uint prefix[128];
        bool visible(uint i) {
            float4 b=asfloat(scene.Load4(i*48+16)); b.x-=asfloat(cameraBits);
            uint4 identity=scene.Load4(i*48+32);
            if(!all(isfinite(b)) || b.w<0 || identity.x!=i+1 || identity.y!=1 || identity.z!=revision) return true;
            return (identity.w&1)==0 && all(abs(b.xy)<=1+b.w) && b.z>=-b.w && b.z<=1+b.w;
        }
        [numthreads(128,1,1)]
        void main(uint lane : SV_GroupIndex) {
            if(active>96 || capacity>96 || cpuCount>96 || mode!=0) {
                if(lane==0) { status.Store(0,1); arguments.Store(4,0); }
                return;
            }
            bool keep=false;
            [branch] if(lane<active) keep=visible(lane);
            prefix[lane]=keep?1:0;
            GroupMemoryBarrierWithGroupSync();
            for(uint offset=1;offset<128;offset<<=1) {
                uint sourceIndex=lane>=offset?lane-offset:lane;
                uint add=lane>=offset?prefix[sourceIndex]:0;
                GroupMemoryBarrierWithGroupSync();
                prefix[lane]+=add;
                GroupMemoryBarrierWithGroupSync();
            }
            uint total=prefix[127];
            bool full=total>capacity || saturated!=0;
            if(lane<active) status.Store(16+lane*4,keep?1:0);
            if(keep) {
                uint rank=prefix[lane]-1;
                uint4 reference=uint4(0,0,0,lane);
                if(rank<capacity) compact.Store4(rank*16,reference);
                if(!full) finalReferences.Store4(rank*16,reference);
            }
            // The complete initialized CPU stream and its count are selected in this same dispatch.
            // Neither the rank path nor fallback path reads compact/status UAV data.
            if(full && lane<96) finalReferences.Store4(lane*16,fallback.Load4(lane*16));
            if(lane==0) {
                uint selected=full?cpuCount:total;
                status.Store(0,full?1:0);
                status.Store(4,saturated!=0?0xffffffff:min(total,capacity));
                status.Store(8,selected);
                arguments.Store4(0,uint4(3,selected,24,0)); arguments.Store(16,0);
            }
        }
        """;

    // CS5.1 stable compaction: one group, all 128 lanes reach every scan barrier.
    // No wave intrinsics, asynchronous queue, allocator or ABI changes.
    private const string InstanceParallelComputeSource = """
        ByteAddressBuffer scene : register(t0);
        ByteAddressBuffer fallback : register(t1);
        RWByteAddressBuffer compact : register(u0);
        RWByteAddressBuffer finalReferences : register(u1);
        RWByteAddressBuffer arguments : register(u2);
        RWByteAddressBuffer status : register(u3);
        cbuffer Limits : register(b0) { uint capacity; uint active; uint revision; uint mode; uint cameraBits; uint cpuCount; uint saturated; };
        groupshared uint prefix[128];
        bool visible(uint i) {
            float4 b=asfloat(scene.Load4(i*48+16)); b.x-=asfloat(cameraBits);
            uint4 identity=scene.Load4(i*48+32);
            if(!all(isfinite(b)) || b.w<0 || identity.x!=i+1 || identity.y!=1 || identity.z!=revision) return true;
            return (identity.w&1)==0 && all(abs(b.xy)<=1+b.w) && b.z>=-b.w && b.z<=1+b.w;
        }
        [numthreads(128,1,1)]
        void main(uint lane : SV_GroupIndex) {
            // These conditions depend only on uniform root constants, before any barrier.
            if(active>96 || capacity>96 || cpuCount>96) {
                if(lane==0) { status.Store(0,1); arguments.Store(4,0); }
                return;
            }
            if(mode==0) {
                bool keep=false;
                [branch] if(lane<active) keep=visible(lane);
                prefix[lane]=keep?1:0;
                GroupMemoryBarrierWithGroupSync();
                for(uint offset=1;offset<128;offset<<=1) {
                    uint sourceIndex=lane>=offset?lane-offset:lane;
                    uint add=lane>=offset?prefix[sourceIndex]:0; // Every possible load index stays in0..127.
                    GroupMemoryBarrierWithGroupSync(); // All reads finish before any lane writes.
                    prefix[lane]+=add;
                    GroupMemoryBarrierWithGroupSync(); // All writes finish before next-step reads.
                }
                if(lane<active) status.Store(16+lane*4,keep?1:0);
                if(keep) {
                    uint rank=prefix[lane]-1;
                    if(rank<capacity) compact.Store4(rank*16,uint4(0,0,0,lane));
                }
                if(lane==0) {
                    uint total=prefix[127];
                    status.Store(0,total>capacity?1:0);
                    status.Store(4,saturated!=0?0xffffffff:min(total,capacity));
                }
            } else {
                uint count=status.Load(4); bool full=status.Load(0)!=0 || count>capacity;
                if(lane<96) finalReferences.Store4(lane*16,full?fallback.Load4(lane*16):compact.Load4(lane*16));
                if(lane==0) {
                    uint selected=full?cpuCount:count;
                    arguments.Store4(0,uint4(3,selected,24,0)); arguments.Store(16,0);
                    status.Store(0,full?1:0); status.Store(8,selected);
                }
            }
        }
        """;
}
