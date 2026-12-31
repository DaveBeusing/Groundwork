using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Groundwork.Voxels.Tests;

/// <summary>Meshes of steep ground, where a coarse layout can fail and the window falls back to the fine one.</summary>
[TestClass]
public sealed class SteepGroundMeshTests
{
    private const int Units = PlanetDensityField.UnitsPerCell;

    // The hashes come from the mesher that computed every edge with 128-bit integers.
    [TestMethod]
    [DataRow(1000, true, 62158, "B6BEB2CFE9D4BB417758219ACFAE308E4DE5F45D614E5B46F66C8F8AB44990B2")]
    [DataRow(400, false, 23978, "F8CB29B8084EB5F41F47851499B62A51D12C8A33B115B9065E10EE9519F75CA3")]
    public void WindowsKeepTheirFrozenTriangles(int x, bool promoted, int triangles, string frozen)
    {
        var (store, selection) = Window(x);
        using var plan = VolumeMeshPlan.TryCreate(store, selection.Requests, 1, long.MaxValue);
        Assert.IsNotNull(plan);
        Assert.AreEqual(promoted, Enumerable.Range(0, 64).All(index => plan.Stride(index) == 1));

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var count = 0;
        for (var z = 0; z < plan.Depth; z += 2)
        for (var y = 0; y < plan.Height; y += 2)
        for (var brick = 0; brick < plan.Width; brick += 2)
        {
            var mesh = PlanetVolumeMesher.Build(plan,
                new(plan.Minimum.X + brick, plan.Minimum.Y + y, plan.Minimum.Z + z), long.MaxValue);
            Assert.IsNotNull(mesh);
            count += mesh.Triangles.Length;
            foreach (var triangle in mesh.Triangles)
            {
                hash.AppendData([(byte)(triangle.IsTransition ? 1 : 0)]);
                foreach (var vertex in new[] { triangle.A, triangle.B, triangle.C })
                {
                    var position = vertex.Position;
                    hash.AppendData(MemoryMarshal.AsBytes(new ReadOnlySpan<Vector3>(in position)));
                    hash.AppendData(BitConverter.GetBytes(vertex.Material));
                }
            }
        }

        Assert.AreEqual((triangles, frozen), (count, Convert.ToHexString(hash.GetHashAndReset())));
    }

    [TestMethod]
    public void NormalsComeFromTheSixNeighborsOfEverySample()
    {
        var (store, selection) = Window(400);
        using var plan = VolumeMeshPlan.TryCreate(store, selection.Requests, 1, long.MaxValue);
        Assert.IsNotNull(plan);
        var edge = plan.Width * 32;
        // The step of 5 meets the faces of bricks and of the window as well as their inner samples.
        for (var z = 0; z <= edge; z = z == edge ? edge + 1 : Math.Min(edge, z + 5))
        for (var y = 0; y <= edge; y = y == edge ? edge + 1 : Math.Min(edge, y + 5))
        for (var x = 0; x <= edge; x = x == edge ? edge + 1 : Math.Min(edge, x + 5))
        {
            var expected = new Vector3(Slope(new(1, 0, 0), x), Slope(new(0, 1, 0), y), Slope(new(0, 0, 1), z));
            Assert.AreEqual(expected, plan.Gradient(new(x, y, z)));

            float Slope(Vector3 axis, int at)
            {
                var (below, above) = (Math.Min(at, 1), Math.Min(edge - at, 1));
                var point = new Vector3(x, y, z);
                return (float)(((double)plan.Read(point + axis * above) - plan.Read(point - axis * below)) / (above + below));
            }
        }
    }

    [TestMethod]
    public void EdgeWeightEqualsTheExactQuotientForEverySize()
    {
        var random = new Random(42);
        for (var i = 0; i < 200_000; i++)
        {
            // Sizes around the limit of the 64-bit path and far beyond it.
            var solid = -1 - random.NextInt64(1L << random.Next(1, 62));
            var air = random.NextInt64(1L << random.Next(1, 62));
            Check(solid, air);
        }
        foreach (var size in new[] { 1, (1L << 46) - 1, 1L << 46, (1L << 46) + 1, long.MaxValue })
        {
            Check(-size, 0);
            Check(-1, size);
            Check(-size, size);
        }
        Assert.ThrowsExactly<InvalidOperationException>(() => PlanetVolumeMesher.EdgeWeight(4, 4));

        static void Check(long solid, long air)
        {
            var width = (Int128)air - solid;
            var expected = Int128.Clamp((-(Int128)solid * 65536 + width / 2) / width, 1, 65535);
            Assert.AreEqual((int)expected, PlanetVolumeMesher.EdgeWeight(solid, air), $"{solid} {air}");
        }
    }

    private static (PlanetBrickStore Store, VolumeStreamingSelection Selection) Window(int x)
    {
        var recipe = new PlanetLandformRecipe(1024, -160 * Units, 160 * Units, new(384, 160 * Units), new(96, 48 * Units),
            new(24, 8 * Units), 48, 7, 19);
        var id = new Guid("aa0567e4-de48-416b-a55d-e21caf4fef6a");
        var field = new PlanetDensityField(new(id, id, 42, PlanetDensityField.GeneratorVersion,
            PlanetDensityField.TerrainSchemaVersion, 1, recipe.ParameterSha256, 8192), recipe);
        var level = (long)Math.Sqrt(8192d * 8192 - x * x);
        var ground = (double)level;
        for (var step = 0; step < 8; step++)
            ground = level + field.SampleLandform(new(x, (long)ground, 0)).Elevation / (double)Units;
        var selection = VolumeStreamingSelection.Select(field.Descriptor, new(x, ground, 0), new(1, 0, 0));
        var store = new PlanetBrickStore(field, 64L * PlanetBrickStore.BrickPayloadBytes, 64);
        foreach (var request in selection.Requests)
            Assert.IsTrue(store.TryGenerate(request.Brick));
        return (store, selection);
    }
}
