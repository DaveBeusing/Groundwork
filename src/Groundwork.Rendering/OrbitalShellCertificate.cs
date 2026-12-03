using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>Startup-only geometric proof for the bounded immutable fixed-orbit snapshot.</summary>
internal static class OrbitalShellCertificate
{
    private const int TriangleCount = 49_152;
    private const double RelativeMargin = 1e-12;

    internal static bool IsClosedOutwardShell(ReadOnlySpan<RenderMeshInstance> shell)
    {
        var indexCount = 0;
        foreach (ref readonly var instance in shell)
        {
            if (instance.Mesh is null || instance.Translation != Vector3.Zero ||
                instance.Mesh.Indices.Length > TriangleCount * 3 - indexCount)
                return false;
            indexCount += instance.Mesh.Indices.Length;
        }
        if (indexCount != TriangleCount * 3)
            return false;

        // Fixed scratch: three directed edges per admitted triangle. Sorting avoids
        // hash-table collision behavior and never welds nearby, uncertain seams.
        var edges = new Edge[indexCount];
        var next = 0;
        foreach (ref readonly var instance in shell)
        {
            var positions = instance.Mesh.Positions;
            var indices = instance.Mesh.Indices;
            for (var index = 0; index < indices.Length; index += 3)
            {
                var a = positions[(int)indices[index]];
                var b = positions[(int)indices[index + 1]];
                var c = positions[(int)indices[index + 2]];
                if (!IsOutward(a, b, c))
                    return false;
                edges[next++] = Edge.Create(a, b);
                edges[next++] = Edge.Create(b, c);
                edges[next++] = Edge.Create(c, a);
            }
        }

        Array.Sort(edges);
        for (var index = 0; index < edges.Length; index += 2)
        {
            ref readonly var first = ref edges[index];
            ref readonly var second = ref edges[index + 1];
            if (first.CompareTo(second) != 0 || first.Forward == second.Forward ||
                index + 2 < edges.Length && first.CompareTo(edges[index + 2]) == 0)
                return false;
        }

        // Opposite edge pairs form a closed oriented triangle cycle. Strictly
        // outward radial normals give every triangle positive solid angle about
        // the centre. The cycle therefore has positive integer winding there:
        // every ray crosses the shell. The subsequent radius calculation bounds
        // a ball disjoint from every triangle, so the entire ball stays enclosed.
        // A hole, duplicate edge, reversed face or uncertain radial orientation
        // cannot establish this proof and leaves horizon rejection disabled.
        return true;
    }

    private static bool IsOutward(Vector3 a, Vector3 b, Vector3 c)
    {
        var abX = (double)b.X - a.X;
        var abY = (double)b.Y - a.Y;
        var abZ = (double)b.Z - a.Z;
        var acX = (double)c.X - a.X;
        var acY = (double)c.Y - a.Y;
        var acZ = (double)c.Z - a.Z;
        var x = abY * acZ - abZ * acY;
        var y = abZ * acX - abX * acZ;
        var z = abX * acY - abY * acX;
        var determinant = a.X * x + a.Y * y + a.Z * z;
        // Bound cancellation in the cross product and projection, rather than
        // scaling a margin by the potentially cancelled result itself.
        var magnitude = Math.Abs(a.X) * (Math.Abs(abY * acZ) + Math.Abs(abZ * acY)) +
            Math.Abs(a.Y) * (Math.Abs(abZ * acX) + Math.Abs(abX * acZ)) +
            Math.Abs(a.Z) * (Math.Abs(abX * acY) + Math.Abs(abY * acX));
        return double.IsFinite(determinant) && determinant > magnitude * RelativeMargin;
    }

    private readonly record struct Edge(Vector3 Low, Vector3 High, bool Forward) : IComparable<Edge>
    {
        internal static Edge Create(Vector3 from, Vector3 to) =>
            ComparePosition(from, to) < 0 ? new(from, to, true) : new(to, from, false);

        public int CompareTo(Edge other)
        {
            var low = ComparePosition(Low, other.Low);
            return low != 0 ? low : ComparePosition(High, other.High);
        }

        private static int ComparePosition(Vector3 left, Vector3 right)
        {
            var x = left.X.CompareTo(right.X);
            if (x != 0) return x;
            var y = left.Y.CompareTo(right.Y);
            return y != 0 ? y : left.Z.CompareTo(right.Z);
        }
    }
}
