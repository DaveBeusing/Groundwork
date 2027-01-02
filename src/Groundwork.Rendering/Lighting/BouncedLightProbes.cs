using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>Probes that hold the light around the eye, and the CPU reference of Shaders/BouncedLight.hlsli.</summary>
/// <remarks>
/// Three cascades of 32 probes per axis lie one, two and four metres apart. A probe keeps its place in memory while the
/// cascades follow the eye, so only the entering side needs new light. It takes eight words: the light from six sides
/// around the direction up, the open distance along both ways of the three grid axes, and a tag. The tag names the place
/// that the light belongs to. Other light in the same memory therefore never shows.
/// </remarks>
internal sealed class BouncedLightProbes
{
    internal const int Cascades = 3, ProbesPerAxis = 32, ProbesPerCascade = ProbesPerAxis * ProbesPerAxis * ProbesPerAxis;
    internal const int Slots = Cascades * ProbesPerCascade, ProbeWords = 8;
    internal const int Rays = 64, MaximumSteps = 160;
    // The grid repeats after this many metres. Every cascade needs 32 probes and 32 numbers for the tag.
    internal const int Period = 4096;
    internal const uint EpochMask = 15, UsableProbe = 1u << 31;
    private const int OpenDistance = 31, OffsetSteps = 7;
    private const float OffsetScale = 1f / 16;
    // Behind the mean plane of a cell by less than this, a ray still passes. Ground that bends would else shade itself.
    private const float PlaneTolerance = 0.08f;
    private const float Clearance = 0.2f;
    // A ray from a surface starts this far above it.
    private const float SurfaceLift = 0.25f;
    // A probe with less than this share of a place between eight does not count. The others give up as much.
    private const float LeastShare = 0.01f;
    private const int BuriedRays = Rays / 8;

    internal uint[] Words { get; } = new uint[Slots * ProbeWords];

    internal static Vector3 Direction(int ray, in BouncedLightConstants constants)
    {
        // Spread evenly over the sphere. Half of them lie above the horizon, and none on it.
        var z = 1 - (2 * ray + 1f) / Rays;
        var around = MathF.Sqrt(1 - z * z);
        var (sin, cos) = MathF.SinCos(ray * 2.39996323f);
        return constants.East * (around * cos) + constants.North * (around * sin) + constants.Up * z;
    }

    internal static uint Entry(int cascade, int x, int y, int z) => (uint)(cascade << 15 | z << 10 | y << 5 | x);

    internal static int Slot(int cascade, GridPoint probe) =>
        ((cascade * ProbesPerAxis + (probe.Z & 31)) * ProbesPerAxis + (probe.Y & 31)) * ProbesPerAxis + (probe.X & 31);

    /// <summary>The place and the epoch of a probe in the bits that the tag keeps for them.</summary>
    internal static uint Tag(GridPoint probe, uint epoch) =>
        (uint)(probe.X >> 5 & 31) | (uint)(probe.Y >> 5 & 31) << 5 | (uint)(probe.Z >> 5 & 31) << 10 | epoch << 27;

    private const uint TagPlaceMask = 0x7FFF | EpochMask << 27;

    /// <summary>One update. Every probe reads the light of the update before, so the order does not matter.</summary>
    internal void Update(BouncedLightSurface surface, in BouncedLightConstants constants, ReadOnlySpan<uint> entries)
    {
        var results = new uint[entries.Length * ProbeWords];
        var list = entries.ToArray();
        var values = constants;
        Parallel.For(0, list.Length, index => Trace(surface, values, list[index], results.AsSpan(index * ProbeWords, ProbeWords)));
        for (var index = 0; index < list.Length; index++)
            results.AsSpan(index * ProbeWords, ProbeWords).CopyTo(Words.AsSpan(Slot(list[index], constants) * ProbeWords));
    }

    private static int Slot(uint entry, in BouncedLightConstants constants) =>
        Slot((int)(entry >> 15), ProbeOf(entry, constants));

    private static GridPoint ProbeOf(uint entry, in BouncedLightConstants constants) => constants.Cascade((int)(entry >> 15)) +
        new GridPoint((int)(entry & 31), (int)(entry >> 5 & 31), (int)(entry >> 10 & 31));

    private void Trace(BouncedLightSurface surface, in BouncedLightConstants constants, uint entry, Span<uint> result)
    {
        var cascade = (int)(entry >> 15);
        var probe = ProbeOf(entry, constants);
        float spacing = 1 << cascade;
        // Places in the window, in cells.
        var grid = (probe.ToVector() * spacing) - (constants.Anchor + constants.Window).ToVector();
        var offset = Place(surface, grid, cascade);
        var place = grid + offset.ToVector() * (OffsetScale * spacing);

        Span<Vector3> faces = stackalloc Vector3[6];
        Span<float> weights = stackalloc float[6];
        var buried = 0;
        for (var ray = 0; ray < Rays; ray++)
        {
            var direction = Direction(ray, constants);
            var hit = Cast(surface, place, direction, float.MaxValue, false);
            if (hit.Behind)
                buried++;
            var light = hit.Cell >= 0 ? hit.Behind ? Vector3.Zero : LightAt(surface, constants, place + direction * hit.Distance, direction, hit.Cell) :
                hit.Lost ? Vector3.Zero : Vector3.Dot(direction, constants.Up) > 0 ? constants.Sky : constants.Ground;
            var sides = new Vector3(Vector3.Dot(direction, constants.East), Vector3.Dot(direction, constants.North), Vector3.Dot(direction, constants.Up));
            for (var axis = 0; axis < 3; axis++)
            {
                var side = 2 * axis + (sides[axis] < 0 ? 1 : 0);
                var weight = MathF.Abs(sides[axis]);
                faces[side] += light * weight;
                weights[side] += weight;
            }
        }
        for (var side = 0; side < 6; side++)
            result[side] = PackLight(faces[side] / weights[side]);

        var open = 0u;
        for (var side = 0; side < 6; side++)
        {
            var direction = Vector3.Zero;
            direction[side >> 1] = (side & 1) == 0 ? 1 : -1;
            var hit = Cast(surface, place, direction, 2 * spacing, false);
            var steps = hit.Cell < 0 ? OpenDistance : Math.Clamp((int)(hit.Distance / spacing * 15.5f), 1, OpenDistance);
            open |= (uint)steps << 5 * side;
        }
        result[6] = open;
        result[7] = Tag(probe, constants.Epoch) | (buried > BuriedRays ? 0 : UsableProbe) |
            (uint)(offset.X + 8) << 15 | (uint)(offset.Y + 8) << 19 | (uint)(offset.Z + 8) << 23;
    }

    /// <summary>Moves a probe that lies in rock or close to it into the air beside it, by less than half a step.</summary>
    private static GridPoint Place(BouncedLightSurface surface, Vector3 grid, int cascade)
    {
        var place = grid;
        // In a corner every wall moves the probe once.
        for (var round = 0; round < 3; round++)
        {
            var move = Away(surface, place, cascade == 2 ? 2 : 1);
            if (move == Vector3.Zero)
                break;
            place += move;
        }
        var steps = (place - grid) / (OffsetScale * (1 << cascade));
        return new(Step(steps.X), Step(steps.Y), Step(steps.Z));

        static int Step(float value) => Math.Clamp((int)MathF.Floor(value + 0.5f), -OffsetSteps, OffsetSteps);
    }

    // The way from the closest surface to the clearance before it.
    private static Vector3 Away(BouncedLightSurface surface, Vector3 place, int reach)
    {
        var cell = GridPoint.Floor(place);
        var best = float.MaxValue;
        var move = Vector3.Zero;
        for (var z = -reach; z <= reach; z++)
        {
            for (var y = -reach; y <= reach; y++)
            {
                for (var x = -reach; x <= reach; x++)
                {
                    var near = cell + new GridPoint(x, y, z);
                    if (!Inside(near) || surface.FindCell(near) is var found && found < 0 || (surface.Words[found] & BouncedLightSurface.SolidCell) != 0)
                        continue;
                    var plane = BouncedLightSurface.UnpackPlane(surface.Words[found + 1]);
                    var normal = new Vector3(plane.X, plane.Y, plane.Z);
                    var away = place - near.ToVector() - new Vector3(0.5f);
                    var height = Vector3.Dot(away, normal) - plane.W;
                    // The closest point of this piece of surface.
                    var on = Vector3.Clamp(away - normal * height, new(-0.5f), new(0.5f));
                    var distance = Vector3.DistanceSquared(on, away);
                    if (distance >= best)
                        continue;
                    best = distance;
                    move = height < Clearance - 0.01f ? normal * (Clearance - height) : Vector3.Zero;
                }
            }
        }
        return move;
    }

    private static bool Inside(GridPoint cell) => (uint)cell.X < BouncedLightSurface.WindowCells &&
        (uint)cell.Y < BouncedLightSurface.WindowCells && (uint)cell.Z < BouncedLightSurface.WindowCells;

    /// <param name="Cell">Place of the words of the cell, or -1 in the open.</param>
    /// <param name="Behind">The ray met the back of the surface, so it began in rock.</param>
    /// <param name="Lost">The ray ran out of steps.</param>
    internal readonly record struct Hit(int Cell, float Distance, bool Behind, bool Lost);

    /// <param name="start">In cells of the window.</param>
    /// <param name="leave">Leaves out the cell of the start, for rays that begin on a surface.</param>
    internal static Hit Cast(BouncedLightSurface surface, Vector3 start, Vector3 direction, float length, bool leave)
    {
        var inverse = new Vector3(Inverse(direction.X), Inverse(direction.Y), Inverse(direction.Z));
        var first = GridPoint.Floor(start);
        float distance = 0;
        // The cell before this one, if its surface faces the ray.
        var previous = -1;
        // The cell before this one, if it knows that rock lies here.
        var rock = -1;
        for (var step = 0; step < MaximumSteps; step++)
        {
            // A little ahead, so that a place on a border belongs to the cell behind it.
            var cell = GridPoint.Floor(start + direction * (distance + 0.0005f));
            if (distance >= length || !Inside(cell))
                return new(-1, distance, false, false);
            var size = surface.HasBrick(cell) ? 1 : BouncedLightSurface.BrickCells;
            var corner = new Vector3(cell.X & -size, cell.Y & -size, cell.Z & -size);
            var side = (corner + Vector3.Max(new Vector3(Sign(direction.X), Sign(direction.Y), Sign(direction.Z)), Vector3.Zero) * size - start) * inverse;
            var next = MathF.Max(MathF.Min(side.X, MathF.Min(side.Y, side.Z)), distance);
            var found = size == 1 ? surface.FindCell(cell) : -1;
            if (found < 0 && rock >= 0)
                return new(rock, distance, false, false);
            if (found < 0 || leave && cell == first)
                previous = rock = -1;
            else
            {
                if ((surface.Words[found] & BouncedLightSurface.SolidCell) != 0)
                    return new(found, distance, false, false);
                var plane = BouncedLightSurface.UnpackPlane(surface.Words[found + 1]);
                var normal = new Vector3(plane.X, plane.Y, plane.Z);
                var facing = Vector3.Dot(normal, direction);
                var height = Vector3.Dot(start - cell.ToVector() - new Vector3(0.5f), normal) - plane.W;
                float entry = height + facing * distance, exit = height + facing * next;
                if (MathF.Min(entry, exit) < -PlaneTolerance)
                {
                    var behind = entry < 0 && facing > 0;
                    // The ray went through the surface between the two cells.
                    if (behind && previous >= 0)
                        return new(previous, distance, false, false);
                    return new(found, entry <= 0 ? distance : MathF.Min(-height / facing, next), behind, false);
                }
                var way = side.X <= side.Y && side.X <= side.Z ? direction.X < 0 ? 0 : 3 : side.Y <= side.Z ? direction.Y < 0 ? 1 : 4 :
                    direction.Z < 0 ? 2 : 5;
                rock = (surface.Words[found] >> BouncedLightSurface.RockShift + way & 1) != 0 ? found : -1;
                previous = facing < 0 ? found : -1;
            }
            distance = next;
        }
        return new(-1, distance, false, true);

        static float Inverse(float value) => 1 / (MathF.Abs(value) < 1e-6f ? value < 0 ? -1e-6f : 1e-6f : value);
        static float Sign(float value) => value < 0 ? -1 : 1;
    }

    private Vector3 LightAt(BouncedLightSurface surface, in BouncedLightConstants constants, Vector3 place, Vector3 direction, int found)
    {
        var color = surface.Words[found];
        var normal = -direction;
        if ((color & BouncedLightSurface.SolidCell) == 0)
        {
            var plane = BouncedLightSurface.UnpackPlane(surface.Words[found + 1]);
            normal = new(plane.X, plane.Y, plane.Z);
        }
        var local = place + constants.Window.ToVector() - constants.Fraction;
        var toLight = constants.Light;
        var direct = constants.Direct;
        var length = float.MaxValue;
        if (constants.LampRange > 0)
        {
            toLight -= local;
            var squared = toLight.LengthSquared();
            length = MathF.Sqrt(squared);
            toLight /= MathF.Max(length, 0.001f);
            direct *= constants.LampRange * constants.LampRange / (constants.LampRange * constants.LampRange + squared);
        }
        var light = Vector3.Zero;
        var facing = Vector3.Dot(normal, toLight);
        if (facing > 0 && direct != Vector3.Zero)
        {
            var hit = Cast(surface, place + normal * SurfaceLift, toLight, length - SurfaceLift, true);
            if (hit is { Cell: < 0, Lost: false })
                light = direct * facing;
        }
        var lamp = constants.Lamp.InverseSquaredRange > 0 ? RenderLampGrid.Light(constants.Lamp, local, normal) : Vector3.Zero;
        if (lamp != Vector3.Zero)
        {
            var toLamp = constants.Lamp.Position - local;
            var way = toLamp.Length();
            if (Cast(surface, place + normal * SurfaceLift, toLamp / MathF.Max(way, 0.001f), way - SurfaceLift, true) is { Cell: < 0, Lost: false })
                light += lamp;
        }
        light += Sample(constants, local, normal, Vector3.Zero);
        return light * new Vector3(color & 255, color >> 8 & 255, color >> 16 & 255) / 255;
    }

    /// <summary>The light that a surface gets from all sides except straight from the sun or the lamp.</summary>
    /// <param name="local">In metres from the render origin.</param>
    /// <param name="even">Takes the place of light that no probe knows.</param>
    internal Vector3 Sample(in BouncedLightConstants constants, Vector3 local, Vector3 normal, Vector3 even)
    {
        // A surface without a direction keeps the even light.
        if (normal == Vector3.Zero)
            return even;
        var sides = new Vector3(Vector3.Dot(normal, constants.East), Vector3.Dot(normal, constants.North), Vector3.Dot(normal, constants.Up));
        var light = Vector3.Zero;
        Span<Vector3> faces = stackalloc Vector3[6];
        float open = 1;
        for (var cascade = 0; cascade < Cascades && open > 0.01f; cascade++)
        {
            float spacing = 1 << cascade;
            // From here on in steps of this cascade, from its first probe.
            var first = constants.Cascade(cascade);
            var place = (local + constants.Fraction - (first.ToVector() * spacing - constants.Anchor.ToVector())) / spacing;
            var lifted = place + normal * SurfaceLift;
            var near = Vector3.Min(lifted, new Vector3(ProbesPerAxis - 1) - lifted);
            var inside = Math.Clamp((MathF.Min(near.X, MathF.Min(near.Y, near.Z)) - 0.5f) / 2.5f, 0, 1);
            if (inside <= 0)
                continue;
            var corner = GridPoint.Floor(lifted);
            var part = lifted - corner.ToVector();
            faces.Clear();
            float weights = 0;
            for (var index = 0; index < 8; index++)
            {
                var step = new GridPoint(index & 1, index >> 1 & 1, index >> 2);
                // A probe across the cell adds next to nothing and need not be read. It fades out, so that no edge shows.
                var share = ((index & 1) == 0 ? 1 - part.X : part.X) * ((index & 2) == 0 ? 1 - part.Y : part.Y) *
                    ((index & 4) == 0 ? 1 - part.Z : part.Z) - LeastShare;
                if (share <= 0)
                    continue;
                var probe = first + corner + step;
                var words = Words.AsSpan(Slot(cascade, probe) * ProbeWords, ProbeWords);
                var tag = words[7];
                if ((tag & (TagPlaceMask | UsableProbe)) != (Tag(probe, constants.Epoch) | UsableProbe))
                    continue;
                var at = (corner + step).ToVector() +
                    new Vector3((int)(tag >> 15 & 15) - 8, (int)(tag >> 19 & 15) - 8, (int)(tag >> 23 & 15) - 8) * OffsetScale;
                // Outside the open space around a probe its light does not count.
                var away = lifted - at;
                float over = 0;
                for (var axis = 0; axis < 3; axis++)
                {
                    var steps = words[6] >> 5 * (2 * axis + (away[axis] < 0 ? 1 : 0)) & 31;
                    var reach = steps == OpenDistance ? 0 : away[axis] * 15.5f / steps;
                    over += reach * reach;
                }
                var seen = Math.Clamp((1.6f - MathF.Sqrt(over)) * 2, 0, 1);
                // A probe behind the surface lies on the other side of a wall.
                var toProbe = at - place;
                var above = Vector3.Dot(toProbe, normal) / MathF.Max(toProbe.Length(), 0.001f);
                var front = Math.Clamp(above + 0.1f, 0, 1);
                var weight = share * seen * front;
                if (weight <= 0)
                    continue;
                for (var side = 0; side < 6; side++)
                    faces[side] += weight * UnpackLight(words[side]);
                weights += weight;
            }
            if (weights <= 0)
                continue;
            var known = open * inside * Math.Clamp(weights * 20, 0, 1);
            light += Toward(faces, sides) * (known / weights);
            open -= known;
        }
        return light + even * open;
    }

    /// <summary>The light for a surface that faces between the six sides.</summary>
    /// <remarks>
    /// The squares of a direction blend even light exactly, but lose light on a slope, where every side sees some ground.
    /// The mean with its slope is exact there and for all light that changes evenly. The plain cosines are exact for
    /// light straight from one side, and no light can give more.
    /// </remarks>
    private static Vector3 Toward(ReadOnlySpan<Vector3> faces, Vector3 sides)
    {
        Vector3 squares = Vector3.Zero, cosines = Vector3.Zero, even = Vector3.Zero;
        for (var axis = 0; axis < 3; axis++)
        {
            Vector3 up = faces[2 * axis], down = faces[2 * axis + 1], toward = sides[axis] < 0 ? down : up;
            squares += sides[axis] * sides[axis] * toward;
            cosines += MathF.Abs(sides[axis]) * toward;
            even += (up + down) / 6 + (up - down) * (sides[axis] * 0.5f);
        }
        // Walls and level ground need no correction. Bright sky above would else shine on walls.
        var slope = MathF.Min(4 * sides.Z * sides.Z * (1 - sides.Z * sides.Z), 1);
        return Vector3.Lerp(squares, Vector3.Min(cosines, Vector3.Max(squares, even)), slope);
    }

    /// <summary>Three numbers of nine bits with one exponent of five bits.</summary>
    internal static uint PackLight(Vector3 light)
    {
        light = Vector3.Clamp(light, Vector3.Zero, new(65408));
        var largest = MathF.Max(MathF.Max(light.X, light.Y), MathF.Max(light.Z, 1.0f / 65536));
        var exponent = (BitConverter.SingleToInt32Bits(largest) >> 23) - 126;
        var scale = BitConverter.Int32BitsToSingle(9 - exponent + 127 << 23);
        // The largest number can round up to the next exponent.
        if (MathF.Floor(largest * scale + 0.5f) >= 512)
        {
            exponent++;
            scale *= 0.5f;
        }
        var steps = light * scale + new Vector3(0.5f);
        return (uint)steps.X | (uint)steps.Y << 9 | (uint)steps.Z << 18 | (uint)(exponent + 15) << 27;
    }

    internal static Vector3 UnpackLight(uint packed) =>
        new Vector3(packed & 511, packed >> 9 & 511, packed >> 18 & 511) * BitConverter.Int32BitsToSingle((int)(packed >> 27) - 15 - 9 + 127 << 23);
}
