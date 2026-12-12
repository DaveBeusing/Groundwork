namespace Groundwork.Voxels;

/// <summary>Original, already inspected feature. This is a response proposal, never movement evidence.</summary>
internal readonly record struct VolumeContactProposal(CollisionVector Normal, int Mesh, int Triangle,
    double Distance, bool IsTransition);

/// <summary>Caller-stack sidecar for one ordinary returned contact fraction. No terrain references escape.</summary>
internal ref struct VolumeCollisionContactManifold
{
    internal const int Capacity = 8;
    private readonly Span<VolumeContactProposal> _storage;
    private Guid _nonce;
    private VolumePublicationInfo _terrain;
    private VolumeCapsule _body;
    private PlanetVector _displacement;
    private VolumeQueryLimits _limits;
    private double _fraction;
    internal bool Enabled => !_storage.IsEmpty;
    internal bool Available { get; private set; }
    internal int Count { get; private set; }
    internal int Dropped { get; private set; }
    internal bool Truncated { get; private set; }

    internal VolumeCollisionContactManifold(Span<VolumeContactProposal> storage)
    {
        if(storage.Length>Capacity) throw new ArgumentOutOfRangeException(nameof(storage));
        this=default; _storage=storage;
    }
    internal void Bind(Guid nonce,VolumePublicationInfo terrain,VolumeCapsule body,PlanetVector displacement,VolumeQueryLimits limits)
    {
        Available=false; Count=Dropped=0; Truncated=false;
        _nonce=nonce; _terrain=terrain; _body=body; _displacement=displacement; _limits=limits;
    }
    internal void BeginIteration(double fraction)
    { Available=false; Count=Dropped=0; Truncated=false; _fraction=fraction; }
    internal void Invalidate() { Available=false; Count=0; }
    internal bool Wants(double distance,double radius,double skin,double speed,double fraction)
    {
        if(!Enabled || !double.IsFinite(distance) || distance<radius-skin) return false;
        if(distance<=radius+skin) return true;
        double advance=(distance-radius-skin)/speed;
        return double.IsFinite(advance) && advance<=1e-12 && fraction+advance<=1;
    }
    internal void Consider(VolumeContactProposal proposal)
    {
        var n=proposal.Normal; double length=n.Length;
        if(!n.Finite || !double.IsFinite(length) || Math.Abs(length-1)>1e-10) { Dropped++; return; }
        for(int i=0;i<Count;i++)
            if(SameDirection(_storage[i].Normal,n)) { Dropped++; return; }
        if(Count==_storage.Length) { Dropped++; Truncated=true; return; }
        _storage[Count++]=proposal;
    }
    internal void Confirm(double fraction)
    { Available=Enabled && _nonce!=Guid.Empty && Bits(_fraction)==Bits(fraction); }
    internal bool Matches(Guid nonce,VolumePublicationInfo terrain,VolumeCapsule body,PlanetVector displacement,
        VolumeQueryLimits limits,double fraction) => Available && nonce==_nonce && terrain==_terrain &&
        Same(terrain.View.Frame.Origin,_terrain.View.Frame.Origin) && Same(body.A,_body.A) && Same(body.B,_body.B) &&
        Bits(body.Radius)==Bits(_body.Radius) && Same(displacement,_displacement) && limits==_limits && Bits(fraction)==Bits(_fraction);
    internal VolumeContactProposal Get(int index)
    {
        if(!Available || (uint)index>=(uint)Count) throw new ArgumentOutOfRangeException(nameof(index));
        return _storage[index];
    }
    // Approximate dedup only selects/discards original proposals. It never creates an
    // averaged normal, claims completeness or changes any collision/contact threshold.
    internal static bool SameDirection(CollisionVector a,CollisionVector b) => CollisionVector.Dot(a,b)>=1-1e-8;
    private static long Bits(double value)=>BitConverter.DoubleToInt64Bits(value);
    private static bool Same(PlanetVector a,PlanetVector b)=>Bits(a.X)==Bits(b.X)&&Bits(a.Y)==Bits(b.Y)&&Bits(a.Z)==Bits(b.Z);
}
