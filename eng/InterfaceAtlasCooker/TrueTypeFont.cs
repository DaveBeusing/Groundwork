using System.Buffers.Binary;
using System.Text;

namespace Groundwork.InterfaceAtlasCooker;

/// <summary>Reads outlines, advances and pair kerning of a TrueType file. Everything else, such as hinting, is ignored.</summary>
internal sealed class TrueTypeFont
{
    private const int MaximumComponentDepth = 6;
    private readonly byte[] _data;
    private readonly Dictionary<string, (int Offset, int Length)> _tables = [];
    private readonly int _longMetrics;
    private readonly int _locationFormat;
    private readonly int _characterMap;
    private readonly List<int> _pairTables = [];

    internal TrueTypeFont(byte[] data)
    {
        _data = data;
        if (data.Length < 12 || U32(0) is not (0x00010000 or 0x74727565))
            throw new InvalidDataException("A font needs TrueType outlines. Convert other formats first.");
        for (var index = 0; index < U16(4); index++)
        {
            var record = 12 + index * 16;
            var offset = checked((int)U32(record + 8));
            var length = checked((int)U32(record + 12));
            if (offset > data.Length || length > data.Length - offset)
                throw new InvalidDataException("A font table is outside of the file.");
            _tables[Encoding.ASCII.GetString(data, record, 4)] = (offset, length);
        }
        UnitsPerEm = U16(Table("head") + 18);
        if (UnitsPerEm is < 16 or > 16384)
            throw new InvalidDataException("The font has an invalid size of the em square.");
        _locationFormat = S16(Table("head") + 50);
        GlyphCount = U16(Table("maxp") + 4);
        _longMetrics = U16(Table("hhea") + 34);
        Ascent = S16(Table("hhea") + 4);
        Descent = -S16(Table("hhea") + 6);
        LineGap = S16(Table("hhea") + 8);
        var metrics = Table("OS/2");
        if (U16(metrics) >= 2)
            (XHeight, CapHeight) = (S16(metrics + 86), S16(metrics + 88));
        _characterMap = FindCharacterMap();
        FindPairTables();
    }

    internal int UnitsPerEm { get; }
    internal int GlyphCount { get; }
    internal int Ascent { get; }
    internal int Descent { get; }
    internal int LineGap { get; }
    internal int XHeight { get; }
    internal int CapHeight { get; }

    /// <returns>Zero when the font has no glyph for the character.</returns>
    internal int Glyph(int character)
    {
        var map = _characterMap;
        if (U16(map) == 12)
        {
            for (var index = 0; index < (int)U32(map + 12); index++)
            {
                var group = map + 16 + index * 12;
                if (character >= U32(group) && character <= U32(group + 4))
                    return (int)(U32(group + 8) + (uint)character - U32(group));
            }
            return 0;
        }
        if (character > ushort.MaxValue)
            return 0;
        var segments = U16(map + 6) / 2;
        for (var segment = 0; segment < segments; segment++)
        {
            if (character > U16(map + 14 + segment * 2))
                continue;
            var start = map + 16 + (segments + segment) * 2;
            if (character < U16(start))
                return 0;
            var delta = U16(start + segments * 2);
            var rangeAt = start + segments * 4;
            if (U16(rangeAt) == 0)
                return (character + delta) & 0xffff;
            var glyph = U16(rangeAt + U16(rangeAt) + (character - U16(start)) * 2);
            return glyph == 0 ? 0 : (glyph + delta) & 0xffff;
        }
        return 0;
    }

    internal int Advance(int glyph) => U16(Table("hmtx") + Math.Min(glyph, _longMetrics - 1) * 4);

    internal Outline Outline(int glyph)
    {
        var outline = new Outline();
        AddOutline(outline, glyph, point => point, 0);
        return outline;
    }

    /// <summary>Change of the advance between two glyphs in font units.</summary>
    internal int Kerning(int left, int right)
    {
        // The first table that covers the left glyph decides. Later ones are fallbacks.
        foreach (var table in _pairTables)
        {
            var covered = Coverage(table + U16(table + 2), left);
            if (covered < 0)
                continue;
            int first = U16(table + 4), second = U16(table + 6);
            int firstSize = ValueSize(first), pairSize = firstSize + ValueSize(second);
            if (U16(table) == 1)
            {
                var set = table + U16(table + 10 + covered * 2);
                for (var index = 0; index < U16(set); index++)
                {
                    var pair = set + 2 + index * (2 + pairSize);
                    if (U16(pair) == right)
                        return AdvanceChange(pair + 2, first);
                }
            }
            else if (U16(table) == 2)
            {
                var row = Class(table + U16(table + 8), left);
                var column = Class(table + U16(table + 10), right);
                return AdvanceChange(table + 16 + (row * U16(table + 14) + column) * pairSize, first);
            }
        }
        return 0;
    }

    private int AdvanceChange(int record, int format) =>
        (format & 4) == 0 ? 0 : S16(record + ValueSize(format & 3));

    private static int ValueSize(int format) => System.Numerics.BitOperations.PopCount((uint)format & 0xff) * 2;

    private int Coverage(int table, int glyph)
    {
        int format = U16(table), count = U16(table + 2);
        for (var index = 0; index < count; index++)
        {
            if (format == 1)
            {
                if (U16(table + 4 + index * 2) == glyph)
                    return index;
                continue;
            }
            var range = table + 4 + index * 6;
            if (glyph >= U16(range) && glyph <= U16(range + 2))
                return U16(range + 4) + glyph - U16(range);
        }
        return -1;
    }

    private int Class(int table, int glyph)
    {
        if (U16(table) == 1)
        {
            var index = glyph - U16(table + 2);
            return index >= 0 && index < U16(table + 4) ? U16(table + 6 + index * 2) : 0;
        }
        for (var index = 0; index < U16(table + 2); index++)
        {
            var range = table + 4 + index * 6;
            if (glyph >= U16(range) && glyph <= U16(range + 2))
                return U16(range + 4);
        }
        return 0;
    }

    private void FindPairTables()
    {
        if (!_tables.TryGetValue("GPOS", out var gpos))
            return;
        int features = gpos.Offset + U16(gpos.Offset + 6), lookups = gpos.Offset + U16(gpos.Offset + 8);
        var indices = new SortedSet<int>();
        for (var index = 0; index < U16(features); index++)
        {
            var record = features + 2 + index * 6;
            if (Encoding.ASCII.GetString(_data, record, 4) != "kern")
                continue;
            var feature = features + U16(record + 4);
            for (var lookup = 0; lookup < U16(feature + 2); lookup++)
                indices.Add(U16(feature + 4 + lookup * 2));
        }
        foreach (var index in indices)
        {
            var lookup = lookups + U16(lookups + 2 + index * 2);
            for (var part = 0; part < U16(lookup + 4); part++)
            {
                var table = lookup + U16(lookup + 6 + part * 2);
                var type = U16(lookup);
                if (type == 9)
                    (type, table) = (U16(table + 2), checked(table + (int)U32(table + 4)));
                if (type == 2)
                    _pairTables.Add(table);
            }
        }
    }

    private int FindCharacterMap()
    {
        var table = Table("cmap");
        var found = 0;
        for (var index = 0; index < U16(table + 2); index++)
        {
            var record = table + 4 + index * 8;
            var map = checked(table + (int)U32(record + 4));
            var unicode = U16(record) == 0 || U16(record) == 3 && U16(record + 2) is 1 or 10;
            if (unicode && (U16(map) == 12 || U16(map) == 4 && found == 0))
                found = map;
        }
        return found != 0 ? found : throw new InvalidDataException("The font has no Unicode character map.");
    }

    private void AddOutline(Outline outline, int glyph, Func<Point, Point> place, int depth)
    {
        if (glyph >= GlyphCount || depth > MaximumComponentDepth)
            throw new InvalidDataException("The font has an invalid glyph.");
        var locations = Table("loca");
        var (start, end) = _locationFormat == 0
            ? (U16(locations + glyph * 2) * 2, U16(locations + glyph * 2 + 2) * 2)
            : (checked((int)U32(locations + glyph * 4)), checked((int)U32(locations + glyph * 4 + 4)));
        if (start == end)
            return;
        var data = Table("glyf") + start;
        var contours = S16(data);
        if (contours < 0)
            AddComponents(outline, data + 10, place, depth);
        else
            AddContours(outline, data + 10, contours, place);
    }

    private void AddComponents(Outline outline, int data, Func<Point, Point> place, int depth)
    {
        int flags;
        do
        {
            flags = U16(data);
            var glyph = U16(data + 2);
            data += 4;
            if ((flags & 2) == 0)
                throw new InvalidDataException("A font component has no offset.");
            double x, y;
            if ((flags & 1) != 0) { (x, y) = (S16(data), S16(data + 2)); data += 4; }
            else { (x, y) = ((sbyte)_data[data], (sbyte)_data[data + 1]); data += 2; }
            double xx = 1, xy = 0, yx = 0, yy = 1;
            if ((flags & 8) != 0) { xx = yy = Fraction(data); data += 2; }
            else if ((flags & 0x40) != 0) { (xx, yy) = (Fraction(data), Fraction(data + 2)); data += 4; }
            else if ((flags & 0x80) != 0) { (xx, xy, yx, yy) = (Fraction(data), Fraction(data + 2), Fraction(data + 4), Fraction(data + 6)); data += 8; }
            AddOutline(outline, glyph, point => place(new(point.X * xx + point.Y * yx + x, point.X * xy + point.Y * yy + y)), depth + 1);
        }
        while ((flags & 0x20) != 0);

        double Fraction(int offset) => S16(offset) / 16384.0;
    }

    private void AddContours(Outline outline, int data, int contours, Func<Point, Point> place)
    {
        if (contours == 0)
            return;
        var ends = new int[contours];
        for (var index = 0; index < contours; index++)
            ends[index] = U16(data + index * 2);
        var count = ends[^1] + 1;
        data += contours * 2;
        data += 2 + U16(data);
        var flags = new byte[count];
        for (var index = 0; index < count;)
        {
            var flag = _data[data++];
            var repeat = (flag & 8) != 0 ? _data[data++] : 0;
            for (; repeat >= 0 && index < count; repeat--)
                flags[index++] = flag;
        }
        var x = Coordinates(2, 16);
        var y = Coordinates(4, 32);
        for (int contour = 0, first = 0; contour < contours; first = ends[contour++] + 1)
            AddContour(first, ends[contour] - first + 1);

        int[] Coordinates(int isShort, int same)
        {
            var values = new int[count];
            var value = 0;
            for (var index = 0; index < count; index++)
            {
                if ((flags[index] & isShort) != 0)
                    value += (flags[index] & same) != 0 ? _data[data++] : -_data[data++];
                else if ((flags[index] & same) == 0)
                {
                    value += S16(data);
                    data += 2;
                }
                values[index] = value;
            }
            return values;
        }

        void AddContour(int first, int length)
        {
            if (length < 2)
                return;
            // A point between two control points is implied. Y turns from upwards to downwards.
            var start = Enumerable.Range(0, length).FirstOrDefault(On, -1);
            Point origin = start >= 0 ? At(start) : (At(0) + At(length - 1)) * 0.5;
            outline.Move(origin);
            Point? control = null;
            for (var step = start >= 0 ? 1 : 0; step < length; step++)
            {
                var index = Math.Max(start, 0) + step;
                if (On(index))
                {
                    Segment(At(index));
                    continue;
                }
                if (control is { } before)
                    Segment((before + At(index)) * 0.5);
                control = At(index);
            }
            if (control.HasValue)
                Segment(origin);
            outline.Close();

            bool On(int index) => (flags[first + index % length] & 1) != 0;

            Point At(int index)
            {
                var point = place(new(x[first + index % length], y[first + index % length]));
                return new(point.X, -point.Y);
            }

            void Segment(Point end)
            {
                if (control is { } through) outline.Quadratic(through, end);
                else outline.Line(end);
                control = null;
            }
        }
    }

    private int Table(string name) => _tables.TryGetValue(name, out var table) ? table.Offset
        : throw new InvalidDataException($"The font has no '{name}' table.");

    private ushort U16(int offset) => BinaryPrimitives.ReadUInt16BigEndian(_data.AsSpan(offset));
    private short S16(int offset) => BinaryPrimitives.ReadInt16BigEndian(_data.AsSpan(offset));
    private uint U32(int offset) => BinaryPrimitives.ReadUInt32BigEndian(_data.AsSpan(offset));
}
