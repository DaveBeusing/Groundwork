namespace Groundwork.InterfaceAtlasCooker;

/// <summary>Distance field of one shape. Bounds are in texels relative to the origin of the shape.</summary>
internal sealed record Field(int Left, int Top, int Width, int Height, byte[] Texels);

/// <summary>
/// Turns outlines into distance fields with three channels. Each channel sees only some of the edges at a corner, and the
/// median of the three keeps the corner sharp at every size. The method follows V. Chlumsky, "Shape Decomposition for
/// Multi-channel Distance Fields" (2015).
/// </summary>
internal static class DistanceField
{
    // Two edges meet in a corner when their directions differ by more than about eight degrees.
    private const double CornerSine = 0.1411;

    private sealed record ColoredEdge(Edge Edge, int Channels);

    /// <param name="outline">The shape in units of its own.</param>
    /// <param name="scale">Texels per unit.</param>
    /// <param name="range">Distance in texels between the values zero and one.</param>
    /// <param name="stroke">Width of a round pen in units that follows the path, or null for a filled shape.</param>
    internal static Field? Create(Outline outline, double scale, double range, double? stroke = null)
    {
        var contours = outline.Contours.Select(contour => contour.Select(edge => edge.Scaled(scale)).ToList()).ToList();
        if (contours.Count == 0)
            return null;
        var points = contours.SelectMany(contour => contour).SelectMany(edge => edge.Points).ToArray();
        var margin = range / 2 + 0.5 + (stroke ?? 0) * scale / 2;
        int left = (int)Math.Floor(points.Min(point => point.X) - margin), right = (int)Math.Ceiling(points.Max(point => point.X) + margin);
        int top = (int)Math.Floor(points.Min(point => point.Y) - margin), bottom = (int)Math.Ceiling(points.Max(point => point.Y) + margin);
        int width = right - left, height = bottom - top;
        if (width > 512 || height > 512)
            throw new InvalidDataException("A shape is larger than 512 texels.");
        var colored = new List<ColoredEdge>();
        if (stroke is null)
            foreach (var contour in contours)
                colored.AddRange(Color(Orient(contour, contours)));
        else
            colored.AddRange(contours.SelectMany(contour => contour).Select(edge => new ColoredEdge(edge, 7)));

        var distances = new double[width * height * 3];
        Parallel.For(0, height, y =>
        {
            for (var x = 0; x < width; x++)
            {
                var point = new Point(left + x + 0.5, top + y + 0.5);
                var texel = distances.AsSpan((y * width + x) * 3, 3);
                if (stroke is { } pen)
                    texel.Fill(pen * scale / 2 - Nearest(colored, point));
                else
                    Measure(colored, contours, point, texel);
            }
        });
        if (stroke is null)
            RemoveClashes(distances, width, height);
        var texels = new byte[distances.Length];
        for (var index = 0; index < texels.Length; index++)
            texels[index] = (byte)(Math.Clamp(distances[index] / range + 0.5, 0, 1) * 255 + 0.5);
        return new(left, top, width, height, texels);
    }

    // Turns the contour so that the filled side lies on its right, whatever direction the source used.
    private static List<Edge> Orient(List<Edge> contour, List<List<Edge>> shape)
    {
        // Ask in the middle of the longest line, away from corners.
        var (a, b) = contour.SelectMany(edge => edge.Points.Zip(edge.Points.Skip(1))).MaxBy(pair => (pair.Second - pair.First).Length);
        Point middle = (a + b) * 0.5, direction = (b - a).Unit;
        Point normal = new Point(-direction.Y, direction.X) * 1e-3;
        bool right = IsInside(shape, middle + normal), left = IsInside(shape, middle - normal);
        if (right && left)
            throw new InvalidDataException("Two contours overlap or a hole runs in the direction of its outline. Merge the contours first.");
        return right || !left ? contour : [.. contour.AsEnumerable().Reverse().Select(edge => edge.Reversed())];
    }

    private static List<ColoredEdge> Color(List<Edge> contour)
    {
        const int cyan = 6, magenta = 5, yellow = 3, white = 7;
        var corners = new List<int>();
        for (var index = 0; index < contour.Count; index++)
        {
            Point before = contour[(index + contour.Count - 1) % contour.Count].EndDirection, after = contour[index].StartDirection;
            if (Point.Dot(before, after) <= 0 || Math.Abs(Point.Cross(before, after)) > CornerSine)
                corners.Add(index);
        }
        if (corners.Count == 0)
            return [.. contour.Select(edge => new ColoredEdge(edge, white))];
        var ordered = contour.Skip(corners[0]).Concat(contour.Take(corners[0])).ToList();
        if (corners.Count == 1)
        {
            // A drop has one corner. Its contour still needs three parts, so that both sides of the corner differ.
            var pieces = ordered.SelectMany(Halves).SelectMany(Halves).ToList();
            return [.. pieces.Select((edge, index) => new ColoredEdge(edge, (index * 3 / pieces.Count) switch { 0 => magenta, 1 => white, _ => yellow }))];
        }
        var starts = corners.Select(corner => corner - corners[0]).ToHashSet();
        int[] cycle = [cyan, magenta, yellow];
        var spline = -1;
        var result = new List<ColoredEdge>();
        for (var index = 0; index < ordered.Count; index++)
        {
            if (starts.Contains(index))
                spline++;
            // The last part also touches the first one, so it must differ from both.
            var color = spline == corners.Count - 1 && spline % 3 == 0 ? magenta : cycle[spline % 3];
            result.Add(new(ordered[index], color));
        }
        return result;

        static IEnumerable<Edge> Halves(Edge edge)
        {
            if (edge.Points.Length == 2)
            {
                Point middle = (edge.Points[0] + edge.Points[1]) * 0.5;
                return [edge with { Points = [edge.Points[0], middle] }, edge with { Points = [middle, edge.Points[1]] }];
            }
            var half = edge.Points.Length / 2;
            Point direction = (edge.Points[half + 1 < edge.Points.Length ? half + 1 : half] - edge.Points[half - 1]).Unit;
            return [new(edge.Points[..(half + 1)], edge.StartDirection, direction), new(edge.Points[half..], direction, edge.EndDirection)];
        }
    }

    private static double Nearest(List<ColoredEdge> edges, Point point)
    {
        var nearest = double.PositiveInfinity;
        foreach (var colored in edges)
        foreach (var (a, b) in colored.Edge.Points.Zip(colored.Edge.Points.Skip(1)))
        {
            Point line = b - a;
            nearest = Math.Min(nearest, (point - (a + line * Math.Clamp(Point.Dot(point - a, line) / Point.Dot(line, line), 0, 1))).Length);
        }
        return nearest;
    }

    private static void Measure(List<ColoredEdge> edges, List<List<Edge>> shape, Point point, Span<double> result)
    {
        Span<double> distance = stackalloc double[3], slant = stackalloc double[3];
        distance.Fill(double.PositiveInfinity);
        slant.Fill(double.PositiveInfinity);
        double nearest = double.PositiveInfinity;
        foreach (var (edge, channels) in edges)
        {
            var (size, lean, signed) = Distance(edge, point);
            nearest = Math.Min(nearest, size);
            for (var channel = 0; channel < 3; channel++)
                // At a shared corner both edges are equally near. The one that faces the point decides.
                if ((channels >> channel & 1) != 0 && (size < distance[channel] || size == distance[channel] && lean < slant[channel]))
                    (distance[channel], slant[channel], result[channel]) = (size, lean, signed);
        }
        // The true distance replaces every texel on the wrong side.
        var inside = IsInside(shape, point);
        if (nearest > 1e-6 && Median(result) > 0 != inside)
            result.Fill(inside ? nearest : -nearest);
    }

    /// <returns>The distance, the slant towards the edge, and the signed distance to the edge prolonged beyond its ends.</returns>
    private static (double Distance, double Slant, double Signed) Distance(Edge edge, Point point)
    {
        var best = double.PositiveInfinity;
        double slant = 0, signed = 0;
        var points = edge.Points;
        for (var index = 1; index < points.Length; index++)
        {
            Point a = points[index - 1], line = points[index] - a, offset = point - a;
            var along = Point.Dot(offset, line) / Point.Dot(line, line);
            Point to = point - (along <= 0 ? a : along >= 1 ? points[index] : a + line * along);
            var size = to.Length;
            var lean = along is > 0 and < 1 || size == 0 ? 0 : Math.Abs(Point.Dot(line.Unit, to)) / size;
            if (size > best || size == best && lean >= slant)
                continue;
            (best, slant) = (size, lean);
            signed = Point.Cross(line, offset) >= 0 ? size : -size;
            Point direction = index == 1 && along < 0 ? edge.StartDirection : index == points.Length - 1 && along > 1 ? edge.EndDirection : default;
            if (direction != default)
            {
                var straight = Point.Cross(direction, to);
                if (Math.Abs(straight) <= size)
                    signed = straight;
            }
        }
        return (best, slant, signed);
    }

    // Winding number with the nonzero rule.
    private static bool IsInside(List<List<Edge>> shape, Point point)
    {
        var winding = 0;
        foreach (var contour in shape)
        foreach (var edge in contour)
        for (var index = 1; index < edge.Points.Length; index++)
        {
            Point a = edge.Points[index - 1], b = edge.Points[index];
            if (a.Y <= point.Y == b.Y <= point.Y)
                continue;
            var side = Point.Cross(b - a, point - a);
            if (a.Y <= point.Y ? side > 0 : side < 0)
                winding += a.Y <= point.Y ? 1 : -1;
        }
        return winding != 0;
    }

    // Two texels whose channels cross would show a dot between them. One of them falls back to its median.
    private static void RemoveClashes(double[] distances, int width, int height)
    {
        var clashes = new List<int>();
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var index = (y * width + x) * 3;
            if (x > 0 && Clashes(index, index - 3) || x + 1 < width && Clashes(index, index + 3) ||
                y > 0 && Clashes(index, index - width * 3) || y + 1 < height && Clashes(index, index + width * 3))
                clashes.Add(index);
        }
        foreach (var index in clashes)
            distances.AsSpan(index, 3).Fill(Median(distances.AsSpan(index, 3)));

        bool Clashes(int first, int second)
        {
            Span<double> a = stackalloc double[3], b = stackalloc double[3];
            distances.AsSpan(first, 3).CopyTo(a);
            distances.AsSpan(second, 3).CopyTo(b);
            // Order the channels by how much they change between both texels.
            Span<int> order = [0, 1, 2];
            for (var round = 0; round < 2; round++)
            for (var index = 0; index < 2; index++)
                if (Math.Abs(a[order[index]] - b[order[index]]) < Math.Abs(a[order[index + 1]] - b[order[index + 1]]))
                    (order[index], order[index + 1]) = (order[index + 1], order[index]);
            // No true distance changes by more than the step between two texels.
            return Math.Abs(a[order[1]] - b[order[1]]) >= 1.001 && Math.Abs(a[order[2]] - a[order[1]]) > 1e-9 &&
                Math.Abs(a[order[2]]) >= Math.Abs(b[order[2]]) && b[order[0]] != b[order[1]];
        }
    }

    private static double Median(ReadOnlySpan<double> value) =>
        Math.Max(Math.Min(value[0], value[1]), Math.Min(Math.Max(value[0], value[1]), value[2]));
}
