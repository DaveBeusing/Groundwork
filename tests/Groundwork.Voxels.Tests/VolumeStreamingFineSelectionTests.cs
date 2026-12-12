namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class VolumeStreamingFineSelectionTests
{
    private static readonly PlanetDescriptor Descriptor = new(
        new Guid("00112233-4455-6677-8899-aabbccddeeff"), new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"),
        42, 1, 1, 1, new string('a', 64), 128);

    [TestMethod]
    [DataRow(4)]
    [DataRow(6)]
    [DataRow(8)]
    public void FineOptInPreservesCompleteWindowAndDoesNotMutateDefaultSelection(int width)
    {
        var selection = VolumeStreamingSelection.Select(Descriptor, new(-1, -1, -1), new(1, 0, 0), width);
        var before = selection.Requests.ToArray();
        Assert.IsTrue(before.Any(request => request.Stride == 2));

        var fine = selection.WithFineMeshes();

        Assert.AreNotSame(selection, fine);
        Assert.AreEqual(selection.Descriptor, fine.Descriptor);
        Assert.AreEqual(selection.Minimum, fine.Minimum);
        Assert.AreEqual(selection.Width, fine.Width);
        Assert.AreEqual(selection.Camera, fine.Camera);
        Assert.AreEqual(selection.SupportCells, fine.SupportCells);
        Assert.AreEqual(selection.RequiresFineCoverage, fine.RequiresFineCoverage);
        Assert.IsFalse(fine.RequiresFineCoverage, "Fine mesh requests must not invent protected movement/edit interest.");
        Assert.AreEqual(width * width * width, fine.Requests.Length);
        Assert.AreEqual(selection.MeshCount, fine.MeshCount);
        CollectionAssert.AreEqual(before, selection.Requests.ToArray());
        CollectionAssert.AreEqual(before.Select(request => request.Brick).ToArray(),
            fine.Requests.ToArray().Select(request => request.Brick).ToArray());
        Assert.IsTrue(fine.Requests.ToArray().All(request => request.Stride == 1));
        CollectionAssert.AreEqual(before, VolumeStreamingSelection.Select(Descriptor,
            new(-1, -1, -1), new(1, 0, 0), width).Requests.ToArray());
    }

    [TestMethod]
    public void FineOptInPreservesExistingCaveInterestAndRetainedWindow()
    {
        var cave = VolumeStreamingSelection.SelectCave(Descriptor, default, new(1, 0, 0),
            new(default, default, 0.5), default, supportCells: 16);
        Assert.IsTrue(cave.RequiresFineCoverage);
        var fine = cave.WithFineMeshes();
        Assert.IsTrue(fine.RequiresFineCoverage);
        Assert.AreEqual(cave.Minimum, fine.Minimum);
        Assert.AreEqual(16, fine.SupportCells);

        var retained = VolumeStreamingSelection.Select(Descriptor, new(1, 0, 0), new(-1, 0, 0),
            supportCells: 16, previous: fine);
        var retainedFine = retained.WithFineMeshes();
        Assert.AreEqual(fine.Minimum, retainedFine.Minimum);
        Assert.AreEqual(retained.Camera, retainedFine.Camera);
        Assert.IsFalse(retainedFine.RequiresFineCoverage);
        Assert.IsTrue(retainedFine.Requests.ToArray().All(request => request.Stride == 1));
    }

    [TestMethod]
    public void FineSelectionRetainsFullWindowPrechargeAndCallerMeshBudget()
    {
        const long meshBudget = 2_000_000;
        long previous = 0;
        foreach (var width in new[] { 4, 6, 8 })
        {
            var selection = VolumeStreamingSelection.Select(Descriptor, default, new(1, 0, 0), width);
            var fine = selection.WithFineMeshes();
            var bytes = VolumeStreamingCoordinator.RequiredCpuBytes(fine, meshBudget);
            Assert.AreEqual(VolumeStreamingCoordinator.RequiredCpuBytes(selection, meshBudget), bytes,
                "Fine selection must retain all brick and metadata precharge; mesh bytes remain the caller's explicit reservation.");
            // Fixed per-window storage cancels; added mesh capacity also reserves blocks and two ranges per block.
            long addedBlocks = meshBudget * 2 / PlanetVolumeMesher.TrianglePayloadBytes / VolumeCollisionBlock.Length -
                meshBudget / PlanetVolumeMesher.TrianglePayloadBytes / VolumeCollisionBlock.Length;
            long addedMetadata = addedBlocks * (System.Runtime.CompilerServices.Unsafe.SizeOf<VolumeCollisionBlock>() +
                2L * System.Runtime.CompilerServices.Unsafe.SizeOf<VolumeCollisionRange>());
            Assert.IsGreaterThan(0L, addedMetadata);
            Assert.AreEqual(meshBudget + addedMetadata,
                VolumeStreamingCoordinator.RequiredCpuBytes(fine, meshBudget * 2) - bytes);
            Assert.IsGreaterThan(previous, bytes);
            Assert.IsGreaterThanOrEqualTo((long)fine.Requests.Length * PlanetBrickStore.BrickPayloadBytes + meshBudget, bytes);
            previous = bytes;
        }
        var widest = VolumeStreamingSelection.Select(Descriptor, default, new(1, 0, 0), 8).WithFineMeshes();
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => VolumeStreamingCoordinator.RequiredCpuBytes(widest, -1));
        Assert.ThrowsExactly<OverflowException>(() => VolumeStreamingCoordinator.RequiredCpuBytes(widest, long.MaxValue));
    }
}
