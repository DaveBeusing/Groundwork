using System.Collections.Immutable;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using Groundwork.Core;
using Groundwork.Platform.Windows;
using Groundwork.Rendering.Materials;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12;

/// <summary>Authoritative camera coordinates and the terrain view used to project them.</summary>
public readonly record struct VolumeCamera(VolumeViewIdentity View, PlanetVector Position, Vector3 Forward,
    Vector3 Up, float FieldOfView, float NearPlane, float FarPlane, Vector4 Tint, Vector4 ClearColor)
{
    /// <summary>Optional view-depth fog for this camera submission.</summary>
    public RenderFog? Fog { get; init; }

    /// <summary>Optional directional sunlight for volume terrain, or a light at the eye. The latter casts no shadows.</summary>
    public RenderSunlight? Sunlight { get; init; }

    /// <summary>Optional untextured PBR inputs for this camera submission.</summary>
    public PbrMaterialDescriptor? TerrainMaterial { get; init; }

    /// <summary>Enables near terrain shadow maps for this sunlit camera.</summary>
    public bool TerrainShadows { get; init; }

    /// <summary>Lets untextured props show a sunlit and a shaded side. Needs <see cref="Sunlight"/>. Without it every side of
    /// a prop gets the same light. Props with a material always follow the sun.</summary>
    public bool PropSunlight { get; init; }

    /// <summary>Optional share of the light that the ground gives back, as linear RGB from 0 to 1. Untextured props then get light
    /// from the sky above and the ground below. Needs <see cref="PropSunlight"/>. The opacity of the vertex color of an opaque
    /// prop marks leaves: 255 is wood or stone, 0 a leaf that lets sunlight through.</summary>
    public Vector3? PropGroundReflectance { get; init; }

    /// <summary>Adds the props that cast shadows to the terrain shadow maps. Needs <see cref="TerrainShadows"/>.</summary>
    public bool PropShadows { get; init; }

    /// <summary>Lets opaque props without a material receive the shadows of the terrain shadow maps, from terrain and from
    /// props that cast. Needs <see cref="PropSunlight"/> and <see cref="TerrainShadows"/>.</summary>
    public bool PropReceiveShadows { get; init; }

    /// <summary>Shows <see cref="D3D12DiagnosticsOptions.GroundTextures"/> on props that name one with <see cref="D3D12PropAsset.Surface"/>.
    /// Needs <see cref="PropSunlight"/> and a device with these textures. Other props stay as they are.</summary>
    public bool PropSurfaces { get; init; }

    /// <summary>Optional wind in the props that have <see cref="D3D12PropAsset.NearWind"/>. Without it every prop stands still.</summary>
    public RenderWind? PropWind { get; init; }

    /// <summary>Adds procedural fine structure to terrain without a material. Needs <see cref="Sunlight"/>.
    /// The opacity of the vertex color sets its strength: 255 is the full structure, 0 none.</summary>
    public bool TerrainGrain { get; init; }

    /// <summary>Adds beds, cracks and mineral veins to the structure of <see cref="TerrainGrain"/> and needs it. The opacity of
    /// the vertex color scales them too. Strong colors show as mineral in gray rock.</summary>
    public bool TerrainRock { get; init; }

    /// <summary>Shows <see cref="D3D12DiagnosticsOptions.GroundTextures"/> instead of the grain. Needs <see cref="TerrainGrain"/>,
    /// and a device with these textures. The opacity of the vertex color then names the kinds of ground.
    /// See <see cref="Textures.GroundTextureSet.Blend"/>.</summary>
    public bool GroundTextures { get; init; }

    /// <summary>Radius of the planet at the foot of its mountains in metres, from 1 to <see cref="MaximumCliffRadiusMeters"/>.
    /// Adds ribs, ledges and broken faces of 3 to 50 m to steep ground, so that distant walls look like rock. Zero adds none.
    /// Needs <see cref="TerrainGrain"/>. The opacity of the vertex color scales them too. With <see cref="GroundTextures"/> the share
    /// of the third kind scales them. A light at the eye shows none.</summary>
    public float TerrainCliffRadiusMeters { get; init; }

    /// <summary>A larger planet leaves too few digits for places on its walls.</summary>
    public const float MaximumCliffRadiusMeters = 65_536;

    /// <summary>Optional rain around the camera. Only the scene color output draws it.</summary>
    public RenderRain? Rain { get; init; }

    /// <summary>Optional flashes of a storm. Only the scene color output draws them.</summary>
    public RenderLightning? Lightning { get; init; }

    /// <summary>Optional clouds of smoke. Only the scene color output draws them.</summary>
    public RenderSmokes? Smokes { get; init; }

    /// <summary>Optional dust, sparks and chips. Only the scene color output draws them.</summary>
    public RenderParticles? Particles { get; init; }

    /// <summary>Optional jets behind engines. Only the scene color output draws them.</summary>
    public RenderPlumes? Plumes { get; init; }

    /// <summary>Optional sea around the planet. Only the scene color output draws it.</summary>
    public RenderWater? Water { get; init; }

    /// <summary>Optional darkening of corners, gaps and contact lines. Only the scene color output draws it.</summary>
    public RenderAmbientOcclusion? AmbientOcclusion { get; init; }

    /// <summary>Optional light between near surfaces. It takes the place of <see cref="AmbientOcclusion"/>. Only the scene color
    /// output draws it.</summary>
    public RenderNearLight? NearLight { get; init; }

    /// <summary>Optional shade of the cloud layers of <see cref="Sky"/> on terrain and props.</summary>
    public RenderCloudShadows? CloudShadows { get; init; }

    /// <summary>Optional light that the ground around gives back, in place of the even ambient light. Needs <see cref="Sunlight"/>
    /// and <see cref="D3D12DiagnosticsOptions.BouncedLight"/>.</summary>
    public RenderBouncedLight? BouncedLight { get; init; }

    /// <summary>Lamps, fires and other lights near the camera, in metres from the origin of its local frame. They light
    /// terrain and props, and cast no shadows yet. See <see cref="RenderScene.Lamps"/>.</summary>
    public ImmutableArray<RenderLamp> Lamps { get; init; }

    /// <summary>Optional canonical sky for this volume view.</summary>
    public RenderSky? Sky { get; init; }

    /// <summary>Optional last steps before the display. Only the scene color output runs them.</summary>
    public RenderImage? Image { get; init; }
}

/// <summary>Returns packed RGBA8 (red in the low byte), or null to reject the candidate. Terrain is always opaque.
/// The top byte is the strength of <see cref="VolumeCamera.TerrainGrain"/> at this vertex. Use 255 without a reason for less.
/// With <see cref="VolumeCamera.GroundTextures"/> it names the kinds of ground instead.</summary>
/// <remarks>Use an immutable, thread-safe policy with deterministic, non-blocking and allocation-free evaluation.
/// One terrain generation is evaluated on several threads at once.</remarks>
public delegate uint? VolumeTerrainColorEvaluator(PlanetVector positionMeters, ushort material);

/// <summary>A <see cref="VolumeTerrainColorEvaluator"/> that also knows how the ground lies, for bare rock on steep ground.</summary>
/// <param name="normal">Outward direction of the ground at this vertex in the axes of the planet, with a length of about one.</param>
public delegate uint? VolumeTerrainSurfaceEvaluator(PlanetVector positionMeters, Vector3 normal, ushort material);

public sealed partial class D3D12Renderer
{
    private readonly VolumeStreamingCoordinator? _volume;
    private readonly ulong _volumeEpoch;
    private readonly VolumeTerrainSurfaceEvaluator? _volumeColors;
    private readonly bool _volumeAppearanceGeometry;
    private readonly VolumeRendererAuthority? _volumeAuthority;
    private readonly Lock _volumeGate = new();
    private readonly VolumeReadinessNotification _volumeReadiness = new();
    private bool _holdsOrbitalImage;
    private bool _volumePacking;
    private VolumeStage? _volumeStage;
    // Bound to the exact registration, so retry, replacement and rejection need no separate settlement.
    private readonly ConditionalWeakTable<VolumeFrameRegistration, DistantTerrainBounds> _volumeDistant = [];
    private VolumeFrameRegistration? _volumeStaged;
    private VolumeFrameRegistration? _volumeInstalled;
    private AcknowledgedVolumeView? _acknowledgedVolumeView;
    private VolumeMask? _volumeMask;
    private VolumeMask? _volumeConfirmedMask;
    // Waits until the render owner has settled the preceding submission.
    private VolumeMask? _volumeRequestedHold;
    private ulong _volumeHoldSequence;
    private int _volumeClosed;
    private bool VolumeAdmissionOpen => Volatile.Read(ref _volumeClosed) == 0 && _meshRuntimeFence is { IsOpen: true };

    private sealed record VolumeMask(VolumeViewIdentity View, ulong Sequence);

    private readonly record struct AcknowledgedVolumeView(VolumeFrameRegistration Registration, RenderFrame Frame);

    private sealed class VolumeStage(VolumeStreamingLease lease, VolumeTerrainPack pack, long nativeLimit)
    {
        public VolumeStreamingLease Lease { get; } = lease;
        public VolumeTerrainPack Pack { get; } = pack;
        public long NativeLimit { get; } = nativeLimit;
        // Only the render owner creates, transfers or disposes this handle.
        public GpuDevice.MeshGeometry? Native { get; set; }
        public VolumeFrameRegistration? Registration { get; set; }
        public bool Rejected { get; set; }
        public DistantTerrainBounds? Distant { get; init; }
    }

    // Keeps the drawn extent of one registration without retaining the sheet itself.
    internal sealed class DistantTerrainBounds(PlanetDistantTerrain distant)
    {
        internal PropPoint Minimum { get; } = new(distant.MinimumMeters.X, distant.MinimumMeters.Y, distant.MinimumMeters.Z);
        internal PropPoint Maximum { get; } = new(distant.MaximumMeters.X, distant.MaximumMeters.Y, distant.MaximumMeters.Z);
        internal double OuterRadiusMeters { get; } = distant.OuterRadiusMeters;
        private readonly bool _reachesHorizon = distant.ReachesHorizon;

        /// <summary>With ground to the horizon the stored depth holds every occluder of the scene, like the globe of an orbital
        /// session. Bounds of several kilometres leave no room for the rounding ledger of the exact proof, which then would
        /// refuse every pixel. A far plane in front of the last ground would show sky there, so it keeps the exact proof.</summary>
        internal bool CompletesScene(PropPoint eye, double farPlaneMeters)
        {
            if (!_reachesHorizon)
                return false;
            double x = Math.Max(Math.Abs(eye.X - Minimum.X), Math.Abs(eye.X - Maximum.X)),
                y = Math.Max(Math.Abs(eye.Y - Minimum.Y), Math.Abs(eye.Y - Maximum.Y)),
                z = Math.Max(Math.Abs(eye.Z - Minimum.Z), Math.Abs(eye.Z - Maximum.Z));
            return x * x + y * y + z * z < farPlaneMeters * farPlaneMeters;
        }

        /// <summary>Extends the box in which the foreground composite may use a stored opaque depth.</summary>
        /// <remarks>The same registration draws the sheet, so a stored depth is the first drawn surface there too.
        /// Pixels without a stored depth still need their own proof from the fine box. The margin keeps the edge
        /// fade of the box away from the outermost hills.</remarks>
        internal (PropPoint Minimum, PropPoint Maximum) ExpandForegroundSupport(PropPoint fineMinimum, PropPoint fineMaximum,
            double cellSize)
        {
            var margin = 8 * cellSize;
            return (new(Math.Min(fineMinimum.X, Minimum.X - margin), Math.Min(fineMinimum.Y, Minimum.Y - margin),
                    Math.Min(fineMinimum.Z, Minimum.Z - margin)),
                new(Math.Max(fineMaximum.X, Maximum.X + margin), Math.Max(fineMaximum.Y, Maximum.Y + margin),
                    Math.Max(fineMaximum.Z, Maximum.Z + margin)));
        }
    }

    /// <summary>Creates the WP11 provider for a single streaming authority and renderer epoch.</summary>
    public static D3D12Renderer CreateWithVolumeTerrain(WindowsHostModule window, IRuntimeOwnership ownership,
        VolumeStreamingCoordinator terrain, ulong rendererEpoch, D3D12DiagnosticsOptions diagnostics = default,
        bool useWarp = false, TimeSpan? startupTimeout = null, TimeSpan? operationTimeout = null) =>
        new(window, ownership, terrain, rendererEpoch, diagnostics, useWarp, startupTimeout, operationTimeout, null);

    /// <summary>Creates a volume renderer that packs canonical material IDs and triplanar coordinates within the existing geometry credits.</summary>
    /// <remarks>Attach a texture handoff before startup to publish a terrain palette for the active view.</remarks>
    public static D3D12Renderer CreateWithTexturedVolumeTerrain(WindowsHostModule window, IRuntimeOwnership ownership,
        VolumeStreamingCoordinator terrain, ulong rendererEpoch, D3D12DiagnosticsOptions diagnostics = default,
        bool useWarp = false, TimeSpan? startupTimeout = null, TimeSpan? operationTimeout = null) =>
        new(window, ownership, terrain, rendererEpoch, diagnostics, useWarp, startupTimeout, operationTimeout, null, includeTerrainAppearance: true);

    /// <summary>Creates a textured volume renderer on the existing device session.</summary>
    /// <remarks>
    /// Attach a fresh texture handoff before startup. Publish appearance against the coordinator's world
    /// identity and the exact publication's view, terrain revision, and generation.
    /// If canonical appearance geometry exceeds either the reserved packing or native credits, the renderer
    /// uses the existing colored geometry for that generation. This factory does not increase either credit.
    /// </remarks>
    public static D3D12Renderer CreateWithTexturedSessionVolumeTerrain(WindowsHostModule window,
        IRuntimeOwnership ownership, VolumeStreamingCoordinator terrain, ulong rendererEpoch, D3D12DeviceSession session,
        VolumeTerrainColorEvaluator? colorEvaluator = null, TimeSpan? startupTimeout = null, TimeSpan? operationTimeout = null) =>
        OnSession(window, ownership, terrain, rendererEpoch, session, IgnoreNormal(colorEvaluator), startupTimeout, operationTimeout, appearance: true);

    /// <summary>Creates a textured volume renderer on the existing device session, with a color policy that also follows the slope of the ground.
    /// Null keeps the colors of the materials.</summary>
    public static D3D12Renderer CreateWithTexturedSessionVolumeTerrain(WindowsHostModule window,
        IRuntimeOwnership ownership, VolumeStreamingCoordinator terrain, ulong rendererEpoch, D3D12DeviceSession session,
        VolumeTerrainSurfaceEvaluator? surfaceEvaluator, TimeSpan? startupTimeout = null, TimeSpan? operationTimeout = null) =>
        OnSession(window, ownership, terrain, rendererEpoch, session, surfaceEvaluator, startupTimeout, operationTimeout, appearance: true);

    /// <summary>Creates a volume renderer with a fixed terrain color policy.</summary>
    public static D3D12Renderer CreateWithColoredVolumeTerrain(WindowsHostModule window, IRuntimeOwnership ownership,
        VolumeStreamingCoordinator terrain, ulong rendererEpoch, VolumeTerrainColorEvaluator colorEvaluator,
        D3D12DiagnosticsOptions diagnostics = default, bool useWarp = false,
        TimeSpan? startupTimeout = null, TimeSpan? operationTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(colorEvaluator);
        return CreateWithColoredVolumeTerrain(window, ownership, terrain, rendererEpoch, IgnoreNormal(colorEvaluator)!, diagnostics,
            useWarp, startupTimeout, operationTimeout);
    }

    /// <summary>Creates a volume renderer with a fixed terrain color policy that also follows the slope of the ground.</summary>
    public static D3D12Renderer CreateWithColoredVolumeTerrain(WindowsHostModule window, IRuntimeOwnership ownership,
        VolumeStreamingCoordinator terrain, ulong rendererEpoch, VolumeTerrainSurfaceEvaluator surfaceEvaluator,
        D3D12DiagnosticsOptions diagnostics = default, bool useWarp = false,
        TimeSpan? startupTimeout = null, TimeSpan? operationTimeout = null)
    {
        ArgumentNullException.ThrowIfNull(surfaceEvaluator);
        return new(window, ownership, terrain, rendererEpoch, diagnostics, useWarp, startupTimeout, operationTimeout, null, surfaceEvaluator);
    }

    private static D3D12Renderer OnSession(WindowsHostModule window, IRuntimeOwnership ownership, VolumeStreamingCoordinator terrain,
        ulong rendererEpoch, D3D12DeviceSession session, VolumeTerrainSurfaceEvaluator? evaluator, TimeSpan? startupTimeout,
        TimeSpan? operationTimeout, bool appearance)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new(window, ownership, terrain, rendererEpoch, session.Diagnostics, session.UseWarp,
            startupTimeout, operationTimeout, null, evaluator, appearance) { _deviceSession = session };
    }

    private static VolumeTerrainSurfaceEvaluator? IgnoreNormal(VolumeTerrainColorEvaluator? evaluator) =>
        evaluator is null ? null : (position, _, material) => evaluator(position, material);

    internal D3D12Renderer(WindowsHostModule window, IRuntimeOwnership ownership,
        VolumeStreamingCoordinator terrain, ulong rendererEpoch, D3D12DiagnosticsOptions diagnostics,
        bool useWarp, TimeSpan? startupTimeout, TimeSpan? operationTimeout, GpuRetirementTestHooks? hooks,
        VolumeTerrainSurfaceEvaluator? colorEvaluator = null, bool includeTerrainAppearance = false)
        : this(diagnostics, window, ownership, useWarp, startupTimeout, operationTimeout)
    {
        ArgumentNullException.ThrowIfNull(terrain);
        ArgumentOutOfRangeException.ThrowIfZero(rendererEpoch);
        _volumeAuthority = terrain.TryBindRenderer(rendererEpoch)
            ?? throw new InvalidOperationException("The renderer epoch must be fresh, held and exclusively bound.");
        _volume = terrain;
        _volumeEpoch = rendererEpoch;
        _volumeColors = colorEvaluator;
        _volumeAppearanceGeometry = includeTerrainAppearance;
        _retirementHooks = hooks;
        _admission = RendererFrameAdmission.CreateWithPairedRegionFrames();
        _initialGeometry = new RenderMeshRegion([new(RenderMesh.Create([], []), Vector3.Zero)]);
    }

    /// <summary>Requests a neutral mask. The provider confirms it after successful Present and queue retirement.</summary>
    public RenderSubmissionResult TrySubmitVolumeMask(VolumeViewIdentity view, ulong sequence, Vector4 clearColor) =>
        TrySubmitVolumeMask(view, sequence, clearColor, null);

    /// <summary>Presents a sky or clear color while terrain publication is held.</summary>
    public RenderSubmissionResult TrySubmitVolumeMask(VolumeViewIdentity view, ulong sequence, Vector4 clearColor, RenderSky? sky)
    {
        RenderSubmissionResult result;
        lock (_volumeGate)
        {
            if (!VolumeAdmissionOpen)
                return RenderSubmissionResult.Closed;
            if (_volume is null || view.RendererEpoch != _volumeEpoch || !_volume.CanRequestMask(view))
                return RenderSubmissionResult.InvalidFrame;
            if (sequence <= _volumeHoldSequence)
                return RenderSubmissionResult.StaleSequence;
            var previous = _volumeMask;
            _volumeMask = new(view, sequence);
            result = _admission.TrySubmitPairedMask(new(sequence, clearColor) { Sky = sky });
            if (result is not (RenderSubmissionResult.Accepted or RenderSubmissionResult.Replaced))
                _volumeMask = previous;
            else
                _volumeRequestedHold = null;
        }

        if (result is RenderSubmissionResult.Accepted or RenderSubmissionResult.Replaced)
            Wake();
        return result;
    }

    /// <summary>Keeps the last orbital image in the window instead of a mask while the first terrain is prepared.</summary>
    /// <param name="view">The held view that the first terrain will publish.</param>
    /// <param name="sequence">Identifies the hold in the terrain journal. Later frames need a higher sequence.</param>
    /// <returns>False when there is no such image or this renderer already accepted a frame. Submit a mask then.</returns>
    /// <remarks>The immediately preceding renderer of the same device session must have presented an orbital scene in
    /// this window and stopped cleanly. Nothing of a scene is presented, so <see cref="RendererSnapshot.LastPresentedSequence"/>
    /// does not advance. No terrain of an older view can be visible, because this renderer has not drawn any.</remarks>
    public bool TryHoldOrbitalImage(VolumeViewIdentity view, ulong sequence)
    {
        lock (_volumeGate)
        {
            if (!VolumeAdmissionOpen || _volume is null || sequence == 0 || view.RendererEpoch != _volumeEpoch ||
                _volumeMask is not null || _volumeInstalled is not null || _volumeStaged is not null ||
                Read() is not { Lifecycle: RendererLifecycle.Running, LastAcceptedSequence: 0 } ||
                _deviceSession?.FollowsRetiredOrbitalPresent(_window) != true || !_volume.CanRequestMask(view) ||
                !_volume.ConfirmMask(view, _volumeAuthority, sequence))
                return false;
            _volumeConfirmedMask = new(view, sequence);
            Volatile.Write(ref _holdsOrbitalImage, true);
        }

        // An interface can wait already. The owner now has an image to draw it over.
        Wake();
        return true;
    }

    /// <summary>Keeps the last presented image in the window instead of a mask until the terrain of a new view replaces it.</summary>
    /// <param name="view">The held view that the next terrain will publish.</param>
    /// <param name="sequence">Identifies the hold in the terrain journal. Later frames need a higher sequence.</param>
    /// <returns>False when terrain is not the last image of this renderer, or this view already has a hold. Submit a mask then.</returns>
    /// <remarks>Nothing is presented, so do not wait for <paramref name="sequence"/>. The renderer confirms the view after
    /// the preceding submission has settled and before it reports terrain staged after this call as ready. The image
    /// shows the previous view while movement is held. Use a mask where that would mislead, such as for a distant destination.
    /// A confirmed view accepts no mask. To show one while the terrain takes long, change the view again.</remarks>
    public bool TryHoldTerrainImage(VolumeViewIdentity view, ulong sequence)
    {
        lock (_volumeGate)
        {
            if (!VolumeAdmissionOpen || _volume is null || view.RendererEpoch != _volumeEpoch ||
                _volumeRequestedHold?.View == view || _volumeInstalled is not { } installed || _volumeMask?.Sequence > installed.Frame ||
                Read() is not { Lifecycle: RendererLifecycle.Running } status ||
                sequence <= Math.Max(_volumeHoldSequence, status.LastAcceptedSequence) ||
                status.LastPresentedSequence < installed.Frame || !_volume.CanRequestMask(view))
                return false;
            _volumeRequestedHold = new(view, sequence);
            _volumeHoldSequence = sequence;
        }

        Wake();
        return true;
    }

    // The render owner calls this only while no submission is in flight.
    private void ConfirmVolumeHold()
    {
        if (_volumeRequestedHold is not { } hold)
            return;
        _volumeRequestedHold = null;
        if (VolumeAdmissionOpen && _volume!.CanRequestMask(hold.View) &&
            _volume.ConfirmMask(hold.View, _volumeAuthority, hold.Sequence))
        {
            _volumeConfirmedMask = hold;
            _acknowledgedVolumeView = null;
        }
    }

    /// <summary>Reserves and packs one private candidate, then schedules its native preparation.</summary>
    public MeshReplacementSubmissionResult TryStageVolumeTerrain(ulong generation) =>
        TryStageVolumeTerrainCore(generation, null, null, out _);

    /// <summary>Optionally prepares bounded terrain-height metadata on the private candidate.</summary>
    /// <remarks>Packing runs beside the preparation, and the call returns after both.
    /// No owner/frame-recording gate is held during preparation. Missing data or credits leave
    /// fog unavailable and do not prevent ordinary terrain staging.</remarks>
    public MeshReplacementSubmissionResult TryStageVolumeTerrain(ulong generation, NorthGroundFogFootprint groundFog) =>
        TryStageVolumeTerrainCore(generation, groundFog, null, out _);

    /// <summary>Stages the candidate together with an optional coarse sheet around its near window.</summary>
    /// <param name="distantIncluded">True when the staged geometry draws the sheet. The sheet is left out when it
    /// surrounds another window, its color is refused, or the generation's remaining credits cannot hold it with
    /// the same appearance as the near terrain. Near terrain is then staged exactly as without the sheet.</param>
    /// <remarks>Unqualified opt-in preview. A sheet with its own surface, see <see cref="PlanetDistantTerrain.WithSurface"/>, keeps
    /// those colors, and the color policy is not asked for it. The sheet is drawing data only: collision, publication, fine coverage
    /// and near-clearance proofs keep using the near meshes. Raise <see cref="VolumeCamera.FarPlane"/> to see it.</remarks>
    public MeshReplacementSubmissionResult TryStageVolumeTerrain(ulong generation, NorthGroundFogFootprint? groundFog,
        PlanetDistantTerrain distant, out bool distantIncluded)
    {
        ArgumentNullException.ThrowIfNull(distant);
        return TryStageVolumeTerrainCore(generation, groundFog, distant, out distantIncluded);
    }

    private MeshReplacementSubmissionResult TryStageVolumeTerrainCore(ulong generation, NorthGroundFogFootprint? groundFog,
        PlanetDistantTerrain? distant, out bool distantIncluded)
    {
        distantIncluded = false;
        VolumeStreamingLease? lease;
        VolumeResources credits;
        long packingBytes;
        VolumeTerrainPack? installed;
        lock (_volumeGate)
        {
            if (!VolumeAdmissionOpen)
                return MeshReplacementSubmissionResult.Closed;
            if (_volume is null || Read().Lifecycle != RendererLifecycle.Running)
                return MeshReplacementSubmissionResult.NotRunning;
            if (_volumePacking || _volumeStage is not null || _volumeStaged is not null)
                return MeshReplacementSubmissionResult.Backpressure;
            lease = _volume.TryAcquirePreparedGeometry(_volumeAuthority!, generation, out credits, out packingBytes);
            if (lease is null)
                return MeshReplacementSubmissionResult.StaleGeneration;
            _volumePacking = true;
            installed = _volumeInstalledPack;
        }

        try
        {
            if (lease.Info.View.RendererEpoch != _volumeEpoch)
                return MeshReplacementSubmissionResult.StaleGeneration;

            var nativeLimit = NativeLimit(credits);
            var meshes = lease.Meshes;
            var sheet = distant is not null && meshes.Length != 0 &&
                distant.Surrounds(meshes[0].Descriptor, lease.Info.Minimum, lease.Info.Width) ? distant.Mesh : null;
            // The caller waits for both. They share only the immutable meshes, and the fog heights have their own credits.
            var candidate = lease;
            var fog = groundFog is { } request ? Task.Run(() => candidate.TryPrepareGroundFogCoverage(request)) : null;
            VolumeTerrainPack? pack;
            bool colorRejected, included;
            try
            {
                pack = PackVolumeTerrainReusing(meshes, sheet, candidate.Info.View.Frame, nativeLimit, packingBytes,
                    _volumeColors, out colorRejected, out included, _volumeAppearanceGeometry, installed);
            }
            finally
            {
                // The preparation must not outlive the lease or the packing slot of this call.
                _ = fog?.GetAwaiter().GetResult();
            }
            if (pack is not null && _diagnosticsOptions.BouncedLight)
                pack.AddBouncedSurface(installed);
            if (pack is null)
                return colorRejected ? MeshReplacementSubmissionResult.InvalidRegion : MeshReplacementSubmissionResult.Backpressure;
            lock (_volumeGate)
            {
                if (!VolumeAdmissionOpen || !_volume.IsCurrentPresentationCandidate(lease.Info))
                    return MeshReplacementSubmissionResult.StaleGeneration;
                _volumeStage = new(lease, pack, nativeLimit) { Distant = included ? new(distant!) : null };
                distantIncluded = included;
                lease = null;
            }

            Wake();
            return MeshReplacementSubmissionResult.Accepted;
        }
        catch (ArgumentException)
        {
            // A valid lattice need not fit a particular float render origin.
            return MeshReplacementSubmissionResult.InvalidRegion;
        }
        finally
        {
            lease?.Dispose();
            lock (_volumeGate)
                _volumePacking = false;
        }
    }

    /// <summary>Reports whether the owner has actually allocated and filled the private GPU buffer.</summary>
    public bool IsVolumeTerrainReady(ulong generation)
    {
        lock (_volumeGate)
            return VolumeAdmissionOpen && _volumeStage is { Native: not null } stage &&
                stage.Lease.Info.Generation == generation && _volume!.IsCurrentPresentationCandidate(stage.Lease.Info);
    }

    /// <summary>Waits for native preparation of the exact currently staged generation.</summary>
    /// <returns>True only while the original stage satisfies <see cref="IsVolumeTerrainReady"/>;
    /// false when it is absent, replaced, rejected, no longer current, or closed.</returns>
    /// <remarks>This is a notification, not publication authority or a GPU retirement wait.
    /// Coordinator-only invalidation has no renderer notification: callers must retain their
    /// cancellation/deadline and health checks. A wake always rechecks current candidate ownership.</remarks>
    public ValueTask<bool> WaitForVolumeTerrainReadyAsync(ulong generation, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        lock (_volumeGate)
        {
            var original = _volumeStage;
            if (original is null || original.Lease.Info.Generation != generation)
                return ValueTask.FromResult(false);

            return _volumeReadiness.WaitAsync(_volumeGate, ReadState, token);

            VolumeReadinessState ReadState()
            {
                if (!ReferenceEquals(original, _volumeStage) || original.Rejected || !VolumeAdmissionOpen ||
                    Read().Lifecycle != RendererLifecycle.Running ||
                    !_volume!.IsCurrentPresentationCandidate(original.Lease.Info))
                    return VolumeReadinessState.Invalid;
                return IsVolumeTerrainReady(generation) ? VolumeReadinessState.Ready : VolumeReadinessState.Pending;
            }
        }
    }

    /// <summary>Prepares the Core swap after native preparation and a retired mask or held image for that exact view.</summary>
    public PreparedBarrierPublication? TryPrepareVolumePublication(ulong generation, CandidateSet candidates,
        ImmutableArray<BatchDisposition> dispositions, out MeshReplacementSubmissionResult result,
        IWorldStateRoot? composedState = null) =>
        PrepareVolumePublication(generation, candidates, dispositions, composedState, null, null, out result, out _, out _);

    /// <summary>Prepares terrain and a verified relocation after the exact native stage and mask have retired.</summary>
    /// <remarks>The destination is provisional until Core commits the returned publication.</remarks>
    public PreparedBarrierPublication? TryPrepareVolumeRelocation(ulong generation, CandidateSet candidates,
        ImmutableArray<BatchDisposition> dispositions, VolumeRelocationRequest request,
        out VolumeRelocationStatus status, out PlanetWalkState? destination,
        Func<VolumeCapsule, VolumeCapsule, VolumeSweepResult>? sweepStatic = null) =>
        PrepareVolumePublication(generation, candidates, dispositions, null, request, sweepStatic, out _, out status, out destination);

    private PreparedBarrierPublication? PrepareVolumePublication(ulong generation, CandidateSet candidates,
        ImmutableArray<BatchDisposition> dispositions, IWorldStateRoot? composedState,
        VolumeRelocationRequest? relocation, Func<VolumeCapsule, VolumeCapsule, VolumeSweepResult>? sweepStatic,
        out MeshReplacementSubmissionResult result, out VolumeRelocationStatus status, out PlanetWalkState? destination)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        status = VolumeRelocationStatus.Unavailable;
        destination = null;
        lock (_volumeGate)
        {
            result = MeshReplacementSubmissionResult.Closed;
            if (!VolumeAdmissionOpen || _volume is null)
                return null;
            result = MeshReplacementSubmissionResult.Backpressure;
            if (!IsVolumeTerrainReady(generation) || _volumeConfirmedMask?.View != _volumeStage!.Lease.Info.View)
                return null;

            result = MeshReplacementSubmissionResult.StaleGeneration;
            var prepared = relocation is { } request
                ? _volume.TryPrepareRelocation(generation, candidates, dispositions, request, out status, out destination, sweepStatic, _volumeAuthority)
                : _volume.TryPreparePublication(generation, candidates, dispositions, composedState, _volumeAuthority);
            if (prepared is not null)
                result = MeshReplacementSubmissionResult.Accepted;
            return prepared;
        }
    }

    /// <summary>Queues the prepared, committed generation and exact camera together.</summary>
    public MeshReplacementSubmissionResult TrySubmitVolumeTerrain(ulong generation, ulong sequence, in VolumeCamera camera)
    {
        MeshReplacementSubmissionResult result;
        lock (_volumeGate)
        {
            if (!VolumeAdmissionOpen)
                return MeshReplacementSubmissionResult.Closed;
            if (_volume is null || camera.View.RendererEpoch != _volumeEpoch ||
                !TryCreateVolumeFrame(camera, sequence, out var frame))
                return MeshReplacementSubmissionResult.InvalidRegion;
            if (Read().Lifecycle != RendererLifecycle.Running)
                return MeshReplacementSubmissionResult.NotRunning;
            if (_volumeInstalled?.Info.Generation == generation)
                return MeshReplacementSubmissionResult.DuplicateGeneration;
            if (_volumeStaged is not null)
                return MeshReplacementSubmissionResult.Backpressure;
            if (_volumeStage is not { Native: not null } stage || stage.Lease.Info.Generation != generation ||
                stage.Lease.Info.View != camera.View || sequence <= Math.Max(_volumeHoldSequence, Read().LastAcceptedSequence))
                return MeshReplacementSubmissionResult.StaleGeneration;

            var registration = _volume.TryRegisterPreparedFrame(_volumeAuthority!, stage.Lease, sequence);
            if (registration is null)
                return MeshReplacementSubmissionResult.StaleGeneration;
            stage.Registration = registration;
            if (stage.Distant is { } drawn)
                _volumeDistant.Add(registration, drawn);
            Volatile.Write(ref _volumeStaged, registration);
            if (camera.Sky is { Optical.VolumeSky: true })
                PrepareNextVolumeOpticalCoverage(registration);
            result = _admission.MeshRegionReplacement!.TrySubmitPairedRegion(generation, stage.Pack.Region, frame);
            if (result != MeshReplacementSubmissionResult.Accepted)
            {
                stage.Rejected = true;
                _volumeReadiness.Signal();
                Volatile.Write(ref _volumeStaged, null);
            }
        }

        Wake();
        return result;
    }

    /// <summary>Queues a camera update projected in the already presented generation's origin.</summary>
    public RenderSubmissionResult TrySubmitVolumeCamera(ulong generation, ulong sequence, in VolumeCamera camera)
    {
        RenderSubmissionResult result;
        lock (_volumeGate)
        {
            if (!VolumeAdmissionOpen)
                return RenderSubmissionResult.Closed;
            if (_volume is null || _volumeInstalled is not { } installed || installed.Info.Generation != generation ||
                installed.Info.View != camera.View || Read().LastPresentedSequence < installed.Frame || !_volume.IsCurrentFrame(installed) ||
                !TryCreateVolumeFrame(camera, sequence, out var frame))
                return RenderSubmissionResult.InvalidFrame;
            if (camera.Sky is { Optical.VolumeSky: true })
                PrepareVolumeOpticalCoverage(installed);
            result = _admission.MeshRegionReplacement!.TrySubmitPairedCamera(generation, frame);
        }

        if (result is RenderSubmissionResult.Accepted or RenderSubmissionResult.Replaced)
            Wake();
        return result;
    }

    internal static bool TryCreateVolumeFrame(in VolumeCamera camera, ulong sequence, out RenderFrame frame)
    {
        frame = default;
        if (camera.View.Frame.Revision == 0)
            return false;
        var cliffs = camera.TerrainCliffRadiusMeters;
        if (cliffs is not (0 or (>= 1 and <= VolumeCamera.MaximumCliffRadiusMeters)))
            return false;
        Vector3 local;
        try
        {
            local = camera.View.Frame.ToLocal(camera.Position);
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }

        // A light at the eye has no visible shadows.
        var shadows = camera.TerrainShadows && camera.Sunlight is not { EyeRangeMeters: > 0 };
        frame = new(sequence, camera.ClearColor, new RenderScene(Matrix4x4.Identity, camera.Tint,
            Matrix4x4.CreateLookTo(local, camera.Forward, camera.Up), camera.FieldOfView, camera.NearPlane, camera.FarPlane)
        {
            PropOrigin = new(camera.View.Frame.Origin.X, camera.View.Frame.Origin.Y, camera.View.Frame.Origin.Z),
            PropEye = new(camera.Position.X, camera.Position.Y, camera.Position.Z),
            Fog = camera.Fog,
            Rain = camera.Rain,
            Lightning = camera.Lightning,
            Smokes = camera.Smokes,
            Particles = camera.Particles,
            Plumes = camera.Plumes,
            Water = camera.Water,
            AmbientOcclusion = camera.AmbientOcclusion,
            NearLight = camera.NearLight,
            CloudShadows = camera.Sunlight is { EyeRangeMeters: > 0 } ? null : camera.CloudShadows,
            BouncedLight = camera.BouncedLight,
            Sunlight = camera.Sunlight,
            Lamps = camera.Lamps,
            TerrainMaterial = camera.TerrainMaterial,
            ShadowOrigin = shadows ? new(camera.View.Frame.Origin.X,
                camera.View.Frame.Origin.Y, camera.View.Frame.Origin.Z) : null,
            PropShadows = shadows && camera.PropShadows,
            PropReceiveShadows = shadows && camera.PropReceiveShadows,
            PropSunlight = camera.PropSunlight,
            PropSurfaces = camera.PropSurfaces,
            PropGroundReflectance = camera.PropGroundReflectance,
            PropWind = camera.PropWind,
            TerrainGrainOffset = camera is { TerrainGrain: true, Sunlight: not null, TerrainMaterial: null }
                ? GrainOffset(camera.View.Frame.Origin) : null,
            TerrainRock = camera.TerrainRock,
            GroundTextures = camera.GroundTextures,
            TerrainCliffs = cliffs > 0 && camera is { TerrainGrain: true, Sunlight: { EyeRangeMeters: 0 }, TerrainMaterial: null }
                ? new((float)camera.View.Frame.Origin.X, (float)camera.View.Frame.Origin.Y, (float)camera.View.Frame.Origin.Z, cliffs)
                : null,
        }) { Sky = camera.Sky, Image = camera.Image };
        return frame.IsValid;
    }

    private static Vector3 GrainOffset(in PlanetVector origin)
    {
        return new(Wrap(origin.X), Wrap(origin.Y), Wrap(origin.Z));

        static float Wrap(double value)
        {
            const double period = RenderScene.TerrainGrainPeriod;
            return (float)(value - period * Math.Floor(value / period));
        }
    }

    private static long NativeLimit(VolumeResources credits) =>
        Math.Min(GpuDevice.MaximumNativeMeshBytes / 2, Math.Min(credits.NativeBytes,
            Math.Min(credits.UploadBytes, credits.RetirementBytes)));

    private const int VolumeTrianglesPerMesh = RenderMesh.MaximumVertexCount / 3;
    private const int MaximumVolumeTriangles = VolumeTrianglesPerMesh * RenderMeshRegion.MaximumInstanceCount;

    // Position, index, color and normal of one packed vertex.
    private const int VolumePackingBytes = 12 + sizeof(uint) * 3;

    private static bool FitsVolumeGeometry(int triangles, long nativeLimit, int appearanceBytes = 0)
    {
        // D3D12's default buffer alignment. The native allocator also checks the actual charge.
        var payload = (long)triangles * 3 * (20 + sizeof(uint) + appearanceBytes);
        var aligned = (payload + 65535) & ~65535L;
        return triangles <= MaximumVolumeTriangles && aligned <= nativeLimit;
    }

    internal static RenderMeshRegion? PackVolumeTerrain(ReadOnlySpan<PlanetVolumeMesh> meshes,
        PlanetLocalFrame origin, long nativeLimit, long packingBytes = long.MaxValue) =>
        PackVolumeTerrain(meshes, origin, nativeLimit, packingBytes, null, out _);

    internal static RenderMeshRegion? PackVolumeTerrain(ReadOnlySpan<PlanetVolumeMesh> meshes,
        PlanetLocalFrame origin, long nativeLimit, long packingBytes, VolumeTerrainSurfaceEvaluator? colorEvaluator,
        out bool colorRejected, bool includeTerrainAppearance = false) =>
        PackVolumeBatches(meshes, origin, nativeLimit, packingBytes, colorEvaluator, out colorRejected, includeTerrainAppearance, null);

    private static RenderMeshRegion? PackVolumeBatches(ReadOnlySpan<PlanetVolumeMesh> meshes,
        PlanetLocalFrame origin, long nativeLimit, long packingBytes, VolumeTerrainSurfaceEvaluator? colorEvaluator,
        out bool colorRejected, bool includeTerrainAppearance, VolumeTerrainDiff? known)
    {
        colorRejected = false;
        var count = 0;
        foreach (var mesh in meshes)
        {
            if (mesh.Triangles.Length > MaximumVolumeTriangles - count)
                return null;
            count += mesh.Triangles.Length;
        }

        if (!FitsVolumePacking(count, nativeLimit, packingBytes, ref includeTerrainAppearance))
            return null;

        var batches = new VolumeBatch[Math.Max(1, (count + VolumeTrianglesPerMesh - 1) / VolumeTrianglesPerMesh)];
        for (var batch = 0; batch < batches.Length; batch++)
            batches[batch] = new(Math.Min(count - batch * VolumeTrianglesPerMesh, VolumeTrianglesPerMesh) * 3, includeTerrainAppearance);
        if (count < 2 * VolumeTrianglesPerRange || Environment.ProcessorCount == 1)
            colorRejected = !WriteVolumeTriangles(meshes, 0, count, batches, origin, colorEvaluator, known);
        else
            colorRejected = !WriteVolumeRanges(meshes.ToArray(), count, batches, origin, colorEvaluator, known);
        if (colorRejected)
            return null;

        var instances = new RenderMeshInstance[batches.Length];
        for (var batch = 0; batch < batches.Length; batch++)
            instances[batch] = new(batches[batch].ToMesh(), Vector3.Zero);
        return new RenderMeshRegion(instances);
    }

    private static bool FitsVolumePacking(int count, long nativeLimit, long packingBytes, ref bool includeTerrainAppearance)
    {
        // Charge the vertices and one more batch. Packing no longer copies a batch, but the admission stays the same.
        var liveVertices = (long)(count + Math.Min(count, VolumeTrianglesPerMesh)) * 3;
        if (!FitsVolumeGeometry(count, nativeLimit) || liveVertices * VolumePackingBytes > packingBytes)
            return false;
        includeTerrainAppearance &= FitsVolumeGeometry(count, nativeLimit, TerrainAppearanceVertex.SizeInBytes) &&
            liveVertices * (VolumePackingBytes + TerrainAppearanceVertex.SizeInBytes) <= packingBytes;
        return true;
    }

    // Small enough to balance unequal cores, large enough to hide the cost of a worker.
    private const int VolumeTrianglesPerRange = 4096;

    private readonly record struct VolumeBatch(Vector3[] Positions, uint[] Indices, uint[] Colors, uint[] Normals,
        TerrainAppearanceVertex[] Appearance)
    {
        internal VolumeBatch(int vertices, bool appearance) : this(new Vector3[vertices], new uint[vertices],
            new uint[vertices], new uint[vertices], appearance ? new TerrainAppearanceVertex[vertices] : []) { }

        internal RenderMesh ToMesh() => RenderMesh.AdoptTerrain(Positions, Indices, Colors, Normals, Appearance);
    }

    /// <summary>Writes ranges of whole triangles on several threads. Every triangle has a fixed place in its batch.</summary>
    private static bool WriteVolumeRanges(PlanetVolumeMesh[] meshes, int count, VolumeBatch[] batches,
        PlanetLocalFrame origin, VolumeTerrainSurfaceEvaluator? colorEvaluator, VolumeTerrainDiff? known)
    {
        var ranges = (count + VolumeTrianglesPerRange - 1) / VolumeTrianglesPerRange;
        var accepted = new bool[ranges];
        var failures = new ExceptionDispatchInfo?[ranges];
        Parallel.For(0, ranges, range =>
        {
            var first = range * VolumeTrianglesPerRange;
            try
            {
                accepted[range] = WriteVolumeTriangles(meshes, first, Math.Min(count, first + VolumeTrianglesPerRange),
                    batches, origin, colorEvaluator, known);
            }
            catch (Exception exception)
            {
                failures[range] = ExceptionDispatchInfo.Capture(exception);
            }
        });
        // The first refusal in triangle order decides, as in a single pass.
        for (var range = 0; range < ranges; range++)
        {
            failures[range]?.Throw();
            if (!accepted[range])
                return false;
        }
        return true;
    }

    private static bool WriteVolumeTriangles(ReadOnlySpan<PlanetVolumeMesh> meshes, int first, int end, VolumeBatch[] batches,
        PlanetLocalFrame origin, VolumeTerrainSurfaceEvaluator? colorEvaluator, VolumeTerrainDiff? known)
    {
        var meshIndex = 0;
        var run = 0;
        var triangleIndex = first;
        for (var next = first; next < end; next++)
        {
            while (triangleIndex >= meshes[meshIndex].Triangles.Length)
                triangleIndex -= meshes[meshIndex++].Triangles.Length;

            var mesh = meshes[meshIndex];
            ref readonly var triangle = ref mesh.Triangles[triangleIndex++];
            ref readonly var batch = ref batches[next / VolumeTrianglesPerMesh];
            var vertex = next % VolumeTrianglesPerMesh * 3;
            if (known is not null && known.TryFind(next, ref run, out var packed, out var source))
                CopyVolumeTriangle(mesh, triangle, packed, source * 3, batch, vertex, origin);
            else if (!WriteVolumeTriangle(mesh, triangleIndex - 1, batch, vertex, origin, colorEvaluator))
                return false;
        }
        return true;
    }

    private static PlanetVector VolumePosition(PlanetVolumeMesh mesh, in VolumeVertex source)
    {
        var cell = mesh.Descriptor.CellSizeMeters;
        return new((mesh.Origin.X + (double)source.Position.X) * cell,
            (mesh.Origin.Y + (double)source.Position.Y) * cell,
            (mesh.Origin.Z + (double)source.Position.Z) * cell);
    }

    // Color, normal and mapping do not depend on the render origin. Positions do, down to their rounding.
    private static void CopyVolumeTriangle(PlanetVolumeMesh mesh, in VolumeTriangle triangle, RenderMesh packed, int source,
        in VolumeBatch batch, int vertex, PlanetLocalFrame origin)
    {
        batch.Positions[vertex] = origin.ToLocal(VolumePosition(mesh, triangle.A));
        batch.Positions[vertex + 1] = origin.ToLocal(VolumePosition(mesh, triangle.B));
        batch.Positions[vertex + 2] = origin.ToLocal(VolumePosition(mesh, triangle.C));
        for (var corner = 0; corner < 3; corner++)
            batch.Indices[vertex + corner] = packed.Indices[source + corner] - (uint)source + (uint)vertex;
        packed.Colors.Slice(source, 3).CopyTo(batch.Colors.AsSpan(vertex));
        packed.PackedNormals.Slice(source, 3).CopyTo(batch.Normals.AsSpan(vertex));
        if (batch.Appearance.Length != 0)
            packed.TerrainAppearance.Slice(source, 3).CopyTo(batch.Appearance.AsSpan(vertex));
    }

    private static bool WriteVolumeTriangle(PlanetVolumeMesh mesh, int place, in VolumeBatch batch, int vertex,
        PlanetLocalFrame origin, VolumeTerrainSurfaceEvaluator? colorEvaluator)
    {
        var (positions, indices, colors, normals, appearance) = batch;
        ref readonly var triangle = ref mesh.Triangles[place];
        var own = !mesh.Colors.IsEmpty;
        if (!WriteVertex(triangle.A, vertex) ||
            !WriteVertex(triangle.B, vertex + 1) ||
            !WriteVertex(triangle.C, vertex + 2))
            return false;
        if (appearance.Length != 0)
        {
            OrderTerrainMaterialTriangle(indices.AsSpan(vertex, 3), (uint)vertex,
                triangle.A.Material, triangle.B.Material, triangle.C.Material);
            WriteTerrainAppearance(appearance.AsSpan(vertex, 3),
                MapTerrainTexels(mesh, triangle.A.Position),
                MapTerrainTexels(mesh, triangle.B.Position),
                MapTerrainTexels(mesh, triangle.C.Position),
                triangle.A.Material, triangle.B.Material, triangle.C.Material);
        }
        return true;

        bool WriteVertex(in VolumeVertex source, int index)
        {
            var position = VolumePosition(mesh, source);
            positions[index] = origin.ToLocal(position);
            indices[index] = (uint)index;
            normals[index] = PackedTerrainNormal.Encode(source.Normal);
            if (own)
            {
                // Distant ground with its own surface. Terrain is always opaque, and the top byte is the strength of the fine structure.
                colors[index] = mesh.Colors[3 * place + index - vertex];
                return true;
            }
            if (colorEvaluator is null)
            {
                colors[index] = (source.Material % 3) switch
                {
                    0 => 0xff4688b8u,
                    1 => 0xff50905au,
                    _ => 0xffa06b63u
                };
                return true;
            }

            var evaluated = EvaluateVolumeColor(colorEvaluator, position, source.Normal, source.Material);
            if (!evaluated.HasValue)
                return false;
            colors[index] = evaluated.Value;
            return true;
        }
    }

    // A distant sheet reaches past the two-brick neighborhood of a near mesh. Move the whole
    // neighborhoods into the integer origin, which keeps the mapping continuous across both.
    private static PlanetTriplanarPoint MapTerrainTexels(PlanetVolumeMesh mesh, Vector3 position)
    {
        const float neighborhood = 2 * PlanetDescriptor.BrickEdge;
        if (Vector3.Clamp(position, Vector3.Zero, new(neighborhood)) == position)
            return PlanetTriplanarMapping.FromVolume(mesh.Descriptor, mesh.Origin, position);
        var shift = new Vector3(MathF.Floor(position.X / neighborhood), MathF.Floor(position.Y / neighborhood),
            MathF.Floor(position.Z / neighborhood)) * neighborhood;
        return PlanetTriplanarMapping.FromVolume(mesh.Descriptor, new(mesh.Origin.X + (long)shift.X,
            mesh.Origin.Y + (long)shift.Y, mesh.Origin.Z + (long)shift.Z), position - shift);
    }

    /// <summary>Packs near terrain and, if it fits, the distant sheet. The result does not depend on the thread use.</summary>
    /// <remarks>The caller waits for this work, so the sheet is packed beside the near terrain when the credits cover
    /// both at their peak. Otherwise it follows the near terrain within the credits that are left.</remarks>
    internal static RenderMeshRegion? PackVolumeTerrainWithDistant(ReadOnlySpan<PlanetVolumeMesh> meshes, PlanetVolumeMesh? distant,
        PlanetLocalFrame origin, long nativeLimit, long packingBytes, VolumeTerrainSurfaceEvaluator? colorEvaluator,
        out bool colorRejected, out bool distantIncluded, bool includeTerrainAppearance) =>
        PackVolumeTerrainWithDistant(meshes, distant, origin, nativeLimit, packingBytes, colorEvaluator, out colorRejected,
            out distantIncluded, includeTerrainAppearance, null);

    private static RenderMeshRegion? PackVolumeTerrainWithDistant(ReadOnlySpan<PlanetVolumeMesh> meshes, PlanetVolumeMesh? distant,
        PlanetLocalFrame origin, long nativeLimit, long packingBytes, VolumeTerrainSurfaceEvaluator? colorEvaluator,
        out bool colorRejected, out bool distantIncluded, bool includeTerrainAppearance, VolumeTerrainDiff? known)
    {
        distantIncluded = false;
        var beside = distant is not null && FitsBeside(meshes, distant, nativeLimit, packingBytes, includeTerrainAppearance)
            ? Task.Run(() => TryPackDistantTerrain(distant, origin, nativeLimit, packingBytes, colorEvaluator, includeTerrainAppearance))
            : null;
        RenderMeshRegion? near;
        RenderMeshRegion? sheet;
        try
        {
            near = PackVolumeBatches(meshes, origin, nativeLimit, packingBytes, colorEvaluator, out colorRejected, includeTerrainAppearance, known);
        }
        finally
        {
            // The sheet must not outlive the packing slot of this call.
            sheet = beside?.GetAwaiter().GetResult();
        }
        if (near is null || distant is null)
            return near;
        if (sheet is not null)
        {
            distantIncluded = true;
            return Combine(near, sheet);
        }
        if (beside is null && TryAppendDistantTerrain(near, distant, origin, nativeLimit, packingBytes, colorEvaluator, out var combined))
        {
            distantIncluded = true;
            return combined;
        }
        return near;
    }

    private static bool FitsBeside(ReadOnlySpan<PlanetVolumeMesh> meshes, PlanetVolumeMesh distant, long nativeLimit,
        long packingBytes, bool includeTerrainAppearance)
    {
        long near = 0;
        foreach (var mesh in meshes)
            near += mesh.Triangles.Length;
        long sheet = distant.Triangles.Length;
        if (sheet == 0 || near + sheet > MaximumVolumeTriangles || Batches(near) + Batches(sheet) > RenderMeshRegion.MaximumInstanceCount)
            return false;
        var extra = includeTerrainAppearance ? TerrainAppearanceVertex.SizeInBytes : 0;
        // Each side is charged one more batch, like near terrain without a sheet.
        var live = near + sheet + Math.Min(near, VolumeTrianglesPerMesh) + Math.Min(sheet, VolumeTrianglesPerMesh);
        return FitsVolumeGeometry((int)(near + sheet), nativeLimit, extra) && live * 3 * (VolumePackingBytes + extra) <= packingBytes;

        static long Batches(long triangles) => Math.Max(1, (triangles + VolumeTrianglesPerMesh - 1) / VolumeTrianglesPerMesh);
    }

    private static RenderMeshRegion? TryPackDistantTerrain(PlanetVolumeMesh distant, PlanetLocalFrame origin, long nativeLimit,
        long packingBytes, VolumeTerrainSurfaceEvaluator? colorEvaluator, bool appearance)
    {
        PlanetVolumeMesh[] meshes = [distant];
        try
        {
            var region = PackVolumeTerrain(meshes, origin, nativeLimit, packingBytes, colorEvaluator, out _, appearance);
            return region is null || appearance && region.Instances[0].Mesh.TerrainAppearance.IsEmpty ? null : region;
        }
        catch (ArgumentException)
        {
            // Only the sheet may exceed the float range of this render origin.
            return null;
        }
    }

    private static RenderMeshRegion Combine(RenderMeshRegion near, RenderMeshRegion distant)
    {
        RenderMeshInstance[] instances = [.. near.Instances, .. distant.Instances];
        return new(instances);
    }

    // The near region keeps its exact meshes. The sheet uses only credits that the near geometry leaves.
    internal static bool TryAppendDistantTerrain(RenderMeshRegion near, PlanetVolumeMesh distant, PlanetLocalFrame origin,
        long nativeLimit, long packingBytes, VolumeTerrainSurfaceEvaluator? colorEvaluator, out RenderMeshRegion? combined)
    {
        combined = null;
        long nearVertices = 0;
        var appearance = false;
        foreach (var instance in near.Instances)
        {
            nearVertices += instance.Mesh.Positions.Length;
            appearance |= !instance.Mesh.TerrainAppearance.IsEmpty;
        }
        var batches = (distant.Triangles.Length + VolumeTrianglesPerMesh - 1) / VolumeTrianglesPerMesh;
        if (batches == 0 || near.Instances.Length + batches > RenderMeshRegion.MaximumInstanceCount)
            return false;

        var extra = appearance ? TerrainAppearanceVertex.SizeInBytes : 0;
        var triangles = checked((int)(nearVertices / 3) + distant.Triangles.Length);
        if (!FitsVolumeGeometry(triangles, nativeLimit, extra))
            return false;
        var remainingPacking = packingBytes - nearVertices * (VolumePackingBytes + extra);
        // Both checks above already cover the native total. This call charges only the added vertices.
        if (TryPackDistantTerrain(distant, origin, nativeLimit, remainingPacking, colorEvaluator, appearance) is not { } region)
            return false;
        combined = Combine(near, region);
        return true;
    }

    // Integer material identity is flat across the primitive. Anchor it to the majority
    // of the original IDs, with the lowest canonical ID breaking a three-way tie.
    // A cyclic index rotation keeps the winding and every original vertex payload.
    internal static void OrderTerrainMaterialTriangle(Span<uint> indices, uint firstIndex, ushort a, ushort b, ushort c)
    {
        var material = a == b || a == c ? a : b == c ? b : Math.Min(a, Math.Min(b, c));
        var corner = material == a ? 0u : material == b ? 1u : 2u;
        indices[0] = firstIndex + corner;
        indices[1] = firstIndex + (corner + 1u) % 3u;
        indices[2] = firstIndex + (corner + 2u) % 3u;
    }

    private static void WriteTerrainAppearance(Span<TerrainAppearanceVertex> output,
        PlanetTriplanarPoint a, PlanetTriplanarPoint b, PlanetTriplanarPoint c, ushort first, ushort second, ushort third)
    {
        if (PlanetTriplanarMapping.TryGetTriangleAnchor(a, b, c, out var anchor))
        {
            output[0] = new(PlanetTriplanarMapping.ToLocalTexels(a, anchor), first | TerrainAppearanceVertex.MappingBit);
            output[1] = new(PlanetTriplanarMapping.ToLocalTexels(b, anchor), second | TerrainAppearanceVertex.MappingBit);
            output[2] = new(PlanetTriplanarMapping.ToLocalTexels(c, anchor), third | TerrainAppearanceVertex.MappingBit);
            return;
        }

        output[0] = new(Vector3.Zero, first);
        output[1] = new(Vector3.Zero, second);
        output[2] = new(Vector3.Zero, third);
    }

    private static uint? EvaluateVolumeColor(VolumeTerrainSurfaceEvaluator evaluator, PlanetVector position, Vector3 normal, ushort material)
    {
        try
        {
            return evaluator(position, normal, material);
        }
        catch (Exception)
        {
            // An external policy failure invalidates only this private candidate.
            return null;
        }
    }

    private bool CanInstallVolume(ulong generation) => _volume is null ||
        Volatile.Read(ref _volumeStaged) is { } staged && staged.Info.Generation == generation && _volume.IsCurrentFrame(staged);

    private bool ServiceVolumeStage(GpuDevice gpu, RendererWatchdog watchdog, ref RendererStage stage)
    {
        VolumeStage? stale = null;
        VolumeStage? candidate = null;
        lock (_volumeGate)
        {
            // One lock covers both, so a candidate never becomes ready before the hold requested ahead of it.
            ConfirmVolumeHold();
            if (_volumeStage is { } pending)
            {
                if (!VolumeAdmissionOpen)
                    CloseVolumeAdmission();
                if (pending.Rejected || !VolumeAdmissionOpen || !_volume!.IsCurrentPresentationCandidate(pending.Lease.Info))
                    stale = DetachVolumeStage();
                else if (pending.Native is null)
                    candidate = pending;
            }
        }
        DisposeVolumeStage(stale);
        if (candidate is null)
            return true;

        stage = RendererStage.MeshReplacement;
        if (!watchdog.Begin(stage, null, _operationTimeout))
            return false;
        var uploadTrace = _retirementHooks?.VolumeUploadTrace;
        var traceEpoch = candidate.Lease.Info.View.RendererEpoch;
        var traceGeneration = candidate.Lease.Info.Generation;
        _retirementHooks?.BeforeVolumeUpload?.Invoke(gpu);
        uploadTrace?.Begin(traceEpoch, traceGeneration);
        var prepared = gpu.PrepareVolumeGeometry(candidate.Pack, candidate.NativeLimit, new(uploadTrace, traceEpoch, traceGeneration));
        prepared.BouncedSurface = candidate.Pack.BouncedSurface;
        uploadTrace?.Record(GpuVolumeUploadTraceEvent.Prepared, traceEpoch, traceGeneration);
        if (!watchdog.Complete())
        {
            uploadTrace?.Reject();
            prepared.Dispose();
            return false;
        }
        var installed = false;
        uploadTrace?.Record(GpuVolumeUploadTraceEvent.ConfirmationRequested, traceEpoch, traceGeneration);
        lock (_volumeGate)
        {
            uploadTrace?.Record(GpuVolumeUploadTraceEvent.ConfirmationEntered, traceEpoch, traceGeneration);
            if (VolumeAdmissionOpen && _volume!.ConfirmPreparedGeometry(_volumeAuthority!, candidate.Lease.Info))
            {
                candidate.Native = prepared;
                _volumePreparation = new(traceGeneration, candidate.Pack.PackedTriangles, candidate.Pack.CopiedTriangles,
                    candidate.Pack.SharedTriangles, prepared.UploadedBytes, prepared.SavedBytes);
                uploadTrace?.Record(GpuVolumeUploadTraceEvent.NativeReadyWritten, traceEpoch, traceGeneration);
                _volumeReadiness.Signal();
                installed = true;
            }
            else
            {
                if (!VolumeAdmissionOpen)
                    CloseVolumeAdmission();
                stale = DetachVolumeStage();
            }
        }
        if (installed)
        {
            uploadTrace?.Record(GpuVolumeUploadTraceEvent.Completed, traceEpoch, traceGeneration);
            return true;
        }
        uploadTrace?.Reject();
        prepared.Dispose();
        DisposeVolumeStage(stale);
        return true;
    }

    private GpuDevice.MeshGeometry? GetVolumeNativeCandidate(ulong generation)
    {
        lock (_volumeGate)
            return _volumeStage is { } stage && stage.Lease.Info.Generation == generation ? stage.Native : null;
    }

    private VolumeStage? DetachVolumeStage()
    {
        var stage = _volumeStage;
        _volumeStage = null;
        _volumeReadiness.Signal();
        return stage;
    }

    private static void DisposeVolumeStage(VolumeStage? stage)
    {
        if (stage is null)
            return;
        stage.Native?.Dispose();
        stage.Registration?.Dispose();
        stage.Lease.Dispose();
    }

    private void SettleVolumeCandidate(ulong generation, bool installed, bool retry)
    {
        if (_volume is null || retry)
            return;
        VolumeStage? released = null;
        VolumeTerrainPack? pack = null;
        lock (_volumeGate)
        {
            if (_volumeStage is { } stage && stage.Lease.Info.Generation == generation)
            {
                if (installed)
                {
                    // The buffer, the packed arrays and the existing reader move to the installed slots.
                    pack = stage.Pack;
                    stage.Native = null;
                    stage.Registration = null;
                }
                released = DetachVolumeStage();
            }
            if (_volumeStaged is { } staged && staged.Info.Generation == generation)
            {
                Volatile.Write(ref _volumeStaged, null);
                if (installed)
                {
                    _volumeInstalled?.Dispose();
                    _volumeInstalled = staged;
                    _volumeInstalledPack = pack;
                    _acknowledgedVolumeView = null;
                }
                else if (released is null)
                    staged.Dispose();
            }
        }
        DisposeVolumeStage(released);
    }

    internal bool AuthorizeRecordedFrame(in RenderFrame frame)
    {
        if (_recordedAppearance is { } appearance)
            return AuthorizeRecordedAppearance(frame, appearance);
        if (_recordedPlanetAppearance is { } planet)
            return AuthorizeRecordedPlanetAppearance(frame, planet);
        if (_volume is null)
            return !_sessionOrbitTextureView.IsValid || PlanetTextureAdmissionOpen;
        lock (_volumeGate)
        {
            return CanDrawVolume(frame) && (!frame.Scene.HasValue ||
                frame.Sequence == _volumeInstalled!.Frame || _volume.AuthorizeCameraFrame(_volumeInstalled, frame.Sequence)) &&
                (_submittingFirstContentRetry is not { } retry || ReferenceEquals(_volumeInstalled, retry.Frame) &&
                    !retry.IsExpired(FirstContentTimestamp(), _operationTimeout));
        }
    }

    private AcknowledgedVolumeView? CurrentAcknowledgedAppearanceView(ulong latestTakenSequence)
    {
        lock (_volumeGate)
        {
            var admission = Read();
            if (!VolumeAdmissionOpen || _volumeStage is not null || _volumeStaged is not null ||
                _volumeMask is { } mask && mask.Sequence > admission.LastPresentedSequence ||
                _acknowledgedVolumeView is not { } acknowledged ||
                !ReferenceEquals(_volumeInstalled, acknowledged.Registration) ||
                acknowledged.Frame.Sequence != admission.LastPresentedSequence ||
                admission.LastAcceptedSequence != latestTakenSequence ||
                !_volume!.IsCurrentFrame(acknowledged.Registration))
                return null;

            return acknowledged;
        }
    }

    private bool AuthorizeRecordedAppearance(in RenderFrame frame, in RecordedAppearance appearance)
    {
        lock (_textures!.Gate)
        lock (_volumeGate)
        {
            if (frame != appearance.Submission.View.Frame || _textureFrameTicket != appearance.TextureTicket ||
                !ReferenceEquals(_textureFrameMaterials, appearance.Materials) ||
                CurrentAcknowledgedAppearanceView(appearance.Submission.LatestTakenSequence) != appearance.Submission.View ||
                CurrentTextureView() != appearance.TextureView)
                return false;

            if (appearance.Materials is not null)
                return RecordedTextureIsCurrent();
            if (UsesSessionTerrainAppearance)
                return !_textureFrameTicket.HasValue;

            return _textures.TryGetDrawableResident(appearance.TextureView, out var current)
                ? current == appearance.TextureTicket : !appearance.TextureTicket.HasValue;
        }
    }

    private VolumeFrameRegistration? GetUnpresentedRegistration(in RenderFrame frame)
    {
        lock (_volumeGate)
            return frame.Scene.HasValue && _volumeInstalled is { } installed && installed.Frame == frame.Sequence &&
                Read().LastPresentedSequence < frame.Sequence ? installed : null;
    }

    private bool CanRetryFirstContent(VolumeFrameRegistration registration)
    {
        lock (_volumeGate)
            return VolumeAdmissionOpen && ReferenceEquals(_volumeInstalled, registration) && _volume!.IsCurrentFrame(registration);
    }

    private void SettleRejectedRegistration(GpuDevice gpu, VolumeFrameRegistration registration)
    {
        lock (_volumeGate)
        {
            if (!ReferenceEquals(_volumeInstalled, registration))
                return;

            if (!gpu.IsIdle)
                throw new InvalidOperationException("The rejected frame's native custody has not settled.");

            // Release the matched native allocation before its Core reader and credit.
            // Its geometry never executes on the retry path and cannot be drawn again.
            gpu.ActiveMeshGeometry?.Dispose();
            gpu.ActiveMeshGeometry = null;
            // Core compares the exact current registration under its own gate. A newer
            // view never loses authority because a previously rejected frame settled.
            _volume!.TryRequestFrameRecovery(_volumeAuthority!, registration);
            _volumeInstalled = null;
            _volumeInstalledPack = null;
            _acknowledgedVolumeView = null;
            registration.Dispose();
        }
    }

    private bool CanDrawVolume(in RenderFrame frame)
    {
        if (_volume is null)
            return true;
        lock (_volumeGate)
        {
            return VolumeAdmissionOpen && (frame.Scene.HasValue
                ? _volumeInstalled is { } installed && _volume.IsCurrentFrame(installed)
                : _volumeMask is { } mask && mask.Sequence == frame.Sequence && mask.View == _volume.View);
        }
    }

    // A true result identifies the held mask that earned publication authority.
    private bool RecordRetiredVolumeFrame(in RenderFrame frame)
    {
        lock (_volumeGate)
        {
            // A restored window can redraw an already acknowledged frame while movement owns the terrain gate.
            if (Read().LastPresentedSequence >= frame.Sequence || !CanDrawVolume(frame))
                return false;
            if (frame.Scene.HasValue)
            {
                var installed = _volumeInstalled!;
                if (frame.Sequence == installed.Frame && !_volume!.AcknowledgeFrame(installed))
                    return false;
                _admission.MeshRegionReplacement!.RecordPresented(frame.Sequence, installed.Info.Generation);
                if (_textures is not null)
                    _acknowledgedVolumeView = new(installed, frame);
            }
            else
            {
                var mask = _volumeMask!;
                if (_volume!.ConfirmMask(mask.View, _volumeAuthority, mask.Sequence))
                {
                    _volumeConfirmedMask = mask;
                    _acknowledgedVolumeView = null;
                    _admission.RecordPresented(frame.Sequence);
                    return true;
                }
            }
            return false;
        }
    }

    private void CloseVolumeAdmission()
    {
        if (_volume is null || Volatile.Read(ref _volumeClosed) != 0)
            return;

        // Core revocation must win or lose at the authority gate without waiting on renderer work.
        // Publish local closure only after revocation so concurrent closers cannot bypass it.
        _volume.InvalidateRenderer(_volumeEpoch);
        Volatile.Write(ref _volumeClosed, 1);
        _volumeReadiness.Signal();
    }

    private void ReleasePrivateVolumeCustody()
    {
        VolumeStage? stage;
        lock (_volumeGate)
            stage = DetachVolumeStage();
        DisposeVolumeStage(stage);
    }

    private void ReleaseVolumeCustody()
    {
        lock (_volumeGate)
        {
            _volumeStaged?.Dispose();
            _volumeStaged = null;
            _volumeInstalled?.Dispose();
            _volumeInstalled = null;
            _volumeInstalledPack = null;
            _acknowledgedVolumeView = null;
        }
    }
}
