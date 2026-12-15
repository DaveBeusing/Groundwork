using Groundwork.Audio;

namespace Groundwork.Platform.Windows;

// The deadline-sensitive packet path returns raw status on device failure. Setup and
// recovery run elsewhere; even disconnect/malformed-device paths allocate no exception.
internal static unsafe class WindowsAudioBufferFill
{
    internal const int InvalidPacket = unchecked((int)0x8000FFFF);
    internal const int NullPacket = unchecked((int)0x80004003);

    internal static int Fill(SpatialAudioMixer mixer, IWindowsAudioBuffer buffer, uint capacity)
    {
        if (capacity is 0 or > 16384) return InvalidPacket;
        int status = buffer.GetPadding(out uint padding);
        if (status < 0) return status;
        if (padding > capacity) return InvalidPacket;
        uint available = capacity - padding;
        if (available == 0) return 0;
        status = buffer.GetBuffer(available, out nint output);
        if (status < 0) return status;
        int firstFailure = 0;
        uint flags = 2;
        try
        {
            if (output == 0) firstFailure = NullPacket;
            else
            {
                var stereo = new Span<float>((void*)output, (int)available * 2);
                int maximum = mixer.Options.MaximumBlockFrames * 2;
                while (!stereo.IsEmpty)
                {
                    int count = Math.Min(stereo.Length, maximum);
                    mixer.Render(stereo[..count]);
                    stereo = stereo[count..];
                }
                flags = 0;
            }
        }
        finally
        {
            int release = buffer.ReleaseBuffer(available, flags);
            if (firstFailure >= 0 && release < 0) firstFailure = release;
        }
        return firstFailure;
    }
}

internal interface IWindowsAudioBuffer
{
    int GetPadding(out uint padding);
    int GetBuffer(uint frames, out nint data);
    int ReleaseBuffer(uint frames, uint flags);
}
