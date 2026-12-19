using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Rendering;

/// <summary>A conservative horizon test against an opaque sphere entirely enclosed by the drawn terrain.</summary>
public readonly struct OrbitalHorizon
{
    // A margin much greater than accumulated binary64 rounding in the projection.
    private const double RelativeMargin = 1e-12;
    // The normal-cone test also absorbs the cone's own unit-vector rounding.
    private const double ConeMargin = 1e-9;

    private readonly Vector3 _center;
    private readonly double _axisX;
    private readonly double _axisY;
    private readonly double _axisZ;
    private readonly double _cameraDistance;
    private readonly double _tangentPlane;
    private readonly double _coneSlope;
    private readonly double _radius;

    private OrbitalHorizon(Vector3 center, double cameraX, double cameraY, double cameraZ, double distance,
        double radius)
    {
        _center = center;
        _axisX = cameraX / distance;
        _axisY = cameraY / distance;
        _axisZ = cameraZ / distance;
        _cameraDistance = distance;
        _tangentPlane = radius * (radius / distance);
        _coneSlope = radius / Math.Sqrt((distance - radius) * (distance + radius));
        _radius = radius;
    }

    /// <summary>Prepares one camera-relative test without changes to scene residency or world state.</summary>
    /// <param name="camera">The scene-space camera position.</param>
    /// <param name="planetCenter">The sphere centre in the same scene space.</param>
    /// <param name="guaranteedOpaqueRadius">A conservative radius enclosed by the opaque, closed, drawn surface. A radius
    /// inferred only from vertex heights is insufficient because complete triangles may lie closer to the centre.</param>
    /// <param name="maximumShellRadius">A radius containing all enclosing geometry. The eye and the near-plane
    /// portion of the frustum must be outside this sphere so the opaque shell cannot be clipped before masking a group.</param>
    /// <param name="nearClipRayDistance">An upper bound on the distance to the near clip plane along any ray in the
    /// visible frustum. Derive this from the current near plane and the widest corner ray, or disable the test.</param>
    /// <param name="horizon">The test, or its fail-open default when a safe occluder cannot be used.</param>
    public static bool TryCreate(Vector3 camera, Vector3 planetCenter, double guaranteedOpaqueRadius,
        double maximumShellRadius, double nearClipRayDistance, out OrbitalHorizon horizon)
    {
        horizon = default;
        if (!OrbitalMeshBounds.IsFinite(camera) || !OrbitalMeshBounds.IsFinite(planetCenter) ||
            !double.IsFinite(guaranteedOpaqueRadius) || guaranteedOpaqueRadius <= 0 ||
            !double.IsFinite(maximumShellRadius) || maximumShellRadius < guaranteedOpaqueRadius ||
            !double.IsFinite(nearClipRayDistance) || nearClipRayDistance < 0)
            return false;

        var x = (double)camera.X - planetCenter.X;
        var y = (double)camera.Y - planetCenter.Y;
        var z = (double)camera.Z - planetCenter.Z;
        var distance = Math.Sqrt(x * x + y * y + z * z);
        var margin = distance * RelativeMargin;
        if (distance - maximumShellRadius <= nearClipRayDistance + margin)
            return false;

        var radius = guaranteedOpaqueRadius - margin;
        if (radius <= 0)
            return false;

        horizon = new OrbitalHorizon(planetCenter, x, y, z, distance, radius);
        return true;
    }

    /// <summary>Prepares horizon rejection for a planet-centred scene using its actual inverse view.</summary>
    public static bool TryCreateForScene(in RenderScene scene, float aspectRatio, double innerRadius,
        double outerRadius, out OrbitalHorizon horizon)
    {
        horizon = default;
        if (!scene.World.IsIdentity || !float.IsFinite(aspectRatio) || aspectRatio <= 0 ||
            scene.VerticalFieldOfView <= 0 || scene.VerticalFieldOfView >= MathF.PI ||
            !float.IsFinite(scene.NearPlane) || scene.NearPlane <= 0 ||
            scene.View.M14 != 0 || scene.View.M24 != 0 || scene.View.M34 != 0 || scene.View.M44 != 1 ||
            !Matrix4x4.Invert(scene.View, out var camera))
            return false;

        var eye = camera.Translation;
        var halfHeight = scene.NearPlane * Math.Tan(scene.VerticalFieldOfView * 0.5);
        var halfWidth = halfHeight * aspectRatio;
        var nearClipRaySquared = 0d;
        for (var corner = 0; corner < 4; corner++)
        {
            var x = (corner & 1) == 0 ? -halfWidth : halfWidth;
            var y = (corner & 2) == 0 ? -halfHeight : halfHeight;
            var z = -(double)scene.NearPlane;
            var dx = x * camera.M11 + y * camera.M21 + z * camera.M31;
            var dy = x * camera.M12 + y * camera.M22 + z * camera.M32;
            var dz = x * camera.M13 + y * camera.M23 + z * camera.M33;
            nearClipRaySquared = Math.Max(nearClipRaySquared, dx * dx + dy * dy + dz * dz);
        }

        // Use the farthest transformed near corner, since admitted views can differ
        // slightly from a true isometry. Round away from rejection for float transforms.
        var magnitude = Math.Max(outerRadius,
            Math.Abs((double)eye.X) + Math.Abs((double)eye.Y) + Math.Abs((double)eye.Z));
        var error = magnitude * 0.00001;
        return TryCreate(eye, Vector3.Zero, innerRadius - error, outerRadius + error,
            Math.Sqrt(nearClipRaySquared) + error, out horizon);
    }

    /// <summary>Returns true only when the whole bounds lie behind the opaque sphere.</summary>
    public bool IsOccluded(in OrbitalMeshBounds bounds)
    {
        if (_radius <= 0 || !bounds.IsValid)
            return false;

        // The cone and the half-space beyond the plane of tangency are convex. A box is
        // contained in both only if all its corners are contained. A boundary keeps its group.
        for (var corner = 0; corner < 8; corner++)
        {
            var x = (double)((corner & 1) == 0 ? bounds.Minimum.X : bounds.Maximum.X) - _center.X;
            var y = (double)((corner & 2) == 0 ? bounds.Minimum.Y : bounds.Maximum.Y) - _center.Y;
            var z = (double)((corner & 4) == 0 ? bounds.Minimum.Z : bounds.Maximum.Z) - _center.Z;
            var depth = x * _axisX + y * _axisY + z * _axisZ;
            var margin = Math.Max(_cameraDistance, Math.Abs(x) + Math.Abs(y) + Math.Abs(z)) * RelativeMargin;
            if (depth >= _tangentPlane - margin)
                return false;

            var px = x - _axisX * depth;
            var py = y - _axisY * depth;
            var pz = z - _axisZ * depth;
            var lateral = Math.Sqrt(px * px + py * py + pz * pz);
            if (lateral >= (_cameraDistance - depth) * _coneSlope - margin)
                return false;
            if (corner == 0 && BoundsInsideHorizonCone(bounds))
                return true;
        }

        return true;
    }

    /// <summary>Returns true only when every normal in the cone faces away from the camera at every point of the bounds.</summary>
    /// <remarks>An admitted horizon places the camera and near plane outside a proven closed, opaque, outward shell
    /// (#212). Seen from outside such a shell, a back-facing triangle lies behind a front-facing part of it. For a
    /// winding normal n and a point p, the triangle faces away when n·(e − p) &lt; 0. Over all n within the cone's
    /// half-angle a of its axis, the largest value is axis·v + sin(a)·|v| with v = e − p. That function is convex in p,
    /// so its maximum over the box is at a corner. A boundary, an invalid cone or a default horizon keeps the group.</remarks>
    public bool IsBackFacing(in OrbitalNormalCone cone, in OrbitalMeshBounds bounds)
    {
        if (_radius <= 0 || !cone.IsValid || !bounds.IsValid)
            return false;

        var eyeX = _axisX * _cameraDistance;
        var eyeY = _axisY * _cameraDistance;
        var eyeZ = _axisZ * _cameraDistance;
        for (var corner = 0; corner < 8; corner++)
        {
            var x = (double)((corner & 1) == 0 ? bounds.Minimum.X : bounds.Maximum.X) - _center.X;
            var y = (double)((corner & 2) == 0 ? bounds.Minimum.Y : bounds.Maximum.Y) - _center.Y;
            var z = (double)((corner & 4) == 0 ? bounds.Minimum.Z : bounds.Maximum.Z) - _center.Z;
            var vx = eyeX - x;
            var vy = eyeY - y;
            var vz = eyeZ - z;
            var length = Math.Sqrt(vx * vx + vy * vy + vz * vz);
            var facing = cone.AxisX * vx + cone.AxisY * vy + cone.AxisZ * vz + cone.Sine * length;
            var margin = Math.Max(_cameraDistance, Math.Abs(x) + Math.Abs(y) + Math.Abs(z)) * ConeMargin;
            if (!(facing < -margin))
                return false;
        }
        return true;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private bool BoundsInsideHorizonCone(in OrbitalMeshBounds bounds)
    {
        var loX = (double)bounds.Minimum.X - _center.X;
        var loY = (double)bounds.Minimum.Y - _center.Y;
        var loZ = (double)bounds.Minimum.Z - _center.Z;
        var hiX = (double)bounds.Maximum.X - _center.X;
        var hiY = (double)bounds.Maximum.Y - _center.Y;
        var hiZ = (double)bounds.Maximum.Z - _center.Z;
        var x = (loX + hiX) * .5;
        var y = (loY + hiY) * .5;
        var z = (loZ + hiZ) * .5;
        var scale = Math.Max(_cameraDistance, Math.Max(Math.Abs(loX), Math.Abs(hiX)) +
            Math.Max(Math.Abs(loY), Math.Abs(hiY)) + Math.Max(Math.Abs(loZ), Math.Abs(hiZ)));
        var margin = scale * RelativeMargin;
        var halfX = (hiX - loX) * .5;
        var halfY = (hiY - loY) * .5;
        var halfZ = (hiZ - loZ) * .5;
        // Inflate the bounding sphere and depth support for rounding. A miss
        // keeps the original corners and their unchanged conservative margins.
        var radius = Math.Sqrt(halfX * halfX + halfY * halfY + halfZ * halfZ) + margin;
        var depth = x * _axisX + y * _axisY + z * _axisZ;
        var depthExtent = Math.Abs(_axisX) * halfX + Math.Abs(_axisY) * halfY + Math.Abs(_axisZ) * halfZ;
        var maximumDepth = depth + depthExtent + margin;
        if (!(maximumDepth < _tangentPlane - margin))
            return false;
        var px = x - _axisX * depth;
        var py = y - _axisY * depth;
        var pz = z - _axisZ * depth;
        var lateral = Math.Sqrt(px * px + py * py + pz * pz);
        return lateral + radius < (_cameraDistance - maximumDepth) * _coneSlope - margin;
    }

    /// <summary>Bounds inner and outer radii from the exact translated mesh triangles.</summary>
    /// <remarks>The caller must establish that the triangles form a closed, opaque surface containing the centre and
    /// that every enclosing triangle is supplied in the same scene space. The radius does not certify topology,
    /// opacity or visibility. Missing, edited or otherwise unverified geometry must disable horizon rejection.</remarks>
    public static bool TryGetClosedShellRadiusBounds(ReadOnlySpan<RenderMeshInstance> shell, Vector3 planetCenter,
        out double innerRadius, out double outerRadius)
    {
        innerRadius = 0;
        outerRadius = 0;
        if (shell.IsEmpty || !OrbitalMeshBounds.IsFinite(planetCenter))
            return false;

        var minimum = double.PositiveInfinity;
        var maximumSquared = 0d;
        foreach (ref readonly var instance in shell)
        {
            if (instance.Mesh is null || instance.Mesh.Indices.IsEmpty)
                return false;

            var positions = instance.Mesh.Positions;
            var indices = instance.Mesh.Indices;
            foreach (var local in positions)
            {
                var vertex = local + instance.Translation;
                if (!OrbitalMeshBounds.IsFinite(vertex))
                    return false;

                var dx = (double)vertex.X - planetCenter.X;
                var dy = (double)vertex.Y - planetCenter.Y;
                var dz = (double)vertex.Z - planetCenter.Z;
                maximumSquared = Math.Max(maximumSquared, dx * dx + dy * dy + dz * dz);
            }

            for (var index = 0; index < indices.Length; index += 3)
            {
                var a = positions[(int)indices[index]] + instance.Translation;
                var b = positions[(int)indices[index + 1]] + instance.Translation;
                var c = positions[(int)indices[index + 2]] + instance.Translation;
                if (!OrbitalMeshBounds.IsFinite(a) || !OrbitalMeshBounds.IsFinite(b) || !OrbitalMeshBounds.IsFinite(c))
                    return false;

                // A unit vector's minimum projection over the vertices bounds the
                // distance to the whole triangle. Its plane normal gives a tight
                // bound, but project all three vertices to remain conservative.
                var ax = (double)a.X - planetCenter.X;
                var ay = (double)a.Y - planetCenter.Y;
                var az = (double)a.Z - planetCenter.Z;
                var bx = (double)b.X - planetCenter.X;
                var by = (double)b.Y - planetCenter.Y;
                var bz = (double)b.Z - planetCenter.Z;
                var cx = (double)c.X - planetCenter.X;
                var cy = (double)c.Y - planetCenter.Y;
                var cz = (double)c.Z - planetCenter.Z;
                var x = (by - ay) * (cz - az) - (bz - az) * (cy - ay);
                var y = (bz - az) * (cx - ax) - (bx - ax) * (cz - az);
                var z = (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);
                var length = Math.Sqrt(x * x + y * y + z * z);
                if (length <= 0)
                    return false;

                var direction = ax * x + ay * y + az * z >= 0 ? 1 / length : -1 / length;
                x *= direction;
                y *= direction;
                z *= direction;
                var projectionA = ax * x + ay * y + az * z;
                var projectionB = bx * x + by * y + bz * z;
                var projectionC = cx * x + cy * y + cz * z;
                var scale = Math.Max(Math.Abs(ax) + Math.Abs(ay) + Math.Abs(az), Math.Max(
                    Math.Abs(bx) + Math.Abs(by) + Math.Abs(bz), Math.Abs(cx) + Math.Abs(cy) + Math.Abs(cz)));
                minimum = Math.Min(minimum, Math.Min(projectionA, Math.Min(projectionB, projectionC)) - scale * RelativeMargin);
                if (minimum <= 0)
                    return false;
            }
        }

        innerRadius = minimum;
        // Square root is monotone: only the largest squared radius needs conversion.
        outerRadius = Math.Sqrt(maximumSquared) * (1 + RelativeMargin);
        return true;
    }
}
