using System.Diagnostics;
using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

// Opt-in WP16 compact frame selection (#114): exact parity with the default selection plus
// per-instance reference build, and an unqualified alternating A/B timing screen.
[TestClass]
public sealed class PropCompactSelectionTests
{
    private const int Instances = 52001;
    private static readonly PropModel[] Models = [new(7, 20, .1f, 100, 4, 8), new(1, 3, .1f, 100, 4, 8), new(7, 2, .1f, 100, 4, 8)];
    private static readonly PropCellKey[] Keys = [new(9, -1, 5), new(-3, 10, 2), new(9, -2, 8), new(9, -1, -6)];
    private static readonly PropFrustumPlane[] Planes = [new(Vector3.UnitX, 64), new(-Vector3.UnitX, 64),
        new(Vector3.UnitY, 64), new(-Vector3.UnitY, 64), new(Vector3.UnitZ, 64), new(-Vector3.UnitZ, 64)];
    private static readonly PropPoint RenderOrigin = new(100.5, -3, 7);

    [TestMethod]
    public void CompactReferencesMatchDefaultSelectionAcrossHysteresisReplacementAndRequiredCells()
    {
        var legacy = new Fixture();
        var compact = new Fixture();
        var random = new Random(7);
        var pending = new PropCellRequest[2];
        var replacements = 0;
        for (var step = 0; step < 400; step++)
        {
            var eye = step % 50 == 0 ? new PropPoint(-64, 0, 0) : step % 37 == 0 ? new PropPoint(1000, 0, 0) :
                new PropPoint(random.NextDouble() * 20 - 5, random.NextDouble() * 10 - 5, random.NextDouble() * 6 - 3);
            legacy.Owner.BeginFrame();
            compact.Owner.BeginFrame();
            var payloads = legacy.Payloads;
            var replacing = step % 23 == 5;
            if (replacing)
            {
                var count = 900 + step;
                payloads = (int[]?[])legacy.Payloads.Clone();
                payloads[1] = Enumerable.Range(200000, count).ToArray();
                pending[0] = legacy.PrepareReplacement(count);
                pending[1] = compact.PrepareReplacement(count);
            }
            var required = (step & 1) == 0 ? Keys[2] : (PropCellKey?)null;
            var expected = legacy.SelectDefault(eye, payloads, required, out var expectedRequired);
            var actual = compact.SelectCompact(eye, payloads, required, out var actualRequired);
            Assert.AreEqual(expected, actual, $"Count differs at step {step}.");
            CollectionAssert.AreEqual(legacy.References[..expected], compact.References[..actual], $"References differ at step {step}.");
            CollectionAssert.AreEqual(legacy.Owner.SelectedGroupCounts.ToArray(), compact.Owner.SelectedGroupCounts.ToArray());
            Assert.AreEqual(expectedRequired, actualRequired);
            for (var group = 0; group < 6; group++)
                if (legacy.Owner.SelectedGroupCounts[group] != 0)
                    Assert.AreEqual(legacy.FirstOfGroup(group), compact.Owner.SelectedGroupKey(group));
            if (replacing && (step & 1) == 0)
            {
                legacy.Owner.AbortFrame(); compact.Owner.AbortFrame();
                Assert.IsTrue(legacy.Owner.TryCancel(pending[0]) && compact.Owner.TryCancel(pending[1]));
            }
            else
            {
                legacy.Owner.CommitFrame(); compact.Owner.CommitFrame();
                if (replacing) { legacy.Payloads = compact.Payloads = payloads; replacements++; }
            }
        }
        Assert.IsGreaterThan(0, replacements);
        Assert.AreEqual(legacy.Owner.ResidentColorRevision, compact.Owner.ResidentColorRevision);
        Assert.AreEqual(legacy.Owner.MeasureOwnedArrayBytes(), compact.Owner.MeasureOwnedArrayBytes());
    }

    [TestMethod]
    public void CompactSelectionAllocatesNothingAndRejectsShortScratchAndMissingPayloads()
    {
        var fixture = new Fixture();
        for (var i = 0; i < 64; i++) Step();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 128; i++) Step();
        Assert.AreEqual(allocated, GC.GetAllocatedBytesForCurrentThread());

        fixture.Owner.BeginFrame();
        Assert.ThrowsExactly<ArgumentException>(() => fixture.Owner.SelectFrameReferences(default, Planes, RenderOrigin,
            fixture.Payloads, null, new PropFrameReference[Instances - 1], out _));
        var missing = (int[]?[])fixture.Payloads.Clone();
        missing[3] = null;
        Assert.ThrowsExactly<InvalidOperationException>(() => fixture.Owner.SelectFrameReferences(default, Planes, RenderOrigin,
            missing, null, fixture.References, out _));
        fixture.Owner.AbortFrame();
        // A cell without payload is admissible while none of its instances is selected.
        fixture.Owner.BeginFrame();
        Assert.AreEqual(0, fixture.Owner.SelectFrameReferences(new(1000, 0, 0), Planes, RenderOrigin, missing, null, fixture.References, out _));
        fixture.Owner.AbortFrame();

        void Step()
        {
            fixture.Owner.BeginFrame();
            Assert.AreEqual(Instances, fixture.SelectCompact(default, fixture.Payloads, Keys[0], out var required));
            Assert.IsTrue(required);
            fixture.Owner.AbortFrame();
        }
    }

    [TestMethod]
    [TestCategory("SelectorStageDiagnostic")]
    public void OptInCompactSelectionAlternatingScreenEmitsPairedSamples()
    {
        var enabled = Environment.GetEnvironmentVariable("GROUNDWORK_WP16_COMPACT_SCREEN");
        if (string.IsNullOrEmpty(enabled)) Assert.Inconclusive("Explicit CPU screening window and opt-in are required.");
        Assert.AreEqual("1", enabled, "The diagnostic opt-in must be exactly 1.");
        var legacy = new Fixture();
        var compact = new Fixture();
        for (var pair = 0; pair < 5; pair++)
            foreach (var useCompact in pair % 2 == 0 ? new[] { false, true } : [true, false])
            {
                var fixture = useCompact ? compact : legacy;
                for (var i = 0; i < 64; i++) Step(fixture, useCompact);
                var durations = new long[2000];
                var allocated = GC.GetAllocatedBytesForCurrentThread();
                for (var i = 0; i < durations.Length; i++)
                {
                    var start = Stopwatch.GetTimestamp();
                    Step(fixture, useCompact);
                    durations[i] = Stopwatch.GetTimestamp() - start;
                }
                Assert.AreEqual(allocated, GC.GetAllocatedBytesForCurrentThread());
                Array.Sort(durations);
                static double Us(long ticks) => ticks * 1_000_000d / Stopwatch.Frequency;
                Console.WriteLine($"PROP COMPACT SCREEN: pair={pair}; arm={(useCompact ? "compact" : "default")}; samples=2000; " +
                    $"p50Us={Us(durations[999]):F1}; p95Us={Us(durations[1899]):F1}; p99Us={Us(durations[1979]):F1}; allocated=0; " +
                    "selection and reference build, not native recording or installed qualification.");
            }

        static void Step(Fixture fixture, bool compact)
        {
            fixture.Owner.BeginFrame();
            var count = compact ? fixture.SelectCompact(default, fixture.Payloads, null, out _) :
                fixture.SelectDefault(default, fixture.Payloads, null, out _);
            Assert.AreEqual(Instances, count);
            fixture.Owner.AbortFrame();
        }
    }

    [TestMethod]
    public void WarpCompactNativeSelectionRendersIdenticalPixelsDrawsAndReferenceBytes() => VerifyNative(true);

    [TestMethod]
    public void HardwareCompactNativeSelectionRendersIdenticalPixelsDrawsAndReferenceBytes() => VerifyNative(false);

    private static void VerifyNative(bool warp)
    {
        var near = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0)], [0, 1, 2], [0xff0000ff, 0xff00ff00, 0xffff0000]);
        var far = RenderMesh.Create([new(-.6f, -.6f, 0), new(.6f, -.6f, 0), new(0, .6f, 0)], [0, 1, 2]);
        var results = new List<(byte[] Pixels, D3D12PropStatistics[] Statistics)>();
        foreach (var compact in new[] { false, true })
        {
            var props = new D3D12PropCells(new(2, 2, 16, 16, 4), 8, 42, 1,
                [new(new(1, 1, 2, 40, 6, 8), near, far), new(new(2, 1, 2, 40, 6, 8), far, near)], packedSelection: false);
            props.Publish(new(Guid.Parse("22222222-2222-2222-2222-222222222222"), 1, 1, 1), [default, new(1, 0, 0)]);
            Stage(props, default, new(0, 0, -5), 0);
            Stage(props, new(1, 0, 0), new(0, 0, -12), 1);
            using var gpu = new GpuDevice(warp, enableDebugLayer: true, region: new([new(RenderMesh.Create([], []), Vector3.Zero)]));
            gpu.CompactPropSelection = compact;
            gpu.PropStream = props;
            var pixels = new List<byte>();
            var statistics = new List<D3D12PropStatistics>();
            foreach (var (sequence, originX) in new[] { (1UL, 0L), (2UL, 0L), (3UL, 8L), (4UL, 8L) })
            {
                var view = new VolumeViewIdentity(1, sequence, PlanetLocalFrame.Create(new(originX, 0, 0)));
                gpu.PropTerrain = new(1, 1, view, default, 1, "props");
                var camera = new VolumeCamera(view, default, -Vector3.UnitZ, Vector3.UnitY, MathF.PI / 3, .1f, 100, Vector4.One, Vector4.Zero);
                Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, sequence, out var frame));
                var image = GpuDevice.RenderOffscreen(gpu, 64, 64, frame);
                for (var y = 0; y < 64; y++)
                    for (var x = 0; x < 64; x++)
                    {
                        pixels.AddRange(image.ColorAt(x, y));
                        pixels.AddRange(BitConverter.GetBytes(image.DepthAt(x, y)));
                    }
                statistics.Add(props.ReadStatistics());
            }
            Assert.IsGreaterThan(0, statistics[0].Draws);
            results.Add((pixels.ToArray(), statistics.ToArray()));
        }
        CollectionAssert.AreEqual(results[0].Pixels, results[1].Pixels);
        CollectionAssert.AreEqual(results[0].Statistics, results[1].Statistics);

        static void Stage(D3D12PropCells props, PropCellKey key, PropPoint origin, int offset)
        {
            Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(key, 8, out var request));
            Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, origin, Enumerable.Range(0, 8).Select(i =>
                new PropPlacement((uint)i, (i + offset) % 2, new(i % 4 * 1.5f - 2.25f, i / 4 * 1.5f - .75f, i % 3),
                    Quaternion.Identity, .4f, uint.MaxValue)).ToArray()));
        }
    }

    private sealed class Fixture
    {
        internal readonly PropCellAdmission Owner = new(new(4, 4, Instances, Instances, 6), 42, 1, Models);
        internal readonly PropFrameReference[] References = new PropFrameReference[Instances];
        internal int[]?[] Payloads = new int[]?[Keys.Length];
        private readonly VisibleProp[] _visible = new VisibleProp[Instances];

        internal Fixture()
        {
            Owner.Publish(new(Guid.Parse("11111111-1111-1111-1111-111111111111"), 1, 1, 1), Keys);
            var next = 0;
            for (var slot = 0; slot < Keys.Length; slot++)
            {
                var count = Instances / 4 + (slot == 0 ? 1 : 0);
                Assert.AreEqual(PropCellResult.Accepted, Owner.TryRequest(Keys[slot], count, out var request));
                Assert.AreEqual(PropCellResult.Accepted, Owner.TryStage(request, new(slot * 3.25, -slot, .5), Placements(slot, count, 0)));
                Assert.AreEqual(PropCellResult.Accepted, Owner.TryInstall(request));
                Payloads[slot] = Enumerable.Range(next, count).Reverse().ToArray();
                next += count;
            }
        }

        internal PropCellRequest PrepareReplacement(int count)
        {
            Assert.AreEqual(PropCellResult.Accepted, Owner.TryRequest(Keys[1], count, out var request));
            Assert.AreEqual(PropCellResult.Accepted, Owner.TryStage(request, new(1.5, 2, -1), Placements(1, count, .25f)));
            Assert.AreEqual(PropCellResult.Accepted, Owner.ReadStagedLength(request, out var slot, out _));
            Owner.PrepareFrameInstall(request, slot);
            return request;
        }

        // The default renderer path: selection, then a per-instance read-back into references.
        internal int SelectDefault(PropPoint eye, int[]?[] payloads, PropCellKey? required, out bool requiredIncluded)
        {
            var count = Owner.SelectFrame(eye, Planes, _visible);
            requiredIncluded = required is null;
            for (var i = 0; i < count; i++)
            {
                var visible = _visible[i];
                requiredIncluded |= visible.Id.Cell == required;
                Assert.IsTrue(Owner.TryReadFrame(visible, out _, out var point));
                var delta = point.RelativeTo(RenderOrigin);
                References[i] = new(new((float)delta.X, (float)delta.Y, (float)delta.Z),
                    (uint)payloads[(int)visible.CellSlot]![visible.InstanceIndex]);
            }
            return count;
        }

        internal int SelectCompact(PropPoint eye, int[]?[] payloads, PropCellKey? required, out bool requiredIncluded) =>
            Owner.SelectFrameReferences(eye, Planes, RenderOrigin, payloads, required, References, out requiredIncluded);

        internal (uint, uint, byte) FirstOfGroup(int group)
        {
            var start = 0;
            for (var i = 0; i < group; i++) start += Owner.SelectedGroupCounts[i];
            var first = _visible[start];
            return (first.Model, first.Material, first.Lod);
        }

        private static PropPlacement[] Placements(int slot, int count, float shift) =>
            Enumerable.Range(0, count).Select(i => new PropPlacement((uint)(i * 3), (i + slot) % Models.Length,
                new Vector3(i % 8 + shift, i % 6, i % 4), Quaternion.Identity, 1, uint.MaxValue)).ToArray();
    }
}
