using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text.Json;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal enum PropAllocationScopeKind { Unclassified, Opaque, Deferred }
internal enum PropAllocationPhase
{
    InitializeStart, InitializeEnd, UploadStart, UploadEnd, SelectionStart, SelectionEnd,
    ReferencesStart, ReferencesEnd, ReferenceWriteStart, ReferenceWriteEnd,
    OpaqueDrawStart, OpaqueDrawEnd, TransparentDrawStart, TransparentDrawEnd,
    MemoryAccountingStart, MemoryAccountingEnd,
}

// Diagnostic-only extension of the bounded #285 recorder. Raw counters and
// checkpoints are observations, not proof of object allocation or CPU benefit.
internal sealed class PropAllocationTrace : IDisposable
{
    internal const int ScopeCapacity = 32768, CheckpointCapacity = ScopeCapacity * 16;
    private readonly record struct Scope(ulong Sequence, long Start, long End, long Bytes,
        long StartCounter, uint Tid, uint EndTid, bool Measured, PropAllocationScopeKind Kind,
        int FirstCheckpoint, int Checkpoints);
    private readonly record struct Checkpoint(int Scope, PropAllocationPhase Phase, long Qpc, long Counter, uint Tid);
    private readonly Scope[] _scopes;
    private readonly Checkpoint[] _checkpoints;
    private readonly StreamWriter _output;
    private readonly string _path;
    private Scope _pending;
    private int _count, _checkpointCount, _droppedScopes, _droppedCheckpoints, _unmatchedEnds, _threadMismatches;
    private bool _active, _tracked, _disposed;
    internal long RetainedUpperBoundBytes { get; }

    internal PropAllocationTrace(string path, int scopeCapacity = ScopeCapacity, int checkpointCapacity = CheckpointCapacity)
    {
        ValidatePath(path);
        ArgumentOutOfRangeException.ThrowIfLessThan(scopeCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(scopeCapacity, ScopeCapacity);
        ArgumentOutOfRangeException.ThrowIfLessThan(checkpointCapacity, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(checkpointCapacity, CheckpointCapacity);
        if (File.Exists(path + ".complete") || Directory.Exists(path + ".complete"))
            throw new IOException("Prop allocation trace completion path already exists.");
        _path = path;
        _scopes = new Scope[scopeCapacity];
        _checkpoints = new Checkpoint[checkpointCapacity];
        // Preallocate before every measured scope. Include both arrays, headers,
        // path, recorder/writer objects and bounded writer buffers in measurement custody.
        RetainedUpperBoundBytes = _scopes.Length * (long)Unsafe.SizeOf<Scope>() +
            _checkpoints.Length * (long)Unsafe.SizeOf<Checkpoint>() + path.Length * 2L + 65536;
        _output = new(path, new FileStreamOptions
        { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.Read, BufferSize = 4096 });
    }

    internal static PropAllocationTrace? Create()
    {
        var path = Environment.GetEnvironmentVariable("GROUNDWORK_PROP_ALLOCATION_TRACE");
        return Create(path);
    }

    internal static PropAllocationTrace? Create(string? path) =>
        string.IsNullOrEmpty(path) ? null : new(path);

    private static void ValidatePath(string path)
    {
        if (string.IsNullOrEmpty(path) || path.Length > 1024 || !Path.IsPathFullyQualified(path) ||
            path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal) ||
            path.IndexOf(':', 2) >= 0)
            throw new ArgumentException("Prop allocation trace requires an absolute diagnostic output path.", nameof(path));
    }

    internal void Begin(ulong sequence, bool measured, PropAllocationScopeKind kind)
    {
        if (_disposed) return;
        if (_active) _droppedScopes++;
        _active = true;
        _tracked = _count < _scopes.Length;
        if (!_tracked) { _droppedScopes++; return; }
        _pending = new(sequence, Stopwatch.GetTimestamp(), 0, 0, 0, GetCurrentThreadId(), 0, measured,
            kind, _checkpointCount, 0);
    }

    internal void SetStartCounter(long start)
    {
        if (!_disposed && _active && _tracked) _pending = _pending with { StartCounter = start };
    }

    internal void Mark(PropAllocationPhase phase)
    {
        if (!_active || !_tracked || _disposed) return;
        if (_checkpointCount == _checkpoints.Length) { _droppedCheckpoints++; return; }
        // Fixed value records only: no delegates, boxing, formatting, growth or IO.
        var counter = GC.GetAllocatedBytesForCurrentThread();
        var qpc = Stopwatch.GetTimestamp();
        var tid = GetCurrentThreadId();
        if (tid != _pending.Tid) _threadMismatches++;
        _checkpoints[_checkpointCount++] = new(_count, phase, qpc, counter, tid);
        _pending = _pending with { Checkpoints = _pending.Checkpoints + 1 };
    }

    internal void End(long bytes)
    {
        if (_disposed) return;
        if (!_active) { _unmatchedEnds++; return; }
        if (_tracked)
        {
            var tid = GetCurrentThreadId();
            if (tid != _pending.Tid) _threadMismatches++;
            _scopes[_count++] = _pending with { End = Stopwatch.GetTimestamp(), Bytes = bytes, EndTid = tid };
        }
        _active = false;
        _tracked = false;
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
                {
                    version = 3, pid = Environment.ProcessId, qpcFrequency = Stopwatch.Frequency,
                    count = _count, checkpointCount = _checkpointCount, dropped = _droppedScopes,
                    droppedCheckpoints = _droppedCheckpoints, unmatchedEnds = _unmatchedEnds,
                    threadMismatches = _threadMismatches, pending = _active,
                    scopeCapacity = _scopes.Length, checkpointCapacity = _checkpoints.Length,
                    retainedCpuUpperBoundBytes = RetainedUpperBoundBytes,
                    counterMeaning = "RAW_THREAD_COUNTER_NOT_OBJECT_ALLOCATION_PROOF",
                    qualification = "UNQUALIFIED_DIAGNOSTIC_ONLY",
                }));
                for (var i = 0; i < _count; i++)
                {
                    var scope = _scopes[i];
                    _output.WriteLine("PROP ALLOCATION SCOPE " + JsonSerializer.Serialize(new
                    {
                        sequence = scope.Sequence, scope = i, tid = scope.Tid, endTid = scope.EndTid, startQpc = scope.Start,
                        endQpc = scope.End, bytes = scope.Bytes, startCounter = scope.StartCounter,
                        measured = scope.Measured, kind = scope.Kind.ToString(),
                        firstCheckpoint = scope.FirstCheckpoint, checkpoints = scope.Checkpoints,
                    }));
                }
                for (var i = 0; i < _checkpointCount; i++)
                {
                    var checkpoint = _checkpoints[i];
                    _output.WriteLine("PROP ALLOCATION CHECKPOINT " + JsonSerializer.Serialize(new
                    {
                        scope = checkpoint.Scope, phase = checkpoint.Phase.ToString(),
                        qpc = checkpoint.Qpc, counter = checkpoint.Counter, tid = checkpoint.Tid,
                    }));
                }
            }
            using var input = File.OpenRead(_path);
            var sha256 = Convert.ToHexString(SHA256.HashData(input));
            using var complete = new FileStream(_path + ".complete", FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            JsonSerializer.Serialize(complete, new
            {
                version = 3, pid = Environment.ProcessId, count = _count, checkpointCount = _checkpointCount,
                dropped = _droppedScopes, droppedCheckpoints = _droppedCheckpoints,
                unmatchedEnds = _unmatchedEnds, threadMismatches = _threadMismatches, pending = _active, sha256,
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Optional IO must never prevent the enclosing finally from retiring
            // native measurement resources. Missing .complete fails attribution closed.
            try { Console.Error.WriteLine("PROP ALLOCATION TRACE FAILED: " + error.GetType().Name); }
            catch (Exception reportError) when (reportError is IOException or UnauthorizedAccessException or ObjectDisposedException) { }
        }
    }
}