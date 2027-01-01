namespace Groundwork.InterfaceAtlasCooker;

internal readonly record struct Point(double X, double Y)
{
    internal double Length => Math.Sqrt(X * X + Y * Y);
    internal Point Unit => Length is > 0 and var length ? new(X / length, Y / length) : default;
    public static Point operator +(Point a, Point b) => new(a.X + b.X, a.Y + b.Y);
    public static Point operator -(Point a, Point b) => new(a.X - b.X, a.Y - b.Y);
    public static Point operator *(Point a, double scale) => new(a.X * scale, a.Y * scale);
    internal static double Dot(Point a, Point b) => a.X * b.X + a.Y * b.Y;
    internal static double Cross(Point a, Point b) => a.X * b.Y - a.Y * b.X;
}

/// <summary>A smooth piece of an outline between two corners or control points, as a chain of short lines.</summary>
/// <remarks>Only additions, products, quotients and square roots produce the points. These are exact in IEEE 754, so every
/// computer cooks the same bytes. Sines and cosines would depend on the operating system.</remarks>
internal sealed record Edge(Point[] Points, Point StartDirection, Point EndDirection)
{
    internal Edge Reversed() => new([.. Points.Reverse()], EndDirection * -1, StartDirection * -1);

    internal Edge Scaled(double scale) => this with { Points = [.. Points.Select(point => point * scale)] };
}

/// <summary>Collects contours from lines and curves. Y grows downwards.</summary>
internal sealed class Outline
{
    // The chord of one step is below a fiftieth of a texel away from any curve of a glyph.
    private const int CurveSteps = 24;
    private readonly List<List<Edge>> _contours = [];
    private Point _start;
    private Point _current;
    private bool _open;

    internal IReadOnlyList<List<Edge>> Contours => _contours;
    internal Point Current => _current;

    internal void Move(Point point) => (_start, _current, _open) = (point, point, false);

    internal void Line(Point end)
    {
        if (end == _current)
            return;
        var direction = (end - _current).Unit;
        Add(new([_current, end], direction, direction));
    }

    internal void Quadratic(Point control, Point end)
    {
        Point start = _current;
        Curve(t => start * ((1 - t) * (1 - t)) + control * (2 * t * (1 - t)) + end * (t * t), [start, control, end]);
    }

    internal void Cubic(Point first, Point second, Point end)
    {
        Point start = _current;
        Curve(t => start * ((1 - t) * (1 - t) * (1 - t)) + first * (3 * t * (1 - t) * (1 - t)) +
            second * (3 * t * t * (1 - t)) + end * (t * t * t), [start, first, second, end]);
    }

    /// <summary>An arc of an upright ellipse with the flags of an SVG path.</summary>
    internal void Arc(double radiusX, double radiusY, bool large, bool clockwise, Point end)
    {
        if (end == _current)
            return;
        if (radiusX <= 0 || radiusY <= 0)
        {
            Line(end);
            return;
        }
        // On the unit circle, halving an arc needs only a square root.
        Point Unit(Point point) => new(point.X / radiusX, point.Y / radiusY);
        Point start = _current, from = Unit(start), to = Unit(end);
        Point half = (to - from) * 0.5;
        double reach = half.Length;
        double radius = Math.Max(1, reach);
        double offset = Math.Sqrt(Math.Max(0, radius * radius - reach * reach)) / reach;
        Point side = new(-half.Y * offset, half.X * offset);
        Point center = from + half + (large == clockwise ? side * -1 : side);
        List<Point> spokes = [from - center, to - center];
        for (var depth = 0; depth < 6; depth++)
        {
            List<Point> finer = [spokes[0]];
            for (var index = 1; index < spokes.Count; index++)
            {
                finer.Add(Middle(spokes[index - 1], spokes[index], depth == 0));
                finer.Add(spokes[index]);
            }
            spokes = finer;
        }
        var points = spokes.Select(spoke => new Point((center.X + spoke.X) * radiusX, (center.Y + spoke.Y) * radiusY)).ToArray();
        (points[0], points[^1]) = (start, end);
        Add(new(points, Tangent(spokes[0]), Tangent(spokes[^1])));

        Point Middle(Point a, Point b, bool whole)
        {
            // The first step can span more than half of the circle. Its middle then lies opposite of the chord.
            Point sum = a + b;
            Point middle = sum.Length > 1e-9 * radius ? sum.Unit * radius : new Point(-a.Y, a.X) * (clockwise ? 1 : -1);
            return whole && sum.Length > 1e-9 * radius && Point.Cross(a, b) > 0 != clockwise ? middle * -1 : middle;
        }

        Point Tangent(Point spoke) => (new Point(-spoke.Y * radiusX, spoke.X * radiusY) * (clockwise ? 1 : -1)).Unit;
    }

    internal void Close()
    {
        Line(_start);
        (_current, _open) = (_start, false);
    }

    private void Curve(Func<double, Point> at, Point[] control)
    {
        var points = new Point[CurveSteps + 1];
        for (var step = 0; step <= CurveSteps; step++)
            points[step] = at((double)step / CurveSteps);
        (points[0], points[^1]) = (control[0], control[^1]);
        points = [points[0], .. points.Zip(points.Skip(1)).Where(pair => pair.First != pair.Second).Select(pair => pair.Second)];
        if (points.Length < 2)
            return;
        Point first = control.First(point => point != control[0]), last = control.Last(point => point != control[^1]);
        Add(new(points, (first - control[0]).Unit, (control[^1] - last).Unit));
    }

    private void Add(Edge edge)
    {
        if (!_open)
            _contours.Add([]);
        _open = true;
        _contours[^1].Add(edge);
        _current = edge.Points[^1];
    }
}
