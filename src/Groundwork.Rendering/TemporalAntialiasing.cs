using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering;

/// <summary>Root constants of TemporalResolve.hlsl.</summary>
[StructLayout(LayoutKind.Sequential)]
internal record struct TemporalResolveConstants
{
    // Rows that turn (x, y, 1, 1 / view depth) of a pixel into homogeneous pixels of the last frame.
    internal Vector4 AcrossRow;
    internal Vector4 DownRow;
    internal Vector4 DepthRow;
    // 1 / view depth = (DepthScale - depth) * InverseDepthOffset.
    internal float DepthScale;
    internal float InverseDepthOffset;
    internal float Exposure;
    internal uint UsesHistory;
    internal int Width;
    internal int Height;
    internal float InverseWidth;
    internal float InverseHeight;
}

/// <summary>Everything that the place of a surface in one image depends on.</summary>
/// <param name="Origin">Canonical position of the local origin of the view. It moves during a flight.</param>
internal readonly record struct TemporalCamera(PropPoint Origin, Matrix4x4 View, float VerticalFieldOfView, float NearPlane,
    float FarPlane, int Width, int Height)
{
    // A faster turn leaves almost nothing of the last image, like a cut to another camera.
    private const float TurnLimit = 0.866f; // 30 degrees

    internal static TemporalCamera Create(in RenderScene scene, int width, int height) => new(scene.PropOrigin ??
        (scene.ShadowOrigin is { } shadow ? new(shadow.X, shadow.Y, shadow.Z) : default),
        scene.View, scene.VerticalFieldOfView, scene.NearPlane, scene.FarPlane, width, height);

    internal TemporalResolveConstants WithoutHistory(float exposure)
    {
        var span = (double)FarPlane - NearPlane;
        return new()
        {
            DepthScale = (float)(FarPlane / span),
            InverseDepthOffset = (float)(span / (NearPlane * (double)FarPlane)),
            Exposure = exposure,
            Width = Width,
            Height = Height,
            InverseWidth = 1f / Width,
            InverseHeight = 1f / Height,
        };
    }

    /// <summary>Describes the way from a pixel of this image back to the last one. False if the last image must not be used.</summary>
    internal bool TryContinue(in TemporalCamera last, float exposure, out TemporalResolveConstants constants)
    {
        constants = WithoutHistory(exposure);
        if (Width != last.Width || Height != last.Height || VerticalFieldOfView != last.VerticalFieldOfView)
            return false;
        // The rows of a view rotation hold the axes of the scene, so a product of two of them turns one camera into the other.
        var turn = Rotation(Matrix4x4.Transpose(Rotation(View)) * Rotation(last.View));
        if (!(turn.M33 > TurnLimit))
            return false;
        var (eye, lastEye) = (Eye(View), Eye(last.View));
        var travel = Vector3.TransformNormal(new(
            (float)(eye.X + Origin.X - lastEye.X - last.Origin.X),
            (float)(eye.Y + Origin.Y - lastEye.Y - last.Origin.Y),
            (float)(eye.Z + Origin.Z - lastEye.Z - last.Origin.Z)), last.View);
        if (!float.IsFinite(travel.LengthSquared()))
            return false;

        // A pixel looks along (x * step - width * step / 2, height * step / 2 - y * step, -1) for a view depth of one.
        var step = 2 * MathF.Tan(VerticalFieldOfView / 2) / Height;
        var (halfWidth, halfHeight) = (Width / 2f, Height / 2f);
        var right = Row(turn.M11, turn.M21, turn.M31, travel.X);
        var up = Row(turn.M12, turn.M22, turn.M32, travel.Y);
        var depth = -Row(turn.M13, turn.M23, turn.M33, travel.Z);
        constants = constants with
        {
            AcrossRow = right / step + depth * halfWidth,
            DownRow = depth * halfHeight - up / step,
            DepthRow = depth,
            UsesHistory = 1,
        };
        return true;

        Vector4 Row(float x, float y, float z, float offset) =>
            new(x * step, -y * step, (y * halfHeight - x * halfWidth) * step - z, offset);
    }

    internal Vector3 EyeForTests => Eye(View) is var eye ? new((float)eye.X, (float)eye.Y, (float)eye.Z) : default;

    private static Matrix4x4 Rotation(Matrix4x4 value) => value with { M41 = 0, M42 = 0, M43 = 0 };

    private static (double X, double Y, double Z) Eye(in Matrix4x4 view) => (
        -((double)view.M41 * view.M11 + (double)view.M42 * view.M12 + (double)view.M43 * view.M13),
        -((double)view.M41 * view.M21 + (double)view.M42 * view.M22 + (double)view.M43 * view.M23),
        -((double)view.M41 * view.M31 + (double)view.M42 * view.M32 + (double)view.M43 * view.M33));
}

/// <summary>
/// CPU reference for TemporalResolve.hlsl. Every frame samples the scene at another place inside the pixel. The resolve
/// finds each surface in the last image and adds a small share of the new one, so the image becomes the mean of many samples.
/// The neighbours of a pixel bound what the last image can contribute, which removes places that were hidden before.
/// </summary>
internal static class TemporalAntialiasing
{
    internal const int Phases = 8;
    internal const float NewShare = 0.1f;
    private const float MaximumColor = 65504;

    /// <summary>Offset of the image in pixels, less than half a pixel. All phases together have a mean of zero.</summary>
    internal static Vector2 Offset(uint frame)
    {
        var index = frame % Phases + 1;
        // Halton sequence with the bases 2 and 3. The means of its first eight values are 57 / 128 and 1 / 2.
        return new(RadicalInverse(index, 2) - 57f / 128, RadicalInverse(index, 3) - 0.5f);

        static float RadicalInverse(uint index, uint radix)
        {
            float share = 1, value = 0;
            for (; index > 0; index /= radix)
            {
                share /= radix;
                value += share * (index % radix);
            }
            return value;
        }
    }

    /// <summary>Color of one pixel. The fourth component stays as in the new image: two marks a point source.</summary>
    internal static Vector4 Resolve(in TemporalResolveConstants constants, Func<int, int, Vector4> color, Func<int, int, float> depth,
        Func<int, int, Vector4> history, int x, int y)
    {
        var c = constants;
        var source = color(x, y);
        // Point sources are sharper than a pixel and do not move with the offset.
        if (c.UsesHistory == 0 || source.W > 1)
            return source;
        Vector3 sum = default, squares = default, low = new(float.MaxValue), high = new(float.MinValue);
        var nearest = 1f;
        for (var down = -1; down <= 1; down++)
        for (var across = -1; across <= 1; across++)
        {
            var (px, py) = (Math.Clamp(x + across, 0, c.Width - 1), Math.Clamp(y + down, 0, c.Height - 1));
            var value = Shown(color(px, py), c.Exposure);
            sum += value;
            squares += value * value;
            low = Vector3.Min(low, value);
            high = Vector3.Max(high, value);
            // The edge of a near surface moves with that surface.
            nearest = MathF.Min(nearest, depth(px, py));
        }
        // The sky is too far away to move with the position of the camera.
        var pixel = new Vector4(x + 0.5f, y + 0.5f, 1, nearest < 1 ? (c.DepthScale - nearest) * c.InverseDepthOffset : 0);
        var distance = Vector4.Dot(c.DepthRow, pixel);
        var place = new Vector2(Vector4.Dot(c.AcrossRow, pixel), Vector4.Dot(c.DownRow, pixel)) / distance;
        if (!(distance > 0 && place.X >= 0 && place.Y >= 0 && place.X <= c.Width && place.Y <= c.Height))
            return source;

        var mean = sum / 9;
        var deviation = Vector3.SquareRoot(Vector3.Max(squares / 9 - mean * mean, Vector3.Zero));
        var old = Shown(History(c, history, place), c.Exposure);
        old = Vector3.Min(Vector3.Max(old, Vector3.Max(low, mean - deviation)), Vector3.Min(high, mean + deviation));
        return new(Linear(Vector3.Lerp(old, Shown(source, c.Exposure), NewShare), c.Exposure), source.W);
    }

    // Catmull-Rom keeps the image sharp over many frames. The four corners have almost no weight and are left out.
    private static Vector4 History(in TemporalResolveConstants constants, Func<int, int, Vector4> history, Vector2 place)
    {
        var (width, height) = (constants.Width, constants.Height);
        var center = new Vector2(MathF.Floor(place.X - 0.5f), MathF.Floor(place.Y - 0.5f)) + new Vector2(0.5f);
        var f = place - center;
        var w0 = f * (new Vector2(-0.5f) + f * (Vector2.One - 0.5f * f));
        var w1 = Vector2.One + f * f * (new Vector2(-2.5f) + 1.5f * f);
        var w2 = f * (new Vector2(0.5f) + f * (new Vector2(2) - 1.5f * f));
        var w3 = f * f * (new Vector2(-0.5f) + 0.5f * f);
        var inner = w1 + w2;
        var middle = center + w2 / inner;
        var (before, after) = (center - Vector2.One, center + new Vector2(2));
        var value = Sample(middle.X, middle.Y) * (inner.X * inner.Y) +
            Sample(middle.X, before.Y) * (inner.X * w0.Y) + Sample(middle.X, after.Y) * (inner.X * w3.Y) +
            Sample(before.X, middle.Y) * (w0.X * inner.Y) + Sample(after.X, middle.Y) * (w3.X * inner.Y);
        return value / (inner.X * inner.Y + inner.X * (w0.Y + w3.Y) + inner.Y * (w0.X + w3.X));

        Vector4 Sample(float px, float py)
        {
            var (left, top) = ((int)MathF.Floor(px - 0.5f), (int)MathF.Floor(py - 0.5f));
            var (across, down) = (px - 0.5f - left, py - 0.5f - top);
            return Vector4.Lerp(Vector4.Lerp(Load(left, top), Load(left + 1, top), across),
                Vector4.Lerp(Load(left, top + 1), Load(left + 1, top + 1), across), down);
        }

        Vector4 Load(int px, int py) => history(Math.Clamp(px, 0, width - 1), Math.Clamp(py, 0, height - 1));
    }

    // One very bright sample must not outweigh all others, so the mean is taken from values below one.
    private static Vector3 Shown(Vector4 color, float exposure)
    {
        var exposed = Vector3.Min(Vector3.Max(new(color.X, color.Y, color.Z), Vector3.Zero), new(MaximumColor)) * exposure;
        return exposed / (1 + MathF.Max(exposed.X, MathF.Max(exposed.Y, exposed.Z)));
    }

    private static Vector3 Linear(Vector3 shown, float exposure) => Vector3.Min(
        shown / (MathF.Max(1 - MathF.Max(shown.X, MathF.Max(shown.Y, shown.Z)), 1e-6f) * exposure), new(MaximumColor));
}
