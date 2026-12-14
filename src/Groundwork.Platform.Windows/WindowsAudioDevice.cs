using System.Runtime.InteropServices;
using Groundwork.Audio;

namespace Groundwork.Platform.Windows;

// Narrow WASAPI shared/event adapter. All COM pointers and the endpoint buffer are
// owned and released on the output STA. No RCWs or per-buffer managed objects.
internal sealed unsafe partial class WindowsAudioDevice : IWindowsAudioDevice
{
    private readonly EventWaitHandle ready = new(false, EventResetMode.AutoReset);
    private nint enumerator, endpoint, client, renderer;
    private uint frames;
    private bool initialized, started, disposed;
    private static readonly Guid EnumeratorClass = new("bcde0395-e52f-467c-8e3d-c4579291692e");
    private static readonly Guid EnumeratorInterface = new("a95664d2-9614-4f35-a746-de8db63617e6");
    private static readonly Guid ClientInterface = new("1cb9ad4c-dbfa-4c32-b178-c2f568a703b2");
    private static readonly Guid RenderInterface = new("f294acfc-3146-4483-a7bf-addca7c260e2");

    internal WindowsAudioDevice(int sampleRate)
    {
        try
        {
            Check(CoInitializeEx(0, 2));
            initialized = true;
            Guid cls = EnumeratorClass, iid = EnumeratorInterface;
            nint owner = 0;
            Check(CoCreateInstance(&cls, 0, 1, &iid, &owner));
            enumerator = owner;
            nint device = 0;
            // IMMDeviceEnumerator::GetDefaultAudioEndpoint(eRender, eConsole).
            Check(((delegate* unmanaged[Stdcall]<nint, int, int, nint*, int>)Table(enumerator)[4])(enumerator, 0, 0, &device));
            endpoint = device;
            iid = ClientInterface;
            nint audio = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, uint, nint, nint*, int>)Table(endpoint)[3])(endpoint, &iid, 1, 0, &audio));
            client = audio;
            // Explicit stereo float client format; shared audio engine performs device
            // conversion. The negotiated endpoint size is independent of offline blocks.
            var format = new WaveFormat { Tag = 3, Channels = 2, SampleRate = (uint)sampleRate,
                AverageBytesPerSecond = checked((uint)sampleRate * 8), BlockAlign = 8, Bits = 32 };
            const uint flags = 0x80000000u | 0x08000000u | 0x00040000u;
            Check(((delegate* unmanaged[Stdcall]<nint, int, uint, long, long, WaveFormat*, Guid*, int>)Table(client)[3])
                (client, 0, flags, 0, 0, &format, null));
            uint size = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, uint*, int>)Table(client)[4])(client, &size));
            if (size is 0 or > 16384) throw new NotSupportedException("Audio endpoint buffer exceeds the bounded adapter capacity.");
            frames = size;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)Table(client)[13])(client, ready.SafeWaitHandle.DangerousGetHandle()));
            iid = RenderInterface;
            nint render = 0;
            Check(((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Table(client)[14])(client, &iid, &render));
            renderer = render;
        }
        catch { Dispose(); throw; }
    }

    public WaitHandle Ready => ready;

    public void Start()
    {
        Check(((delegate* unmanaged[Stdcall]<nint, int>)Table(client)[10])(client));
        started = true;
    }

    public void Fill(SpatialAudioMixer mixer)
    {
        uint padding = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, uint*, int>)Table(client)[6])(client, &padding));
        if (padding > frames) throw new IOException("Audio endpoint reported invalid padding.");
        uint available = frames - padding;
        if (available == 0) return;
        float* output = null;
        Check(((delegate* unmanaged[Stdcall]<nint, uint, float**, int>)Table(renderer)[3])(renderer, available, &output));
        uint releaseFlags = 2; // If filling fails, release this packet as silence.
        try
        {
            if (output == null) throw new IOException("Audio endpoint returned an empty packet.");
            var stereo = new Span<float>(output, checked((int)available * 2));
            int maximum = mixer.Options.MaximumBlockFrames * 2;
            while (!stereo.IsEmpty)
            {
                int count = Math.Min(stereo.Length, maximum);
                mixer.Render(stereo[..count]);
                stereo = stereo[count..];
            }
            releaseFlags = 0;
        }
        finally
        {
            Check(((delegate* unmanaged[Stdcall]<nint, uint, uint, int>)Table(renderer)[4])(renderer, available, releaseFlags));
            GC.KeepAlive(ready);
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (started && client != 0) _ = ((delegate* unmanaged[Stdcall]<nint, int>)Table(client)[11])(client);
        Release(ref renderer); Release(ref client); Release(ref endpoint); Release(ref enumerator);
        // WASAPI can signal only while its client exists; close the event last.
        ready.Dispose();
        if (initialized) CoUninitialize();
    }

    private static void** Table(nint pointer) => *(void***)pointer;
    private static void Release(ref nint pointer)
    {
        if (pointer == 0) return;
        _ = ((delegate* unmanaged[Stdcall]<nint, uint>)Table(pointer)[2])(pointer);
        pointer = 0;
    }
    private static void Check(int status) { if (status < 0) Marshal.ThrowExceptionForHR(status); }
    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WaveFormat
    {
        internal ushort Tag, Channels;
        internal uint SampleRate, AverageBytesPerSecond;
        internal ushort BlockAlign, Bits, Extra;
    }
    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint reserved, uint flags);
    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();
    [LibraryImport("ole32.dll")]
    private static partial int CoCreateInstance(Guid* cls, nint outer, uint context, Guid* iid, nint* result);
}
