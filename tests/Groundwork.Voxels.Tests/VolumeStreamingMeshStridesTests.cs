namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class VolumeStreamingMeshStridesTests
{
    [TestMethod]
    public void ReferenceMeshArgumentsCannotConsumeTheRequiredModeAsAnOutputValue()
    {
        string[][] invalid = [
            ["--reference-mesh", "--output", "--verify-only"],
            ["--verify-only", "--output", "--reference-mesh"],
            ["--reference-mesh", "--profile"],
            ["--reference-mesh", "--verify-only", "--memory-overlap"],
            ["--reference-mesh", "--verify-only", "--output"],
            ["--reference-mesh", "--verify-only", "--output", " "],
            ["--reference-mesh", "--verify-only", "--verify-only"],
            ["--reference-mesh", "--reference-mesh", "--verify-only"]
        ];
        foreach (var arguments in invalid)
            Assert.ThrowsExactly<ArgumentException>(() => Groundwork.LooseBodyPrototype.FleetReferenceMeshArguments.Validate(arguments));
        Groundwork.LooseBodyPrototype.FleetReferenceMeshArguments.Validate(["--reference-mesh", "--verify-only"]);
        Groundwork.LooseBodyPrototype.FleetReferenceMeshArguments.Validate(["--output", "fresh.json", "--verify-only", "--reference-mesh"]);
        Groundwork.LooseBodyPrototype.FleetReferenceMeshArguments.Validate(["--profile"]);
    }

    private static readonly PlanetDescriptor Descriptor = new(
        new Guid("00112233-4455-6677-8899-aabbccddeeff"), new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"),
        42, 1, 1, 1, new string('a', 64), 128);

    [TestMethod]
    public void MixedMapCopiesExact64BrickWindowWithoutGrantingAuthorityOrAliasingCaller()
    {
        var selection = VolumeStreamingSelection.Select(Descriptor, default, new(1, 0, 0));
        var original = selection.Requests.ToArray();
        Assert.HasCount(64, original);
        var strides = Enumerable.Range(0, 64).Select(index => index % 2 + 1).ToArray();
        var expected = (int[])strides.Clone();
        var mixed = selection.WithMeshStrides(strides);
        CollectionAssert.AreEqual(expected, strides);
        Array.Fill(strides, 2);

        Assert.AreNotSame(selection, mixed);
        Assert.AreSame(selection.Descriptor, mixed.Descriptor);
        Assert.AreEqual(selection.Minimum, mixed.Minimum);
        Assert.AreEqual(selection.Width, mixed.Width);
        Assert.AreEqual(selection.Camera, mixed.Camera);
        Assert.AreEqual(selection.SupportCells, mixed.SupportCells);
        Assert.AreEqual(selection.MeshCount, mixed.MeshCount);
        Assert.IsFalse(mixed.RequiresFineCoverage);
        CollectionAssert.AreEqual(original, selection.Requests.ToArray());
        CollectionAssert.AreEqual(original.Select(request => request.Brick).ToArray(),
            mixed.Requests.ToArray().Select(request => request.Brick).ToArray());
        CollectionAssert.AreEqual(expected, mixed.Requests.ToArray().Select(request => request.Stride).ToArray());
        Assert.AreEqual(32, mixed.Requests.ToArray().Count(request => request.Stride == 1));
        Assert.AreEqual(32, mixed.Requests.ToArray().Count(request => request.Stride == 2));
        const long meshBudget = 2_000_000;
        Assert.AreEqual(VolumeStreamingCoordinator.RequiredCpuBytes(selection, meshBudget),
            VolumeStreamingCoordinator.RequiredCpuBytes(mixed, meshBudget));
    }

    [TestMethod]
    public void InvalidLengthOrStrideLeavesSelectionAndCallerUnchanged()
    {
        var selection = VolumeStreamingSelection.Select(Descriptor, default, new(1, 0, 0));
        var original = selection.Requests.ToArray();
        Assert.ThrowsExactly<ArgumentException>(() => selection.WithMeshStrides(new int[63]));
        Assert.ThrowsExactly<ArgumentException>(() => selection.WithMeshStrides(new int[65]));
        foreach (var invalid in new[] { int.MinValue, 0, 3, int.MaxValue })
        {
            var strides = Enumerable.Repeat(1, 64).ToArray();
            strides[^1] = invalid;
            var before = (int[])strides.Clone();
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => selection.WithMeshStrides(strides));
            CollectionAssert.AreEqual(before, strides);
        }
        CollectionAssert.AreEqual(original, selection.Requests.ToArray());
    }

    [TestMethod]
    public void ProtectedWindowRejectsEveryExistingFineCoarseningButAllowsRefinement()
    {
        var selection = VolumeStreamingSelection.SelectCave(Descriptor, default, new(1, 0, 0),
            new(default, default, .5), default, supportCells: 16);
        Assert.IsTrue(selection.RequiresFineCoverage);
        var original = selection.Requests.ToArray();
        Assert.IsTrue(original.Any(request => request.Stride == 1));
        var identical = selection.WithMeshStrides(original.Select(request => request.Stride).ToArray());
        CollectionAssert.AreEqual(original, identical.Requests.ToArray());
        var fine = selection.WithMeshStrides(Enumerable.Repeat(1, original.Length).ToArray());
        Assert.IsTrue(fine.RequiresFineCoverage);
        Assert.IsTrue(fine.Requests.ToArray().All(request => request.Stride == 1));
        Assert.AreEqual(selection.Minimum, fine.Minimum);
        for (var index = 0; index < original.Length; index++)
        {
            if (original[index].Stride != 1) continue;
            var coarsened = original.Select(request => request.Stride).ToArray();
            coarsened[index] = 2;
            Assert.ThrowsExactly<ArgumentException>(() => selection.WithMeshStrides(coarsened));
        }
        CollectionAssert.AreEqual(original, selection.Requests.ToArray());
    }
}
