using System.Numerics;

namespace Groundwork.Rendering;

public sealed partial class RenderPropVolume
{
    /// <summary>Filters the cells with parallel rays along the axes and fits them to images of the mesh.</summary>
    private sealed class Baker
    {
        // Rays per side of a cell.
        private const int Rays = 4;
        private const float MaximumCover = 0.998f;
        // Size of the images to which the cells are fitted, and how many directions around the plant they show.
        private const int ImageSize = 56, Turns = 6, Searches = 5;
        private static readonly Vector3[] Suns = [Sun(0.45f, 0.4f), Sun(0.85f, 2.5f), Sun(0.60f, 4.6f)];

        private readonly RenderMesh _mesh;
        private readonly CancellationToken _cancellation;
        private readonly Vector3 _minimum, _maximum;
        private readonly Vector4[] _colors; // Linear color and the share of leaves, per vertex.
        private readonly Vector3[] _normals; // One per triangle, zero without an area.

        private struct Sum
        {
            internal Vector3 Cover, Squares, Mixed;
            internal Vector4 Color; // and the share of leaves
            internal int Count;
        }

        private readonly record struct Crossing(float At, Vector4 Color, Vector3 Normal);

        internal Baker(RenderMesh mesh, CancellationToken cancellation)
        {
            (_mesh, _cancellation) = (mesh, cancellation);
            (_minimum, _maximum) = (new(float.MaxValue), new(float.MinValue));
            foreach (var index in mesh.Indices)
            {
                _minimum = Vector3.Min(_minimum, mesh.Positions[(int)index]);
                _maximum = Vector3.Max(_maximum, mesh.Positions[(int)index]);
            }
            _colors = new Vector4[mesh.Positions.Length];
            for (var vertex = 0; vertex < _colors.Length; vertex++)
            {
                var color = mesh.Colors.IsEmpty ? uint.MaxValue : mesh.Colors[vertex];
                _colors[vertex] = new Vector4(color & 255, color >> 8 & 255, color >> 16 & 255, 255 - (color >> 24)) / 255;
            }
            _normals = new Vector3[mesh.Indices.Length / 3];
            for (var triangle = 0; triangle < _normals.Length; triangle++)
            {
                var (a, b, c) = Corners(triangle);
                var normal = Vector3.Cross(b - a, c - a);
                var length = normal.Length();
                _normals[triangle] = length > 0 ? normal / length : default;
            }
        }

        private static Vector3 Sun(float height, float turn)
        {
            var (sin, cos) = MathF.SinCos(turn);
            var flat = MathF.Sqrt(1 - height * height);
            return new(cos * flat, height, sin * flat);
        }

        private (Vector3 A, Vector3 B, Vector3 C) Corners(int triangle)
        {
            var positions = _mesh.Positions;
            var indices = _mesh.Indices.Slice(3 * triangle, 3);
            return (positions[(int)indices[0]], positions[(int)indices[1]], positions[(int)indices[2]]);
        }

        private Vector4 Blend(int triangle, Vector3 weights)
        {
            var indices = _mesh.Indices.Slice(3 * triangle, 3);
            return weights.X * _colors[indices[0]] + weights.Y * _colors[indices[1]] + weights.Z * _colors[indices[2]];
        }

        internal RenderPropVolume Create()
        {
            var extent = _maximum - _minimum;
            var longest = MathF.Max(extent.X, MathF.Max(extent.Y, extent.Z));
            // The mesh stays a little inside, so that rounding never adds a cell.
            var size = longest / (LongestSide - 0.02f);
            // Rays spend no way inside of a flat mesh.
            if (!(longest > 0) || !float.IsFinite(longest) || MathF.Min(extent.X, MathF.Min(extent.Y, extent.Z)) < size)
                throw new ArgumentException("A prop volume needs a mesh that is at least one cell thick.", "near");
            int width = Cells(extent.X), height = Cells(extent.Y), depth = Cells(extent.Z);
            var origin = (_minimum + _maximum) / 2 - new Vector3(width, height, depth) * (size / 2);

            var leaves = Array.Exists(_colors, static color => color.W > 0);
            var levels = new Level[LevelCount];
            var sums = new Sum[LevelCount][];
            for (var index = 0; index < LevelCount; index++)
            {
                levels[index] = new(width >> index, height >> index, depth >> index, leaves);
                sums[index] = new Sum[levels[index].Lean.Length];
            }
            for (var axis = 0; axis < 3; axis++)
                Gather(axis, [width, height, depth], origin, size, levels, sums);
            for (var index = 0; index < LevelCount; index++)
                Store(levels[index], sums[index]);

            var volume = new RenderPropVolume(_mesh, _minimum, _maximum, origin, size, levels);
            for (var view = 0; view < ViewCount; view++)
                FitView(volume, view);
            return volume;

            int Cells(float length) => Math.Max(1, (int)MathF.Ceiling(length / size / SideStep - 1e-3f)) * SideStep;
        }

        // Rays along one axis. Each cell sees the first and the last surface of a ray, which are the ones seen from both ends.
        private void Gather(int axis, ReadOnlySpan<int> cells, Vector3 origin, float size, Level[] levels, Sum[][] sums)
        {
            var (across, down) = ((axis + 1) % 3, (axis + 2) % 3);
            var (width, height) = (cells[across] * Rays, cells[down] * Rays);
            var rays = new List<Crossing>?[width * height];
            for (var triangle = 0; triangle < _normals.Length; triangle++)
            {
                _cancellation.ThrowIfCancellationRequested();
                if (_normals[triangle] == default)
                    continue;
                var (a, b, c) = Corners(triangle);
                var scale = Rays / size;
                (a, b, c) = ((a - origin) * scale, (b - origin) * scale, (c - origin) * scale);
                foreach (var (x, y, weights) in Cover(new(a[across], a[down]), new(b[across], b[down]), new(c[across], c[down]), width, height))
                    (rays[y * width + x] ??= []).Add(new((weights.X * a[axis] + weights.Y * b[axis] + weights.Z * c[axis]) / Rays,
                        Blend(triangle, weights), _normals[triangle]));
            }
            for (var ray = 0; ray < rays.Length; ray++)
            {
                if (rays[ray] is not { } crossings)
                    continue;
                crossings.Sort(static (first, second) => first.At.CompareTo(second.At));
                for (var index = 0; index < levels.Length; index++)
                {
                    var level = levels[index];
                    var last = (cells[axis] >> index) - 1;
                    Vector3 cell = default;
                    cell[across] = ray % width / Rays >> index;
                    cell[down] = ray / width / Rays >> index;
                    for (var first = 0; first < crossings.Count;)
                    {
                        var along = CellOf(crossings[first].At);
                        var end = first + 1;
                        while (end < crossings.Count && CellOf(crossings[end].At) == along)
                            end++;
                        cell[axis] = along;
                        ref var sum = ref sums[index][level.Width * (level.Height * (int)cell.Z + (int)cell.Y) + (int)cell.X];
                        sum.Cover[axis] += 1f / (Rays * Rays << 2 * index);
                        Add(ref sum, crossings[first]);
                        Add(ref sum, crossings[end - 1]);
                        first = end;
                    }

                    int CellOf(float at) => Math.Clamp((int)at >> index, 0, last);
                }
            }

            static void Add(ref Sum sum, in Crossing crossing)
            {
                var normal = crossing.Normal;
                sum.Color += crossing.Color;
                sum.Squares += normal * normal;
                sum.Mixed += new Vector3(normal.X * normal.Y, normal.X * normal.Z, normal.Y * normal.Z);
                sum.Count++;
            }
        }

        private static void Store(Level level, Sum[] sums)
        {
            for (var cell = 0; cell < sums.Length; cell++)
            {
                ref readonly var sum = ref sums[cell];
                var cover = level.Cover.AsSpan(4 * cell, 4);
                var color = level.Color.AsSpan(4 * cell, 4);
                Vector4 paint = default;
                Vector3 lean = default;
                if (sum.Count != 0)
                {
                    paint = sum.Color / sum.Count;
                    for (var axis = 0; axis < 3; axis++)
                        cover[axis] = Byte(-MathF.Log(1 - MathF.Min(MaximumCover, sum.Cover[axis])) / MaximumDepth);
                    var root = Vector3.SquareRoot(Vector3.Max(sum.Squares, new(1e-6f)));
                    lean = sum.Mixed / new Vector3(root.X * root.Y, root.X * root.Z, root.Y * root.Z);
                }
                else
                    paint = Around(level, sums, cell);
                for (var axis = 0; axis < 3; axis++)
                    color[axis] = Byte(paint[axis]);
                (cover[3], color[3], level.Lean[cell]) = (Signed(lean.X), Signed(lean.Y), Signed(lean.Z));
                if (level.Leaf.Length != 0) level.Leaf[cell] = Byte(paint.W);
            }

            static byte Byte(float value) => (byte)(255 * Math.Clamp(value, 0, 1) + 0.5f);

            static byte Signed(float value) => (byte)(128 + MathF.Round(127 * Math.Clamp(value, -1, 1)));
        }

        // The filter mixes the color of an empty cell into the edge of its neighbors, so it gets theirs.
        private static Vector4 Around(Level level, Sum[] sums, int cell)
        {
            var (x, y, z) = (cell % level.Width, cell / level.Width % level.Height, cell / level.Width / level.Height);
            Vector4 color = default;
            var count = 0;
            for (var w = Math.Max(0, z - 1); w <= Math.Min(level.Depth - 1, z + 1); w++)
                for (var v = Math.Max(0, y - 1); v <= Math.Min(level.Height - 1, y + 1); v++)
                    for (var u = Math.Max(0, x - 1); u <= Math.Min(level.Width - 1, x + 1); u++)
                    {
                        ref readonly var sum = ref sums[level.Width * (level.Height * w + v) + u];
                        color += sum.Color;
                        count += sum.Count;
                    }
            return count == 0 ? default : color / count;
        }

        /// <summary>Pixels whose middle lies in a triangle, with the weights of its corners.</summary>
        private static IEnumerable<(int X, int Y, Vector3 Weights)> Cover(Vector2 a, Vector2 b, Vector2 c, int width, int height)
        {
            var area = (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
            if (MathF.Abs(area) < 1e-9f)
                yield break;
            var (low, high) = (Vector2.Min(a, Vector2.Min(b, c)), Vector2.Max(a, Vector2.Max(b, c)));
            for (var y = Math.Max(0, (int)MathF.Floor(low.Y)); y <= Math.Min(height - 1, (int)high.Y); y++)
                for (var x = Math.Max(0, (int)MathF.Floor(low.X)); x <= Math.Min(width - 1, (int)high.X); x++)
                {
                    var (px, py) = (x + 0.5f, y + 0.5f);
                    var first = ((b.X - px) * (c.Y - py) - (b.Y - py) * (c.X - px)) / area;
                    var second = ((c.X - px) * (a.Y - py) - (c.Y - py) * (a.X - px)) / area;
                    var third = 1 - first - second;
                    if (first >= 0 && second >= 0 && third >= 0)
                        yield return (x, y, new(first, second, third));
                }
        }

        private readonly record struct Look(Vector3 Back, Vector3 Right, Vector3 Up);

        // Cells next to each other do not know whether their surfaces hide each other or fill each other's gaps. The density
        // makes up for the mean of it, and the other two values for the surfaces that the cells mix although one hides the other.
        private void FitView(RenderPropVolume volume, int view)
        {
            var looks = new Look[Turns];
            for (var turn = 0; turn < Turns; turn++)
            {
                var back = Sun(ViewHeights[view], turn * MathF.Tau / Turns + 0.3f * view);
                var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, back));
                looks[turn] = new(back, right, Vector3.Cross(back, right));
            }
            var middle = (_minimum + _maximum) / 2;
            var reach = (_maximum - _minimum).Length() / 2;
            var (pixels, color, light) = Draw(looks, middle, reach);
            // Neighboring levels need nearly the same density, so the cheap coarse ones give the finer ones a start.
            var density = 1f;
            for (var index = LevelCount - 1; index >= 0; index--)
            {
                // While a view is fitted all views hold its values, so the others do not take part.
                var fits = volume._levels[index].Fits;
                var others = fits.ToArray();
                // Only the finest level is ever drawn with ragged edges.
                var ragged = index == 0 ? Raggedness / 2 : 0;
                // Coverage grows much slower than density, and nearly evenly with its logarithm.
                (float Density, int Pixels) low = (0.05f, -1), high = (20, -1), best = (density, int.MaxValue);
                for (var search = 0; search < Searches; search++)
                {
                    Array.Fill(fits, new(Vector3.One, density, 1));
                    var seen = Count(volume, looks, middle, reach, index, ragged, out _, out _, withSun: false);
                    if (Math.Abs(seen - pixels) < Math.Abs((long)best.Pixels - pixels)) best = (density, seen);
                    if (seen == pixels) break;
                    if (seen > pixels) high = (density, seen);
                    else low = (density, seen);
                    density = low.Pixels < 0 || high.Pixels < 0 ? density * MathF.Pow((pixels + 1f) / (seen + 1f), 4) :
                        low.Density * MathF.Pow(high.Density / low.Density, Math.Clamp((pixels - low.Pixels) / (float)(high.Pixels - low.Pixels), 0.1f, 0.9f));
                    if (density <= low.Density || density >= high.Density) density = MathF.Sqrt(low.Density * high.Density);
                }
                density = best.Density;
                Array.Fill(fits, new(Vector3.One, density, 1));
                var final = Count(volume, looks, middle, reach, index, ragged, out var ownColor, out var ownLight, withSun: true);
                var result = fits[view];
                if (final > 0 && pixels > 0)
                {
                    result.Color = Limit(color / Vector3.Max(ownColor, new(1e-6f)) * ((float)final / pixels));
                    // The sums of the light hold the color too.
                    result.Light = Math.Clamp(light / MathF.Max(ownLight, 1e-6f) * ownColor.Y / MathF.Max(color.Y, 1e-6f), 0.5f, 2);
                }
                others.CopyTo(fits, 0);
                fits[view] = result;
            }

            static Vector3 Limit(Vector3 value) => Vector3.Clamp(value, new(0.5f), new(2));
        }

        // The mesh from every direction: covered pixels, their colors, and how much of each sun they get.
        private (int Pixels, Vector3 Color, float Light) Draw(Look[] looks, Vector3 middle, float reach)
        {
            var depths = new float[ImageSize * ImageSize];
            var colors = new Vector3[depths.Length];
            var triangles = new int[depths.Length];
            var pixels = 0;
            Vector3 color = default;
            var light = 0f;
            foreach (var look in looks)
            {
                _cancellation.ThrowIfCancellationRequested();
                Array.Fill(depths, float.MinValue);
                for (var triangle = 0; triangle < _normals.Length; triangle++)
                {
                    if (_normals[triangle] == default)
                        continue;
                    var (a, b, c) = Corners(triangle);
                    (a, b, c) = (Project(a), Project(b), Project(c));
                    foreach (var (x, y, weights) in Cover(new(a.X, a.Y), new(b.X, b.Y), new(c.X, c.Y), ImageSize, ImageSize))
                    {
                        var depth = weights.X * a.Z + weights.Y * b.Z + weights.Z * c.Z;
                        var pixel = y * ImageSize + x;
                        if (depth <= depths[pixel])
                            continue;
                        (depths[pixel], colors[pixel], triangles[pixel]) = (depth, Blend(triangle, weights).AsVector3(), triangle);
                    }
                }
                for (var pixel = 0; pixel < depths.Length; pixel++)
                {
                    if (depths[pixel] == float.MinValue)
                        continue;
                    pixels++;
                    color += colors[pixel];
                    var normal = _normals[triangles[pixel]];
                    if (Vector3.Dot(normal, look.Back) < 0)
                        normal = -normal;
                    foreach (var sun in Suns)
                        light += MathF.Max(0, Vector3.Dot(normal, sun)) * colors[pixel].Y;
                }

                Vector3 Project(Vector3 position)
                {
                    position -= middle;
                    return new((Vector3.Dot(position, look.Right) / reach + 1) * ImageSize / 2,
                        (Vector3.Dot(position, look.Up) / reach + 1) * ImageSize / 2, Vector3.Dot(position, look.Back));
                }
            }
            return (pixels, color, light);
        }

        private int Count(RenderPropVolume volume, Look[] looks, Vector3 middle, float reach, int level, float ragged,
            out Vector3 color, out float light, bool withSun)
        {
            var pixels = 0;
            color = default;
            light = 0;
            for (var turn = 0; turn < looks.Length; turn++)
            {
                _cancellation.ThrowIfCancellationRequested();
                var look = looks[turn];
                var direction = Oblique(-look.Back);
                for (var pixel = 0; pixel < ImageSize * ImageSize; pixel++)
                {
                    var eye = middle + reach * (1.01f * look.Back + look.Right * ((pixel % ImageSize + 0.5f) * 2 / ImageSize - 1) +
                        look.Up * ((pixel / ImageSize + 0.5f) * 2 / ImageSize - 1));
                    if (volume.Trace(eye, direction, level, ragged, (uint)turn, Suns[0]) is not { } hit)
                        continue;
                    pixels++;
                    color += hit.Color;
                    if (!withSun)
                        continue;
                    light += hit.Light * hit.Color.Y;
                    for (var sun = 1; sun < Suns.Length; sun++)
                        light += volume.Trace(eye, direction, level, ragged, (uint)turn, Suns[sun])!.Value.Light * hit.Color.Y;
                }
            }
            return pixels;
        }
    }
}
