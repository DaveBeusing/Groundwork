using System.Numerics;
using System.Runtime.CompilerServices;
using Groundwork.Rendering;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropOpticalModelBoundsTests
{
    private static readonly PropPublication Publication = new(new Guid("3e382e77-3b38-429a-8bbf-48886536ac1c"), 1, 1, 1);

    [TestMethod]
    public void UnionIncludesBothImmutableLods()
    {
        Vector3[] source = [new(-.1f), new(.1f), new(0, .1f, 0)];
        var near = RenderMesh.Create(source, [0u, 1u, 2u]);
        var far = RenderMesh.Create([new Vector3(-1, -2, -3), new(2, 1, 1), Vector3.Zero], [0u, 1u, 2u]);
        Assert.IsTrue(PropOpticalModelBounds.TryCreate(near, far, out var bounds));
        source[0] = new(100);
        Assert.IsTrue(bounds.Available);
        Assert.AreEqual(new Vector3(-1, -2, -3), bounds.Minimum);
        Assert.AreEqual(new Vector3(2, 1, 1), bounds.Maximum);
        foreach (var mesh in new[] { near, far }) foreach (var vertex in mesh.Positions)
            Assert.IsTrue(vertex.X >= bounds.Minimum.X && vertex.X <= bounds.Maximum.X &&
                vertex.Y >= bounds.Minimum.Y && vertex.Y <= bounds.Maximum.Y &&
                vertex.Z >= bounds.Minimum.Z && vertex.Z <= bounds.Maximum.Z);
        Assert.IsFalse(default(PropOpticalModelBounds).Available);
        Assert.IsFalse(PropOpticalModelBounds.TryCreate(RenderMesh.Create([], []), far, out var unavailable));
        Assert.IsFalse(unavailable.Available);
    }

    [TestMethod]
    public void AuthenticatedSeparationRetainsWideEnvelopesAndGenericPathRefuses()
    {
        var mesh = SmallMesh();
        D3D12PropAsset[] assets = [new(new(1, 1, 2, 40, 10, 15), mesh, mesh)];
        var stream = Create(assets);
        assets[0] = default;
        Install(stream, [Placement(1)]);
        var camera = new PropPoint(1, 0, 0);
        Assert.IsFalse(stream.Admission.TryGetOpticalOpaqueBoundsDiagnostic(camera, 0, out _, out _, out var generic));
        Assert.AreEqual(PropOpticalRefusalReason.CameraBoundsOverlap, generic);
        var version = stream.Admission.OpticalVersion;
        Assert.IsTrue(Precise(stream.Admission, camera, 0, out var outer, out var extent, out var reason));
        Assert.AreEqual(PropOpticalRefusalReason.None, reason);
        Assert.IsGreaterThan(2d, outer, "Keep the descriptor-based wide outer envelope.");
        Assert.IsGreaterThan(3d, extent, "Keep the wide camera-relative vertex envelope.");
        Assert.IsTrue(Precise(stream.Admission, camera, .5, out _, out _, out _));
        Assert.IsFalse(Precise(stream.Admission, camera, 1, out _, out _, out var touching));
        Assert.AreEqual(PropOpticalRefusalReason.CameraBoundsOverlap, touching);
        Assert.AreEqual(version, stream.Admission.OpticalVersion);
    }

    [TestMethod]
    public void FarLodAndSubsequentActorCannotBeSkippedAfterFirstSeparation()
    {
        var small = SmallMesh();
        var far = RenderMesh.Create([new Vector3(-1.5f, -.1f, -.1f), new(1.5f, .1f, .1f), Vector3.Zero], [0u, 1u, 2u]);
        var union = Create([new(new(1, 1, 2, 40, 10, 15), small, far)]);
        Install(union, [Placement(1)]);
        Assert.IsFalse(Precise(union.Admission, new(1, 0, 0), 0, out _, out _, out var farReason));
        Assert.AreEqual(PropOpticalRefusalReason.CameraBoundsOverlap, farReason);
        var multiple = Create([new(new(1, 1, 2, 40, 10, 15), small, small)]);
        Install(multiple, [Placement(1), Placement(2) with { Translation = new(1, 0, 0) }]);
        Assert.IsFalse(multiple.Admission.TryGetPreciseOpticalOpaqueBoundsDiagnostic(new(1, 0, 0), 0,
            new PropPrecisePositionContext(default), out _, out _, out var reason, out var model, out var observation));
        Assert.AreEqual(PropOpticalRefusalReason.CameraBoundsOverlap, reason);
        Assert.AreEqual(1u, model);
        Assert.AreEqual(2u, observation.InstanceId.Ordinal);
    }

    [TestMethod]
    public void MissingBoundsAndInvalidContextRetainOriginalRefusal()
    {
        PropModel[] models = [new(1, 1, 2, 40, 10, 15)];
        var classified = new PropCellAdmission(new(1, 1, 2, 2, 2), 42, 1, models, new(1, 0));
        classified.Publish(Publication, [default(PropCellKey)]);
        Assert.AreEqual(PropCellResult.Accepted, classified.TryRequest(default, 1, out var request));
        Assert.AreEqual(PropCellResult.Accepted, classified.TryStage(request, default, [Placement(1)]));
        Assert.AreEqual(PropCellResult.Accepted, classified.TryInstall(request));
        Assert.IsFalse(Precise(classified, new(1, 0, 0), 0, out _, out _, out var missing));
        Assert.AreEqual(PropOpticalRefusalReason.CameraBoundsOverlap, missing);
        var stream = Create([new(models[0], SmallMesh(), SmallMesh())]);
        Install(stream, [Placement(1)]);
        Assert.IsFalse(stream.Admission.TryGetPreciseOpticalOpaqueBoundsDiagnostic(new(1, 0, 0), 0,
            new PropPrecisePositionContext(new(32769, 0, 0)), out _, out _, out var invalid));
        Assert.AreEqual(PropOpticalRefusalReason.InvalidGeometry, invalid);
    }

    [TestMethod]
    public void RetainedGeometryMetadataIsChargedOnceIncludingItsArrayHeader()
    {
        // Without the packed selection columns, which the plain admission does not have either.
        var stream = Create([new(new(1, 1, 2, 40, 10, 15), SmallMesh(), SmallMesh())], packedSelection: false);
        var legacy = new PropCellAdmission(new(1, 1, 2, 2, 2), 42, 1, [new(1, 1, 2, 40, 10, 15)], new(1, 0));
        var payload = Unsafe.SizeOf<PropOpticalModelBounds>();
        Assert.AreEqual(28, payload, "Retained value layout change requires an explicit accounting review.");
        Assert.IsFalse(RuntimeHelpers.IsReferenceOrContainsReferences<PropOpticalModelBounds>());
        Assert.AreEqual((long)payload, stream.Admission.MeasureOwnedArrayBytes().Scratch - legacy.MeasureOwnedArrayBytes().Scratch);
        Assert.AreEqual(32L + payload, stream.Admission.MeasureRetainedCpuUpperBoundBytes() - legacy.MeasureRetainedCpuUpperBoundBytes());
        Assert.AreEqual(32L + payload, PropOpticalModelBounds.RetainedUpperBoundBytes(1));
    }

    [TestMethod]
    public void WarmedActualSeparationAdmissionAllocatesNoManagedBytes()
    {
        var stream = Create([new(new(1, 1, 2, 40, 10, 15), SmallMesh(), SmallMesh())]);
        Install(stream, [Placement(1)]);
        var camera = new PropPoint(1, 0, 0);
        var succeeded = true;
        for (var index = 0; index < 256; index++)
            succeeded &= Precise(stream.Admission, camera, .5, out _, out _, out _);
        var before = GC.GetAllocatedBytesForCurrentThread();
        for (var index = 0; index < 256; index++)
            succeeded &= Precise(stream.Admission, camera, .5, out _, out _, out _);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.IsTrue(succeeded);
        Assert.AreEqual(0L, allocated);
    }

    [TestMethod]
    public void CertificateBudgetAcceptsExactly64AndResetsForEachQuery()
    {
        var placements = Enumerable.Range(1, 64).Select(index => Placement((uint)index)).ToArray();
        var stream = CreateMany(placements.Length);
        Install(stream, placements);
        var version = stream.Admission.OpticalVersion;
        Assert.IsTrue(Precise(stream.Admission, new(1, 0, 0), 0, out var firstOuter, out var firstExtent, out _));
        Assert.IsGreaterThan(2d, firstOuter);
        Assert.IsGreaterThan(3d, firstExtent);
        Assert.IsTrue(Precise(stream.Admission, new(1, 0, 0), 0, out var repeatedOuter, out var repeatedExtent, out _));
        Assert.AreEqual(firstOuter, repeatedOuter);
        Assert.AreEqual(firstExtent, repeatedExtent);
        Assert.AreEqual(version, stream.Admission.OpticalVersion);
    }

    [TestMethod]
    public void CertificateBudgetExhaustionRetains65thActualOverlapObservation()
    {
        var placements = Enumerable.Range(1, 65).Select(index => Placement((uint)index)).ToArray();
        var stream = CreateMany(placements.Length);
        Install(stream, placements);
        Assert.IsFalse(stream.Admission.TryGetPreciseOpticalOpaqueBoundsDiagnostic(new(1, 0, 0), 0,
            new PropPrecisePositionContext(default), out _, out _, out var reason, out var model, out var observation));
        Assert.AreEqual(PropOpticalRefusalReason.CameraBoundsOverlap, reason);
        Assert.AreEqual(1u, model);
        Assert.IsTrue(observation.Available);
        Assert.AreEqual(new PropInstanceId(42, 1, default, 65), observation.InstanceId);
        Assert.AreEqual(new PropPoint(1, 0, 0), observation.Camera);
        Assert.AreEqual(0d, observation.ClearanceRadius);
        Assert.AreEqual(1d, observation.Distance);
    }

    [TestMethod]
    public void OldSphereSeparatedActorsDoNotConsumeCertificateBudget()
    {
        // More than the certificate limit precede the 64 actual sphere overlaps.
        var placements = Enumerable.Range(1, 134).Select(index => Placement((uint)index) with
        {
            Translation = index <= 70 ? new Vector3(20, 0, 0) : Vector3.Zero
        }).ToArray();
        var stream = CreateMany(placements.Length);
        Install(stream, placements);
        Assert.IsTrue(Precise(stream.Admission, new(1, 0, 0), 0, out var outer, out var extent, out var reason));
        Assert.AreEqual(PropOpticalRefusalReason.None, reason);
        Assert.IsGreaterThan(22d, outer);
        Assert.IsGreaterThan(21d, extent);
    }

    private static D3D12PropCells CreateMany(int count)
    {
        var mesh = SmallMesh();
        var stream = new D3D12PropCells(new(1, 1, count, count, 2), count, 42, 1,
            [new(new(1, 1, 2, 40, 10, 15), mesh, mesh)]);
        stream.Publish(Publication, [default(PropCellKey)]);
        return stream;
    }

    private static RenderMesh SmallMesh() => RenderMesh.Create(
        [new Vector3(-.1f), new(.1f), new(0, .1f, 0)], [0u, 1u, 2u]);
    private static PropPlacement Placement(uint ordinal) => new(ordinal, 0, Vector3.Zero, Quaternion.Identity, 1, uint.MaxValue);
    private static D3D12PropCells Create(D3D12PropAsset[] assets, bool packedSelection = true)
    {
        var stream = new D3D12PropCells(new(1, 1, 2, 2, 2), 2, 42, 1, assets, packedSelection);
        stream.Publish(Publication, [default(PropCellKey)]);
        return stream;
    }
    private static void Install(D3D12PropCells stream, PropPlacement[] placements)
    {
        Assert.AreEqual(PropCellResult.Accepted, stream.TryRequest(default, placements.Length, out var request));
        Assert.AreEqual(PropCellResult.Accepted, stream.TryStage(request, default, placements));
        Assert.AreEqual(PropCellResult.Accepted, stream.Admission.TryInstall(request));
        var slot = Array.FindIndex(stream.Ready, item => item.Request == request);
        Assert.AreNotEqual(-1, slot);
        stream.Ready[slot] = default;
    }
    private static bool Precise(PropCellAdmission owner, PropPoint camera, double clearance,
        out double outer, out double extent, out PropOpticalRefusalReason reason) =>
        owner.TryGetPreciseOpticalOpaqueBoundsDiagnostic(camera, clearance, new PropPrecisePositionContext(default),
            out outer, out extent, out reason);
}
