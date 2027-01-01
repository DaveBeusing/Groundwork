using System.Numerics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

// Which props a shadow pass draws. No test here needs a device.
public sealed partial class PropMaterialPlanTests
{
    // The light shines straight down. The column covers 10 m to each side of the render origin.
    private static readonly PropShadowColumn Column = new(Vector3.UnitX, Vector3.UnitZ, 0, 0, 10);
    private static readonly PropModel Tree = new(1, 1, 2, 30, 8, 9);
    private static readonly PropModel Rock = new(2, 1, 1, 12, 8, 9);

    [TestMethod]
    public void BlendedCastersShareTheMapInTheProportionOfThePicture()
    {
        var model = new PropModel(1, 1, .5f, 40, 10, 20);
        var owner = new PropCellAdmission(new(1, 1, 1, 1, 2), 1, 1, [model]);
        owner.EnableFade();
        owner.Publish(new(Guid.NewGuid(), 1, 1, 1), [default]);
        Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(default, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, default, [new(0, 0, default, Quaternion.Identity, 1, 0)]));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(request));
        var selection = new PropShadowSelection(1);
        var written = new PropFrameReference[2];
        foreach (var (distance, progress, near, far) in new (double, float, uint, uint)[] { (9.99, 1, 255, 0), (10, 1, 255, 0), (12, 1, 204, 51), (17.5, 1, 64, 191),
            (20, 1, 0, 255), (30, 1, 0, 255), (12, .5f, 102, 25), (15, 0, 0, 0) })
        {
            owner.SelectShadowCasters(new(0, distance, 0), default, Column, 1, 1, [[7]], [progress], 0, selection, blended: 1);
            selection.Write(written);
            Assert.AreEqual((near != 0 ? 1 : 0, far != 0 ? 1 : 0), (selection.Counts[0], selection.Counts[1]), $"{distance} m");
            if (near != 0) Assert.AreEqual(7u | (255 - near) << 24, written[0].Payload);
            if (far != 0) Assert.AreEqual(7u | (255 - far) << 24, written[selection.Counts[0]].Payload);
            Assert.AreEqual(near is not 0 and not 255, selection.Fading[0]);
            Assert.AreEqual(far is not 0 and not 255, selection.Fading[1]);
            // The same share as the drawn prop, up to the 255 steps of a caster.
            if (progress == 1) Assert.AreEqual(PropCellAdmission.NearMeshShare(model, distance), near / 255.0, .5 / 255 + 1e-9);
        }
    }

    [TestMethod]
    public void ShadowCastersAreTheMarkedInstancesInsideTheColumnAndTheirRange()
    {
        var owner = Owner([new(0, 0, 0)], [
            Place(0, 0, 0, 0),    // Far below the eye, outside any view. Still a caster.
            Place(1, 0, 11.9f, 0), // Its radius reaches into the column.
            Place(2, 0, 12.1f, 0),
            Place(3, 0, 0, 13, scale: 2),
            Place(4, 1, 0, 0),
        ]);
        CollectionAssert.AreEqual(new uint[] { 100, 101, 103 }, Payloads(owner, casters: 1));
        CollectionAssert.AreEqual(new uint[] { 104 }, Payloads(owner, casters: 2));
        CollectionAssert.AreEqual(new uint[] { 100, 101, 103, 104 }, Payloads(owner, casters: 3));
        // The rock leaves its range before the tree.
        CollectionAssert.AreEqual(new uint[] { 100, 101, 103 }, Payloads(owner, casters: 3, eye: new(0, 13, 0)));
        Assert.HasCount(0, Payloads(owner, casters: 3, eye: new(0, 40, 0)));
        Assert.HasCount(0, Payloads(owner, casters: 3, column: Column with { CenterX = 40 }));
        Assert.IsTrue(owner.TryEvict(new(0, 0, 0)));
        Assert.HasCount(0, Payloads(owner, casters: 3));
    }

    [TestMethod]
    public void ShadowCastersUseTheInstalledMeshAndTheRenderOrigin()
    {
        var owner = Owner([new(0, 0, 0)], [Place(0, 0, 0, 0)]);
        var selection = new PropShadowSelection(2);
        Select(PropShadowCount.Far, eyeY: 20);
        Select(PropShadowCount.Near, eyeY: 2);

        void Select(PropShadowCount expected, double eyeY)
        {
            PropFrustumPlane[] all = [new(Vector3.UnitX, 1e6), new(-Vector3.UnitX, 1e6), new(Vector3.UnitY, 1e6),
                new(-Vector3.UnitY, 1e6), new(Vector3.UnitZ, 1e6), new(-Vector3.UnitZ, 1e6)];
            var eye = new PropPoint(0, eyeY, 0);
            owner.BeginFrame();
            owner.SelectFrame(eye, all, new VisibleProp[8192]);
            owner.CommitFrame();
            owner.SelectShadowCasters(eye, new(5, 0, 0), Column with { CenterX = -5 }, 3, 0, [[100]], [], 0, selection);
            var output = new PropFrameReference[1];
            selection.Write(output);
            Assert.AreEqual(1, selection.Counts[(int)expected]);
            Assert.AreEqual(new Vector3(-5, 0, 0), output[0].Offset);
        }
    }

    private enum PropShadowCount { Near, Far }

    [TestMethod]
    public void ShadowFadingCastersCarryTheirHiddenPart()
    {
        var owner = Owner([new(0, 0, 0)], [Place(0, 0, 0, 0)], fade: true);
        var selection = new PropShadowSelection(2);
        Assert.AreEqual((0u, false), Hidden(1, 0));
        Assert.AreEqual((128u, true), Hidden(.5f, 0));
        Assert.IsNull(Hidden(0, 0));
        // The range of 30 m ends 2 m earlier for the radius, and the fade covers the last 15 m before that.
        Assert.AreEqual((0u, false), Hidden(1, 13));
        Assert.AreEqual((128u, true), Hidden(1, 20.5));
        Assert.IsNull(Hidden(1, 28));

        // Only a running fade of a marked model inside the column asks for a new map.
        Assert.IsTrue(owner.HasFadingShadowCaster(default, default, Column, 1, [.5f]));
        Assert.IsFalse(owner.HasFadingShadowCaster(default, default, Column, 1, [1]));
        Assert.IsFalse(owner.HasFadingShadowCaster(default, default, Column, 2, [.5f]));
        Assert.IsFalse(owner.HasFadingShadowCaster(default, default, Column with { CenterX = 40 }, 1, [.5f]));
        // A model that is drawn without its fade casts its whole shadow.
        owner.SelectShadowCasters(default, default, Column, 1, 0, [[7]], [.5f], .5, selection);
        Assert.AreEqual(1, selection.Count);
        Assert.IsFalse(selection.Fading[0] || selection.Fading[1]);

        (uint Hidden, bool Fading)? Hidden(float progress, double eyeY)
        {
            owner.SelectShadowCasters(new(0, eyeY, 0), default, Column, 1, 1, [[7]], [progress], .5, selection);
            if (selection.Count == 0) return null;
            var output = new PropFrameReference[1];
            selection.Write(output);
            Assert.AreEqual(7u, output[0].Payload & PropShadowSelection.MaximumPayload);
            var group = selection.Counts[0] == 1 ? 0 : 1;
            return (output[0].Payload >> PropShadowSelection.HiddenShift, selection.Fading[group]);
        }
    }

    [TestMethod]
    public void ShadowTooManyCastersKeepTheNearestRingsInAnyOrder()
    {
        // 6000 props from 0 to 9.9 m. Only complete 1 m rings stay.
        var random = new Random(113);
        var distances = Enumerable.Range(0, 6000).Select(_ => (float)random.NextDouble() * 9.9f).ToArray();
        var rings = distances.GroupBy(distance => (int)distance).OrderBy(ring => ring.Key).Select(ring => ring.Count()).ToArray();
        int expected = 0, limit = 0;
        while (expected + rings[limit] <= PropShadowSelection.Capacity) expected += rings[limit++];
        uint[]? first = null;
        for (var order = 0; order < 3; order++)
        {
            var indices = Enumerable.Range(0, distances.Length).ToArray();
            if (order == 1) Array.Reverse(indices);
            if (order == 2) random.Shuffle(indices);
            var selection = new PropShadowSelection(2);
            foreach (var index in indices)
                selection.Add(distances[index], index % 4, new(default, (uint)index));
            Assert.AreEqual(expected, selection.Count);
            var output = new PropFrameReference[selection.Count];
            selection.Write(output);
            for (int group = 0, start = 0; group < 4; start += selection.Counts[group++])
                foreach (var reference in output.AsSpan(start, selection.Counts[group]))
                    Assert.AreEqual((uint)group, reference.Payload % 4);
            var kept = output.Select(reference => reference.Payload).Order().ToArray();
            Assert.IsTrue(kept.All(index => distances[index] < limit));
            CollectionAssert.AreEqual(first ??= kept, kept);
        }
    }

    [TestMethod]
    public void ShadowReusedSelectionDoesNotAllocate()
    {
        var owner = Owner([new(0, 0, 0)], [.. Enumerable.Range(0, 5000).Select(i => Place((uint)i, i % 2, i % 100 * .1f - 5, i / 100 * .1f))]);
        var selection = new PropShadowSelection(2);
        int[][] payload = [new int[5000]];
        var output = new PropFrameReference[PropShadowSelection.Capacity];
        Run();
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10; i++) Run();
        Assert.AreEqual(0L, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.IsGreaterThan(0, selection.Count);
        Assert.IsLessThanOrEqualTo(PropShadowSelection.Capacity, selection.Count);

        void Run()
        {
            owner.SelectShadowCasters(default, default, Column, 3, 0, payload, [], 0, selection);
            selection.Write(output);
        }
    }

    private static PropPlacement Place(uint ordinal, int model, float x, float z, float scale = 1) =>
        new(ordinal, model, new(x, 0, z), Quaternion.Identity, scale, uint.MaxValue);

    private static PropCellAdmission Owner(PropCellKey[] cells, PropPlacement[] placements, bool fade = false)
    {
        var owner = new PropCellAdmission(new(1, 1, 8192, 8192, 4), 42, 1, [Tree, Rock]);
        if (fade) owner.EnableFade();
        owner.Publish(new(Guid.Parse("22222222-3333-5555-7777-999999999999"), 1, 1, 1), cells);
        Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(cells[0], placements.Length, out var request));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, default, placements));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(request));
        return owner;
    }

    private static uint[] Payloads(PropCellAdmission owner, ulong casters, PropPoint eye = default, PropShadowColumn? column = null)
    {
        var selection = new PropShadowSelection(2);
        owner.SelectShadowCasters(eye, default, column ?? Column, casters, 0, [[100, 101, 102, 103, 104]], [], 0, selection);
        var output = new PropFrameReference[selection.Count];
        selection.Write(output);
        return [.. output.Select(reference => reference.Payload).Order()];
    }

    /// <summary>The GPU comparison of prop shadows needs both maps drawn in each of its frames. This checks its camera without a GPU.</summary>
    [TestMethod]
    public void ShadowScreenCameraMovesBothMapsInEveryFrame()
    {
        foreach (var (frames, aspect) in new[] { (2000, 1920f / 1080), (8, 320f / 180) })
        {
            (ShadowCascade Near, ShadowCascade Far) previous = default;
            for (var i = 0; i < frames + PresentationSmokeTests.PropShadowScreenWarmup; i++)
            {
                var camera = PresentationSmokeTests.PropShadowScreenCamera(new(new(1, (ulong)i + 1, PlanetLocalFrame.Create(default)), default, -Vector3.UnitZ,
                    Vector3.UnitY, .8f, .1f, 100, Vector4.One, Vector4.Zero) { TerrainShadows = true }, i);
                Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, (ulong)i + 1, out var frame));
                var scene = frame.Scene!.Value;
                var (near, far) = ShadowBasis.Create(scene.Sunlight!.Value.Direction).FitCascades(scene, aspect);
                Assert.IsTrue(near.Valid && far.Valid);
                Assert.AreNotEqual(previous.Near, near, $"Frame {i} keeps the near map.");
                Assert.AreNotEqual(previous.Far, far, $"Frame {i} keeps the far map.");
                previous = (near, far);
            }
        }
    }
}
