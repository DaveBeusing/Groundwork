namespace Groundwork.Voxels;

public sealed partial class LooseBodyFleet
{
    private readonly VolumePhysicsMeshRegion[] _regions = new VolumePhysicsMeshRegion[VolumePhysicsRead.MaximumMeshRegions];
    private readonly VolumePhysicsMeshRegion[] _nextRegions = new VolumePhysicsMeshRegion[VolumePhysicsRead.MaximumMeshRegions];
    private readonly VolumePhysicsMeshRegion[] _changed = new VolumePhysicsMeshRegion[2 * VolumePhysicsRead.MaximumMeshRegions];
    // Fixed canonical support intervals sorted by MinX. The index never stores render-origin coordinates.
    private readonly Footprint[] _footprints = new Footprint[Capacity], _nextFootprints = new Footprint[Capacity];
    private int _regionCount, _nextRegionCount, _footprintCount, _nextFootprintCount;
    private bool _regionsComplete, _nextRegionsComplete, _nextFootprintsUnchanged;
    private double _indexCellSize, _nextIndexCellSize;
    private ulong _indexBuildCount, _nextIndexBuildCount;
    private readonly record struct Footprint(int Slot, PlanetVector Minimum, PlanetVector Maximum);

    private void StageTerrainChanges(scoped VolumePhysicsRead read)
    {
#if WP18_COLLISION_WORK_DIAGNOSTIC
        WakeAllocationTrace?.Mark(LooseBodyWakeAllocationMark.BeforeMeshCopy);
#endif
        var copy = read.CopyMeshRegions(_nextRegions);
#if WP18_COLLISION_WORK_DIAGNOSTIC
        WakeAllocationTrace?.Mark(LooseBodyWakeAllocationMark.AfterMeshCopy);
        WakeAllocationTrace?.Mark(LooseBodyWakeAllocationMark.BeforeMetadataComparisons);
#endif
        _nextRegionCount = copy.Count;
        _nextRegionsComplete = copy.Status == VolumeQueryStatus.Clear && copy.Terrain == read.Terrain;
        for (int i = 0; i < Capacity; i++)
            if (_proposal[i].Wake) _proposal[i].RequiredRevision = read.Terrain.TerrainRevision;
        if (_publication.Sequence == 0) return;
        if (!_regionsComplete || !_nextRegionsComplete)
        {
            for (int i = 0; i < Capacity; i++) Touch(i, read.Terrain.TerrainRevision);
#if WP18_COLLISION_WORK_DIAGNOSTIC
            WakeAllocationTrace?.Mark(LooseBodyWakeAllocationMark.AfterTouchWork);
#endif
            return;
        }
        if (_terrain == read.Terrain) return;
        int changed = 0;
        for (int i = 0; i < _regionCount; i++)
            if (!Contains(_regions[i], _nextRegions, _nextRegionCount)) _changed[changed++] = _regions[i];
#if WP18_COLLISION_WORK_DIAGNOSTIC
        WakeAllocationTrace?.Mark(LooseBodyWakeAllocationMark.AfterFirstContains);
#endif
        for (int i = 0; i < _nextRegionCount; i++)
            if (!Contains(_nextRegions[i], _regions, _regionCount) && !Contains(_nextRegions[i], _changed, changed)) _changed[changed++] = _nextRegions[i];
#if WP18_COLLISION_WORK_DIAGNOSTIC
        WakeAllocationTrace?.Mark(LooseBodyWakeAllocationMark.AfterSecondContains);
#endif
        for (int region = 0; region < changed; region++)
        {
            var r = _changed[region];
            // Upper bound eliminates all intervals beginning beyond this changed geometry.
            int low = 0, high = _footprintCount;
            while (low < high)
            {
                int middle = low + (high - low) / 2;
                if (_footprints[middle].Minimum.X <= r.Maximum.X) low = middle + 1; else high = middle;
            }
            for (int i = 0; i < low; i++)
            {
                var f = _footprints[i];
                if (f.Maximum.X >= r.Minimum.X && f.Minimum.Y <= r.Maximum.Y && f.Maximum.Y >= r.Minimum.Y &&
                    f.Minimum.Z <= r.Maximum.Z && f.Maximum.Z >= r.Minimum.Z) Touch(f.Slot, read.Terrain.TerrainRevision);
            }
        }
#if WP18_COLLISION_WORK_DIAGNOSTIC
        WakeAllocationTrace?.Mark(LooseBodyWakeAllocationMark.AfterTouchWork);
#endif
    }
    private void Touch(int slot, ulong revision)
    {
        ref var e = ref _proposal[slot];
        if (!e.Used || !e.State.Sleeping) return;
        e.Wake = true;
        e.RequiredRevision = revision;
    }
    private void BuildProposalIndex(double cellSize)
    {
        _nextIndexCellSize = cellSize;
        _nextIndexBuildCount = _indexBuildCount;
        bool unchanged = cellSize == _indexCellSize;
        for (int i = 0; i < Capacity && unchanged; i++)
        {
            var before = _committed[i]; var after = _proposal[i];
            bool wasSleeping = before.Used && before.State.Sleeping;
            bool isSleeping = after.Used && after.State.Sleeping;
            unchanged = wasSleeping == isSleeping && (!wasSleeping ||
                before.Id == after.Id && before.State.Position == after.State.Position && before.Settings.Radius == after.Settings.Radius);
        }
        if (unchanged)
        {
            _nextFootprintsUnchanged = true;
            _nextFootprintCount = _footprintCount;
            return;
        }
        _nextFootprintsUnchanged = false;
        if (_nextIndexBuildCount != ulong.MaxValue) _nextIndexBuildCount++;
        _nextFootprintCount = 0;
        for (int i = 0; i < Capacity; i++)
        {
            var e = _proposal[i];
            if (!e.Used || !e.State.Sleeping) continue;
            var p = e.State.Position;
            // Body and radial support, with two canonical collision cells of halo.
            double halo = e.Settings.Radius + 2 * cellSize;
            _nextFootprints[_nextFootprintCount++] = new(i, new(p.X - halo, p.Y - halo, p.Z - halo), new(p.X + halo, p.Y + halo, p.Z + halo));
        }
        // In-place heapsort: O(n log n), fixed memory, deterministic ID tie order.
        for (int i = _nextFootprintCount / 2 - 1; i >= 0; i--) Sift(i, _nextFootprintCount);
        for (int end = _nextFootprintCount - 1; end > 0; end--)
        {
            (_nextFootprints[0], _nextFootprints[end]) = (_nextFootprints[end], _nextFootprints[0]);
            Sift(0, end);
        }
    }
    private void Sift(int root, int count)
    {
        while (root * 2 + 1 < count)
        {
            int child = root * 2 + 1;
            if (child + 1 < count && Compare(_nextFootprints[child], _nextFootprints[child + 1]) < 0) child++;
            if (Compare(_nextFootprints[root], _nextFootprints[child]) >= 0) return;
            (_nextFootprints[root], _nextFootprints[child]) = (_nextFootprints[child], _nextFootprints[root]);
            root = child;
        }
    }
    private static int Compare(Footprint a, Footprint b)
    {
        int order = a.Minimum.X.CompareTo(b.Minimum.X);
        return order == 0 ? a.Slot.CompareTo(b.Slot) : order;
    }
    private void CommitTerrainChanges()
    {
        Array.Copy(_nextRegions, _regions, _nextRegionCount);
        if (!_nextFootprintsUnchanged) Array.Copy(_nextFootprints, _footprints, _nextFootprintCount);
        _regionCount = _nextRegionCount;
        _footprintCount = _nextFootprintCount;
        _regionsComplete = _nextRegionsComplete;
        _indexCellSize = _nextIndexCellSize;
        _indexBuildCount = _nextIndexBuildCount;
    }
    private static bool Contains(VolumePhysicsMeshRegion region, VolumePhysicsMeshRegion[] others, int count)
    {
        for (int i = 0; i < count; i++) if (RegionValuesEqual(in others[i], in region)) return true;
        return false;
    }
    // Preserve record value semantics without initializing nested default equality comparers on this hot path.
    internal static bool RegionValuesEqual(in VolumePhysicsMeshRegion a, in VolumePhysicsMeshRegion b) =>
        a.Origin.X == b.Origin.X && a.Origin.Y == b.Origin.Y && a.Origin.Z == b.Origin.Z &&
        a.LodMask == b.LodMask &&
        a.Minimum.X.Equals(b.Minimum.X) && a.Minimum.Y.Equals(b.Minimum.Y) && a.Minimum.Z.Equals(b.Minimum.Z) &&
        a.Maximum.X.Equals(b.Maximum.X) && a.Maximum.Y.Equals(b.Maximum.Y) && a.Maximum.Z.Equals(b.Maximum.Z) &&
        a.TriangleCount == b.TriangleCount &&
        a.Fingerprint.A == b.Fingerprint.A && a.Fingerprint.B == b.Fingerprint.B &&
        a.Fingerprint.C == b.Fingerprint.C && a.Fingerprint.D == b.Fingerprint.D;
}

