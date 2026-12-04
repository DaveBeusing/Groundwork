using System.Reflection;
using System.Text.Json;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropAllocationTraceTests
{
    [TestMethod]
    public void DiagnosticScopeStorageIsAllocationFreeBoundedAndWritesOnlyOnDispose()
    {
        var path = Path.Combine(Path.GetTempPath(), $"prop-allocation-{Guid.NewGuid():N}.log");
        try
        {
            var type = typeof(GpuDevice).GetNestedType("PropTiming", BindingFlags.NonPublic)!
                .GetNestedType("AllocationTrace", BindingFlags.NonPublic)!;
            var trace = (IDisposable)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic,
                null, [path], null)!;
            using (trace)
            {
                var begin = type.GetMethod("Begin", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .CreateDelegate<Action<ulong, bool>>(trace);
                var end = type.GetMethod("End", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .CreateDelegate<Action<long>>(trace);
                for (var i = 0; i < 64; i++)
                {
                    begin(1, true);
                    var start = GC.GetAllocatedBytesForCurrentThread();
                    end(GC.GetAllocatedBytesForCurrentThread() - start);
                }
                var allocated = GC.GetAllocatedBytesForCurrentThread();
                for (var i = 0; i < 32768; i++) { begin((ulong)i + 2, true); end(i == 0 ? 1400 : 0); }
                var bytes = GC.GetAllocatedBytesForCurrentThread() - allocated;
                Assert.AreEqual(0L, bytes);
                Assert.AreEqual(0L, new FileInfo(path).Length);
            }
            var lines = File.ReadAllLines(path);
            Assert.HasCount(32769, lines);
            using var metadata = JsonDocument.Parse(lines[0]["PROP ALLOCATION TRACE ".Length..]);
            Assert.AreEqual(32768, metadata.RootElement.GetProperty("count").GetInt32());
            Assert.AreEqual(64, metadata.RootElement.GetProperty("dropped").GetInt32());
            Assert.IsFalse(metadata.RootElement.GetProperty("pending").GetBoolean());
            using var sample = JsonDocument.Parse(lines[65]["PROP ALLOCATION SCOPE ".Length..]);
            Assert.AreEqual(1400, sample.RootElement.GetProperty("bytes").GetInt64());
            Assert.IsGreaterThanOrEqualTo(sample.RootElement.GetProperty("startQpc").GetInt64(), sample.RootElement.GetProperty("endQpc").GetInt64());
            Assert.IsGreaterThan(0u, sample.RootElement.GetProperty("tid").GetUInt32());
            Assert.IsTrue(File.Exists(path + ".complete"));
        }
        finally { File.Delete(path); File.Delete(path + ".complete"); }
    }

    [TestMethod]
    public void DiagnosticFlushFailureCannotInterruptNativeTeardown()
    {
        var path = Path.Combine(Path.GetTempPath(), $"prop-allocation-{Guid.NewGuid():N}.log");
        try
        {
            var type = typeof(GpuDevice).GetNestedType("PropTiming", BindingFlags.NonPublic)!
                .GetNestedType("AllocationTrace", BindingFlags.NonPublic)!;
            using var trace = (IDisposable)Activator.CreateInstance(type, BindingFlags.Instance | BindingFlags.NonPublic,
                null, [path], null)!;
            var field = type.GetField("_output", BindingFlags.Instance | BindingFlags.NonPublic)!;
            ((StreamWriter)field.GetValue(trace)!).Dispose();
            field.SetValue(trace, new StreamWriter(new FailedOutput()));
            // This call is the first step of native resource release. A disk
            // failure must not throw past it; no completion may be claimed.
            trace.Dispose();
            Assert.IsFalse(File.Exists(path + ".complete"));
        }
        finally { File.Delete(path); File.Delete(path + ".complete"); }
    }

    private sealed class FailedOutput : MemoryStream
    {
        public override void Flush() => throw new IOException("Injected diagnostic disk failure");
        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("Injected diagnostic disk failure");
        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("Injected diagnostic disk failure");
    }
}
