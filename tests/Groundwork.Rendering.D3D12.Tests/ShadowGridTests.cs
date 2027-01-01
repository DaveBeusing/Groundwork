using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class ShadowGridTests
{
    /// <summary>The texel grid of both maps stays in place on the ground while the sun moves by one frame. Otherwise shadow edges flicker.</summary>
    [TestMethod]
    [DataRow(4096, 6000)]
    [DataRow(8192, 6000)]
    [DataRow(8192, 9000)]
    public void ShadowTexelsStayInPlaceWhileTheSunMoves(int radius, int firstTick)
    {
        const int dayTicks = 36_000;
        var up = Vector3.Normalize(new(0.45f, 0.85f, 0.27f));
        var forward = Vector3.Normalize(Vector3.Cross(Vector3.UnitX, up));
        var eye = 1.65f * up;
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.CreateLookTo(eye, forward, up), 1, 0.08f, 2400)
            { ShadowOrigin = new((double)radius * up.X, (double)radius * up.Y, (double)radius * up.Z) };
        // The same camera with another local origin sees the same grid.
        var shift = new Vector3(12, -7, 5);
        var rebased = scene with
        {
            View = Matrix4x4.CreateLookTo(eye - shift, forward, up),
            ShadowOrigin = new((double)radius * up.X + shift.X, (double)radius * up.Y + shift.Y, (double)radius * up.Z + shift.Z),
        };
        (Vector2 Near, Vector2 Far) last = default;
        for (var frame = 0; frame < 120; frame++)
        {
            var angle = (firstTick + frame) * Math.Tau / dayTicks;
            var basis = ShadowBasis.Create(new(0, (float)Math.Sin(angle), (float)Math.Cos(angle)));
            var (near, far) = basis.FitCascades(scene, 16f / 9);
            var places = (Near: Texel(basis, near, 10 * forward), Far: Texel(basis, far, 40 * forward));
            var moved = basis.FitCascades(rebased, 16f / 9);
            Assert.IsLessThan(0.01f, Step(places.Near, Texel(basis, moved.Near, 10 * forward - shift)), $"Near map after a rebase, frame {frame}");
            Assert.IsLessThan(0.01f, Step(places.Far, Texel(basis, moved.Far, 40 * forward - shift)), $"Far map after a rebase, frame {frame}");
            if (frame != 0)
            {
                Assert.IsLessThan(0.1f, Step(last.Near, places.Near), $"Near map, frame {frame}");
                Assert.IsLessThan(0.1f, Step(last.Far, places.Far), $"Far map, frame {frame}");
            }
            last = places;
        }

        static Vector2 Texel(ShadowBasis basis, ShadowCascade cascade, Vector3 place)
        {
            var projected = basis.Project(place);
            return new Vector2(projected.X - cascade.Area.X, projected.Y - cascade.Area.Y) * (512 * cascade.Area.Z);
        }

        // Whole texels do not change the image.
        static float Step(Vector2 from, Vector2 to)
        {
            var change = to - from;
            return Math.Max(Math.Abs(change.X - MathF.Round(change.X)), Math.Abs(change.Y - MathF.Round(change.Y)));
        }
    }
}
