using System.Collections;
using Microsoft.Win32.SafeHandles;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Groundwork.Platform.Windows;

internal interface IWindowsAudioDeviceChanges : IDisposable
{
    WaitHandle Changed { get; }
}

// One registration per output owner, independent of endpoint reopen count.
internal sealed unsafe partial class WindowsAudioDeviceChanges : IWindowsAudioDeviceChanges
{
    private readonly WindowsAudioChangeSignal signal = new();
    private nint enumerator, callback;
    private bool initialized, registered, disposed;

    internal WindowsAudioDeviceChanges()
    {
        try
        {
            Marshal.ThrowExceptionForHR(CoInitializeEx(0, 2));
            initialized = true;
            Guid cls = new("bcde0395-e52f-467c-8e3d-c4579291692e"), iid = new("a95664d2-9614-4f35-a746-de8db63617e6");
            nint owner = 0;
            Marshal.ThrowExceptionForHR(CoCreateInstance(&cls, 0, 1, &iid, &owner));
            enumerator = owner;
            callback = ExportCallback(signal);
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, int>)(*(void***)enumerator)[6])(enumerator, callback));
            registered = true;
        }
        catch { Dispose(); throw; }
    }

    internal static nint ExportCallback(WindowsAudioChangeSignal signal)
    {
        nint unknown = NotificationWrappers.Instance.GetOrCreateComInterfaceForObject(signal, CreateComInterfaceFlags.None);
        try
        {
            Guid notification = NotificationWrappers.InterfaceId;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(unknown, in notification, out nint result));
            return result;
        }
        finally { Marshal.Release(unknown); }
    }

    public WaitHandle Changed => signal.Changed;

    public void Dispose()
    {
        if (disposed) return;
        signal.Deactivate();
        // MMDevice registration does not AddRef/Release the callback. Keep our own
        // interface reference and enumerator until successful owner-thread unregister.
        if (registered)
        {
            CheckUnregisterResult(((delegate* unmanaged[Stdcall]<nint, nint, int>)(*(void***)enumerator)[7])(enumerator, callback));
            registered = false;
        }
        if (callback != 0) { Marshal.Release(callback); callback = 0; }
        if (enumerator != 0) { Marshal.Release(enumerator); enumerator = 0; }
        signal.Dispose();
        if (initialized) { CoUninitialize(); initialized = false; }
        disposed = true;
    }

    // Marshal.ThrowExceptionForHR can map HRESULTs to unrelated exception types
    // (for example UnauthorizedAccessException). Cleanup must always enter the
    // owner's retained-custody retry path and preserve the original native code.
    internal static void CheckUnregisterResult(int status)
    {
        if (status < 0) throw new IOException("Unable to unregister audio device notifications.", status);
    }

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint flags);
    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();
    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(Guid* cls, nint outer, uint context, Guid* iid, nint* result);

    private sealed class NotificationWrappers : ComWrappers
    {
        internal static readonly Guid InterfaceId = new("7991eec9-7e89-4d85-8390-6c703cec60c0");
        internal static readonly NotificationWrappers Instance = new();
        private static readonly ComInterfaceEntry* Entry = CreateEntry();

        private static ComInterfaceEntry* CreateEntry()
        {
            var table = (nint*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(NotificationWrappers), 8 * sizeof(nint));
            GetIUnknownImpl(out table[0], out table[1], out table[2]);
            table[3] = (nint)(delegate* unmanaged[Stdcall]<ComInterfaceDispatch*, nint, uint, int>)&StateChanged;
            table[4] = table[5] = (nint)(delegate* unmanaged[Stdcall]<ComInterfaceDispatch*, nint, int>)&DeviceChanged;
            table[6] = (nint)(delegate* unmanaged[Stdcall]<ComInterfaceDispatch*, int, int, nint, int>)&DefaultChanged;
            table[7] = (nint)(delegate* unmanaged[Stdcall]<ComInterfaceDispatch*, nint, PropertyKey, int>)&PropertyChanged;
            var entry = (ComInterfaceEntry*)RuntimeHelpers.AllocateTypeAssociatedMemory(typeof(NotificationWrappers), 2 * sizeof(ComInterfaceEntry));
            entry->IID = InterfaceId;
            entry->Vtable = (nint)table;
            // The exported object's only mutable action is the thread-safe wake signal.
            // Explicit IAgileObject declares it callable from any apartment; no STA pump.
            entry[1].IID = new Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90");
            entry[1].Vtable = (nint)table;
            return entry;
        }

        protected override ComInterfaceEntry* ComputeVtables(object obj, CreateComInterfaceFlags flags, out int count)
        { count = 2; return Entry; }
        protected override object CreateObject(nint externalComObject, CreateObjectFlags flags) => throw new NotSupportedException();
        protected override void ReleaseObjects(IEnumerable objects) => throw new NotSupportedException();

        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int StateChanged(ComInterfaceDispatch* self, nint id, uint state) => 0;
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int DeviceChanged(ComInterfaceDispatch* self, nint id) => 0;
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int PropertyChanged(ComInterfaceDispatch* self, nint id, PropertyKey key) => 0;
        [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
        private static int DefaultChanged(ComInterfaceDispatch* self, int flow, int role, nint id)
        {
            ComInterfaceDispatch.GetInstance<WindowsAudioChangeSignal>(self).Notify(flow, role);
            return 0;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PropertyKey { internal Guid Format; internal uint Id; }
    }
}

// Native callbacks never touch endpoint COM, mixer state or a queue. Auto-reset
// signaling coalesces storms; a SafeHandle lease protects an in-flight close race.
internal sealed partial class WindowsAudioChangeSignal : IDisposable
{
    private readonly AutoResetEvent changed = new(false);
    private int inactive;
    internal WaitHandle Changed => changed;
    internal void Notify(int flow, int role)
    {
        if (flow != 0 || role != 0 || Volatile.Read(ref inactive) != 0) return;
        bool held = false;
        SafeWaitHandle? handle = null;
        try
        {
            handle = changed.SafeWaitHandle;
            handle.DangerousAddRef(ref held);
            if (Volatile.Read(ref inactive) == 0) _ = SetEvent(handle.DangerousGetHandle());
        }
        catch (ObjectDisposedException) { }
        finally { if (held) handle!.DangerousRelease(); }
    }
    internal void Deactivate() => Volatile.Write(ref inactive, 1);
    public void Dispose() { Deactivate(); changed.Dispose(); }
    [LibraryImport("kernel32.dll")]
    private static partial int SetEvent(nint handle);
}

