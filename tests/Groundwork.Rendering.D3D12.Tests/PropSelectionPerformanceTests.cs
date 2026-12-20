using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Text.Json;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropSelectionPerformanceTests
{
    [TestMethod]
    public void CpuAdmissionChargesStableSelectionScratchBeforeAllocatingIt()
    {
        var vertices = new Vector3[26000];
        vertices[1] = Vector3.UnitX;
        vertices[2] = Vector3.UnitY;
        var mesh = RenderMesh.Create(vertices, [0, 1, 2]);
        var assets = Enumerable.Range(0, 48).Select(i =>
            new D3D12PropAsset(new((uint)(i + 1), 1, 2, 100, 10, 15), mesh, mesh)).ToArray();
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() =>
            new D3D12PropCells(new(1, 1, 65536, 65536, 96), 65536, 42, 1, assets));
    }

    [TestMethod]
    public void LargeMeasuredSelectionPreservesIndependentTotalOrderAndWarmAllocationBound()
    {
        const int instances = 52001;
        var (owner, planes, output, golden) = CreateLargeSelectionFixture(instances);
        Assert.AreEqual(instances, owner.Select(default, planes, output));
        CollectionAssert.AreEqual(golden, output);
        for (var i = 0; i < 64; i++) Step();
        var durations = new long[2000];
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < durations.Length; i++)
        {
            var start = Stopwatch.GetTimestamp();
            Step();
            durations[i] = Stopwatch.GetTimestamp() - start;
        }
        Assert.AreEqual(allocated, GC.GetAllocatedBytesForCurrentThread());
        CollectionAssert.AreEqual(golden, output);
        Array.Sort(durations);
        Console.WriteLine($"PROP SELECTION: instances={instances}; samples={durations.Length}; p50Us={durations[999] * 1_000_000d / Stopwatch.Frequency:F3}; p99Us={durations[1979] * 1_000_000d / Stopwatch.Frequency:F3}; allocated=0; selection-only, not native recording.");

        void Step()
        {
            owner.BeginFrame();
            owner.SelectFrameMeasured(default, planes, output, out _, out _);
            owner.AbortFrame();
        }
    }

    [TestMethod]
    [TestCategory("SelectorStageDiagnostic")]
    public void OptInSelectorStageAttributionEmitsAlignedSamples()
    {
        var enabled = Environment.GetEnvironmentVariable("GROUNDWORK_SELECTOR_STAGE_ATTRIBUTION");
        if (string.IsNullOrEmpty(enabled)) Assert.Inconclusive("Explicit reviewed CPU attribution window and opt-in are required.");
        Assert.AreEqual("1", enabled, "The diagnostic opt-in must be exactly 1.");
        var activityStart = Stopwatch.GetTimestamp();
        const int instances = 52001;
        var (owner, planes, output, golden) = CreateLargeSelectionFixture(instances);
        Assert.AreEqual(instances, owner.Select(default, planes, output));
        CollectionAssert.AreEqual(golden, output);
        for (var i = 0; i < 64; i++) Step(out _, out _);
        var totalTicks = new long[2000]; var visibilityUs = new double[2000]; var lodUs = new double[2000];
        var countsMatch = true;
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < totalTicks.Length; i++)
        {
            var start = Stopwatch.GetTimestamp();
            var count = Step(out var visibility, out var lod);
            var end = Stopwatch.GetTimestamp();
            totalTicks[i] = end - start;
            visibilityUs[i] = visibility; lodUs[i] = lod;
            countsMatch &= count == instances;
            if (end - activityStart > 60L * Stopwatch.Frequency)
                Assert.Fail("The diagnostic exceeded its 60-second activity budget; no sample output accepted.");
        }
        var allocatedBytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.AreEqual(0L, allocatedBytes);
        Assert.IsTrue(countsMatch, "Every sample must return the complete fixture count.");
        CollectionAssert.AreEqual(golden, output);
        for (var i = 0; i < totalTicks.Length; i++)
            Assert.IsTrue(totalTicks[i] >= 0 && double.IsFinite(visibilityUs[i]) && visibilityUs[i] >= 0 && double.IsFinite(lodUs[i]) && lodUs[i] >= 0,
                "Stage samples must be finite nonnegative elapsed durations.");
        // Serialization and all output are outside the measured/allocation bracket.
        Console.WriteLine(JsonSerializer.Serialize(new { Schema = "prop-selector-stage-v1", Kind = "header",
            Instances = instances, Samples = totalTicks.Length, Warmup = 64, Stopwatch.Frequency, AllocatedBytes = allocatedBytes,
            Source = typeof(PropSelectionPerformanceTests).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion,
            TotalUnit = "Stopwatch ticks", StageUnit = "microseconds", Clock = "QPC elapsed wall time, not sampled thread CPU",
            Scope = "Opt-in managed attribution only; total includes BeginFrame/SelectFrameMeasured/AbortFrame; visibility includes SortGroups; preparation/classification are uncovered; no summed quantiles or installed 500us gate claim" }));
        for (var i = 0; i < totalTicks.Length; i++)
            Console.WriteLine(JsonSerializer.Serialize(new { Schema = "prop-selector-stage-v1", Kind = "sample", Index = i,
                TotalTicks = totalTicks[i], VisibilityMicroseconds = visibilityUs[i], LodMicroseconds = lodUs[i] }));

        int Step(out double visibility, out double lod)
        {
            owner.BeginFrame();
            var count = owner.SelectFrameMeasured(default, planes, output, out visibility, out lod);
            owner.AbortFrame();
            return count;
        }
    }

    private static (PropCellAdmission Owner, PropFrustumPlane[] Planes, VisibleProp[] Output, VisibleProp[] Golden)
        CreateLargeSelectionFixture(int instances)
    {
        PropModel[] models = [new(7, 20, .1f, 100, 4, 8), new(1, 3, .1f, 100, 4, 8), new(7, 2, .1f, 100, 4, 8)];
        PropCellKey[] keys = [new(9, -1, 5), new(-3, 10, 2), new(9, -2, 8), new(9, -1, -6)];
        var owner = new PropCellAdmission(new(4, 4, instances, instances, 6), 42, 1, models);
        owner.Publish(new(Guid.NewGuid(), 1, 1, 1), keys);
        var expected = new List<VisibleProp>();
        for (var slot = 0; slot < keys.Length; slot++)
        {
            var count = instances / 4 + (slot == 0 ? 1 : 0);
            var placements = new PropPlacement[count];
            for (var i = 0; i < count; i++)
            {
                var model = (i + slot) % models.Length;
                var position = new Vector3(i % 8, i % 6, i % 4);
                placements[i] = new((uint)(i * 3), model, position, Quaternion.Identity, 1, uint.MaxValue);
                expected.Add(new(new(42, 1, keys[slot], (uint)(i * 3)), models[model].Model,
                    models[model].Material, position.LengthSquared() <= 16 ? (byte)0 : (byte)1, (uint)slot, i));
            }
            Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(keys[slot], count, out var request));
            Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, default, placements));
            Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(request));
        }
        var golden = expected.OrderBy(p => p.Model).ThenBy(p => p.Material).ThenBy(p => p.Lod)
            .ThenBy(p => p.Id.Cell.X).ThenBy(p => p.Id.Cell.Y).ThenBy(p => p.Id.Cell.Z).ThenBy(p => p.Id.Ordinal).ToArray();
        PropFrustumPlane[] planes = [new(Vector3.UnitX, 64), new(-Vector3.UnitX, 64),
            new(Vector3.UnitY, 64), new(-Vector3.UnitY, 64), new(Vector3.UnitZ, 64), new(-Vector3.UnitZ, 64)];
        var output = new VisibleProp[instances];
        return (owner, planes, output, golden);
    }

    [TestMethod]
    public void DirectSelectionScratchPreservesGoldenCountsShrinkingTailsAndFrameParity()
    {
        const int instances = 52001;
        var (owner, planes, output, golden) = CreateLargeSelectionFixture(instances);
        var measured = new VisibleProp[instances];
        var sentinel = new VisibleProp(default, uint.MaxValue, uint.MaxValue, 255, uint.MaxValue, -1);
        // At eye X=-64 only the i%8==0 column lies inside the right frustum plane;
        // every accepted instance is beyond NearExit. Derive order independently.
        var partial = golden.Where(p => p.InstanceIndex % 8 == 0).Select(p => p with { Lod = 1 })
            .OrderBy(p => p.Model).ThenBy(p => p.Material).ThenBy(p => p.Lod)
            .ThenBy(p => p.Id.Cell.X).ThenBy(p => p.Id.Cell.Y).ThenBy(p => p.Id.Cell.Z).ThenBy(p => p.Id.Ordinal).ToArray();
        Assert.IsTrue(partial.Length > 0 && partial.Length < instances);
        Check(default, golden);
        Check(new(-64, 0, 0), partial);
        Check(new(1000, 0, 0), []);
        Check(default, golden); // Refill after an empty selection must not read stale scratch.
        owner.BeginFrame(); owner.SelectFrameMeasured(default, planes, measured, out _, out _); owner.AbortFrame();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        owner.BeginFrame();
        var count = owner.SelectFrameMeasured(default, planes, measured, out _, out _);
        owner.AbortFrame();
        var delta = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.AreEqual(0L, delta); Assert.AreEqual(instances, count);
        CollectionAssert.AreEqual(golden, measured);

        void Check(PropPoint eye, VisibleProp[] expected)
        {
            Array.Fill(output, sentinel); Array.Fill(measured, sentinel);
            var count = owner.Select(eye, planes, output);
            var groups = owner.SelectedGroupCounts.ToArray();
            owner.BeginFrame();
            var frameCount = owner.SelectFrameMeasured(eye, planes, measured, out _, out _);
            owner.AbortFrame();
            Assert.AreEqual(expected.Length, count); Assert.AreEqual(count, frameCount);
            CollectionAssert.AreEqual(expected, output[..count]);
            CollectionAssert.AreEqual(output, measured);
            var expectedGroups = new int[6];
            foreach (var visible in expected)
            {
                var group = visible.Model == 1 ? 0 : visible.Material == 2 ? 2 : 4;
                expectedGroups[group + visible.Lod]++;
            }
            CollectionAssert.AreEqual(expectedGroups, groups);
            CollectionAssert.AreEqual(groups, owner.SelectedGroupCounts.ToArray());
            for (var i = count; i < instances; i++) Assert.AreEqual(sentinel, output[i], "Selection must preserve the unused caller tail.");
        }
    }

    [TestMethod]
    public void CellOrderRemainsStableWhenPhysicalSlotsAreRemovedAndReused()
    {
        var owner = new PropCellAdmission(new(4, 4, 4, 3, 2), 1, 1, [new(1, 1, 1, 100, 10, 12)]);
        PropCellKey[] keys = [new(7, 0, 0), new(-5, 0, 0), new(2, 0, 0)];
        var replacement = new PropCellKey(-8, 0, 0);
        owner.Publish(new(Guid.NewGuid(), 1, 1, 1), [.. keys, replacement]);
        foreach (var key in keys) Install(key);
        PropFrustumPlane[] planes = [new(Vector3.UnitX, 64), new(-Vector3.UnitX, 64),
            new(Vector3.UnitY, 64), new(-Vector3.UnitY, 64), new(Vector3.UnitZ, 64), new(-Vector3.UnitZ, 64)];
        var output = new VisibleProp[3];
        Assert.AreEqual(3, owner.Select(default, planes, output));
        CollectionAssert.AreEqual(new[] { keys[1], keys[2], keys[0] }, output.Select(p => p.Id.Cell).ToArray());
        Assert.IsTrue(owner.TryEvict(keys[0]));
        Install(replacement);
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var count = owner.Select(default, planes, output);
        var changedOrderAllocation = GC.GetAllocatedBytesForCurrentThread() - allocated;
        Assert.AreEqual(0L, changedOrderAllocation);
        Assert.AreEqual(3, count);
        CollectionAssert.AreEqual(new[] { replacement, keys[1], keys[2] }, output.Select(p => p.Id.Cell).ToArray());
        void Install(PropCellKey key)
        {
            Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(key, 1, out var request));
            Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, default,
                [new(3, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
            Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(request));
        }
    }

    [TestMethod]
    public void DifferentlySizedReplacementsKeepPhysicalNearOffsetsAcrossCommitAndAbort()
    {
        var owner = new PropCellAdmission(new(2, 2, 6, 6, 2), 42, 1, [new(1, 1, .1f, 100, 10, 15)]);
        var first = new PropCellKey(5, 0, 0);
        var second = new PropCellKey(-5, 0, 0);
        owner.Publish(new(Guid.NewGuid(), 1, 1, 1), [first, second]);
        var a = Stage(first, 1, 20);
        var b = Stage(second, 1, 0);
        Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(a));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(b));
        PropFrustumPlane[] planes = [new(Vector3.UnitX, 64), new(-Vector3.UnitX, 64),
            new(Vector3.UnitY, 64), new(-Vector3.UnitY, 64), new(Vector3.UnitZ, 64), new(-Vector3.UnitZ, 64)];
        var output = new VisibleProp[6];
        owner.Select(default, planes, output);
        a = Stage(first, 2, 20);
        owner.BeginFrame();
        Assert.AreEqual(PropCellResult.Accepted, owner.ReadStagedLength(a, out var slot, out _));
        owner.PrepareFrameInstall(a, slot);
        Assert.AreEqual(3, owner.SelectFrameMeasured(default, planes, output, out _, out _));
        owner.CommitFrame();
        owner.BeginFrame();
        Assert.AreEqual(3, owner.SelectFrameMeasured(new(0, 12, 0), planes, output, out _, out _));
        Assert.AreEqual(second, output[0].Id.Cell);
        Assert.AreEqual((byte)0, output[0].Lod);
        owner.CommitFrame();
        a = Stage(first, 3, 20);
        owner.BeginFrame();
        Assert.AreEqual(PropCellResult.Accepted, owner.ReadStagedLength(a, out slot, out _));
        owner.PrepareFrameInstall(a, slot);
        owner.SelectFrameMeasured(new(0, 60, 0), planes, output, out _, out _);
        owner.AbortFrame();
        Assert.AreEqual(3, owner.Select(new(0, 12, 0), planes, output));
        Assert.AreEqual(second, output[0].Id.Cell);
        Assert.AreEqual((byte)0, output[0].Lod);

        PropCellRequest Stage(PropCellKey key, int count, float x)
        {
            Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(key, count, out var request));
            Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, default,
                Enumerable.Range(0, count).Select(i => new PropPlacement((uint)i, 0, new(x, 0, 0), Quaternion.Identity, 1, uint.MaxValue)).ToArray()));
            return request;
        }
    }
}
