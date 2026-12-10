using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class VolumeCollisionTriangleBoundsTests
{
    [TestMethod]
    public void OnDemandExtremaPreserveLegacyFloatBitsIncludingSignedZeroAndNonfinite()
    {
        float[] values=[0f,-0f,float.Epsilon,-float.Epsilon,float.MaxValue,-float.MaxValue,
            1f,-1f,float.PositiveInfinity,float.NegativeInfinity,float.NaN,
            BitConverter.Int32BitsToSingle(unchecked((int)0x7fc00017)),
            BitConverter.Int32BitsToSingle(unchecked((int)0xffc00029))];
        foreach(float a in values)
        foreach(float b in values)
        foreach(float c in values)
        {
            var triangle=new VolumeTriangle(new(new(a,b,c),Vector3.UnitZ,1),
                new(new(b,c,a),Vector3.UnitZ,1),new(new(c,a,b),Vector3.UnitZ,1));
            // Frozen former builder expression, including the original nested operand order.
            var oldMinimum=Vector3.Min(triangle.A.Position,Vector3.Min(triangle.B.Position,triangle.C.Position));
            var oldMaximum=Vector3.Max(triangle.A.Position,Vector3.Max(triangle.B.Position,triangle.C.Position));
            var actual=VolumeCollisionTriangleBounds.Create(in triangle);
            SameBits(oldMinimum,actual.Minimum); SameBits(oldMaximum,actual.Maximum);
        }
    }

    [TestMethod]
    public void QuotaRemovesOnlyDeletedTriangleArraysAndTheirBackingAllowances()
    {
        foreach(int meshes in new[]{1,2,64})
        foreach(long triangles in new[]{0L,1L,31L,32L,33L,100003L})
        {
            long meshBytes=triangles*PlanetVolumeMesher.TrianglePayloadBytes;
            long old=checked(152L+meshes*(Unsafe.SizeOf<VolumeCollisionMeshMetadata>()+3*IntPtr.Size+96L)+
                triangles*Unsafe.SizeOf<VolumeCollisionTriangleBounds>()+
                (triangles/VolumeCollisionBlock.Length+meshes)*(Unsafe.SizeOf<VolumeCollisionBlock>()+2*Unsafe.SizeOf<VolumeCollisionRange>()));
            long deleted=32L+meshes*(32L+IntPtr.Size)+triangles*Unsafe.SizeOf<VolumeCollisionTriangleBounds>();
            Assert.AreEqual(old-deleted,VolumeCollisionMeshMetadata.RequiredBytes(meshes,meshBytes));
        }
    }

    private static void SameBits(Vector3 expected,Vector3 actual)
    {
        Assert.AreEqual(BitConverter.SingleToInt32Bits(expected.X),BitConverter.SingleToInt32Bits(actual.X));
        Assert.AreEqual(BitConverter.SingleToInt32Bits(expected.Y),BitConverter.SingleToInt32Bits(actual.Y));
        Assert.AreEqual(BitConverter.SingleToInt32Bits(expected.Z),BitConverter.SingleToInt32Bits(actual.Z));
    }
}