using System.Numerics;
using System.Runtime.CompilerServices;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    internal const long MaximumNativeMeshBytes = 64L * 1024 * 1024;
    private const uint TerrainAppearanceVertexStride = NormalVertexStride + TerrainAppearanceVertex.SizeInBytes;
    // The render owner exclusively mutates both handles. Tests can observe the count during custody.
    internal MeshGeometry? ActiveMeshGeometry;
    private int _liveMeshBuffers;
    private static readonly ConditionalWeakTable<RenderMesh, object> DamageMeshIdentities = new();
    private long _liveMeshBytes;

    // Counts geometries. A volume geometry can also hold buffers of its predecessor.
    internal int LiveMeshBuffers => Volatile.Read(ref _liveMeshBuffers);
    internal long LiveMeshBytes => Volatile.Read(ref _liveMeshBytes);

    internal MeshGeometry PrepareMeshGeometry(RenderMeshPair meshes) =>
        PrepareMeshGeometry([meshes.First, meshes.Second]);

    internal MeshGeometry PrepareMeshGeometry(RenderMeshRegion region, long nativeLimit = long.MaxValue,
        bool sessionOrbitalMeshes = false, GpuVolumePreparationProbe preparation = default) =>
        PrepareMeshGeometry(region.Instances, nativeLimit, sessionOrbitalMeshes, region.OrbitalShell, region.UsesFrustumCulling, preparation,
            region.UsesNormalConeCulling);

    private MeshGeometry PrepareMeshGeometry(ReadOnlySpan<RenderMeshInstance> meshes, long nativeLimit = long.MaxValue,
        bool sessionOrbitalMeshes = false, (double Inner, double Outer)? orbitalShell = null, bool enableFrustumCulling = true,
        GpuVolumePreparationProbe preparation = default, bool enableNormalConeCulling = false)
    {
        var bytes = 0;
        foreach (ref readonly var instance in meshes)
            bytes = checked(bytes + GetMeshLayout(instance, sessionOrbitalMeshes).Size);
        preparation.Record(GpuVolumePreparationEvent.LayoutCompleted, empty: bytes == 0);

        if (bytes == 0)
            return new MeshGeometry(this, null, 0, meshes, sessionOrbitalMeshes, orbitalShell, enableFrustumCulling);
        if (LiveMeshBuffers >= 2)
            throw new InvalidOperationException("The active and private mesh buffers already occupy both geometry slots.");

        // Meshes draw directly from this upload resource. There is no separate staging buffer.
        // Query the native allocation, which includes the device's buffer alignment.
        var description = Buffer((ulong)bytes);
        preparation.Record(GpuVolumePreparationEvent.AllocationQueryStarted);
        var allocation = _device->GetResourceAllocationInfo(1, 1, &description);
        preparation.Record(GpuVolumePreparationEvent.AllocationQueryCompleted);
        if (allocation.SizeInBytes < (ulong)bytes || allocation.SizeInBytes > (ulong)Math.Min(nativeLimit, MaximumNativeMeshBytes - LiveMeshBytes))
            throw new InvalidOperationException("The prepared mesh exceeds the native geometry budget.");

        var allocationBytes = (long)allocation.SizeInBytes;
        var initialState = _meshUploadHeap == D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_GPU_UPLOAD
            ? D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON
            : D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ;
        preparation.Record(GpuVolumePreparationEvent.ResourceCreationStarted);
        var resource = CreateResource(_device, _meshUploadHeap, description, initialState);
        _resourceDiagnostics?.RecordMeshBufferCreation(description.Width);
        preparation.Record(GpuVolumePreparationEvent.ResourceCreationCompleted);
        ObserveResource(resource, D3D12ResourceOwner.Terrain, allocation.SizeInBytes);
        Interlocked.Add(ref _liveMeshBytes, allocationBytes);
        Interlocked.Increment(ref _liveMeshBuffers);
        try
        {
            return new MeshGeometry(this, resource, allocationBytes, meshes, sessionOrbitalMeshes, orbitalShell, enableFrustumCulling, preparation,
                enableNormalConeCulling);
        }
        catch
        {
            ReleaseMeshBuffer(resource, allocationBytes);
            throw;
        }
    }

    private void ReleaseMeshBuffer(ID3D12Resource* resource, long allocationBytes)
    {
        ReleaseObservedResource(resource);
        Interlocked.Add(ref _liveMeshBytes, -allocationBytes);
        Interlocked.Decrement(ref _liveMeshBuffers);
    }

    private void ReleaseMeshBuffer(MeshBuffer buffer)
    {
        if (--buffer.References != 0)
            return;
        ReleaseObservedResource(buffer.Resource);
        Interlocked.Add(ref _liveMeshBytes, -buffer.AllocationBytes);
    }

    private static int AlignIndexBytes(int bytes) => (bytes + sizeof(uint) - 1) & -sizeof(uint);

    private MeshUploadLayout GetMeshLayout(in RenderMeshInstance instance, bool sessionOrbitalMeshes)
    {
        var mesh = instance.Mesh;
        var orbitalSky = sessionOrbitalMeshes && _enableFusedTerrainSky && !_enableSkySplitDraw &&
            instance.Translation == Vector3.Zero && mesh.TerrainAppearance.IsEmpty;
        return GetMeshLayout(mesh, TwilightPreviewEnabledForTests && mesh.IsExpandedTriangleList, _enableFusedTerrainSky, orbitalSky);
    }

    private static MeshUploadLayout GetMeshLayout(RenderMesh mesh, bool indexFree, bool fuseSky = false, bool orbitalSky = false)
    {
        var stride = !mesh.TerrainAppearance.IsEmpty ? TerrainAppearanceVertexStride :
            !orbitalSky && mesh.PackedNormals.IsEmpty ? VertexStride : NormalVertexStride;
        var tail = fuseSky && !mesh.Indices.IsEmpty && stride >= NormalVertexStride &&
            (indexFree || orbitalSky) ? 3 : 0;
        var vertexCount = mesh.Positions.Length + tail;
        // The indexed sky triangle also has to fit the index type.
        var indexStride = indexFree ? 0 : vertexCount <= ushort.MaxValue + 1 ? sizeof(ushort) : sizeof(uint);
        var indexBytes = (mesh.Indices.Length + tail) * indexStride;
        return new(stride, indexStride, tail, orbitalSky && mesh.PackedNormals.IsEmpty,
            checked(vertexCount * (int)stride + AlignIndexBytes(indexBytes)));
    }

    private readonly record struct MeshUploadLayout(uint Stride, int IndexStride, int SkyTail, bool PackRadialNormals, int Size);

    private static PackedMesh PackMesh(in RenderMeshInstance instance, byte* mapped, ulong address, ref int offset,
        in MeshUploadLayout layout, bool trackDamage)
    {
        var positions = instance.Mesh.Positions;
        var indices = instance.Mesh.Indices;
        var colors = instance.Mesh.Colors;
        if (indices.IsEmpty)
            return default;

        var normals = instance.Mesh.PackedNormals;
        var appearance = instance.Mesh.TerrainAppearance;
        var stride = layout.Stride;
        var skyTail = layout.SkyTail;
        var vertexBytes = checked((positions.Length + skyTail) * (int)stride);
        var indexStride = layout.IndexStride;
        var indexBytes = checked(indices.Length * indexStride);
        var indexOffset = checked(offset + vertexBytes);

        var minimum = new System.Numerics.Vector3(float.PositiveInfinity);
        var maximum = new System.Numerics.Vector3(float.NegativeInfinity);
        for (var index = 0; index < positions.Length; index++)
        {
            // Expanded triangles have no shared vertices. Pack in draw order, including
            // the cyclic rotation that puts the canonical material on the first vertex.
            var source = indexBytes == 0 ? (int)indices[index] : index;
            // Put all meshes in the same scene space before projection. Coincident
            // seam vertices then pass through identical floating-point transforms.
            var position = positions[source] + instance.Translation;
            if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z))
                throw new ArgumentException("A translated mesh position is not finite.", nameof(instance));
            minimum = System.Numerics.Vector3.Min(minimum, position);
            maximum = System.Numerics.Vector3.Max(maximum, position);
            var vertex = mapped + offset + index * (int)stride;
            *(GpuVertex*)vertex = new GpuVertex(position, colors.IsEmpty ? uint.MaxValue : colors[source]);
            if (!normals.IsEmpty)
                *(uint*)(vertex + VertexStride) = normals[source];
            else if (layout.PackRadialNormals)
                *(uint*)(vertex + VertexStride) = PackedTerrainNormal.Encode(position);
            if (!appearance.IsEmpty)
            {
                var data = appearance[source];
                *(System.Numerics.Vector3*)(vertex + NormalVertexStride) = data.Texels;
                *(uint*)(vertex + NormalVertexStride + 3 * sizeof(float)) = data.MaterialAndMapping;
            }
        }
        if (skyTail != 0)
            new Span<byte>(mapped + indexOffset - skyTail * (int)stride, skyTail * (int)stride).Clear();
        if (indexStride == sizeof(ushort))
        {
            var compact = new Span<ushort>(mapped + indexOffset, indices.Length + skyTail);
            for (var index = 0; index < indices.Length; index++)
                compact[index] = (ushort)indices[index];
            for (var index = 0; index < skyTail; index++)
                compact[indices.Length + index] = (ushort)(positions.Length + index);
        }
        else if (indexStride == sizeof(uint))
        {
            var wide = new Span<uint>(mapped + indexOffset, indices.Length + skyTail);
            indices.CopyTo(wide);
            for (var index = 0; index < skyTail; index++)
                wide[indices.Length + index] = (uint)(positions.Length + index);
        }

        var vertexView = new D3D12_VERTEX_BUFFER_VIEW
        {
            BufferLocation = checked(address + (ulong)offset),
            SizeInBytes = (uint)(vertexBytes - skyTail * (int)stride),
            StrideInBytes = stride,
        };
        var indexView = indexBytes == 0 ? default : new D3D12_INDEX_BUFFER_VIEW
        {
            BufferLocation = checked(address + (ulong)indexOffset),
            SizeInBytes = (uint)indexBytes,
            Format = indexStride == sizeof(ushort) ? DXGI_FORMAT.DXGI_FORMAT_R16_UINT : DXGI_FORMAT.DXGI_FORMAT_R32_UINT,
        };
        // The next mesh's float and uint vertex fields require four-byte alignment.
        offset = checked(offset + layout.Size);
        return WithBounds(new PackedMesh
        {
            Vertices = vertexView,
            Indices = indexView,
            DrawCount = (uint)indices.Length,
            SkyTail = skyTail != 0,
            HasSourceNormals = !normals.IsEmpty,
            DamageIdentity = trackDamage ? DamageMeshIdentities.GetValue(instance.Mesh, _ => new object()) : null,
            Translation = instance.Translation,
            FirstIndex = indexStride == 0 ? 0 : checked((uint)(indexOffset / indexStride)),
        }, minimum, maximum);
    }

    private static PackedMesh WithBounds(in PackedMesh mesh, Vector3 minimum, Vector3 maximum)
    {
        // These inputs depend on the exact uploaded positions, not on the view.
        // Preserve the original extrema separately: TryCreate adds zero, which
        // can change signed zero, while frustum and damage arithmetic stay exact.
        OrbitalMeshBounds.TryCreate([minimum, maximum], Vector3.Zero, out var horizonBounds);
        return mesh with
        {
            Center = (minimum + maximum) * 0.5f,
            Extent = (maximum - minimum) * 0.5f,
            Minimum = minimum,
            Maximum = maximum,
            ClipErrorMagnitude = new Vector4(Vector3.Max(Vector3.Abs(minimum), Vector3.Abs(maximum)), 1),
            HorizonBounds = horizonBounds,
        };
    }

    private static void DrawMesh(ID3D12GraphicsCommandList* commands, in PackedMesh mesh)
    {
        if (mesh.DrawCount == 0)
            return;

        var vertices = mesh.Vertices;
        commands->IASetVertexBuffers(0, 1, &vertices);
        if (mesh.Indices.SizeInBytes == 0)
        {
            commands->DrawInstanced(mesh.DrawCount, 1, 0, 0);
        }
        else
        {
            var indices = mesh.Indices;
            commands->IASetIndexBuffer(&indices);
            commands->DrawIndexedInstanced(mesh.DrawCount, 1, 0, 0, 0);
        }
    }

    internal readonly record struct PackedMesh(D3D12_VERTEX_BUFFER_VIEW Vertices, D3D12_INDEX_BUFFER_VIEW Indices,
        uint DrawCount, Vector3 Center, Vector3 Extent, Vector3 Minimum, Vector3 Maximum, bool SkyTail, bool HasSourceNormals,
        object? DamageIdentity, Vector3 Translation, Vector4 ClipErrorMagnitude, OrbitalMeshBounds HorizonBounds,
        uint FirstIndex);

    internal readonly record struct MeshClipPlane(Vector4 Coefficients, Vector4 ErrorScale);

    // Recording-local data. Stack-backed planes cannot escape into an owner,
    // a queued submission, or the next camera/mesh revision.
    internal readonly ref struct MeshVisibilityContext(ReadOnlySpan<MeshClipPlane> planes,
        ReadOnlySpan<MeshClipPlane> damagePlanes, OrbitalHorizon? horizon)
    {
        internal ReadOnlySpan<MeshClipPlane> Planes { get; } = planes;
        internal ReadOnlySpan<MeshClipPlane> DamagePlanes { get; } = damagePlanes;
        internal OrbitalHorizon? Horizon { get; } = horizon;
        internal bool HasDamage => !DamagePlanes.IsEmpty;
    }

    private static void ExtractMeshClipPlanes(in Matrix4x4 matrix, Span<MeshClipPlane> planes,
        ScreenDamage? damage = null, int width = 0, int height = 0)
    {
        // The vertex shader multiplies row vectors. Direct3D clips x/y to [-w, w] and z to [0, w].
        var x = new Vector4(matrix.M11, matrix.M21, matrix.M31, matrix.M41);
        var y = new Vector4(matrix.M12, matrix.M22, matrix.M32, matrix.M42);
        var z = new Vector4(matrix.M13, matrix.M23, matrix.M33, matrix.M43);
        var w = new Vector4(matrix.M14, matrix.M24, matrix.M34, matrix.M44);
        var absW = Vector4.Abs(w);
        var absX = absW + Vector4.Abs(x);
        var absY = absW + Vector4.Abs(y);
        var absZ = Vector4.Abs(z);
        planes[0] = new(w + x, absX);
        planes[1] = new(w - x, absX);
        planes[2] = new(w + y, absY);
        planes[3] = new(w - y, absY);
        planes[4] = new(z, absZ);
        planes[5] = new(w - z, absW + absZ);
        if (damage is not { } rect)
            return;

        // Keep a full coarse-shading block around the scissor for raster and
        // projection rounding. Test the expanded rectangle in homogeneous
        // clip space, so even bounds crossing the near plane need no division.
        const int guard = 4;
        var left = 2f * Math.Max(0, rect.Left - guard) / width - 1f;
        var right = 2f * Math.Min(width, rect.Right + guard) / width - 1f;
        var bottom = 1f - 2f * Math.Min(height, rect.Bottom + guard) / height;
        var top = 1f - 2f * Math.Max(0, rect.Top - guard) / height;
        planes[0] = new(x - left * w, absX);
        planes[1] = new(right * w - x, absX);
        planes[2] = new(y - bottom * w, absY);
        planes[3] = new(top * w - y, absY);
    }

    private static bool IsOutsideMeshFrustum(in PackedMesh mesh, ReadOnlySpan<MeshClipPlane> planes)
    {
        foreach (ref readonly var plane in planes)
        {
            var coefficients = plane.Coefficients;
            var furthest = Vector4.ConditionalSelect(
                Vector4.GreaterThanOrEqual(coefficients, Vector4.Zero),
                new Vector4(mesh.Maximum, 1), new Vector4(mesh.Minimum, 1));
            var distance = Vector4.Dot(coefficients, furthest);
            // Allow for cancellation in the plane and rounding in the shader's clip-space dots.
            // Nonfinite or ambiguous results keep the mesh eligible to draw.
            // A nonnegative distance cannot beat the positive error allowance.
            if (distance < 0 && float.IsFinite(distance))
            {
                var error = MathF.Max(1, Vector4.Dot(plane.ErrorScale, mesh.ClipErrorMagnitude)) * (16f / 16_777_216f);
                if (distance < -error)
                    return true;
            }
        }

        return false;
    }
    internal sealed class MeshGeometry : IDisposable
    {
        private readonly GpuDevice _owner;
        private readonly PackedMesh[] _packed;
        private readonly (double Inner, double Outer)? _orbitalShell;
        private readonly bool _enableFrustumCulling;
        // Per-group outward normal cones (#212); null when normal-cone rejection is off.
        private readonly OrbitalNormalCone[]? _normalCones;
        // Every buffer that a draw reads, each once. Only a volume geometry can have more than one.
        private MeshBuffer[] _buffers;
        // The buffer of each packed mesh, or null when all lie in the first one.
        private readonly MeshBuffer[]? _drawBuffers;
        // The complete uploaded meshes that a following volume geometry can take over.
        private MeshSource[] _sources = [];
        // The boxes of a full build, so a cut mesh never changes the depth range of a shadow map.
        private readonly (Vector3 Center, Vector3 Extent)[]? _shadowBoxes;
        /// <summary>How high the ground of this geometry is sure to reach, if the renderer skips hidden props.</summary>
        internal GroundCoverSource? Cover { get; set; }
        internal ID3D12Resource* Resource => _buffers.Length == 0 ? null : _buffers[0].Resource;
        /// <summary>Bytes that this geometry wrote itself.</summary>
        internal int UploadedBytes { get; }
        /// <summary>Bytes that a full build would have written in addition.</summary>
        internal long SavedBytes { get; }
        internal int PackedBytes { get; }
        internal bool HasPackedNormals { get; }
        internal bool HasGeneratedOrbitalNormals { get; }
        internal bool HasTerrainAppearance { get; }
        internal bool HasSingleAxisTerrainNormals { get; }
        internal string? CaptureGeometrySha256 { get; }
        internal string? CapturePositionsSha256 { get; }
        internal string? CaptureTrianglePositionsSha256 { get; }
        internal int CaptureGroupCount => _packed.Length;
        internal int CaptureMarkerIndex => _packed.Length == RenderMeshRegion.FixedOrbitalTileCount + 1 ? _packed.Length - 1 : -1;
        internal bool CaptureFrustumEnabled => _enableFrustumCulling;
        internal bool CaptureNormalConeEnabled => _normalCones is not null;
        internal bool CaptureHorizonAvailable => _orbitalShell.HasValue;
        internal double? CaptureInnerRadius => _orbitalShell?.Inner;
        internal double? CaptureOuterRadius => _orbitalShell?.Outer;

        internal bool HasLiveBinding(GpuDevice owner) =>
            ReferenceEquals(_owner, owner) && (PackedBytes == 0 || Resource != null);

        internal MeshGeometry(GpuDevice owner, ID3D12Resource* resource, long allocationBytes,
            ReadOnlySpan<RenderMeshInstance> meshes, bool sessionOrbitalMeshes = false,
            (double Inner, double Outer)? orbitalShell = null, bool enableFrustumCulling = true,
            GpuVolumePreparationProbe preparation = default, bool enableNormalConeCulling = false)
        {
            _owner = owner;
            _buffers = [];
            _orbitalShell = orbitalShell;
            _enableFrustumCulling = enableFrustumCulling;
            PackedBytes = UploadedBytes = resource == null ? 0 : checked((int)resource->GetDesc().Width);
            if (resource == null)
            {
                _packed = [];
                return;
            }

            _buffers = [new MeshBuffer(resource, allocationBytes, PackedBytes)];
            _packed = new PackedMesh[meshes.Length];
            if (enableNormalConeCulling && orbitalShell.HasValue)
            {
                // Cones depend only on the exact uploaded positions and winding, not on the view.
                // The final instance of a fixed orbital region is the marker and keeps no cone.
                _normalCones = new OrbitalNormalCone[meshes.Length];
                for (var index = 0; index < meshes.Length - 1; index++)
                {
                    var mesh = meshes[index].Mesh;
                    OrbitalNormalCone.TryCreate(mesh.Positions, mesh.Indices, meshes[index].Translation, out _normalCones[index]);
                }
            }
            if (owner._orbitalRecording is not null)
            {
                CaptureGeometrySha256 = OrbitalCaptureIdentity.ComputeGeometrySha256(meshes);
                CapturePositionsSha256 = OrbitalCaptureIdentity.ComputePositionIndexSha256(meshes);
                CaptureTrianglePositionsSha256 = OrbitalCaptureIdentity.ComputeTrianglePositionsSha256(meshes);
            }
            HasPackedNormals = true;
            HasTerrainAppearance = true;
            var hasTriangles = false;
            var singleAxis = owner.TwilightPreviewEnabledForTests;
            var unread = new D3D12_RANGE();
            void* mapped = null;
            preparation.Record(GpuVolumePreparationEvent.MappingStarted);
            owner._resourceDiagnostics?.RecordMeshMapAttempt();
            Check(resource->Map(0, &unread, &mapped), "Map mesh geometry");
            owner._resourceDiagnostics?.RecordMeshMapSuccess();
            preparation.Record(GpuVolumePreparationEvent.MappingCompleted);
            try
            {
                var address = resource->GetGPUVirtualAddress();
                var offset = 0;
                for (var index = 0; index < meshes.Length; index++)
                {
                    var layout = owner.GetMeshLayout(meshes[index], sessionOrbitalMeshes);
                    var packed = PackMesh(meshes[index], (byte*)mapped, address, ref offset, layout, owner.ReuseAtlasBackground);
                    _packed[index] = packed;
                    if (packed.DrawCount != 0)
                    {
                        hasTriangles = true;
                        if (singleAxis)
                            singleAxis = HasSingleAxisTerrainTriangles(meshes[index].Mesh);
                        HasPackedNormals &= packed.Vertices.StrideInBytes >= NormalVertexStride;
                        HasGeneratedOrbitalNormals |= layout.PackRadialNormals;
                        HasTerrainAppearance &= packed.Vertices.StrideInBytes == TerrainAppearanceVertexStride;
                    }
                }
                preparation.Record(GpuVolumePreparationEvent.PackingCompleted);
            }
            finally
            {
                resource->Unmap(0, null);
                preparation.Record(GpuVolumePreparationEvent.UnmappingCompleted);
            }
            HasSingleAxisTerrainNormals = hasTriangles && singleAxis;
        }

        /// <summary>Takes ownership of one reference to every buffer.</summary>
        internal MeshGeometry(GpuDevice owner, MeshBuffer[] buffers, MeshSource[] sources, PackedMesh[] packed, MeshBuffer[] drawBuffers,
            (Vector3 Center, Vector3 Extent)[] shadowBoxes, int uploadedBytes, long savedBytes, bool singleAxis)
        {
            _owner = owner;
            _buffers = buffers;
            _sources = sources;
            _packed = packed;
            _drawBuffers = drawBuffers;
            _shadowBoxes = shadowBoxes;
            _enableFrustumCulling = true;
            UploadedBytes = uploadedBytes;
            SavedBytes = savedBytes;
            HasSingleAxisTerrainNormals = singleAxis;
            HasPackedNormals = HasTerrainAppearance = true;
            foreach (var buffer in buffers)
                PackedBytes = checked(PackedBytes + buffer.Width);
            foreach (ref readonly var mesh in packed.AsSpan())
            {
                HasPackedNormals &= mesh.Vertices.StrideInBytes >= NormalVertexStride;
                HasTerrainAppearance &= mesh.Vertices.StrideInBytes == TerrainAppearanceVertexStride;
            }
        }

        /// <summary>Lets a following geometry draw the meshes of this combined buffer.</summary>
        internal void ShareSources(ReadOnlySpan<RenderMeshInstance> meshes)
        {
            if (_buffers.Length != 1 || _sources.Length != 0)
                return;
            var sources = new MeshSource[meshes.Length];
            for (var index = 0; index < meshes.Length; index++)
                sources[index] = new(meshes[index].Mesh, _packed[index], _buffers[0]);
            _sources = sources;
        }

        internal MeshSource? FindSource(RenderMesh mesh)
        {
            foreach (var source in _sources)
                if (ReferenceEquals(source.Mesh, mesh))
                    return source;
            return null;
        }

        internal static bool HasSingleAxisTerrainTriangles(RenderMesh mesh) =>
            HasSingleAxisTerrainTriangles(mesh, 0, mesh.Indices.Length / 3);

        internal static bool HasSingleAxisTerrainTriangles(RenderMesh mesh, int firstTriangle, int count)
        {
            var indices = mesh.Indices.Slice(firstTriangle * 3, count * 3);
            var normals = mesh.PackedNormals;
            var appearance = mesh.TerrainAppearance;
            if (indices.IsEmpty || normals.IsEmpty || appearance.IsEmpty)
                return false;

            // Both native indexed and expanded mesh layouts preserve these triangles.
            for (var index = 0; index < indices.Length; index += 3)
            {
                var first = (int)indices[index];
                var second = (int)indices[index + 1];
                var third = (int)indices[index + 2];
                var normal = normals[first];
                var mapped = appearance[first].HasMapping;
                if (!IsCanonicalAxisNormal(normal) || normals[second] != normal || normals[third] != normal ||
                    appearance[second].HasMapping != mapped || appearance[third].HasMapping != mapped)
                    return false;
            }
            return true;
        }

        private static bool IsCanonicalAxisNormal(uint normal)
        {
            // Signed ten-bit +511/-511 in just one lane, with no extra bits.
            const uint positiveX = 511, negativeX = 513;
            const uint positiveY = positiveX << 10, negativeY = negativeX << 10;
            const uint positiveZ = positiveX << 20, negativeZ = negativeX << 20;
            return normal is positiveX or negativeX or positiveY or negativeY or positiveZ or negativeZ;
        }

        internal bool TryGetDamage(MeshGeometry previous, in Matrix4x4 matrix, int width, int height,
            bool terrainStyleChanged, out ScreenDamage damage)
        {
            damage = default;
            Span<MeshClipPlane> planes = stackalloc MeshClipPlane[6];
            ExtractMeshClipPlanes(matrix, planes);
            var count = Math.Max(_packed.Length, previous._packed.Length);
            PackedMesh missing = default;
            for (var index = 0; index < count; index++)
            {
                ref readonly var before = ref (index < previous._packed.Length ? ref previous._packed[index] : ref missing);
                ref readonly var after = ref (index < _packed.Length ? ref _packed[index] : ref missing);
                if (!terrainStyleChanged && ReferenceEquals(before.DamageIdentity, after.DamageIdentity) &&
                    before.Translation == after.Translation && before.DrawCount == after.DrawCount)
                    continue;
                if (!AddMeshDamage(before, matrix, planes, width, height, ref damage) ||
                    !AddMeshDamage(after, matrix, planes, width, height, ref damage))
                    return false;
            }
            return true;
        }

        private OrbitalHorizon? GetOrbitalHorizon(in RenderScene scene, GpuTarget target) =>
            !scene.SuppressOrbitalHorizon && _orbitalShell is { } shell &&
            OrbitalHorizon.TryCreateForScene(scene, (float)target.Width / target.Height, shell.Inner, shell.Outer, out var horizon)
                ? horizon : null;

        internal MeshVisibilityContext PrepareVisibility(scoped in Matrix4x4 matrix, scoped in RenderScene scene,
            GpuTarget target, ScreenDamage? damage, Span<MeshClipPlane> planes, Span<MeshClipPlane> damagePlanes)
        {
            if (_enableFrustumCulling)
                ExtractMeshClipPlanes(matrix, planes);
            if (damage.HasValue)
                ExtractMeshClipPlanes(matrix, damagePlanes, damage, target.Width, target.Height);
            var horizon = GetOrbitalHorizon(scene, target);
            _owner._orbitalRecording?.Policy(this, matrix, horizon.HasValue);
            _owner._retirementHooks?.MeshVisibilityPrepared?.Invoke();
            return new(_enableFrustumCulling ? planes : default, damage.HasValue ? damagePlanes : default, horizon);
        }

        private bool IsBehindOrbitalHorizon(in PackedMesh mesh, int index, OrbitalHorizon? horizon) =>
            // The final instance of a fixed orbital region is the separate marker.
            horizon is { } test && index < _packed.Length - 1 &&
            test.IsOccluded(mesh.HorizonBounds);

        // Same admission as the horizon: only an admitted shell makes back faces hidden (#212).
        private bool IsBackFacing(in PackedMesh mesh, int index, OrbitalHorizon? horizon) =>
            _normalCones is { } cones && horizon is { } test && index < _packed.Length - 1 &&
            test.IsBackFacing(cones[index], mesh.HorizonBounds);

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private bool CaptureReject(in PackedMesh mesh, int index, ReadOnlySpan<MeshClipPlane> planes, OrbitalHorizon? horizon)
        {
            // Cheapest first: the cone needs eight corner dots, the frustum six planes, the horizon up to eight corners.
            if (_owner._orbitalRecording is null)
                return IsBackFacing(mesh, index, horizon) || IsOutsideMeshFrustum(mesh, planes) ||
                    IsBehindOrbitalHorizon(mesh, index, horizon);
            if (IsBackFacing(mesh, index, horizon))
            {
                _owner._orbitalRecording?.Classify(this, index, OrbitalCaptureRecording.BackFacing);
                return true;
            }
            if (IsOutsideMeshFrustum(mesh, planes))
            {
                _owner._orbitalRecording?.Classify(this, index, OrbitalCaptureRecording.Frustum);
                return true;
            }
            if (IsBehindOrbitalHorizon(mesh, index, horizon))
            {
                _owner._orbitalRecording?.Classify(this, index, OrbitalCaptureRecording.Horizon);
                return true;
            }
            _owner._orbitalRecording?.Classify(this, index, OrbitalCaptureRecording.Visible);
            return false;
        }

        internal bool HasTerrainInDamage(in Matrix4x4 worldViewProjection, in RenderScene scene, GpuTarget target,
            ScreenDamage damage, out (ulong Batches, ulong Vertices) skipped)
        {
            Span<MeshClipPlane> planes = stackalloc MeshClipPlane[6];
            Span<MeshClipPlane> damagePlanes = stackalloc MeshClipPlane[6];
            if (_enableFrustumCulling)
                ExtractMeshClipPlanes(worldViewProjection, planes);
            ExtractMeshClipPlanes(worldViewProjection, damagePlanes, damage, target.Width, target.Height);
            skipped = default;
            var horizon = GetOrbitalHorizon(scene, target);
            _owner._orbitalRecording?.Policy(this, worldViewProjection, horizon.HasValue);
            for (var index = 0; index < _packed.Length; index++)
            {
                ref readonly var mesh = ref _packed[index];
                if (mesh.DrawCount == 0)
                {
                    _owner._orbitalRecording?.Classify(this, index, OrbitalCaptureRecording.Empty);
                    continue;
                }
                if (CaptureReject(mesh, index, _enableFrustumCulling ? planes : default, horizon))
                    continue;
                if (!IsOutsideMeshFrustum(mesh, damagePlanes))
                    return true;
                _owner._orbitalRecording?.Classify(this, index, OrbitalCaptureRecording.Damage);
                skipped.Batches++;
                skipped.Vertices += mesh.DrawCount;
            }
            return false;
        }

        internal int FindFusionBatch(in Matrix4x4 worldViewProjection, in RenderScene scene, GpuTarget target,
            ScreenDamage? damage, out uint firstSkyVertex, out (ulong Batches, ulong Vertices) skipped)
        {
            Span<MeshClipPlane> planes = stackalloc MeshClipPlane[6];
            Span<MeshClipPlane> damagePlanes = stackalloc MeshClipPlane[6];
            var visibility = PrepareVisibility(worldViewProjection, scene, target, damage, planes, damagePlanes);
            return FindFusionBatch(in visibility, out firstSkyVertex, out skipped);
        }

        internal int FindFusionBatch(in MeshVisibilityContext visibility, out uint firstSkyVertex,
            out (ulong Batches, ulong Vertices) skipped) =>
            FindFusionBatch(in visibility, visibility.HasDamage, out firstSkyVertex, out skipped);

        private int FindFusionBatch(in MeshVisibilityContext visibility, bool useDamage, out uint firstSkyVertex,
            out (ulong Batches, ulong Vertices) skipped)
        {
            firstSkyVertex = 0;
            skipped = default;
            var tailOnly = -1;
            for (var index = _packed.Length - 1; index >= 0; index--)
            {
                ref readonly var mesh = ref _packed[index];
                if (mesh.DrawCount == 0)
                {
                    _owner._orbitalRecording?.Classify(this, index, OrbitalCaptureRecording.Empty);
                    continue;
                }
                if (useDamage && tailOnly < 0 && mesh.SkyTail)
                    tailOnly = index;
                if (CaptureReject(mesh, index, visibility.Planes, visibility.Horizon))
                    continue;
                if (useDamage && IsOutsideMeshFrustum(mesh, visibility.DamagePlanes))
                {
                    _owner._orbitalRecording?.Classify(this, index, OrbitalCaptureRecording.Damage);
                    skipped.Batches++;
                    skipped.Vertices += mesh.DrawCount;
                    continue;
                }
                if (!mesh.SkyTail)
                {
                    // A last batch without a sky tail cannot host the fused draw.
                    // Keep the original fused host if that route can still draw it.
                    return useDamage
                        ? FindFusionBatch(in visibility, useDamage: false, out firstSkyVertex, out skipped) : -1;
                }
                firstSkyVertex = mesh.Vertices.SizeInBytes / mesh.Vertices.StrideInBytes;
                return index;
            }
            return tailOnly;
        }

        internal uint AtlasMaterialPrefixVertices(int batch, uint firstSkyVertex)
        {
            const uint minimumVertices = 384;
            ref readonly var mesh = ref _packed[batch];
            return mesh.Indices.SizeInBytes == 0 && firstSkyVertex == mesh.DrawCount && firstSkyVertex >= minimumVertices
                ? firstSkyVertex - 3 : 0;
        }

        internal bool Draw(ID3D12GraphicsCommandList* commands, in Matrix4x4 worldViewProjection,
            bool shadows, bool textured, ID3D12PipelineState* materialPipeline, in RenderScene scene,
            GpuTarget target, ScreenDamage? damage = null, FusedTerrainSkyDraw? fused = null)
        {
            Span<MeshClipPlane> planes = stackalloc MeshClipPlane[6];
            Span<MeshClipPlane> damagePlanes = stackalloc MeshClipPlane[6];
            var visibility = PrepareVisibility(worldViewProjection, scene, target, damage, planes, damagePlanes);
            return Draw(commands, shadows, textured, materialPipeline, in visibility, damage, fused);
        }

        internal bool Draw(ID3D12GraphicsCommandList* commands, bool shadows, bool textured,
            ID3D12PipelineState* materialPipeline, in MeshVisibilityContext visibility,
            ScreenDamage? damage, FusedTerrainSkyDraw? fused)
        {
            uint stride = 0;
            // Only this recording owns the binding. Other passes and retries
            // may have left a different resource or a mesh-local view bound.
            var indexFormat = DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;
            MeshBuffer? indexBuffer = null;
            ObserveFurtherBuffers();
            var sourceNormals = false;
            _owner._orbitalRecording?.DrawPass(this, shadows, textured, materialPipeline != null);
            for (var index = 0; index < _packed.Length; index++)
            {
                ref readonly var mesh = ref _packed[index];
                if (mesh.DrawCount == 0)
                {
                    _owner._orbitalRecording?.Classify(this, index, OrbitalCaptureRecording.Empty);
                    continue;
                }
                if (fused is { } background && index == background.Batch)
                {
                    var vertices = mesh.Vertices;
                    var prefix = background.MaterialPrefixVertices;
                    if (prefix != 0)
                    {
                        commands->SetPipelineState(materialPipeline);
                        commands->IASetVertexBuffers(0, 1, &vertices);
                        commands->DrawInstanced(prefix, 1, 0, 0);
                        // Rebase the vertex view so the fused shader sees IDs
                        // 0-2 for one real terrain triangle and 3-5 for the sky.
                        var prefixBytes = prefix * vertices.StrideInBytes;
                        vertices.BufferLocation += prefixBytes;
                        vertices.SizeInBytes -= prefixBytes;
                        _owner._recordedFusedMaterialPrefix = true;
                    }
                    _owner.BindFusedTerrainSky(commands, in background);
                    var tailBytes = 3 * vertices.StrideInBytes;
                    if (background.TerrainVertexCount == 0)
                    {
                        vertices.BufferLocation += vertices.SizeInBytes;
                        vertices.SizeInBytes = tailBytes;
                        _owner._recordedDamageSkyTailOnly = true;
                    }
                    else
                        vertices.SizeInBytes += tailBytes;
                    commands->IASetVertexBuffers(0, 1, &vertices);
                    if (background.TerrainVertexCount == 0 || mesh.Indices.SizeInBytes == 0)
                        commands->DrawInstanced(background.TerrainVertexCount - prefix + 3, 1, 0, 0);
                    else
                    {
                        BindSharedIndexBuffer(commands, index, mesh.Indices.Format, ref indexFormat, ref indexBuffer);
                        commands->DrawIndexedInstanced(mesh.DrawCount + 3, 1, mesh.FirstIndex, 0, 0);
                    }
                    _owner._orbitalRecording?.Drawn(this, index,
                        background.TerrainVertexCount == 0 ? 0 : mesh.Indices.SizeInBytes == 0 ? background.TerrainVertexCount : mesh.DrawCount,
                        prefix == 0 ? 1U : 2U, 1, (int)background.Style);
                    if (!damage.HasValue)
                        return true;
                    if (background.TerrainVertexCount != 0)
                        continue;
                }
                if (CaptureReject(mesh, index, visibility.Planes, visibility.Horizon))
                    continue;
                if (damage.HasValue && IsOutsideMeshFrustum(mesh, visibility.DamagePlanes))
                {
                    _owner._orbitalRecording?.Classify(this, index, OrbitalCaptureRecording.Damage);
                    _owner._recordedDamageTerrainBatchesSkipped++;
                    _owner._recordedDamageTerrainVerticesSkipped += mesh.DrawCount;
                    continue;
                }
                if (stride != mesh.Vertices.StrideInBytes || sourceNormals != mesh.HasSourceNormals)
                {
                    stride = mesh.Vertices.StrideInBytes;
                    sourceNormals = mesh.HasSourceNormals;
                    commands->SetPipelineState(materialPipeline != null ? materialPipeline :
                        _owner.TerrainPipeline(shadows, sourceNormals, textured));
                }
                var meshVertices = mesh.Vertices;
                commands->IASetVertexBuffers(0, 1, &meshVertices);
                if (mesh.Indices.SizeInBytes == 0)
                    commands->DrawInstanced(mesh.DrawCount, 1, 0, 0);
                else
                {
                    BindSharedIndexBuffer(commands, index, mesh.Indices.Format, ref indexFormat, ref indexBuffer);
                    commands->DrawIndexedInstanced(mesh.DrawCount, 1, mesh.FirstIndex, 0, 0);
                }
                _owner._orbitalRecording?.Drawn(this, index, mesh.DrawCount, 1, 0);
            }
            return fused.HasValue || stride != 0;
        }

        // The callers of a draw observe the first buffer.
        private void ObserveFurtherBuffers()
        {
            if (_owner._resourceDiagnostics is null)
                return;
            for (var index = 1; index < _buffers.Length; index++)
                _owner.ObserveUse(_buffers[index].Resource);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private void BindSharedIndexBuffer(ID3D12GraphicsCommandList* commands, int index, DXGI_FORMAT format,
            ref DXGI_FORMAT boundFormat, ref MeshBuffer? boundBuffer)
        {
            var buffer = _drawBuffers is { } buffers ? buffers[index] : _buffers[0];
            if (boundFormat == format && ReferenceEquals(boundBuffer, buffer))
                return;
            boundBuffer = buffer;
            // Packed index sections are four-byte aligned. FirstIndex selects
            // the same bytes from this view, including the optional sky tail.
            var indices = new D3D12_INDEX_BUFFER_VIEW
            {
                BufferLocation = buffer.Address,
                SizeInBytes = (uint)buffer.Width,
                Format = format,
            };
            commands->IASetIndexBuffer(&indices);
            boundFormat = format;
        }

        internal (float Min, float Max) ShadowDepth(ShadowBasis basis, ShadowCascade near, ShadowCascade far)
        {
            _owner._retirementHooks?.ShadowDepthPrepared?.Invoke();
            var min = float.PositiveInfinity;
            var max = float.NegativeInfinity;
            if (!near.Valid && !far.Valid)
                return (min, max);
            var absoluteX = System.Numerics.Vector3.Abs(basis.X);
            var absoluteY = System.Numerics.Vector3.Abs(basis.Y);
            var absoluteZ = System.Numerics.Vector3.Abs(basis.Z);
            var nearRadius = 1 / near.Area.Z;
            var farRadius = 1 / far.Area.Z;
            for (var index = 0; index < (_shadowBoxes?.Length ?? _packed.Length); index++)
            {
                if (_shadowBoxes is null && _packed[index].DrawCount == 0)
                    continue;
                var mesh = _shadowBoxes is { } boxes ? boxes[index] : (_packed[index].Center, _packed[index].Extent);
                // Both cascades use the same light basis. Share projections only
                // within this depth union; drawing and published-cache custody stay separate.
                var x = System.Numerics.Vector3.Dot(mesh.Center, basis.X);
                var extentX = System.Numerics.Vector3.Dot(mesh.Extent, absoluteX);
                var nearX = near.Valid && MathF.Abs(x - near.Area.X) <= nearRadius + extentX;
                var farX = far.Valid && MathF.Abs(x - far.Area.X) <= farRadius + extentX;
                if (!nearX && !farX)
                    continue;
                var y = System.Numerics.Vector3.Dot(mesh.Center, basis.Y);
                var extentY = System.Numerics.Vector3.Dot(mesh.Extent, absoluteY);
                if (!(nearX && MathF.Abs(y - near.Area.Y) <= nearRadius + extentY ||
                    farX && MathF.Abs(y - far.Area.Y) <= farRadius + extentY))
                    continue;
                var center = System.Numerics.Vector3.Dot(mesh.Center, basis.Z);
                var extent = System.Numerics.Vector3.Dot(mesh.Extent, absoluteZ);
                min = Math.Min(min, center - extent);
                max = Math.Max(max, center + extent);
            }
            return (min, max);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        internal bool DrawShadow(ID3D12GraphicsCommandList* commands, ShadowBasis basis, ShadowCascade cascade) =>
            cascade.Valid && _packed.Length != 0 && DrawShadowCore(commands, basis, cascade);

        private bool DrawShadowCore(ID3D12GraphicsCommandList* commands, ShadowBasis basis, ShadowCascade cascade)
        {
            var radius = 1 / cascade.Area.Z;
            var absoluteX = System.Numerics.Vector3.Abs(basis.X);
            var absoluteY = System.Numerics.Vector3.Abs(basis.Y);
            var drawn = false;
            foreach (ref readonly var mesh in _packed.AsSpan())
            {
                if (mesh.DrawCount == 0)
                    continue;
                var x = System.Numerics.Vector3.Dot(mesh.Center, basis.X) - cascade.Area.X;
                // Negating <= retains rejection of unordered values and inclusive boundaries.
                if (!(MathF.Abs(x) <= radius + System.Numerics.Vector3.Dot(mesh.Extent, absoluteX)))
                    continue;
                var y = System.Numerics.Vector3.Dot(mesh.Center, basis.Y) - cascade.Area.Y;
                if (!(MathF.Abs(y) <= radius + System.Numerics.Vector3.Dot(mesh.Extent, absoluteY)))
                    continue;
                DrawMesh(commands, mesh);
                drawn = true;
            }
            if (drawn)
                ObserveFurtherBuffers();
            return drawn;
        }

        internal void DrawLampShadow(ID3D12GraphicsCommandList* commands, in RenderLampShadow shadow, int face)
        {
            var drawn = false;
            foreach (ref readonly var mesh in _packed.AsSpan())
            {
                if (mesh.DrawCount == 0 || !shadow.Reaches(face, mesh.Center, mesh.Extent))
                    continue;
                DrawMesh(commands, mesh);
                drawn = true;
            }
            if (drawn)
                ObserveFurtherBuffers();
        }

        public void Dispose()
        {
            _owner.ForgetLampShadows(this);
            if (ReferenceEquals(_owner._shadowMesh, this))
                _owner.InvalidateShadowCache();
            var buffers = _buffers;
            if (buffers.Length == 0)
                return;

            _buffers = [];
            _sources = [];
            foreach (var buffer in buffers)
                _owner.ReleaseMeshBuffer(buffer);
            Interlocked.Decrement(ref _owner._liveMeshBuffers);
        }
    }
}
