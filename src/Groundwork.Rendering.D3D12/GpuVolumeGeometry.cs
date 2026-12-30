using System.Numerics;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    /// <summary>One native mesh buffer that successive volume geometries can share.</summary>
    /// <remarks>Only the render owner changes the reference count. The buffer is written once, before its first draw,
    /// and lives until the last geometry that draws from it has retired.</remarks>
    internal sealed class MeshBuffer(ID3D12Resource* resource, long allocationBytes, int width)
    {
        internal ID3D12Resource* Resource { get; } = resource;
        internal ulong Address { get; } = resource->GetGPUVirtualAddress();
        internal long AllocationBytes { get; } = allocationBytes;
        internal int Width { get; } = width;
        internal int References { get; set; } = 1;
    }

    /// <summary>A complete packed mesh inside a buffer.</summary>
    internal sealed record MeshSource(RenderMesh Mesh, PackedMesh Packed, MeshBuffer Buffer);

    /// <summary>Uploads the meshes of the pack that the active geometry does not hold, and draws the others in place.</summary>
    /// <remarks>The limit covers every buffer in full, shared or not, because this geometry can outlive the active one.
    /// A mesh whose buffer is already gone is uploaded again, so the result never depends on what was shared.</remarks>
    internal MeshGeometry PrepareVolumeGeometry(D3D12Renderer.VolumeTerrainPack pack, long nativeLimit,
        GpuVolumePreparationProbe preparation = default)
    {
        var meshes = pack.Sources;
        var sources = new MeshSource?[meshes.Length];
        List<RenderMeshInstance> missing = [];
        List<MeshBuffer> buffers = [];
        for (var index = 0; index < meshes.Length; index++)
        {
            sources[index] = ActiveMeshGeometry?.FindSource(meshes[index].Mesh);
            if (sources[index] is not { } source)
                missing.Add(meshes[index]);
            else if (!buffers.Contains(source.Buffer))
                buffers.Add(source.Buffer);
        }
        if (buffers.Count == 0 && pack.SharedTriangles == 0)
        {
            var complete = PrepareMeshGeometry(meshes, nativeLimit, preparation: preparation);
            complete.ShareSources(meshes);
            return complete;
        }

        long held = 0;
        foreach (var buffer in buffers)
            held += buffer.AllocationBytes;
        if (LiveMeshBuffers >= 2)
            throw new InvalidOperationException("The active and private mesh buffers already occupy both geometry slots.");
        if (held > nativeLimit)
            throw new InvalidOperationException("The prepared mesh exceeds the native geometry budget.");

        // The added meshes form an ordinary combined geometry. Its buffer reference then moves to the result.
        MeshGeometry? added = null;
        if (missing.Count != 0)
        {
            added = PrepareMeshGeometry(missing.ToArray(), nativeLimit - held, preparation: preparation);
            added.ShareSources(missing.ToArray());
        }
        else
        {
            preparation.Record(GpuVolumePreparationEvent.LayoutCompleted, empty: true);
        }
        try
        {
            for (var index = 0; index < sources.Length; index++)
                sources[index] ??= added!.FindSource(meshes[index].Mesh)!;
            if (added is not null)
                buffers.Insert(0, sources[Array.IndexOf(meshes, missing[0])]!.Buffer);

            var packed = new PackedMesh[pack.Slices.Length];
            var drawBuffers = new MeshBuffer[packed.Length];
            var boxes = new (Vector3 Minimum, Vector3 Maximum)[pack.Slices[^1].Batch + 1];
            boxes.AsSpan().Fill((new(float.PositiveInfinity), new(float.NegativeInfinity)));
            var batchVertices = new int[boxes.Length];
            var singleAxis = TwilightPreviewEnabledForTests;
            for (var index = 0; index < packed.Length; index++)
            {
                ref readonly var slice = ref pack.Slices[index];
                var source = Array.Find(sources, source => ReferenceEquals(source!.Mesh, pack.Slices[index].Mesh))!;
                packed[index] = CutMesh(source, slice.First, slice.Count);
                drawBuffers[index] = source.Buffer;
                ref var box = ref boxes[slice.Batch];
                box = (Vector3.Min(box.Minimum, packed[index].Minimum), Vector3.Max(box.Maximum, packed[index].Maximum));
                batchVertices[slice.Batch] += slice.Count * 3;
                singleAxis = singleAxis && MeshGeometry.HasSingleAxisTerrainTriangles(slice.Mesh, slice.First, slice.Count);
            }

            var uploaded = added?.UploadedBytes ?? 0;
            var stride = (int)packed[0].Vertices.StrideInBytes;
            var indexed = packed[0].Indices.SizeInBytes != 0;
            long complete = 0;
            foreach (var vertices in batchVertices)
                complete += (long)vertices * stride + (indexed ? AlignIndexBytes(vertices * (vertices <= ushort.MaxValue + 1 ? sizeof(ushort) : sizeof(uint))) : 0);

            var geometry = new MeshGeometry(this, [.. buffers], sources!, packed, drawBuffers,
                Array.ConvertAll(boxes, static box => ((box.Minimum + box.Maximum) * 0.5f, (box.Maximum - box.Minimum) * 0.5f)),
                uploaded, Math.Max(0, complete - uploaded), singleAxis);
            foreach (var buffer in buffers)
                buffer.References++;
            Interlocked.Increment(ref _liveMeshBuffers);
            return geometry;
        }
        finally
        {
            // Drops only the temporary owner. A successful result keeps its own reference.
            added?.Dispose();
        }
    }

    private static PackedMesh CutMesh(MeshSource source, int firstTriangle, int count)
    {
        var whole = source.Packed;
        var first = (uint)firstTriangle * 3;
        var vertices = (uint)count * 3;
        if (vertices == whole.DrawCount)
            return whole;

        // Packed volume triangles share no vertices, so their vertices and indices cover the same range.
        var minimum = new Vector3(float.PositiveInfinity);
        var maximum = new Vector3(float.NegativeInfinity);
        foreach (var position in source.Mesh.Positions.Slice((int)first, (int)vertices))
        {
            minimum = Vector3.Min(minimum, position);
            maximum = Vector3.Max(maximum, position);
        }
        var vertexView = whole.Vertices;
        var indexView = whole.Indices;
        if (indexView.SizeInBytes == 0)
        {
            vertexView.BufferLocation += first * vertexView.StrideInBytes;
            vertexView.SizeInBytes = vertices * vertexView.StrideInBytes;
        }
        else
        {
            var stride = indexView.Format == DXGI_FORMAT.DXGI_FORMAT_R16_UINT ? (uint)sizeof(ushort) : sizeof(uint);
            indexView.BufferLocation += first * stride;
            indexView.SizeInBytes = vertices * stride;
        }
        return WithBounds(whole with
        {
            Vertices = vertexView,
            Indices = indexView,
            DrawCount = vertices,
            FirstIndex = indexView.SizeInBytes == 0 ? 0 : whole.FirstIndex + first,
            // The sky vertices follow the last triangle of the complete mesh.
            SkyTail = whole.SkyTail && first + vertices == whole.DrawCount,
            // The same place in another geometry can hold other triangles of this mesh.
            DamageIdentity = whole.DamageIdentity is null ? null : new object(),
        }, minimum, maximum);
    }
}
