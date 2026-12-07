using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class VolumeCollisionHierarchyTests
{
    [TestMethod]
    public void HierarchyCoversEveryTriangleInOriginalOrderIncludingPartialBlocks()
    {
        var descriptor = new PlanetDescriptor(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
            new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"),42,1,1,1,new string('a',64),128);
        foreach (int count in (ReadOnlySpan<int>)[0,1,31,32,33,64,65,257,2051])
        {
            var triangles = new VolumeTriangle[count];
            for (int i = 0; i < count; i++)
            {
                var a = new VolumeVertex(new(i % 64,i / 64,0),Vector3.UnitZ,1);
                triangles[i] = new(a,a with { Position = a.Position + Vector3.UnitX },a with { Position = a.Position + Vector3.UnitY });
            }
            var meshes = new[] { new PlanetVolumeMesh(descriptor,default,1,0,"hierarchy",triangles) };
            var blocks = VolumeCollisionBlock.Build(meshes);
            var tree = VolumeCollisionRange.Build(blocks,meshes)[0];
            Assert.HasCount(Math.Max(0,2 * blocks[0].Length - 1),tree);
            if(count == 0) continue;
            Assert.AreEqual(0,tree[0].FirstTriangle);
            Assert.AreEqual(count,tree[0].TriangleCount);
            Assert.AreEqual(tree.Length,tree[0].Escape);
            int leafTriangle = 0;
            for(int i = 0; i < tree.Length; i++)
            {
                var node = tree[i];
                Assert.IsTrue(node.Escape > i && node.Escape <= tree.Length);
                Assert.IsTrue(node.FirstTriangle >= 0 && node.TriangleCount > 0 && node.FirstTriangle + node.TriangleCount <= count);
                if(node.Escape == i + 1)
                {
                    Assert.AreEqual(leafTriangle,node.FirstTriangle);
                    Assert.IsLessThanOrEqualTo(VolumeCollisionBlock.Length,node.TriangleCount);
                    Assert.AreEqual(blocks[0][leafTriangle / VolumeCollisionBlock.Length],node.Bounds);
                    leafTriangle += node.TriangleCount;
                }
                else
                {
                    var left = tree[i + 1];
                    var right = tree[left.Escape];
                    Assert.AreEqual(node.FirstTriangle,left.FirstTriangle);
                    Assert.AreEqual(left.FirstTriangle + left.TriangleCount,right.FirstTriangle);
                    Assert.AreEqual(node.TriangleCount,left.TriangleCount + right.TriangleCount);
                    Assert.AreEqual(node.Escape,right.Escape);
                    Assert.IsTrue(node.Bounds.Minimum.X <= left.Bounds.Minimum.X && node.Bounds.Maximum.X >= right.Bounds.Maximum.X);
                }
            }
            Assert.AreEqual(count,leafTriangle);
            // Four outer array headers, three per-mesh jagged arrays, value storage and references.
            long backing = 4 * 32L + 3 * 32L + 3 * IntPtr.Size + Unsafe.SizeOf<VolumeCollisionMeshMetadata>() +
                blocks[0].LongLength * Unsafe.SizeOf<VolumeCollisionBlock>() +
                triangles.LongLength * Unsafe.SizeOf<VolumeCollisionTriangleBounds>() +
                tree.LongLength * Unsafe.SizeOf<VolumeCollisionRange>();
            Assert.IsGreaterThanOrEqualTo(backing,VolumeCollisionMeshMetadata.RequiredBytes(1,(long)count * PlanetVolumeMesher.TrianglePayloadBytes));
        }
    }
}
