using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

/// <summary>CPU reference of ApplyGroundRelief in TerrainGround.hlsli. Heights and places are in metres.</summary>
/// <param name="Height">Height above the middle of the surface at a place on it, at full strength.</param>
/// <param name="Limit">Greatest height of the texture at full strength.</param>
/// <param name="Share">Share of the depth that other reasons than the eye leave.</param>
internal readonly record struct GroundReliefReference(Func<Vector3, float> Height, float Limit, float Share = 1)
{
    /// <summary>Share of the depth that is left at this distance and this cosine between view and surface.</summary>
    internal static float Strength(float distance, float facing) =>
        Math.Clamp((8 - distance) / 3, 0, 1) * Math.Clamp((facing - .1f) / .15f, 0, 1);

    internal static float Steps(float facing) => 4 + 8 * (1 - facing);

    /// <summary>The place on the flat surface whose texture the eye sees, the height there and the share of sunlight.</summary>
    internal (Vector3 Place, float Height, float Sunlight) See(Vector3 place, Vector3 normal, Vector3 eye, Vector3 toLight)
    {
        var distance = (eye - place).Length();
        var view = (place - eye) / distance;
        var facing = -Vector3.Dot(view, normal);
        var strength = Share * Strength(distance, facing);
        if (strength <= 0) return (place, 0, 1);
        var (seen, height) = Meet(place, normal, view, strength, Steps(facing));
        return (seen, height, float.Lerp(1, Shade(seen, height, normal, toLight, strength), strength));
    }

    /// <summary>Where the ray first goes below the relief, and the height there.</summary>
    internal (Vector3 Place, float Height) Meet(Vector3 place, Vector3 normal, Vector3 view, float strength, float steps)
    {
        var facing = -Vector3.Dot(view, normal);
        var way = (view + facing * normal) / facing;
        var limit = Limit * strength;
        float high = limit, above = limit - strength * Height(place - limit * way);
        for (var index = 1; index < steps + 1; index++)
        {
            var low = Math.Max(limit - index * 2 * limit / steps, -limit);
            var below = low - strength * Height(place - low * way);
            if (below <= 0)
            {
                var met = high - (high - low) * above / Math.Max(above - below, 1e-9f);
                return (place - met * way, met);
            }
            (high, above) = (low, below);
        }
        return (place + limit * way, -limit);
    }

    internal float Shade(Vector3 place, float height, Vector3 normal, Vector3 toLight, float strength)
    {
        var rise = Vector3.Dot(normal, toLight);
        if (rise <= 0) return 1;
        var limit = Limit * strength;
        var way = (toLight - rise * normal) / Math.Max(rise, .15f);
        var covered = 0f;
        for (var index = 1; index <= 5; index++)
        {
            var ray = float.Lerp(height, limit, index * index / 25f);
            covered = Math.Max(covered, strength * Height(place + (ray - height) * way) - ray);
        }
        return 1 - Math.Clamp(covered / Math.Max(.25f * limit, 1e-9f), 0, 1);
    }
}
