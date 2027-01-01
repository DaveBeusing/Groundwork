using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Numerics;
using Groundwork.Voxels;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    internal D3D12PropCells? PropStream;
    internal VolumePublicationInfo? PropTerrain;
    internal bool AllowPropUploads = true;
    private ID3D12RootSignature* _propRoot;
    private ID3D12PipelineState* _propPipeline;
    private ID3D12PipelineState* _transparentPropPipeline;
    private ID3D12Resource* _propData;
    private ID3D12Resource* _propGeometry;
    private byte* _propMapped;
    private byte* _propGeometryMapped;
    private PackedMesh[]? _propMeshes;
    private VisibleProp[]? _visibleProps;
    private int[]?[] _propResidentPayloads = [];
    private PropUpload[] _propUploads = [];
    private int[] _propFreePayloads = [];
    private int _propFreeCount;
    private int[] _propCandidateBySlot = [];
    private int[] _propPreparedUploads = [];
    private int _propPreparedCount;
    private int _propNextReady;
    private D3D12PropCells? _propFrameStream;
    private ulong _propFrameVersion;
    private bool _propAdmissionPrepared;
    private bool _propReportPendingWorkers;
    private bool _propReportReady;
    private bool _requiredPropDrawIncluded;
    private D3D12PropStatistics? _propFrameStatistics;
    private ulong? _propUploadSequence;
    private int _propPayloadWritten;
    private int _propMetadataWritten;
    private PropReference[] _propReferences = [];
    private PropReference[] _propWrittenReferences = [];
    private int _propWrittenReferenceCount;
    private long _propWrittenReferenceStamp;
    private bool _propUnavailable;
    internal Action? PropInitializationForTests;
    private int _propMeshCursor;
    private int _propGeometryOffset;
    private int _nextPropRequest;
    private int _propPayloadCapacity;
    private long _propNativeBytes;
    private SubmittedPropScene? _submittedPropScene;
    private GroundHorizon? _propHorizon;
    private int _propHiddenCells, _propHiddenInstances;

    private readonly record struct SubmittedPropScene(D3D12PropCells Stream, PropPublication Publication,
        ulong Revision, ulong ViewVersion, ulong Sequence);

    internal readonly record struct PropColorKey(D3D12PropCells Stream, ulong ViewVersion, ulong ResidentRevision, int Volumes);

    private PropColorKey? ReadReusablePropColor()
    {
        if (_propUnavailable || _propFadeRunning || _propMeshes is null || _propMeshCursor != _propMeshes.Length ||
            PropStream is not { } stream || PropTerrain is not { } terrain)
            return null;

        lock (stream.Gate)
            return CanDrawProps(stream, terrain) && stream.CanReuseColor && !HasWaitingPropVolumes(stream)
                ? new(stream, stream.ViewVersion, stream.Admission.ResidentColorRevision, ReadyPropVolumes)
                : null;
    }

    private readonly record struct PropReference(Vector3 Offset, uint Payload)
    {
        public bool Equals(PropReference other) => Offset.Equals(other.Offset) && Payload == other.Payload;
        public override int GetHashCode() => unchecked(Offset.GetHashCode() * -1521134295 + Payload.GetHashCode());
    }

    private struct PropUpload(PropCellRequest request, int slot, int[] payload)
    {
        internal readonly PropCellRequest Request = request;
        internal readonly int Slot = slot;
        internal readonly int[] Payload = payload;
        internal int Written;
    }

    internal bool HasReadyPropUploads(in RenderScene scene, in VolumePublicationInfo terrain)
    {
        if (_propUnavailable || PropStream is not { } stream || scene.PropOrigin is not { IsValid: true } ||
            !scene.PropEye.IsValid)
            return false;

        lock (stream.Gate)
        {
            if (!CanDrawProps(stream, terrain))
                return false;
            foreach (var candidate in stream.Ready)
            {
                if (candidate.Request.Generation != 0 &&
                    stream.Admission.ReadStagedLength(candidate.Request, out _, out _) == PropCellResult.Accepted)
                    return true;
            }
            return false;
        }
    }

    private static bool CanDrawProps(D3D12PropCells stream, in VolumePublicationInfo terrain) =>
        !stream.Closed && stream.Publication.RendererEpoch == terrain.View.RendererEpoch &&
        stream.Publication.TerrainRevision == terrain.TerrainRevision &&
        stream.Publication.CoverageGeneration == terrain.Generation;

    // Hold the stream gate through this check and recording so the admitted
    // cut cannot grow between the bound and selection of visible instances.
    private bool CanFuseWithProps(in RenderScene scene, GpuTarget target)
    {
        if (PropStream is not { } stream || PropTerrain is not { } terrain || !CanDrawProps(stream, terrain))
            return true;

        var admission = stream.Admission;
        return IsPropDepthBeforeFusedSky(scene, target.Width, target.Height,
            admission.MaximumModelRange + admission.MaximumAcceptedScaledRadius);
    }

    internal static bool IsPropDepthBeforeFusedSky(in RenderScene scene, int width, int height, double reach)
    {
        if (scene.PropOrigin is not { IsValid: true } origin || !scene.PropEye.IsValid || width <= 0 || height <= 0)
            return false;

        var eye = scene.PropEye.RelativeTo(origin);
        var lens = Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView,
            (float)width / height, scene.NearPlane, scene.FarPlane);
        var projection = scene.View * lens;
        // Keep a raster-depth margin below the fused background at 0x3f7fffff.
        const double maximumDepth = 1.0 - 16.0 / 16_777_216;
        var x = projection.M13 - maximumDepth * projection.M14;
        var y = projection.M23 - maximumDepth * projection.M24;
        var z = projection.M33 - maximumDepth * projection.M34;
        var w = projection.M43 - maximumDepth * projection.M44;
        var planeMaximum = x * eye.X + y * eye.Y + z * eye.Z + w + reach * Math.Sqrt(x * x + y * y + z * z);

        // Both clip dots use the same reconstructed vertex. Charge its position
        // error against the combined plane, then bound each dot's rounding.
        // Admission allows up to 4096 units of placement offset per axis.
        const double arithmeticMargin = 64.0 / 16_777_216;
        var extentX = Math.Abs(eye.X) + reach;
        var extentY = Math.Abs(eye.Y) + reach;
        var extentZ = Math.Abs(eye.Z) + reach;
        var errorX = arithmeticMargin * (extentX + 4096);
        var errorY = arithmeticMargin * (extentY + 4096);
        var errorZ = arithmeticMargin * (extentZ + 4096);
        var boundX = extentX + errorX;
        var boundY = extentY + errorY;
        var boundZ = extentZ + errorZ;
        var positionError = Math.Abs(x) * errorX + Math.Abs(y) * errorY + Math.Abs(z) * errorZ;
        var clipZ = Math.Abs(projection.M13) * boundX + Math.Abs(projection.M23) * boundY +
            Math.Abs(projection.M33) * boundZ + Math.Abs(projection.M43);
        var clipW = Math.Abs(projection.M14) * boundX + Math.Abs(projection.M24) * boundY +
            Math.Abs(projection.M34) * boundZ + Math.Abs(projection.M44);
        const double maximumMagnitude = float.MaxValue / 16.0;
        return reach >= 0 && boundX < maximumMagnitude && boundY < maximumMagnitude && boundZ < maximumMagnitude &&
            clipZ < maximumMagnitude && clipW < maximumMagnitude &&
            planeMaximum + positionError + arithmeticMargin * (clipZ + maximumDepth * clipW) < 0;
    }

    private DeferredPropDraw? DrawProps(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderScene scene,
        ulong sequence, bool deferTransparent, bool prepareForegroundReplay = false)
    {
        if (_propTiming is null) return DrawPropsCore(commands, target, scene, sequence, deferTransparent, prepareForegroundReplay);
        var allocated = BeginPropCpuScope(PropAllocationScopeKind.Opaque);
        var start = Stopwatch.GetTimestamp();
        var before = _propTiming.Visibility + _propTiming.Lod;
        try { return DrawPropsCore(commands, target, scene, sequence, deferTransparent, prepareForegroundReplay); }
        finally
        {
            _propTiming.Recording += (Stopwatch.GetTimestamp() - start) * 1_000_000d / Stopwatch.Frequency -
                (_propTiming.Visibility + _propTiming.Lod - before);
            _propTiming.TraceAllocationPhase(PropAllocationPhase.MemoryAccountingStart);
            MeasurePropCpuMemory();
            _propTiming.TraceAllocationPhase(PropAllocationPhase.MemoryAccountingEnd);
            EndPropCpuScope(allocated);
        }
    }

    private DeferredPropDraw? DrawPropsCore(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderScene scene,
        ulong sequence, bool deferTransparent, bool prepareForegroundReplay = false)
    {
        if (PropStream is not { } stream || PropTerrain is not { } terrain || scene.PropOrigin is not { } origin)
            return null;

        // The window owner only renders after the preceding submission and Present retire.
        // Offscreen callers also wait for retirement before touching this arena again.
        if (!IsIdle)
            return null;
        lock (stream.Gate)
        {
            (_propHiddenCells, _propHiddenInstances) = (0, 0);
            _propFrameStream = stream;
            _propFrameVersion = stream.ViewVersion;
            if (_propUploadSequence != sequence)
            {
                ResetPropUploadBudget();
                _propUploadSequence = sequence;
            }
            if (!CanDrawProps(stream, terrain) || !origin.IsValid || !scene.PropEye.IsValid)
            {
                RecordPropStatistics(0, 0);
                return null;
            }

            if (!AllowPropUploads && (_propMeshes is null || _propMeshCursor != _propMeshes.Length))
            {
                _propReportPendingWorkers = true;
                RecordPropStatistics(0, 0);
                return null;
            }
            _propTiming?.TraceAllocationPhase(PropAllocationPhase.InitializeStart);
            var initialized = TryInitializeProps(stream);
            _propTiming?.TraceAllocationPhase(PropAllocationPhase.InitializeEnd);
            if (!initialized)
                return null;
            stream.Admission.BeginFrame();
            _propAdmissionPrepared = true;
            _propTiming?.TraceAllocationPhase(PropAllocationPhase.UploadStart);
            if (AllowPropUploads)
                PreparePropUploads(stream);
            else
            {
                // The texture copy spent this turn's payload allowance; already
                // resident props can still be drawn with current frame references.
                _propNextReady = _nextPropRequest;
                Array.Fill(_propCandidateBySlot, -1);
            }
            _propTiming?.TraceAllocationPhase(PropAllocationPhase.UploadEnd);
            // An optical frame that omits props has no bounds for them, even if this upload completed the meshes.
            if (_propMeshCursor != _propMeshes!.Length || _volumeOpticalAdmission.OmitsProps)
            {
                _propReportPendingWorkers = true;
                RecordPropStatistics(0, 0);
                return null;
            }

            var lens = Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView,
                (float)target.Width / target.Height, scene.NearPlane, scene.FarPlane);
            var projection = scene.View * lens;
            var cameraRelative = scene.View;
            cameraRelative.Translation = Vector3.Zero;
            Span<PropFrustumPlane> planes = stackalloc PropFrustumPlane[6];
            ExtractPropFrustum(cameraRelative * lens, planes);
            foreach (var plane in planes)
            {
                if (plane.IsValid)
                    continue;
                _propReportPendingWorkers = true;
                RecordPropStatistics(0, 0);
                return null;
            }
            _propReportReady = true;
            _propTiming?.TraceAllocationPhase(PropAllocationPhase.SelectionStart);
            int count;
            var packed = stream.Admission.PackedSelectionEnabled && !CompactPropSelection;
            var materialized = !packed && !CompactPropSelection;
            if (packed)
                count = SelectPackedProps(stream, scene.PropEye, planes);
            else if (CompactPropSelection)
                count = SelectCompactPropReferences(stream, scene.PropEye, origin, planes);
            else if (_propTiming is { } timing)
            {
                count = stream.Admission.SelectFrameMeasured(scene.PropEye, planes, _visibleProps,
                    out var visibility, out var lod);
                timing.Visibility += visibility;
                timing.Lod += lod;
            }
            else count = stream.Admission.SelectFrame(scene.PropEye, planes, _visibleProps);
            _propTiming?.TraceAllocationPhase(PropAllocationPhase.SelectionEnd);
            _propTiming?.TraceAllocationPhase(PropAllocationPhase.ReferencesStart);
            var requiredDraw = stream.RequiredDraw;
            if (materialized)
                _requiredPropDrawIncluded = requiredDraw is null;
            for (var i = 0; materialized && i < count; i++)
            {
                var visible = _visibleProps![i];
                _requiredPropDrawIncluded |= visible.Id.Cell == requiredDraw;
                if (!stream.Admission.TryReadFrame(visible, out _, out var point))
                    throw new InvalidOperationException("Prop visibility references a missing frame cell.");
                var delta = point.RelativeTo(origin);
                var candidate = _propCandidateBySlot[visible.CellSlot];
                var payload = candidate >= 0 ? _propUploads[candidate].Payload : _propResidentPayloads[visible.CellSlot]!;
                _propReferences[i] = new(new((float)delta.X, (float)delta.Y, (float)delta.Z),
                    (uint)payload[visible.InstanceIndex]);
            }
            _propTiming?.TraceAllocationPhase(PropAllocationPhase.ReferencesEnd);
            _propTiming?.TraceAllocationPhase(PropAllocationPhase.ReferenceWriteStart);
            var referencesWritten = packed ? WritePackedPropReferences(stream, origin, count) : WritePropReferences(count);
            _propTiming?.TraceAllocationPhase(PropAllocationPhase.ReferenceWriteEnd);
            if (!referencesWritten)
            {
                // A changed prop cut can exhaust the upload allowance of a retried
                // sequence. Defer this optional pass so protected terrain can submit.
                stream.Admission.AbortFrame();
                _propAdmissionPrepared = false;
                RecordPropStatistics(0, 0);
                return null;
            }

            if (prepareForegroundReplay && (stream.HasTransparentAssets && !_recordingVolumeForeground || !RecordedPropsAreCurrent()))
            {
                _opticalPreparationFailed = true;
                return null;
            }
            PreparePropFade(stream, scene.PropEye, origin, count, packed, materialized);
            PreparePropVolumeView(scene, origin, target.Height);
            DrawConstants replayConstants = default, replayTransparentConstants = default;
            var draws = 0;
            if (count != 0)
            {
                _propTiming?.TraceAllocationPhase(PropAllocationPhase.OpaqueDrawStart);
                ObserveUse(target.Buffer);
                ObserveUse(_depth);
                ObserveUse(_propData);
                ObserveUse(_propGeometry);
                var fogDepth = scene.Fog is { MaxOpacity: > 0 } fog ? GetFogDepthConstants(fog) : Vector4.Zero;
                var fogColor = scene.Fog is { } f ? new Vector4(f.Color, f.MaxOpacity) : Vector4.Zero;
                var tint = scene.Tint;
                var (sunDirection, sunDirect, sunAmbient) = (Vector4.Zero, Vector4.Zero, Vector4.Zero);
                if (scene is { PropSunlight: true, Sunlight: { } sun })
                    // Three selects the light of the drawn triangle. See Shade in Cube.hlsl.
                    (sunDirection, sunDirect, sunAmbient) =
                        (PackLight(scene, sun, 3), new(sun.Direct, 0), new(sun.Ambient, 0));
                else if (TwilightPreviewEnabledForTests && scene.Sunlight is { } sunlight)
                    tint *= new Vector4(sunlight.Ambient + sunlight.Direct, 1);
                var constants = new DrawConstants(projection, tint, fogColor, fogDepth, sunDirection, sunDirect, sunAmbient);
                // The opacity of transparent props is no leaf, so they keep the plain sunlight.
                var transparentConstants = constants;
                if (scene is { PropSunlight: true, Sunlight: { } light, PropGroundReflectance: { } reflectance } && scene.PropEye.LengthSquared > 0)
                    constants = WithPropSkyLight(constants, scene.PropEye, reflectance, BelowClouds(light, scene));
                replayConstants = constants;
                replayTransparentConstants = transparentConstants;
                if (_recordingVolumeOptical && constants.WorldViewProjection != _volumeOpticalAdmission.Rays.ClipUniform)
                {
                    _volumeOpticalPreparationFailed = true;
                    return null;
                }
                SelectPropReceiver(scene);
                SelectPropSurfaces(stream, scene);
                commands->SetPipelineState(OpaquePropPipeline);
                var references = BindPropConstants(commands, constants);
                _propTiming?.PropEdge(commands, transparent: false, end: false);
                draws = DrawPropGroups(commands, stream, count, references, transparent: false, constants, scene);
                _propTiming?.PropEdge(commands, transparent: false, end: true);
                _propTiming?.TraceAllocationPhase(PropAllocationPhase.OpaqueDrawEnd);
                if (_transparentPropPipeline != null && !_recordingVolumeOptical && !prepareForegroundReplay)
                {
                    if (deferTransparent)
                        return new DeferredPropDraw(stream, transparentConstants, count, draws);
                    _propTiming?.TraceAllocationPhase(PropAllocationPhase.TransparentDrawStart);
                    _propTiming?.PropEdge(commands, transparent: true, end: false);
                    if (constants != transparentConstants || _propsReceive)
                    {
                        _propsReceive = false;
                        BindPropConstants(commands, transparentConstants);
                    }
                    draws += DrawTransparentPropGroups(commands, stream, count, references, transparentConstants);
                    _propTiming?.PropEdge(commands, transparent: true, end: true);
                    _propTiming?.TraceAllocationPhase(PropAllocationPhase.TransparentDrawEnd);
                }
            }
            RecordPropStatistics(draws, count);
            return prepareForegroundReplay && !_opticalPreparationFailed
                ? new DeferredPropDraw(stream, replayConstants, count, draws, scene, stream.ViewVersion, replayTransparentConstants) : null;
        }
    }

    private void MeasurePropCpuMemory()
    {
        if (_propTiming is not { } timing || PropStream is not { } stream) return;
        lock (stream.Gate)
        {
            var admission = stream.Admission.MeasureOwnedArrayBytes();
            timing.Resident = admission.Resident;
            timing.Pending = admission.Pending;
            timing.Scratch = admission.Scratch;
            timing.Source = 0;
            for (int i = 0; i < stream.Assets.Length * 2; i++)
            {
                var mesh = i % 2 == 0 ? stream.Assets[i / 2].Near : stream.Assets[i / 2].Far;
                bool duplicate = false;
                for (int j = 0; j < i; j++)
                    if (ReferenceEquals(mesh, j % 2 == 0 ? stream.Assets[j / 2].Near : stream.Assets[j / 2].Far))
                    { duplicate = true; break; }
                if (!duplicate) timing.Source += mesh.Positions.Length * 12L + mesh.Indices.Length * 4L +
                    mesh.Colors.Length * 4L + mesh.PackedNormals.Length * 4L + mesh.TerrainAppearance.Length * 16L;
            }
            MeasurePropAttributeCpuMemory(stream.Assets, out var attributeSource, out var attributeHeaders);
            timing.Source += attributeSource;
            foreach (ref readonly var asset in stream.Assets.AsSpan())
                timing.Source += PropWindBytes(asset.NearWind);
            timing.Scratch += (_propAttributeViews?.Length ?? 0) * (long)Unsafe.SizeOf<D3D12_VERTEX_BUFFER_VIEW>();
            timing.Scratch += (_propMeshes?.Length ?? 0) * (long)Unsafe.SizeOf<PackedMesh>() +
                (_visibleProps?.Length ?? 0) * (long)Unsafe.SizeOf<VisibleProp>() +
                ((_propResidentPayloads.Length + _propFramePayloads.Length) * (long)IntPtr.Size) +
                _propUploads.Length * (long)Unsafe.SizeOf<PropUpload>() +
                (_propFreePayloads.Length + _propCandidateBySlot.Length + _propPreparedUploads.Length) * 4L +
                (_propReferences.Length + _propWrittenReferences.Length) * (long)Unsafe.SizeOf<PropReference>() + PropFadeArrayBytes +
                (_propHorizon is null ? 0 : GroundHorizon.Bytes);
            foreach (var payload in _propResidentPayloads)
                timing.Resident += (payload?.Length ?? 0) * 4L;
            // Ready payload arrays become resident by ownership transfer; do not count upload aliases twice.
            foreach (var ready in stream.Ready)
                timing.Pending += (ready.PayloadIndices?.Length ?? 0) * 4L;
            // Fixed owner arrays, stream/lock, mesh objects and their five arrays, queued payload
            // array headers, required scene capacity, and value-only retired scene snapshots.
            // Mesh duplicate references are deliberately charged twice here for a safe upper bound.
            var ownerPayload = timing.Scratch - admission.Scratch;
            timing.RetainedBound = stream.Admission.MeasureRetainedCpuUpperBoundBytes() +
                ownerPayload + timing.Source + attributeHeaders + (_propAttributeViews is null ? 0 : 32) +
                GpuPropPositionProfile.FixedCpuUpperBoundBytes +
                (timing.Resident - admission.Resident) + (timing.Pending - admission.Pending) +
                stream.Assets.Length * (long)Unsafe.SizeOf<D3D12PropAsset>() +
                stream.Ready.Length * (long)Unsafe.SizeOf<D3D12PropCells.StagedCell>() +
                stream.Limits.Cells * (long)Unsafe.SizeOf<PropCellKey>() +
                1024 + 16 * 32 + (_propFadeSpans.Length == 0 ? 0 : 4 * 32) + stream.Assets.Length * 2L * (128 + 5 * 32) +
                (_propResidentPayloads.Length + stream.Ready.Length) * 32L + 32;
        }
    }

    private readonly record struct DeferredPropDraw(D3D12PropCells Stream, DrawConstants Constants, int Count, int OpaqueDraws,
        RenderScene? ReplayScene = null, ulong ViewVersion = 0, DrawConstants TransparentConstants = default);

    // Returns the draws of both opaque passes.
    private int DrawPreparedForegroundProps(ID3D12GraphicsCommandList* commands, GpuTarget target,
        in DeferredPropDraw pending)
    {
        if (_propTiming is null) return DrawPreparedForegroundPropsCore(commands, target, pending);
        var allocated = BeginPropCpuScope(PropAllocationScopeKind.Deferred);
        var started = Stopwatch.GetTimestamp();
        try { return DrawPreparedForegroundPropsCore(commands, target, pending); }
        finally
        {
            _propTiming.Recording += (Stopwatch.GetTimestamp() - started) * 1_000_000d / Stopwatch.Frequency;
            EndPropCpuScope(allocated);
        }
    }

    private int DrawPreparedForegroundPropsCore(ID3D12GraphicsCommandList* commands, GpuTarget target,
        in DeferredPropDraw pending)
    {
        lock (pending.Stream.Gate)
        {
            if (pending.ReplayScene is not { } legacy || pending.Stream.ViewVersion != pending.ViewVersion ||
                !RecordedPropsAreCurrent() || !_propAdmissionPrepared || !_propReportReady ||
                pending.Stream.HasTransparentAssets && !_recordingVolumeForeground)
            {
                _opticalPreparationFailed = true;
                return pending.OpaqueDraws;
            }
            var draws = pending.OpaqueDraws;
            // Value-only scene/constant snapshot; material rows and frame references stay immutable.
            var scene = legacy with { Fog = null };
            // The last lane of the fog depth holds no fog. See WithPropSkyLight.
            var constants = pending.Constants with { FogColorOpacity = Vector4.Zero, FogDepth = new(0, 0, 0, pending.Constants.FogDepth.W) };
            if (pending.Count != 0)
            {
                ObserveUse(target.Buffer); ObserveUse(_depth); ObserveUse(_propData); ObserveUse(_propGeometry);
                SelectPropReceiver(scene);
                SelectPropSurfaces(pending.Stream, scene);
                commands->SetPipelineState(OpaquePropPipeline);
                var references = BindPropConstants(commands, constants);
                draws += DrawPropGroups(commands, pending.Stream, pending.Count, references, false, constants, scene);
                RecordPropStatistics(draws, pending.Count);
            }
            return draws;
        }
    }

    private static bool HasSelectedTransparentProps(D3D12PropCells stream)
    {
        var counts = stream.Admission.SelectedGroupCounts;
        for (var group = 0; group < counts.Length; group++)
            if (counts[group] != 0 && stream.Assets[FindPropAsset(stream, GroupProp(stream, group))].Transparent) return true;
        return false;
    }

    // They write no depth and blend over the composed frame, as they do behind the sky of the plain route. They keep the
    // light and the fog of that route, because no depth tells the composite how much air lies in front of them.
    private void DrawForegroundTransparentProps(ID3D12GraphicsCommandList* commands, GpuTarget target, in DeferredPropDraw pending)
    {
        var dsv = _depthHeap->GetCPUDescriptorHandleForHeapStart();
        dsv.ptr += _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_DSV);
        SetOpticalPipelineMode(false);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_READ);
        BindFrameTargets(commands, target, target.Rtv, dsv);
        BindTemporalOffset(commands, target);
        DrawDeferredProps(commands, target, pending with { Constants = pending.TransparentConstants });
        RestoreWritableDepth(commands);
        SetOpticalPipelineMode(true);
    }

    private void DrawDeferredProps(ID3D12GraphicsCommandList* commands, GpuTarget target, in DeferredPropDraw pending)
    {
        if (_propTiming is null) { DrawDeferredPropsCore(commands, target, pending); return; }
        var allocated = BeginPropCpuScope(PropAllocationScopeKind.Deferred);
        var start = Stopwatch.GetTimestamp();
        _propTiming.TraceAllocationPhase(PropAllocationPhase.TransparentDrawStart);
        _propTiming.PropEdge(commands, transparent: true, end: false);
        try { DrawDeferredPropsCore(commands, target, pending); }
        finally
        {
            _propTiming.PropEdge(commands, transparent: true, end: true);
            _propTiming.TraceAllocationPhase(PropAllocationPhase.TransparentDrawEnd);
            _propTiming.Recording += (Stopwatch.GetTimestamp() - start) * 1_000_000d / Stopwatch.Frequency;
            EndPropCpuScope(allocated);
        }
    }

    private void DrawDeferredPropsCore(ID3D12GraphicsCommandList* commands, GpuTarget target, in DeferredPropDraw pending)
    {
        ObserveUse(target.Buffer);
        ObserveUse(_depth);
        ObserveUse(_propData);
        ObserveUse(_propGeometry);
        // The original recording owns these references. A stale view is rejected
        // by the same submission check as the opaque prop draws.
        _propsReceive = false;
        var references = BindPropConstants(commands, pending.Constants);
        var draws = DrawTransparentPropGroups(commands, pending.Stream, pending.Count, references, pending.Constants);
        RecordPropStatistics(pending.OpaqueDraws + draws, pending.Count);
    }

    // Lanes that untextured props leave free. The axes of the scene are parallel to those of the planet.
    private static DrawConstants WithPropSkyLight(in DrawConstants constants, in PropPoint eye, Vector3 reflectance, in RenderSunlight sun)
    {
        var length = Math.Sqrt(eye.LengthSquared);
        var up = new Vector3((float)(eye.X / length), (float)(eye.Y / length), (float)(eye.Z / length));
        var packed = PropSkyLight.Pack(up, PropSkyLight.GroundLight(up, reflectance, sun));
        return constants with
        {
            FogDepth = constants.FogDepth with { W = packed.X },
            SunDirection = constants.SunDirection with { W = constants.SunDirection.W + 4 },
            SunDirect = constants.SunDirect with { W = packed.Y },
            SunAmbient = constants.SunAmbient with { W = packed.Z },
        };
    }

    private ulong BindPropConstants(ID3D12GraphicsCommandList* commands, in DrawConstants constants)
    {
        if (_propsReceive)
            BindPropReceiver(commands);
        else
            commands->SetGraphicsRootSignature(_propRoot);
        fixed (DrawConstants* data = &constants)
            commands->SetGraphicsRoot32BitConstants(0, FrameConstantCount, data, 0);
        var address = _propData->GetGPUVirtualAddress();
        commands->SetGraphicsRootShaderResourceView(1, address);
        BindPropCloudShadow(commands, PropCloudTable);
        return address + (uint)_propPayloadCapacity;
    }

    private int DrawTransparentPropGroups(ID3D12GraphicsCommandList* commands, D3D12PropCells stream, int count, ulong references,
        in DrawConstants constants)
    {
        commands->SetPipelineState(_transparentPropPipeline);
        // Opaque groups with a material, a fade or wind leave another root signature bound.
        if (stream.HasMaterialAssets || stream.HasSurfaceAssets || stream.Fade.IsEnabled || _propWindFrame.Moving)
            BindPropConstants(commands, constants);
        float* blendFactor = stackalloc float[4] { 0.38f, 0.38f, 0.38f, 1f };
        commands->OMSetBlendFactor(blendFactor);
        return DrawPropGroups(commands, stream, count, references, transparent: true, constants);
    }

    private int DrawPropGroups(ID3D12GraphicsCommandList* commands, D3D12PropCells stream, int count, ulong references,
        bool transparent, in DrawConstants constants, RenderScene? materialScene = null)
    {
        var draws = 0;
        var previousMaterial = false;
        var diagnostics = _resourceDiagnostics is { TracksPropDraws: true } tracking ? tracking : null;
        var start = 0;
        var groupCounts = stream.Admission.SelectedGroupCounts;
        for (var group = 0; group < groupCounts.Length; group++)
        {
            var groupCount = groupCounts[group];
            if (groupCount == 0) continue;
            var first = CompactPropSelection || stream.Admission.PackedSelectionEnabled ? GroupProp(stream, group) : _visibleProps![start];
            var end = start + groupCount;
            var asset = FindPropAsset(stream, first);
            // The volume foreground draws its transparent groups after the composite. See DrawForegroundTransparentProps.
            if ((_recordingVolumeOptical || _recordingForegroundReplay) && !_recordingVolumeForeground &&
                stream.Assets[asset].Transparent)
            {
                // Defence in depth for the actual recorded selection. Never silently
                // omit a ghost and interpret its missing depth as certified NoHit.
                if (_recordingVolumeOptical) _volumeOpticalPreparationFailed = true;
                if (_recordingForegroundReplay) _opticalPreparationFailed = true;
                return draws;
            }
            if (stream.Assets[asset].Transparent == transparent)
            {
                var alphaMaskRequired = stream.Assets[asset].AlphaMaskRequired;
                if (!PropMaterialBindingMatches(first.Material, alphaMaskRequired))
                {
                    // A transparent group leaves no hole in the depth, so the plain route and this one only omit it.
                    if (transparent) { start = end; continue; }
                    if (_recordingVolumeOptical) _volumeOpticalPreparationFailed = true;
                    if (_recordingForegroundReplay) _opticalPreparationFailed = true;
                    start = end;
                    continue;
                }
                if (!transparent && first.Lod == 1 && TryDrawPropVolumes(commands, stream, asset, group, start, end, references,
                    constants, out var volumeDraws))
                {
                    diagnostics?.RecordPropDraw(stream.Assets[asset].Model, first.Lod, PropVolumeVertices, groupCount);
                    previousMaterial = true; // The next group binds the ordinary pipeline and root again.
                    draws += volumeDraws;
                    start = end;
                    continue;
                }
                var mesh = _propMeshes![asset * 2 + first.Lod];
                var referenceAddress = references + (ulong)start * (uint)sizeof(PropReference);
                // A model names a texture or a material, never both. Without the texture it stays plain.
                var useSurface = !transparent && ShowsPropSurface(stream.Assets[asset]);
                var useLeaves = useSurface && HasLeafTexture(stream.Assets[asset]);
                var useMaterial = !transparent && !stream.Assets[asset].NamesTexture && materialScene is { } litScene &&
                    _propAttributeViews is { } materialViews && materialViews[asset * 2 + first.Lod].SizeInBytes != 0 &&
                    BindPropMaterialGroup(commands, litScene, constants.WorldViewProjection, first.Material,
                        _propData->GetGPUVirtualAddress(), referenceAddress);
                var materialRequired = alphaMaskRequired || _recordingForegroundReplay && !stream.Assets[asset].NamesTexture &&
                    (first.Lod == 0 ? stream.Assets[asset].NearAttributes : stream.Assets[asset].FarAttributes) is not null;
                if (materialRequired && !useMaterial)
                {
                    if (_recordingVolumeOptical) _volumeOpticalPreparationFailed = true;
                    if (_recordingForegroundReplay) _opticalPreparationFailed = true;
                    start = end;
                    continue;
                }
                if (!useMaterial && previousMaterial)
                {
                    commands->SetPipelineState(transparent ? _transparentPropPipeline : OpaquePropPipeline);
                    BindPropConstants(commands, constants);
                }
                if (useSurface) commands->SetPipelineState(PropSurfacePipeline(useLeaves));
                var moving = !transparent && first.Lod == 0 && BindPropWindGroup(commands, asset, constants);
                previousMaterial = useMaterial || useSurface || moving;
                var vertices = mesh.Vertices;
                var indices = mesh.Indices;
                commands->IASetVertexBuffers(0, 1, &vertices);
                if (_propAttributeViews is { } attributeViews && attributeViews[asset * 2 + first.Lod].SizeInBytes != 0)
                {
                    var attributeView = attributeViews[asset * 2 + first.Lod];
                    commands->IASetVertexBuffers(1, 1, &attributeView);
                }
                commands->IASetIndexBuffer(&indices);
                // SV_InstanceID starts at zero for each draw. Point that draw at its own reference range.
                if (transparent || !TryDrawFadingPropGroup(commands, stream, group, start, end, references, mesh.DrawCount,
                    useMaterial, useSurface, useLeaves, moving ? asset : -1, constants, ref previousMaterial, out var fadingDraws))
                {
                    commands->SetGraphicsRootShaderResourceView(2, referenceAddress);
                    commands->DrawIndexedInstanced(mesh.DrawCount, (uint)(end - start), 0, 0, 0);
                    fadingDraws = 1;
                }
                diagnostics?.RecordPropDraw(stream.Assets[asset].Model, first.Lod, mesh.DrawCount, end - start);
                draws += fadingDraws;
            }
            start = end;
        }
        Debug.Assert(start == count);
        return draws;
    }

    private bool TryInitializeProps(D3D12PropCells stream)
    {
        if (_propUnavailable)
            return false;
        if (_propPipeline != null)
            return true;
        try
        {
            InitializeProps(stream);
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // No prop work can reference these partial allocations before initialization succeeds.
            ReleaseProps();
            _propUnavailable = true;
            return false;
        }
    }

    private void InitializeProps(D3D12PropCells stream)
    {

        // Physical indices are independent of logical cells. Only charged resident and
        // pending records need space, including when every pending cell is a replacement.
        var residentRecords = Math.Min(stream.Limits.ResidentInstances, stream.Limits.Cells * stream.InstancesPerCell);
        var pendingRecords = Math.Min(stream.Limits.PendingInstances, stream.Limits.PendingCells * stream.InstancesPerCell);
        var payloadRecords = residentRecords + pendingRecords;
        _propPayloadCapacity = payloadRecords * PropInstanceData.ByteSize;
        var data = Buffer((ulong)(_propPayloadCapacity + 16 * stream.Limits.ResidentInstances));
        var geometry = Buffer((ulong)stream.GeometryBytes);
        var dataBytes = _device->GetResourceAllocationInfo(1, 1, &data).SizeInBytes;
        var geometryBytes = _device->GetResourceAllocationInfo(1, 1, &geometry).SizeInBytes;
        if (dataBytes > 64 * 1024 * 1024 || geometryBytes > 64 * 1024 * 1024 - dataBytes)
            throw new GpuNativeException("Prop native allocation exceeds 64 MiB", unchecked((int)0x8007000E));

        // GPU-upload buffers use COMMON with implicit buffer promotion. The ordinary
        // upload fallback retains its required GENERIC_READ creation state.
        var initialState = _meshUploadHeap == D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_GPU_UPLOAD
            ? D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON
            : D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ;
        _propData = CreateResource(_device, _meshUploadHeap, data, initialState);
        ObserveResource(_propData, D3D12ResourceOwner.Props, dataBytes);
        PropInitializationForTests?.Invoke();
        _propGeometry = CreateResource(_device, _meshUploadHeap, geometry, initialState);
        ObserveResource(_propGeometry, D3D12ResourceOwner.Props, geometryBytes);
        _propMapped = MapProp(_propData);
        _propGeometryMapped = MapProp(_propGeometry);
        _propWrittenReferenceCount = 0;
        _propWrittenReferenceStamp = 0;
        _propNativeBytes = (long)(dataBytes + geometryBytes);
        _propMeshes = new PackedMesh[stream.Assets.Length * 2];
        _propWindViews = stream.WindModels != 0 ? new D3D12_VERTEX_BUFFER_VIEW[stream.Assets.Length] : null;
        _propAttributeViews = stream.HasMaterialAssets || stream.HasSurfaceAssets ? new D3D12_VERTEX_BUFFER_VIEW[_propMeshes.Length] : null;
        _visibleProps = new VisibleProp[stream.Limits.ResidentInstances];
        _propResidentPayloads = new int[stream.Limits.Cells][];
        _propUploads = new PropUpload[stream.Limits.PendingCells];
        _propCandidateBySlot = new int[stream.Limits.Cells];
        _propFramePayloads = new int[]?[stream.Limits.Cells];
        _propPreparedUploads = new int[stream.Limits.PendingCells];
        _propFreePayloads = new int[payloadRecords];
        _propFreeCount = payloadRecords;
        for (var i = 0; i < payloadRecords; i++)
            _propFreePayloads[i] = payloadRecords - i - 1;
        _propReferences = new PropReference[stream.Limits.ResidentInstances];
        _propWrittenReferences = new PropReference[stream.Limits.ResidentInstances];
        _propRoot = CreateFrameRoot(FrameConstantCount, props: true);
        _propPipeline = CreateFramePipeline(_propRoot, sky: false, props: true);
        if (stream.HasTransparentAssets)
            _transparentPropPipeline = CreateFramePipeline(_propRoot, sky: false, props: true, translucent: true);
        InitializePropFade(stream);
    }

    private static byte* MapProp(ID3D12Resource* resource)
    {
        var range = new D3D12_RANGE();
        void* mapped;
        Check(resource->Map(0, &range, &mapped), "Map prop upload");
        return (byte*)mapped;
    }

    private void PreparePropUploads(D3D12PropCells stream)
    {
        _propNextReady = _nextPropRequest;
        Array.Fill(_propCandidateBySlot, -1);
        for (var slot = 0; slot < _propResidentPayloads.Length; slot++)
        {
            if (_propResidentPayloads[slot] is not { } payload || stream.Admission.GetResidentCount(slot) != 0)
                continue;
            RecyclePropPayload(payload);
            _propResidentPayloads[slot] = null;
        }
        for (var index = 0; index < _propUploads.Length; index++)
        {
            var upload = _propUploads[index];
            if (upload.Request.Generation == 0 || upload.Request == stream.Ready[index].Request)
                continue;
            RecyclePropPayload(upload.Payload);
            _propUploads[index] = default;
        }

        var available = D3D12PropCells.MaximumUploadBytes - Math.Max(16 * stream.Limits.ResidentInstances, _propMetadataWritten);
        while (_propMeshCursor < _propMeshes!.Length)
        {
            var asset = stream.Assets[_propMeshCursor / 2];
            var mesh = (_propMeshCursor & 1) == 0 ? asset.Near : asset.Far;
            var layout = GetMeshLayout(mesh, indexFree: false);
            var attributes = (_propMeshCursor & 1) == 0 ? asset.NearAttributes : asset.FarAttributes;
            var wind = (_propMeshCursor & 1) == 0 ? asset.NearWind : null;
            var bytes = checked(layout.Size + (attributes is null ? 0 : attributes.VertexCount * PropAttributeVertexStride) + PropWindBytes(wind));
            if (bytes > available - _propPayloadWritten)
                return;
            _propMeshes[_propMeshCursor] = PackPropMesh(mesh, attributes, layout, _propMeshCursor, stream.Assets[_propMeshCursor / 2]);
            if (wind is not null) PackPropWind(wind, _propMeshCursor / 2);
            _propMeshCursor++;
            _propPayloadWritten += bytes;
        }

        for (var scan = 0; scan < stream.Ready.Length; scan++)
        {
            var index = (_nextPropRequest + scan) % stream.Ready.Length;
            var ready = stream.Ready[index];
            var request = ready.Request;
            if (request.Generation == 0)
                continue;
            var result = stream.Admission.ReadStagedLength(request, out var slot, out var count);
            if (result != PropCellResult.Accepted)
                continue;

            ref var upload = ref _propUploads[index];
            var writeCount = Math.Min(count - upload.Written, (available - _propPayloadWritten) / PropInstanceData.ByteSize);
            if (upload.Request.Generation == 0 && (writeCount != 0 || count == 0))
            {
                ReservePropPayload(ready.PayloadIndices);
                upload = new(request, slot, ready.PayloadIndices);
            }
            if (writeCount != 0)
                CopyPropPayload(stream, ref upload, writeCount);
            if (upload.Request.Generation == 0 || upload.Written != count)
            {
                _propNextReady = index;
                break;
            }

            stream.Admission.PrepareFrameInstall(request, slot);
            _propCandidateBySlot[slot] = index;
            _propPreparedUploads[_propPreparedCount++] = index;
        }
    }

    private void ReservePropPayload(int[] payload)
    {
        for (var i = 0; i < payload.Length; i++)
            payload[i] = _propFreePayloads[--_propFreeCount];
    }

    private void RecyclePropPayload(int[] payload)
    {
        for (var i = payload.Length - 1; i >= 0; i--)
            _propFreePayloads[_propFreeCount++] = payload[i];
    }

    private void CopyPropPayload(D3D12PropCells stream, ref PropUpload upload, int count)
    {
        var end = upload.Written + count;
        while (upload.Written < end)
        {
            var first = upload.Written;
            var physical = upload.Payload[first];
            var run = 1;
            while (first + run < end && upload.Payload[first + run] == physical + run)
                run++;
            stream.Admission.CopyStagedRange(upload.Slot, first,
                new Span<PropInstanceData>(_propMapped + physical * PropInstanceData.ByteSize, run));
            upload.Written += run;
            _propPayloadWritten += run * PropInstanceData.ByteSize;
        }
    }

    private bool WritePropReferences(int count)
    {
        var changed = 0;
        for (var i = 0; i < count; i++)
            if (i >= _propWrittenReferenceCount || _propReferences[i] != _propWrittenReferences[i])
                changed++;
        var bytes = changed * sizeof(PropReference);
        if (bytes > D3D12PropCells.MaximumUploadBytes - _propPayloadWritten - _propMetadataWritten)
            return false;

        // The last submission retired before recording. An identical retry can reuse
        // mapped references and payloads while keeping its original byte charge.
        var metadata = new Span<PropReference>(_propMapped + _propPayloadCapacity, count);
        for (var i = 0; i < count; i++)
        {
            if (i < _propWrittenReferenceCount && _propReferences[i] == _propWrittenReferences[i])
                continue;
            metadata[i] = _propReferences[i];
            _propWrittenReferences[i] = _propReferences[i];
        }
        _propWrittenReferenceCount = Math.Max(_propWrittenReferenceCount, count);
        _propWrittenReferenceStamp = 0;
        _propMetadataWritten += bytes;
        return true;
    }

    private void RecordPropStatistics(int draws, int count) => _propFrameStatistics =
        PropStatistics(draws, count) with { FarVolumes = ReadyPropVolumes };

    private D3D12PropStatistics PropStatistics(int draws, int count) =>
        new(_propPayloadWritten + _propMetadataWritten, _propPayloadWritten, _propMetadataWritten,
            draws, count, 0, _propNativeBytes) 
        {
            ShadowDraws = _propShadowDraws, ShadowInstances = _propShadowInstances,
            HiddenCells = _propHiddenCells,
            HiddenInstances = _propHiddenInstances,
        };

    private bool RecordedPropsAreCurrent() => _propFrameStream is not { } stream || stream.ViewVersion == _propFrameVersion;

    private void PublishRecordedProps(D3D12PropCells? deferredProps, ulong sequence)
    {
        _submittedPropScene = null;
        PublishPropVolumeCopy();
        if (_propFrameStream is { } stream && RecordedPropsAreCurrent())
        {
            if (_propAdmissionPrepared)
            {
                stream.Admission.CommitFrame();
                _propAdmissionPrepared = false;
                for (var i = 0; i < _propPreparedCount; i++)
                {
                    var index = _propPreparedUploads[i];
                    var upload = _propUploads[index];
                    if (_propResidentPayloads[upload.Slot] is { } predecessor)
                        RecyclePropPayload(predecessor);
                    _propResidentPayloads[upload.Slot] = upload.Payload;
                    CommitPropFade(upload.Slot);
                    stream.Ready[index] = default;
                    _propUploads[index] = default;
                }
                _nextPropRequest = _propNextReady;
                if (_propReportReady && _requiredPropDrawIncluded && stream.TryGetCompleteScene(out var revision))
                    _submittedPropScene = new(stream, stream.Publication, revision, _propFrameVersion, sequence);
            }
            if (_propFrameStatistics is { } statistics)
            {
                var deferred = 0;
                if (_propReportPendingWorkers)
                    deferred = stream.Admission.Usage.PendingCells;
                else if (_propReportReady)
                    deferred = CountReadyProps(stream);
                stream.Statistics = statistics with { DeferredCells = deferred };
            }
        }
        if (deferredProps is not null)
        {
            lock (deferredProps.Gate)
                deferredProps.Statistics = PropStatistics(0, 0) with { DeferredCells = CountReadyProps(deferredProps) };
        }
        ResetPropUploadBudget();
    }

    internal void ConfirmPropPresentation(ulong sequence)
    {
        if (_submittedPropScene is { } submitted && submitted.Sequence == sequence)
            submitted.Stream.ObserveScenePresent(submitted.Publication, submitted.Revision, submitted.ViewVersion, sequence);
        _submittedPropScene = null;
    }

    private static int CountReadyProps(D3D12PropCells stream)
    {
        var count = 0;
        foreach (var candidate in stream.Ready)
            if (candidate.Request.Generation != 0)
                count++;
        return count;
    }

    private void AbortRecordedProps()
    {
        AbortPropVolumeCopy();
        if (_propAdmissionPrepared)
            _propFrameStream!.Admission.AbortFrame();
        _propAdmissionPrepared = false;
        _propReportPendingWorkers = false;
        _propReportReady = false;
        _propFrameStream = null;
        _propFrameStatistics = null;
        _propPreparedCount = 0;
    }

    private void ResetPropUploadBudget()
    {
        _propUploadSequence = null;
        _propPayloadWritten = 0;
        _propMetadataWritten = 0;
        // Mapped references outlive a submission. Only arena replacement invalidates
        // their written contents; sequence budgets still reset independently.
    }

    // Opt-in WP16 compact selection (#114): selection writes the final references directly,
    // so neither VisibleProp records nor a per-instance read-back pass are needed.
    // Diagnostic opt-in only. It takes precedence over the packed selection.
    internal bool CompactPropSelection = Environment.GetEnvironmentVariable("GROUNDWORK_WP16_COMPACT_SELECTION") == "1";
    private int[]?[] _propFramePayloads = [];

    private int SelectCompactPropReferences(D3D12PropCells stream, PropPoint eye, PropPoint origin,
        ReadOnlySpan<PropFrustumPlane> planes)
    {
        CollectPropFramePayloads();
        var start = _propTiming is null ? 0 : Stopwatch.GetTimestamp();
        var count = stream.Admission.SelectFrameReferences(eye, planes, origin, _propFramePayloads, stream.RequiredDraw,
            System.Runtime.InteropServices.MemoryMarshal.Cast<PropReference, PropFrameReference>(_propReferences.AsSpan()),
            out _requiredPropDrawIncluded);
        // Visibility, LOD and the reference build are fused; the whole bracket is charged to visibility.
        if (_propTiming is { } timing)
            timing.Visibility += (Stopwatch.GetTimestamp() - start) * 1_000_000d / Stopwatch.Frequency;
        return count;
    }

    private void CollectPropFramePayloads()
    {
        for (var slot = 0; slot < _propFramePayloads.Length; slot++)
        {
            var candidate = _propCandidateBySlot[slot];
            _propFramePayloads[slot] = candidate >= 0 ? _propUploads[candidate].Payload : _propResidentPayloads[slot];
        }
    }

    // WP16 packed selection (#114), the default of a prop stream. Visibility and LOD share one
    // bracket; building, comparing and writing the references is charged to recording.
    private int SelectPackedProps(D3D12PropCells stream, PropPoint eye, ReadOnlySpan<PropFrustumPlane> planes)
    {
        var start = _propTiming is null ? 0 : Stopwatch.GetTimestamp();
        // The cover belongs to the mesh of this frame, so an edit opens the view together with the ground.
        // While it is being measured nothing is hidden.
        if (ActiveMeshGeometry?.Cover is { } cover)
            (_propHorizon ??= new()).Begin(cover.Read(), eye);
        else
            _propHorizon = null;
        var count = stream.Admission.SelectFramePacked(eye, planes, stream.RequiredDraw, out _requiredPropDrawIncluded,
            FrameMeshBlends(stream), _propHorizon);
        (_propHiddenCells, _propHiddenInstances) = (stream.Admission.HiddenCells, stream.Admission.HiddenInstances);
        if (_propTiming is { } timing)
            timing.Visibility += (Stopwatch.GetTimestamp() - start) * 1_000_000d / Stopwatch.Frequency;
        return count;
    }

    // Same upload charge, refusal and mapped contents as WritePropReferences.
    private bool WritePackedPropReferences(D3D12PropCells stream, PropPoint origin, int count)
    {
        CollectPropFramePayloads();
        var written = System.Runtime.InteropServices.MemoryMarshal.Cast<PropReference, PropFrameReference>(_propWrittenReferences.AsSpan());
        var available = D3D12PropCells.MaximumUploadBytes - _propPayloadWritten - _propMetadataWritten;
        // Only a retried sequence can run short. Count its changes before touching either copy.
        if (count * sizeof(PropReference) > available &&
            stream.Admission.WriteFrameReferences(origin, _propFramePayloads, written, _propWrittenReferenceCount, [],
                ref _propWrittenReferenceStamp) *
            sizeof(PropReference) > available)
            return false;

        if (count != 0)
            _propMetadataWritten += sizeof(PropReference) * stream.Admission.WriteFrameReferences(origin, _propFramePayloads,
                written, _propWrittenReferenceCount, new Span<PropFrameReference>(_propMapped + _propPayloadCapacity, count),
                ref _propWrittenReferenceStamp);
        _propWrittenReferenceCount = Math.Max(_propWrittenReferenceCount, count);
        return true;
    }

    private static VisibleProp GroupProp(D3D12PropCells stream, int group)
    {
        var (model, material, lod) = stream.Admission.SelectedGroupKey(group);
        return new(default, model, material, lod, 0, 0);
    }

    private static int FindPropAsset(D3D12PropCells stream, VisibleProp prop)
    {
        for (var i = 0; i < stream.Assets.Length; i++)
            if (stream.Assets[i].Model.Model == prop.Model && stream.Assets[i].Model.Material == prop.Material)
                return i;
        throw new InvalidOperationException("Unknown resident prop model.");
    }

    private static void ExtractPropFrustum(Matrix4x4 matrix, Span<PropFrustumPlane> planes)
    {
        var x = new Vector4(matrix.M11, matrix.M21, matrix.M31, matrix.M41);
        var y = new Vector4(matrix.M12, matrix.M22, matrix.M32, matrix.M42);
        var z = new Vector4(matrix.M13, matrix.M23, matrix.M33, matrix.M43);
        var w = new Vector4(matrix.M14, matrix.M24, matrix.M34, matrix.M44);
        planes[0] = Plane(w + x);
        planes[1] = Plane(w - x);
        planes[2] = Plane(w + y);
        planes[3] = Plane(w - y);
        planes[4] = Plane(z);
        planes[5] = Plane(w - z);

        static PropFrustumPlane Plane(Vector4 coefficients)
        {
            var normal = new Vector3(coefficients.X, coefficients.Y, coefficients.Z);
            var length = normal.Length();
            // Very large far planes can round to infinity in the projection.
            return length > 0 ? new(normal / length, coefficients.W / length) : new(Vector3.UnitZ, double.MaxValue);
        }
    }

    private void ReleaseProps()
    {
        if (_propMapped != null)
            _propData->Unmap(0, null);
        if (_propGeometryMapped != null)
            _propGeometry->Unmap(0, null);
        ReleaseObservedResource(_propData);
        ReleaseObservedResource(_propGeometry);
        ReleasePropWind();
        Release(_propPipeline);
        Release(_transparentPropPipeline);
        Release(_propRoot);
        ReleasePropFade();
        ReleasePropSurfaces();
        ReleasePropReceiver();
        ReleasePropVolumes();
        _propMapped = null;
        _propGeometryMapped = null;
        _propAttributeViews = null;
        _propWrittenReferenceCount = 0;
        _propWrittenReferenceStamp = 0;
        _propData = null;
        _propGeometry = null;
        _propPipeline = null;
        _transparentPropPipeline = null;
        _propRoot = null;
        _propNativeBytes = 0;
        if (PropStream is { } stream)
        {
            lock (stream.Gate)
                stream.Statistics = default;
        }
    }
}
