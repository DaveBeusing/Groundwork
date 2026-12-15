using System.Numerics;

namespace Groundwork.Audio;

/// <summary>
/// Single command producer, single render consumer. Construction copies the clip catalogue.
/// Render consumes a frozen bounded command prefix, uses no heap allocation, I/O, waits or locks.
/// Concurrent producers or concurrent Render calls are outside this ownership contract.
/// </summary>
public sealed class SpatialAudioMixer
{
    public const int MaximumClips = 64;
    public const int MaximumTotalSamples = 1_920_000;
    private readonly AudioMixerOptions options;
    private readonly PcmClip[] clips;
    private readonly Command[] commands;
    private readonly Voice[] voices;
    private readonly float[] buses;
    private long written;
    private long consumed;
    private long nextId;
    private long queueRefusals;
    private long started;
    private long refused;
    private long evicted;
    private AudioVoiceId lastStarted;
    private AudioVoiceId lastEvicted;
    private Vector3 listener;
    private Vector3 right = Vector3.UnitX;
    private float masterGain = 1;
    private bool muted;
    private int outputSilenced;

    public SpatialAudioMixer(AudioMixerOptions options, ReadOnlySpan<PcmClip> clips)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.VoiceCapacity is < 1 or > 256 || options.SampleRate is < 8_000 or > 192_000 ||
            options.MaximumBlockFrames is < 1 or > 4_096 || options.CommandCapacity is < 1 or > 4_096 ||
            options.BusCount is < 1 or > 16)
            throw new ArgumentOutOfRangeException(nameof(options));
        if (clips.IsEmpty || clips.Length > MaximumClips)
            throw new ArgumentOutOfRangeException(nameof(clips));
        long samples = 0;
        foreach (PcmClip clip in clips)
        {
            if (clip is null || clip.SampleRate != options.SampleRate)
                throw new ArgumentException("Clips must be present and match the mixer sample rate.", nameof(clips));
            samples += clip.SampleCount;
        }
        if (samples > MaximumTotalSamples)
            throw new ArgumentException("PCM catalogue exceeds the resident sample bound.", nameof(clips));
        this.options = options;
        this.clips = clips.ToArray();
        commands = new Command[options.CommandCapacity];
        voices = new Voice[options.VoiceCapacity];
        buses = new float[options.BusCount];
        Array.Fill(buses, 1);
    }

    public AudioMixerOptions Options => options;
    public long QueueRefusals => Volatile.Read(ref queueRefusals);

    /// <summary>Queue admission only. Voice admission occurs at the next render block.</summary>
    public bool TryPlay(int clip, Vector3 position, float radius, float gain, int bus,
        byte priority, bool loop, out AudioVoiceId id)
    {
        id = default;
        if ((uint)clip >= (uint)clips.Length || !Finite(position) || !float.IsFinite(radius) ||
            radius <= 0 || !Gain(gain) || (uint)bus >= (uint)buses.Length || nextId == long.MaxValue)
            return false;
        var candidate = new AudioVoiceId(nextId + 1);
        if (!Enqueue(new Command { Kind = Kind.Play, Id = candidate, Clip = clip,
            Position = position, Radius = radius, Gain = gain, Bus = bus, Priority = priority, Loop = loop }))
            return false;
        nextId++;
        id = candidate;
        return true;
    }

    public bool TryStop(AudioVoiceId id) => id.Value > 0 && Enqueue(new Command { Kind = Kind.Stop, Id = id });

    public bool TrySetPosition(AudioVoiceId id, Vector3 position) => id.Value > 0 && Finite(position) &&
        Enqueue(new Command { Kind = Kind.Position, Id = id, Position = position });

    /// <summary>Positions share caller-owned coordinates. Right need not be normalized.</summary>
    public bool TrySetListener(Vector3 position, Vector3 listenerRight)
    {
        if (!Finite(position) || !Finite(listenerRight)) return false;
        double length = Math.Sqrt((double)listenerRight.X * listenerRight.X +
            (double)listenerRight.Y * listenerRight.Y + (double)listenerRight.Z * listenerRight.Z);
        if (length < 1e-12) return false;
        return Enqueue(new Command { Kind = Kind.Listener, Position = position,
            Right = new Vector3((float)(listenerRight.X / length), (float)(listenerRight.Y / length),
                (float)(listenerRight.Z / length)) });
    }

    public bool TrySetBusGain(int bus, float gain) => (uint)bus < (uint)buses.Length && Gain(gain) &&
        Enqueue(new Command { Kind = Kind.BusGain, Bus = bus, Gain = gain });

    public bool TrySetMasterGain(float gain) => Gain(gain) && Enqueue(new Command { Kind = Kind.MasterGain, Gain = gain });
    public bool TrySetMuted(bool value) => Enqueue(new Command { Kind = Kind.Mute, Loop = value });

    /// <summary>
    /// Producer-owned output gate independent of queue admission. A nonempty render block
    /// snapshots this value before its command prefix; queued controls cannot override it.
    /// Voices and queued commands continue advancing while silenced. Releasing this gate
    /// preserves queued mute/gain settings. Samples already submitted to a device are unaffected.
    /// </summary>
    public void SetOutputSilenced(bool value) => Volatile.Write(ref outputSilenced, value ? 1 : 0);

    /// <summary>Interleaved stereo. Zero frames are valid; no commands are consumed in that case.</summary>
    public void Render(Span<float> stereo)
    {
        if ((stereo.Length & 1) != 0 || stereo.Length / 2 > options.MaximumBlockFrames)
            throw new ArgumentException("Output must be bounded interleaved stereo.", nameof(stereo));
        if (stereo.IsEmpty) return;
        stereo.Clear();
        // Read the gate before the queue prefix: observing a producer's release
        // also acquires its preceding Stop/settings admissions before this prefix.
        bool silence = Volatile.Read(ref outputSilenced) != 0;
        // Snapshot once: a live producer cannot extend this callback's work.
        long end = Volatile.Read(ref written);
        long cursor = consumed;
        while (cursor < end)
        {
            Apply(commands[(int)(cursor % commands.Length)]);
            cursor++;
        }
        Volatile.Write(ref consumed, cursor);
        for (int index = 0; index < voices.Length; index++)
        {
            ref Voice voice = ref voices[index];
            if (voice.Id.Value == 0) continue;
            SpatialGains(in voice, silence, out float left, out float rightGain);
            ReadOnlySpan<float> samples = clips[voice.Clip].Samples;
            for (int frame = 0; frame < stereo.Length / 2; frame++)
            {
                float sample = samples[voice.Cursor++];
                stereo[frame * 2] += sample * left;
                stereo[frame * 2 + 1] += sample * rightGain;
                if (voice.Cursor == samples.Length)
                {
                    if (voice.Loop) voice.Cursor = 0;
                    else { voice = default; break; }
                }
            }
        }
        foreach (ref float sample in stereo)
            sample = Math.Clamp(sample, -1, 1);
    }

    public AudioMixerStatistics GetStatistics()
    {
        int active = 0;
        foreach (ref readonly Voice voice in voices.AsSpan())
            if (voice.Id.Value != 0) active++;
        return new(active, started, refused, evicted, lastStarted, lastEvicted);
    }

    public bool IsActive(AudioVoiceId id)
    {
        if (id.Value <= 0) return false;
        foreach (ref readonly Voice voice in voices.AsSpan())
            if (voice.Id == id) return true;
        return false;
    }

    private bool Enqueue(Command command)
    {
        long write = written;
        if (write == long.MaxValue || write - Volatile.Read(ref consumed) >= commands.Length)
        {
            if (queueRefusals != long.MaxValue) Volatile.Write(ref queueRefusals, queueRefusals + 1);
            return false;
        }
        commands[(int)(write % commands.Length)] = command;
        Volatile.Write(ref written, write + 1);
        return true;
    }

    private void Apply(Command command)
    {
        switch (command.Kind)
        {
            case Kind.Play: Admit(command); break;
            case Kind.Listener: listener = command.Position; right = command.Right; break;
            case Kind.BusGain: buses[command.Bus] = command.Gain; break;
            case Kind.MasterGain: masterGain = command.Gain; break;
            case Kind.Mute: muted = command.Loop; break;
            default:
                for (int i = 0; i < voices.Length; i++)
                {
                    if (voices[i].Id != command.Id) continue;
                    if (command.Kind == Kind.Stop) voices[i] = default;
                    else voices[i].Position = command.Position;
                    break;
                }
                break;
        }
    }

    private void Admit(Command command)
    {
        int selected = -1;
        for (int i = 0; i < voices.Length; i++)
        {
            if (voices[i].Id.Value == 0) { selected = i; break; }
            if (selected < 0 || voices[i].Priority < voices[selected].Priority ||
                (voices[i].Priority == voices[selected].Priority && voices[i].Id.Value < voices[selected].Id.Value))
                selected = i;
        }
        if (voices[selected].Id.Value != 0)
        {
            if (command.Priority < voices[selected].Priority) { refused++; return; }
            lastEvicted = voices[selected].Id;
            evicted++;
        }
        voices[selected] = new Voice { Id = command.Id, Clip = command.Clip, Position = command.Position,
            Radius = command.Radius, Gain = command.Gain, Bus = command.Bus, Priority = command.Priority, Loop = command.Loop };
        lastStarted = command.Id;
        started++;
    }

    private void SpatialGains(in Voice voice, bool silence, out float left, out float rightGain)
    {
        double dx = (double)voice.Position.X - listener.X;
        double dy = (double)voice.Position.Y - listener.Y;
        double dz = (double)voice.Position.Z - listener.Z;
        double distance = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        double pan = distance > 0 ? Math.Clamp((dx * right.X + dy * right.Y + dz * right.Z) / distance, -1, 1) : 0;
        double gain = muted || silence ? 0 : voice.Gain * buses[voice.Bus] * masterGain * Math.Max(0, 1 - distance / voice.Radius);
        left = (float)(gain * Math.Sqrt((1 - pan) * 0.5));
        rightGain = (float)(gain * Math.Sqrt((1 + pan) * 0.5));
    }

    private static bool Gain(float value) => float.IsFinite(value) && value is >= 0 and <= 1;
    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    private enum Kind { Play, Stop, Position, Listener, BusGain, MasterGain, Mute }
    private struct Command
    {
        internal Kind Kind;
        internal AudioVoiceId Id;
        internal int Clip, Bus;
        internal Vector3 Position, Right;
        internal float Radius, Gain;
        internal byte Priority;
        internal bool Loop;
    }
    private struct Voice
    {
        internal AudioVoiceId Id;
        internal int Clip, Bus, Cursor;
        internal Vector3 Position;
        internal float Radius, Gain;
        internal byte Priority;
        internal bool Loop;
    }
}
