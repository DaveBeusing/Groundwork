using System.Numerics;

namespace Groundwork.Rendering;

public enum RenderParticleKind
{
    /// <summary>A soft puff that takes the light of sun and sky and fades where it touches the scene.</summary>
    Dust,
    /// <summary>A streak along its way that shines on its own and cools down.</summary>
    Spark,
    /// <summary>A small solid piece that tumbles in the light of sun and sky.</summary>
    Chip,
}

/// <summary>Parts that start together at one place. All values are in metres, seconds and linear colors. Directions are
/// those of the scene.</summary>
/// <param name="Count">Parts of this burst.</param>
/// <param name="Position">Middle of the start in the frame of the pool, such as from the centre of a planet.</param>
/// <param name="Direction">Unit direction in which the parts leave.</param>
/// <param name="Seed">The same seed gives the same parts.</param>
public readonly record struct RenderParticleBurst(RenderParticleKind Kind, int Count, PropPoint Position, Vector3 Direction, uint Seed)
{
    public const float MaximumSpeed = 200, MaximumRadius = 100, MaximumSize = 20, MaximumRadiance = 1024;
    public const float MaximumLifeSeconds = 60, MaximumEmissionSeconds = 60;

    /// <summary>Parts start anywhere in a ball with this radius.</summary>
    public float RadiusMeters { get; init; }
    /// <summary>Cosine of the widest angle to <see cref="Direction"/>. 1 is a ray, 0 half a ball and -1 a ball.</summary>
    public float SpreadCosine { get; init; } = 1;
    /// <summary>Slowest and fastest start in metres per second.</summary>
    public Vector2 Speed { get; init; }
    /// <summary>Shortest and longest life.</summary>
    public Vector2 LifeSeconds { get; init; } = Vector2.One;
    /// <summary>The parts start one after the other during this time.</summary>
    public float EmissionSeconds { get; init; }
    /// <summary>Acceleration toward the ground in metres per second squared.</summary>
    public Vector3 Gravity { get; init; }
    /// <summary>Share of the speed against the air that is lost per second, for small shares.</summary>
    public float Drag { get; init; }
    /// <summary>Speed of the air. Parts without drag do not feel it.</summary>
    public Vector3 Wind { get; init; }
    /// <summary>Speed of the eddies in the air. They have no sources, so parts neither gather nor thin out.</summary>
    public float Turbulence { get; init; }
    /// <summary>Width at the start and at the end. Most of the growth is early.</summary>
    public Vector2 SizeMeters { get; init; } = new(0.1f);
    /// <summary>Albedo of dust and chips, or the radiance of a spark at its start.</summary>
    public Vector3 Color { get; init; } = Vector3.One;
    /// <summary>Of dust in the middle of a part.</summary>
    public float Opacity { get; init; } = 1;
    /// <summary>Share of the speed against a surface that is left after it, from 0 to 1.</summary>
    public float Bounce { get; init; }
    /// <summary>Share of the speed along a surface that one contact takes, from 0 to 1.</summary>
    public float Friction { get; init; }

    public RenderParticleBurst() : this(default, 0, default, default, 0) { }

    internal bool IsValid => Kind is >= RenderParticleKind.Dust and <= RenderParticleKind.Chip && Count is > 0 and <= RenderParticlePool.Capacity &&
        Position.IsValid && MathF.Abs(Direction.LengthSquared() - 1) <= 0.0001f && Within(RadiusMeters, MaximumRadius) && SpreadCosine is >= -1 and <= 1 &&
        Range(Speed, 0, MaximumSpeed) && Range(LifeSeconds, RenderParticlePool.StepSeconds, MaximumLifeSeconds) && Within(EmissionSeconds, MaximumEmissionSeconds) &&
        Gravity.Length() <= 1000 && Within(Drag, 1000) && Wind.Length() <= MaximumSpeed && Within(Turbulence, MaximumSpeed) &&
        SizeMeters.X is > 0 and <= MaximumSize && SizeMeters.Y is > 0 and <= MaximumSize &&
        Within(Color.X, Brightest) && Within(Color.Y, Brightest) && Within(Color.Z, Brightest) &&
        Within(Opacity, 1) && Within(Bounce, 1) && Within(Friction, 1);

    private float Brightest => Kind == RenderParticleKind.Spark ? MaximumRadiance : 1;
    private static bool Within(float value, float most) => value >= 0 && value <= most;
    private static bool Range(Vector2 value, float low, float high) => value.X >= low && value.Y >= value.X && value.Y <= high;
}

/// <summary>Where the parts of a scene live. The host sends bursts and moves time on. The graphics card moves the parts.</summary>
/// <remarks>Count, life and place in the pool follow from the calls alone, so they are the same on every machine and need no
/// answer from the graphics card. Use one pool for one renderer. Not safe for several threads; the captured frames are.</remarks>
public sealed class RenderParticlePool
{
    /// <summary>Most parts at once. A burst takes whole blocks.</summary>
    public const int Capacity = 65_536;
    public const int BlockParts = 64;
    /// <summary>Most bursts at once.</summary>
    public const int MaximumBursts = 256;
    public const int StepsPerSecond = 60;
    public const float StepSeconds = 1f / StepsPerSecond;
    /// <summary>Most steps between two captured frames. Without this limit a burst could start and miss its first image.</summary>
    internal const int StepsPerFrame = 8;
    internal const int Blocks = Capacity / BlockParts;
    private static int s_serials;
    private readonly List<LiveBurst> _bursts = [];
    private readonly bool[] _taken = new bool[Blocks];
    private int _free = Blocks;
    private long _step;
    private double _rest;
    private long _unseen;
    private RenderParticleBlocks? _captured;

    internal readonly record struct LiveBurst(RenderParticleBurst Burst, uint Serial, long Birth, long End, int[] Blocks);

    /// <summary>Parts that a new burst can still get.</summary>
    public int FreeParts => _bursts.Count == MaximumBursts ? 0 : _free * BlockParts;
    public int BurstCount => _bursts.Count;

    /// <summary>Starts a burst and returns how many of its parts found room. A full pool drops the last ones first and never an
    /// older part.</summary>
    public int Emit(in RenderParticleBurst burst)
    {
        if (!burst.IsValid)
            throw new ArgumentException("A burst has a value outside its limits.", nameof(burst));
        var count = Math.Min(burst.Count, FreeParts);
        if (count == 0)
            return 0;
        var blocks = new int[(count + BlockParts - 1) / BlockParts];
        for (int index = 0, block = 0; index < blocks.Length; block++)
            if (!_taken[block])
            {
                _taken[block] = true;
                blocks[index++] = block;
            }
        _free -= blocks.Length;
        // Zero marks a place that no burst has used.
        uint serial;
        do serial = unchecked((uint)Interlocked.Increment(ref s_serials));
        while (serial == 0);
        _bursts.Add(new(burst with { Count = count }, serial, _step,
            _step + ParticleMotion.Steps(burst.EmissionSeconds) + ParticleMotion.LifeSteps(burst).Y + 1, blocks));
        _captured = null;
        return count;
    }

    /// <summary>Moves time on. It stands still during a pause. Between two captured frames it moves by at most 8 steps, about
    /// 0.13 s. After a longer wait the parts go on where the last image showed them.</summary>
    public void Advance(double seconds)
    {
        if (!(seconds is >= 0 and <= 1e6))
            throw new ArgumentOutOfRangeException(nameof(seconds));
        var steps = _rest + seconds * StepsPerSecond;
        // A hair of rounding must not hold a step back, or every second image of 30 in a second would move differently.
        var whole = Math.Floor(steps + 1e-6);
        _rest = Math.Max(0, steps - whole);
        if (whole > StepsPerFrame - _unseen)
            (whole, _rest) = (StepsPerFrame - _unseen, 0);
        _unseen += (long)whole;
        _step += (long)whole;
        for (var index = _bursts.Count - 1; index >= 0; index--)
            if (_bursts[index].End <= _step)
                Remove(index);
    }

    /// <summary>Ends all parts at once, such as after a jump to another place.</summary>
    public void Clear()
    {
        for (var index = _bursts.Count - 1; index >= 0; index--)
            Remove(index);
    }

    /// <summary>The parts of one frame for a camera at this place in the frame of the pool. Null without any part.</summary>
    public RenderParticles? Capture(PropPoint eye)
    {
        if (!eye.IsValid)
            throw new ArgumentOutOfRangeException(nameof(eye));
        _unseen = 0;
        return _bursts.Count == 0 ? null : new(_captured ??= new(_bursts), _step, (float)(_rest * StepSeconds), eye);
    }

    private void Remove(int index)
    {
        foreach (var block in _bursts[index].Blocks)
            _taken[block] = false;
        _free += _bursts[index].Blocks.Length;
        _bursts.RemoveAt(index);
        _captured = null;
    }
}

/// <summary>Live bursts, the oldest first. Frames share them until one starts or ends.</summary>
internal sealed class RenderParticleBlocks
{
    internal RenderParticleBlocks(List<RenderParticlePool.LiveBurst> bursts)
    {
        Bursts = [.. bursts];
        var blocks = new List<ParticleBlock>();
        for (var burst = 0; burst < Bursts.Length; burst++)
            for (var index = 0; index < Bursts[burst].Blocks.Length; index++)
                blocks.Add(new((uint)(Bursts[burst].Blocks[index] | burst << 16), (uint)(index * RenderParticlePool.BlockParts)));
        Blocks = [.. blocks];
    }

    internal RenderParticlePool.LiveBurst[] Bursts { get; }
    internal ParticleBlock[] Blocks { get; }
}

/// <summary>All parts of one frame. Immutable. Only the scene color output draws them.</summary>
public sealed class RenderParticles
{
    internal RenderParticles(RenderParticleBlocks live, long step, float ahead, PropPoint eye) => (Live, Step, AheadSeconds, Eye) = (live, step, ahead, eye);

    internal RenderParticleBlocks Live { get; }
    internal long Step { get; }
    /// <summary>Time since the last whole step. Parts are drawn this far along their way.</summary>
    internal float AheadSeconds { get; }
    public PropPoint Eye { get; }
}
