using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Groundwork.LooseBodyPrototype;

/// <summary>Exact-runtime diagnostic observer only. Never adjusts an allocation counter or a gate.</summary>
internal sealed class RuntimeAllocationContext
{
    private const string RuntimeHash = "A6988FC77326C245873986446DE4F15218DF929664750D333CB2D42486C071DA";
    private readonly Thread _thread;
    private readonly uint _osId;
    private readonly nint _nativeThread, _context;
    private readonly int _localsOffset, _eeOffset, _gcOffset;

    private RuntimeAllocationContext(Thread thread, uint osId, nint nativeThread, nint context,
        int localsOffset, int eeOffset, int gcOffset)
    {
        _thread = thread;
        _osId = osId;
        _nativeThread = nativeThread;
        _context = context;
        _localsOffset = localsOffset;
        _eeOffset = eeOffset;
        _gcOffset = gcOffset;
    }

    // No addresses are included in this preflight report.
    internal string LocatorReport => $"CoreCLR 10.0.15 win-x64 SHA256={RuntimeHash}; cDAC Thread.RuntimeThreadLocals={_localsOffset}, RuntimeThreadLocals.AllocContext={_eeOffset}, EEAllocContext.GCAllocationContext={_gcOffset}; calibrated retained object=64B";

    internal static bool TryCreate(out RuntimeAllocationContext? probe, out string reason)
    {
        probe = null;
        reason = string.Empty;
        try
        {
            if (!OperatingSystem.IsWindows() || RuntimeInformation.ProcessArchitecture != Architecture.X64 ||
                Environment.Version != new Version(10, 0, 15))
                throw new NotSupportedException("Diagnostic requires exact CoreCLR 10.0.15 Windows x64.");

            using Process process = Process.GetCurrentProcess();
            ProcessModule? module = null;
            foreach (ProcessModule candidate in process.Modules)
                if (string.Equals(candidate.ModuleName, "coreclr.dll", StringComparison.OrdinalIgnoreCase))
                { module = candidate; break; }
            if (module is null) throw new NotSupportedException("Loaded CoreCLR module not found.");
            using (FileStream image = File.OpenRead(module.FileName))
                if (!Convert.ToHexString(SHA256.HashData(image)).Equals(RuntimeHash, StringComparison.Ordinal))
                    throw new NotSupportedException("Loaded CoreCLR path does not match pinned image hash.");

            nint export = NativeLibrary.GetExport(module.BaseAddress, "DotNetRuntimeContractDescriptor");
            if (!Inside(module, export, 40) || !ReadHeader(export, out DescriptorHeader header) ||
                header.Magic != 0x0043414443434E44UL || header.Flags != 1 ||
                header.JsonSize is < 1 or > 1048576 || !Inside(module, header.Json, header.JsonSize))
                throw new NotSupportedException("Invalid or unsupported loaded cDAC descriptor header.");
            // Metadata allocation and JSON parsing occur only in this preflight, never in Read().
            byte[] metadata = new byte[checked((int)header.JsonSize)];
            if (!ReadMetadata(GetCurrentProcess(), header.Json, metadata, (nuint)metadata.Length, out nuint copied) ||
                copied != (nuint)metadata.Length)
                throw new NotSupportedException("Could not read complete cDAC metadata.");
            using JsonDocument document = JsonDocument.Parse(metadata);
            JsonElement root = document.RootElement;
            if (root.GetProperty("version").GetInt32() != 0 ||
                root.GetProperty("baseline").GetString() != "empty" ||
                root.GetProperty("contracts").GetProperty("Thread").GetInt32() != 1)
                throw new NotSupportedException("Unsupported cDAC version, baseline or Thread contract.");
            JsonElement types = root.GetProperty("types");
            int localsOffset = Offset(types, "Thread", "RuntimeThreadLocals");
            int eeOffset = Offset(types, "RuntimeThreadLocals", "AllocContext");
            int gcOffset = Offset(types, "EEAllocContext", "GCAllocationContext");
            if (Offset(types, "GCAllocContext", "Pointer") != 0 || Offset(types, "GCAllocContext", "Limit") != 8)
                throw new NotSupportedException("Pinned GC context pointer layout mismatch.");

            Thread owner = Thread.CurrentThread;
            uint osId = GetCurrentThreadId();
            FieldInfo field = typeof(Thread).GetField("_DONT_USE_InternalThread", BindingFlags.Instance | BindingFlags.NonPublic)
                ?? throw new NotSupportedException("Native Thread field unavailable.");
            if (field.GetValue(owner) is not nint nativeThread || nativeThread == 0 ||
                !ReadWord(nativeThread + Offset(types, "Thread", "Id"), out uint managedId) ||
                managedId != (uint)owner.ManagedThreadId ||
                !ReadPointer(nativeThread + Offset(types, "Thread", "OSId"), out nint nativeOsId) ||
                nativeOsId != (nint)osId || !ReadPointer(nativeThread + localsOffset, out nint locals) || locals == 0)
                throw new NotSupportedException("Own-thread native identity validation failed.");
            var candidateProbe = new RuntimeAllocationContext(owner, osId, nativeThread,
                checked(locals + eeOffset + gcOffset), localsOffset, eeOffset, gcOffset);
            // Warm P/Invoke/counter paths and value-returning Read before calibration.
            for (int i = 0; i < 32; i++) { _ = candidateProbe.Read(); _ = GC.GetAllocatedBytesForCurrentThread(); }
            if (!candidateProbe.CounterAgrees())
                throw new NotSupportedException("Stable native/counter preflight equality unavailable.");
            NativeSnapshot before = candidateProbe.Read();
            long counterBefore = GC.GetAllocatedBytesForCurrentThread();
            byte[] retained = new byte[40]; // exact pinned x64 array size: 24-byte header + 40 = 64.
            long counterAfter = GC.GetAllocatedBytesForCurrentThread();
            NativeSnapshot after = candidateProbe.Read();
            GC.KeepAlive(retained);
            if (!before.Valid || !before.Stable || !after.Valid || !after.Stable ||
                counterAfter - counterBefore != 64 || after.Formula - before.Formula != 64 ||
                !candidateProbe.CounterAgrees())
                throw new NotSupportedException("Retained 64-byte positive calibration failed or was unstable.");
            probe = candidateProbe;
            return true;
        }
        catch (Exception exception) when (exception is NotSupportedException or IOException or UnauthorizedAccessException or
            JsonException or KeyNotFoundException or InvalidOperationException or OverflowException or ArgumentException or EntryPointNotFoundException)
        {
            reason = exception.Message;
            return false;
        }
    }

    internal NativeSnapshot Read()
    {
        long start = Stopwatch.GetTimestamp();
        uint osId = GetCurrentThreadId();
        bool identity = ReferenceEquals(Thread.CurrentThread, _thread) && osId == _osId;
        NativeWords first = default, second = default;
        bool read = identity && ReadPointer(_nativeThread + _localsOffset, out nint locals) &&
            locals != 0 && locals + _eeOffset + _gcOffset == _context &&
            ReadWords(_context, out first) && ReadWords(_context, out second);
        long end = Stopwatch.GetTimestamp();
        bool stable = read && first.Pointer == second.Pointer && first.Limit == second.Limit &&
            first.Bytes == second.Bytes && first.Uoh == second.Uoh;
        bool valid = read && first.Bytes >= 0 && first.Uoh >= 0 &&
            ((first.Pointer == 0 && first.Limit == 0) || (first.Pointer != 0 && first.Limit >= first.Pointer)) &&
            first.Limit - first.Pointer <= long.MaxValue && first.Bytes <= long.MaxValue - first.Uoh &&
            first.Limit - first.Pointer <= (ulong)(first.Bytes + first.Uoh);
        long formula = valid ? first.Bytes + first.Uoh - (long)(first.Limit - first.Pointer) : 0;
        return new NativeSnapshot(first.Pointer, first.Limit, first.Bytes, first.Uoh, formula,
            valid, stable, _thread.ManagedThreadId, osId, start, end);
    }

    internal const string CsvHeader="nativeEnabled,nativeBeforePointer,nativeBeforeLimit,nativeBeforeBytes,nativeBeforeUoh,nativeBeforeFormula,nativeBeforeValid,nativeBeforeStable,nativeBeforeManagedThread,nativeBeforeOsThread,nativeBeforeQpcStart,nativeBeforeQpcEnd,nativeAfterPointer,nativeAfterLimit,nativeAfterBytes,nativeAfterUoh,nativeAfterFormula,nativeAfterValid,nativeAfterStable,nativeAfterManagedThread,nativeAfterOsThread,nativeAfterQpcStart,nativeAfterQpcEnd";
    // Formatting only after all borrowed reads/measurements have finished.
    internal static string CsvValues(bool enabled,in NativeSnapshot b,in NativeSnapshot a) => string.Create(CultureInfo.InvariantCulture,
        $"{enabled},{b.RawPointer},{b.RawLimit},{b.RawBytes},{b.RawUoh},{b.Formula},{b.Valid},{b.Stable},{b.ManagedThreadId},{b.OsThreadId},{b.QpcBefore},{b.QpcAfter},{a.RawPointer},{a.RawLimit},{a.RawBytes},{a.RawUoh},{a.Formula},{a.Valid},{a.Stable},{a.ManagedThreadId},{a.OsThreadId},{a.QpcBefore},{a.QpcAfter}");

    private bool CounterAgrees()
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        NativeSnapshot snapshot = Read();
        long after = GC.GetAllocatedBytesForCurrentThread();
        return snapshot.Valid && snapshot.Stable && before == after && snapshot.Formula == before;
    }

    private static int Offset(JsonElement types, string type, string field)
    {
        JsonElement element = types.GetProperty(type).GetProperty(field);
        int offset = element.ValueKind == JsonValueKind.Array ? element[0].GetInt32() : element.GetInt32();
        if (offset is < 0 or > 65536) throw new NotSupportedException("Out-of-range cDAC field offset.");
        return offset;
    }

    private static bool Inside(ProcessModule module, nint address, uint length) =>
        (ulong)address >= (ulong)module.BaseAddress && length <= (uint)module.ModuleMemorySize &&
        (ulong)address - (ulong)module.BaseAddress <= (ulong)module.ModuleMemorySize - length;

    private static bool ReadHeader(nint address, out DescriptorHeader value) =>
        ReadHeaderNative(GetCurrentProcess(), address, out value, 40, out nuint count) && count == 40;
    private static bool ReadPointer(nint address, out nint value) =>
        ReadPointerNative(GetCurrentProcess(), address, out value, 8, out nuint count) && count == 8;
    private static bool ReadWord(nint address, out uint value) =>
        ReadWordNative(GetCurrentProcess(), address, out value, 4, out nuint count) && count == 4;
    private static bool ReadWords(nint address, out NativeWords value) =>
        ReadWordsNative(GetCurrentProcess(), address, out value, 32, out nuint count) && count == 32;

    [StructLayout(LayoutKind.Sequential)]
    private struct DescriptorHeader
    {
        internal ulong Magic;
        internal uint Flags, JsonSize;
        internal nint Json;
        internal uint PointerCount, Padding;
        internal nint Pointers;
    }

    // bytes/uoh offsets 16/24 are guarded by exact runtime hash and x64 architecture above.
    // Primary source: dotnet/runtime v10.0.15 src/coreclr/gc/gcinterface.h, gc_alloc_context.
    [StructLayout(LayoutKind.Sequential)]
    private struct NativeWords
    {
        internal ulong Pointer, Limit;
        internal long Bytes, Uoh;
    }

    internal readonly record struct NativeSnapshot(ulong RawPointer, ulong RawLimit, long RawBytes, long RawUoh,
        long Formula, bool Valid, bool Stable, int ManagedThreadId, uint OsThreadId, long QpcBefore, long QpcAfter);

    // Ordinary GC transitions are intentional. The caller must additionally reject snapshots whose
    // QPC intervals overlap GC suspension; equal repeated reads alone do not prove an atomic snapshot.
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", EntryPoint = "GetCurrentProcess", ExactSpelling = true)]
    private static extern nint GetCurrentProcess();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", EntryPoint = "GetCurrentThreadId", ExactSpelling = true)]
    private static extern uint GetCurrentThreadId();
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", EntryPoint = "ReadProcessMemory", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadHeaderNative(nint process, nint address, out DescriptorHeader value, nuint size, out nuint count);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", EntryPoint = "ReadProcessMemory", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadPointerNative(nint process, nint address, out nint value, nuint size, out nuint count);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", EntryPoint = "ReadProcessMemory", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadWordNative(nint process, nint address, out uint value, nuint size, out nuint count);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", EntryPoint = "ReadProcessMemory", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadWordsNative(nint process, nint address, out NativeWords value, nuint size, out nuint count);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [DllImport("kernel32.dll", EntryPoint = "ReadProcessMemory", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadMetadata(nint process, nint address, [Out] byte[] value, nuint size, out nuint count);
}