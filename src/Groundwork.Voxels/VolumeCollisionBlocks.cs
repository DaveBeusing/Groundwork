namespace Groundwork.Voxels;

// Query endpoints are immutable during each advancement iteration.
internal readonly record struct VolumeCollisionQueryBounds(CollisionVector Minimum, CollisionVector Maximum)
{
    internal static VolumeCollisionQueryBounds Create(CollisionVector a, CollisionVector b) => new(
        new(Math.Min(a.X,b.X),Math.Min(a.Y,b.Y),Math.Min(a.Z,b.Z)),
        new(Math.Max(a.X,b.X),Math.Max(a.Y,b.Y),Math.Max(a.Z,b.Z)));
}

// Original-order blocks: acceleration never changes logical work charging or tie order.
internal readonly record struct VolumeCollisionBlock(CollisionVector Minimum, CollisionVector Maximum)
{
    internal const int Length = 32;
    internal static VolumeCollisionBlock[][] Build(PlanetVolumeMesh[] meshes)
    {
        var result = new VolumeCollisionBlock[meshes.Length][];
        for (int m = 0; m < meshes.Length; m++)
        {
            var triangles = meshes[m].Triangles;
            var blocks = new VolumeCollisionBlock[(triangles.Length + Length - 1) / Length];
            for (int b = 0; b < blocks.Length; b++)
            {
                var low = new CollisionVector(double.PositiveInfinity,double.PositiveInfinity,double.PositiveInfinity);
                var high = new CollisionVector(double.NegativeInfinity,double.NegativeInfinity,double.NegativeInfinity);
                for (int t = b*Length; t < Math.Min(triangles.Length,(b+1)*Length); t++)
                {
                    Include(triangles[t].A.Position); Include(triangles[t].B.Position); Include(triangles[t].C.Position);
                }
                blocks[b] = new(low, high);
                void Include(System.Numerics.Vector3 p)
                {
                    low = new(Math.Min(low.X,p.X),Math.Min(low.Y,p.Y),Math.Min(low.Z,p.Z));
                    high = new(Math.Max(high.X,p.X),Math.Max(high.Y,p.Y),Math.Max(high.Z,p.Z));
                }
            }
            result[m] = blocks;
        }
        return result;
    }

    internal bool CannotImprove(CollisionVector offset, CollisionVector a, CollisionVector b, double nearest, double radius) =>
        CannotImprove(offset, VolumeCollisionQueryBounds.Create(a,b), nearest, radius);

    internal bool CannotImprove(CollisionVector offset, in VolumeCollisionQueryBounds query, double nearest, double radius)
    {
        if (!double.IsFinite(nearest) || !Minimum.Finite || !Maximum.Finite) return false;
        var low = Minimum + offset; var high = Maximum + offset;
        if (!low.Finite || !high.Finite || Math.Max(Math.Max(Math.Abs(low.X),Math.Abs(low.Y)),Math.Abs(low.Z)) > 1024 ||
            Math.Max(Math.Max(Math.Abs(high.X),Math.Abs(high.Y)),Math.Abs(high.Z)) > 1024) return false;
        return CannotImproveTranslated(low,high,in query,nearest,radius);
    }

    // Only the immutable builder-owned hierarchy root may certify this for its contained
    // descendants. Rounded addition is monotone, so translating any contained child bound
    // by the same finite offset stays inside these finite translated extrema.
    internal bool HasFiniteTranslatedDomain(CollisionVector offset)
    {
        if(!Minimum.Finite || !Maximum.Finite || Minimum.X>Maximum.X || Minimum.Y>Maximum.Y || Minimum.Z>Maximum.Z)
            return false;
        var low=Minimum+offset; var high=Maximum+offset;
        return low.Finite && high.Finite &&
            Math.Max(Math.Max(Math.Abs(low.X),Math.Abs(low.Y)),Math.Abs(low.Z))<=1024 &&
            Math.Max(Math.Max(Math.Abs(high.X),Math.Abs(high.Y)),Math.Abs(high.Z))<=1024;
    }

    // The caller has proved this bound belongs to a validated immutable root domain.
    // Keep nearest's finite guard and ALL original gap/sqrt/threshold arithmetic.
    internal bool CannotImproveValidated(CollisionVector offset,in VolumeCollisionQueryBounds query,double nearest,double radius)
    {
        if(!double.IsFinite(nearest)) return false;
        var low=Minimum+offset; var high=Maximum+offset;
        return CannotImproveTranslated(low,high,in query,nearest,radius);
    }

    private static bool CannotImproveTranslated(CollisionVector low,CollisionVector high,
        in VolumeCollisionQueryBounds query,double nearest,double radius)
    {
        double x = Gap(query.Minimum.X,query.Maximum.X,low.X,high.X);
        double y = Gap(query.Minimum.Y,query.Maximum.Y,low.Y,high.Y);
        double z = Gap(query.Minimum.Z,query.Maximum.Z,low.Z,high.Z);
        // Bounded plan-local coordinates are at most 256 cells; expand by orders of magnitude
        // more than arithmetic roundoff, preserving the original 1e-10 transition tie.
        var lower = Math.Sqrt(x*x+y*y+z*z);
        return double.IsFinite(lower) && lower > Math.Max(nearest + 1e-10, radius) + 1e-7;
        static double Gap(double a, double b, double low, double high) => Math.Max(0, Math.Max(low-b,a-high));
    }
}

// Compact local float bounds preserve the exact stored position extrema; conversion to double is exact.
internal readonly record struct VolumeCollisionTriangleBounds(System.Numerics.Vector3 Minimum, System.Numerics.Vector3 Maximum)
{
    internal static VolumeCollisionTriangleBounds[][] Build(PlanetVolumeMesh[] meshes)
    {
        var result = new VolumeCollisionTriangleBounds[meshes.Length][];
        for (int m = 0; m < meshes.Length; m++)
        {
            var triangles = meshes[m].Triangles;
            var bounds = new VolumeCollisionTriangleBounds[triangles.Length];
            for (int t = 0; t < triangles.Length; t++)
            {
                var triangle = triangles[t];
                bounds[t] = new(System.Numerics.Vector3.Min(triangle.A.Position,
                    System.Numerics.Vector3.Min(triangle.B.Position, triangle.C.Position)),
                    System.Numerics.Vector3.Max(triangle.A.Position,
                    System.Numerics.Vector3.Max(triangle.B.Position, triangle.C.Position)));
            }
            result[m] = bounds;
        }
        return result;
    }
    internal bool CannotImprove(CollisionVector offset, CollisionVector a, CollisionVector b, double nearest, double radius) =>
        new VolumeCollisionBlock(new(Minimum.X,Minimum.Y,Minimum.Z),new(Maximum.X,Maximum.Y,Maximum.Z))
            .CannotImprove(offset,a,b,nearest,radius);
    internal bool CannotImprove(CollisionVector offset, in VolumeCollisionQueryBounds query, double nearest, double radius) =>
        new VolumeCollisionBlock(new(Minimum.X,Minimum.Y,Minimum.Z),new(Maximum.X,Maximum.Y,Maximum.Z))
            .CannotImprove(offset,in query,nearest,radius);
    internal bool CannotImproveValidated(CollisionVector offset,in VolumeCollisionQueryBounds query,double nearest,double radius) =>
        new VolumeCollisionBlock(new(Minimum.X,Minimum.Y,Minimum.Z),new(Maximum.X,Maximum.Y,Maximum.Z))
            .CannotImproveValidated(offset,in query,nearest,radius);
}
