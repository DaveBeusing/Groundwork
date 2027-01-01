using System.Globalization;

namespace Groundwork.InterfaceAtlasCooker;

/// <summary>Reads the path data of an SVG file, without transforms and styles.</summary>
internal static class SvgPath
{
    internal static Outline Parse(string data, bool closeContours)
    {
        var outline = new Outline();
        var position = 0;
        var command = '\0';
        Point control = default;
        var previous = '\0';
        var open = false;
        while (SkipSeparators())
        {
            if (char.IsAsciiLetter(data[position]))
                command = data[position++];
            else if (command is '\0' or 'Z' or 'z')
                throw new InvalidDataException($"An SVG path needs a command at {position}.");
            var relative = char.IsAsciiLetterLower(command);
            Point origin = relative ? outline.Current : default;
            var upper = char.ToUpperInvariant(command);
            switch (upper)
            {
                case 'M':
                    EndContour();
                    outline.Move(Next(origin));
                    open = true;
                    command = relative ? 'l' : 'L';
                    break;
                case 'L':
                    outline.Line(Next(origin));
                    break;
                case 'H':
                    outline.Line(new(origin.X + Number(), outline.Current.Y));
                    break;
                case 'V':
                    outline.Line(new(outline.Current.X, origin.Y + Number()));
                    break;
                case 'C':
                case 'S':
                    Point first = upper == 'C' ? Next(origin) : previous is 'C' or 'S' ? Mirrored() : outline.Current;
                    control = Next(origin);
                    outline.Cubic(first, control, Next(origin));
                    break;
                case 'Q':
                case 'T':
                    control = upper == 'Q' ? Next(origin) : previous is 'Q' or 'T' ? Mirrored() : outline.Current;
                    outline.Quadratic(control, Next(origin));
                    break;
                case 'A':
                    double radiusX = Number(), radiusY = Number(), rotation = Number();
                    if (rotation != 0 && radiusX != radiusY)
                        throw new InvalidDataException("An SVG path may not contain a rotated ellipse.");
                    outline.Arc(Math.Abs(radiusX), Math.Abs(radiusY), Flag(), Flag(), Next(origin));
                    break;
                case 'Z':
                    outline.Close();
                    open = false;
                    break;
                default:
                    throw new InvalidDataException($"The SVG path command '{command}' is unknown.");
            }
            previous = upper;
        }
        EndContour();
        return outline;

        Point Mirrored() => outline.Current * 2 - control;

        Point Next(Point origin) => origin + new Point(Number(), Number());

        void EndContour()
        {
            if (open && closeContours)
                outline.Close();
            open = false;
        }

        bool SkipSeparators()
        {
            while (position < data.Length && (data[position] == ',' || char.IsWhiteSpace(data[position])))
                position++;
            return position < data.Length;
        }

        bool Flag()
        {
            if (!SkipSeparators() || data[position] is not ('0' or '1'))
                throw new InvalidDataException($"An SVG arc needs a flag at {position}.");
            return data[position++] == '1';
        }

        double Number()
        {
            SkipSeparators();
            var start = position;
            var point = false;
            for (; position < data.Length; position++)
            {
                var value = data[position];
                if (value == '.' && !point) point = true;
                else if (!char.IsAsciiDigit(value) && !(value is '-' or '+' && position == start))
                    break;
            }
            if (!double.TryParse(data.AsSpan(start, position - start), NumberStyles.Float, CultureInfo.InvariantCulture, out var number))
                throw new InvalidDataException($"An SVG path needs a number at {start}.");
            return number;
        }
    }
}
