using System.Security.Cryptography;
using System.Text.Json;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropAllocationTraceTests
{
    [TestMethod]
    public void WholeScopeTotalsAndUnmeasuredLifecycleSurviveCheckpointSerialization()
    {
        InDirectory(directory =>
        {
            var path = Path.Combine(directory, "trace.jsonl");
            using (var trace = new PropAllocationTrace(path, 4, 8))
            {
                Assert.IsGreaterThan(0L, trace.RetainedUpperBoundBytes);
                trace.Begin(41, true, PropAllocationScopeKind.Opaque);
                trace.SetStartCounter(100);
                trace.Mark(PropAllocationPhase.InitializeStart);
                trace.Mark(PropAllocationPhase.InitializeEnd);
                trace.End(7856);
                trace.Begin(0, false, PropAllocationScopeKind.Unclassified);
                trace.SetStartCounter(200);
                trace.End(64);
            }
            var rows = File.ReadAllLines(path);
            using var header = Parse(rows[0], "PROP ALLOCATION TRACE ");
            Assert.AreEqual(3, header.RootElement.GetProperty("version").GetInt32());
            Assert.AreEqual(2, header.RootElement.GetProperty("count").GetInt32());
            Assert.AreEqual(2, header.RootElement.GetProperty("checkpointCount").GetInt32());
            Assert.AreEqual(0, header.RootElement.GetProperty("dropped").GetInt32());
            using var first = Parse(rows[1], "PROP ALLOCATION SCOPE ");
            Assert.AreEqual(41UL, first.RootElement.GetProperty("sequence").GetUInt64());
            Assert.AreEqual(7856L, first.RootElement.GetProperty("bytes").GetInt64());
            Assert.AreEqual(100L, first.RootElement.GetProperty("startCounter").GetInt64());
            Assert.IsTrue(first.RootElement.GetProperty("measured").GetBoolean());
            Assert.AreEqual("Opaque", first.RootElement.GetProperty("kind").GetString());
            using var lifecycle = Parse(rows[2], "PROP ALLOCATION SCOPE ");
            Assert.IsFalse(lifecycle.RootElement.GetProperty("measured").GetBoolean());
            Assert.AreEqual("Unclassified", lifecycle.RootElement.GetProperty("kind").GetString());
            Assert.AreEqual(64L, lifecycle.RootElement.GetProperty("bytes").GetInt64());
            using var point = Parse(rows[3], "PROP ALLOCATION CHECKPOINT ");
            Assert.AreEqual(0, point.RootElement.GetProperty("scope").GetInt32());
            Assert.AreEqual("InitializeStart", point.RootElement.GetProperty("phase").GetString());
            using var receipt = JsonDocument.Parse(File.ReadAllText(path + ".complete"));
            Assert.AreEqual(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))),
                receipt.RootElement.GetProperty("sha256").GetString());
            Assert.IsFalse(receipt.RootElement.GetProperty("pending").GetBoolean());
        });
    }

    [TestMethod]
    public void CapacityLossKeepsPositiveWholeScopeAndMakesEveryLossExplicit()
    {
        InDirectory(directory =>
        {
            var path = Path.Combine(directory, "bounded.jsonl");
            using (var trace = new PropAllocationTrace(path, 1, 1))
            {
                trace.Begin(1, true, PropAllocationScopeKind.Opaque);
                trace.Mark(PropAllocationPhase.SelectionStart);
                trace.Mark(PropAllocationPhase.SelectionEnd);
                trace.End(7856);
                trace.Begin(2, true, PropAllocationScopeKind.Deferred);
                trace.End(0);
                trace.End(0);
            }
            using var receipt = JsonDocument.Parse(File.ReadAllText(path + ".complete"));
            Assert.AreEqual(1, receipt.RootElement.GetProperty("count").GetInt32());
            Assert.AreEqual(1, receipt.RootElement.GetProperty("checkpointCount").GetInt32());
            Assert.AreEqual(1, receipt.RootElement.GetProperty("dropped").GetInt32());
            Assert.AreEqual(1, receipt.RootElement.GetProperty("droppedCheckpoints").GetInt32());
            Assert.AreEqual(1, receipt.RootElement.GetProperty("unmatchedEnds").GetInt32());
            using var scope = Parse(File.ReadAllLines(path)[1], "PROP ALLOCATION SCOPE ");
            Assert.AreEqual(7856L, scope.RootElement.GetProperty("bytes").GetInt64());
        });
    }

    [TestMethod]
    public void PendingOrOverlappingScopeCannotBecomeCompleteAttribution()
    {
        InDirectory(directory =>
        {
            var path = Path.Combine(directory, "pending.jsonl");
            using (var trace = new PropAllocationTrace(path, 2, 2))
            {
                trace.Begin(1, true, PropAllocationScopeKind.Opaque);
                trace.Begin(2, true, PropAllocationScopeKind.Opaque);
            }
            using var receipt = JsonDocument.Parse(File.ReadAllText(path + ".complete"));
            Assert.IsTrue(receipt.RootElement.GetProperty("pending").GetBoolean());
            Assert.AreEqual(1, receipt.RootElement.GetProperty("dropped").GetInt32());
            Assert.AreEqual(0, receipt.RootElement.GetProperty("count").GetInt32());
        });
    }

    [TestMethod]
    public void CompletionIoFailureDoesNotEscapeDisposeOrCreateSuccessReceipt()
    {
        InDirectory(directory =>
        {
            var path = Path.Combine(directory, "io-failure.jsonl");
            var trace = new PropAllocationTrace(path, 1, 1);
            trace.Begin(1, true, PropAllocationScopeKind.Opaque);
            trace.End(64);
            Directory.CreateDirectory(path + ".complete");
            trace.Dispose();
            trace.Dispose();
            Assert.IsTrue(File.Exists(path));
            Assert.IsFalse(File.Exists(path + ".complete"));
        });
    }

    [TestMethod]
    public void InvalidPathsAndExistingEvidenceAreRejectedWithoutOverwriting()
    {
        Assert.ThrowsExactly<ArgumentException>(() => new PropAllocationTrace("relative.jsonl", 1, 1));
        Assert.ThrowsExactly<ArgumentException>(() => new PropAllocationTrace(@"\\server\share\trace.jsonl", 1, 1));
        Assert.ThrowsExactly<ArgumentException>(() => new PropAllocationTrace(@"D:\trace.jsonl:alternate", 1, 1));
        InDirectory(directory =>
        {
            var path = Path.Combine(directory, "existing.jsonl");
            File.WriteAllText(path, "original");
            Assert.ThrowsExactly<IOException>(() => new PropAllocationTrace(path, 1, 1));
            Assert.AreEqual("original", File.ReadAllText(path));
            var completePath = Path.Combine(directory, "receipt-exists.jsonl");
            File.WriteAllText(completePath + ".complete", "original receipt");
            Assert.ThrowsExactly<IOException>(() => new PropAllocationTrace(completePath, 1, 1));
            Assert.IsFalse(File.Exists(completePath));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PropAllocationTrace(Path.Combine(directory, "invalid-capacity"), 0, 1));
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PropAllocationTrace(Path.Combine(directory, "invalid-capacity"), 1, PropAllocationTrace.CheckpointCapacity + 1));
        });
    }

    [TestMethod]
    public void MissingOptInDoesNotCreateStorage()
    {
        Assert.IsNull(PropAllocationTrace.Create(null));
        Assert.IsNull(PropAllocationTrace.Create(string.Empty));
    }

    [TestMethod]
    public void CrossThreadCheckpointsAreExplicitlyUnavailableForAttribution()
    {
        InDirectory(directory =>
        {
            var path = Path.Combine(directory, "cross-thread.jsonl");
            using (var trace = new PropAllocationTrace(path, 1, 1))
            {
                trace.Begin(1, true, PropAllocationScopeKind.Opaque);
                var thread = new Thread(() =>
                {
                    trace.Mark(PropAllocationPhase.SelectionStart);
                    trace.End(64);
                });
                thread.Start();
                Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(5)));
            }
            using var receipt = JsonDocument.Parse(File.ReadAllText(path + ".complete"));
            Assert.AreEqual(2, receipt.RootElement.GetProperty("threadMismatches").GetInt32());
            using var scope = Parse(File.ReadAllLines(path)[1], "PROP ALLOCATION SCOPE ");
            Assert.AreNotEqual(scope.RootElement.GetProperty("tid").GetUInt32(),
                scope.RootElement.GetProperty("endTid").GetUInt32());
            Assert.AreEqual(64L, scope.RootElement.GetProperty("bytes").GetInt64());
        });
    }
    private static JsonDocument Parse(string line, string prefix)
    {
        Assert.IsTrue(line.StartsWith(prefix, StringComparison.Ordinal));
        return JsonDocument.Parse(line[prefix.Length..]);
    }

    private static void InDirectory(Action<string> action)
    {
        var directory = Path.Combine(Path.GetTempPath(), "groundwork-prop-allocation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try { action(directory); }
        finally { Directory.Delete(directory, recursive: true); }
    }
}