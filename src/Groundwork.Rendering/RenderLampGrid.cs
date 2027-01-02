using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering;

/// <summary>Sorts the lamps of a frame into 16 x 9 tiles and 24 slices of depth, so that a pixel computes only those near it.</summary>
/// <remarks>
/// <para>The cells of a lamp form a box. So each column, row and slice holds one bit for each lamp, and the lamps of a cell are
/// the bits that its three sets share. No cell has a limit of its own.</para>
/// <para><see cref="Bytes"/> is the buffer that Lamps.hlsli reads, and <see cref="Light"/> is its CPU reference. An instance
/// allocates only when it is created.</para>
/// </remarks>
internal sealed class RenderLampGrid
{
    internal const int MaximumLamps = 256, MaximumInputs = 1024;
    internal const int Columns = 16, Rows = 9, Slices = 24;
    internal const int ByteLength = ShadowOffset + 48;
    private const int MaskOffset = 32, MaskBytes = MaximumLamps / 8, MaskWords = MaskBytes / 4;
    private const int LampOffset = MaskOffset + (Columns + Rows + Slices) * MaskBytes;
    // The number of the lamp in each row of the atlas, then both terms of their depth.
    private const int ShadowOffset = LampOffset + MaximumLamps * 48;
    // A lamp keeps its shadow until another one is this much stronger, so that the shadow does not jump between equal lamps.
    private const float KeepShadow = 1.5f;
    // The first slice ends here, and the last one starts at the second depth and never ends.
    private const float FirstMeters = 0.5f, LastMeters = 200;
    // Cells are taken a little too large, for rounding in the shader and images that are shifted by a part of a pixel.
    private const float Margin = 0.002f;
    // A lamp is no point. Closer than this its light stays the same.
    private const float LeastSquared = 0.01f;
    // White in every exposure, and small enough for the half floats of the scene with the glint of a smooth surface.
    internal const float BrightestLight = 4096;

    private static readonly float SliceScale = (Slices - 2) / MathF.Log2(LastMeters / FirstMeters);
    private static readonly float SliceShift = 1 - SliceScale * MathF.Log2(FirstMeters);

    [StructLayout(LayoutKind.Sequential)]
    private struct Packed
    {
        internal Vector3 Position;
        internal float InverseSquaredRange;
        internal Vector3 Color;
        internal float ConeScale;
        internal Vector3 Direction;
        internal float ConeShift;
    }

    // A slot that is not active remembers its last lamp, whose map is still in the atlas.
    private record struct Slot(RenderLampShadow Shadow, uint Id, bool Active);

    private readonly record struct Choice(float Score, int Index, uint Cells) : IComparable<Choice>
    {
        // The strongest first. Equal ones keep the order of the host.
        public int CompareTo(Choice other) => Score != other.Score ? other.Score.CompareTo(Score) : Index.CompareTo(other.Index);
    }

    private readonly byte[] _bytes = new byte[ByteLength];
    private readonly Choice[] _choices = new Choice[MaximumInputs];
    private readonly Slot[] _slots = new Slot[RenderLampShadow.Lamps];

    /// <summary>Lamps that the image can show.</summary>
    internal int Count { get; private set; }

    /// <summary>Lamps that the image could show and that did not fit.</summary>
    internal int Dropped { get; private set; }

    internal ReadOnlySpan<byte> Bytes => _bytes;

    /// <summary>Whether <see cref="Bytes"/> names a lamp with a shadow.</summary>
    internal bool HasShadows { get; private set; }

    /// <summary>The lamp whose shadow belongs into a row of the atlas, or null for a row that this image does not need.</summary>
    internal RenderLampShadow? Shadow(int row) => _slots[row] is { Active: true } slot ? slot.Shadow : null;
    private Span<Packed> Lamps => MemoryMarshal.Cast<byte, Packed>(_bytes.AsSpan(LampOffset, MaximumLamps * 48));
    private Span<uint> Masks => MemoryMarshal.Cast<byte, uint>(_bytes.AsSpan(MaskOffset, LampOffset - MaskOffset));

    /// <param name="viewProjection">From local metres to clip space for row vectors. Its W is the depth in metres.</param>
    /// <param name="eye">Place of the camera in local metres.</param>
    /// <param name="shadows">Chooses the lamps with a shadow. Without it no lamp gets one, and the earlier choice stays.</param>
    internal void Build(ReadOnlySpan<RenderLamp> lamps, in Matrix4x4 viewProjection, Vector3 eye, int width, int height, bool shadows = false)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(lamps.Length, MaximumInputs, nameof(lamps));
        // The planes between two columns or rows pass through the eye. Their distance to a lamp is linear in its place.
        Span<Vector4> planes = stackalloc Vector4[Columns + 1 + Rows + 1];
        var x = new Vector4(viewProjection.M11, viewProjection.M21, viewProjection.M31, viewProjection.M41);
        var y = new Vector4(viewProjection.M12, viewProjection.M22, viewProjection.M32, viewProjection.M42);
        var depth = new Vector4(viewProjection.M14, viewProjection.M24, viewProjection.M34, viewProjection.M44);
        for (var column = 0; column <= Columns; column++)
            planes[column] = Unit(x - depth * (2f * column / Columns - 1));
        for (var row = 0; row <= Rows; row++)
            planes[Columns + 1 + row] = Unit(depth * (1 - 2f * row / Rows) - y);

        var count = 0;
        for (var index = 0; index < lamps.Length; index++)
        {
            ref readonly var lamp = ref lamps[index];
            var away = Vector3.DistanceSquared(lamp.Position, eye);
            var brightness = Vector3.Dot(lamp.Color, new(0.2126f, 0.7152f, 0.0722f));
            if (brightness <= 0)
                continue;
            var place = new Vector4(lamp.Position, 1);
            var reach = lamp.RangeMeters + Margin * (MathF.Sqrt(away) + lamp.RangeMeters);
            var middle = Vector4.Dot(place, depth);
            if (middle + reach <= 0 ||
                !Find(planes[..(Columns + 1)], place, reach, out var left, out var right) ||
                !Find(planes[(Columns + 1)..], place, reach, out var top, out var bottom))
                continue;
            var cells = (uint)(left | right << 4 | top << 8 | bottom << 12 | Slice(middle - reach) << 16 | Slice(middle + reach) << 21);
            _choices[count++] = new(brightness / (1 + away), index, cells);
        }

        var choices = _choices.AsSpan(0, count);
        choices.Sort();
        (Count, Dropped) = (Math.Min(count, MaximumLamps), Math.Max(count - MaximumLamps, 0));
        var header = MemoryMarshal.Cast<byte, float>(_bytes.AsSpan(0, MaskOffset));
        header[0] = Count;
        HasShadows = shadows && ChooseShadows(lamps, choices[..Count]);
        header[3] = HasShadows ? 1 : 0;
        (header[1], header[2]) = (SliceScale, SliceShift);
        (header[4], header[5]) = ((float)Columns / width, (float)Rows / height);
        var masks = Masks;
        masks.Clear();
        for (var number = 0; number < Count; number++)
        {
            var (_, index, cells) = choices[number];
            Lamps[number] = Pack(lamps[index]);
            Mark(masks, 0, (int)(cells & 15), (int)(cells >> 4 & 15), number);
            Mark(masks, Columns, (int)(cells >> 8 & 15), (int)(cells >> 12 & 15), number);
            Mark(masks, Columns + Rows, (int)(cells >> 16 & 31), (int)(cells >> 21 & 31), number);
        }
    }

    private bool ChooseShadows(ReadOnlySpan<RenderLamp> lamps, ReadOnlySpan<Choice> choices)
    {
        const int rows = RenderLampShadow.Lamps;
        Span<(float Score, int Number)> best = stackalloc (float, int)[rows];
        best.Fill((-1, -1));
        for (var number = 0; number < choices.Length; number++)
        {
            ref readonly var lamp = ref lamps[choices[number].Index];
            if (!lamp.CastsShadow)
                continue;
            var score = choices[number].Score * (HadShadow(lamp) ? KeepShadow : 1);
            var place = rows;
            while (place > 0 && score > best[place - 1].Score)
                place--;
            if (place == rows)
                continue;
            best[place..^1].CopyTo(best[(place + 1)..]);
            best[place] = (score, number);
        }

        // First the lamps whose map is still right, then those that moved, and the others where there is room.
        Span<int> numbers = stackalloc int[rows];
        numbers.Fill(-1);
        for (var step = 0; step < 3; step++)
            foreach (ref var choice in best)
            {
                if (choice.Number < 0)
                    continue;
                ref readonly var lamp = ref lamps[choices[choice.Number].Index];
                var shadow = RenderLampShadow.Create(lamp);
                var row = 0;
                while (row < rows && (numbers[row] >= 0 || !(step == 0 ? _slots[row].Shadow == shadow :
                    step == 1 ? lamp.Id != 0 && _slots[row].Id == lamp.Id : true)))
                    row++;
                if (row == rows)
                    continue;
                numbers[row] = choice.Number;
                _slots[row] = new(shadow, lamp.Id, true);
                choice.Number = -1;
            }

        var table = _bytes.AsSpan(ShadowOffset);
        var any = false;
        for (var row = 0; row < rows; row++)
        {
            any |= _slots[row].Active = numbers[row] >= 0;
            var terms = numbers[row] >= 0 ? _slots[row].Shadow.DepthTerms : default;
            MemoryMarshal.Cast<byte, int>(table)[row] = numbers[row];
            MemoryMarshal.Cast<byte, float>(table)[rows + row] = terms.X;
            MemoryMarshal.Cast<byte, float>(table)[2 * rows + row] = terms.Y;
        }
        return any;
    }

    private bool HadShadow(in RenderLamp lamp)
    {
        foreach (ref readonly var slot in _slots.AsSpan())
            if (slot.Active && (lamp.Id != 0 ? slot.Id == lamp.Id : slot.Shadow.Position == lamp.Position))
                return true;
        return false;
    }

    /// <summary>Light on a surface, for a pixel place and a depth in metres. The sum runs in the order of the shader.</summary>
    internal Vector3 Light(Vector2 pixel, float depth, Vector3 position, Vector3 normal)
    {
        var header = MemoryMarshal.Cast<byte, float>(_bytes.AsSpan(0, MaskOffset));
        var light = Vector3.Zero;
        if (Count == 0)
            return light;
        var column = Math.Clamp((int)(pixel.X * header[4]), 0, Columns - 1);
        var row = Math.Clamp((int)(pixel.Y * header[5]), 0, Rows - 1);
        var slice = Slice(depth);
        var masks = Masks;
        for (var word = 0; word < MaskWords; word++)
        {
            var bits = masks[column * MaskWords + word] & masks[(Columns + row) * MaskWords + word] & masks[(Columns + Rows + slice) * MaskWords + word];
            for (; bits != 0; bits &= bits - 1)
                light += Light(Lamps[word * 32 + BitOperations.TrailingZeroCount(bits)], position, normal);
        }
        return Vector3.Min(light, new(BrightestLight));
    }

    /// <summary>The same sum without cells.</summary>
    internal Vector3 LightOfAll(Vector3 position, Vector3 normal)
    {
        var light = Vector3.Zero;
        foreach (ref readonly var lamp in Lamps[..Count])
            light += Light(lamp, position, normal);
        return Vector3.Min(light, new(BrightestLight));
    }

    private static Vector3 Light(in Packed lamp, Vector3 position, Vector3 normal)
    {
        var color = Color(lamp, position, out var toLight);
        return color * Math.Clamp(Vector3.Dot(normal, toLight), 0, 1);
    }

    /// <summary>Light of one lamp on a surface that stands square to it, and the way to the lamp.</summary>
    internal Vector3 ColorOf(int number, Vector3 position, out Vector3 toLight) => Color(Lamps[number], position, out toLight);

    private static Vector3 Color(in Packed lamp, Vector3 position, out Vector3 toLight)
    {
        var away = lamp.Position - position;
        var squared = Vector3.Dot(away, away);
        var share = squared * lamp.InverseSquaredRange;
        var window = Math.Clamp(1 - share * share, 0, 1);
        toLight = away * (1 / MathF.Sqrt(MathF.Max(squared, 0.000001f)));
        var cone = Math.Clamp(lamp.ConeShift - lamp.ConeScale * Vector3.Dot(toLight, lamp.Direction), 0, 1);
        return lamp.Color * (window * window * cone * cone / MathF.Max(squared, LeastSquared));
    }

    private static Packed Pack(in RenderLamp lamp)
    {
        var packed = new Packed
        {
            Position = lamp.Position,
            InverseSquaredRange = 1 / (lamp.RangeMeters * lamp.RangeMeters),
            Color = lamp.Color,
            ConeShift = 1,
        };
        if (lamp.ConeDegrees is > 0 and < 360)
        {
            var outer = MathF.Cos(lamp.ConeDegrees * (MathF.PI / 360));
            packed.ConeScale = 1 / MathF.Max(MathF.Cos(lamp.InnerConeDegrees * (MathF.PI / 360)) - outer, 0.001f);
            packed.ConeShift = -outer * packed.ConeScale;
            packed.Direction = lamp.Direction;
        }
        return packed;
    }

    // The normal points to higher cells.
    private static Vector4 Unit(Vector4 plane) => plane / new Vector3(plane.X, plane.Y, plane.Z).Length();

    // First and last cell between the planes that a sphere touches.
    private static bool Find(ReadOnlySpan<Vector4> planes, Vector4 place, float reach, out int first, out int last)
    {
        (first, last) = (planes.Length, -1);
        var before = Vector4.Dot(planes[0], place);
        for (var cell = 0; cell < planes.Length - 1; cell++)
        {
            var next = Vector4.Dot(planes[cell + 1], place);
            if (before >= -reach && next <= reach)
                (first, last) = (Math.Min(first, cell), cell);
            before = next;
        }
        return last >= 0;
    }

    private static int Slice(float depth) =>
        depth <= FirstMeters ? 0 : Math.Clamp((int)(MathF.Log2(depth) * SliceScale + SliceShift), 0, Slices - 1);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void Mark(Span<uint> masks, int start, int first, int last, int number)
    {
        for (var cell = first; cell <= last; cell++)
            masks[(start + cell) * MaskWords + (number >> 5)] |= 1u << number;
    }
}
