using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering;

/// <summary>64 parts of one burst: their place in the pool in the lower half and the burst in the upper one, and the first part.</summary>
internal readonly record struct ParticleBlock(uint PlaceBurst, uint First);

/// <summary>One part as the graphics card keeps it. The position counts from the anchor of the frame.</summary>
internal record struct ParticleState(Vector3 Position, uint Owner, Vector3 Velocity, float Resting);

/// <summary>One burst as the shader reads it. Positions count from the anchor of the frame.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly record struct ParticleBurstConstants(Vector3 Position, float Radius, Vector3 Direction, float Spread,
    Vector3 Gravity, float Drag, Vector3 Wind, float Turbulence, Vector3 Color, float Opacity, Vector2 Speed, Vector2 Size,
    float Bounce, float Friction, int Age, uint Emission, uint LifeLow, uint LifeRange, uint KindCount, uint Serial,
    uint Seed, uint Padding0, uint Padding1, uint Padding2);

/// <summary>What the scene shows at one place of the image.</summary>
internal readonly record struct ParticleSurface(Vector3 Point, Vector3 Normal, bool Water = false);

/// <summary>CPU reference for the motion and the order of parts in Particles.hlsl.</summary>
internal static class ParticleMotion
{
    /// <summary>Steps that one frame catches up on: one captured frame that was never drawn and the next one. Parts stand still
    /// for the rest, but they still end in time.</summary>
    internal const int MostSteps = 2 * RenderParticlePool.StepsPerFrame;
    internal const int Groups = 16;
    internal const float NearestGroup = .5f;

    internal static uint Steps(float seconds) => (uint)MathF.Round(seconds * RenderParticlePool.StepsPerSecond);

    /// <summary>Shortest and longest life in steps.</summary>
    internal static (uint X, uint Y) LifeSteps(in RenderParticleBurst burst) => (Math.Max(1, Steps(burst.LifeSeconds.X)), Math.Max(1, Steps(burst.LifeSeconds.Y)));

    internal static ParticleBurstConstants Prepare(in RenderParticlePool.LiveBurst live, long step, PropPoint anchor)
    {
        var burst = live.Burst;
        var place = burst.Position.RelativeTo(anchor);
        var life = LifeSteps(burst);
        return new(new((float)place.X, (float)place.Y, (float)place.Z), burst.RadiusMeters, burst.Direction, burst.SpreadCosine, burst.Gravity, burst.Drag,
            burst.Wind, burst.Turbulence, burst.Color, burst.Opacity, burst.Speed, burst.SizeMeters, burst.Bounce, burst.Friction,
            (int)Math.Min(step - live.Birth, int.MaxValue), Steps(burst.EmissionSeconds), life.X, life.Y - life.X + 1,
            (uint)burst.Kind | (uint)burst.Count << 8, live.Serial, burst.Seed, 0, 0, 0);
    }

    internal static (uint X, uint Y, uint Z) Hash(uint x, uint y, uint z)
    {
        unchecked
        {
            (x, y, z) = (x * 1664525u + 1013904223u, y * 1664525u + 1013904223u, z * 1664525u + 1013904223u);
            x += y * z; y += z * x; z += x * y;
            (x, y, z) = (x ^ x >> 16, y ^ y >> 16, z ^ z >> 16);
            x += y * z; y += z * x; z += x * y;
            return (x, y, z);
        }
    }

    /// <summary>Steps since the start of a part, and the steps it lives. Whole numbers, so both are exact.</summary>
    internal static (int Age, uint Life) Time(in ParticleBurstConstants burst, uint index)
    {
        var chance = Hash(index, burst.Seed, 0x54696d65);
        return (burst.Age - (int)((chance.X >> 16) * burst.Emission >> 16), burst.LifeLow + ((chance.Y >> 16) * burst.LifeRange >> 16));
    }

    /// <summary>Whether a part with this age, and the burst that wrote it, is in the air or on the ground.</summary>
    internal static bool Lives(int age, uint life, uint owner, uint serial) => age > 0 && age < life && owner == serial;

    /// <summary>The steps of one frame. A part that was missed at its start never appears.</summary>
    internal static ParticleState Advance(ParticleState part, in ParticleBurstConstants burst, uint index, int steps, Func<Vector3, ParticleSurface?> look)
    {
        var (age, life) = Time(burst, index);
        for (var step = steps - 1; step >= 0; step--)
        {
            var now = age - step;
            if (now < 1 || now >= life)
                continue;
            var seconds = RenderParticlePool.StepSeconds;
            if (now == 1)
            {
                part = Start(burst, index, out var share);
                seconds *= share;
            }
            if (part.Owner == burst.Serial && part.Resting == 0)
                part = Move(part, burst, (now - 1) * RenderParticlePool.StepSeconds, seconds, look);
        }
        return part;
    }

    private static ParticleState Start(in ParticleBurstConstants burst, uint index, out float share)
    {
        var first = Hash(index, burst.Seed, 0x5374617);
        var second = Hash(index, burst.Seed, 0x53746f70);
        share = Unit(second.Z);
        var inside = Ball(Unit(first.X) * 2 - 1, Unit(first.Y)) * (burst.Radius * MathF.Cbrt(Unit(first.Z)));
        var turned = Ball(1 - Unit(second.X) * (1 - burst.Spread), Unit(second.Y));
        var (side, rise) = Axes(burst.Direction);
        var direction = side * turned.X + rise * turned.Y + burst.Direction * turned.Z;
        return new(burst.Position + inside, burst.Serial, direction * (burst.Speed.X + (burst.Speed.Y - burst.Speed.X) * Unit(Hash(index, burst.Seed, 0x53706565).X)), 0);
    }

    private static ParticleState Move(ParticleState part, in ParticleBurstConstants burst, float time, float seconds, Func<Vector3, ParticleSurface?> look)
    {
        var air = burst.Wind;
        if (burst.Turbulence > 0)
            air += burst.Turbulence * Eddies(part.Position - burst.Position, time, burst.Seed);
        part.Velocity = air + (part.Velocity - air) * MathF.Exp(-burst.Drag * seconds) + burst.Gravity * seconds;
        part.Position += part.Velocity * seconds;
        if (look(part.Position) is not { } surface)
            return part;
        // Only a thin layer behind the image counts. What is farther behind may be open space.
        var behind = Vector3.Dot(surface.Point - part.Position, surface.Normal);
        var against = Vector3.Dot(part.Velocity, surface.Normal);
        if (!(behind > 0) || behind > Reach(part.Velocity) || !(against < 0))
            return part;
        // Sparks go out in water and chips sink.
        if (surface.Water && (burst.KindCount & 255) != (uint)RenderParticleKind.Dust)
            return part with { Owner = 0 };
        part.Position += surface.Normal * behind;
        part.Velocity = (part.Velocity - surface.Normal * against) * (1 - burst.Friction) - surface.Normal * (against * burst.Bounce);
        // Gravity of one step is not a movement. Dust stays in the wind.
        var slow = .2f + burst.Gravity.Length() * RenderParticlePool.StepSeconds;
        if ((burst.KindCount & 255) != (uint)RenderParticleKind.Dust && part.Velocity.LengthSquared() < slow * slow &&
            Vector3.Dot(burst.Gravity, surface.Normal) < -.5f * burst.Gravity.Length())
            (part.Velocity, part.Resting) = (Vector3.Zero, 1);
        return part;
    }

    /// <summary>The water that the camera can reach first: a lake beside or below it, or the sea. Parts rest on ice, so water with
    /// ice does not count.</summary>
    internal static (Vector3 Up, float Altitude, float InverseDiameter) OpenWater(RenderWater? scene)
    {
        if (scene is not { } water)
            return default;
        var (eye, distance) = (water.Eye, Math.Sqrt(water.Eye.LengthSquared));
        var (level, frozen) = (water.RadiusMeters, water.Ice is not null);
        if (water.Lakes is { } lakes)
            foreach (ref readonly var lake in lakes.All)
            {
                // Parts more than this far beside the shore are too small to see them fall into the lake.
                const double beside = 64;
                var away = new PropPoint(eye.X / distance, eye.Y / distance, eye.Z / distance).RelativeTo(lake.Axis);
                if (Math.Sqrt(away.LengthSquared) * water.RadiusMeters < lake.RadiusMeters + beside)
                    (level, frozen) = (water.RadiusMeters + lake.LevelMeters, lake.Ice > 0);
            }
        return frozen ? default : (new((float)(eye.X / distance), (float)(eye.Y / distance), (float)(eye.Z / distance)),
            (float)(distance - level), (float)(.5 / level));
    }

    internal static float Reach(Vector3 velocity) => .25f + 2 * RenderParticlePool.StepSeconds * velocity.Length();

    /// <summary>Two turned layers of a flow whose divergence is zero everywhere. The mean speed is 0.7 and the highest about 1.3.</summary>
    internal static Vector3 Eddies(Vector3 place, float time, uint seed)
    {
        var chance = Hash(seed, 0x45646479, 0);
        var phase = new Vector3(Unit(chance.X), Unit(chance.Y), Unit(chance.Z)) * MathF.Tau;
        var wide = place * .7f + phase + new Vector3(.9f, .7f, .8f) * time;
        var fine = new Vector3(place.Y, place.Z, place.X) * 2.3f + 2 * phase - new Vector3(1.9f, 2.3f, 2.1f) * time;
        var layer = Flow(fine);
        return .35f * Flow(wide) + .2f * new Vector3(layer.Z, layer.X, layer.Y);

        static Vector3 Flow(Vector3 at) => new(MathF.Sin(at.Z) + MathF.Cos(at.Y), MathF.Sin(at.X) + MathF.Cos(at.Z), MathF.Sin(at.Y) + MathF.Cos(at.X));
    }

    /// <summary>Group of this depth, from 0 for the farthest. Two in each doubling of the distance.</summary>
    internal static uint Group(float depth)
    {
        var steps = (int)(BitConverter.SingleToUInt32Bits(depth) >> 22) - (int)(BitConverter.SingleToUInt32Bits(NearestGroup) >> 22);
        return (uint)(Groups - 1 - Math.Clamp(steps, 0, Groups - 1));
    }

    private static float Unit(uint hash) => (hash >> 8) * (1f / 16777216);

    private static Vector3 Ball(float height, float turn)
    {
        var (sine, cosine) = MathF.SinCos(MathF.Tau * turn);
        var radius = MathF.Sqrt(MathF.Max(0, 1 - height * height));
        return new(radius * cosine, radius * sine, height);
    }

    private static (Vector3 Side, Vector3 Rise) Axes(Vector3 direction)
    {
        var side = Vector3.Normalize(MathF.Abs(direction.Z) < .7f ? new Vector3(-direction.Y, direction.X, 0) : new(0, -direction.Z, direction.Y));
        return (side, Vector3.Cross(direction, side));
    }
}
