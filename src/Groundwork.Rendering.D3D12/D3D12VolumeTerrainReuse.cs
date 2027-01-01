using System.Numerics;
using System.Runtime.InteropServices;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12;

/// <summary>What one volume generation cost to prepare. A full build packs and uploads the sum of all parts.</summary>
/// <param name="Generation">The generation whose private geometry became ready.</param>
/// <param name="PackedTriangles">Near triangles converted from the volume meshes.</param>
/// <param name="CopiedTriangles">Near triangles that took color, normal and mapping from the installed generation.</param>
/// <param name="SharedTriangles">Near triangles drawn from the installed generation's buffer without touching a vertex.</param>
/// <param name="UploadedBytes">Bytes written to a new native buffer.</param>
/// <param name="SavedBytes">Bytes that a full build would have written in addition.</param>
public readonly record struct D3D12VolumeTerrainPreparation(ulong Generation, int PackedTriangles, int CopiedTriangles,
    int SharedTriangles, long UploadedBytes, long SavedBytes);

public sealed partial class D3D12Renderer
{
    // A shorter unchanged run costs more as a separate draw than as a few packed vertices.
    private const int MinimumVolumeRunTriangles = 256;
    // Every edit cuts a few runs. A full build joins them again before the draws or the unused triangles add up.
    internal const int MaximumVolumeSlices = 48;
    internal const int MaximumVolumeSources = 16;

    // Follows _volumeInstalled. The packed arrays stay within the packing charge that the installed generation holds.
    private VolumeTerrainPack? _volumeInstalledPack;
    private readonly GroundCoverBuilder _groundCovers = new();
    private D3D12VolumeTerrainPreparation _volumePreparation;

    /// <summary>Reads the preparation work of the latest generation that became ready.</summary>
    public bool TryReadVolumeTerrainPreparation(out D3D12VolumeTerrainPreparation preparation)
    {
        lock (_volumeGate)
            preparation = _volumePreparation;
        return preparation.Generation != 0;
    }

    /// <summary>The upper bound of one native buffer. All meshes that one generation adds lie in the same buffer.</summary>
    internal sealed record VolumeBuffer(long Bytes);

    /// <summary>Whole triangles of a packed mesh, drawn in place.</summary>
    /// <param name="Batch">The batch of a full build that holds these triangles. No slice crosses a batch.</param>
    internal readonly record struct VolumeSlice(RenderMesh Mesh, VolumeBuffer Buffer, int First, int Count, int Batch);

    /// <summary>The immutable packed geometry of one generation, in the triangle order of a full build.</summary>
    internal sealed class VolumeTerrainPack
    {
        /// <summary>Every mesh with at least one drawn slice, each once.</summary>
        internal required RenderMeshInstance[] Sources { get; init; }
        /// <summary>Stands for this pack in frame admission. The render owner draws the already prepared slices.</summary>
        internal RenderMeshRegion Region => field ??= new(Sources.AsSpan(0, Math.Min(Sources.Length, RenderMeshRegion.MaximumInstanceCount)));
        /// <summary>The draws in order. Near slices come first.</summary>
        internal required VolumeSlice[] Slices { get; init; }
        internal required int NearSlices { get; init; }
        internal required PlanetVector Origin { get; init; }
        internal required PlanetVolumeMesh[] Meshes { get; init; }
        internal required PlanetVolumeMesh? Sheet { get; init; }
        internal required int PackedTriangles { get; init; }
        internal int CopiedTriangles { get; init; }
        internal int SharedTriangles { get; init; }
        /// <summary>How high the drawn ground is sure to reach. Null unless hidden props are skipped.</summary>
        internal GroundCoverSource? Cover { get; private set; }

        /// <summary>Starts to measure the cover. The native upload usually takes longer, and the caller does not wait.</summary>
        internal void AddCover(in VolumePublicationInfo window, double cellSize, GroundCoverBuilder builder)
        {
            var low = window.Minimum.Vertex(0, 0, 0);
            var minimum = new Vector3((float)(low.X * cellSize - Origin.X), (float)(low.Y * cellSize - Origin.Y), (float)(low.Z * cellSize - Origin.Z));
            var parts = Array.ConvertAll(Slices, static slice => new GroundCover.Part(slice.Mesh, slice.First, slice.Count));
            var maximum = minimum + new Vector3((float)(window.Width * PlanetDescriptor.BrickEdge * cellSize));
            var (near, origin) = (NearSlices, new PropPoint(Origin.X, Origin.Y, Origin.Z));
            Cover = new(builder, previous => GroundCover.Create(parts.AsSpan(0, near), parts.AsSpan(near), origin, minimum, maximum, previous));
            _ = Cover.Read();
        }

        /// <summary>The cells for the bounced light, without the distant sheet.</summary>
        internal BouncedLightSurface? BouncedSurface { get; private set; }

        /// <param name="previous">The installed pack, which can hold the same triangles.</param>
        internal void AddBouncedSurface(VolumeTerrainPack? previous)
        {
            if (previous?.BouncedSurface is { } same && PackedTriangles == 0 && previous.Origin == Origin && SharedTriangles != 0 &&
                previous.Slices.AsSpan(0, previous.NearSlices).SequenceEqual(Slices.AsSpan(0, NearSlices)))
            {
                BouncedSurface = same;
                return;
            }
            var parts = new BouncedLightSurface.Part[NearSlices];
            for (var index = 0; index < parts.Length; index++)
                parts[index] = new(Slices[index].Mesh, Slices[index].First, Slices[index].Count);
            BouncedSurface = BouncedLightSurface.TryCreate(parts, (Origin.X, Origin.Y, Origin.Z), GpuDevice.BouncedSurfaceBytes);
        }
        internal bool Appearance => !Slices[0].Mesh.TerrainAppearance.IsEmpty;
    }

    /// <summary>Triangles of the new window, in packing order. Old is their place in the previous window, or -1.</summary>
    private readonly record struct VolumeRun(int First, int Count, int Old);

    /// <summary>The triangles of a new window that the previous pack already holds.</summary>
    private sealed class VolumeTerrainDiff
    {
        private readonly VolumeRun[] _runs;
        private readonly int[] _oldSlices;

        private VolumeTerrainDiff(VolumeTerrainPack previous, VolumeRun[] runs)
        {
            Previous = previous;
            _runs = runs;
            _oldSlices = new int[previous.NearSlices + 1];
            for (var slice = 0; slice < previous.NearSlices; slice++)
                _oldSlices[slice + 1] = _oldSlices[slice] + previous.Slices[slice].Count;
            foreach (var run in runs)
                Known += run.Old >= 0 ? run.Count : 0;
        }

        internal VolumeTerrainPack Previous { get; }
        internal ReadOnlySpan<VolumeRun> Runs => _runs;
        internal int Known { get; }

        /// <summary>Compares the meshes at equal origins. An edit leaves the triangles before and behind its cells unchanged.</summary>
        internal static VolumeTerrainDiff? TryCreate(PlanetVolumeMesh[] meshes, VolumeTerrainPack? previous)
        {
            if (previous is null || meshes.Length == 0 || previous.Meshes.Length == 0 ||
                previous.Meshes[0].Descriptor != meshes[0].Descriptor)
                return null;
            var known = new Dictionary<LatticeCoordinate, (int Mesh, int First)>(previous.Meshes.Length);
            var first = 0;
            for (var index = 0; index < previous.Meshes.Length; index++)
            {
                known[previous.Meshes[index].Origin] = (index, first);
                first += previous.Meshes[index].Triangles.Length;
            }

            List<VolumeRun> runs = [];
            first = 0;
            foreach (var mesh in meshes)
            {
                var triangles = mesh.Triangles;
                if (known.TryGetValue(mesh.Origin, out var place))
                {
                    var (head, tail) = Unchanged(triangles, previous.Meshes[place.Mesh].Triangles);
                    Add(first, head, place.First);
                    Add(first + head, triangles.Length - head - tail, -1);
                    Add(first + triangles.Length - tail, tail,
                        place.First + previous.Meshes[place.Mesh].Triangles.Length - tail);
                }
                else
                {
                    Add(first, triangles.Length, -1);
                }
                first += triangles.Length;
            }
            var diff = new VolumeTerrainDiff(previous, [.. runs]);
            return diff.Known == 0 ? null : diff;

            void Add(int start, int count, int old)
            {
                if (count == 0)
                    return;
                if (runs.Count != 0 && runs[^1] is var last && (old < 0 ? last.Old < 0 : last.Old >= 0 && last.Old + last.Count == old))
                    runs[^1] = last with { Count = last.Count + count };
                else
                    runs.Add(new(start, count, old));
            }
        }

        private static (int Head, int Tail) Unchanged(ReadOnlySpan<VolumeTriangle> triangles, ReadOnlySpan<VolumeTriangle> previous)
        {
            // An unchanged mesh normally shares its triangles, or was rebuilt to the same bytes.
            if (triangles == previous || MemoryMarshal.AsBytes(triangles).SequenceEqual(MemoryMarshal.AsBytes(previous)))
                return (triangles.Length, 0);
            var limit = Math.Min(triangles.Length, previous.Length);
            var head = 0;
            while (head < limit && Same(triangles[head], previous[head]))
                head++;
            var tail = 0;
            while (tail < limit - head && Same(triangles[^(tail + 1)], previous[^(tail + 1)]))
                tail++;
            return (Keep(head, triangles.Length), Keep(tail, triangles.Length));

            static int Keep(int count, int all) => count == all || count >= MinimumVolumeRunTriangles ? count : 0;
        }

        // Compares bits, because equal values can differ in the sign of a zero and in padding.
        private static bool Same(in VolumeTriangle a, in VolumeTriangle b) =>
            Same(a.A, b.A) && Same(a.B, b.B) && Same(a.C, b.C);

        private static bool Same(in VolumeVertex a, in VolumeVertex b) => a.Material == b.Material &&
            Same(a.Position.X, b.Position.X) && Same(a.Position.Y, b.Position.Y) && Same(a.Position.Z, b.Position.Z) &&
            Same(a.Normal.X, b.Normal.X) && Same(a.Normal.Y, b.Normal.Y) && Same(a.Normal.Z, b.Normal.Z);

        private static bool Same(float a, float b) => BitConverter.SingleToInt32Bits(a) == BitConverter.SingleToInt32Bits(b);

        /// <summary>Finds the packed source of one new triangle. The cursor makes a forward walk cheap.</summary>
        internal bool TryFind(int triangle, ref int cursor, out RenderMesh mesh, out int source)
        {
            while (triangle >= _runs[cursor].First + _runs[cursor].Count)
                cursor++;
            mesh = null!;
            source = 0;
            var run = _runs[cursor];
            if (run.Old < 0)
                return false;
            var old = run.Old + triangle - run.First;
            var index = OldSlice(old);
            var slice = Previous.Slices[index];
            mesh = slice.Mesh;
            source = slice.First + old - _oldSlices[index];
            return true;
        }

        private int OldSlice(int old)
        {
            var found = Array.BinarySearch(_oldSlices, old);
            // Slices are never empty, so an exact hit is the start of its own slice.
            return found >= 0 ? found : ~found - 1;
        }

        /// <summary>Lists the draws of the new window. Triangles without a source lie in order in the added mesh.</summary>
        internal void AddSlices(List<VolumeSlice> slices, RenderMesh? added, VolumeBuffer buffer)
        {
            var next = 0;
            foreach (var run in _runs)
            {
                for (var done = 0; done < run.Count;)
                {
                    var triangle = run.First + done;
                    var batch = triangle / VolumeTrianglesPerMesh;
                    var count = Math.Min(run.Count - done, (batch + 1) * VolumeTrianglesPerMesh - triangle);
                    if (run.Old < 0)
                    {
                        slices.Add(new(added!, buffer, next, count, batch));
                        next += count;
                    }
                    else
                    {
                        var old = run.Old + done;
                        var index = OldSlice(old);
                        var slice = Previous.Slices[index];
                        count = Math.Min(count, _oldSlices[index + 1] - old);
                        slices.Add(slice with { First = slice.First + old - _oldSlices[index], Count = count, Batch = batch });
                    }
                    done += count;
                }
            }
        }

        // The color policy is fixed for a renderer. One vertex per run still notices a policy that refuses or changes,
        // so a color taken from the previous pack never hides either.
        internal bool KeepsColors(PlanetVolumeMesh[] meshes, VolumeTerrainSurfaceEvaluator evaluator)
        {
            int cursor = 0, mesh = 0, first = 0;
            foreach (var run in _runs)
            {
                if (run.Old < 0)
                    continue;
                while (run.First >= first + meshes[mesh].Triangles.Length)
                    first += meshes[mesh++].Triangles.Length;
                var vertex = meshes[mesh].Triangles[run.First - first].A;
                _ = TryFind(run.First, ref cursor, out var packed, out var source);
                if (EvaluateVolumeColor(evaluator, VolumePosition(meshes[mesh], vertex), vertex.Normal, vertex.Material) != packed.Colors[source * 3])
                    return false;
            }
            return true;
        }
    }

    /// <summary>Packs the window and takes over what the installed generation already holds.</summary>
    /// <param name="previous">The installed pack, or null for a full build. Both draw the same vertices in the same order.</param>
    internal static VolumeTerrainPack? PackVolumeTerrainReusing(ReadOnlySpan<PlanetVolumeMesh> source, PlanetVolumeMesh? distant,
        PlanetLocalFrame origin, long nativeLimit, long packingBytes, VolumeTerrainSurfaceEvaluator? colorEvaluator,
        out bool colorRejected, out bool distantIncluded, bool includeTerrainAppearance, VolumeTerrainPack? previous)
    {
        var meshes = source.ToArray();
        long total = 0;
        foreach (var mesh in meshes)
            total += mesh.Triangles.Length;
        var appearance = includeTerrainAppearance;
        VolumeTerrainDiff? diff = null;
        if (previous is not null && total is > 0 and <= MaximumVolumeTriangles &&
            FitsVolumePacking((int)total, nativeLimit, packingBytes, ref appearance) && previous.Appearance == appearance)
        {
            diff = VolumeTerrainDiff.TryCreate(meshes, previous);
            if (diff is not null && colorEvaluator is not null && !diff.KeepsColors(meshes, colorEvaluator))
                diff = null;
            if (diff is not null && TryPackChanges(meshes, (int)total, distant, origin, nativeLimit, packingBytes, colorEvaluator,
                appearance, diff, out colorRejected) is { } changed)
            {
                distantIncluded = distant is not null;
                return changed;
            }
        }

        var region = PackVolumeTerrainWithDistant(meshes, distant, origin, nativeLimit, packingBytes, colorEvaluator,
            out colorRejected, out distantIncluded, includeTerrainAppearance, diff);
        if (region is null)
            return null;
        var buffer = new VolumeBuffer(BufferBytes(region));
        var slices = new List<VolumeSlice>(region.Instances.Length);
        long near = 0;
        var nearSlices = 0;
        foreach (var instance in region.Instances)
        {
            var count = instance.Mesh.Positions.Length / 3;
            slices.Add(new(instance.Mesh, buffer, 0, count, slices.Count));
            if (near < total)
                nearSlices++;
            near += count;
        }
        var copied = diff?.Known ?? 0;
        return new()
        {
            Sources = region.Instances.ToArray(),
            Slices = [.. slices],
            NearSlices = nearSlices,
            Origin = origin.Origin,
            Meshes = total == 0 ? [] : meshes,
            Sheet = distantIncluded ? distant : null,
            PackedTriangles = (int)total - copied,
            CopiedTriangles = copied,
        };
    }

    /// <summary>Packs only the changed triangles. Returns null when a full build must take over.</summary>
    private static VolumeTerrainPack? TryPackChanges(PlanetVolumeMesh[] meshes, int total, PlanetVolumeMesh? distant,
        PlanetLocalFrame origin, long nativeLimit, long packingBytes, VolumeTerrainSurfaceEvaluator? colorEvaluator, bool appearance,
        VolumeTerrainDiff diff, out bool colorRejected)
    {
        colorRejected = false;
        var previous = diff.Previous;
        var changed = total - diff.Known;
        // Another origin rounds differently, so its positions cannot be drawn from the previous buffer.
        if (previous.Origin != origin.Origin || changed > VolumeTrianglesPerMesh || changed > total / 2 ||
            distant is null != previous.Sheet is null)
            return null;
        // The sheet lies outside the near window, so an edit leaves it unchanged.
        if (distant is not null && (previous.Sheet!.Descriptor != distant.Descriptor || previous.Sheet.Origin != distant.Origin ||
            previous.Sheet.Triangles != distant.Triangles &&
                !MemoryMarshal.AsBytes(previous.Sheet.Triangles).SequenceEqual(MemoryMarshal.AsBytes(distant.Triangles)) ||
            !FitsDistantTerrain(total, distant.Triangles.Length, nativeLimit, packingBytes, appearance)))
            return null;

        VolumeBatch? added = changed == 0 ? null : new VolumeBatch(changed * 3, appearance);
        var buffer = new VolumeBuffer(changed == 0 ? 0 : BufferBytes(changed, appearance));
        if (added is { } batch)
        {
            var next = 0;
            int mesh = 0, first = 0;
            foreach (var run in diff.Runs)
            {
                if (run.Old >= 0)
                    continue;
                for (var triangle = run.First; triangle < run.First + run.Count; triangle++)
                {
                    while (triangle >= first + meshes[mesh].Triangles.Length)
                        first += meshes[mesh++].Triangles.Length;
                    if (!WriteVolumeTriangle(meshes[mesh], meshes[mesh].Triangles[triangle - first], batch, next, origin, colorEvaluator))
                    {
                        // The full build meets the same refusal and reports it.
                        return null;
                    }
                    next += 3;
                }
            }
        }

        List<VolumeSlice> slices = [];
        diff.AddSlices(slices, added?.ToMesh(), buffer);
        var nearSlices = slices.Count;
        var batches = (total + VolumeTrianglesPerMesh - 1) / VolumeTrianglesPerMesh;
        var sheet = previous.Slices.AsSpan(previous.NearSlices);
        for (var index = 0; index < sheet.Length; index++)
            slices.Add(sheet[index] with { Batch = batches + index });
        if (slices.Count > MaximumVolumeSlices)
            return null;

        // Unused triangles of a kept buffer still count against every limit.
        var sources = slices.Select(static slice => slice.Mesh).Distinct().ToArray();
        var held = sources.Sum(static mesh => (long)mesh.Positions.Length);
        var live = 3L * (total + (distant?.Triangles.Length ?? 0));
        var extra = appearance ? TerrainAppearanceVertex.SizeInBytes : 0;
        if (sources.Length > MaximumVolumeSources || held > live + live / 2 ||
            (held + Math.Min(held, RenderMesh.MaximumVertexCount)) * (VolumePackingBytes + extra) > packingBytes ||
            slices.Select(static slice => slice.Buffer).Distinct(ReferenceEqualityComparer.Instance).Cast<VolumeBuffer>()
                .Sum(static held => held.Bytes) > nativeLimit)
            return null;

        return new()
        {
            Sources = Array.ConvertAll(sources, static mesh => new RenderMeshInstance(mesh, default)),
            Slices = [.. slices],
            NearSlices = nearSlices,
            Origin = previous.Origin,
            Meshes = meshes,
            Sheet = distant,
            PackedTriangles = changed,
            SharedTriangles = diff.Known,
        };
    }

    // The same decision as packing the sheet after or beside the near terrain.
    private static bool FitsDistantTerrain(int near, int sheet, long nativeLimit, long packingBytes, bool appearance)
    {
        var batches = (near + VolumeTrianglesPerMesh - 1) / VolumeTrianglesPerMesh + (sheet + VolumeTrianglesPerMesh - 1) / VolumeTrianglesPerMesh;
        var extra = appearance ? TerrainAppearanceVertex.SizeInBytes : 0;
        var kept = appearance;
        return batches <= RenderMeshRegion.MaximumInstanceCount && FitsVolumeGeometry(near + sheet, nativeLimit, extra) &&
            FitsVolumePacking(sheet, nativeLimit, packingBytes - near * 3L * (VolumePackingBytes + extra), ref kept) && kept == appearance;
    }

    private static long BufferBytes(RenderMeshRegion region)
    {
        long bytes = 0;
        foreach (var instance in region.Instances)
            bytes += BufferPayload(instance.Mesh.Positions.Length / 3, !instance.Mesh.TerrainAppearance.IsEmpty);
        return (bytes + 65535) & ~65535L;
    }

    private static long BufferBytes(int triangles, bool appearance) => (BufferPayload(triangles, appearance) + 65535) & ~65535L;

    // Three sky vertices and their indices may follow each mesh.
    private static long BufferPayload(int triangles, bool appearance) =>
        (triangles + 1) * 3L * (20 + sizeof(uint) + (appearance ? TerrainAppearanceVertex.SizeInBytes : 0));
}
