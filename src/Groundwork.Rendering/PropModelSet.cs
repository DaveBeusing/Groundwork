namespace Groundwork.Rendering;

/// <summary>Models of one stream as one bit each. Selection asks for single models in its inner loops, so the set has two plain
/// words instead of a 128-bit number, whose shifts branch and carry.</summary>
internal readonly record struct PropModelSet(ulong Low, ulong High)
{
    internal const int Capacity = 128;

    internal bool IsEmpty => (Low | High) == 0;

    /// <summary>The first models of a stream.</summary>
    internal static PropModelSet First(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(count, Capacity);
        return new(Word(count), Word(count - 64));

        static ulong Word(int bits) => bits <= 0 ? 0 : bits >= 64 ? ulong.MaxValue : (1UL << bits) - 1;
    }

    internal static PropModelSet Of(int model) => default(PropModelSet).With(model);

    internal bool Contains(int model) => ((model < 64 ? Low : High) >> model & 1) != 0;
    internal PropModelSet With(int model) => model < 64 ? this with { Low = Low | 1UL << model } : this with { High = High | 1UL << model };
    internal PropModelSet Without(int model) => model < 64 ? this with { Low = Low & ~(1UL << model) } : this with { High = High & ~(1UL << model) };
    internal bool Intersects(in PropModelSet other) => (Low & other.Low | High & other.High) != 0;
    /// <summary>Whether no model is missing in the other set.</summary>
    internal bool IsWithin(in PropModelSet other) => (Low & ~other.Low | High & ~other.High) == 0;

    public static PropModelSet operator &(PropModelSet left, PropModelSet right) => new(left.Low & right.Low, left.High & right.High);
}
