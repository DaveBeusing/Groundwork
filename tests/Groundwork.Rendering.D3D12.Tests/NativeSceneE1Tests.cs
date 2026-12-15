using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12.Tests;

// Isolated E1 fixture. Existing E0 custody, queue and fence authority are reused unchanged.
public sealed unsafe partial class NativeSceneE0Tests
{
    private const int E1Maximum = 24576, E1Size = 256, E1Queries = 9;
    private const ulong E1NativeLimit = 64UL * 1024 * 1024, E1CpuLimit = 32UL * 1024 * 1024;

    private sealed class E1Fixture
    {
        internal readonly int Count, Batches, PerBatch, GroupsPerBatch, Groups, Nodes;
        internal readonly int Bounds, Geometry, Transforms, Hierarchy, Materials, Bytes;
        internal readonly int VertexCount, IndexCount, PackedBytes;
        internal readonly byte[] Initial, Revised;
        internal readonly (int First, int Count)[] Changed;
        internal readonly uint[] Counts;
        internal readonly ulong[] Oracle, Scratch;
        internal readonly bool[] Coarse;
        internal uint Revision = 1;
        internal readonly uint InitialXBits;
        internal float Camera;
        internal uint CapacityPerBatch, FaultBatch = uint.MaxValue, Saturated;
        internal byte[] Current => Revision == 1 ? Initial : Revised;

        internal E1Fixture(int count, int batches, RenderMesh? sharedMesh = null)
        {
            E1Admit(count, batches);
            var mesh = sharedMesh ?? E1Mesh(patch: true); VertexCount = mesh.Positions.Length; IndexCount = mesh.Indices.Length;
            PackedBytes = checked(VertexCount * 16 + (IndexCount * 2 + 3 & ~3));
            Count = count; Batches = batches; PerBatch = count / batches;
            GroupsPerBatch = (PerBatch + 127) / 128; Groups = GroupsPerBatch * batches; Nodes = (count + 255) / 256;
            Bounds = checked(32 + count * 64); Geometry = checked(Bounds + count * 32);
            Transforms = checked(Geometry + count * 64); Hierarchy = checked(Transforms + count * 48);
            Materials = checked(Hierarchy + Nodes * 64); Bytes = checked(Materials + batches * 256);
            if (Bytes > 8 * 1024 * 1024)
                throw new InvalidOperationException("E1 metadata/CPU reservation exceeds admission before allocation.");
            E1AdmitCpu(E1CpuReservation(Bytes, count, batches));
            Initial = new byte[Bytes]; Counts = new uint[batches]; Oracle = new ulong[count]; Scratch = new ulong[count]; Coarse = new bool[Nodes];
            CapacityPerBatch = (uint)PerBatch;
            W(Initial, 0, 1); W(Initial, 4, 1); W(Initial, 12, 1); W(Initial, 20, (uint)count); W(Initial, 24, (uint)count);
            var side = (int)Math.Ceiling(Math.Sqrt(count));
            for (var i = 0; i < count; i++)
            {
                var scene = 32 + i * 64; W(Initial, scene, (uint)i + 1); W(Initial, scene + 4, 1);
                W(Initial, scene + 8, (uint)i + 1); W(Initial, scene + 12, 1); W(Initial, scene + 16, (uint)(i / PerBatch) + 1); W(Initial, scene + 20, 1);
                W(Initial, scene + 40, (uint)i); W(Initial, scene + 44, (uint)i); W(Initial, scene + 48, 1);
                var x = -.96f + 1.92f * (i % side) / Math.Max(1, side - 1);
                var y = -.96f + 1.92f * (i / side) / Math.Max(1, side - 1);
                F(Initial, Bounds + i * 32, x); F(Initial, Bounds + i * 32 + 4, y);
                F(Initial, Bounds + i * 32 + 8, .5f); F(Initial, Bounds + i * 32 + 12, .007f);
                // Explicit row-major 3x4 transform: uniform scale plus translation.
                for (var axis = 0; axis < 3; axis++) F(Initial, Transforms + i * 48 + axis * 20, .004f);
                F(Initial, Transforms + i * 48 + 12, x); F(Initial, Transforms + i * 48 + 28, y); F(Initial, Transforms + i * 48 + 44, .5f);
                W(Initial, Geometry + i * 64, 1); W(Initial, Geometry + i * 64 + 4, 1);
                W(Initial, Geometry + i * 64 + 12, (uint)VertexCount * 16); W(Initial, Geometry + i * 64 + 16, 16);
                W(Initial, Geometry + i * 64 + 20, (uint)VertexCount * 16); W(Initial, Geometry + i * 64 + 24, (uint)IndexCount * 2); W(Initial, Geometry + i * 64 + 28, 2);
                W(Initial, Geometry + i * 64 + 32, (uint)VertexCount * 8); W(Initial, Geometry + i * 64 + 36, (uint)IndexCount);
                W(Initial, Geometry + i * 64 + 44, (uint)VertexCount); W(Initial, Geometry + i * 64 + 48, 4); W(Initial, Geometry + i * 64 + 52, 1);
            }
            for (var node = 0; node < Nodes; node++) SetHierarchy(Initial, node);
            InitialXBits = Read(Initial, Bounds);
            for (var batch = 0; batch < batches; batch++) { W(Initial, Materials + batch * 256, (uint)batch + 1); W(Initial, Materials + batch * 256 + 4, 1); }
            Revised = (byte[])Initial.Clone(); W(Revised, 12, 2); W(Revised, 32 + 48, 2);
            F(Revised, Bounds, x: ReadFloat(Initial, Bounds) + .002f);
            F(Revised, Transforms + 12, ReadFloat(Initial, Transforms + 12) + .002f); SetHierarchy(Revised, 0);
            Changed = [(0, 32), (32, 64), (Bounds, 32), (Transforms, 48), (Hierarchy, 64)];
            ValidateDelta(Initial, Revised, Changed, 1, 2);
            ValidatePublication(Initial, 1); ValidatePublication(Revised, 2);
        }

        internal void ValidatePublication(byte[] bytes, uint publication)
        {
            if (bytes.Length != Bytes || Read(bytes, 0) != 1 || Read(bytes, 4) != 1 || Read(bytes, 8) != 0 || Read(bytes, 12) != publication ||
                Read(bytes, 16) != 0 || Read(bytes, 20) != Count || Read(bytes, 24) != Count || Read(bytes, 28) != 0)
                throw new InvalidOperationException("E1 publication header/epoch/count is invalid.");
            for (var slot = 0; slot < Count; slot++)
            {
                var scene = 32 + slot * 64; var geometry = Geometry + slot * 64; var material = (uint)(slot / PerBatch) + 1;
                if (Read(bytes, scene) != (uint)slot + 1 || Read(bytes, scene + 4) != 1 || Read(bytes, scene + 8) != (uint)slot + 1 || Read(bytes, scene + 12) != 1 ||
                    Read(bytes, scene + 16) != material || Read(bytes, scene + 20) != 1 || Read(bytes, scene + 40) != slot || Read(bytes, scene + 44) != slot ||
                    Read(bytes, scene + 48) is 0 || Read(bytes, scene + 48) > publication ||
                    Read(bytes, geometry) != 1 || Read(bytes, geometry + 4) != 1 || Read(bytes, geometry + 8) != 0 ||
                    Read(bytes, geometry + 12) != VertexCount * 16 || Read(bytes, geometry + 16) != 16 || Read(bytes, geometry + 20) != VertexCount * 16 ||
                    Read(bytes, geometry + 24) != IndexCount * 2 || Read(bytes, geometry + 28) != 2 || Read(bytes, geometry + 32) != VertexCount * 8 ||
                    Read(bytes, geometry + 36) != IndexCount || Read(bytes, geometry + 40) != 0 || Read(bytes, geometry + 44) != VertexCount ||
                    Read(bytes, geometry + 48) != 4 || Read(bytes, geometry + 52) != 1 ||
                    (ulong)Read(bytes, geometry + 20) + Read(bytes, geometry + 24) > (ulong)PackedBytes)
                    throw new InvalidOperationException("E1 stable scene/material/geometry identity or shared backing view is invalid.");
                for (var field = 0; field < 48; field += 4)
                    if (!float.IsFinite(ReadFloat(bytes, Transforms + slot * 48 + field))) throw new InvalidOperationException("E1 geometry transform is nonfinite.");
            }
        }

        private void SetHierarchy(byte[] bytes, int node)
        {
            var lo = new Vector3(float.PositiveInfinity); var hi = new Vector3(float.NegativeInfinity);
            var first = node * 256; var end = Math.Min(Count, first + 256);
            for (var i = first; i < end; i++)
            {
                var offset = Bounds + i * 32; var p = new Vector3(ReadFloat(bytes, offset), ReadFloat(bytes, offset + 4), ReadFloat(bytes, offset + 8));
                lo = Vector3.Min(lo, p - new Vector3(.007f)); hi = Vector3.Max(hi, p + new Vector3(.007f));
            }
            var center = (lo + hi) / 2; var extent = (hi - lo) / 2; var at = Hierarchy + node * 64;
            F(bytes, at, center.X); F(bytes, at + 4, center.Y); F(bytes, at + 8, center.Z);
            F(bytes, at + 16, extent.X); F(bytes, at + 20, extent.Y); F(bytes, at + 24, extent.Z);
        }

        internal bool Visible(int slot)
        {
            var at = Bounds + slot * 32;
            if (!ProofSafe(slot)) return true;
            return InView(ReadFloat(Current, at) - Camera, ReadFloat(Current, at + 4), ReadFloat(Current, at + 8),
                ReadFloat(Current, at + 12));
        }

        private bool ProofSafe(int slot)
        {
            var scene = 32 + slot * 64; var at = Bounds + slot * 32;
            return Read(Current, scene) == (uint)slot + 1 && Read(Current, scene + 4) == 1 &&
                Read(Current, scene + 48) != 0 && Read(Current, scene + 48) <= Revision &&
                float.IsFinite(ReadFloat(Current, at)) && float.IsFinite(ReadFloat(Current, at + 4)) && float.IsFinite(ReadFloat(Current, at + 8)) &&
                float.IsFinite(ReadFloat(Current, at + 12)) && ReadFloat(Current, at + 12) >= 0;
        }

        internal void Select(Span<ulong> result)
        {
            for (var node = 0; node < Nodes; node++)
            {
                var at = Hierarchy + node * 64;
                Coarse[node] = BoxInView(ReadFloat(Current, at) - Camera, ReadFloat(Current, at + 4), ReadFloat(Current, at + 8),
                    ReadFloat(Current, at + 16), ReadFloat(Current, at + 20), ReadFloat(Current, at + 24));
                for (var slot = node * 256; !Coarse[node] && slot < Math.Min(Count, (node + 1) * 256); slot++)
                    if (!ProofSafe(slot)) Coarse[node] = true;
            }
            for (var batch = 0; batch < Batches; batch++)
            {
                uint selected = 0; var first = batch * PerBatch;
                for (var slot = first; slot < first + PerBatch; slot++)
                    if (Coarse[slot / 256] && Visible(slot)) result[first + (int)selected++] = (1UL << 32) | (uint)slot;
                Counts[batch] = selected;
            }
        }

        internal static bool InView(float x, float y, float z, float radius) =>
            !float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(z) || !float.IsFinite(radius) || radius < 0 ||
            Math.Abs(x) <= 1 + radius && Math.Abs(y) <= 1 + radius && z >= -radius && z <= 1 + radius;
        private static bool BoxInView(float x, float y, float z, float ex, float ey, float ez) =>
            !float.IsFinite(x + y + z + ex + ey + ez) || Math.Min(ex, Math.Min(ey, ez)) < 0 ||
            Math.Abs(x) <= 1 + ex && Math.Abs(y) <= 1 + ey && z >= -ez && z <= 1 + ez;
        internal static uint Read(byte[] data, int at) => BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(at, 4));
        internal static float ReadFloat(byte[] data, int at) => BitConverter.UInt32BitsToSingle(Read(data, at));
        internal static void W(byte[] data, int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at, 4), value);
        private static void F(byte[] data, int at, float x) => W(data, at, BitConverter.SingleToUInt32Bits(x));

        internal static void ValidateDelta(byte[] current, byte[] next, (int First, int Count)[] ranges, uint acknowledged, uint revision)
        {
            if (acknowledged == uint.MaxValue || revision != acknowledged + 1 || revision == 0 ||
                current.Length != next.Length || ranges.Length is 0 or > 256 || Read(current, 12) != acknowledged ||
                Read(next, 12) != revision || Read(current, 4) != Read(next, 4) || Read(next, 4) == 0)
                throw new InvalidOperationException("E1 delta has no compatible acknowledged epoch/revision.");
            var previous = 0;
            foreach (var range in ranges)
            {
                if (range.First < previous || range.Count <= 0 || range.First > next.Length || range.Count > next.Length - range.First ||
                    !current.AsSpan(previous, range.First - previous).SequenceEqual(next.AsSpan(previous, range.First - previous)))
                    throw new InvalidOperationException("E1 delta is malformed or omits changed bytes.");
                previous = checked(range.First + range.Count);
            }
            if (!current.AsSpan(previous).SequenceEqual(next.AsSpan(previous))) throw new InvalidOperationException("E1 delta omits a trailing change.");
        }
    }

    private static void E1Admit(int count, int batches)
    {
        if (count is <= 0 or > E1Maximum || batches is not (1 or 16 or 64) || count % batches != 0 ||
            checked(((count / batches + 127) / 128) * batches) > 192)
            throw new InvalidOperationException("E1 count/batch stratum exceeds the reviewed equal-batch dispatch layout.");
    }

    private static int E1UploadReservation(int metadata, int count, int batches)
    {
        var references = checked(count * 8 + 64); var arguments = checked(batches * 20 + 64); var status = checked(batches * 16 + 64);
        var scratch = checked(count * 4 + 192 * 8 + 96 * 4 + 64);
        return checked(metadata + references * 2 + Math.Max(references, Math.Max(arguments, Math.Max(status, scratch))));
    }

    private static ulong E1CpuReservation(int metadata, int count, int batches) => checked((ulong)metadata * 2 +
        (ulong)E1UploadReservation(metadata, count, batches) + (ulong)count * 8 * 4 +
        E1Size * E1Size * 8UL * 4 + 2UL * 1024 * 1024 + 256UL * 1024);

    private static void E1AdmitCpu(ulong bytes)
    {
        if (bytes > E1CpuLimit) throw new InvalidOperationException("E1 CPU staging/scratch reservation exceeds 32MiB.");
    }

    private static IEnumerable<(int Arm, int Phase, int Block)> E1Schedule(bool full)
    {
        for (var arm = 0; arm < 4; arm++) for (var sample = 0; sample < (full ? 4 : 2); sample++) yield return (arm, 0, -1);
        if (!full) yield break;
        for (var block = 0; block < 8; block++)
        {
            yield return (0, 2, block);
            foreach (var arm in InstanceOrders[block % InstanceOrders.Length])
                for (var sample = 0; sample < 8; sample++) yield return (arm, 1, block);
        }
    }

    [TestMethod]
    public void E1ContractsBoundAdmissionScanAndPersistentRanges()
    {
        foreach (var invalid in new[] { -1, 0, E1Maximum + 1, int.MaxValue })
            Assert.ThrowsExactly<InvalidOperationException>(() => E1Admit(invalid, 1));
        Assert.ThrowsExactly<InvalidOperationException>(() => E1Admit(96, 64));
        Assert.ThrowsExactly<InvalidOperationException>(() => E1Admit(1536, 3));
        foreach (var count in new[] { 1, 95, 96, 127, 128, 129, 1536, E1Maximum })
        foreach (var batches in new[] { 1, 16, 64 })
        {
            if (count % batches != 0) continue;
            var scene = new E1Fixture(count, batches);
            foreach (var camera in new[] { 0f, 1f, 1.9f, 4f })
            {
                scene.Camera = camera; scene.Select(scene.Oracle);
                for (var batch = 0; batch < batches; batch++)
                {
                    var expected = Enumerable.Range(batch * scene.PerBatch, scene.PerBatch).Where(scene.Visible).ToArray();
                    Assert.AreEqual((uint)expected.Length, scene.Counts[batch]);
                    // Simulate the segmented 128-lane local scan and 256-lane group-prefix stages;
                    // the independent oracle above is an ordered scalar filter, not this algorithm.
                    uint groupPrefix = 0;
                    for (var group = 0; group < scene.GroupsPerBatch; group++)
                    {
                        uint local = 0;
                        for (var lane = 0; lane < 128; lane++)
                        {
                            var slot = batch * scene.PerBatch + group * 128 + lane;
                            if (slot >= (batch + 1) * scene.PerBatch || !scene.Visible(slot)) continue;
                            Assert.AreEqual((uint)slot, (uint)scene.Oracle[batch * scene.PerBatch + groupPrefix + local++]);
                        }
                        groupPrefix += local;
                    }
                    Assert.AreEqual(scene.Counts[batch], groupPrefix);
                }
            }
            E1Fixture.ValidateDelta(scene.Initial, scene.Revised, scene.Changed, 1, 2);
            Assert.ThrowsExactly<InvalidOperationException>(() => E1Fixture.ValidateDelta(scene.Initial, scene.Revised, scene.Changed, 0, 2));
            Assert.ThrowsExactly<InvalidOperationException>(() => E1Fixture.ValidateDelta(scene.Initial, scene.Revised, [(0, 32)], 1, 2));
            Assert.ThrowsExactly<InvalidOperationException>(() => E1Fixture.ValidateDelta(scene.Initial, scene.Revised, [(0, int.MaxValue)], 1, 2));
            Assert.IsLessThanOrEqualTo(192, scene.Groups); Assert.IsLessThanOrEqualTo(96, scene.Nodes);
        }
        Assert.IsTrue(E1Fixture.InView(float.NaN, 0, 0, 1)); Assert.IsTrue(E1Fixture.InView(99, 0, 0, -1));
        var damaged = new E1Fixture(96, 16); E1Fixture.W(damaged.Initial, damaged.Geometry + 20, uint.MaxValue);
        Assert.ThrowsExactly<InvalidOperationException>(() => damaged.ValidatePublication(damaged.Initial, 1));
        var unsafeProof = new E1Fixture(96, 16) { Camera = 4 };
        E1Fixture.W(unsafeProof.Initial, unsafeProof.Bounds, BitConverter.SingleToUInt32Bits(float.NaN)); unsafeProof.Select(unsafeProof.Oracle);
        Assert.AreEqual(1u, unsafeProof.Counts[0], "An unsafe child invalidates parent rejection, even when the parent is offscreen.");
        E1Fixture.W(unsafeProof.Initial, unsafeProof.Bounds, unsafeProof.InitialXBits); E1Fixture.W(unsafeProof.Initial, 80, 2);
        unsafeProof.Select(unsafeProof.Oracle); Assert.AreEqual(1u, unsafeProof.Counts[0], "Stale child metadata also invalidates parent rejection.");
        Assert.IsLessThan(1024 * 1024, Marshal.SizeOf<E1Sample>() * 328 + E1Size * E1Size * 8 + 65536 + 384 * 1024);
        var maximum = new E1Fixture(E1Maximum, 64);
        Assert.AreEqual(5134368, maximum.Bytes); Assert.AreEqual(5724384, E1UploadReservation(maximum.Bytes, maximum.Count, maximum.Batches));
        Assert.AreEqual(21236000UL, E1CpuReservation(maximum.Bytes, maximum.Count, maximum.Batches));
        Assert.IsLessThan(E1CpuLimit, E1CpuReservation(maximum.Bytes, maximum.Count, maximum.Batches));
        Assert.ThrowsExactly<InvalidOperationException>(() => E1AdmitCpu(E1CpuLimit + 1)); E1AdmitCpu(E1CpuLimit);
        Assert.AreEqual(280, E1Schedule(true).Count()); Assert.AreEqual(256, E1Schedule(true).Count(x => x.Phase == 1));
        foreach (var arm in Enumerable.Range(0, 4)) Assert.AreEqual(64, E1Schedule(true).Count(x => x.Phase == 1 && x.Arm == arm));
        foreach (var entry in new[] { "hierarchy", "localScan", "groupPrefix", "scatter", "selectArguments" })
        {
            var compiled = CompileIndirect(E1Compute, entry, "cs_5_1"); Release(compiled);
        }
        var vertex = CompileIndirect(E1Graphics, "vsMain", "vs_5_1"); Release(vertex);
        var pixel = CompileIndirect(E1Graphics, "psMain", "ps_5_1"); Release(pixel);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void WarpE1ScalableSelectionAndFallbackAreValid() => RunE1(warp: true, full: false, TestContext.WriteLine);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void HardwareE1ScalableSelectionExploratoryTimings() => RunE1(warp: false, full: true, TestContext.WriteLine);

    [StructLayout(LayoutKind.Sequential)]
    private struct E1Sample
    {
        public int Attempt, Arm, Phase, Block, SignalResult, InitializedOutputBytes;
        public bool Executed;
        public long Begin, Prepared, Recorded, Submitted, Retired, Readback;
        public ulong Fence, G0, G1, G2, G3, G4, G5, G6, G7, G8;
    }

    private static void RunE1(bool warp, bool full, Action<string> evidence)
    {
        var window = Environment.GetEnvironmentVariable("GROUNDWORK_E1_NATIVE_WINDOW");
        var deadlineText = Environment.GetEnvironmentVariable("GROUNDWORK_E1_NATIVE_DEADLINE_UTC");
        var deadline = default(DateTimeOffset);
        if (string.IsNullOrWhiteSpace(window) || !DateTimeOffset.TryParseExact(deadlineText,
                "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out deadline))
            Assert.Inconclusive("E1 native execution requires exact reviewed source/CI and a coordinated absolute UTC window/deadline.");
        if (deadline <= DateTimeOffset.UtcNow || deadline > DateTimeOffset.UtcNow.AddMinutes(20))
            throw new InvalidOperationException("E1 exclusive window deadline is expired or exceeds 20 minutes.");
        if (window!.Length > 256) throw new InvalidOperationException("E1 window identity exceeds its buffered evidence bound.");
        var count = int.Parse(Environment.GetEnvironmentVariable("GROUNDWORK_E1_COUNT") ?? "1536", CultureInfo.InvariantCulture);
        var batches = int.Parse(Environment.GetEnvironmentVariable("GROUNDWORK_E1_BATCHES") ?? "16", CultureInfo.InvariantCulture);
        var kind = Environment.GetEnvironmentVariable("GROUNDWORK_E1_GEOMETRY") ?? "patch";
        var visibility = Environment.GetEnvironmentVariable("GROUNDWORK_E1_VISIBILITY") ?? "half";
        if (count is not (96 or 1536 or 24576) || kind is not ("patch" or "triangle") || visibility is not ("all" or "half" or "strong"))
            throw new InvalidOperationException("E1 run must select exactly one reviewed workload stratum.");
        E1Admit(count, batches);
        lock (AdmissionGate)
        {
            if (_running) throw new InvalidOperationException("Another isolated native admission is active.");
            if (_quarantine is { } held)
            {
                if (!held.CanSettle) throw new InvalidOperationException("E1 admission denied by unresolved existing custody.");
                _quarantine = null; held.Settle();
            }
            _running = true;
        }
        try { RunE1Owned(warp, full, count, batches, kind, visibility, deadline, evidence); }
        finally { lock (AdmissionGate) { _running = false; } }
    }

    private static RenderMesh E1Mesh(bool patch)
    {
        if (!patch) return RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0)], [0, 1, 2]);
        var vertices = new Vector3[16]; var indices = new uint[54]; var next = 0;
        for (var y = 0; y < 4; y++) for (var x = 0; x < 4; x++) vertices[y * 4 + x] = new(-1 + x * 2f / 3, -1 + y * 2f / 3, .05f * MathF.Sin(x + y));
        for (var y = 0; y < 3; y++) for (var x = 0; x < 3; x++)
        {
            var at = (uint)(y * 4 + x); indices[next++] = at; indices[next++] = at + 1; indices[next++] = at + 4;
            indices[next++] = at + 1; indices[next++] = at + 5; indices[next++] = at + 4;
        }
        return RenderMesh.Create(vertices, indices);
    }

    private static void RunE1Owned(bool warp, bool full, int count, int batches, string kind, string visibility,
        DateTimeOffset deadline, Action<string> evidence, bool e2 = false, bool e3 = false)
    {
        if (e3) evidence = E3Evidence(evidence);
        if (e2) evidence = E2Evidence(evidence);
        var originalEvidence = evidence; var evidenceBytes = 0;
        evidence = line =>
        {
            evidenceBytes = checked(evidenceBytes + Encoding.UTF8.GetByteCount(line) + 2);
            if (evidenceBytes > 192 * 1024) throw new InvalidOperationException("E1 raw evidence stopped before its precharged buffer limit.");
            originalEvidence(line);
        };
        var clock = Stopwatch.StartNew(); var mesh = E1Mesh(kind == "patch");
        var fixture = new E1Fixture(count, batches, mesh) { Camera = visibility == "all" ? 0 : visibility == "half" ? 1 : 1.9f }; var ledger = new ResourceDiagnostics();
        var owner = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
            region: new RenderMeshRegion([new(mesh, Vector3.Zero)]), resourceDiagnostics: ledger,
            skyLookupPrototype: false, skyLookupResourceReuse: false, twilightPreview: false, skySolarTable: false,
            fuseTerrainSky: false, skyAtlasPrefilter: false, flatFusedSky: false, skyFallbackAtlas: false, parallelSkyChart: false, opticalPreview: false);
        var context = new E1Context(owner, fixture, mesh, clock, deadline, evidence, e2, e3);
            evidence("E1 experiment=output-reuse-v2; output poisoning retained in setup, warmup and adverse/replacement controls; measured/drift rows reuse initialized storage; do not pool with the original per-frame-poisoned dataset");
        var rows = new E1Sample[328]; var rowCount = 0; var complete = false;
        try
        {
            evidence("E1 experiment=output-reuse-v2; output poisoning retained in setup, warmup and adverse/replacement controls; measured/drift rows reuse initialized storage; do not pool with the original per-frame-poisoned dataset");
            Assert.IsTrue(owner.DebugLayerEnabled && owner.DredEnabled); Assert.AreEqual(warp, owner.Adapter.IsSoftware);
            if (!warp) Assert.IsFalse(string.IsNullOrWhiteSpace(owner.Adapter.DriverVersion));
            evidence($"E1 adapter={owner.Adapter} window={Environment.GetEnvironmentVariable(e3 ? "GROUNDWORK_E3_NATIVE_WINDOW" : e2 ? "GROUNDWORK_E2_NATIVE_WINDOW" : "GROUNDWORK_E1_NATIVE_WINDOW")} deadline={deadline:O} source={typeof(NativeSceneE0Tests).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion} binarySha256={InstanceHash(typeof(NativeSceneE0Tests).Assembly.Location)}");
            using (var process = Process.GetCurrentProcess())
                evidence($"E1 host pid={Environment.ProcessId} runtime={RuntimeInformation.FrameworkDescription} os={RuntimeInformation.OSDescription} cpuCount={Environment.ProcessorCount} affinity={process.ProcessorAffinity} priority={process.PriorityClass} cpuBackground=not-established engineBinarySha256={InstanceHash(typeof(GpuDevice).Assembly.Location)}");
            evidence($"E1 count={count} batches={batches} groups={fixture.Groups} geometry={kind} vertices={mesh.Positions.Length} indices={mesh.Indices.Length} positionsSha256={Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(mesh.Positions)))} indicesSha256={Convert.ToHexString(SHA256.HashData(MemoryMarshal.AsBytes(mesh.Indices)))} sceneSha256={Convert.ToHexString(SHA256.HashData(fixture.Initial))} target=256x256-RGBA8-D32 visibility={visibility} cameraBits={BitConverter.SingleToUInt32Bits(fixture.Camera)} horizon=disabled-no-opaque-proof; ordinaryThroughput=False qualification=BLOCKED");
            context.Initialize(ledger);
            if (e3) E3RequireReserve(deadline);
            else if (e2) E2RequireReserve(deadline);
            context.Prime(revised: false);
            byte[]? expected = null; // Only the 32-byte baseline hash is retained; one current image is CPU scratch/evidence.
            void Sample(int arm, int phase, int block)
            {
                if (e3) arm = arm == 5 ? 5 : E3Arm(arm);
                else if (e2) arm = E2Arm(arm);
                if (rowCount == rows.Length) throw new InvalidOperationException("E1 buffered evidence capacity exhausted.");
                // Freeze the independent oracle before the measured interval; C/D never select on CPU inside it.
                var validation = Stopwatch.GetTimestamp(); fixture.Select(fixture.Oracle);
                var row = new E1Sample { Attempt = rowCount, Arm = arm, Phase = phase, Block = block, SignalResult = int.MinValue };
                try
                {
                    var image = context.Record(ref row);
                    if (row.Phase is 1 or 2) Assert.AreEqual(0, row.InitializedOutputBytes, "Measured E1 work must reuse preinitialized output storage.");
                    else if (row.Arm != 0) Assert.IsGreaterThan(0, row.InitializedOutputBytes, "Standalone correctness controls must poison every GPU output before dispatch.");
                    E1CheckImage(image, fixture, mesh.Indices.Length != 3);
                    var imageHash = SHA256.HashData(image);
                    if (expected is null) { Assert.AreEqual(0, arm); expected = imageHash; }
                    else CollectionAssert.AreEqual(expected, imageHash, "E1 matched color/depth differs across arms or complete fallback.");
                }
                finally
                {
                    rows[rowCount++] = row;
                    if (rowCount == 1) evidence($"E1 firstOracleOutsideIntervalQpc={row.Begin - validation}; scalar oracle and readback are excluded from C/D preparation endpoint");
                }
            }
            foreach (var sample in E1Schedule(full)) Sample(sample.Arm, sample.Phase, sample.Block);
            // Same-submission independent-batch overflow and saturated-count fallback are adverse strata only.
            var camera = fixture.Camera; fixture.Camera = 0; expected = null; fixture.Select(fixture.Oracle); Assert.IsGreaterThan(0u, fixture.Counts[0]);
            foreach (var fault in new[] { 1u, 2u })
            {
                fixture.FaultBatch = 0; fixture.CapacityPerBatch = fault == 1 ? 0u : (uint)fixture.PerBatch; fixture.Saturated = fault == 2 ? 1u : 0u;
                for (var arm = 0; arm < 4; arm++) Sample(arm, 3, -2);
            }
            fixture.FaultBatch = uint.MaxValue; fixture.Saturated = 0; fixture.CapacityPerBatch = (uint)fixture.PerBatch;
            if (e3)
            {
                // Reuse the existing camera-zero baseline: only F receives these two new controls.
                foreach (var malformed in new[] { 1, 2 })
                {
                    context.E3Malformed = malformed;
                    try { Sample(5, 7, -7 - malformed); }
                    finally { context.E3Malformed = 0; }
                }
            }
            fixture.Camera = 4; expected = null;
            for (var arm = 0; arm < 4; arm++) Sample(arm, 6, -4); // Valid empty-output / all-rejected control.
            foreach (var fault in new[] { 1, 2 })
            {
                context.InjectProofFault(fault); expected = null;
                for (var arm = 0; arm < 4; arm++) Sample(arm, 3, -5 - fault);
            }
            context.InjectProofFault(0);
            fixture.Camera = camera;
            context.Prime(revised: true); expected = null;
            for (var arm = 0; arm < 4; arm++) Sample(arm, 4, -3);
            if (e3)
            {
                Assert.AreEqual(full ? 306 : 34, rowCount, "E3 retains all old controls plus exactly two F malformed-payload rows.");
                Assert.AreEqual(full ? 311 : 39, context.Submissions, "E3 retains all five publication/proof-control submissions.");
            }
            else if (e2)
            {
                Assert.AreEqual(full ? 304 : 32, rowCount, "E2 preserves the exact four-arm row schedule.");
                Assert.AreEqual(full ? 309 : 37, context.Submissions, "E2 preserves all five publication/proof-control submissions.");
            }
            complete = true;
        }
        finally
        {
            try { context.Dispose(); }
            finally
            {
                if (e3) E3Complete(evidence, complete, rowCount, context.Submissions, context.Frequency);
                else if (e2) evidence($"E2 complete={complete} samples={rowCount} actualSubmissions={context.Submissions} gpuFrequency={context.Frequency} cpuFrequency={Stopwatch.Frequency}; experiment=e2-bin-local-v1; arms=A,C,D,E; E:G0..1=output-init,G1..2=bin-local+ordering,G2..3=finalize+ordering,G3..5=empty-marker-intervals,G5..6=SRV/indirect-transitions,G6..7=draw,G7..8=readback; C/D retain E1 stage definitions; directly enclosing0..7 excludes readback; stage work differs, no fake equivalence or summed quantiles; qualification=BLOCKED");
                else
                evidence($"E1 complete={complete} samples={rowCount} actualSubmissions={context.Submissions} gpuFrequency={context.Frequency} cpuFrequency={Stopwatch.Frequency}; experiment=output-reuse-v2; G0..1=transitions-only-for-measured-rows-or-poison+transitions-for-controls,G1..2=hierarchy+ordering,G2..3=local-scan+ordering,G3..4=group-prefix+ordering,G4..5=scatter+ordering,G5..6=separate-args-or-postfused-transitions,G6..7=draw,G7..8=readback; directly enclosing0..7 excludes readback; evidenceBufferedLimit=1048576 rawWriterLimit=196608 rawHostLimit=16777216; instrumentation retained; no summed quantiles or p99 qualification");
                for (var i = 0; i < rowCount; i++) evidence("E1 row=" + JsonSerializer.Serialize(rows[i], InstanceJsonOptions));
            }
        }
    }

    private static void E1CheckImage(byte[] image, E1Fixture fixture, bool patch)
    {
        Span<bool> materials = stackalloc bool[64]; materials.Clear(); var colored = 0;
        for (var at = 0; at < image.Length; at += 8)
        {
            if (image[at] == 0) continue; colored++;
            var r = (image[at] * 4 + 127) / 255 - 1; var g = (image[at + 1] * 4 + 127) / 255 - 1; var b = (image[at + 2] * 4 + 127) / 255 - 1;
            if (r is >= 0 and < 4 && g is >= 0 and < 4 && b is >= 0 and < 4) materials[r + g * 4 + b * 16] = true;
        }
        if (fixture.Camera == 0) Assert.IsGreaterThan(0, colored, "A blank matched image is not correctness evidence.");
        if (!patch) return; // A subpixel triangle control does not promise a covered pixel in every batch.
        for (var batch = 0; batch < fixture.Batches; batch++)
        for (var slot = batch * fixture.PerBatch; slot < (batch + 1) * fixture.PerBatch; slot++)
        {
            var at = fixture.Bounds + slot * 32; var x = E1Fixture.ReadFloat(fixture.Current, at) - fixture.Camera; var y = E1Fixture.ReadFloat(fixture.Current, at + 4);
            if (float.IsFinite(x) && Math.Abs(x) < .99f && Math.Abs(y) < .99f)
            {
                Assert.IsTrue(materials[batch], $"E1 visible interior patch from material/batch {batch} is absent; cross-arm parity alone is insufficient."); break;
            }
        }
    }

    private sealed partial class E1Context(GpuDevice owner, E1Fixture fixture, RenderMesh mesh, Stopwatch clock,
        DateTimeOffset deadline, Action<string> evidence, bool e2 = false, bool e3 = false) : IDisposable
    {
        private readonly List<nint> _native = new(32);
        private readonly Dictionary<nint, D3D12_RESOURCE_STATES> _states = new(24);
        private readonly nint[] _pipelines = new nint[e3 ? 9 : e2 ? 7 : 5];
        private readonly byte[] _image = new byte[E1Size * E1Size * 8];
        private AutoResetEvent? _wake;
        private ID3D12Resource* _upload, _scene0, _scene1, _scene, _fallback, _references, _scratch, _arguments, _status, _color, _depth, _pixels, _diagnostics, _queryResults;
        private ID3D12CommandAllocator* _allocator;
        private ID3D12GraphicsCommandList* _commands;
        private ID3D12RootSignature* _computeRoot, _graphicsRoot;
        private ID3D12PipelineState* _graphics;
        private ID3D12CommandSignature* _signature;
        private ID3D12QueryHeap* _queries;
        private D3D12_CPU_DESCRIPTOR_HANDLE _rtv, _dsv;
        private D3D12_PLACED_SUBRESOURCE_FOOTPRINT _colorFootprint, _depthFootprint;
        private byte* _mapped;
        private ulong _pixelBytes;
        private readonly int _referenceBytes = checked(fixture.Count * 8 + 64), _argumentBytes = checked(fixture.Batches * 20 + 64),
            _statusBytes = checked(fixture.Batches * 16 + 64), _scratchBytes = checked(fixture.Count * 4 + 192 * 8 + 96 * 4 + 64);
        private int _cpuRefs, _fallbackUpload, _seed, _uploadBytes, _readbackBytes;
        private uint _publication;
        private bool _disposed, _outputsInitialized;
        internal int Submissions { get; private set; }
        internal ulong Frequency { get; private set; }

        private void Budget()
        {
            if (clock.Elapsed >= (e2 || e3 ? TimeSpan.FromSeconds(210) : TimeSpan.FromMinutes(9)) || DateTimeOffset.UtcNow >= deadline.AddSeconds(e2 || e3 ? -15 : -60) || Submissions >= 512)
                throw new InvalidOperationException("E1 admission closed at work/submission cutoff; cleanup reserve retained.");
        }

        private ID3D12Resource* Resource(D3D12_RESOURCE_DESC desc, D3D12_HEAP_TYPE heap, D3D12_RESOURCE_STATES state, D3D12_CLEAR_VALUE* clear = null)
        {
            var resource = CreateResource(owner.Device, heap, desc, state, clear); _native.Add((nint)resource); _states.Add((nint)resource, state); return resource;
        }

        private void Change(ID3D12Resource* resource, D3D12_RESOURCE_STATES state)
        {
            var before = _states[(nint)resource]; if (before == state) return;
            Transition(_commands, resource, before, state); _states[(nint)resource] = state;
        }

        internal void Initialize(ResourceDiagnostics ledger)
        {
            Budget(); var device = owner.Device;
            if (e3) E1AdmitCpu(E3CpuCharge(fixture)); // Total allowance precedes ALL compiler/blob calls.
            else if (e2) E1AdmitCpu(E2CpuCharge(fixture));
            var model = new D3D12_FEATURE_DATA_SHADER_MODEL { HighestShaderModel = D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_0 };
            Check(device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_SHADER_MODEL, &model, (uint)sizeof(D3D12_FEATURE_DATA_SHADER_MODEL)), "E1 shader capability");
            if (model.HighestShaderModel < D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_0) throw new PlatformNotSupportedException("E1 retains existing shader-model baseline.");
            ulong frequency = 0; Check(owner.Queue->GetTimestampFrequency(&frequency), "E1 timestamp frequency");
            if (frequency == 0) throw new InvalidOperationException("E1 timestamps unavailable."); Frequency = frequency;
            _cpuRefs = fixture.Bytes; _fallbackUpload = _cpuRefs + _referenceBytes; _seed = _fallbackUpload + _referenceBytes;
            _uploadBytes = checked(_seed + Math.Max(_referenceBytes, Math.Max(_argumentBytes, Math.Max(_statusBytes, _scratchBytes))));
            _readbackBytes = Math.Max(fixture.Bytes, checked(_referenceBytes + _argumentBytes + _statusBytes + _scratchBytes));
            var color = Texture(E1Size, E1Size, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET);
            var depth = Texture(E1Size, E1Size, DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_DEPTH_STENCIL);
            D3D12_PLACED_SUBRESOURCE_FOOTPRINT cf, df; ulong cb, db;
            device->GetCopyableFootprints(&color, 0, 1, 0, &cf, null, null, &cb); var depthOffset = (cb + 511) & ~511UL;
            device->GetCopyableFootprints(&depth, 0, 1, depthOffset, &df, null, null, &db);
            _colorFootprint = cf; _depthFootprint = df; _pixelBytes = depthOffset + db;
            var descriptions = new[] { Buffer((ulong)_uploadBytes), Buffer((ulong)fixture.Bytes), Buffer((ulong)fixture.Bytes),
                Buffer((ulong)_referenceBytes), Buffer((ulong)_referenceBytes), Buffer((ulong)_scratchBytes), Buffer((ulong)_argumentBytes),
                Buffer((ulong)_statusBytes), color, depth, Buffer(_pixelBytes), Buffer((ulong)_readbackBytes), Buffer(E1Queries * 8) };
            for (var i = 4; i <= 7; i++) descriptions[i].Flags = D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS;
            Assert.IsTrue(ledger.TryRead(out var baseline)); Assert.IsFalse(baseline.LedgerOverflowed || baseline.LedgerHasUnknownSizes);
            ulong reserved = 0;
            foreach (var kind in Enum.GetValues<D3D12ResourceOwner>()) { var balance = baseline.GetBalance(kind); reserved = checked(reserved + balance.LiveBytes + balance.RetainedBytes); }
            foreach (var value in descriptions)
            {
                var desc = value; var info = device->GetResourceAllocationInfo(0, 1, &desc);
                if (info.SizeInBytes == ulong.MaxValue || info.SizeInBytes < desc.Width) throw new InvalidOperationException("E1 invalid allocation information.");
                reserved = checked(reserved + info.SizeInBytes);
                evidence($"E1 allocation dimension={desc.Dimension} width={desc.Width} alignment={info.Alignment} bytes={info.SizeInBytes}");
            }
            // Heap allocation APIs expose no physical committed size: reserve 64KiB each for two single-descriptor heaps and one nine-query heap.
            reserved = checked(reserved + 3 * 65536UL);
            Assert.AreEqual(E1UploadReservation(fixture.Bytes, fixture.Count, fixture.Batches), _uploadBytes);
            E1AdmitCpu(E1CpuReservation(fixture.Bytes, fixture.Count, fixture.Batches));
            if (reserved > E1NativeLimit || E1CpuReservation(fixture.Bytes, fixture.Count, fixture.Batches) > E1CpuLimit || owner.LiveMeshBytes > 16 * 1024 * 1024 || owner.LiveMeshBuffers != 1)
                throw new InvalidOperationException("E1 actual aligned resource/CPU/geometry precharge rejected before fixture allocation.");
            Assert.IsNotNull(owner.ActiveMeshGeometry); Assert.AreEqual(fixture.PackedBytes, owner.ActiveMeshGeometry.PackedBytes, "E1 metadata must address the actual existing shared backing layout.");
            evidence($"E1 reservedNative={reserved} reservedCpu={E1CpuReservation(fixture.Bytes, fixture.Count, fixture.Batches)} mappedUploadBytes={_uploadBytes} metadataGenerations=2 descriptorCount=2 heapQueryConservativeCharge=196608 driverPrivateBytes=unknown; metadataUploadOnCameraOnly=0");
            _upload = Resource(descriptions[0], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            _scene0 = Resource(descriptions[1], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _scene1 = Resource(descriptions[2], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _fallback = Resource(descriptions[3], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _references = Resource(descriptions[4], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _scratch = Resource(descriptions[5], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _arguments = Resource(descriptions[6], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _status = Resource(descriptions[7], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            var cc = new D3D12_CLEAR_VALUE { Format = color.Format }; cc.Color[3] = 1;
            var dc = new D3D12_CLEAR_VALUE { Format = depth.Format, DepthStencil = new() { Depth = 1 } };
            _color = Resource(color, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET, &cc);
            _depth = Resource(depth, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE, &dc);
            _pixels = Resource(descriptions[10], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _diagnostics = Resource(descriptions[11], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _queryResults = Resource(descriptions[12], D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            void* mapped = null; var empty = new D3D12_RANGE(); Check(_upload->Map(0, &empty, &mapped), "E1 upload map"); _mapped = (byte*)mapped;
            new Span<byte>(_mapped, _uploadBytes).Clear(); new Span<uint>(_mapped + _seed, (_uploadBytes - _seed) / 4).Fill(Sentinel);
            foreach (var type in new[] { D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV, D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_DSV })
            {
                var description = new D3D12_DESCRIPTOR_HEAP_DESC { Type = type, NumDescriptors = 1 }; ID3D12DescriptorHeap* heap = null;
                Check(device->CreateDescriptorHeap(&description, __uuidof<ID3D12DescriptorHeap>(), (void**)&heap), "E1 attachment heap"); _native.Add((nint)heap);
                if (type == D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV) { _rtv = heap->GetCPUDescriptorHandleForHeapStart(); device->CreateRenderTargetView(_color, null, _rtv); }
                else { _dsv = heap->GetCPUDescriptorHandleForHeapStart(); device->CreateDepthStencilView(_depth, null, _dsv); }
            }
            var qdesc = new D3D12_QUERY_HEAP_DESC { Type = D3D12_QUERY_HEAP_TYPE.D3D12_QUERY_HEAP_TYPE_TIMESTAMP, Count = E1Queries };
            ID3D12QueryHeap* queries = null; Check(device->CreateQueryHeap(&qdesc, __uuidof<ID3D12QueryHeap>(), (void**)&queries), "E1 query heap"); _queries = queries; _native.Add((nint)queries);
            _computeRoot = E1Root(device); _native.Add((nint)_computeRoot); _graphicsRoot = E1GraphicsRoot(device); _native.Add((nint)_graphicsRoot);
            var entries = new[] { "hierarchy", "localScan", "groupPrefix", "scatter", "selectArguments" };
            for (var i = 0; i < entries.Length; i++)
            {
                var shader = CompileIndirect(E1Compute, entries[i], "cs_5_1");
                try
                {
                    var desc = new D3D12_COMPUTE_PIPELINE_STATE_DESC { pRootSignature = _computeRoot, CS = new() { pShaderBytecode = shader->GetBufferPointer(), BytecodeLength = shader->GetBufferSize() } };
                    ID3D12PipelineState* pipeline = null; Check(device->CreateComputePipelineState(&desc, __uuidof<ID3D12PipelineState>(), (void**)&pipeline), "E1 compute pipeline"); _pipelines[i] = (nint)pipeline; _native.Add((nint)pipeline);
                }
                finally { Release(shader); }
            }
            if (e2 || e3) InitializeE2Pipelines(owner, fixture, evidence);
            if (e3) InitializeE3Pipelines(owner, fixture, evidence);
            ID3DBlob* vs = null; ID3DBlob* ps = null;
            try { vs = CompileIndirect(E1Graphics, "vsMain", "vs_5_1"); ps = CompileIndirect(E1Graphics, "psMain", "ps_5_1"); _graphics = CreateInstancedGraphics(device, _graphicsRoot, vs, ps); _native.Add((nint)_graphics); }
            finally { Release(ps); Release(vs); }
            var argument = new D3D12_INDIRECT_ARGUMENT_DESC { Type = D3D12_INDIRECT_ARGUMENT_TYPE.D3D12_INDIRECT_ARGUMENT_TYPE_DRAW_INDEXED };
            var sd = new D3D12_COMMAND_SIGNATURE_DESC { ByteStride = 20, NumArgumentDescs = 1, pArgumentDescs = &argument }; ID3D12CommandSignature* signature = null;
            Check(device->CreateCommandSignature(&sd, null, __uuidof<ID3D12CommandSignature>(), (void**)&signature), "E1 indirect signature"); _signature = signature; _native.Add((nint)signature);
            ID3D12CommandAllocator* allocator = null; Check(device->CreateCommandAllocator(D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT, __uuidof<ID3D12CommandAllocator>(), (void**)&allocator), "E1 allocator"); _allocator = allocator; _native.Add((nint)allocator);
            ID3D12GraphicsCommandList* commands = null; Check(device->CreateCommandList(0, D3D12_COMMAND_LIST_TYPE.D3D12_COMMAND_LIST_TYPE_DIRECT, allocator, null, __uuidof<ID3D12GraphicsCommandList>(), (void**)&commands), "E1 command list"); _commands = commands; _native.Add((nint)commands); Check(commands->Close(), "E1 initial close"); _wake = new AutoResetEvent(false);
        }

        private void Reset()
        {
            Budget(); if (!owner.IsIdle || owner.IsRemoved || owner.ReadObservedCustody() != D3D12CustodyStatus.None) throw new InvalidOperationException("E1 cannot reuse unsettled custody.");
            Check(_allocator->Reset(), "E1 retired allocator reset"); Check(_commands->Reset(_allocator, null), "E1 retired commands reset");
        }

        private void Submit(ref E1Sample row)
        {
            Budget(); row.Fence = owner.BeginQueueWork(); ID3D12CommandList* list = (ID3D12CommandList*)_commands;
            Submissions++; owner.Queue->ExecuteCommandLists(1, &list); row.Executed = true;
            row.SignalResult = owner.SignalQueueWork(row.Fence).Value; Check(row.SignalResult, "E1 existing-owner signal");
            row.Submitted = Stopwatch.GetTimestamp();
            Assert.IsNotNull(_wake); if (!owner.WakeOnQueueRetirement(_wake)) throw new InvalidOperationException("E1 retirement wake registration failed.");
            var started = Stopwatch.StartNew();
            while (!owner.IsIdle && !owner.IsRemoved && started.Elapsed < TimeSpan.FromSeconds(30) && clock.Elapsed < TimeSpan.FromMinutes(9.5) && DateTimeOffset.UtcNow < deadline.AddSeconds(-30)) _wake.WaitOne(10);
            if (!owner.IsIdle) throw new InvalidOperationException("E1 submission unretired; preserve existing custody quarantine.");
            row.Retired = Stopwatch.GetTimestamp();
        }

        internal void Prime(bool revised)
        {
            if (_publication != (revised ? 1u : 0u)) throw new InvalidOperationException("E1 publication is not the next acknowledged generation.");
            fixture.ValidatePublication(revised ? fixture.Revised : fixture.Initial, revised ? 2u : 1u);
            if (revised) E1Fixture.ValidateDelta(fixture.Initial, fixture.Revised, fixture.Changed, _publication, 2);
            Reset();
            if (!revised)
            {
                var initialized = PrepareOutputs(poison: true);
                evidence($"E1 initialOutputBytes={initialized}; guards and payload initialized in the existing publication submission before any sample");
            }
            var bytes = revised ? fixture.Revised : fixture.Initial; bytes.CopyTo(new Span<byte>(_mapped, fixture.Bytes));
            var target = revised ? _scene1 : _scene0; Change(target, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            var changedBytes = fixture.Bytes;
            if (revised)
            {
                Change(_scene, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE); _commands->CopyBufferRegion(target, 0, _scene, 0, (ulong)fixture.Bytes);
                Change(_scene, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE); changedBytes = 0;
                foreach (var range in fixture.Changed) { _commands->CopyBufferRegion(target, (ulong)range.First, _upload, (ulong)range.First, (ulong)range.Count); changedBytes += range.Count; }
            }
            else _commands->CopyBufferRegion(target, 0, _upload, 0, (ulong)fixture.Bytes);
            for (var slot = 0; slot < fixture.Count; slot++) BinaryPrimitives.WriteUInt64LittleEndian(new Span<byte>(_mapped + _fallbackUpload + slot * 8, 8), (1UL << 32) | (uint)slot);
            new Span<uint>(_mapped + _fallbackUpload + fixture.Count * 8, 16).Fill(Sentinel);
            Change(_fallback, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST); _commands->CopyBufferRegion(_fallback, 0, _upload, (ulong)_fallbackUpload, (ulong)_referenceBytes);
            Change(_fallback, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
            Change(target, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE); _commands->CopyBufferRegion(_diagnostics, 0, target, 0, (ulong)fixture.Bytes);
            Change(target, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
            Check(_commands->Close(), "E1 publication close"); var row = new E1Sample { Phase = 5, Begin = Stopwatch.GetTimestamp(), SignalResult = int.MinValue };
            Submit(ref row); _scene = target; _publication = revised ? 2u : 1u; fixture.Revision = _publication;
            void* data = null; var read = new D3D12_RANGE { End = (nuint)fixture.Bytes }; Check(_diagnostics->Map(0, &read, &data), "E1 retired metadata proof");
            try { Assert.IsTrue(new ReadOnlySpan<byte>(data, fixture.Bytes).SequenceEqual(bytes)); }
            finally { var none = new D3D12_RANGE(); _diagnostics->Unmap(0, &none); }
            evidence($"E1 publication={_publication} acknowledged={_publication - 1} uploadedMetadataBytes={changedBytes} gpuCloneBytes={(revised ? fixture.Bytes : 0)} fallbackUploadedBytes={_referenceBytes} fence={row.Fence}; exact metadata readback passed; two reserved generations only");
        }

        internal void InjectProofFault(int mode)
        {
            if (_publication != 1 || mode is < 0 or > 2) throw new InvalidOperationException("E1 proof injection is restricted to the initial correctness generation.");
            Reset(); E1Fixture.W(fixture.Initial, fixture.Bounds, mode == 1 ? BitConverter.SingleToUInt32Bits(float.NaN) : fixture.InitialXBits);
            E1Fixture.W(fixture.Initial, 80, mode == 2 ? 2u : 1u);
            foreach (var at in new[] { fixture.Bounds, 80 })
            {
                fixture.Initial.AsSpan(at, 4).CopyTo(new Span<byte>(_mapped + at, 4));
                Change(_scene, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST); _commands->CopyBufferRegion(_scene, (ulong)at, _upload, (ulong)at, 4);
            }
            Change(_scene, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE); Check(_commands->Close(), "E1 proof control close");
            var row = new E1Sample { Phase = 5, Begin = Stopwatch.GetTimestamp(), SignalResult = int.MinValue }; Submit(ref row);
            evidence($"E1 correctnessProofInjection={mode} uploadedBytes=8 fence={row.Fence}; geometry/transform/material untouched; no ordinary timing claim");
        }

        private void Stamp(uint at) => _commands->EndQuery(_queries, D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_TIMESTAMP, at);

        internal byte[] Record(ref E1Sample row)
        {
            row.Begin = Stopwatch.GetTimestamp(); Budget();
            if (row.Arm is 0 or 1)
            {
                fixture.Select(fixture.Scratch);
                for (var batch = 0; batch < fixture.Batches; batch++)
                {
                    var start = batch * fixture.PerBatch; var bytes = checked((int)fixture.Counts[batch] * 8);
                    MemoryMarshal.AsBytes(fixture.Scratch.AsSpan(start, (int)fixture.Counts[batch])).CopyTo(new Span<byte>(_mapped + _cpuRefs + start * 8, bytes));
                }
            }
            row.Prepared = Stopwatch.GetTimestamp(); Reset(); Stamp(0); var gpu = row.Arm != 0;
            if (gpu)
            {
                // Each kernel must independently survive poisoned outputs in all unmeasured
                // correctness/warmup controls. Ordinary samples reuse only initialized storage;
                // every consumed rank, argument and count is rewritten by the same shaders.
                row.InitializedOutputBytes = PrepareOutputs(poison: row.Phase is not (1 or 2));
                _commands->SetComputeRootSignature(_computeRoot); _commands->SetComputeRootShaderResourceView(0, _scene->GetGPUVirtualAddress());
                _commands->SetComputeRootShaderResourceView(1, _fallback->GetGPUVirtualAddress()); _commands->SetComputeRootUnorderedAccessView(2, _scratch->GetGPUVirtualAddress());
                _commands->SetComputeRootUnorderedAccessView(3, _references->GetGPUVirtualAddress()); _commands->SetComputeRootUnorderedAccessView(4, _arguments->GetGPUVirtualAddress()); _commands->SetComputeRootUnorderedAccessView(5, _status->GetGPUVirtualAddress());
                uint* constants = stackalloc uint[14] { (uint)fixture.Count, (uint)fixture.PerBatch, (uint)fixture.GroupsPerBatch, (uint)fixture.Groups,
                    (uint)fixture.Bounds, (uint)fixture.Transforms, (uint)fixture.Hierarchy, fixture.Revision, BitConverter.SingleToUInt32Bits(fixture.Camera),
                    (uint)mesh.Indices.Length, fixture.CapacityPerBatch, fixture.FaultBatch, fixture.Saturated, row.Arm == 3 ? 1u : 0u };
                _commands->SetComputeRoot32BitConstants(6, 14, constants, 0);
            }
            Stamp(1);
            if (e3 && row.Arm == 5)
            {
                Dispatch(7, (uint)(fixture.Batches * ((fixture.PerBatch + 191) / 192))); Stamp(2);
                InjectE3Malformed(row);
                Dispatch(8, (uint)fixture.Batches); Stamp(3); Stamp(4); Stamp(5);
            }
            else if ((e2 || e3) && row.Arm == 4)
            {
                Dispatch(5, (uint)fixture.Batches); Stamp(2);
                Dispatch(6, (uint)fixture.Batches); Stamp(3);
                Stamp(4); Stamp(5);
            }
            else
            {
            if (gpu) Dispatch(0, 1); Stamp(2);
            if (gpu) Dispatch(1, (uint)fixture.Groups); Stamp(3);
            if (gpu) Dispatch(2, 1); Stamp(4);
            if (gpu) Dispatch(3, (uint)fixture.Groups); Stamp(5);
            if (gpu && row.Arm != 3) Dispatch(4, 1);
            }
            if (gpu)
            {
                Change(_references, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE);
                Change(_arguments, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_INDIRECT_ARGUMENT); Change(_status, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_INDIRECT_ARGUMENT);
            }
            Stamp(6); Draw(row.Arm); Stamp(7);
            Change(_color, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE); Change(_depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE);
            IndirectCopyTexture(_commands, _color, _pixels, _colorFootprint); IndirectCopyTexture(_commands, _depth, _pixels, _depthFootprint);
            if (gpu)
            {
                Change(_references, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE); Change(_arguments, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE); Change(_status, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE);
                _commands->CopyBufferRegion(_diagnostics, 0, _references, 0, (ulong)_referenceBytes);
                _commands->CopyBufferRegion(_diagnostics, (ulong)_referenceBytes, _arguments, 0, (ulong)_argumentBytes);
                _commands->CopyBufferRegion(_diagnostics, (ulong)(_referenceBytes + _argumentBytes), _status, 0, (ulong)_statusBytes);
                Change(_scratch, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE);
                _commands->CopyBufferRegion(_diagnostics, (ulong)(_referenceBytes + _argumentBytes + _statusBytes), _scratch, 0, (ulong)_scratchBytes);
            }
            Stamp(8); _commands->ResolveQueryData(_queries, D3D12_QUERY_TYPE.D3D12_QUERY_TYPE_TIMESTAMP, 0, E1Queries, _queryResults, 0);
            Check(_commands->Close(), "E1 record close"); row.Recorded = Stopwatch.GetTimestamp();
            Submit(ref row);
            if (gpu) ValidateReadback((e2 || e3) && row.Arm == 4, row.InitializedOutputBytes > 0, e3 && row.Arm == 5); ReadQueries(ref row);
            var image = _image; void* mapped = null; var range = new D3D12_RANGE { End = (nuint)_pixelBytes };
            Check(_pixels->Map(0, &range, &mapped), "E1 retired pixels");
            try
            {
                for (var y = 0; y < E1Size; y++) for (var x = 0; x < E1Size; x++)
                {
                    var at = (y * E1Size + x) * 8;
                    new ReadOnlySpan<byte>((byte*)mapped + _colorFootprint.Offset + (ulong)y * _colorFootprint.Footprint.RowPitch + (ulong)x * 4, 4).CopyTo(image.AsSpan(at, 4));
                    new ReadOnlySpan<byte>((byte*)mapped + _depthFootprint.Offset + (ulong)y * _depthFootprint.Footprint.RowPitch + (ulong)x * 4, 4).CopyTo(image.AsSpan(at + 4, 4));
                }
            }
            finally { var empty = new D3D12_RANGE(); _pixels->Unmap(0, &empty); }
            row.Readback = Stopwatch.GetTimestamp(); return image;
        }

        private int PrepareOutputs(bool poison)
        {
            if (!poison && !_outputsInitialized)
                throw new InvalidOperationException("E1 cannot reuse uninitialized output resources.");
            var bytes = 0;
            Prepare(_references, _referenceBytes); Prepare(_arguments, _argumentBytes);
            Prepare(_status, _statusBytes); Prepare(_scratch, _scratchBytes);
            _outputsInitialized = true;
            return bytes;

            void Prepare(ID3D12Resource* resource, int length)
            {
                if (poison)
                {
                    Change(resource, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
                    _commands->CopyBufferRegion(resource, 0, _upload, (ulong)_seed, (ulong)length);
                    bytes = checked(bytes + length);
                }
                Change(resource, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
            }
        }

        private void Dispatch(int pipeline, uint groups)
        {
            if (groups is 0 or > 192) throw new InvalidOperationException("E1 dispatch group admission failed.");
            _commands->SetPipelineState((ID3D12PipelineState*)_pipelines[pipeline]); _commands->Dispatch(groups, 1, 1);
            IndirectUavBarrier(_commands, _scratch); IndirectUavBarrier(_commands, _references); IndirectUavBarrier(_commands, _arguments); IndirectUavBarrier(_commands, _status);
        }

        private void Draw(int arm)
        {
            Change(_color, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET); Change(_depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);
            float* clear = stackalloc float[4] { 0, 0, 0, 1 }; _commands->ClearRenderTargetView(_rtv, clear, 0, null); _commands->ClearDepthStencilView(_dsv, D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_DEPTH, 1, 0, 0, null);
            var rtv = _rtv; var dsv = _dsv; _commands->OMSetRenderTargets(1, &rtv, false, &dsv);
            var view = new D3D12_VIEWPORT { Width = E1Size, Height = E1Size, MaxDepth = 1 }; RECT rect = new() { right = E1Size, bottom = E1Size };
            _commands->RSSetViewports(1, &view); _commands->RSSetScissorRects(1, &rect); _commands->SetPipelineState(_graphics); _commands->SetGraphicsRootSignature(_graphicsRoot);
            _commands->SetGraphicsRootShaderResourceView(0, _scene->GetGPUVirtualAddress()); _commands->SetGraphicsRootShaderResourceView(1, arm < 2 ? _upload->GetGPUVirtualAddress() + (ulong)_cpuRefs : _references->GetGPUVirtualAddress());
            _commands->SetGraphicsRoot32BitConstant(2, BitConverter.SingleToUInt32Bits(fixture.Camera), 0);
            Assert.IsNotNull(owner.ActiveMeshGeometry); var geometry = owner.ActiveMeshGeometry.Resource;
            var vertices = new D3D12_VERTEX_BUFFER_VIEW { BufferLocation = geometry->GetGPUVirtualAddress(), SizeInBytes = (uint)mesh.Positions.Length * 16, StrideInBytes = 16 };
            var indices = new D3D12_INDEX_BUFFER_VIEW { BufferLocation = geometry->GetGPUVirtualAddress(), SizeInBytes = (uint)fixture.PackedBytes, Format = DXGI_FORMAT.DXGI_FORMAT_R16_UINT };
            _commands->IASetVertexBuffers(0, 1, &vertices); _commands->IASetIndexBuffer(&indices); _commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
            for (var batch = 0; batch < fixture.Batches; batch++)
            {
                _commands->SetGraphicsRoot32BitConstant(3, (uint)batch + 1, 0);
                _commands->SetGraphicsRoot32BitConstant(3, (uint)(batch * fixture.PerBatch), 1);
                if (arm < 2) _commands->DrawIndexedInstanced((uint)mesh.Indices.Length, fixture.Counts[batch], (uint)fixture.VertexCount * 8, 0, 0);
                else _commands->ExecuteIndirect(_signature, 1, _arguments, (ulong)batch * 20, _status, (ulong)batch * 16 + 12);
            }
        }

        private void ValidateReadback(bool binLocal = false, bool poisoned = false, bool chunkStaged = false)
        {
            void* mapped = null; var range = new D3D12_RANGE { End = (nuint)(_referenceBytes + _argumentBytes + _statusBytes + _scratchBytes) };
            Check(_diagnostics->Map(0, &range, &mapped), "E1 retired reference/argument/count proof");
            try
            {
                var bytes = new ReadOnlySpan<byte>(mapped, (int)range.End);
                foreach (var guard in new[] { (fixture.Count * 8, _referenceBytes), (_referenceBytes + fixture.Batches * 20, _referenceBytes + _argumentBytes),
                    (_referenceBytes + _argumentBytes + fixture.Batches * 16, _referenceBytes + _argumentBytes + _statusBytes),
                    (_referenceBytes + _argumentBytes + _statusBytes + _scratchBytes - 64, bytes.Length) })
                    for (var at = guard.Item1; at < guard.Item2; at += 4) Assert.AreEqual(Sentinel, IndirectWord(bytes, at));
                if (binLocal) ValidateE2Scratch(bytes, fixture.Count, fixture.Batches, poisoned);
                if (chunkStaged) ValidateE3Scratch(bytes, poisoned);
                for (var batch = 0; batch < fixture.Batches; batch++)
                {
                    var at = _referenceBytes + _argumentBytes + batch * 16;
                    var capacity = fixture.FaultBatch == batch ? fixture.CapacityPerBatch : (uint)fixture.PerBatch;
                    var malformed = chunkStaged && E3Malformed != 0 && batch == 0;
                    var full = malformed || fixture.FaultBatch == batch && fixture.Saturated != 0 || fixture.Counts[batch] > capacity;
                    var selected = full ? (uint)fixture.PerBatch : fixture.Counts[batch];
                    Assert.AreEqual(malformed || fixture.FaultBatch == batch && fixture.Saturated != 0 ? uint.MaxValue : fixture.Counts[batch], IndirectWord(bytes, at));
                    Assert.AreEqual(full ? 1u : 0u, IndirectWord(bytes, at + 4)); Assert.AreEqual(selected, IndirectWord(bytes, at + 8));
                    Assert.AreEqual(selected == 0 ? 0u : 1u, IndirectWord(bytes, at + 12));
                    var args = _referenceBytes + batch * 20; Assert.AreEqual((uint)mesh.Indices.Length, IndirectWord(bytes, args)); Assert.AreEqual(selected, IndirectWord(bytes, args + 4));
                    Assert.AreEqual((uint)fixture.VertexCount * 8, IndirectWord(bytes, args + 8)); Assert.AreEqual(0u, IndirectWord(bytes, args + 12)); Assert.AreEqual(0u, IndirectWord(bytes, args + 16));
                    for (var rank = 0; rank < selected; rank++)
                    {
                        var index = batch * fixture.PerBatch + rank;
                        var expected = full ? (1UL << 32) | (uint)index : fixture.Oracle[index];
                        Assert.AreEqual(expected, BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice(index * 8, 8)), "E1 stable reference/order/generation mismatch.");
                    }
                }
            }
            finally { var empty = new D3D12_RANGE(); _diagnostics->Unmap(0, &empty); }
        }

        private void ReadQueries(ref E1Sample row)
        {
            void* data = null; var range = new D3D12_RANGE { End = E1Queries * 8 }; Check(_queryResults->Map(0, &range, &data), "E1 retired query proof");
            try
            {
                var values = new ReadOnlySpan<ulong>(data, E1Queries);
                for (var at = 1; at < values.Length; at++) Assert.IsGreaterThanOrEqualTo(values[at - 1], values[at], "E1 backward GPU timestamps cannot be timing evidence.");
                row.G0 = values[0]; row.G1 = values[1]; row.G2 = values[2]; row.G3 = values[3]; row.G4 = values[4]; row.G5 = values[5]; row.G6 = values[6]; row.G7 = values[7]; row.G8 = values[8];
            }
            finally { var empty = new D3D12_RANGE(); _queryResults->Unmap(0, &empty); }
        }

        public void Dispose()
        {
            if (_disposed) return; _disposed = true; _native.Reverse(); var custody = new Custody(owner, _wake, _native.ToArray());
            if (!custody.CanSettle) { lock (AdmissionGate) { _quarantine = custody; } return; }
            IndirectDebugGroups? groups = null;
            try { groups = ReadIndirectDebugGroups(owner); }
            finally
            {
                try { custody.Settle(); }
                finally
                {
                    if (owner.FinalDebugSummary is { } summary) evidence($"E1 final warnings={summary.Warnings} errors={summary.Errors} corruption={summary.Corruption} discarded={summary.Discarded} liveChildren={summary.LiveChildObjects}");
                    WriteIndirectDebugGroups(groups, owner.FinalDebugSummary, evidence);
                }
            }
            if (clock.Elapsed >= TimeSpan.FromMinutes(10) || DateTimeOffset.UtcNow >= deadline) throw new InvalidOperationException("E1 host/cleanup deadline exceeded.");
        }
    }

    private static ID3D12RootSignature* E1Root(ID3D12Device* device)
    {
        D3D12_ROOT_PARAMETER* p = stackalloc D3D12_ROOT_PARAMETER[7];
        for (uint at = 0; at < 2; at++) p[at] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV, Descriptor = new() { ShaderRegister = at } };
        for (uint at = 2; at < 6; at++) p[at] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_UAV, Descriptor = new() { ShaderRegister = at - 2 } };
        p[6] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS, Constants = new() { Num32BitValues = 14 } };
        var desc = new D3D12_ROOT_SIGNATURE_DESC { NumParameters = 7, pParameters = p }; ID3DBlob* bytes = null; ID3D12RootSignature* root = null;
        try { Check(SerializeRootSignature(&desc, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1, &bytes, null), "E1 root serialization"); Check(device->CreateRootSignature(0, bytes->GetBufferPointer(), bytes->GetBufferSize(), __uuidof<ID3D12RootSignature>(), (void**)&root), "E1 compute root"); return root; }
        finally { Release(bytes); }
    }

    private static ID3D12RootSignature* E1GraphicsRoot(ID3D12Device* device)
    {
        D3D12_ROOT_PARAMETER* p = stackalloc D3D12_ROOT_PARAMETER[4];
        for (uint at = 0; at < 2; at++) p[at] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV, Descriptor = new() { ShaderRegister = at } };
        for (uint at = 2; at < 4; at++) p[at] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS, Constants = new() { ShaderRegister = at - 2, Num32BitValues = at == 3 ? 2u : 1u } };
        var desc = new D3D12_ROOT_SIGNATURE_DESC { NumParameters = 4, pParameters = p, Flags = D3D12_ROOT_SIGNATURE_FLAGS.D3D12_ROOT_SIGNATURE_FLAG_ALLOW_INPUT_ASSEMBLER_INPUT_LAYOUT }; ID3DBlob* bytes = null; ID3D12RootSignature* root = null;
        try { Check(SerializeRootSignature(&desc, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1, &bytes, null), "E1 graphics root serialization"); Check(device->CreateRootSignature(0, bytes->GetBufferPointer(), bytes->GetBufferSize(), __uuidof<ID3D12RootSignature>(), (void**)&root), "E1 graphics root"); return root; }
        finally { Release(bytes); }
    }

    private const string E1Graphics = """
        ByteAddressBuffer scene : register(t0);
        ByteAddressBuffer refs : register(t1);
        cbuffer Camera : register(b0) { float cameraX; };
        cbuffer Material : register(b1) { uint materialKey; uint referenceBase; };
        struct Vertex { float4 position:SV_Position; nointerpolation float4 color:COLOR0; };
        Vertex vsMain(float3 position:POSITION,uint instance:SV_InstanceID) {
            Vertex v; v.position=float4(2,2,2,1);v.color=0;
            uint count=scene.Load(20); if(referenceBase>=count || instance>=count-referenceBase)return v;
            uint2 reference=refs.Load2((referenceBase+instance)*8);uint slot=reference.x;if(slot>=count || reference.y!=1)return v;
            uint transform=32+count*160+slot*48;
            float3 translated=float3(dot(float4(position,1),asfloat(scene.Load4(transform))),dot(float4(position,1),asfloat(scene.Load4(transform+16))),dot(float4(position,1),asfloat(scene.Load4(transform+32))));
            v.position=float4(translated-float3(cameraX,0,0),1);
            uint material=scene.Load(32+slot*64+16);if(material!=materialKey)return v;
            uint key=material-1;v.color=float4(((key&3)+1)/4.0,(((key>>2)&3)+1)/4.0,(((key>>4)&3)+1)/4.0,1);return v;
        }
        float4 psMain(Vertex v):SV_Target {return v.color;}
        """;

    private const string E1Compute = """
        ByteAddressBuffer scene:register(t0);ByteAddressBuffer fallback:register(t1);
        RWByteAddressBuffer scratch:register(u0);RWByteAddressBuffer refs:register(u1);
        RWByteAddressBuffer args:register(u2);RWByteAddressBuffer status:register(u3);
        cbuffer Limits:register(b0) {uint active;uint perBatch;uint groupsPerBatch;uint groups;uint boundsAt;uint transformsAt;uint hierarchyAt;uint revision;uint cameraBits;uint indices;uint capacity;uint faultBatch;uint saturated;uint fused;};
        groupshared uint scan[256];
        uint totalsAt(){return active*4;}uint prefixAt(){return totalsAt()+192*4;}uint coarseAt(){return prefixAt()+192*4;}
        bool valid(uint slot){uint changed=scene.Load(80+slot*64);return scene.Load(32+slot*64)==slot+1 && scene.Load(36+slot*64)==1 && changed!=0 && changed<=revision;}
        bool safe(uint slot){float4 b=asfloat(scene.Load4(boundsAt+slot*32));return valid(slot)&&all(isfinite(b))&&b.w>=0;}
        bool leaf(uint slot) {
            float4 b=asfloat(scene.Load4(boundsAt+slot*32));b.x-=asfloat(cameraBits);
            if(!valid(slot)||!all(isfinite(b))||b.w<0)return true;
            return all(abs(b.xy)<=1+b.w)&&b.z>=-b.w&&b.z<=1+b.w;
        }
        [numthreads(128,1,1)]void hierarchy(uint lane:SV_GroupIndex) {
            uint nodes=(active+255)/256;if(lane>=nodes)return;
            float3 p=asfloat(scene.Load3(hierarchyAt+lane*64));p.x-=asfloat(cameraBits);float3 e=asfloat(scene.Load3(hierarchyAt+lane*64+16));
            bool keep=!all(isfinite(p))||!all(isfinite(e))||any(e<0)||all(abs(p.xy)<=1+e.xy)&&p.z>=-e.z&&p.z<=1+e.z;
            for(uint slot=lane*256;!keep && slot<min(active,(lane+1)*256);slot++)if(!safe(slot))keep=true;
            scratch.Store(coarseAt()+lane*4,keep?1:0);
        }
        [numthreads(128,1,1)]void localScan(uint lane:SV_GroupIndex,uint3 group:SV_GroupID) {
            uint batch=group.x/groupsPerBatch;uint start=batch*perBatch;uint slot=start+(group.x%groupsPerBatch)*128+lane;
            bool live=slot<start+perBatch;uint keep=0;if(live)if(scratch.Load(coarseAt()+(slot/256)*4)!=0 && leaf(slot))keep=1;
            scan[lane]=keep;GroupMemoryBarrierWithGroupSync();
            for(uint step=1;step<128;step<<=1){uint add=lane>=step?scan[lane-step]:0;GroupMemoryBarrierWithGroupSync();scan[lane]+=add;GroupMemoryBarrierWithGroupSync();}
            if(live)scratch.Store(slot*4,keep!=0?scan[lane]-1:0xffffffff);
            if(lane==127)scratch.Store(totalsAt()+group.x*4,scan[lane]);
        }
        [numthreads(256,1,1)]void groupPrefix(uint lane:SV_GroupIndex) {
            uint batch=lane/groupsPerBatch;uint value=lane<groups?scratch.Load(totalsAt()+lane*4):0;
            scan[lane]=value;GroupMemoryBarrierWithGroupSync();
            for(uint step=1;step<256;step<<=1){uint add=lane>=step && (lane-step)/groupsPerBatch==batch?scan[lane-step]:0;GroupMemoryBarrierWithGroupSync();scan[lane]+=add;GroupMemoryBarrierWithGroupSync();}
            if(lane>=groups)return;scratch.Store(prefixAt()+lane*4,scan[lane]-value);
            if(lane%groupsPerBatch==groupsPerBatch-1){uint total=scan[lane];bool full=total>(batch==faultBatch?capacity:perBatch)||(batch==faultBatch&&saturated!=0);uint selected=full?perBatch:total;status.Store4(batch*16,uint4(batch==faultBatch&&saturated!=0?0xffffffff:total,full?1:0,selected,selected!=0?1:0));}
        }
        void arguments(uint batch){uint count=status.Load(batch*16+8);uint geometry=32+active*96;args.Store4(batch*20,uint4(indices,count,scene.Load(geometry+32),0));args.Store(batch*20+16,0);}
        [numthreads(128,1,1)]void scatter(uint lane:SV_GroupIndex,uint3 group:SV_GroupID) {
            uint batch=group.x/groupsPerBatch;uint start=batch*perBatch;uint slot=start+(group.x%groupsPerBatch)*128+lane;
            if(slot<start+perBatch){bool full=status.Load(batch*16+4)!=0;uint rank=scratch.Load(slot*4);if(full)refs.Store2(slot*8,fallback.Load2(slot*8));else if(rank!=0xffffffff){uint destination=start+scratch.Load(prefixAt()+group.x*4)+rank;if(destination<start+perBatch)refs.Store2(destination*8,uint2(slot,1));}}
            if(fused!=0&&lane==0&&group.x%groupsPerBatch==0)arguments(batch);
        }
        [numthreads(64,1,1)]void selectArguments(uint lane:SV_GroupIndex){if(lane<active/perBatch)arguments(lane);}
        """;
}
