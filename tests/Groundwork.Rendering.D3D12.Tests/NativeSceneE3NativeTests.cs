using System.Buffers.Binary;
using System.Globalization;
using System.Reflection;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12.Tests;

// Exact isolated F profile; implementation is not execution admission or production activation.
public sealed unsafe partial class NativeSceneE0Tests
{
    private const string E3ProfileHash = "97A9BCC563F290DFB4C2090DD25892A211B627738E474BBE719C337B367F48AE";
    private const ulong E3TotalBlobCpuReservation = 8UL * 1024 * 1024;
    private static bool _e3WarpAttempted, _e3HardwareAttempted;
    private static readonly int[] E3NativeArms = [0, 3, 4, 5];

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void WarpE3ChunkStagingSelectionAndFallbackAreValid() => RunE3Native(true, false, TestContext.WriteLine);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void HardwareE3ChunkStagingExploratoryTimings() => RunE3Native(false, true, TestContext.WriteLine);

    private static int E3Arm(int position) => position switch
    {
        0 => 0, 1 => 3, 2 => 4, 3 => 5,
        _ => throw new InvalidOperationException("F admits exactly A/D/E/F in the existing four-position schedule.")
    };
    private static ulong E3CpuCharge(E1Fixture fixture) => checked(E1CpuReservation(fixture.Bytes, fixture.Count, fixture.Batches) + E3TotalBlobCpuReservation);
    private static Action<string> E3Evidence(Action<string> writer) => line => writer(line.Replace("E1 ", "E3 ", StringComparison.Ordinal)
        .Replace("experiment=output-reuse-v2", "experiment=e3-chunk-staging-v1", StringComparison.Ordinal));
    private static void E3RequireReserve(DateTimeOffset deadline)
    {
        if ((deadline - DateTimeOffset.UtcNow).TotalSeconds < 235)
            throw new InvalidOperationException("F requires the full 235-second remaining native-entry reserve after preparation.");
    }
    private static DateTimeOffset E3Admission(string? window, string? profile, string? utc, string? expectedTests,
        string? expectedEngine, string tests, string engine, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(window) || window.Length > 256 || window.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('.' or '_' or '-')) || profile != E3ProfileHash)
            throw new InvalidOperationException("F needs its exact profile and bounded unique window identity; no E2 environment fallback.");
        if (!DateTimeOffset.TryParseExact(utc, "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var deadline) || deadline > now.AddMinutes(10) || deadline < now.AddSeconds(235))
            throw new InvalidOperationException("F needs strict UTC, full reserve and a window no longer than ten minutes.");
        if (expectedTests != tests || expectedEngine != engine)
            throw new InvalidOperationException("F must bind exact independently reviewed test and engine binaries.");
        return deadline;
    }
    private static void RunE3Native(bool warp, bool full, Action<string> evidence)
    {
        var window = Environment.GetEnvironmentVariable("GROUNDWORK_E3_NATIVE_WINDOW");
        if (string.IsNullOrWhiteSpace(window) || Environment.GetEnvironmentVariable("GROUNDWORK_E3_NATIVE_PROFILE_SHA256") != E3ProfileHash)
            Assert.Inconclusive("F requires its separate explicit profile grant, exact source/CI reviews and coordinated native admission.");
        var tests = InstanceHash(typeof(NativeSceneE0Tests).Assembly.Location); var engine = InstanceHash(typeof(GpuDevice).Assembly.Location);
        var deadline = E3Admission(window, Environment.GetEnvironmentVariable("GROUNDWORK_E3_NATIVE_PROFILE_SHA256"),
            Environment.GetEnvironmentVariable("GROUNDWORK_E3_NATIVE_DEADLINE_UTC"), Environment.GetEnvironmentVariable("GROUNDWORK_E3_EXPECTED_TEST_SHA256"),
            Environment.GetEnvironmentVariable("GROUNDWORK_E3_EXPECTED_ENGINE_SHA256"), tests, engine, DateTimeOffset.UtcNow);
        lock (AdmissionGate)
        {
            if (_running || (warp ? _e3WarpAttempted : _e3HardwareAttempted)) throw new InvalidOperationException("F denies overlap and in-process invocation retry.");
            if (_quarantine is { } held)
            {
                if (!held.CanSettle) throw new InvalidOperationException("F denied by unsettled existing custody.");
                _quarantine = null; held.Settle();
            }
            if (warp) _e3WarpAttempted = true; else _e3HardwareAttempted = true;
            _running = true;
        }
        try
        {
            evidence($"E3 profile={E3ProfileHash} dataset=e3-chunk-staging-v1 arms=A,D,E,F; count=24576 bins=16 patch/all; caller-aligned-resource-ceiling=67108864 cpu-staging-ceiling=33554432; no production/default activation; exact source={typeof(NativeSceneE0Tests).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion} tests={tests} engine={engine}");
            RunE1Owned(warp, full, 24576, 16, "patch", "all", deadline, evidence, e3: true);
        }
        finally { lock (AdmissionGate) { _running = false; } }
    }
    private static void E3Complete(Action<string> evidence, bool complete, int rows, int submits, ulong frequency) =>
        evidence($"E3 complete={complete} samples={rows} actualSubmissions={submits} gpuFrequency={frequency} cpuFrequency={System.Diagnostics.Stopwatch.Frequency}; experiment=e3-chunk-staging-v1; arms=A,D,E,F; F:G0..1=output-init,G1..2=chunk-stage+ordering,G2..3=chunk-finalize+ordering,G3..5=empty-marker-intervals; malformed-only G2..3 also includes owned four-byte injection; E retains E2 bin-local/finalize stages; D retains E1 hierarchy/local/prefix/scatter stages; G5..6=SRV/indirect-transitions,G6..7=draw,G7..8=readback; directly enclosing0..7 excludes readback; clocks separate, no summed quantiles or p99/production qualification");

    [TestMethod]
    public void E3NativeProfileContractsPreserveScheduleAdmissionAndCeilings()
    {
        CollectionAssert.AreEqual(E3NativeArms, Enumerable.Range(0, 4).Select(E3Arm).ToArray());
        Assert.ThrowsExactly<InvalidOperationException>(() => E3Arm(4));
        Assert.AreEqual(34, E1Schedule(false).Count() + 26); Assert.AreEqual(306, E1Schedule(true).Count() + 26);
        Assert.AreEqual(350, E1Schedule(false).Count() + E1Schedule(true).Count() + 26 * 2 + 5 * 2);
        foreach (var arm in E3NativeArms) Assert.AreEqual(64, E1Schedule(true).Count(row => row.Phase == 1 && E3Arm(row.Arm) == arm));
        for (var block = 0; block < 8; block++) foreach (var arm in E3NativeArms)
            Assert.AreEqual(8, E1Schedule(true).Count(row => row.Phase == 1 && row.Block == block && E3Arm(row.Arm) == arm));
        var f = new E1Fixture(24576, 16); Assert.AreEqual(29587744UL, E3CpuCharge(f)); E1AdmitCpu(E3CpuCharge(f));
        Assert.AreEqual(128, f.Batches * ((f.PerBatch + 191) / 192)); Assert.AreEqual(768, f.Batches * 16 + 128 * 4);
        var now = new DateTimeOffset(2026, 12, 15, 0, 0, 0, TimeSpan.Zero); const string end = "2026-12-15T00:05:00Z";
        Assert.AreEqual(now.AddMinutes(5), E3Admission("f-window", E3ProfileHash, end, "tests", "engine", "tests", "engine", now));
        foreach (var bad in new[] { (string?)null, "", "bad\nwindow", new string('x', 257) })
            Assert.ThrowsExactly<InvalidOperationException>(() => E3Admission(bad, E3ProfileHash, end, "tests", "engine", "tests", "engine", now));
        foreach (var bad in new[] { "2026-12-15T00:03:54Z", "2026-12-15T00:10:01Z", "2026-12-15T00:05:00+00:00", "2026-12-15T00:05:00.0Z", "invalid" })
            Assert.ThrowsExactly<InvalidOperationException>(() => E3Admission("f-window", E3ProfileHash, bad, "tests", "engine", "tests", "engine", now));
        Assert.ThrowsExactly<InvalidOperationException>(() => E3Admission("f-window", E2ProfileHash, end, "tests", "engine", "tests", "engine", now));
        Assert.ThrowsExactly<InvalidOperationException>(() => E3Admission("f-window", E3ProfileHash, end, "wrong", "engine", "tests", "engine", now));
        Assert.ThrowsExactly<InvalidOperationException>(() => E3Admission("f-window", E3ProfileHash, end, "tests", "wrong", "tests", "engine", now));
    }

    private sealed partial class E1Context
    {
        internal int E3Malformed { get; set; }
        private void InitializeE3Pipelines(GpuDevice gpu, E1Fixture model, Action<string> write)
        {
            E1AdmitCpu(E3CpuCharge(model));
            ulong shaderBytes = 0, cachedBytes = 0; var source = E3Shader(); var entries = new[] { "stageChunks", "finalizeChunks" };
            for (var index = 0; index < entries.Length; index++)
            {
                ID3DBlob* shader = null; ID3DBlob* cached = null;
                try
                {
                    shader = CompileIndirect(source, entries[index], "cs_5_1"); var size = shader->GetBufferSize();
                    if (size == 0 || size > E2SingleBlobLimit) throw new InvalidOperationException("F shader exceeds precharged per-blob allowance.");
                    shaderBytes = checked(shaderBytes + (ulong)size);
                    var desc = new D3D12_COMPUTE_PIPELINE_STATE_DESC { pRootSignature = _computeRoot, CS = new() { pShaderBytecode = shader->GetBufferPointer(), BytecodeLength = size } };
                    ID3D12PipelineState* pipeline = null;
                    Check(gpu.Device->CreateComputePipelineState(&desc, __uuidof<ID3D12PipelineState>(), (void**)&pipeline), "F isolated compute pipeline");
                    _pipelines[7 + index] = (nint)pipeline; _native.Add((nint)pipeline);
                    Check(pipeline->GetCachedBlob(&cached), "F measurable pipeline cache blob"); var cacheSize = cached->GetBufferSize();
                    if (cacheSize == 0 || cacheSize > E2SingleBlobLimit) throw new InvalidOperationException("F cache exceeds precharged per-blob allowance.");
                    cachedBytes = checked(cachedBytes + (ulong)cacheSize);
                    write($"E3 addedPso={entries[index]} shaderBlobBytes={size} cachedPsoBlobBytes={cacheSize}; blobs released after preparation; privateDriverPsoBytes=unknown");
                }
                finally { if (cached != null) cached->Release(); if (shader != null) shader->Release(); }
            }
            write($"E3 addedPsoCount=2 totalComputePsoCount=9 measurableShaderBlobBytes={shaderBytes} measurablePsoCacheBlobBytes={cachedBytes} cpuTotalExtraPrecharge={E3TotalBlobCpuReservation} totalCpuPrecharge={E3CpuCharge(model)}; prior E2 addedPso/precharge lines describe its component, not the total; total allowance admitted before ALL compiler/cache calls; aligned caller GPU resource charge unchanged; allocation-before-inspection/compiler/driver-private/system bytes unmeasured, not physical caps");
        }
        private void InjectE3Malformed(E1Sample row)
        {
            if (E3Malformed == 0) return;
            if (row.Arm != 5 || row.Phase != 7 || E3Malformed is not (1 or 2) || row.Block != -7 - E3Malformed || _publication != 1 ||
                fixture.Camera != 0 || fixture.Counts[0] == 0 || fixture.FaultBatch != uint.MaxValue || fixture.Saturated != 0)
                throw new InvalidOperationException("F malformed injection is restricted to its two initial all-visible controls.");
            if (_seed < 0 || _seed > _uploadBytes - 4 || BinaryPrimitives.ReadUInt32LittleEndian(new ReadOnlySpan<byte>(_mapped + _seed, 4)) != Sentinel)
                throw new InvalidOperationException("F poison source must be the existing owned initialized four-byte output seed.");
            var destination = E3Malformed == 1 ? fixture.Count * 4 + fixture.Batches * 16 : 0;
            if (destination < 0 || destination > _scratchBytes - 4) throw new InvalidOperationException("F poison destination outside existing Scratch.");
            Change(_scratch, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            _commands->CopyBufferRegion(_scratch, (ulong)destination, _upload, (ulong)_seed, 4);
            Change(_scratch, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
            IndirectUavBarrier(_commands, _scratch);
            evidence($"E3 malformedPayload={E3Malformed} attempt={row.Attempt} arm=5 phase=7 block={row.Block} injectedBytes=4 expectedBin0CountMarker=4294967295 expectedBin0FullFallback=True; same command list and existing poison upload");
        }
        private void ValidateE3Scratch(ReadOnlySpan<byte> bytes, bool poisoned)
        {
            var start = _referenceBytes + _argumentBytes + _statusBytes; var chunks = (fixture.PerBatch + 191) / 192;
            var countsAt = fixture.Count * 4 + fixture.Batches * 16;
            for (var bin = 0; bin < fixture.Batches; bin++)
            {
                for (var word = 0; word < 4; word++) Assert.AreEqual(IndirectWord(bytes, _referenceBytes + _argumentBytes + bin * 16 + word * 4),
                    IndirectWord(bytes, start + fixture.Count * 4 + bin * 16 + word * 4), "F provisional/status mismatch.");
                for (var chunk = 0; chunk < chunks; chunk++)
                {
                    var first = bin * fixture.PerBatch + chunk * 192; var cap = Math.Min(192, (bin + 1) * fixture.PerBatch - first);
                    var p0 = first / 256; var p1 = (first + cap - 1) / 256; var keep0 = E2Parent(fixture, p0); var keep1 = p1 != p0 && E2Parent(fixture, p1); uint count = 0;
                    for (var slot = first; slot < first + cap; slot++) if ((slot / 256 == p0 ? keep0 : keep1) && fixture.Visible(slot))
                    {
                        var expected = E3Malformed == 2 && bin == 0 && chunk == 0 && count == 0 ? Sentinel : (uint)slot;
                        Assert.AreEqual(expected, IndirectWord(bytes, start + (first + (int)count) * 4), "F staged ID mutated or differs from predicate."); count++;
                    }
                    Assert.AreEqual(E3Malformed == 1 && bin == 0 && chunk == 0 ? Sentinel : count,
                        IndirectWord(bytes, start + countsAt + (bin * chunks + chunk) * 4), "F immutable chunk count mismatch.");
                    if (poisoned) for (var rank = (int)count; rank < cap; rank++) Assert.AreEqual(Sentinel, IndirectWord(bytes, start + (first + rank) * 4));
                }
                if (poisoned)
                {
                    var selected = IndirectWord(bytes, _referenceBytes + _argumentBytes + bin * 16 + 8);
                    for (var rank = (int)selected; rank < fixture.PerBatch; rank++) Assert.AreEqual(((ulong)Sentinel << 32) | Sentinel,
                        BinaryPrimitives.ReadUInt64LittleEndian(bytes.Slice((bin * fixture.PerBatch + rank) * 8, 8)), "F unused refs changed.");
                }
            }
            if (poisoned) for (var at = countsAt + fixture.Batches * chunks * 4; at < _scratchBytes; at += 4)
                Assert.AreEqual(Sentinel, IndirectWord(bytes, start + at));
        }
    }
}

