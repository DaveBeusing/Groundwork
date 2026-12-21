using System.Runtime.InteropServices;

namespace Groundwork.Platform.Windows;

/// <summary>Raises the calling output thread for one device session. Both calls belong to that thread.</summary>
internal interface IWindowsAudioThreadPriority
{
    bool TryEnter();
    void Leave();
}

// Multimedia Class Scheduler Service registration. Failure is not an audio failure:
// the service can be disabled, and output then continues at ordinary priority.
internal sealed partial class WindowsAudioThreadPriority : IWindowsAudioThreadPriority
{
    private nint registration;

    public bool TryEnter()
    {
        if (registration != 0) return true;
        uint taskIndex = 0;
        // avrt.dll is absent on some server installations.
        try { registration = AvSetMmThreadCharacteristics("Pro Audio", ref taskIndex); }
        catch (DllNotFoundException) { return false; }
        return registration != 0;
    }

    public void Leave()
    {
        if (registration == 0) return;
        _ = AvRevertMmThreadCharacteristics(registration);
        registration = 0;
    }

    [LibraryImport("avrt.dll", EntryPoint = "AvSetMmThreadCharacteristicsW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint AvSetMmThreadCharacteristics(string taskName, ref uint taskIndex);
    [LibraryImport("avrt.dll")]
    private static partial int AvRevertMmThreadCharacteristics(nint registration);
}
