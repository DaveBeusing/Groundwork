using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Runtime.InteropServices;
using Groundwork.Core;
using Groundwork.Platform.Windows;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12;

public sealed partial class D3D12Renderer
{
    private readonly D3D12TextureView _sessionOrbitTextureView;
    private int _sessionOrbitPresented;
    private OrbitTextureCopyObservation? _orbitTextureCopyObservation;

    internal bool SealOrbitObservationCut =>
        _recordedPlanetAppearance.HasValue && _diagnosticsOptions.TextureCopyQualification is not null;

    /// <summary>Keep the exact textured Orbit predecessor observable during a native copy qualification.</summary>
    /// <remarks>An explicit diagnostic scope defers automatic appearance-only redraws. Normal frame
    /// submissions, palette updates and native retirement still use the existing owner and queue.</remarks>
    public IDisposable BeginOrbitTextureCopyObservation(D3D12TextureView view)
    {
        if (!_sessionOrbitTextureView.IsValid || _sessionOrbitTextureView != view || _textures is not { } textures ||
            _diagnosticsOptions is not { EnableResourceSnapshots: true, TextureCopyQualification: not null } ||
            ReadDiagnostics() is not { DebugLayerEnabled: true, DredEnabled: true })
            throw new InvalidOperationException("Orbit copy observation requires the exact bound textured owner and native qualification diagnostics.");

        lock (textures.Gate)
        {
            if (Read().Lifecycle != RendererLifecycle.Running)
                throw new InvalidOperationException("Orbit copy observation requires a running renderer.");

            var observation = new OrbitTextureCopyObservation(this);
            if (Interlocked.CompareExchange(ref _orbitTextureCopyObservation, observation, null) is not null)
                throw new InvalidOperationException("An Orbit copy observation is already active.");
            return observation;
        }
    }

    private sealed class OrbitTextureCopyObservation(D3D12Renderer owner) : IDisposable
    {
        private D3D12Renderer? _owner = owner;

        internal void Stop() => Interlocked.Exchange(ref _owner, null);

        public void Dispose()
        {
            var renderer = Interlocked.Exchange(ref _owner, null);
            if (renderer is not null && ReferenceEquals(
                    Interlocked.CompareExchange(ref renderer._orbitTextureCopyObservation, null, this), this))
                renderer.Wake();
        }
    }

    /// <summary>Creates a renderer for fixed planet-centred orbital meshes on a shared device session.</summary>
    /// <remarks>Build each mesh with <see cref="TryBuildOrbitalTerrainMesh"/>. Submit identity-world scene
    /// frames with <see cref="TrySubmit"/>. The supplied view identifies this immutable region and must use
    /// a fresh positive renderer epoch for a replacement renderer. Publish the palette and maps for that view
    /// to the supplied fresh stream. Optional texture work starts after the first scene presents.</remarks>
    public static D3D12Renderer CreateWithSessionTexturedMeshes(WindowsHostModule window, IRuntimeOwnership ownership,
        RenderMeshRegion region, D3D12DeviceSession session, D3D12TextureHandoff stream, D3D12TextureView view,
        TimeSpan? startupTimeout = null, TimeSpan? operationTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new(window, ownership, region, session, stream, view, startupTimeout, operationTimeout);
    }

    internal D3D12Renderer(WindowsHostModule window, IRuntimeOwnership ownership, RenderMeshRegion region,
        D3D12DeviceSession session, D3D12TextureHandoff stream, D3D12TextureView view,
        TimeSpan? startupTimeout, TimeSpan? operationTimeout, GpuRetirementTestHooks? retirementHooks = null)
        : this(session.Diagnostics, window, ownership, session.UseWarp, startupTimeout, operationTimeout)
    {
        ArgumentNullException.ThrowIfNull(region);
        ArgumentNullException.ThrowIfNull(stream);
        if (!view.IsValid)
            throw new ArgumentException("Orbital appearance requires a valid texture view.", nameof(view));

        var indexCount = 0;
        foreach (ref readonly var instance in region.Instances)
        {
            if (instance.Translation != Vector3.Zero || instance.Mesh.TerrainAppearance.IsEmpty)
                throw new ArgumentException("Orbital appearance requires mapped, planet-centred meshes.", nameof(region));
            indexCount += instance.Mesh.Indices.Length;
        }
        if (!FitsVolumeGeometry(indexCount / 3, GpuDevice.MaximumNativeMeshBytes / 2, TerrainAppearanceVertex.SizeInBytes))
            throw new ArgumentException("The orbital region exceeds the bounded terrain appearance geometry budget.", nameof(region));

        stream.BindOwner(view.World, Wake, view.View.RendererEpoch, fixedView: view);
        _initialGeometry = region;
        _deviceSession = session;
        _textures = stream;
        _sessionOrbitTextureView = view;
        _retirementHooks = retirementHooks;
    }

    /// <summary>Builds an orbital mesh with per-triangle canonical triplanar mapping. It keeps the normals of the source. Without
    /// them the radial ones light it like a smooth ball.</summary>
    /// <remarks>Supply one authoritative planet-centred position and nonzero material ID per source vertex.
    /// Source positions must be the float projections of those canonical positions. A triangle wider than
    /// the mapping window keeps its material fallback. Every triangle gets its own vertices while they fit. A larger
    /// mesh shares the equal ones. Returns false if it does not fit even then. Split it along triangle boundaries or
    /// use the original untextured mesh in that case.</remarks>
    public static bool TryBuildOrbitalTerrainMesh(RenderMesh source, ReadOnlySpan<PlanetVector> canonicalPositions,
        ReadOnlySpan<ushort> materialIds, [NotNullWhen(true)] out RenderMesh? mesh)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (source.Positions.Length != canonicalPositions.Length || source.Positions.Length != materialIds.Length)
            throw new ArgumentException("Orbital appearance requires one canonical position and material ID per source vertex.");

        mesh = null;
        var count = source.Indices.Length;
        if (count == 0)
            return false;

        var samples = new OrbitAppearanceSample[canonicalPositions.Length];
        for (var vertex = 0; vertex < samples.Length; vertex++)
        {
            var point = canonicalPositions[vertex];
            var projection = new Vector3((float)point.X, (float)point.Y, (float)point.Z);
            if (source.Positions[vertex] != projection)
                throw new ArgumentException("Orbital mesh positions must match their canonical projections.", nameof(canonicalPositions));

            var mapping = PlanetTriplanarMapping.FromCanonical(point);
            var length = Math.Sqrt(point.X * point.X + point.Y * point.Y + point.Z * point.Z);
            if (!(length > 0) || materialIds[vertex] == 0)
                throw new ArgumentException("Orbital appearance requires nonzero canonical positions and material IDs.");

            var outward = new Vector3((float)(point.X / length), (float)(point.Y / length), (float)(point.Z / length));
            samples[vertex] = new(mapping, materialIds[vertex],
                source.PackedNormals.IsEmpty ? PackedTerrainNormal.Encode(outward) : source.PackedNormals[vertex],
                source.Colors.IsEmpty ? uint.MaxValue : source.Colors[vertex]);
        }

        if (count > RenderMesh.MaximumVertexCount)
            return TryShareOrbitVertices(source, samples, out mesh);

        var positions = new Vector3[count];
        var indices = new uint[count];
        var normals = new uint[count];
        var colors = source.Colors.IsEmpty ? [] : new uint[count];
        var appearance = new TerrainAppearanceVertex[count];
        PackOrbitTriangles(source.Positions, source.Indices, samples, positions, indices, normals, colors, appearance, 0);

        mesh = RenderMesh.CreateWithTerrainNormals(positions, indices, colors, normals, appearance);
        return true;
    }

    /// <summary>Neighbouring triangles share a vertex where they also share the anchor of their mapping.</summary>
    private static bool TryShareOrbitVertices(RenderMesh source, OrbitAppearanceSample[] samples, [NotNullWhen(true)] out RenderMesh? mesh)
    {
        mesh = null;
        var triangles = source.Indices;
        var known = new Dictionary<(uint Vertex, PlanetTriplanarPoint? Anchor), uint>(RenderMesh.MaximumVertexCount);
        var positions = new List<Vector3>(RenderMesh.MaximumVertexCount);
        var normals = new List<uint>(RenderMesh.MaximumVertexCount);
        var colors = new List<uint>(source.Colors.IsEmpty ? 0 : RenderMesh.MaximumVertexCount);
        var appearance = new List<TerrainAppearanceVertex>(RenderMesh.MaximumVertexCount);
        var indices = new uint[triangles.Length];
        Span<uint> order = stackalloc uint[3];
        for (var triangle = 0; triangle < triangles.Length; triangle += 3)
        {
            var a = samples[(int)triangles[triangle]];
            var b = samples[(int)triangles[triangle + 1]];
            var c = samples[(int)triangles[triangle + 2]];
            OrderTerrainMaterialTriangle(order, 0, a.Material, b.Material, c.Material);
            PlanetTriplanarPoint? anchor = PlanetTriplanarMapping.TryGetTriangleAnchor(a.Point, b.Point, c.Point, out var own)
                ? SharedOrbitAnchor(own, a.Point, b.Point, c.Point) : null;
            for (var corner = 0; corner < 3; corner++)
            {
                var vertex = triangles[triangle + (int)order[corner]];
                ref var index = ref CollectionsMarshal.GetValueRefOrAddDefault(known, (vertex, anchor), out var exists);
                if (!exists)
                {
                    if (positions.Count == RenderMesh.MaximumVertexCount)
                        return false;
                    index = (uint)positions.Count;
                    var sample = samples[(int)vertex];
                    positions.Add(source.Positions[(int)vertex]);
                    normals.Add(sample.Normal);
                    if (!source.Colors.IsEmpty)
                        colors.Add(sample.Color);
                    appearance.Add(anchor is { } place
                        ? new(PlanetTriplanarMapping.ToLocalTexels(sample.Point, place), sample.Material | TerrainAppearanceVertex.MappingBit)
                        : new(Vector3.Zero, sample.Material));
                }
                indices[triangle + corner] = index;
            }
        }

        mesh = RenderMesh.CreateWithTerrainNormals(CollectionsMarshal.AsSpan(positions), indices, CollectionsMarshal.AsSpan(colors),
            CollectionsMarshal.AsSpan(normals), CollectionsMarshal.AsSpan(appearance));
        return true;
    }

    /// <summary>Anchors of neighbours mostly differ by a few repeats, which the texture does not show. A raster of 32 makes them equal.</summary>
    private static PlanetTriplanarPoint SharedOrbitAnchor(PlanetTriplanarPoint own, PlanetTriplanarPoint a, PlanetTriplanarPoint b,
        PlanetTriplanarPoint c)
    {
        const long raster = 32, reach = PlanetTriplanarMapping.MaximumLocalTexels / PlanetTriplanarMapping.TexelsPerRepeat - 1;
        const double metersPerRepeat = PlanetTriplanarMapping.TexelsPerRepeat / (double)PlanetTriplanarMapping.TexelsPerMeter;
        var (x, y, z) = (Middle(own.X), Middle(own.Y), Middle(own.Z));
        return Near(a) && Near(b) && Near(c)
            ? PlanetTriplanarMapping.FromCanonical(new(x * metersPerRepeat, y * metersPerRepeat, z * metersPerRepeat)) : own;

        static long Middle(PlanetTexelAxis axis) => (axis.Repeat & -raster) + raster / 2;
        static bool Within(PlanetTexelAxis axis, long middle) => axis.Repeat >= middle - reach && axis.Repeat < middle + reach;
        bool Near(PlanetTriplanarPoint point) => Within(point.X, x) && Within(point.Y, y) && Within(point.Z, z);
    }

    private void RecordSessionOrbitPresent(in RenderFrame frame)
    {
        if (_sessionOrbitTextureView.IsValid && frame.Scene.HasValue)
            Volatile.Write(ref _sessionOrbitPresented, 1);
    }
}
