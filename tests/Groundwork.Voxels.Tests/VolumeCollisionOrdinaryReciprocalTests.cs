using System.Reflection;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class VolumeCollisionOrdinaryReciprocalTests
{
    private static readonly double SmallestNormal=BitConverter.Int64BitsToDouble(0x0010000000000000);
    private const BindingFlags StaticPrivate=BindingFlags.Static|BindingFlags.NonPublic;
    private static readonly Type Interval=typeof(VolumeCollision).GetNestedType("FaceInterval",BindingFlags.NonPublic)!;
    private static readonly Type Vector=typeof(VolumeCollision).GetNestedType("FaceIntervalVector",BindingFlags.NonPublic)!;
    private static object I(double low,double high)=>Activator.CreateInstance(Interval,low,high)!;
    private static double Endpoint(object value,string name)=>(double)Interval.GetProperty(name)!.GetValue(value)!;

    [TestMethod]
    public void ReusedReciprocalPreservesEveryEndpointBitOfOriginalIntervalDivision()
    {
        double[] values=[0d,-0d,double.Epsilon,-double.Epsilon,SmallestNormal,-SmallestNormal,
            1d,-1d,Math.BitIncrement(1d),1e-200,-1e-200,1e200,-1e200,double.MaxValue,-double.MaxValue,
            double.PositiveInfinity,double.NegativeInfinity,double.NaN];
        double[] positive=[double.Epsilon,Math.BitIncrement(double.Epsilon),SmallestNormal,1e-200,1d,
            Math.BitIncrement(1d),1e200,double.MaxValue];
        var divide=Interval.GetMethod("op_Division",BindingFlags.Public|BindingFlags.Static)!;
        var multiply=Interval.GetMethod("op_Multiply",BindingFlags.Public|BindingFlags.Static)!;
        foreach(double low in positive)
        foreach(double high in positive)
        {
            if(low>high) continue;
            var denominator=I(low,high);
            var reciprocal=I(Math.BitDecrement(1/high),Math.BitIncrement(1/low));
            foreach(double a in values)
            foreach(double b in values)
            {
                // Include malformed/nonfinite numerators: division still uses the identical multiply.
                var numerator=I(a,b);
                var original=divide.Invoke(null,[numerator,denominator])!;
                var reused=multiply.Invoke(null,[numerator,reciprocal])!;
                foreach(string endpoint in new[]{"Low","High"})
                    Assert.AreEqual(BitConverter.DoubleToInt64Bits(Endpoint(original,endpoint)),
                        BitConverter.DoubleToInt64Bits(Endpoint(reused,endpoint)),endpoint);
            }
        }
    }

    [TestMethod]
    public void OrdinaryPrefixMatchesUnchangedTerminalExpressionOnAdversarialInputs()
    {
        var original=typeof(VolumeCollision).GetMethod("SkinPrefixSeparated",StaticPrivate)!;
        var ordinary=typeof(VolumeCollision).GetMethod("OrdinarySkinPrefixSeparated",StaticPrivate)!;
        var point=Vector.GetMethod("Point",StaticPrivate)!;
        CollisionVector[] vectors=[new(0d,-0d,0d),new(double.Epsilon,0,0),new(SmallestNormal,0,0),
            new(0,0,1),new(1,-2,3),new(1e-200,-1e-200,1e-200),new(1e200,0,0),
            new(double.MaxValue,0,0),new(double.PositiveInfinity,0,0),new(double.NaN,0,0)];
        double[] thresholds=[-1d,-0d,0d,double.Epsilon,.25,1d,double.MaxValue,double.PositiveInfinity,double.NaN];
        foreach(var first in vectors)
        foreach(var last in vectors)
        foreach(var separation in vectors)
        foreach(double threshold in thresholds)
        {
            object?[] args=[point.Invoke(null,[first]),point.Invoke(null,[last]),
                new CollisionVector(0,0,0),new CollisionVector(1,0,0),new CollisionVector(0,1,0),separation,threshold];
            Assert.AreEqual(original.Invoke(null,args),ordinary.Invoke(null,args));
        }
        // A nondegenerate face with both endpoints strictly above it must exercise a true prefix.
        object?[] passing=[point.Invoke(null,[new CollisionVector(0,0,2)]),point.Invoke(null,[new CollisionVector(1,1,2)]),
            new CollisionVector(0,0,0),new CollisionVector(1,0,0),new CollisionVector(0,1,0),new CollisionVector(0,0,1),.25];
        Assert.IsTrue((bool)original.Invoke(null,passing)!);
        Assert.IsTrue((bool)ordinary.Invoke(null,passing)!);
    }
}