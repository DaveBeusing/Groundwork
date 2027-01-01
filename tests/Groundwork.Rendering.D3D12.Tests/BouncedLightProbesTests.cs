using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class BouncedLightProbesTests
{
    private static readonly RenderSunlight Day = new(Vector3.Normalize(new(0.35f, -0.6f, 0.72f)), new(1.1f, 1.0f, 0.9f), new(0.3f, 0.35f, 0.45f));
    private static readonly RenderSunlight Overcast = Day with { Direct = Vector3.Zero };

    [TestMethod]
    [DataRow("cave", true)]
    [DataRow("cave", false)]
    [DataRow("gorge", true)]
    [DataRow("gorge", false)]
    [DataRow("room", true)]
    [DataRow("room", false)]
    public void LightFollowsExactPaths(string name, bool sunny)
    {
        var (scene, eye, low, high) = name switch
        {
            "cave" => (BouncedLightScene.CaveMouth(), new Vector3(31.5f, 26, 21.7f), new Vector3(29, 24, 20), new Vector3(34, 42, 24)),
            "gorge" => (BouncedLightScene.Gorge(), new(31, 32, 20), new(28, 20, 18), new(34, 44, 30)),
            _ => (BouncedLightScene.Room(true), new(32, 32, 21.7f), new(28, 28, 20), new(36, 36, 25)),
        };
        var (probes, constants) = Settle(scene, sunny ? Day : Overcast, eye, 6);
        float apart = 0, sum = 0, exact = 0;
        var count = 0;
        foreach (var (middle, normal, _) in scene.Faces())
        {
            var inside = middle + normal * 0.01f;
            if (Vector3.Clamp(inside, low, high) != inside)
                continue;
            var expected = scene.Follow(constants, middle, normal, 384, 8, 7).Y;
            var actual = probes.Sample(constants, middle, normal, constants.Sky).Y;
            apart += MathF.Abs(actual - expected);
            sum += actual;
            exact += expected;
            count++;
        }
        Console.WriteLine($"BOUNCED LIGHT {name} sun={sunny}: faces={count}; exact mean={exact / count:0.0000}; mean error={sum / exact - 1:P1}; error per face={apart / exact:P1}");
        Assert.IsGreaterThan(100, count);
        Assert.IsLessThan(0.2f, MathF.Abs(sum / exact - 1));
        Assert.IsLessThan(0.4f, apart / exact);
    }

    [TestMethod]
    [DataRow(32f, 32f)]
    [DataRow(32f, 10f)]
    [DataRow(2f, 2f)]
    public void ClosedRoomStaysDark(float x, float y)
    {
        var scene = BouncedLightScene.Room(false);
        var (probes, constants) = Settle(scene, Day, new(x, y, 21.7f), 4);
        float sum = 0, most = 0;
        var count = 0;
        foreach (var (middle, normal) in RoomFaces(scene))
        {
            var light = probes.Sample(constants, middle, normal, constants.Sky).Y;
            sum += light;
            most = MathF.Max(most, light);
            count++;
        }
        Console.WriteLine($"BOUNCED LIGHT closed room from {x}, {y}: mean={sum / count / constants.Sky.Y:P2}; max={most / constants.Sky.Y:P2}");
        Assert.AreEqual(288, count);
        Assert.IsLessThan(0.01f, sum / count / constants.Sky.Y);
        Assert.IsLessThan(0.02f, most / constants.Sky.Y);
    }

    [TestMethod]
    public void OpenGroundKeepsItsLight()
    {
        var scene = BouncedLightScene.Ground(20);
        var (probes, constants) = Settle(scene, Day, new(32, 32, 21.7f), 2);
        foreach (var (middle, normal, _) in scene.Faces())
            for (var channel = 0; channel < 3; channel++)
                Assert.AreEqual(1, probes.Sample(constants, middle, normal, constants.Sky)[channel] / constants.Sky[channel], 0.004f, $"{middle}");
    }

    [TestMethod]
    public void RedRockColorsTheWallAcross()
    {
        var scene = BouncedLightScene.Gorge();
        scene.Fill((0, 0, 0), (28, BouncedLightScene.Size, 30), true, new(0.7f, 0.2f, 0.1f));
        var (probes, constants) = Settle(scene, Day with { Direction = Vector3.Normalize(new(0.7f, 0, 0.7f)) }, new(31, 32, 20), 4);
        var light = probes.Sample(constants, new(34, 32.5f, 27.5f), -Vector3.UnitX, constants.Sky);
        Assert.IsGreaterThan(1.3f * light.Z / constants.Sky.Z, light.X / constants.Sky.X);
    }

    [TestMethod]
    public void LampLightsTheCaveThatNoSkyReaches()
    {
        var scene = BouncedLightScene.Room(false);
        var lamp = new RenderSunlight(Vector3.UnitY, new(1), Vector3.Zero) { EyeRangeMeters = 10 };
        var (probes, constants) = Settle(scene, lamp, new(32, 32, 21.7f), 4);
        foreach (var (middle, normal) in RoomFaces(scene))
            Assert.IsGreaterThan(0.05f, probes.Sample(constants, middle, normal, Vector3.Zero).Y);
        // No light leaves the room.
        Assert.IsLessThan(0.001f, probes.Sample(constants, new(20.5f, 32.5f, 20), Vector3.UnitZ, Vector3.Zero).Y);
    }

    // The eye walks out of a cave and along a wall. Ground keeps its light while the probes around it change.
    [TestMethod]
    public void LightRestsOnTheGroundWhileTheEyeMoves()
    {
        var scene = BouncedLightScene.CaveMouth();
        var surface = scene.Surface();
        var schedule = new BouncedLightSchedule();
        var probes = new BouncedLightProbes();
        var places = scene.Faces().Where((face, index) => face.Middle.Y is > 4 and < 34 && face.Middle.X is > 14 and < 50 && index % 5 == 0).ToArray();
        var last = new float[places.Length];
        var steps = new List<float>();
        for (var frame = 0; frame < 160; frame++)
        {
            // Settled first, then six metres per second.
            var eye = new Vector3(31.3f, 32 - 0.1f * Math.Max(frame - 40, 0), 21.7f);
            var constants = Draw(scene, surface, schedule, probes, Day, eye);
            for (var index = 0; index < places.Length; index++)
            {
                var light = probes.Sample(constants, places[index].Middle, places[index].Normal, constants.Sky).Y;
                if (frame > 40)
                    steps.Add(MathF.Abs(light - last[index]));
                last[index] = light;
            }
        }
        steps.Sort();
        Console.WriteLine($"BOUNCED LIGHT steps of a walk: p99={steps[steps.Count * 99 / 100] * 255:0.00}/255; p99.9={steps[steps.Count * 999 / 1000] * 255:0.00}/255; max={steps[^1] * 255:0.00}/255");
        Assert.IsLessThan(1f / 255, steps[steps.Count * 99 / 100]);
        Assert.IsLessThan(6f / 255, steps[steps.Count * 999 / 1000]);
    }

    [TestMethod]
    public void LightArrivesSoonAfterDigging()
    {
        var closed = BouncedLightScene.Room(false);
        var open = BouncedLightScene.Room(true);
        var schedule = new BouncedLightSchedule();
        var probes = new BouncedLightProbes();
        var eye = new Vector3(32, 33, 21.7f);
        var before = closed.Surface();
        for (var frame = 0; frame < 30; frame++)
            Draw(closed, before, schedule, probes, Day, eye);
        var after = open.Surface();
        Assert.IsNotEmpty(after.Changed(before));
        var means = new List<float>();
        for (var frame = 0; frame < 90; frame++)
        {
            var constants = Draw(open, after, schedule, probes, Day, eye);
            means.Add(RoomFaces(open).Average(face => probes.Sample(constants, face.Middle, face.Normal, constants.Sky).Y));
        }
        Console.WriteLine($"BOUNCED LIGHT after digging: 0={means[0] / means[^1]:P0}, 5={means[5] / means[^1]:P0}, 10={means[10] / means[^1]:P0}, 30={means[30] / means[^1]:P0}");
        // Half a second at 60 images per second.
        Assert.IsGreaterThan(0.9f, means[30] / means[^1]);
        Assert.IsLessThan(0.002f, MathF.Abs(means[^1] - means[^2]) / means[^1]);
    }

    [TestMethod]
    public void EveryActiveProbeTakesItsTurn()
    {
        var scene = BouncedLightScene.Gorge();
        var surface = scene.Surface();
        var schedule = new BouncedLightSchedule();
        var constants = scene.Constants(surface, Day, new(31, 32, 20));
        var anchor = GridPoint.Floor(scene.Origin.X, scene.Origin.Y, scene.Origin.Z);
        var wanted = BouncedLightScene.Entries(surface, constants, scene.Origin);
        var first = new HashSet<uint>();
        var frames = 0;
        for (; first.Count < wanted.Length && frames < 200; frames++)
        {
            foreach (var entry in schedule.Next(surface, constants, anchor))
                first.Add(entry);
            schedule.Confirm();
        }
        Assert.AreEqual(wanted.Length, schedule.ActiveProbes);
        Assert.IsTrue(first.SetEquals(wanted));
        Assert.IsLessThanOrEqualTo(wanted.Length / (BouncedLightSchedule.ProbesPerFrame * 3 / 4) + 1, frames);
        // Later every probe comes back about as often.
        var turns = new Dictionary<uint, int>();
        for (var frame = 0; frame < 120; frame++)
        {
            foreach (var entry in schedule.Next(surface, constants, anchor))
                turns[entry] = turns.GetValueOrDefault(entry) + 1;
            schedule.Confirm();
        }
        Assert.HasCount(wanted.Length, turns);
        Console.WriteLine($"BOUNCED LIGHT probes={wanted.Length}; first round={frames} frames; longest wait={120f / turns.Values.Min():0} frames");
        Assert.IsGreaterThan(3, turns.Values.Min());
    }

    [TestMethod]
    public void SurfaceKeepsColorAndPlaneOfTheGround()
    {
        var scene = BouncedLightScene.Ground(20);
        scene.Fill((10, 10, 19), (20, 20, 20), true, new(0.2f, 0.4f, 0.8f));
        var surface = scene.Surface();
        var anchor = GridPoint.Floor(scene.Origin.X, scene.Origin.Y, scene.Origin.Z);
        var fraction = BouncedLightSurface.Fraction(scene.Origin, anchor);
        var place = new Vector3(14.5f, 14.5f, 20) + fraction - (surface.Minimum - anchor).ToVector();
        var cell = GridPoint.Floor(place);
        var found = surface.FindCell(cell);
        Assert.IsGreaterThan(0, found);
        Assert.AreEqual(51u | 102u << 8 | 204u << 16, surface.Words[found] & 0xFFFFFF);
        // Rock lies below this cell and nowhere else around it.
        Assert.AreEqual(1u << BouncedLightSurface.RockShift + 4, surface.Words[found] & ~0xFFFFFFu);
        var plane = BouncedLightSurface.UnpackPlane(surface.Words[found + 1]);
        Assert.AreEqual(1, plane.Z, 1e-4f);
        Assert.AreEqual(place.Z - cell.Z - 0.5f, plane.W, 1e-3f);
        Assert.AreEqual(-1, surface.FindCell(cell + new GridPoint(0, 0, 2)));
        Assert.IsLessThan(600 * 1024, surface.Bytes);
        Assert.IsNull(BouncedLightSurface.TryCreate([new(scene.Mesh(), 0, 100)], scene.Origin, 1024));
        Assert.IsNull(BouncedLightSurface.TryCreate([], scene.Origin, 2 << 20));
        Assert.IsEmpty(surface.Changed(scene.Surface()));
    }

    [TestMethod]
    public void WordsKeepLightAndPlanes()
    {
        Assert.AreEqual(208, Unsafe.SizeOf<BouncedLightConstants>());
        var random = new Random(3);
        for (var index = 0; index < 2000; index++)
        {
            var scale = MathF.Pow(2, random.Next(-12, 12));
            var light = new Vector3(random.NextSingle(), random.NextSingle(), random.NextSingle()) * scale;
            var largest = MathF.Max(light.X, MathF.Max(light.Y, light.Z));
            Assert.IsLessThanOrEqualTo(largest / 250 + 1e-7f, Vector3.Distance(light, BouncedLightProbes.UnpackLight(BouncedLightProbes.PackLight(light))));
            var normal = Vector3.Normalize(new(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f, random.NextSingle() - 0.5f));
            var offset = 1.7f * (random.NextSingle() - 0.5f);
            var plane = BouncedLightSurface.UnpackPlane(BouncedLightSurface.PackPlane(normal, offset));
            Assert.IsLessThan(0.005f, Vector3.Distance(normal, new(plane.X, plane.Y, plane.Z)));
            Assert.AreEqual(offset, plane.W, 0.0005f);
        }
        Assert.AreEqual(Vector3.Zero, BouncedLightProbes.UnpackLight(BouncedLightProbes.PackLight(Vector3.Zero)));
        Assert.AreEqual(0, BouncedLightProbes.UnpackLight(0).X);
    }

    [TestMethod]
    public void OptionNeedsAShare()
    {
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 1, 0.1f, 100);
        Assert.IsTrue(scene.IsValid);
        foreach (var strength in new[] { 0, 0.5f, 1 })
            Assert.IsTrue((scene with { BouncedLight = new(strength) }).IsValid);
        foreach (var strength in new[] { -0.1f, 1.1f, float.NaN, float.PositiveInfinity })
            Assert.IsFalse((scene with { BouncedLight = new(strength) }).IsValid);
    }

    private static IEnumerable<(Vector3 Middle, Vector3 Normal)> RoomFaces(BouncedLightScene scene) => scene.Faces()
        .Where(face => Vector3.Clamp(face.Middle, new(28, 28, 20), new(36, 36, 25)) == face.Middle &&
            Vector3.Dot(new Vector3(32, 32, 22.5f) - face.Middle, face.Normal) > 0)
        .Select(face => (face.Middle, face.Normal));

    private static BouncedLightConstants Draw(BouncedLightScene scene, BouncedLightSurface surface, BouncedLightSchedule schedule,
        BouncedLightProbes probes, RenderSunlight sun, Vector3 eye)
    {
        var constants = scene.Constants(surface, sun, eye);
        probes.Update(surface, constants, schedule.Next(surface, constants, GridPoint.Floor(scene.Origin.X, scene.Origin.Y, scene.Origin.Z)));
        schedule.Confirm();
        return constants;
    }

    private static (BouncedLightProbes Probes, BouncedLightConstants Constants) Settle(BouncedLightScene scene, RenderSunlight sun, Vector3 eye, int rounds)
    {
        var surface = scene.Surface();
        var constants = scene.Constants(surface, sun, eye);
        var probes = new BouncedLightProbes();
        var entries = BouncedLightScene.Entries(surface, constants, scene.Origin);
        for (var round = 0; round < rounds; round++)
            probes.Update(surface, constants, entries);
        return (probes, constants);
    }
}
