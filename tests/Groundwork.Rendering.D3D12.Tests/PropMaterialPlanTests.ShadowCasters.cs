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
    [DataRow(false)]
    [DataRow(true)]
    public void BlendedCastersShareTheMapInTheProportionOfThePicture(bool table)
    {
        var model = new PropModel(1, 1, .5f, 40, 10, 20);
        var owner = new PropCellAdmission(new(1, 1, 1, 1, 2), 1, 1, [model]);
        owner.EnableFade();
        if (table) owner.EnableShadowTable(new(1, 0));
        owner.Publish(new(Guid.NewGuid(), 1, 1, 1), [default]);
        Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(default, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, default, [new(0, 0, default, Quaternion.Identity, 1, 0)]));
        Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(request));
        var selection = new PropShadowSelection(1);
        var written = new PropFrameReference[2];
        foreach (var (distance, progress, near, far) in new (double, float, uint, uint)[] { (9.99, 1, 255, 0), (10, 1, 255, 0), (12, 1, 204, 51), (17.5, 1, 64, 191),
            (20, 1, 0, 255), (30, 1, 0, 255), (12, .5f, 102, 25), (15, 0, 0, 0) })
        {
            owner.SelectShadowCasters(new(0, distance, 0), default, Column, new(1, 0), new(1, 0), [[7]], [progress], 0, selection, blended: new(1, 0));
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
            owner.SelectShadowCasters(eye, new(5, 0, 0), Column with { CenterX = -5 }, new(3, 0), default, [[100]], [], 0, selection);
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
        Assert.IsTrue(owner.HasFadingShadowCaster(default, default, Column, new(1, 0), [.5f]));
        Assert.IsFalse(owner.HasFadingShadowCaster(default, default, Column, new(1, 0), [1]));
        Assert.IsFalse(owner.HasFadingShadowCaster(default, default, Column, new(2, 0), [.5f]));
        Assert.IsFalse(owner.HasFadingShadowCaster(default, default, Column with { CenterX = 40 }, new(1, 0), [.5f]));
        // A model that is drawn without its fade casts its whole shadow.
        owner.SelectShadowCasters(default, default, Column, new(1, 0), default, [[7]], [.5f], .5, selection);
        Assert.AreEqual(1, selection.Count);
        Assert.IsFalse(selection.Fading[0] || selection.Fading[1]);

        (uint Hidden, bool Fading)? Hidden(float progress, double eyeY)
        {
            owner.SelectShadowCasters(new(0, eyeY, 0), default, Column, new(1, 0), new(1, 0), [[7]], [progress], .5, selection);
            if (selection.Count == 0) return null;
            var output = new PropFrameReference[1];
            selection.Write(output);
            Assert.AreEqual(7u, output[0].Payload & PropShadowSelection.MaximumPayload);
            var group = selection.Counts[0] == 1 ? 0 : 1;
            return (output[0].Payload >> PropShadowSelection.HiddenShift, selection.Fading[group]);
        }
    }

    /// <summary>A map that no eye column follows, as that of a lamp, stays right while the eye moves less than the slack.</summary>
    [TestMethod]
    [DataRow(0.0)]
    [DataRow(.3)]
    public void ShadowCastersStayWhileTheEyeKeepsItsSlack(double fraction)
    {
        var random = new Random(670);
        var owner = Owner([new(0, 0, 0)], [.. Enumerable.Range(0, 12).Select(index =>
            Place((uint)index, index % 2, 9 * random.NextSingle(), 9 * random.NextSingle()))], fade: true);
        var selection = new PropShadowSelection(2);
        int kept = 0, changed = 0;
        for (var round = 0; round < 3000; round++)
        {
            var eye = new PropPoint(0, 45 * random.NextDouble(), 0);
            var slack = owner.ShadowEyeSlack(eye, default, Column, new(3, 0), new(3, 0), fraction, 0);
            var before = Select(eye);
            var move = (random.NextDouble() - .5) * 2;
            CollectionAssert.AreEqual(before, Select(eye with { Y = eye.Y + move * slack * .999 }), $"{eye} {slack} {move}");
            kept += slack > 0 ? 1 : 0;
            // Just beyond it something changes in one of both directions.
            changed += before.SequenceEqual(Select(eye with { Y = eye.Y + slack + .3 })) && before.SequenceEqual(Select(eye with { Y = eye.Y - slack - .3 })) ? 0 : 1;
        }
        Assert.IsGreaterThan(1000, kept);
        Assert.IsGreaterThan(1000, changed);
        Assert.AreEqual(double.MaxValue, owner.ShadowEyeSlack(default, default, Column with { CenterX = 60 }, new(3, 0), new(3, 0), fraction, 0));
        Assert.AreEqual(double.MaxValue, owner.ShadowEyeSlack(default, default, Column, default, new(3, 0), fraction, 0));

        uint[] Select(PropPoint eye)
        {
            owner.SelectShadowCasters(eye, default, Column, new(3, 0), new(3, 0), [[.. Enumerable.Range(0, 12)]], [1], fraction, selection);
            var output = new PropFrameReference[selection.Count];
            selection.Write(output);
            return [.. output.Select(caster => caster.Payload).Order()];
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
    public void ShadowDroppedRingsStayDroppedWhenMoreCastersFollow()
    {
        var selection = new PropShadowSelection(1);
        // The storage fills up with one ring, which cannot fit. More casters of it follow a nearer ring.
        Add(8192, 50.5f);
        Add(100, 10.5f);
        Add(50, 50.5f);
        Assert.AreEqual(100, selection.Count);
        Add(20, 50.5f);
        Assert.AreEqual(100, selection.Count);
        selection.Reset();
        Add(20, 50.5f);
        Assert.AreEqual(20, selection.Count);

        void Add(int count, float distance)
        {
            for (var i = 0; i < count; i++) selection.Add(distance, 0, default);
        }
    }

    [TestMethod]
    public void ShadowTableKeepsTheNearestRingsInAnyOrderOfManyCells()
    {
        // 12,800 casters in 256 cells: the storage overflows more than once while the cells are added.
        const int Side = 16, PerCell = 50;
        var random = new Random(600);
        var places = Enumerable.Range(0, Side * Side).Select(cell => (Origin: new PropPoint(cell % Side * 8 - 60, 0, cell / Side * 8 - 60),
            Placements: Enumerable.Range(0, PerCell).Select(i => Place((uint)i, 0, random.NextSingle() * 8 - 4, random.NextSingle() * 8 - 4)).ToArray())).ToArray();
        var distances = places.SelectMany(place => place.Placements.Select(prop =>
            MathF.Sqrt(MathF.Pow((float)place.Origin.X + prop.Translation.X, 2) + MathF.Pow((float)place.Origin.Z + prop.Translation.Z, 2)))).ToArray();
        int limit = 0, expected = 0;
        for (int next; expected + (next = distances.Count(distance => (int)distance == limit)) <= PropShadowSelection.Capacity; limit++)
            expected += next;
        var inside = Enumerable.Range(0, distances.Length).Where(index => distances[index] < limit).Select(index => (uint)index).ToArray();
        foreach (var table in new[] { false, true })
            for (var order = 0; order < 4; order++)
            {
                var cells = Enumerable.Range(0, places.Length).ToArray();
                if (order == 1) Array.Reverse(cells);
                if (order == 2) random.Shuffle(cells);
                if (order == 3) cells = [.. cells.OrderByDescending(cell => places[cell].Origin.LengthSquared)];
                var owner = new PropCellAdmission(new(256, 256, 12800, 12800, 2), 42, 1, [Tree with { Range = 200 }]);
                if (table) owner.EnableShadowTable(new(1, 0));
                var keys = Enumerable.Range(0, 256).Select(i => new PropCellKey(i, 0, 0)).ToArray();
                owner.Publish(new(Guid.Parse("22222222-3333-5555-7777-999999999999"), 1, 1, 1), keys);
                for (var slot = 0; slot < cells.Length; slot++)
                {
                    Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(keys[slot], PerCell, out var request));
                    Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, places[cells[slot]].Origin, places[cells[slot]].Placements));
                    Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(request));
                }
                int[][] payloads = [.. cells.Select(cell => Enumerable.Range(cell * PerCell, PerCell).ToArray())];
                var selection = new PropShadowSelection(1);
                owner.SelectShadowCasters(default, default, Column with { Radius = 100 }, new(1, 0), default, payloads, [], 0, selection);
                var output = new PropFrameReference[selection.Count];
                selection.Write(output);
                CollectionAssert.AreEqual(inside, output.Select(reference => reference.Payload).Order().ToArray(), $"Table {table}, order {order}.");
                foreach (var reference in output)
                {
                    var origin = places[reference.Payload / PerCell].Origin;
                    Assert.AreEqual(new Vector3((float)origin.X, 0, (float)origin.Z), reference.Offset);
                }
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
            owner.SelectShadowCasters(default, default, Column, new(3, 0), default, payload, [], 0, selection);
            selection.Write(output);
        }
    }

    /// <summary>The table selects what the loop over the instances selects, in every state that a frame can leave behind.</summary>
    [TestMethod]
    public void ShadowTableSelectsTheSameCastersAsTheInstances()
    {
        PropModel[] models = [new(1, 1, 2, 300, 22, 28), new(2, 1, .5f, 60, 8, 9), new(3, 1, 5, 300, 22, 28), new(4, 1, 1, 40, 4, 6)];
        PropFrustumPlane[] all = [new(Vector3.UnitX, 1e6), new(-Vector3.UnitX, 1e6), new(Vector3.UnitY, 1e6),
            new(-Vector3.UnitY, 1e6), new(Vector3.UnitZ, 1e6), new(-Vector3.UnitZ, 1e6)];
        var random = new Random(113);
        bool dropped = false, near = false, hidden = false;
        for (var world = 0; world < 6; world++)
        {
            const int Side = 7;
            var perCell = world == 5 ? 300 : 70;
            var keys = Enumerable.Range(0, Side * Side).Select(i => new PropCellKey(i, 0, 0)).ToArray();
            var stageMasks = world % 2 == 0 ? 0b1111UL : 0b0111UL; // The last model never casts in every second world.
            PropCellAdmission[] owners = [Create(false), Create(true)];
            foreach (var owner in owners)
                owner.Publish(new(Guid.Parse("22222222-3333-5555-7777-999999999999"), 1, 1, 1), keys);
            var payloads = new int[]?[keys.Length];
            var progress = new float[keys.Length];
            foreach (var key in keys) Stage(key);
            for (var frame = 0; frame < 12; frame++)
            {
                if (frame is 4 or 8)
                {
                    // A replaced cell brings other props and another payload, an evicted one leaves an empty slot.
                    Stage(keys[random.Next(keys.Length)]);
                    var evicted = random.Next(keys.Length);
                    Assert.AreEqual(owners[0].TryEvict(keys[evicted]), owners[1].TryEvict(keys[evicted]));
                }
                for (var slot = 0; slot < progress.Length; slot++)
                    progress[slot] = random.Next(4) == 0 ? random.NextSingle() : 1;
                var eye = new PropPoint(1000 + random.NextDouble() * 60, 3, -500 + random.NextDouble() * 60);
                foreach (var owner in owners)
                {
                    owner.BeginFrame();
                    if (frame % 3 == 2) owner.SelectFrame(eye, all, new VisibleProp[20000]);
                    else owner.SelectFramePacked(eye, all, null, out _);
                    owner.CommitFrame();
                }
                // The meshes are those of the last frame, and the light can already see them from elsewhere.
                if (frame % 2 == 1) eye = eye with { X = eye.X + 45 };
                var x = Vector3.Normalize(new(random.NextSingle() + .1f, random.NextSingle() - .5f, random.NextSingle() - .5f));
                var y = Vector3.Normalize(Vector3.Cross(x, new(.2f, 1, .3f)));
                var origin = new PropPoint(eye.X + random.NextDouble(), 0, eye.Z + random.NextDouble());
                var column = new PropShadowColumn(x, y, random.NextDouble() * 30 - 15, random.NextDouble() * 30 - 15, world == 5 ? 150 : 5 + random.NextDouble() * 50);
                foreach (var (casters, fading, fraction, blended) in new[] { (stageMasks, 0UL, 0d, 0UL), (stageMasks, stageMasks, .25, 0UL),
                    (0b0101UL, 0b0001UL, .5, 0UL), (stageMasks, 0UL, 0d, 0b0101UL), (stageMasks, stageMasks, .25, 0b0111UL) })
                {
                    var (expected, actual) = (Cast(owners[0]), Cast(owners[1]));
                    CollectionAssert.AreEqual(expected, actual, $"World {world}, frame {frame}.");

                    string[] Cast(PropCellAdmission owner)
                    {
                        var selection = new PropShadowSelection(models.Length);
                        owner.SelectShadowCasters(eye, origin, column, new(casters, 0), new(fading, 0), payloads, progress, fraction, selection, new(blended, 0));
                        var output = new PropFrameReference[selection.Count];
                        selection.Write(output);
                        dropped |= world == 5 && selection.Count is > 4000 and < PropShadowSelection.Capacity;
                        var result = new List<string>();
                        for (int group = 0, start = 0; group < selection.Counts.Length; start += selection.Counts[group++])
                        {
                            near |= group % 2 == 0 && selection.Counts[group] != 0;
                            hidden |= selection.Fading[group];
                            result.Add($"{group}: {selection.Fading[group]}");
                            result.AddRange(output.AsSpan(start, selection.Counts[group]).ToArray().Select(reference => $"{group}: {reference}").Order());
                        }
                        return [.. result];
                    }
                }
            }

            PropCellAdmission Create(bool table)
            {
                var owner = new PropCellAdmission(new(keys.Length, keys.Length, 20000, 20000, 8), 42, 1, models);
                owner.EnablePackedSelection();
                owner.EnableFade();
                if (table) owner.EnableShadowTable(new(stageMasks, 0));
                return owner;
            }

            void Stage(PropCellKey key)
            {
                // Some cells hold only the model that casts in every second world.
                var only = random.Next(6) == 0 ? 3 : -1;
                var placements = Enumerable.Range(0, 1 + random.Next(perCell)).Select(i => new PropPlacement((uint)i, only < 0 ? random.Next(4) : only,
                    new(random.NextSingle() * 9 - 4.5f, random.NextSingle() * 4, random.NextSingle() * 9 - 4.5f), Quaternion.Identity,
                    .7f + random.NextSingle(), uint.MaxValue)).ToArray();
                var slot = -1;
                foreach (var owner in owners)
                {
                    Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(key, placements.Length, out var request));
                    Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request,
                        new(1000 + key.X % Side * 9, 0, -500 + key.X / Side * 9), placements));
                    Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(request));
                    slot = (int)key.X; // Slots are given in order, and a replaced cell keeps its slot.
                }
                payloads[slot] = [.. Enumerable.Range(0, placements.Length).Select(_ => random.Next(1 << 24))];
            }
        }
        Assert.IsTrue(dropped && near && hidden);
    }

    [TestMethod]
    public void ShadowTableStaysInsideItsMemoryBoundAndAllocatesNothingPerFrame()
    {
        var limits = new PropCellLimits(40, 40, 400, 400, 4);
        var keys = Enumerable.Range(0, 40).Select(i => new PropCellKey(i, 0, 0)).ToArray();
        var plain = Fill(false);
        var table = Fill(true);
        var added = table.MeasureRetainedCpuUpperBoundBytes() - plain.MeasureRetainedCpuUpperBoundBytes();
        Assert.IsTrue(added > 0 && added <= PropCellAdmission.ShadowTableUpperBoundBytes(limits), $"{added} bytes");
        Assert.ThrowsExactly<InvalidOperationException>(() => plain.EnableShadowTable(new(1, 0)));

        var selection = new PropShadowSelection(2);
        int[][] payloads = [.. keys.Select(_ => Enumerable.Range(0, 10).ToArray())];
        var output = new PropFrameReference[PropShadowSelection.Capacity];
        Run();
        Assert.AreEqual(400, selection.Count);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var i = 0; i < 10; i++) Run();
        Assert.AreEqual(0L, GC.GetAllocatedBytesForCurrentThread() - before);

        void Run()
        {
            table.SelectShadowCasters(default, default, Column, new(3, 0), default, payloads, [], 0, selection);
            selection.Write(output);
        }

        PropCellAdmission Fill(bool enable)
        {
            var owner = new PropCellAdmission(limits, 42, 1, [Tree, Rock]);
            if (enable) owner.EnableShadowTable(new(3, 0));
            owner.Publish(new(Guid.Parse("22222222-3333-5555-7777-999999999999"), 1, 1, 1), keys);
            foreach (var key in keys)
            {
                Assert.AreEqual(PropCellResult.Accepted, owner.TryRequest(key, 10, out var request));
                Assert.AreEqual(PropCellResult.Accepted, owner.TryStage(request, default, [.. Enumerable.Range(0, 10).Select(i => Place((uint)i, i % 2, i % 5, i / 5))]));
                Assert.AreEqual(PropCellResult.Accepted, owner.TryInstall(request));
            }
            return owner;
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
        owner.SelectShadowCasters(eye, default, column ?? Column, new(casters, 0), default, [[100, 101, 102, 103, 104]], [], 0, selection);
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
