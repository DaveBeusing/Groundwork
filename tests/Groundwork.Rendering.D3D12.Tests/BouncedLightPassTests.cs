using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    // The picture of the adapter against the probes of the processor, after the same frames.
    [TestMethod]
    [DataRow("cave", 0f, false)]
    [DataRow("cave", 0f, true)]
    [DataRow("gorge", 0f, false)]
    [DataRow("room", 10f, false)]
    [DataRow("lamp", 0f, false)]
    public void WarpBouncedLightMatchesTheReference(string name, float lamp, bool drops)
    {
        const int Width = 96, Height = 64;
        const float FieldOfView = 1.2f;
        var (scene, eye, forward) = name switch
        {
            "cave" => (BouncedLightScene.CaveMouth(), new Vector3(31.4f, 22, 21.7f), new Vector3(0.05f, 1, -0.1f)),
            "gorge" => (BouncedLightScene.Gorge(), new(31.2f, 24, 20.6f), new(0.35f, 1, 0.3f)),
            _ => (BouncedLightScene.Room(false), new(29.2f, 29.1f, 21.7f), new(0.8f, 1, -0.1f)),
        };
        forward = Vector3.Normalize(forward);
        var view = Matrix4x4.CreateLookTo(eye, forward, Vector3.UnitZ);
        var right = new Vector3(view.M11, view.M21, view.M31);
        var up = new Vector3(view.M12, view.M22, view.M32);
        var sun = new RenderSunlight(lamp > 0 ? -forward : Vector3.Normalize(new(0.35f, -0.6f, 0.72f)), new(lamp > 0 ? 0.6f : 0.9f),
            lamp > 0 ? Vector3.Zero : new(0.4f, 0.5f, 0.6f)) { EyeRangeMeters = lamp };
        // A lamp of the scene with a cone stands for the head lamp. Its own light has other tests, so it points away from the view.
        RenderLamp[] lamps = name == "lamp" ? [new(eye, new(12, 11, 9), 40) { Direction = -forward, ConeDegrees = 100, InnerConeDegrees = 60 }] : [];
        if (name == "lamp")
            sun = sun with { Direct = Vector3.Zero, Ambient = Vector3.Zero };
        var mesh = scene.Mesh();
        var surface = scene.Surface(mesh);
        var place = new PropPoint(scene.Origin.X + eye.X, scene.Origin.Y + eye.Y, scene.Origin.Z + eye.Z);
        var drawn = new RenderScene(Matrix4x4.Identity, Vector4.One, view, FieldOfView, 0.1f, 200)
        {
            Sunlight = sun, PropOrigin = new(scene.Origin.X, scene.Origin.Y, scene.Origin.Z), PropEye = place, BouncedLight = new(1),
            Lamps = [.. lamps],
        };
        // Some lists are recorded and then dropped, also the one that brings a new surface.
        var drop = false;
        var hooks = new GpuRetirementTestHooks(RejectRecordedPlan: _ => drop);
        var gpu = new GpuDevice(true, enableDebugLayer: true, enableDred: true, retirementHooks: hooks, region: new([new(mesh, Vector3.Zero)]));
        using (gpu)
        {
            ulong sequence = 0;
            var even = Picture(drawn with { BouncedLight = null });
            // No surface, no strength and no option give the same picture.
            Assert.IsTrue(even.SequenceEqual(Picture(drawn)));
            var old = drops ? BouncedLightScene.Gorge().Surface() : surface;
            gpu.ActiveMeshGeometry!.BouncedSurface = new(old);
            Assert.IsTrue(even.SequenceEqual(Picture(drawn with { BouncedLight = new(0) })));
            Assert.IsTrue(even.SequenceEqual(Picture(drawn with { BouncedLight = null })));

            var schedule = new BouncedLightSchedule();
            schedule.Reset();
            var probes = new BouncedLightProbes();
            BouncedLightConstants constants = default;
            byte[] picture = [];
            for (var frame = 0; frame < 24; frame++)
            {
                if (drops && frame == 6)
                    gpu.ActiveMeshGeometry.BouncedSurface = new(old = surface);
                constants = BouncedLightConstants.Create(old, sun, 1, eye, eye + RenderSunlight.EyeOffset.X * right + RenderSunlight.EyeOffset.Y * up,
                    Vector3.Normalize(new((float)place.X, (float)place.Y, (float)place.Z)), scene.Origin, null, schedule.Epoch, lamps);
                var entries = schedule.Next(old, constants, GridPoint.Floor(scene.Origin.X, scene.Origin.Y, scene.Origin.Z));
                if (drop = drops && frame is (0 or 1 or 6 or 9))
                {
                    Assert.ThrowsExactly<InvalidOperationException>(() => Picture(drawn));
                    drop = false;
                    continue;
                }
                probes.Update(old, constants, entries);
                schedule.Confirm();
                picture = Picture(drawn);
            }
            var errors = new List<float>();
            var changed = 0;
            var half = MathF.Tan(FieldOfView / 2);
            for (var y = 0; y < Height; y++)
            {
                for (var x = 0; x < Width; x++)
                {
                    var ray = Vector3.Normalize(forward + right * (half * Width / Height * ((x + 0.5f) * 2 / Width - 1)) + up * (half * (1 - (y + 0.5f) * 2 / Height)));
                    if (!scene.Cast(eye, ray, out var distance, out var normal, out var color) || distance > 60)
                        continue;
                    var at = eye + ray * distance;
                    var toLight = constants.LampRange > 0 ? constants.Light - at : constants.Light;
                    var direct = constants.Direct * (constants.LampRange > 0 ? lamp * lamp / (lamp * lamp + toLight.LengthSquared()) : 1);
                    var light = probes.Sample(constants, at, normal, constants.Sky) + direct * MathF.Max(Vector3.Dot(normal, Vector3.Normalize(toLight)), 0);
                    for (var channel = 0; channel < 3; channel++)
                    {
                        var index = (y * Width + x) * 4 + channel;
                        errors.Add(MathF.Abs(MathF.Min(MathF.Round(color[channel] * 255) * light[channel], 255) - picture[index]));
                        changed += Math.Abs(picture[index] - even[index]) > 8 ? 1 : 0;
                    }
                }
            }
            errors.Sort();
            Console.WriteLine($"BOUNCED LIGHT {name}: values={errors.Count}; changed={changed}; mean error={errors.Average():0.000}/255; p99={errors[errors.Count * 99 / 100]:0.0}/255");
            Assert.IsGreaterThan(Width * Height, errors.Count);
            Assert.IsGreaterThan(errors.Count / 20, changed);
            // Pixels at an edge can show the face beside the one that the ray of their middle meets.
            Assert.IsLessThan(1f, errors.Average());
            Assert.IsLessThan(4f, errors[errors.Count * 98 / 100]);
            Assert.IsNull(gpu.CaptureDred());

            byte[] Picture(RenderScene sample)
            {
                var image = GpuDevice.RenderOffscreen(gpu, Width, Height, new(++sequence, Vector4.Zero, sample));
                var pixels = new byte[Width * Height * 4];
                for (var y = 0; y < Height; y++)
                    for (var x = 0; x < Width; x++)
                        image.ColorAt(x, y).CopyTo(pixels.AsSpan((y * Width + x) * 4));
                return pixels;
            }
        }
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
    }

    // A still view otherwise keeps its image, and after an edit draws only the part that the edit covers.
    [TestMethod]
    public void WarpBouncedLightDrawsTheWholeImageOfAStillView()
    {
        var scene = BouncedLightScene.Gorge();
        var eye = new Vector3(31.2f, 24, 20.6f);
        var view = Matrix4x4.CreateLookTo(eye, Vector3.Normalize(new(0.35f, 1, 0.3f)), Vector3.UnitZ);
        // The edit adds a triangle to one small mesh in the middle of the view. A new number of triangles counts as a change also
        // without the preserved window image, which needs an environment variable.
        var ground = scene.Mesh();
        RenderMeshRegion before = new([new(ground, Vector3.Zero), new(Stone(1), Vector3.Zero)]);
        RenderMeshRegion after = new([new(ground, Vector3.Zero), new(Stone(2), Vector3.Zero)]);
        var drawn = new RenderScene(Matrix4x4.Identity, Vector4.One, view, 1.2f, 0.1f, 200)
        {
            Sunlight = new(Vector3.Normalize(new(0.35f, -0.6f, 0.72f)), new(0.9f), new(0.4f)),
            PropOrigin = new(scene.Origin.X, scene.Origin.Y, scene.Origin.Z),
            PropEye = new(scene.Origin.X + eye.X, scene.Origin.Y + eye.Y, scene.Origin.Z + eye.Z),
        };
        Assert.IsNotNull(Damage(null));
        Assert.IsNull(Damage(new(1)));

        RenderMesh Stone(int triangles)
        {
            var middle = eye + 4 * Vector3.Normalize(new(0.35f, 1, 0.3f));
            var normal = PackedTerrainNormal.Encode(Vector3.UnitZ);
            Vector3[] corners = [middle, middle + new Vector3(0.3f, 0, 0), middle + new Vector3(0, 0, 0.3f)];
            return RenderMesh.CreateWithTerrainNormals([.. Enumerable.Repeat(corners, triangles).SelectMany(static part => part)],
                [.. Enumerable.Range(0, 3 * triangles).Select(static index => (uint)index)],
                [.. Enumerable.Repeat(0xFF808080, 3 * triangles)], [.. Enumerable.Repeat(normal, 3 * triangles)]);
        }

        GpuDevice.ScreenDamage? Damage(RenderBouncedLight? light)
        {
            using var gpu = new GpuDevice(true, region: before);
            var frame = new RenderFrame(1, Vector4.Zero, drawn with { BouncedLight = light });
            using var target = gpu.CreateSkyTimingTargetForTests(96, 64, preservesColor: true);
            gpu.ActiveMeshGeometry!.BouncedSurface = new(scene.Surface(ground));
            gpu.RenderDamageReadbackForTests(target, frame, out _);
            var old = gpu.ActiveMeshGeometry;
            gpu.ActiveMeshGeometry = gpu.PrepareMeshGeometry(after);
            gpu.ActiveMeshGeometry.BouncedSurface = old.BouncedSurface;
            old.Dispose();
            gpu.RenderDamageReadbackForTests(target, frame with { Sequence = 2 }, out var damage);
            return damage;
        }
    }
}
