using Groundwork.Rendering.Textures;
using TerraFX.Interop.DirectX;

namespace Groundwork.Rendering.D3D12;

/// <summary>Retains native resources across consecutive renderers on the same adapter.</summary>
/// <remarks>Only one renderer can use the session at a time. Each renderer must settle its submissions before detaching.
/// The first session of a process also compiles the renderer stop in the background.</remarks>
public sealed unsafe class D3D12DeviceSession : IDisposable
{
    private readonly Lock _gate = new();
    private readonly string? _queueName;
    private ID3D12Device* _device;
    private ID3D12CommandQueue* _queue;
    private ID3D12RootSignature* _skyRoot;
    private ID3D12PipelineState* _skyPipeline;
    private D3D12SharedSkyTable? _sharedSkyTable;
    private nint[]?[]? _atlasPipelineSets;
    private ID3D12RootSignature* _skyLookupRoot;
    private ID3D12PipelineState* _skyLookupGraphics;
    private ID3D12PipelineState* _skyLookupCompute;
    private ID3D12Resource* _parkedSkyLookupFields;
    private ID3D12DescriptorHeap* _parkedSkyLookupViews;
    private Guid _previewDebugIdentity;
    private string?[]? _previewDebugNames;
    private Dictionary<nint, ulong>? _directRetentionIdentities;
    private ulong _parkedSkyLookupBytes;
    private ulong _parkedSkyLookupStamp;
    private ulong _nextSkyLookupStamp;
    private bool _parkedSkyLookupConfirmed;
    private D3D12AdapterInfo? _adapter;
    private bool _attached;
    private bool _disposed;
    private ulong _attachmentStamp;
    private ulong _retiredOrbitalPresentStamp;
    private object? _retiredOrbitalWindow;
    // The linear image behind the last present of an orbital renderer, until the next renderer draws its interface over it.
    private ID3D12Resource* _orbitalSceneImage;
    private D3D12SceneColorOutput? _orbitalSceneOutput;
    // Its edges are already smooth, so the edge filter must not run over it again.
    private bool _orbitalSceneSmoothed;
    private ulong _orbitalSceneStamp;

    public D3D12DeviceSession(D3D12DiagnosticsOptions diagnostics = default, bool useWarp = false)
        : this(diagnostics, useWarp, reuseDirectQueue: false) { }

    /// <summary>Optionally retains the direct queue along with the device. Dispose the session to release its references.</summary>
    public D3D12DeviceSession(D3D12DiagnosticsOptions diagnostics, bool useWarp, bool reuseDirectQueue)
    {
        Diagnostics = diagnostics;
        UseWarp = useWarp;
        if (reuseDirectQueue)
            _queueName = $"Groundwork retained direct queue {Guid.NewGuid():N}";
        RendererStopPreparation.Start();
    }

    internal D3D12DiagnosticsOptions Diagnostics { get; }
    internal bool UseWarp { get; }
    /// <summary>The set behind the retained ground textures.</summary>
    internal GroundTextureSet? RetainedGroundTextures { get; set; }

    /// <summary>Opaque identity used to correlate this session's handoff and terminal reports.</summary>
    public Guid RetentionIdentity
    {
        get
        {
            lock (_gate)
            {
                if (_previewDebugIdentity == Guid.Empty)
                    _previewDebugIdentity = Guid.NewGuid();
                return _previewDebugIdentity;
            }
        }
    }

    /// <summary>Native texture backing owned by the session between opted-in sky lookup owners.</summary>
    /// <remarks>Active or retiring LUT resources are tracked by the attached renderer. This
    /// count covers only the parked array, without descriptor or other driver backing.</remarks>
    public ulong ParkedSkyLookupBytes
    {
        get
        {
            lock (_gate)
                return _parkedSkyLookupBytes;
        }
    }
    internal void RetainSharedSkyTable(D3D12SharedSkyTable table)
    {
        lock (_gate)
        {
            if (_disposed || !_attached || ReferenceEquals(_sharedSkyTable, table))
                return;
            table.RetainReady();
            _sharedSkyTable?.Release();
            _sharedSkyTable = table;
        }
    }

    internal ulong RetainedSharedSkyBytesForTests
    {
        get
        {
            lock (_gate)
                return _sharedSkyTable?.AllocatedBytes ?? 0;
        }
    }

    internal readonly record struct NamedPreviewObject(D3D12_MESSAGE_ID Kind, string Name)
    {
        internal D3D12RetainedDirectObject? DirectObject { get; init; }
    }

    internal readonly record struct RetainedDebugObjects(string? Queue, NamedPreviewObject[] Preview,
        D3D12DirectRetentionSnapshot DirectRetention);

    internal enum AtlasPipelineSet
    {
        Solar,
        Prefilter,
        Rates,
        MeshCorrection,
        SingleDrawRates,
        FusedColor,
        FusedLitRoot,
        FusedShadow,
        FusedAppearance,
        FusedAppearanceShadow,
        FusedPbr,
        FusedPbrShadow,
        ParallelChart,
        AirOnlyChart,
        PrefilterGraphics,
        Classifier,
        PrefilterGraphicsRoot,
        DirectSunlit,
        TemporalForegroundClouds,
        VolumeForeground,
        SceneColorSky,
        SceneOutput,
        VolumeOptical,
        CloudNoise,
        UserInterface,
        GroundTextures,
        Water,
        WaterOptical,
        WaterColor,
        SimpleWaterColor,
        SimpleWaterOptical,
        Mirror,
        MirrorWaterColor,
        MirrorWaterOptical,
        GroundMirror,
        GroundMirrorOptical,
        Rain,
        Snow,
        PropShadow,
        PropShadowFade,
        PropShadowMask,
        Terrain,
        TerrainShadow,
        Props,
        PropFade,
        Occlusion,
        OcclusionOptical,
        PropReceiver,
        PropReceiverFade,
        NearLight,
        NearLightOptical,
        PropShadowLeaves,
        // In the order of GpuDevice.PropSurfaceVariant.
        PropSurface,
        PropLeaves,
        PropReceiverSurface,
        PropReceiverLeaves,
        PropSurfaceFade,
        PropLeavesFade,
        PropReceiverSurfaceFade,
        PropReceiverLeavesFade,
        Count,
    }

    private enum PreviewRole
    {
        DirectRoot,
        DirectDraw,
        LookupRoot,
        LookupDraw,
        LookupCompute,
        LookupFields,
        LookupViews,
        SceneImage,
        Count,
    }

    internal RetainedDebugObjects CaptureRetainedDebugObjects()
    {
        lock (_gate)
        {
            var queue = _queue == null ? null : _queueName;
            if (_previewDebugIdentity == Guid.Empty)
                _previewDebugIdentity = Guid.NewGuid();
            var complete = true;
            var variants = D3D12DirectSkyVariants.None;
            var direct = new Dictionary<nint, D3D12RetainedDirectObject>();
            if (_skyRoot != null || _skyPipeline != null)
            {
                variants |= D3D12DirectSkyVariants.Base;
                complete &= _skyRoot != null && _skyPipeline != null;
                Expect((nint)_skyRoot, D3D12RetainedObjectKind.RootSignature, D3D12DirectRetentionRole.BaseRoot);
                Expect((nint)_skyPipeline, D3D12RetainedObjectKind.GraphicsPipeline, D3D12DirectRetentionRole.BasePipeline);
            }
            var directOnly = _skyLookupRoot == null && _skyLookupGraphics == null && _skyLookupCompute == null &&
                _parkedSkyLookupFields == null && _parkedSkyLookupViews == null && _sharedSkyTable is null &&
                _orbitalSceneImage == null;
            if (_atlasPipelineSets is { } retainedSets)
            {
                for (var index = 0; index < retainedSets.Length; index++)
                {
                    if (retainedSets[index] is not { } pair)
                        continue;
                    if ((AtlasPipelineSet)index != AtlasPipelineSet.DirectSunlit)
                    {
                        directOnly = false;
                        continue;
                    }
                    variants |= D3D12DirectSkyVariants.Sunlit;
                    complete &= pair.Length == 2 && !pair.Contains((nint)0);
                    if (pair.Length > 0)
                        Expect(pair[0], D3D12RetainedObjectKind.RootSignature, D3D12DirectRetentionRole.SunlitRoot);
                    if (pair.Length > 1)
                        Expect(pair[1], D3D12RetainedObjectKind.GraphicsPipeline, D3D12DirectRetentionRole.SunlitPipeline);
                }
            }

            // Only the debug report calls this method. Device creation and
            // normal Preview timing runs do not need to name session objects.
            var preview = new List<NamedPreviewObject>((int)PreviewRole.Count);
            // Different immutable variants can share one native root signature.
            // Name each identity once; role-owned COM references remain independent.
            var namedObjects = new HashSet<nint>();
            Add(PreviewRole.DirectRoot, D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_ROOTSIGNATURE, (ID3D12Object*)_skyRoot);
            Add(PreviewRole.DirectDraw, D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_PIPELINESTATE, (ID3D12Object*)_skyPipeline);
            Add(PreviewRole.LookupRoot, D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_ROOTSIGNATURE, (ID3D12Object*)_skyLookupRoot);
            Add(PreviewRole.LookupDraw, D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_PIPELINESTATE, (ID3D12Object*)_skyLookupGraphics);
            Add(PreviewRole.LookupCompute, D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_PIPELINESTATE, (ID3D12Object*)_skyLookupCompute);
            Add(PreviewRole.LookupFields, D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_RESOURCE,
                (ID3D12Object*)_parkedSkyLookupFields, _parkedSkyLookupStamp);
            Add(PreviewRole.LookupViews, D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_DESCRIPTORHEAP,
                (ID3D12Object*)_parkedSkyLookupViews, _parkedSkyLookupStamp);
            Add(PreviewRole.SceneImage, D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_RESOURCE,
                (ID3D12Object*)_orbitalSceneImage, _orbitalSceneStamp);
            if (_sharedSkyTable is { } table)
                preview.AddRange(table.GetDebugNames());
            if (_atlasPipelineSets is { } sets)
                AddAtlasPipelineDebugNames(sets, preview, namedObjects, direct);
            var expected = direct.Values.ToList();
            if (_queue != null)
            {
                complete &= queue is not null;
                // Four immutable Direct cache identities and one distinct queue slot.
                expected.Add(new(5, D3D12RetainedObjectKind.CommandQueue, D3D12DirectRetentionRole.SessionQueue));
            }
            complete &= preview.Count(item => item.DirectObject.HasValue) == direct.Count;
            var snapshot = new D3D12DirectRetentionSnapshot(_previewDebugIdentity, !_disposed, variants, directOnly,
                complete, expected.AsReadOnly(), Array.Empty<D3D12RetainedDirectObject>());
            return new(queue, preview.ToArray(), snapshot);

            void Expect(nint pointer, D3D12RetainedObjectKind kind, D3D12DirectRetentionRole role)
            {
                if (pointer == 0)
                    return;
                if (direct.TryGetValue(pointer, out var existing))
                {
                    complete &= existing.Kind == kind;
                    direct[pointer] = existing with { Roles = existing.Roles | role };
                    return;
                }
                _directRetentionIdentities ??= [];
                if (!_directRetentionIdentities.TryGetValue(pointer, out var identity))
                {
                    if (_directRetentionIdentities.Count >= 4)
                    {
                        complete = false;
                        return;
                    }
                    identity = (ulong)_directRetentionIdentities.Count + 1;
                    _directRetentionIdentities.Add(pointer, identity);
                }
                direct.Add(pointer, new(identity, kind, role));
            }

            void Add(PreviewRole role, D3D12_MESSAGE_ID kind, ID3D12Object* resource, ulong stamp = 0)
            {
                if (resource == null || !namedObjects.Add((nint)resource))
                    return;
                if (NamePreviewObject(role, resource, stamp) is { } name)
                    preview.Add(new(kind, name)
                    {
                        DirectObject = direct.TryGetValue((nint)resource, out var item) ? item : null,
                    });
            }
        }
    }

    // Only the debug report names these objects. Each set stores its root
    // signatures first, followed by its pipeline state objects.
    private void AddAtlasPipelineDebugNames(nint[]?[] sets, List<NamedPreviewObject> preview, HashSet<nint> namedObjects,
        Dictionary<nint, D3D12RetainedDirectObject> direct)
    {
        if (_previewDebugIdentity == Guid.Empty)
            _previewDebugIdentity = Guid.NewGuid();
        for (var set = 0; set < sets.Length; set++)
        {
            if (sets[set] is not { } objects)
                continue;
            var role = (AtlasPipelineSet)set;
            int rootCount = role switch
            {
                AtlasPipelineSet.Solar or AtlasPipelineSet.FusedColor or AtlasPipelineSet.FusedLitRoot or
                    AtlasPipelineSet.Classifier or AtlasPipelineSet.Rates or AtlasPipelineSet.Prefilter or
                    AtlasPipelineSet.PrefilterGraphicsRoot or AtlasPipelineSet.DirectSunlit or
                    AtlasPipelineSet.TemporalForegroundClouds or AtlasPipelineSet.VolumeForeground or
                    AtlasPipelineSet.SceneColorSky or AtlasPipelineSet.SceneOutput or
                    AtlasPipelineSet.VolumeOptical or AtlasPipelineSet.CloudNoise or AtlasPipelineSet.UserInterface or
                    AtlasPipelineSet.Water or AtlasPipelineSet.Rain or AtlasPipelineSet.PropShadow or
                    AtlasPipelineSet.Terrain or AtlasPipelineSet.Props or AtlasPipelineSet.PropFade or
                    AtlasPipelineSet.Occlusion or AtlasPipelineSet.PropReceiver or
                    AtlasPipelineSet.NearLight or AtlasPipelineSet.Mirror => 1,
                AtlasPipelineSet.MeshCorrection or AtlasPipelineSet.FusedShadow or AtlasPipelineSet.FusedAppearance or
                    AtlasPipelineSet.FusedAppearanceShadow or AtlasPipelineSet.FusedPbr or AtlasPipelineSet.FusedPbrShadow or
                    AtlasPipelineSet.ParallelChart or AtlasPipelineSet.AirOnlyChart or AtlasPipelineSet.PrefilterGraphics or
                    AtlasPipelineSet.SingleDrawRates or AtlasPipelineSet.WaterOptical or AtlasPipelineSet.Snow or
                    AtlasPipelineSet.PropShadowFade or AtlasPipelineSet.PropShadowMask or AtlasPipelineSet.OcclusionOptical or
                    AtlasPipelineSet.PropReceiverFade or AtlasPipelineSet.WaterColor or AtlasPipelineSet.SimpleWaterColor or
                    AtlasPipelineSet.SimpleWaterOptical or AtlasPipelineSet.NearLightOptical or AtlasPipelineSet.PropShadowLeaves or
                    AtlasPipelineSet.PropSurface or AtlasPipelineSet.PropSurfaceFade or
                    AtlasPipelineSet.PropReceiverSurface or AtlasPipelineSet.PropReceiverSurfaceFade or
                    AtlasPipelineSet.PropLeaves or AtlasPipelineSet.PropLeavesFade or
                    AtlasPipelineSet.PropReceiverLeaves or AtlasPipelineSet.PropReceiverLeavesFade or
                    AtlasPipelineSet.MirrorWaterColor or AtlasPipelineSet.MirrorWaterOptical or AtlasPipelineSet.GroundMirrorOptical => 0,
                _ => 2,
            };
            for (var i = 0; i < objects.Length; i++)
            {
                if (!namedObjects.Add(objects[i]))
                    continue;
                var kind = role == AtlasPipelineSet.GroundTextures ? D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_RESOURCE : i < rootCount ? D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_ROOTSIGNATURE
                    : D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_PIPELINESTATE;
                var name = $"|Groundwork retained Preview {_previewDebugIdentity:N}:Atlas:{role}:{i}|";
                fixed (char* value = name)
                {
                    if (((ID3D12Object*)objects[i])->SetName(value).Value >= 0)
                        preview.Add(new(kind, name)
                        {
                            DirectObject = direct.TryGetValue(objects[i], out var item) ? item : null,
                        });
                }
            }
        }
    }

    // Called under the same lock as ownership publication. Delimit the entire
    // session/role/stamp identity so a partial debug name cannot match it.
    private string? NamePreviewObject(PreviewRole role, ID3D12Object* resource, ulong stamp)
    {
        _previewDebugNames ??= new string?[(int)PreviewRole.Count];
        if (_previewDebugNames[(int)role] is { } existing)
            return existing;
        if (_previewDebugIdentity == Guid.Empty)
            _previewDebugIdentity = Guid.NewGuid();
        var name = $"|Groundwork retained Preview {_previewDebugIdentity:N}:{role}:{stamp}|";
        fixed (char* value = name)
            return _previewDebugNames[(int)role] = resource->SetName(value).Value >= 0 ? name : null;
    }

    internal ID3D12Device* Attach(out D3D12AdapterInfo? adapter, out ID3D12CommandQueue* queue,
        bool useParkedSkyLookup = false, bool useSceneImage = false)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_attached)
                throw new InvalidOperationException("The preceding renderer still owns this device session.");
            // A concurrent caller that attaches before the old owner's final
            // cleanup completes must not inherit unconfirmed storage.
            if (!useParkedSkyLookup || !_parkedSkyLookupConfirmed)
                ReleaseParkedSkyLookup();
            _attachmentStamp = checked(_attachmentStamp + 1);
            _attached = true;
            // Only the direct successor of a clean stop can find this image in its window.
            if (!useSceneImage || !FollowsRetiredOrbitalPresent())
                ReleaseOrbitalSceneImage();
            if (_device != null)
                _device->AddRef();
            if (_queue != null)
                _queue->AddRef();
            adapter = _adapter;
            queue = _queue;
            return _device;
        }
    }

    internal void Retain(ID3D12Device* device, ID3D12CommandQueue* queue, D3D12AdapterInfo adapter)
    {
        lock (_gate)
        {
            if (_disposed || _device != null)
                return;
            if (_queueName is not null)
            {
                fixed (char* name = _queueName)
                    GpuNative.Check(queue->SetName(name), "Name retained direct queue");
                queue->AddRef();
                _queue = queue;
            }
            device->AddRef();
            GpuDevice.CountDeviceReference();
            _device = device;
            _adapter = adapter;
        }
    }

    internal void Detach()
    {
        lock (_gate)
        {
            _attached = false;
            // A renderer that never had a surface leaves the image of its predecessor unused.
            if (_orbitalSceneStamp != _attachmentStamp)
                ReleaseOrbitalSceneImage();
        }
    }

    /// <summary>Takes ownership of the image that the window shows. The caller has settled all work on it.</summary>
    internal bool TryParkOrbitalSceneImage(ID3D12Device* device, ID3D12Resource* image, D3D12SceneColorOutput output, bool smoothed)
    {
        lock (_gate)
        {
            if (_disposed || !_attached || device == null || device != _device || image == null || _orbitalSceneImage != null)
                return false;
            (_orbitalSceneOutput, _orbitalSceneSmoothed, _orbitalSceneStamp) = (output, smoothed, _attachmentStamp);
            _orbitalSceneImage = image;
            return true;
        }
    }

    /// <summary>Moves the image to the next renderer. Null if it has another size or would be shown in another way.</summary>
    internal ID3D12Resource* TakeOrbitalSceneImage(ID3D12Device* device, int width, int height, D3D12SceneColorOutput output,
        out bool smoothed)
    {
        smoothed = false;
        lock (_gate)
        {
            if (_orbitalSceneImage == null || _disposed || !_attached || device != _device)
                return null;
            var description = _orbitalSceneImage->GetDesc();
            if (description.Width != (ulong)width || description.Height != (uint)height || _orbitalSceneOutput != output)
            {
                ReleaseOrbitalSceneImage();
                return null;
            }
            var image = _orbitalSceneImage;
            smoothed = _orbitalSceneSmoothed;
            _orbitalSceneImage = null;
            ReleaseOrbitalSceneImage();
            return image;
        }
    }

    private void ReleaseOrbitalSceneImage()
    {
        GpuNative.Release(_orbitalSceneImage);
        if (_previewDebugNames is { } names)
            names[(int)PreviewRole.SceneImage] = null;
        (_orbitalSceneOutput, _orbitalSceneSmoothed, _orbitalSceneStamp) = (null, false, 0);
        _orbitalSceneImage = null;
    }

    internal bool FollowsRetiredOrbitalPresent()
    {
        lock (_gate)
            return _attached && !_disposed && _retiredOrbitalPresentStamp != 0 &&
                _retiredOrbitalPresentStamp == _attachmentStamp - 1;
    }

    // The window keeps the last presented image after its swap chain is released.
    internal bool FollowsRetiredOrbitalPresent(object window)
    {
        lock (_gate)
            return FollowsRetiredOrbitalPresent() && ReferenceEquals(_retiredOrbitalWindow, window);
    }

    internal ulong CurrentAttachmentStamp
    {
        get
        {
            lock (_gate)
                return _attached && !_disposed ? _attachmentStamp : 0;
        }
    }

    internal void ConfirmRetiredOrbitalPresent(ulong stamp, object? window = null)
    {
        lock (_gate)
        {
            if (!_attached && !_disposed && stamp == _attachmentStamp)
            {
                _retiredOrbitalPresentStamp = stamp;
                _retiredOrbitalWindow = window;
            }
        }
    }

    // One immutable sky pipeline per device session. Each attached owner holds
    // its own COM references; command allocators, constants and fences remain
    // owner-local. A session never admits concurrent renderer owners.
    internal bool TryAcquireSkyPipeline(out ID3D12RootSignature* root, out ID3D12PipelineState* pipeline)
    {
        lock (_gate)
        {
            root = null;
            pipeline = null;
            if (_disposed || !_attached || _skyPipeline == null)
                return false;
            _skyRoot->AddRef();
            _skyPipeline->AddRef();
            root = _skyRoot;
            pipeline = _skyPipeline;
            return true;
        }
    }

    internal void RetainSkyPipeline(ID3D12RootSignature* root, ID3D12PipelineState* pipeline)
    {
        lock (_gate)
        {
            if (_disposed || !_attached || _skyPipeline != null)
                return;
            root->AddRef();
            pipeline->AddRef();
            _skyRoot = root;
            _skyPipeline = pipeline;
        }
    }

    // Only complete immutable sets are retained here, including the two ground resources. Target textures,
    // descriptor heaps, rate images, and command/queue state stay owner-local.
    internal bool TryAcquireAtlasPipelines(ID3D12Device* device, AtlasPipelineSet set, Span<nint> destination)
    {
        lock (_gate)
        {
            if (_disposed || !_attached || _device != device || _atlasPipelineSets?[(int)set] is not { } retained)
                return false;
            if (retained.Length != destination.Length)
                throw new ArgumentException("The destination must match the retained atlas pipeline set.", nameof(destination));
            retained.CopyTo(destination);
            foreach (nint item in retained)
                ((ID3D12Object*)item)->AddRef();
            return true;
        }
    }

    internal void RetainAtlasPipelines(ID3D12Device* device, AtlasPipelineSet set, ReadOnlySpan<nint> objects)
    {
        lock (_gate)
        {
            if (_disposed || !_attached || _device != device || _atlasPipelineSets?[(int)set] is not null)
                return;
            if (objects.IsEmpty || objects.Contains((nint)0))
                throw new ArgumentException("Only a complete atlas pipeline set can be retained.", nameof(objects));
            _atlasPipelineSets ??= new nint[]?[(int)AtlasPipelineSet.Count];
            var retained = objects.ToArray();
            foreach (nint item in retained)
                ((ID3D12Object*)item)->AddRef();
            _atlasPipelineSets[(int)set] = retained;
        }
    }

    // The lookup ABI has UAV/SRV tables and a compute PSO. Keep its complete
    // immutable triplet separate from the direct sky cache and the optional
    // retired, exclusively owned lookup storage slot below.
    internal bool TryAcquireSkyLookupPipelines(out ID3D12RootSignature* root,
        out ID3D12PipelineState* graphics, out ID3D12PipelineState* compute)
    {
        lock (_gate)
        {
            root = null;
            graphics = null;
            compute = null;
            if (_disposed || !_attached || _skyLookupRoot == null || _skyLookupGraphics == null || _skyLookupCompute == null)
                return false;
            _skyLookupRoot->AddRef();
            _skyLookupGraphics->AddRef();
            _skyLookupCompute->AddRef();
            root = _skyLookupRoot;
            graphics = _skyLookupGraphics;
            compute = _skyLookupCompute;
            return true;
        }
    }

    internal void RetainSkyLookupPipelines(ID3D12RootSignature* root,
        ID3D12PipelineState* graphics, ID3D12PipelineState* compute)
    {
        if (root == null || graphics == null || compute == null)
            throw new ArgumentException("The lookup cache requires a complete pipeline triplet.");
        lock (_gate)
        {
            if (_disposed || !_attached || _skyLookupRoot != null)
                return;
            root->AddRef();
            graphics->AddRef();
            compute->AddRef();
            _skyLookupRoot = root;
            _skyLookupGraphics = graphics;
            _skyLookupCompute = compute;
        }
    }

    // Move the complete bundle only under the existing exclusive attachment.
    // The caller has verified native retirement and the array is back in UAV state.
    internal ulong TryParkSkyLookup(ID3D12Device* device, ID3D12Resource* fields,
        ID3D12DescriptorHeap* views, ulong bytes)
    {
        lock (_gate)
        {
            if (_disposed || !_attached || device == null || device != _device ||
                fields == null || views == null || bytes is 0 or > GpuDevice.SkyLookupStorageLimit ||
                _parkedSkyLookupFields != null || _nextSkyLookupStamp == ulong.MaxValue)
                return 0;
            _parkedSkyLookupFields = fields;
            _parkedSkyLookupViews = views;
            _parkedSkyLookupBytes = bytes;
            return _parkedSkyLookupStamp = ++_nextSkyLookupStamp;
        }
    }

    internal bool TryTakeSkyLookup(ID3D12Device* device, out ID3D12Resource* fields,
        out ID3D12DescriptorHeap* views, out ulong bytes)
    {
        lock (_gate)
        {
            fields = null;
            views = null;
            bytes = 0;
            if (_disposed || !_attached || device != _device || !_parkedSkyLookupConfirmed)
                return false;
            fields = _parkedSkyLookupFields;
            views = _parkedSkyLookupViews;
            bytes = _parkedSkyLookupBytes;
            ClearParkedSkyLookup();
            return true;
        }
    }

    internal void ConfirmParkedSkyLookup(ulong stamp)
    {
        lock (_gate)
        {
            if (!_disposed && !_attached && stamp != 0 && stamp == _parkedSkyLookupStamp)
                _parkedSkyLookupConfirmed = true;
        }
    }

    internal void DiscardParkedSkyLookup(ulong expectedStamp = 0)
    {
        lock (_gate)
        {
            if (expectedStamp == 0 || expectedStamp == _parkedSkyLookupStamp)
                ReleaseParkedSkyLookup();
        }
    }

    private void ReleaseParkedSkyLookup()
    {
        GpuNative.Release(_parkedSkyLookupViews);
        GpuNative.Release(_parkedSkyLookupFields);
        ClearParkedSkyLookup();
    }

    private void ClearParkedSkyLookup()
    {
        if (_previewDebugNames is { } names)
        {
            names[(int)PreviewRole.LookupFields] = null;
            names[(int)PreviewRole.LookupViews] = null;
        }
        _parkedSkyLookupFields = null;
        _parkedSkyLookupViews = null;
        _parkedSkyLookupBytes = 0;
        _parkedSkyLookupStamp = 0;
        _parkedSkyLookupConfirmed = false;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _retiredOrbitalWindow = null;
            _sharedSkyTable?.Release();
            _sharedSkyTable = null;
            ReleaseParkedSkyLookup();
            ReleaseOrbitalSceneImage();
            if (_atlasPipelineSets is { } sets)
            {
                foreach (var retained in sets)
                {
                    if (retained is null)
                        continue;
                    foreach (nint item in retained)
                        ((ID3D12Object*)item)->Release();
                }
                _atlasPipelineSets = null;
            }
            if (_skyPipeline != null)
                _skyPipeline->Release();
            if (_skyRoot != null)
                _skyRoot->Release();
            _skyPipeline = null;
            _skyRoot = null;
            _directRetentionIdentities = null;
            if (_skyLookupCompute != null)
                _skyLookupCompute->Release();
            if (_skyLookupGraphics != null)
                _skyLookupGraphics->Release();
            if (_skyLookupRoot != null)
                _skyLookupRoot->Release();
            _skyLookupCompute = _skyLookupGraphics = null;
            _skyLookupRoot = null;
            if (_queue != null)
                _queue->Release();
            if (_device != null)
            {
                _device->Release();
                GpuDevice.UncountDeviceReference();
            }
            _queue = null;
            _device = null;
            _adapter = null;
        }
    }
}
