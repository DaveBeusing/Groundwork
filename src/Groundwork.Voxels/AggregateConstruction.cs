namespace Groundwork.Voxels;

public enum AggregateStatus
{
    Ready, Advanced, Paused, InvalidInput, CapacityExceeded,
    Disconnected, StaleRevision, NumericalFailure, LimitExceeded
}

/// <summary>A finite solid cuboid, in metres and kilograms, in construction-local axes.</summary>
public readonly record struct AggregateElement(ulong Id, double Mass, PlanetVector LocalCenter, PlanetVector Size, PlanetFlightOrientation Orientation);
public readonly record struct AggregateConnection(ulong First, ulong Second);
public readonly record struct AggregateMassProperties(double Mass, PlanetVector LocalCenterOfMass, AggregateTensor Inertia)
{
    public bool IsValid => double.IsFinite(Mass) && Mass > 0 && Mass <= AggregateConstruction.MaximumElementsPerBody * 1e9 &&
        AggregateMath.IsFinite(LocalCenterOfMass) && Inertia.IsPositiveDefinite;
}

/// <summary>An owned immutable, canonically ordered connected construction snapshot.</summary>
public sealed class AggregateDefinition
{
    private readonly AggregateElement[] elements;
    private readonly AggregateConnection[] connections;

    internal AggregateDefinition(ulong id, ulong revision, AggregateMassProperties properties, AggregateElement[] ownedElements, AggregateConnection[] ownedConnections)
    {
        Id = id;
        Revision = revision;
        MassProperties = properties;
        elements = ownedElements;
        connections = ownedConnections;
    }

    public ulong Id { get; }
    public ulong Revision { get; }
    public AggregateMassProperties MassProperties { get; }
    public ReadOnlySpan<AggregateElement> Elements => elements;
    public ReadOnlySpan<AggregateConnection> Connections => connections;
    internal AggregateDefinition WithIdentityAndRevision(ulong id, ulong revision) => new(id, revision, MassProperties, elements, connections);
}

/// <summary>Builds independent, explicitly linked rigid bodies without game-specific connectivity rules.</summary>
public static class AggregateConstruction
{
    public const int MaximumBodies = 64;
    public const int MaximumElementsPerBody = 64;
    public const int MaximumElements = 4096;
    public const int MaximumConnections = 8192;

    public static bool TryBuild(ReadOnlySpan<AggregateElement> elements, ReadOnlySpan<AggregateConnection> connections,
        out AggregateDefinition[] bodies, out AggregateStatus status)
    {
        bodies = [];
        status = AggregateStatus.InvalidInput;
        if (elements.Length > MaximumElements || connections.Length > MaximumConnections)
        {
            status = AggregateStatus.CapacityExceeded;
            return false;
        }
        if (elements.IsEmpty) return false;
        AggregateElement[] ordered = elements.ToArray();
        Array.Sort(ordered, static (a, b) => a.Id.CompareTo(b.Id));
        Dictionary<ulong, int> indices = new(ordered.Length);
        int[] parents = new int[ordered.Length];
        for (int i = 0; i < ordered.Length; i++)
        {
            AggregateElement part = ordered[i];
            if (!Valid(part) || !indices.TryAdd(part.Id, i)) return false;
            parents[i] = i;
        }
        AggregateConnection[] edges = new AggregateConnection[connections.Length];
        for (int i = 0; i < connections.Length; i++)
        {
            AggregateConnection edge = connections[i];
            if (edge.First == edge.Second || !indices.ContainsKey(edge.First) || !indices.ContainsKey(edge.Second)) return false;
            edges[i] = edge.First < edge.Second ? edge : new(edge.Second, edge.First);
        }
        Array.Sort(edges, static (a, b) => a.First != b.First ? a.First.CompareTo(b.First) : a.Second.CompareTo(b.Second));
        for (int i = 0; i < edges.Length; i++)
        {
            if (i > 0 && edges[i] == edges[i - 1]) return false;
            int a = Find(parents, indices[edges[i].First]);
            int b = Find(parents, indices[edges[i].Second]);
            // Smaller root always wins, preserving component order by minimum element ID.
            if (a != b) parents[Math.Max(a, b)] = Math.Min(a, b);
        }
        Dictionary<int, List<AggregateElement>> components = new();
        for (int i = 0; i < ordered.Length; i++)
        {
            int root = Find(parents, i);
            if (!components.TryGetValue(root, out List<AggregateElement>? parts))
            {
                if (components.Count == MaximumBodies)
                {
                    status = AggregateStatus.CapacityExceeded;
                    return false;
                }
                parts = new List<AggregateElement>();
                components.Add(root, parts);
            }
            if (parts.Count == MaximumElementsPerBody)
            {
                status = AggregateStatus.CapacityExceeded;
                return false;
            }
            parts.Add(ordered[i]);
        }
        List<int> roots = new(components.Keys);
        roots.Sort();
        AggregateDefinition[] result = new AggregateDefinition[roots.Count];
        for (int i = 0; i < roots.Count; i++)
        {
            int root = roots[i];
            AggregateElement[] parts = components[root].ToArray();
            List<AggregateConnection> links = new();
            foreach (AggregateConnection edge in edges)
                if (Find(parents, indices[edge.First]) == root) links.Add(edge);
            AggregateMassProperties properties = Calculate(parts);
            if (!properties.IsValid)
            {
                status = AggregateStatus.NumericalFailure;
                return false;
            }
            result[i] = new(parts[0].Id, 1, properties, parts, links.ToArray());
        }
        bodies = result;
        status = AggregateStatus.Ready;
        return true;
    }

    private static bool Valid(AggregateElement part) => part.Id != 0 && double.IsFinite(part.Mass) && part.Mass >= 1e-3 && part.Mass <= 1e9 &&
        AggregateMath.IsFinite(part.LocalCenter) && Math.Abs(part.LocalCenter.X) <= 1024 && Math.Abs(part.LocalCenter.Y) <= 1024 && Math.Abs(part.LocalCenter.Z) <= 1024 &&
        AggregateMath.IsFinite(part.Size) && part.Size.X >= .01 && part.Size.X <= 100 && part.Size.Y >= .01 && part.Size.Y <= 100 && part.Size.Z >= .01 && part.Size.Z <= 100 && part.Orientation.IsUnit;

    private static int Find(int[] parents, int index)
    {
        while (parents[index] != index)
        {
            parents[index] = parents[parents[index]];
            index = parents[index];
        }
        return index;
    }

    private static AggregateMassProperties Calculate(ReadOnlySpan<AggregateElement> parts)
    {
        CompensatedSum mass = default, cx = default, cy = default, cz = default;
        foreach (AggregateElement part in parts)
        {
            mass.Add(part.Mass);
            cx.Add(part.Mass * part.LocalCenter.X);
            cy.Add(part.Mass * part.LocalCenter.Y);
            cz.Add(part.Mass * part.LocalCenter.Z);
        }
        PlanetVector center = new(cx.Value / mass.Value, cy.Value / mass.Value, cz.Value / mass.Value);
        CompensatedSum xx = default, yy = default, zz = default, xy = default, xz = default, yz = default;
        foreach (AggregateElement part in parts)
        {
            PlanetVector size = part.Size;
            double factor = part.Mass / 12;
            AggregateTensor tensor = AggregateTensor.Diagonal(factor * (size.Y * size.Y + size.Z * size.Z),
                factor * (size.X * size.X + size.Z * size.Z), factor * (size.X * size.X + size.Y * size.Y)).Rotate(part.Orientation);
            PlanetVector r = AggregateMath.Subtract(part.LocalCenter, center);
            xx.Add(tensor.XX + part.Mass * (r.Y * r.Y + r.Z * r.Z));
            yy.Add(tensor.YY + part.Mass * (r.X * r.X + r.Z * r.Z));
            zz.Add(tensor.ZZ + part.Mass * (r.X * r.X + r.Y * r.Y));
            xy.Add(tensor.XY - part.Mass * r.X * r.Y);
            xz.Add(tensor.XZ - part.Mass * r.X * r.Z);
            yz.Add(tensor.YZ - part.Mass * r.Y * r.Z);
        }
        return new(mass.Value, center, new(xx.Value, yy.Value, zz.Value, xy.Value, xz.Value, yz.Value));
    }

    private struct CompensatedSum
    {
        private double sum;
        private double correction;
        internal readonly double Value => sum + correction;
        internal void Add(double value)
        {
            double next = sum + value;
            correction += Math.Abs(sum) >= Math.Abs(value) ? (sum - next) + value : (value - next) + sum;
            sum = next;
        }
    }
}
