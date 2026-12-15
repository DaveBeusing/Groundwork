using System.Globalization;
using System.Reflection;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12.Tests;

// Isolated native implementation only. Entry requires a separately reviewed exact admission/window.
public sealed unsafe partial class NativeSceneE0Tests
{
    private const string E2ProfileHash = "54E804844C8491A4D11A83296F8C3017233F373624B7E1D4D194DEF8C3E2FD87";
    private const ulong E2BlobCpuReservation = 4UL * 1024 * 1024;
    private const nuint E2SingleBlobLimit = 1024 * 1024;
    private static bool _e2WarpAttempted, _e2HardwareAttempted;
    private static readonly int[] E2NativeArms = [0, 2, 3, 4];

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void WarpE2BinLocalSelectionAndFallbackAreValid() => RunE2Native(warp: true, full: false, TestContext.WriteLine);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void HardwareE2BinLocalExploratoryTimings() => RunE2Native(warp: false, full: true, TestContext.WriteLine);

    private static int E2Arm(int scheduleArm) => scheduleArm switch
    {
        0 => 0, 1 => 2, 2 => 3, 3 => 4,
        _ => throw new InvalidOperationException("E2 admits only A/C/D/E in the original four-position schedule.")
    };
    private static ulong E2CpuCharge(E1Fixture fixture) => checked(
        E1CpuReservation(fixture.Bytes, fixture.Count, fixture.Batches) + E2BlobCpuReservation);
    private static Action<string> E2Evidence(Action<string> writer) => line => writer(line.Replace("E1 ", "E2 ", StringComparison.Ordinal)
        .Replace("experiment=output-reuse-v2", "experiment=e2-bin-local-v1", StringComparison.Ordinal));
    private static void E2RequireReserve(DateTimeOffset deadline)
    {
        if ((deadline - DateTimeOffset.UtcNow).TotalSeconds < 235)
            throw new InvalidOperationException("E2 needs the complete 235-second remaining admission reserve after preparation.");
    }

    private static void RunE2Native(bool warp, bool full, Action<string> evidence)
    {
        var window = Environment.GetEnvironmentVariable("GROUNDWORK_E2_NATIVE_WINDOW");
        var deadlineText = Environment.GetEnvironmentVariable("GROUNDWORK_E2_NATIVE_DEADLINE_UTC");
        if (string.IsNullOrWhiteSpace(window) ||
            Environment.GetEnvironmentVariable("GROUNDWORK_E2_NATIVE_PROFILE_SHA256") != E2ProfileHash)
            Assert.Inconclusive("E2 requires its separate approved profile, source/CI reviews and coordinated exact native window.");
        if (window!.Length > 256 || !DateTimeOffset.TryParseExact(deadlineText, "yyyy-MM-dd'T'HH:mm:ss'Z'",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var deadline) ||
            deadline > DateTimeOffset.UtcNow.AddMinutes(10))
            throw new InvalidOperationException("E2 requires one bounded absolute UTC window of at most ten minutes.");
        E2RequireReserve(deadline);
        var tests = InstanceHash(typeof(NativeSceneE0Tests).Assembly.Location);
        var engine = InstanceHash(typeof(GpuDevice).Assembly.Location);
        if (Environment.GetEnvironmentVariable("GROUNDWORK_E2_EXPECTED_TEST_SHA256") != tests ||
            Environment.GetEnvironmentVariable("GROUNDWORK_E2_EXPECTED_ENGINE_SHA256") != engine)
            throw new InvalidOperationException("E2 execution must bind the exact separately reviewed test and engine binaries.");
        lock (AdmissionGate)
        {
            if (_running || (warp ? _e2WarpAttempted : _e2HardwareAttempted))
                throw new InvalidOperationException("E2 denies overlapping admission and in-process invocation retry.");
            if (_quarantine is { } held)
            {
                if (!held.CanSettle) throw new InvalidOperationException("E2 denied by unresolved existing custody.");
                _quarantine = null; held.Settle();
            }
            if (warp) _e2WarpAttempted = true; else _e2HardwareAttempted = true;
            _running = true;
        }
        try
        {
            evidence($"E2 profile={E2ProfileHash} dataset=e2-bin-local-v1 arms=A,C,D,E; count=24576 bins=16 patch/all; caller-aligned-resource-ceiling=67108864 cpu-staging-ceiling=33554432; no production/default activation; exact source={typeof(NativeSceneE0Tests).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion} tests={tests} engine={engine}");
            RunE1Owned(warp, full, 24576, 16, "patch", "all", deadline, evidence, e2: true);
        }
        finally { lock (AdmissionGate) { _running = false; } }
    }

    [TestMethod]
    public void E2NativeProfileContractsKeepE1ScheduleAndCeilings()
    {
        CollectionAssert.AreEqual(E2NativeArms, Enumerable.Range(0, 4).Select(E2Arm).ToArray());
        Assert.ThrowsExactly<InvalidOperationException>(() => E2Arm(4));
        Assert.AreEqual(32, E1Schedule(false).Count() + 24);
        Assert.AreEqual(304, E1Schedule(true).Count() + 24);
        Assert.AreEqual(346, E1Schedule(false).Count() + E1Schedule(true).Count() + 24 * 2 + 5 * 2);
        foreach (var arm in E2NativeArms)
            Assert.AreEqual(64, E1Schedule(true).Count(row => row.Phase == 1 && E2Arm(row.Arm) == arm));
        var fixture = new E1Fixture(24576, 16);
        E1AdmitCpu(E2CpuCharge(fixture));
        Assert.AreEqual(E1CpuReservation(fixture.Bytes, fixture.Count, fixture.Batches) + E2BlobCpuReservation, E2CpuCharge(fixture));
        Assert.IsLessThanOrEqualTo(E1CpuLimit, E2CpuCharge(fixture));
        // 64 provisional bin records fit the old totals/prefix storage, with no scratch expansion.
        Assert.IsLessThanOrEqualTo(192 * 8, 64 * 16);
    }

    private sealed partial class E1Context
    {
        private void InitializeE2Pipelines(GpuDevice gpu, E1Fixture model, Action<string> write)
        {
            E1AdmitCpu(E2CpuCharge(model)); // Fixed staging reserve checked before compiler/cache calls.
            ulong shaderBytes = 0, cachedBytes = 0;
            var entries = new[] { "binLocal", "finalizeBins" };
            for (var index = 0; index < entries.Length; index++)
            {
                ID3DBlob* shader = null; ID3DBlob* cached = null;
                try
                {
                    shader = CompileIndirect(E2Compute, entries[index], "cs_5_1");
                    var size = shader->GetBufferSize();
                    if (size == 0 || size > E2SingleBlobLimit) throw new InvalidOperationException("E2 shader blob exceeds precharged staging allowance.");
                    shaderBytes = checked(shaderBytes + (ulong)size);
                    var desc = new D3D12_COMPUTE_PIPELINE_STATE_DESC { pRootSignature = _computeRoot,
                        CS = new() { pShaderBytecode = shader->GetBufferPointer(), BytecodeLength = size } };
                    ID3D12PipelineState* pipeline = null;
                    Check(gpu.Device->CreateComputePipelineState(&desc, __uuidof<ID3D12PipelineState>(), (void**)&pipeline), "E2 isolated compute pipeline");
                    _pipelines[5 + index] = (nint)pipeline; _native.Add((nint)pipeline);
                    Check(pipeline->GetCachedBlob(&cached), "E2 measurable pipeline cache blob");
                    var cacheSize = cached->GetBufferSize();
                    if (cacheSize == 0 || cacheSize > E2SingleBlobLimit) throw new InvalidOperationException("E2 PSO cache blob exceeds precharged staging allowance.");
                    cachedBytes = checked(cachedBytes + (ulong)cacheSize);
                    write($"E2 addedPso={entries[index]} shaderBlobBytes={size} cachedPsoBlobBytes={cacheSize}; blobs released after preparation; privateDriverPsoBytes=unknown");
                }
                finally { if (cached != null) cached->Release(); if (shader != null) shader->Release(); }
            }
            write($"E2 addedPsoCount=2 measurableShaderBlobBytes={shaderBytes} measurablePsoCacheBlobBytes={cachedBytes} cpuExtraPrecharge={E2BlobCpuReservation} totalCpuPrecharge={E2CpuCharge(model)}; two additional pointer slots included; aligned caller GPU resource precharge unchanged; PSO/compiler/driver-private allocation sizes unknown and not asserted inside a physical cap");
        }

        private void ValidateE2Scratch(ReadOnlySpan<byte> bytes, int active, int batches, bool poisoned)
        {
            var scratchStart = _referenceBytes + _argumentBytes + _statusBytes;
            for (var batch = 0; batch < batches; batch++)
                for (var word = 0; word < 4; word++)
                    Assert.AreEqual(IndirectWord(bytes, _referenceBytes + _argumentBytes + batch * 16 + word * 4),
                        IndirectWord(bytes, scratchStart + active * 4 + batch * 16 + word * 4), "E2 immutable provisional/status mismatch.");
            if (!poisoned) return; // Other arms may have written these unused bytes in reused ordinary storage.
            for (var at = 0; at < active * 4; at += 4) Assert.AreEqual(Sentinel, IndirectWord(bytes, scratchStart + at));
            for (var at = active * 4 + batches * 16; at < _scratchBytes; at += 4)
                Assert.AreEqual(Sentinel, IndirectWord(bytes, scratchStart + at));
        }
    }
}
