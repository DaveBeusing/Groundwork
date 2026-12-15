namespace Groundwork.Audio;

/// <summary>Construction-time bounds. Pilot defaults are not live-device qualification.</summary>
public sealed record AudioMixerOptions(
    int VoiceCapacity = 32,
    int SampleRate = 48_000,
    int MaximumBlockFrames = 256,
    int CommandCapacity = 256,
    int BusCount = 4);

/// <summary>Monotonic identity scoped to the mixer which issued it; zero is invalid.</summary>
public readonly record struct AudioVoiceId(long Value);

/// <summary>Consumer-owner snapshot, read after Render or while that owner is quiescent.</summary>
public readonly record struct AudioMixerStatistics(
    int ActiveVoices, long StartedVoices, long RefusedVoices, long EvictedVoices,
    AudioVoiceId LastStarted, AudioVoiceId LastEvicted);
