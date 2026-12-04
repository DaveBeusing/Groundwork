using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    private sealed partial class PropTiming
    {
        private readonly AllocationTrace? _allocationTrace;

        internal void BeginAllocationTrace() => _allocationTrace?.Begin(
            _active < 0 ? 0 : _slots[_active].Sequence, _active >= 0);
        internal void EndAllocationTrace(long bytes) => _allocationTrace?.End(bytes);

        // Explicit diagnostic opt-in, available only with prop measurements.
        // Scope storage is preallocated; serialization and file IO happen only
        // on disposal, outside every allocation and CPU measurement interval.
        private sealed class AllocationTrace : IDisposable
        {
            private readonly record struct Scope(ulong Sequence, long Start, long End, long Bytes, uint Tid, bool Measured);
            private readonly Scope[] _scopes = new Scope[32768];
            private readonly StreamWriter _output;
            private readonly string _path;
            private Scope _pending;
            private int _count, _dropped;
            private bool _active, _disposed;
            internal long RetainedUpperBoundBytes { get; }

            private AllocationTrace(string path)
            {
                _path = path;
                _output = new(path, new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read });
                RetainedUpperBoundBytes = _scopes.Length * (long)Unsafe.SizeOf<Scope>() + path.Length * 2L + 16384;
            }

            internal static AllocationTrace? Create()
            {
                var path = Environment.GetEnvironmentVariable("GROUNDWORK_PROP_ALLOCATION_TRACE");
                if (string.IsNullOrEmpty(path)) return null;
                if (path.Length > 1024 || !Path.IsPathFullyQualified(path))
                    throw new ArgumentException("Prop allocation trace requires an absolute diagnostic output path.");
                return new(path);
            }

            internal void Begin(ulong sequence, bool measured)
            {
                if (_active) _dropped++;
                var tid = GetCurrentThreadId();
                _pending = new(sequence, Stopwatch.GetTimestamp(), 0, 0, tid, measured);
                _active = true;
            }

            internal void End(long bytes)
            {
                var end = Stopwatch.GetTimestamp();
                if (!_active) { _dropped++; return; }
                if (_count < _scopes.Length) _scopes[_count++] = _pending with { End = end, Bytes = bytes };
                else _dropped++;
                _active = false;
            }

            public void Dispose()
            {
                if (_disposed) return;
                _disposed = true;
                try
                {
                    using (_output)
                    {
                        _output.WriteLine("PROP ALLOCATION TRACE " + JsonSerializer.Serialize(new
                        { version = 2, pid = Environment.ProcessId, qpcFrequency = Stopwatch.Frequency,
                            count = _count, dropped = _dropped, pending = _active }));
                        for (var i = 0; i < _count; i++)
                        {
                            var scope = _scopes[i];
                            _output.WriteLine("PROP ALLOCATION SCOPE " + JsonSerializer.Serialize(new
                            { sequence = scope.Sequence, scope = i, tid = scope.Tid, startQpc = scope.Start, endQpc = scope.End,
                                bytes = scope.Bytes, measured = scope.Measured }));
                        }
                    }
                    // A missing/incomplete completion receipt makes diagnostic
                    // attribution fail closed, even if a failed flush left rows.
                    using var input = File.OpenRead(_path);
                    var sha256 = Convert.ToHexString(SHA256.HashData(input));
                    using var complete = new FileStream(_path + ".complete", FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                    JsonSerializer.Serialize(complete, new { version = 2, pid = Environment.ProcessId, count = _count, sha256 });
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Optional diagnostic IO must never skip the remaining
                    // native resource teardown in GpuDevice.ReleaseResources.
                    try { Console.Error.WriteLine("PROP ALLOCATION TRACE FAILED: " + error.GetType().Name); }
                    catch (Exception reportError) when (reportError is IOException or UnauthorizedAccessException or ObjectDisposedException) { }
                }
            }
        }
    }
}
