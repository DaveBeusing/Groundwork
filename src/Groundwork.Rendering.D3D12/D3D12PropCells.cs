using Groundwork.Rendering.Assets;
using Groundwork.Rendering.Textures;

namespace Groundwork.Rendering.D3D12;

/// <summary>Immutable near and far meshes for one WP16 model and material.</summary>
public readonly record struct D3D12PropAsset(PropModel Model, RenderMesh Near, RenderMesh Far)
{
    public bool Transparent { get; init; }
    /// <summary>Require the exact resident prop alpha-mask material. Missing bindings skip the group, never an opaque fallback.</summary>
    public bool AlphaMaskRequired { get; init; }
    /// <summary>Casts a shadow on the terrain in frames that enable prop shadows. Only opaque props can.</summary>
    /// <remarks>The shadow uses the mesh, the range and the alpha mask with which the prop was last drawn.
    /// Props that blend their meshes cast with both.</remarks>
    public bool CastsShadow { get; init; }
    /// <summary>Changes gradually between the near and the far mesh while the distance goes from NearEnter to NearExit
    /// of the model. Only opaque props of a stream with a fade can.</summary>
    /// <remarks>Both meshes are drawn in that range, and every pixel shows one of them. The same distance decides their
    /// shares in the shadow. Each such prop costs two draws and counts twice in the statistics, so keep the range short
    /// for models that stand close together. A frame with more than 256 of them changes the models with the most at once.</remarks>
    public bool BlendsMeshes { get; init; }
    /// <summary>Shows one texture of <see cref="D3D12DiagnosticsOptions.GroundTextures"/> in frames with
    /// <see cref="VolumeCamera.PropSurfaces"/>. Null shows none.</summary>
    /// <remarks>Needs the attributes of both meshes and replaces a material. Their normals may be smooth across edges. One unit of
    /// the texture coordinates is one repeat. Where the opacity of the vertex color marks a leaf, the mesh stays as it is without the texture.</remarks>
    public int? Surface { get; init; }
    /// <summary>Shows one texture with an outline, see <see cref="GroundTexture.Cutout"/>, on the leaves of the model in the same
    /// frames. Null shows none.</summary>
    /// <remarks>Leaves are the triangles whose vertex colors have an opacity of 128 or less. Their texture coordinates place the
    /// outline, and their normals give the light, so normals of a whole crown make it soft. The near sunlight shadow map has the
    /// outline too. Needs the attributes of both meshes and replaces a material.</remarks>
    public int? LeafSurface { get; init; }
    internal bool NamesTexture => Surface is not null || LeafSurface is not null;
    public CookedVertexAttributes? NearAttributes { get; init; }
    public CookedVertexAttributes? FarAttributes { get; init; }
    /// <summary>Lets the near mesh move in frames with <see cref="VolumeCamera.PropWind"/>. Only opaque props without attributes can.</summary>
    /// <remarks>The radius of the model grows to <see cref="PropWindWeights.Radius"/>, so a moving plant is never culled too early.
    /// The movement ends at NearEnter of the model, because the far mesh stands still.</remarks>
    public PropWindWeights? NearWind { get; init; }
}

public readonly record struct D3D12PropStatistics(int UploadBytes, int PayloadBytes, int MetadataBytes, int Draws,
    int Instances, int DeferredCells, long NativeBytes)
{
    /// <summary>Cells in the view that were not drawn because the ground hides them. Needs <see cref="D3D12DiagnosticsOptions.SkipHiddenProps"/>.</summary>
    public int HiddenCells { get; init; }
    /// <summary>All props of these cells, also those beyond the range of their model.</summary>
    public int HiddenInstances { get; init; }
    /// <summary>Draws into the shadow maps. Zero while both maps are reused.</summary>
    public int ShadowDraws { get; init; }
    /// <summary>Props in those draws. A prop inside both maps counts twice.</summary>
    public int ShadowInstances { get; init; }
    /// <summary>Models whose far props are drawn as volumes.</summary>
    public int FarVolumes { get; init; }
}

/// <summary>Opt-in fading of opaque props. The default value turns it off.</summary>
/// <remarks>A cell that had no instances fades in over Duration once it is resident, unless it was staged without a fade.
/// A replaced cell keeps its state.
/// Props also fade out over the last DistanceFraction of their model range. Both dissolve the opaque pixels, so props
/// need no sorting and keep writing depth. Transparent props do not fade.</remarks>
public readonly record struct D3D12PropFade(TimeSpan Duration, float DistanceFraction)
{
    public bool IsEnabled => Duration > TimeSpan.Zero || DistanceFraction > 0;
    internal bool IsValid => Duration >= TimeSpan.Zero && Duration <= TimeSpan.FromMinutes(1) && DistanceFraction is >= 0 and < 1;
}

/// <summary>Bounded prop input shared by the placement producer and a single D3D12 renderer.</summary>
public sealed partial class D3D12PropCells
{
    public const int MaximumUploadBytes = 2 * 1024 * 1024;
    private const int MaximumGpuBytes = 64 * 1024 * 1024;
    // Monitor preserves the same reentrant critical regions without Lock's lazy
    // managed wait-event allocation on the first contention after warmup.
    internal readonly object Gate = new();
    internal readonly PropCellAdmission Admission;
    internal readonly D3D12PropAsset[] Assets;
    internal readonly bool HasTransparentAssets;
    internal readonly bool HasMaterialAssets;
    internal readonly bool HasSurfaceAssets;
    internal readonly ulong WindModels; // One bit per asset.
    internal readonly bool HasLeafAssets;
    internal readonly ulong ShadowCasters; // One bit per asset.
    internal readonly bool HasMaskedShadowCasters;
    internal readonly ulong MeshBlends; // One bit per asset.
    internal readonly RenderPropVolume?[] FarVolumes; // One per asset.
    internal bool HasFarVolumes { get; private set; }
    internal readonly StagedCell[] Ready;
    private int _nextReady;
    internal readonly PropCellLimits Limits;
    internal readonly int InstancesPerCell;
    internal readonly int GeometryBytes;
    internal readonly D3D12PropFade Fade;
    internal PropPublication Publication;
    internal ulong ViewVersion;
    private Guid _world;
    private PropCellKey[] _requiredCells = [];
    private ulong _sceneRevision;
    private bool _trackScenePresentation;
    private PropPublication _presentedPublication;
    private ulong _presentedRevision;
    private ulong _presentedSequence;
    internal bool Attached;
    internal bool Closed;
    internal D3D12PropStatistics Statistics;

    internal readonly record struct StagedCell(PropCellRequest Request, int[] PayloadIndices, bool FadeIn);

    public D3D12PropCells(PropCellLimits limits, int instancesPerCell, ulong seed, uint recipe,
        ReadOnlySpan<D3D12PropAsset> assets)
        : this(limits, instancesPerCell, seed, recipe, assets, fade: default)
    {
    }

    public D3D12PropCells(PropCellLimits limits, int instancesPerCell, ulong seed, uint recipe,
        ReadOnlySpan<D3D12PropAsset> assets, D3D12PropFade fade)
        : this(limits, instancesPerCell, seed, recipe, assets,
            IsPackedSelectionRequested(Environment.GetEnvironmentVariable("GROUNDWORK_WP16_PACKED_SELECTION")), fade)
    {
    }

    internal static bool IsPackedSelectionRequested(string? setting) => setting != "0";

    // Packed frame selection (#114) is the default. Its additional cell data is charged to the same CPU limit.
    // A stream that fits the limit only without that data keeps the per-instance selection.
    internal D3D12PropCells(PropCellLimits limits, int instancesPerCell, ulong seed, uint recipe,
        ReadOnlySpan<D3D12PropAsset> assets, bool packedSelection, D3D12PropFade fade = default)
    {
        if (!fade.IsValid)
            throw new ArgumentOutOfRangeException(nameof(fade));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(instancesPerCell);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limits.Cells);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limits.ResidentInstances);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limits.PendingInstances);
        if (limits.Cells > 4096 || limits.Groups is <= 0 or > 2 * PropCellAdmission.MaximumModels || assets.IsEmpty || assets.Length > limits.Groups / 2 ||
            limits.PendingInstances > 65_536 || limits.ResidentInstances > 65_536 ||
            instancesPerCell > Math.Min(limits.PendingInstances, limits.ResidentInstances) ||
            (limits.Cells + 1L) * instancesPerCell * PropInstanceData.ByteSize > MaximumGpuBytes)
            throw new ArgumentOutOfRangeException(nameof(limits));

        // All validation, optical classification and later native draws use this
        // same bounded immutable copy; caller-owned array changes cannot reclassify it.
        var copiedAssets = assets.ToArray();
        assets = copiedAssets;
        var models = new PropModel[assets.Length];
        Span<PropOpticalModelBounds> opticalModelBounds = stackalloc PropOpticalModelBounds[assets.Length];
        ulong opticalOpaqueModelMask = 0;
        long meshBytes = 0;
        for (var i = 0; i < assets.Length; i++)
        {
            var asset = assets[i];
            if (!asset.Transparent) opticalOpaqueModelMask |= 1UL << i;
            if (asset.Near is null || asset.Far is null)
                throw new ArgumentException("Both prop LOD meshes are required.", nameof(assets));
            if (asset.CastsShadow && asset.Transparent)
                throw new ArgumentException("Transparent props cannot cast shadows.", nameof(assets));
            if (asset.BlendsMeshes && (asset.Transparent || !fade.IsEnabled))
                throw new ArgumentException("Only opaque props of a stream with a fade can blend their meshes.", nameof(assets));
            var hasAttributes = asset.NearAttributes is not null || asset.FarAttributes is not null;
            if (asset.AlphaMaskRequired && !hasAttributes)
                throw new ArgumentException("Alpha-masked props require complete matching attributes for both LODs.", nameof(assets));
            if (asset.NamesTexture && (asset.Surface is < 0 or >= GroundTextureSet.MaximumTextures ||
                asset.LeafSurface is < 0 or >= GroundTextureSet.MaximumTextures || !hasAttributes || asset.AlphaMaskRequired))
                throw new ArgumentException("A prop surface needs a texture of the ground set, attributes for both LODs and no alpha mask.", nameof(assets));
            if (hasAttributes && (asset.Transparent || !asset.Near.TerrainAppearance.IsEmpty || !asset.Far.TerrainAppearance.IsEmpty ||
                !HasCompleteAttributes(asset.NearAttributes, asset.Near.Positions.Length) ||
                !HasCompleteAttributes(asset.FarAttributes, asset.Far.Positions.Length)))
                throw new ArgumentException("Opaque material props require complete matching attributes for both LODs.", nameof(assets));
            if (asset.NearWind is { } wind)
            {
                if (asset.Transparent || hasAttributes || !ReferenceEquals(wind.Mesh, asset.Near) || !asset.Near.PackedNormals.IsEmpty)
                    throw new ArgumentException("Wind weights must belong to the near mesh of an opaque prop without attributes.", nameof(assets));
                WindModels |= 1UL << i;
            }
            for (var lod = 0; lod < 2; lod++)
            {
                var mesh = lod == 0 ? asset.Near : asset.Far;
                var attributes = lod == 0 ? asset.NearAttributes : asset.FarAttributes;
                var radius = (double)asset.Model.Radius;
                if (mesh.Indices.IsEmpty)
                    throw new ArgumentException("Empty prop asset.", nameof(assets));
                foreach (var vertex in mesh.Positions)
                    if ((double)vertex.X * vertex.X + (double)vertex.Y * vertex.Y + (double)vertex.Z * vertex.Z > radius * radius)
                        throw new ArgumentException("Prop radius must enclose both LOD meshes.", nameof(assets));
                var bytes = (lod == 0 ? GpuDevice.PropWindBytes(asset.NearWind) : 0) +
                    (long)mesh.Positions.Length * (mesh.PackedNormals.IsEmpty ? 16 : 20) + 4L * mesh.Indices.Length +
                    (attributes is null ? 0 : (long)attributes.VertexCount * GpuDevice.PropAttributeVertexStride);
                meshBytes += bytes;
                if (bytes > MaximumUploadBytes - 16L * limits.ResidentInstances)
                    throw new ArgumentException("A prop mesh exceeds the per-frame upload slice.", nameof(assets));
            }
            // Geometry is immutable RenderMesh-owned data, not caller descriptors.
            if (!PropOpticalModelBounds.TryCreate(asset.Near, asset.Far, out opticalModelBounds[i]))
                throw new ArgumentException("Both prop LODs require finite geometry bounds.", nameof(assets));
            if (asset.NearWind is { } moving)
            {
                copiedAssets[i] = asset with { Model = asset.Model with { Radius = Math.Max(asset.Model.Radius, moving.Radius) } };
                opticalModelBounds[i] = opticalModelBounds[i].Enclosing(moving.Radius);
            }
            models[i] = copiedAssets[i].Model;
        }

        GpuDevice.MeasurePropAttributeCpuMemory(assets, out var attributeSource, out var attributeHeaders);

        var blends = copiedAssets.Any(static asset => asset.BlendsMeshes);
        for (var i = 0; i < copiedAssets.Length; i++)
            if (copiedAssets[i].CastsShadow)
            {
                ShadowCasters |= 1UL << i;
                HasMaskedShadowCasters |= copiedAssets[i].AlphaMaskRequired;
            }

        // Include the resident payload and visibility records, both reference tables,
        // provisional indices, stable grouping and LOD scratch. Pending records have no visibility tables.
        var cpuBytes = meshBytes + attributeSource + attributeHeaders + 128L * limits.PendingInstances + 224L * limits.ResidentInstances + 768L * limits.Cells +
            PropCellAdmission.SelectionOrderUpperBoundBytes(limits, assets.Length) + 32L * limits.Cells + 72 +
            GpuPropPositionProfile.FixedCpuUpperBoundBytes +
            PropOpticalModelBounds.RetainedUpperBoundBytes(assets.Length) +
            (fade.IsEnabled ? GpuDevice.PropFadeCpuUpperBoundBytes(limits, assets.Length, blends) : 0);
        if (cpuBytes > MaximumGpuBytes)
            throw new ArgumentOutOfRangeException(nameof(limits));
        // Keeping the casters together is the last choice, so the blend of the meshes counts before it.
        var packedBytes = PropCellAdmission.PackedSelectionUpperBoundBytes(limits, assets.Length) +
            (blends ? PropCellAdmission.MeshBlendUpperBoundBytes(limits) : 0);
        packedSelection &= cpuBytes + packedBytes <= MaximumGpuBytes;
        if (packedSelection) cpuBytes += packedBytes;
        // Without the table the casters are found instance by instance, which takes longer and gives the same shadows.
        var shadowTable = ShadowCasters != 0 && cpuBytes + PropCellAdmission.ShadowTableUpperBoundBytes(limits) <= MaximumGpuBytes;
        var payloadBytes = (limits.Cells + 1L) * instancesPerCell * PropInstanceData.ByteSize;
        if (meshBytes + payloadBytes + 16L * limits.ResidentInstances + 128 * 1024 > MaximumGpuBytes)
            throw new ArgumentOutOfRangeException(nameof(limits));
        GeometryBytes = (int)meshBytes;
        Admission = new(limits, seed, recipe, models, opticalOpaqueModelMask, opticalModelBounds);
        if (packedSelection) Admission.EnablePackedSelection();
        if (fade.IsEnabled) Admission.EnableFade();
        if (packedSelection && blends) Admission.EnableMeshBlend(); // The per-instance selection changes meshes at once.
        if (shadowTable) Admission.EnableShadowTable(ShadowCasters);
        Fade = fade;
        Limits = limits;
        InstancesPerCell = instancesPerCell;
        Assets = copiedAssets;
        HasTransparentAssets = Assets.Any(static asset => asset.Transparent);
        HasMaterialAssets = Assets.Any(static asset => asset is { NearAttributes: not null, NamesTexture: false });
        HasSurfaceAssets = Assets.Any(static asset => asset.NamesTexture);
        HasLeafAssets = Assets.Any(static asset => asset.LeafSurface is not null);
        for (var i = 0; i < Assets.Length; i++)
            if (Assets[i].BlendsMeshes && packedSelection) MeshBlends |= 1UL << i;
        Ready = new StagedCell[limits.PendingCells];
        FarVolumes = new RenderPropVolume?[Assets.Length];
    }

    private static bool HasCompleteAttributes(CookedVertexAttributes? attributes, int count) =>
        attributes is not null && attributes.VertexCount == count && attributes.Normals.Length == count &&
        attributes.TexCoord0.Length == count && attributes.Tangents.Length == count;

    /// <summary>Draws the far props of a model as a small volume instead of its far mesh.</summary>
    /// <remarks>Most triangles of a far crown are narrower than a pixel and flicker. The volume holds their mean coverage,
    /// color and direction. Create it in the background and call this from any thread, once per model. The far mesh stays
    /// until the volume is on the device, which takes three frames, and for good if the device has no room for it. All
    /// volumes together may take 16 MiB there. Distances, fades and blends stay as they are, and shadows keep the far mesh. A model keeps its far mesh too once it has an
    /// instance so large that the eye could be inside of its bounds at NearEnter.</remarks>
    /// <exception cref="ArgumentException">The stream has no such model, its near mesh is not the source of the volume, it is
    /// transparent or has vertex attributes, or its near mesh ends closer than two radii.</exception>
    public void SetFarVolume(uint model, uint material, RenderPropVolume volume)
    {
        ArgumentNullException.ThrowIfNull(volume);
        var index = Array.FindIndex(Assets, asset => asset.Model.Model == model && asset.Model.Material == material);
        if (index < 0)
            throw new ArgumentException("The prop stream has no such model.", nameof(model));
        ref readonly var target = ref Assets[index];
        if (!ReferenceEquals(target.Near, volume.Source))
            throw new ArgumentException("The prop volume belongs to another near mesh.", nameof(volume));
        if (target.Transparent || target.AlphaMaskRequired || target.NearAttributes is not null)
            throw new ArgumentException("Only opaque props without vertex attributes can be drawn as a volume.", nameof(model));
        // The volume is drawn through the sides of its bounds that face the eye, so the eye must stay outside.
        if (target.Model.NearEnter < 2 * target.Model.Radius)
            throw new ArgumentException("A prop volume must begin at least two radii away.", nameof(model));
        lock (Gate)
        {
            if (Closed)
                return;
            if (FarVolumes[index] is not null)
                throw new InvalidOperationException("The model has a volume already.");
            FarVolumes[index] = volume;
            HasFarVolumes = true;
        }
    }

    public void Publish(PropPublication publication, ReadOnlySpan<PropCellKey> coverage, IReadOnlySet<PropCellKey>? invalidated = null)
    {
        if (coverage.Length > Limits.Cells)
            throw new ArgumentException("Prop coverage exceeds cell capacity.", nameof(coverage));
        var covered = coverage.ToArray();
        HashSet<PropCellKey>? excluded = null;
        if (invalidated is not null)
        {
            excluded = new(covered.Length);
            foreach (var cell in covered)
                if (invalidated.Contains(cell))
                    excluded.Add(cell);
        }

        lock (Gate)
        {
            if (Closed)
                return;
            if (_world != Guid.Empty && publication.World != _world)
                throw new ArgumentException("Prop publication belongs to a different world.", nameof(publication));
            Admission.Publish(publication, covered, excluded);
            Publication = publication;
            Array.Clear(Ready);
            _trackScenePresentation = false;
            _requiredCells = [];
            RequiredDraw = null;
            _presentedSequence = 0;
            ViewVersion++;
        }
    }

    /// <summary>Change prop coverage inside the current terrain cut and request a scene presentation receipt.</summary>
    /// <remarks>If requiredDraw is supplied, that cell must issue a draw in the presented frame.
    /// This does not measure pixel visibility after depth testing.</remarks>
    public bool TryReviseCoverage(PropPublication publication, PropCellKey[] coverage, PropCellKey[] invalidated,
        PropCellKey[] required, ulong sceneRevision, PropCellKey? requiredDraw = null)
    {
        ArgumentNullException.ThrowIfNull(coverage);
        ArgumentNullException.ThrowIfNull(invalidated);
        ArgumentNullException.ThrowIfNull(required);
        if (coverage.Length > Limits.Cells || required.Length > coverage.Length || invalidated.Length > Limits.Cells)
            return false;
        var covered = coverage.ToHashSet();
        var excluded = invalidated.ToHashSet();
        var requiredCells = (PropCellKey[])required.Clone();
        if (requiredCells.Any(cell => !covered.Contains(cell)) ||
            requiredDraw is { } draw && !requiredCells.Contains(draw))
            return false;

        lock (Gate)
        {
            if (Closed || Publication != publication || !publication.IsValid ||
                _trackScenePresentation && sceneRevision <= _sceneRevision)
                return false;
            Admission.ReviseCoverage(covered, excluded);
            for (var i = 0; i < Ready.Length; i++)
                if (Ready[i].Request.Generation != 0 && !Admission.IsCurrent(Ready[i].Request))
                    Ready[i] = default;
            _requiredCells = requiredCells;
            RequiredDraw = requiredDraw;
            _sceneRevision = sceneRevision;
            _trackScenePresentation = true;
            _presentedSequence = 0;
            ViewVersion++;
            return true;
        }
    }

    internal PropCellKey? RequiredDraw { get; private set; }

    // Tracked scenes may require a draw and a new presentation receipt.
    internal bool CanReuseColor => !_trackScenePresentation && Admission.Usage.PendingCells == 0;

    /// <summary>Read an actual successful Present receipt for a coherent prop scene.</summary>
    public bool HasPresentedScene(PropPublication publication, ulong sceneRevision, ulong minimumSequence)
    {
        lock (Gate)
            return !Closed && _presentedSequence != 0 && _presentedSequence >= minimumSequence &&
                _presentedRevision == sceneRevision && _presentedPublication == publication;
    }

    internal bool TryGetCompleteScene(out ulong sceneRevision)
    {
        sceneRevision = _sceneRevision;
        if (!_trackScenePresentation)
            return false;
        foreach (var cell in _requiredCells)
            if (!Admission.HasResident(cell))
                return false;
        return true;
    }

    internal void ObserveScenePresent(PropPublication publication, ulong sceneRevision, ulong viewVersion, ulong sequence)
    {
        lock (Gate)
        {
            if (Closed || !_trackScenePresentation || ViewVersion != viewVersion || Publication != publication ||
                _sceneRevision != sceneRevision)
                return;
            _presentedPublication = publication;
            _presentedRevision = sceneRevision;
            _presentedSequence = sequence;
        }
    }

    public PropCellResult TryRequest(PropCellKey cell, int maxInstances, out PropCellRequest request)
    {
        lock (Gate)
        {
            request = default;
            return Closed ? PropCellResult.Stale : maxInstances > InstancesPerCell ? PropCellResult.Quota :
                Admission.TryRequest(cell, maxInstances, out request);
        }
    }

    /// <summary>Transfer the result after worker exit and terrain lease release.</summary>
    /// <param name="fadeIn">False shows a new cell at once, for example because another cell showed its props until now.
    /// It has no effect on a replacement and on a stream without a fade.</param>
    public PropCellResult TryStage(PropCellRequest request, PropPoint origin, ReadOnlySpan<PropPlacement> instances, bool fadeIn = true)
    {
        lock (Gate)
        {
            if (Closed)
                return PropCellResult.Stale;
            var result = Admission.TryStage(request, origin, instances);
            if (result == PropCellResult.Accepted)
            {
                try
                {
                    // Continue behind the last staged cell. A search from the start would pass the whole batch for each cell.
                    var slot = Array.IndexOf(Ready, default, _nextReady);
                    if (slot < 0)
                        slot = Array.IndexOf(Ready, default, 0, _nextReady);
                    Ready[slot] = new(request, new int[instances.Length], fadeIn);
                    _nextReady = slot + 1;
                }
                catch
                {
                    Admission.TryCancel(request);
                    throw;
                }
            }
            return result;
        }
    }

    public bool CompleteWorker(PropCellRequest request)
    {
        lock (Gate)
            return Admission.CompleteWorker(request);
    }

    public bool TryCancel(PropCellRequest request)
    {
        lock (Gate)
        {
            if (Closed || !Admission.TryCancel(request))
                return false;
            for (var i = 0; i < Ready.Length; i++)
            {
                if (Ready[i].Request != request)
                    continue;
                Ready[i] = default;
                ViewVersion++;
                break;
            }
            return true;
        }
    }

    public bool TryEvict(PropCellKey cell)
    {
        lock (Gate)
        {
            if (Closed || !Admission.TryEvict(cell))
                return false;
            for (var i = 0; i < Ready.Length; i++)
                if (Ready[i].Request.Cell == cell)
                    Ready[i] = default;
            ViewVersion++;
            return true;
        }
    }

    public D3D12PropStatistics ReadStatistics()
    {
        lock (Gate)
            return Statistics;
    }

    internal void BindWorld(Guid world)
    {
        if (Publication.World != Guid.Empty && Publication.World != world)
            throw new InvalidOperationException("The prop stream belongs to a different world.");
        _world = world;
    }

    internal void Close()
    {
        lock (Gate)
        {
            Closed = true;
            Admission.Close();
            Array.Clear(Ready);
            ViewVersion++;
        }
    }
}
