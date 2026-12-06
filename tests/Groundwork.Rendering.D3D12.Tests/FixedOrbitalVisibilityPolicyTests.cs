using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using TerraFX.Interop.DirectX;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class FixedOrbitalVisibilityPolicyTests
{
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Type PackedMeshType = typeof(GpuDevice).GetNestedType("PackedMesh", BindingFlags.NonPublic)!;
    private static readonly ConstructorInfo PackedMeshConstructor = PackedMeshType
        .GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Single();

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CpuFixedOrbitReferenceKeepsCameraRejectedGroupsOnlyWhenExplicitlyRequested(bool enableFrustumCulling)
    {
        using var geometry = CreateGeometry(new(100, 0, -2), new(100.1f, .1f, -2), enableFrustumCulling);
        var target = Target();
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1, 128f / 96, .1f, 20);
        var scene = Scene();
        Matrix4x4[] matrices =
        [
            projection,
            Matrix4x4.CreateTranslation(-100, 0, 0) * projection,
            Matrix4x4.CreateRotationY(MathF.PI) * projection,
            new Matrix4x4(float.NaN, 0, 0, 0, 0, float.NaN, 0, 0, 0, 0, float.NaN, 0, 0, 0, 0, float.NaN),
        ];
        bool[] outsideCamera = [true, false, true, false];
        Span<GpuDevice.MeshClipPlane> planes = stackalloc GpuDevice.MeshClipPlane[6];
        Span<GpuDevice.MeshClipPlane> damagePlanes = stackalloc GpuDevice.MeshClipPlane[6];
        for (var index = 0; index < matrices.Length; index++)
        {
            var visibility = geometry.PrepareVisibility(matrices[index], scene, target, null, planes, damagePlanes);
            Assert.AreEqual(enableFrustumCulling ? 6 : 0, visibility.Planes.Length);
            Assert.IsFalse(visibility.HasDamage);
            Assert.IsNull(visibility.Horizon);
            var host = geometry.FindFusionBatch(in visibility, out _, out _);
            Assert.AreEqual(enableFrustumCulling && outsideCamera[index] ? -1 : 0, host,
                $"Camera cut/rebase/nonfinite case {index}.");
        }
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CpuFixedOrbitReferencePreservesDamageClipAdmission(bool enableFrustumCulling)
    {
        using var geometry = CreateGeometry(new(1, 0, -2), new(1.05f, .05f, -2), enableFrustumCulling);
        var target = Target();
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(1, 128f / 96, .1f, 20);
        var scene = Scene();
        var leftDamage = new GpuDevice.ScreenDamage(0, 0, 32, 96);
        var fullDamage = new GpuDevice.ScreenDamage(0, 0, 128, 96);
        Assert.IsFalse(geometry.HasTerrainInDamage(projection, scene, target, leftDamage, out var skipped));
        Assert.AreEqual((1UL, 3UL), skipped);
        Assert.IsTrue(geometry.HasTerrainInDamage(projection, scene, target, fullDamage, out skipped));
        Assert.AreEqual((0UL, 0UL), skipped);

        Span<GpuDevice.MeshClipPlane> planes = stackalloc GpuDevice.MeshClipPlane[6];
        Span<GpuDevice.MeshClipPlane> damagePlanes = stackalloc GpuDevice.MeshClipPlane[6];
        var visibility = geometry.PrepareVisibility(projection, scene, target, leftDamage, planes, damagePlanes);
        Assert.AreEqual(enableFrustumCulling ? 6 : 0, visibility.Planes.Length);
        Assert.AreEqual(6, visibility.DamagePlanes.Length);
        Assert.IsTrue(visibility.HasDamage, "The comparison mode does not bypass retained-image damage policy.");
        _ = geometry.FindFusionBatch(in visibility, out _, out skipped);
        Assert.AreEqual((1UL, 3UL), skipped);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void CurrentWorldProofCanDisableHorizonForOneFrameWithoutChangingFrustumOrGeometry(bool suppress)
    {
        using var geometry = CreateGeometry(new(.49f, -.01f, -.91f), new(.51f, .01f, -.89f), true,
            shell: (1, 1.8), includeMarker: true);
        var target = Target();
        var scene = Scene() with
        {
            View = Matrix4x4.CreateLookAt(new(0, 0, 4), Vector3.Zero, Vector3.UnitY),
            SuppressOrbitalHorizon = suppress,
        };
        var matrix = scene.View * Matrix4x4.CreatePerspectiveFieldOfView(1, 128f / 96, .1f, 20);
        Span<GpuDevice.MeshClipPlane> planes = stackalloc GpuDevice.MeshClipPlane[6];
        Span<GpuDevice.MeshClipPlane> damagePlanes = stackalloc GpuDevice.MeshClipPlane[6];
        var visibility = geometry.PrepareVisibility(matrix, scene, target, null, planes, damagePlanes);
        Assert.AreEqual(6, visibility.Planes.Length);
        Assert.AreEqual(!suppress, visibility.Horizon.HasValue);
        Assert.AreEqual(suppress ? 0 : -1, geometry.FindFusionBatch(in visibility, out _, out _));
        Assert.AreEqual(suppress, geometry.HasTerrainInDamage(matrix, scene, target,
            new GpuDevice.ScreenDamage(0, 0, 128, 96), out _));
        Assert.IsTrue(new RenderFrame(1, Vector4.Zero, scene).IsValid);
        Assert.AreNotEqual(scene, scene with { SuppressOrbitalHorizon = !suppress },
            "Retained-color whole-frame keys must distinguish proof suppression.");
    }

    [TestMethod]
    public void SuppressionCannotCreateHorizonAuthorityInAnUncertifiedRegion()
    {
        using var geometry = CreateGeometry(new(-.01f), new(.01f), true);
        var target = Target();
        Span<GpuDevice.MeshClipPlane> planes = stackalloc GpuDevice.MeshClipPlane[6];
        Span<GpuDevice.MeshClipPlane> damagePlanes = stackalloc GpuDevice.MeshClipPlane[6];
        foreach (var suppress in new[] { false, true })
        {
            var scene = Scene() with { SuppressOrbitalHorizon = suppress };
            var visibility = geometry.PrepareVisibility(Matrix4x4.Identity, scene, target, null, planes, damagePlanes);
            Assert.IsNull(visibility.Horizon);
        }
    }

    // Like the scalar frustum probes, these tests run the actual recording-time
    // predicates with private packed data and never create or invoke a device.
    private static unsafe GpuDevice.MeshGeometry CreateGeometry(Vector3 minimum, Vector3 maximum, bool enableFrustumCulling,
        (double Inner, double Outer)? shell = null, bool includeMarker = false)
    {
        var owner = (GpuDevice)RuntimeHelpers.GetUninitializedObject(typeof(GpuDevice));
        var geometry = new GpuDevice.MeshGeometry(owner, null, 0, [], orbitalShell: shell, enableFrustumCulling: enableFrustumCulling);
        Assert.IsTrue(OrbitalMeshBounds.TryCreate([minimum, maximum], Vector3.Zero, out var horizonBounds));
        var values = PackedMeshConstructor.GetParameters().Select(parameter => parameter.Name switch
        {
            "Minimum" => (object)minimum,
            "Maximum" => maximum,
            "Center" => (minimum + maximum) * .5f,
            "Extent" => (maximum - minimum) * .5f,
            "ClipErrorMagnitude" => new Vector4(Vector3.Max(Vector3.Abs(minimum), Vector3.Abs(maximum)), 1),
            "DrawCount" => 3u,
            "HorizonBounds" => horizonBounds,
            "SkyTail" => true,
            "Vertices" => new D3D12_VERTEX_BUFFER_VIEW { StrideInBytes = 20, SizeInBytes = 60 },
            _ => parameter.ParameterType.IsValueType ? Activator.CreateInstance(parameter.ParameterType) : null,
        }).ToArray();
        var packed = Array.CreateInstance(PackedMeshType, includeMarker ? 2 : 1);
        packed.SetValue(PackedMeshConstructor.Invoke(values), 0);
        typeof(GpuDevice.MeshGeometry).GetField("_packed", PrivateInstance)!.SetValue(geometry, packed);
        return geometry;
    }

    private static GpuTarget Target()
    {
        var target = (GpuTarget)RuntimeHelpers.GetUninitializedObject(typeof(GpuTarget));
        typeof(GpuTarget).GetField("<Width>k__BackingField", PrivateInstance)!.SetValue(target, 128);
        typeof(GpuTarget).GetField("<Height>k__BackingField", PrivateInstance)!.SetValue(target, 96);
        return target;
    }

    private static RenderScene Scene() => new(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 1, .1f, 20);
}
