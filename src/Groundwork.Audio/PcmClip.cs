namespace Groundwork.Audio;

/// <summary>Owned, immutable mono float PCM. Decode/load before starting the render owner.</summary>
public sealed class PcmClip
{
    public const int MaximumSamples = 480_000;
    internal readonly float[] Samples;

    public PcmClip(ReadOnlySpan<float> samples, int sampleRate = 48_000)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(sampleRate, 8_000);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(sampleRate, 192_000);
        if (samples.IsEmpty || samples.Length > MaximumSamples)
            throw new ArgumentOutOfRangeException(nameof(samples));
        foreach (float sample in samples)
            if (!float.IsFinite(sample) || sample < -1 || sample > 1)
                throw new ArgumentException("PCM samples must be finite and normalized.", nameof(samples));
        Samples = samples.ToArray();
        SampleRate = sampleRate;
    }

    public int SampleRate { get; }
    public int SampleCount => Samples.Length;
}
