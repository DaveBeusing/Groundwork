using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropMeasurementNativeTests
{
    [TestMethod]
    public void WarpMeasurementsPreservePixelsAndRetireCoherentBoundedSamples()
    {
        var baseline = Render(false);
        var instrumented = Render(true);
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                Assert.IsTrue(baseline.ColorAt(x, y).SequenceEqual(instrumented.ColorAt(x, y)));
                Assert.AreEqual(baseline.DepthAt(x, y), instrumented.DepthAt(x, y));
            }
    }

    [TestMethod]
    public void WarpAllocationTraceMatchesRetiredWholeScopesAndPreservesPixels()
    {
        const string variable = "GROUNDWORK_PROP_ALLOCATION_TRACE";
        var inherited = Environment.GetEnvironmentVariable(variable);
        var directory = Path.Combine(Path.GetTempPath(), "groundwork-prop-native-trace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "owner-trace.jsonl");
        Console.WriteLine("PROP ALLOCATION NATIVE EVIDENCE directory=" + directory);
        try
        {
            Environment.SetEnvironmentVariable(variable, null);
            var baselineSamples = new List<D3D12PropMeasurement>();
            var baselineDiagnostics = new List<D3D12DebugMessages>();
            var baseline = Render(true, baselineSamples, baselineDiagnostics);
            Environment.SetEnvironmentVariable(variable, path);
            var samples = new List<D3D12PropMeasurement>();
            var diagnostics = new List<D3D12DebugMessages>();
            var instrumented = Render(true, samples, diagnostics);
            // Render returns only after GPU retirement and renderer disposal/export.
            for (var y = 0; y < 64; y++)
                for (var x = 0; x < 64; x++)
                {
                    Assert.IsTrue(baseline.ColorAt(x, y).SequenceEqual(instrumented.ColorAt(x, y)));
                    Assert.AreEqual(baseline.DepthAt(x, y), instrumented.DepthAt(x, y));
                }
            Assert.HasCount(9, samples);
            CollectionAssert.AreEqual(baselineSamples.Select(sample => sample.Sequence).ToArray(),
                samples.Select(sample => sample.Sequence).ToArray());
            var lines = File.ReadAllLines(path);
            var header = TraceRow(lines[0], "PROP ALLOCATION TRACE ");
            using var receiptDocument = JsonDocument.Parse(File.ReadAllText(path + ".complete"));
            var receipt = receiptDocument.RootElement;
            Assert.AreEqual(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))), receipt.GetProperty("sha256").GetString());
            foreach (var metadata in new[] { header, receipt })
            {
                Assert.AreEqual(3, metadata.GetProperty("version").GetInt32());
                Assert.AreEqual(Environment.ProcessId, metadata.GetProperty("pid").GetInt32());
                Assert.AreEqual(0, metadata.GetProperty("dropped").GetInt32());
                Assert.AreEqual(0, metadata.GetProperty("droppedCheckpoints").GetInt32());
                Assert.AreEqual(0, metadata.GetProperty("unmatchedEnds").GetInt32());
                Assert.AreEqual(0, metadata.GetProperty("threadMismatches").GetInt32());
                Assert.IsFalse(metadata.GetProperty("pending").GetBoolean());
            }
            var scopes = lines.Where(line => line.StartsWith("PROP ALLOCATION SCOPE ", StringComparison.Ordinal))
                .Select(line => TraceRow(line, "PROP ALLOCATION SCOPE ")).ToArray();
            var checkpoints = lines.Where(line => line.StartsWith("PROP ALLOCATION CHECKPOINT ", StringComparison.Ordinal))
                .Select(line => TraceRow(line, "PROP ALLOCATION CHECKPOINT ")).ToArray();
            Assert.AreEqual(scopes.Length, header.GetProperty("count").GetInt32());
            Assert.AreEqual(scopes.Length, receipt.GetProperty("count").GetInt32());
            Assert.AreEqual(checkpoints.Length, header.GetProperty("checkpointCount").GetInt32());
            Assert.AreEqual(checkpoints.Length, receipt.GetProperty("checkpointCount").GetInt32());
            var expectedPhases = new[] { "InitializeStart", "InitializeEnd", "UploadStart", "UploadEnd",
                "SelectionStart", "SelectionEnd", "ReferencesStart", "ReferencesEnd", "ReferenceWriteStart",
                "ReferenceWriteEnd", "OpaqueDrawStart", "OpaqueDrawEnd", "MemoryAccountingStart", "MemoryAccountingEnd" };
            for (var i = 0; i < scopes.Length; i++)
            {
                var scope = scopes[i];
                Assert.AreEqual(i, scope.GetProperty("scope").GetInt32());
                Assert.AreEqual(scope.GetProperty("tid").GetUInt32(), scope.GetProperty("endTid").GetUInt32());
                var first = scope.GetProperty("firstCheckpoint").GetInt32();
                var count = scope.GetProperty("checkpoints").GetInt32();
                Assert.IsTrue(first >= 0 && count >= 0 && first + count <= checkpoints.Length);
                var prior = scope.GetProperty("startQpc").GetInt64();
                foreach (var checkpoint in checkpoints.AsSpan(first, count))
                {
                    Assert.AreEqual(i, checkpoint.GetProperty("scope").GetInt32());
                    Assert.AreEqual(scope.GetProperty("tid").GetUInt32(), checkpoint.GetProperty("tid").GetUInt32());
                    var qpc = checkpoint.GetProperty("qpc").GetInt64();
                    Assert.IsTrue(qpc >= prior && qpc <= scope.GetProperty("endQpc").GetInt64());
                    prior = qpc;
                }
                if (scope.GetProperty("kind").GetString() == "Opaque")
                    CollectionAssert.AreEqual(expectedPhases, checkpoints.Skip(first).Take(count)
                        .Select(checkpoint => checkpoint.GetProperty("phase").GetString()).ToArray());
                else Assert.AreEqual(0, count);
            }
            for (var i = 0; i < samples.Count; i++)
            {
                var sample = samples[i];
                var frameScopes = scopes.Where(scope => scope.GetProperty("measured").GetBoolean() &&
                    scope.GetProperty("sequence").GetUInt64() == sample.Sequence).ToArray();
                Assert.HasCount(2, frameScopes);
                Assert.AreEqual("Opaque", frameScopes[0].GetProperty("kind").GetString());
                // Publication is measured before SubmitPropMeasurement and must be included.
                Assert.AreEqual("Unclassified", frameScopes[1].GetProperty("kind").GetString());
                Assert.AreEqual(sample.RenderOwnerAllocatedBytes, frameScopes.Sum(scope => scope.GetProperty("bytes").GetInt64()));
                Assert.AreEqual(header.GetProperty("retainedCpuUpperBoundBytes").GetInt64(),
                    sample.MeasurementCpuUpperBoundBytes - baselineSamples[i].MeasurementCpuUpperBoundBytes);
            }
            // Post-submit abort (and the intentionally unavailable ninth query slot)
            // stays in raw rows, but cannot enter accepted-frame totals.
            Assert.IsTrue(scopes.Any(scope => !scope.GetProperty("measured").GetBoolean() &&
                scope.GetProperty("sequence").GetUInt64() == 0 && scope.GetProperty("kind").GetString() == "Unclassified"));
            Assert.HasCount(1, diagnostics);
            Assert.AreEqual(baselineDiagnostics[0].Warnings, diagnostics[0].Warnings);
            Assert.AreEqual(0UL, diagnostics[0].Discarded);
            Assert.AreEqual(0, diagnostics[0].LiveChildObjects);
            Assert.IsFalse(diagnostics[0].RetainedSessionQueue);
            Assert.IsTrue(diagnostics[0].Details.Where(detail => detail.Severity == D3D12DebugMessageSeverity.Warning)
                .All(detail => detail.Id == 820));
            Console.WriteLine($"PROP ALLOCATION NATIVE verifiedScopes={scopes.Length}; checkpoints={checkpoints.Length}; retiredMeasurements={samples.Count}; sha256={receipt.GetProperty("sha256").GetString()}");
        }
        finally { Environment.SetEnvironmentVariable(variable, inherited); }
    }

    [TestMethod]
    public void WarpColdTracedOwnerCountersRetainStrictAllocationGuard()
    {
        const string variable = "GROUNDWORK_PROP_ALLOCATION_TRACE";
        var inherited = Environment.GetEnvironmentVariable(variable);
        var directory = Path.Combine(Path.GetTempPath(), "groundwork-prop-cold-trace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "owner-trace.jsonl");
        Console.WriteLine("PROP ALLOCATION COLD EVIDENCE directory=" + directory);
        try
        {
            // In the owned fresh test process this is the first and only device
            // fixture. No unmeasured prelude, warming, GC or discarded sample.
            Environment.SetEnvironmentVariable(variable, path);
            Render(true);
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, inherited);
            try
            {
                // Render's using disposes/exports even when its strict assertion
                // fails. Presence alone is not integrity or native acceptance.
                Console.WriteLine($"PROP ALLOCATION COLD EXPORT traceExists={File.Exists(path)}; completeExists={File.Exists(path + ".complete")}");
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException) { }
        }
    }
    [TestMethod]
    public void WarpMatchedColdOwnerCounterControl()
    {
        var mode = Environment.GetEnvironmentVariable("GW_PROP_COLD_CONTROL") ?? "C0";
        if (mode is not ("C0" or "C1" or "W0" or "W1"))
        {
            Assert.Fail("GW_PROP_COLD_CONTROL, when set, must be exactly C0, C1, W0 or W1; absence runs the strict C0 control.");
            return;
        }
        const string variable = "GROUNDWORK_PROP_ALLOCATION_TRACE";
        var inherited = Environment.GetEnvironmentVariable(variable);
        var directory = Path.Combine(Path.GetTempPath(), "groundwork-prop-matched-trace-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "owner-trace.jsonl");
        // Equal-length mode/path preamble in every case; no reflected metadata,
        // allocation-counter control, explicit GC or warming before the first device.
        Console.WriteLine($"PROP MATCHED COLD mode={mode}; pid={Environment.ProcessId:D10}; qpcFrequency={Stopwatch.Frequency:D20}; directory={directory}");
        var renderCompleted = false;
        try
        {
            Environment.SetEnvironmentVariable(variable, null);
            if (mode is "W0" or "W1") Render(false);
            Environment.SetEnvironmentVariable(variable, mode is "C1" or "W1" ? path : null);
            Render(true);
            renderCompleted = true;
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, inherited);
            try
            {
                // Run only after every reached Render has returned or disposed
                // during failure unwinding. These do not replace the strict guard.
                Console.WriteLine($"PROP MATCHED COLD EXPORT mode={mode}; traceExists={File.Exists(path)}; completeExists={File.Exists(path + ".complete")}");
                for (var index = 0; index < 4; index++)
                {
                    var positive = CaptureOwnerCounterControl(positive: true);
                    Console.WriteLine("PROP MATCHED COUNTER CONTROL " + JsonSerializer.Serialize(new { index, expectedBodyBytes = 64, envelope = positive }));
                    var empty = CaptureOwnerCounterControl(positive: false);
                    Console.WriteLine("PROP MATCHED COUNTER CONTROL " + JsonSerializer.Serialize(new { index, expectedBodyBytes = 0, envelope = empty }));
                }
            }
            catch (Exception) when (!renderCompleted)
            {
                // Diagnostic/control failure cannot replace the original Render
                // exception. If Render succeeded, a control failure still fails.
            }
        }
    }

    private readonly record struct OwnerCounterControlEnvelope(long StartQpc, long EndQpc,
        long StartCounter, long EndCounter, uint StartTid, uint EndTid, bool Positive);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static OwnerCounterControlEnvelope CaptureOwnerCounterControl(bool positive)
    {
        var startTid = TerraFX.Interop.Windows.Windows.GetCurrentThreadId();
        var startQpc = Stopwatch.GetTimestamp();
        var startCounter = GC.GetAllocatedBytesForCurrentThread();
        // .NET 10 x64 byte[40] has a 64-byte managed body+header footprint.
        var allocation = positive ? new byte[40] : null;
        var endCounter = GC.GetAllocatedBytesForCurrentThread();
        var endQpc = Stopwatch.GetTimestamp();
        var endTid = TerraFX.Interop.Windows.Windows.GetCurrentThreadId();
        GC.KeepAlive(allocation);
        return new(startQpc, endQpc, startCounter, endCounter, startTid, endTid, positive);
    }
    [TestCleanup]
    public void ReportColdTestHostIdentity()
    {
        try
        {
            // Deliberately after the test, including failure: no initialization
            // prelude or metadata reflection before the first rendered device.
            Console.WriteLine("PROP COLD HOST " + JsonSerializer.Serialize(new
            {
                pid = Environment.ProcessId,
                caseId = Environment.GetEnvironmentVariable("GW_COLD_CASE_ID"),
                runtime = Environment.Version.ToString(),
                framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
            }));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException or JsonException or NotSupportedException) { }
    }
    private static JsonElement TraceRow(string line, string prefix)
    {
        Assert.IsTrue(line.StartsWith(prefix, StringComparison.Ordinal));
        using var document = JsonDocument.Parse(line[prefix.Length..]);
        return document.RootElement.Clone();
    }

    private static OffscreenFrame Render(bool enabled, List<D3D12PropMeasurement>? collected = null,
        List<D3D12DebugMessages>? diagnostics = null)
    {
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(0, 1, 0)], [0, 1, 2]);
        var props = new D3D12PropCells(new(1, 1, 1, 1, 2), 1, 42, 1,
            [new(new(1, 1, 2, 40, 20, 24), mesh, mesh)]);
        props.Publish(new(new Guid("4601ac86-e628-46f1-8b7d-e458ce31618a"), 1, 1, 1), [default]);
        Assert.AreEqual(PropCellResult.Accepted, props.TryRequest(default, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, props.TryStage(request, new(0, 0, -5),
            [new(0, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue)]));
        var gpu = new GpuDevice(true, enableDebugLayer: true, enableDred: true,
            region: new([new(RenderMesh.Create([], []), Vector3.Zero)]));
        OffscreenFrame image;
        using (gpu)
        {
            if (enabled) gpu.EnablePropMeasurements(17);
            Assert.IsFalse(gpu.TryCollectPropMeasurement(out _));
            gpu.PropStream = props;
            var view = new VolumeViewIdentity(1, 1, PlanetLocalFrame.Create(default));
            gpu.PropTerrain = new(1, 1, view, default, 1, "props");
            var camera = new VolumeCamera(view, default, -Vector3.UnitZ, Vector3.UnitY,
                MathF.PI / 4, 0.1f, 100, new(0.8f, 0.8f, 0.8f, 0.6f), Vector4.Zero);
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, 1, out var frame));
            image = GpuDevice.RenderOffscreen(gpu, 64, 64, frame);
            for (ulong sequence = 2; sequence <= 9; sequence++)
                image = GpuDevice.RenderOffscreen(gpu, 64, 64, frame with { Sequence = sequence });
            if (enabled)
            {
                ulong previousFence = 0;
                for (ulong sequence = 1; sequence <= 8; sequence++)
                {
                    Assert.IsTrue(gpu.TryCollectPropMeasurement(out var sample));
                    Assert.AreEqual(17UL, sample.Epoch);
                    Assert.AreEqual(sequence, sample.Sequence);
                    Assert.AreEqual(D3D12PropMeasurementStatus.Retired, sample.Status);
                    Assert.IsGreaterThan(previousFence, sample.CompletedFence);
                    previousFence = sample.CompletedFence;
                    Assert.IsGreaterThan(0UL, sample.TimestampFrequency);
                    Assert.IsNotNull(sample.FrameGpuMicroseconds);
                    Assert.IsNotNull(sample.PropGpuMicroseconds);
                    Assert.IsGreaterThanOrEqualTo(0d, sample.PropGpuMicroseconds.Value);
                    Assert.IsGreaterThanOrEqualTo(sample.PropGpuMicroseconds.Value, sample.FrameGpuMicroseconds.Value);
                    Assert.AreEqual(48L, sample.SourceCpuBytes);
                    Assert.IsGreaterThan(0L, sample.ScratchCpuBytes);
                    Assert.IsGreaterThan(sample.SourceCpuBytes + sample.ResidentCpuBytes + sample.PendingCpuBytes + sample.ScratchCpuBytes,
                        sample.RetainedCpuUpperBoundBytes);
                    Assert.IsGreaterThan(0L, sample.MeasurementCpuUpperBoundBytes);
                    Assert.AreEqual(384, sample.MeasurementReadbackBytes);
                    if (sequence > 1)
                    {
                        if (sample.RenderOwnerAllocatedBytes != 0)
                        {
                            // All nine submissions and this immutable snapshot
                            // already exist; logging cannot alter the recorded total.
                            try { Console.WriteLine("PROP ALLOCATION NATIVE COUNTER_FAILURE " + JsonSerializer.Serialize(sample)); }
                            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ObjectDisposedException or JsonException or NotSupportedException) { }
                        }
                        Assert.AreEqual(0L, sample.RenderOwnerAllocatedBytes);
                    }
                    collected?.Add(sample);
                }
                Assert.IsTrue(gpu.TryCollectPropMeasurement(out var dropped));
                Assert.AreEqual(9UL, dropped.Sequence);
                Assert.AreEqual(1UL, dropped.DroppedSamples);
                Assert.AreEqual(D3D12PropMeasurementStatus.Unavailable, dropped.Status);
                Assert.IsNull(dropped.FrameGpuMicroseconds);
                Assert.IsNull(dropped.PropGpuMicroseconds);
                Assert.IsFalse(gpu.TryCollectPropMeasurement(out _));
                GpuDevice.RenderOffscreen(gpu, 64, 64, frame with { Sequence = 10 });
                Assert.IsTrue(gpu.TryCollectPropMeasurement(out var resumed));
                Assert.AreEqual(10UL, resumed.Sequence);
                Assert.AreEqual(1UL, resumed.DroppedSamples);
                Assert.AreEqual(D3D12PropMeasurementStatus.Retired, resumed.Status);
                collected?.Add(resumed);
            }
            else Assert.IsFalse(gpu.TryCollectPropMeasurement(out _));
        }
        Assert.IsNotNull(gpu.FinalDebugSummary);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary.Errors);
        Assert.AreEqual(0UL, gpu.FinalDebugSummary.Corruption);
        diagnostics?.Add(gpu.FinalDebugSummary);
        return image;
    }
}
