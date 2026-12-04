using Groundwork.Voxels;

namespace Groundwork.Physics.Bepu;

internal static class SolverMath
{
    internal static PlanetVector Add(PlanetVector a, PlanetVector b) => new(a.X+b.X,a.Y+b.Y,a.Z+b.Z);
    internal static PlanetVector Subtract(PlanetVector a, PlanetVector b) => new(a.X-b.X,a.Y-b.Y,a.Z-b.Z);
    internal static PlanetVector Scale(PlanetVector a, double s) => new(a.X*s,a.Y*s,a.Z*s);
    internal static double Dot(PlanetVector a, PlanetVector b) => a.X*b.X+a.Y*b.Y+a.Z*b.Z;
    internal static PlanetVector Cross(PlanetVector a, PlanetVector b) => new(a.Y*b.Z-a.Z*b.Y,a.Z*b.X-a.X*b.Z,a.X*b.Y-a.Y*b.X);
    internal static bool IsFinite(PlanetVector v) => double.IsFinite(v.X)&&double.IsFinite(v.Y)&&double.IsFinite(v.Z);
    internal static double Length(PlanetVector v)
    {
        double scale=Math.Max(Math.Abs(v.X),Math.Max(Math.Abs(v.Y),Math.Abs(v.Z)));
        if(scale==0) return 0;
        var n=Scale(v,1/scale); return scale*Math.Sqrt(Dot(n,n));
    }
    internal static PlanetVector Rotate(PlanetFlightOrientation q,PlanetVector v)
    {
        var a=new PlanetVector(q.X,q.Y,q.Z);var t=Scale(Cross(a,v),2);
        return Add(v,Add(Scale(t,q.W),Cross(a,t)));
    }
    internal static PlanetVector InverseRotate(PlanetFlightOrientation q,PlanetVector v)=>Rotate(new(-q.X,-q.Y,-q.Z,q.W),v);
    internal static PlanetFlightOrientation Normalize(PlanetFlightOrientation q)
    {
        double norm=Math.Sqrt(q.X*q.X+q.Y*q.Y+q.Z*q.Z+q.W*q.W);
        return new(q.X/norm,q.Y/norm,q.Z/norm,q.W/norm);
    }
}
