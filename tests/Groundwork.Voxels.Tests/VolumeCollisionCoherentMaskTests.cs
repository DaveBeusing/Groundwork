namespace Groundwork.Voxels.Tests;

public sealed partial class VolumeCollisionCertificateTests
{
    [TestMethod]
    public void CoherentTriangleMasksHandleAllMixedZeroBit31AndPartialLeavesWithExactBudgets()
    {
        var far=Triangle(new(110,110,110),new(120,110,110),new(110,120,110));
        var mixed=Enumerable.Repeat(far,33).ToArray();
        mixed[31]=Slope(); mixed[32]=Slope() with {IsTransition=true};
        using(var fixture=new Fixture(mixed))
        {
            var cache=new VolumeCollisionCoherentCache[1];
            EqualCoherent(fixture,FaceStart,FaceMotion,Radius,VolumeQueryLimits.Default,cache);
            Assert.AreEqual(2,cache[0].Count);
            Assert.AreEqual(1u<<31,cache[0].Leaves[0].EligibilityMask);
            Assert.AreEqual(1u,cache[0].Leaves[1].EligibilityMask);
            foreach(int budget in new[]{1,2,30,31,32,33,34,65,66,67,2_000_000})
            foreach(int iterations in new[]{1,2,64})
            {
                EqualCoherent(fixture,FaceStart,FaceMotion,Radius,new(budget,iterations),cache);
                EqualCoherent(fixture,FaceStart+new CollisionVector(0,0,-.01),FaceMotion,Radius,new(budget,iterations),cache);
            }
            // Ordinary query-local leaf references must never accidentally mask geometry.
            Span<VolumeCollision.LeafRangeRef> ordinary=stackalloc VolumeCollision.LeafRangeRef[16];
            Assert.IsTrue(VolumeCollision.TryCollectLeafRanges(fixture.Generation,FaceStart,FaceStart,
                FaceMotion,FaceMotion,Radius,Skin,FaceMotion.Length,ordinary,out int count));
            Assert.AreEqual(2,count);
            for(int i=0;i<count;i++) Assert.AreEqual(uint.MaxValue,ordinary[i].EligibilityMask);
        }
        using(var fixture=new Fixture(Enumerable.Repeat(Slope(),32).ToArray()))
        {
            var cache=new VolumeCollisionCoherentCache[1];
            EqualCoherent(fixture,FaceStart,FaceMotion,Radius,VolumeQueryLimits.Default,cache);
            Assert.AreEqual(1,cache[0].Count); Assert.AreEqual(uint.MaxValue,cache[0].Leaves[0].EligibilityMask);
        }
        var left=Triangle(new(60,61,64),new(60,64,64),new(60,61,65));
        var right=Triangle(new(66,61,64),new(66,64,64),new(66,61,65));
        using(var fixture=new Fixture([..Enumerable.Repeat(left,16),..Enumerable.Repeat(right,16)]))
        {
            var cache=new VolumeCollisionCoherentCache[1];
            EqualCoherent(fixture,FaceStart,FaceMotion,Radius,VolumeQueryLimits.Default,cache);
            Assert.AreEqual(1,cache[0].Count); Assert.AreEqual(0u,cache[0].Leaves[0].EligibilityMask);
            foreach(int budget in new[]{1,15,16,17,31,32,33})
                EqualCoherent(fixture,FaceStart,FaceMotion,Radius,new(budget,64),cache);
        }
    }

    [TestMethod]
    public void UncertainTriangleGeometryRejectsMaskPublicationAtomically()
    {
        Span<VolumeCollision.LeafRangeRef> leaves=stackalloc VolumeCollision.LeafRangeRef[16];
        foreach(float coordinate in new[]{float.NaN,float.PositiveInfinity,-1025f})
        {
            var triangles=Enumerable.Repeat(Slope(),33).ToArray();
            triangles[32]=triangles[32] with { A=triangles[32].A with { Position=new(coordinate,0,0) } };
            using var fixture=new Fixture(triangles);
            var cache=new VolumeCollisionCoherentCache {Body=new(7,9),CollisionIdentity=Guid.NewGuid(),Count=3};
            var before=cache;
            leaves.Clear();
            Assert.IsFalse(VolumeCollision.TryCoherentLeafRanges(fixture.Generation,FaceStart,
                FaceStart+FaceMotion,Radius,Skin,FaceMotion.Length,VolumeQueryLimits.Default,
                ref cache,leaves,out int count));
            Assert.AreEqual(0,count); SameCoherent(before,cache);
            var caches=new[]{cache};
            EqualCoherent(fixture,FaceStart,FaceMotion,Radius,VolumeQueryLimits.Default,caches);
            SameCoherent(before,caches[0]);
        }
    }
}
