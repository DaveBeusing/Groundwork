using Groundwork.Rendering.Textures;

namespace Groundwork.Rendering.D3D12;

/// <summary>Optional native diagnostics applied before creating the Direct3D 12 device.</summary>
/// <remarks>Windows Graphics Tools provides the debug layer. These native settings apply to the process.
/// Request them before creating any Direct3D 12 device, including devices outside this provider.</remarks>
public readonly record struct D3D12DiagnosticsOptions(bool EnableDebugLayer = false, bool EnableDred = false)
{
    /// <summary>Opt-in prop-only complete resident mip tails and gradient sampling; unqualified preview.</summary>
    public bool PropMipTailPreview { get; init; }
    /// <summary>Opt-in complete resident mip tails, trilinear gradient sampling and at most two projection
    /// planes for textured terrain; unqualified preview.</summary>
    public bool TerrainMipTailPreview { get; init; }
    /// <summary>Opt-in linear scene color with one exposure, tone curve and sRGB output pass;
    /// unqualified preview, disabled when null. Optical composition and the fast sky routes stay off.</summary>
    public D3D12SceneColorOutput? SceneColorOutput { get; init; }
    /// <summary>Opt-in textures for terrain that only has vertex colors; unqualified preview, disabled when null. The device
    /// uploads the set once. <see cref="VolumeCamera.GroundTextures"/> shows it.</summary>
    public GroundTextureSet? GroundTextures { get; init; }
    /// <summary>Opt-in surface cells for <see cref="VolumeCamera.BouncedLight"/>; unqualified preview. Every terrain generation then
    /// takes a little longer to prepare, and up to 2 MiB more.</summary>
    public bool BouncedLight { get; init; }
    /// <summary>Publish a bounded per-pass GPU backing and fence snapshot for host observation.</summary>
    public bool EnableResourceSnapshots { get; init; }

    /// <summary>Explicit startup opt-in for authenticated Volume Aurora raster-sky composition.
    /// This grants no coverage; unsupported frames choose the existing Legacy path.</summary>
    public bool VolumeAuroraPreview { get; init; }

    /// <summary>Default-off authenticated current-world foreground optical preview.</summary>
    public bool VolumeForegroundOpticalPreview { get; init; }

    /// <summary>Skip groups of props that the drawn volume terrain hides from the eye; unqualified preview, disabled by default.
    /// The shadows of hidden props stay. Needs the packed prop selection, which is the default.</summary>
    public bool SkipHiddenProps { get; init; }

    /// <summary>Collect optional prop CPU and GPU measurements; disabled by default.</summary>
    public bool EnablePropMeasurements { get; init; }

    /// <summary>Default-off, bounded asynchronous command-list and owner-attempt elapsed measurements.</summary>
    public D3D12FrameMeasurementTrace? FrameMeasurements { get; init; }

    /// <summary>Optional model identifier for native indexed prop-draw observations in resource snapshots.</summary>
    public uint ObservedPropModel { get; init; }
    public uint ObservedPropMaterial { get; init; }

    /// <summary>Enable the explicit optional-copy hold used by native pressure qualification.</summary>
    public D3D12TextureCopyQualification? TextureCopyQualification { get; init; }

    /// <summary>Record bounded native Present call brackets for external display-trace correlation.</summary>
    public D3D12NativePresentTrace? NativePresentTrace { get; init; }

    /// <summary>Record how long the driver takes to create each pipeline state. Disabled when null.</summary>
    public D3D12PipelineTrace? PipelineTrace { get; init; }

    /// <summary>Optional bounded native orbital command records. Disabled by default.</summary>
    public GpuOrbitalCaptureTrace? OrbitalCapture { get; init; }
}

/// <summary>Startup settings for the opt-in scene color output.</summary>
/// <param name="Exposure">Linear scale applied before the tone curve, above zero and at most 64.</param>
/// <param name="SmoothEdges">Filter high-contrast edges in the same output pass.</param>
/// <param name="MaximumScenePixels">Null renders the scene at the size of the window. A larger window then renders at
/// most this many pixels with the aspect ratio of the window, and the output pass enlarges the image.</param>
public sealed record D3D12SceneColorOutput(float Exposure = 1, bool SmoothEdges = true, int? MaximumScenePixels = null)
{
    /// <summary>Opt-in anti-aliasing over several frames, for thin and distant geometry that flickers while the camera moves.
    /// It moves the samples inside their pixels and blends each frame with the last one. Where it has a last image, it
    /// replaces the edge filter. It needs two more images with the extent of the scene.</summary>
    public bool TemporalAntialiasing { get; init; }

    internal const float MaximumExposure = 64;
    internal const int MinimumScenePixels = 64 * 64;
    internal bool IsValid => Exposure is > 0 and <= MaximumExposure && MaximumScenePixels is null or >= MinimumScenePixels;

    /// <summary>The extent of every scene pass for a window of the given size.</summary>
    internal (int Width, int Height) SceneExtent(int width, int height)
    {
        if (MaximumScenePixels is not { } limit || (long)width * height <= limit) return (width, height);
        var scale = Math.Sqrt(limit / ((double)width * height));
        // Rounding down keeps the limit. A very narrow window keeps at least one pixel per axis.
        var sceneHeight = Math.Max(1, (int)(height * scale + 1e-6));
        return (Math.Max(1, (int)Math.Min(width * scale + 1e-6, limit / sceneHeight)), sceneHeight);
    }
}

/// <summary>The DXGI adapter selected by the renderer. Driver version is optional.</summary>
public sealed record D3D12AdapterInfo(string Description, uint VendorId, uint DeviceId, bool IsSoftware, string? DriverVersion);

/// <summary>Debug queue counts and the optional live-object report collected at teardown.</summary>
/// <remarks>The native report includes objects from any other owner sharing the same Direct3D 12 device.</remarks>
public sealed record D3D12DebugMessages(ulong Warnings, ulong Errors, ulong Corruption, ulong Discarded,
    int? LiveObjectReportResult, int? LiveChildObjects)
{
    /// <summary>First 64 warning, error, or corruption messages, copied before the live-object report.</summary>
    public IReadOnlyList<D3D12DebugMessage> Details { get; init; } = Array.Empty<D3D12DebugMessage>();

    /// <summary>Retrieved warning, error, or corruption messages omitted by the detail limit.</summary>
    public ulong DetailsOmitted { get; init; }

    /// <summary>Whether the live-object report includes this renderer's intentionally retained session queue.</summary>
    public bool RetainedSessionQueue { get; init; }

    /// <summary>Number of reported live objects identified as this session's retained Twilight Preview resources.</summary>
    /// <remarks>Included in <see cref="LiveChildObjects"/>, which keeps the full native count.</remarks>
    public int RetainedSessionPreviewObjects { get; init; }

    /// <summary>Optional role/identity evidence for Direct sky session settlement.</summary>
    /// <remarks>Absent evidence is unknown, not proof that a session has ended.</remarks>
    public D3D12DirectRetentionSnapshot? DirectRetention { get; init; }
}

/// <summary>Bounded numeric diagnostics for a removed device. DRED query results are HRESULTs when available.</summary>
public sealed record D3D12DeviceRemoval(int Reason, int? BreadcrumbResult, int? PageFaultResult,
    IReadOnlyList<D3D12Breadcrumb> Breadcrumbs, bool? PageFaultAddressReported, IReadOnlyList<int> ExistingAllocationTypes,
    IReadOnlyList<int> RecentlyFreedAllocationTypes);

/// <summary>Progress for a DRED command list and the available operation codes around that position.</summary>
public sealed record D3D12Breadcrumb(uint Completed, uint Total, int? LastCompletedOperation, int? NextOperation);

/// <summary>The adapter and diagnostics observed by the render thread.</summary>
/// <remarks>Enablement flags indicate requested native settings available at startup. Debug queue results become
/// available when the render thread releases the GPU resources. Device removal may be reported without DRED data.</remarks>
public sealed record D3D12DiagnosticsSnapshot(D3D12AdapterInfo? Adapter, bool DebugLayerEnabled, bool DredEnabled,
    D3D12DebugMessages? DebugMessages, D3D12DeviceRemoval? DeviceRemoval);

/// <summary>Native severity of an independently owned debug-queue message.</summary>
public enum D3D12DebugMessageSeverity { Corruption, Error, Warning, Information, Message, Unknown }

/// <summary>A bounded native message copied at shutdown, without native pointers.</summary>
/// <remarks>Description contains at most 1024 characters; control characters are replaced with spaces.
/// Unavailable indicates invalid native description bounds. Truncated indicates the bounded copy omitted text.</remarks>
public sealed record D3D12DebugMessage(int Id, string Name, int Category, D3D12DebugMessageSeverity Severity,
    string Description, bool DescriptionTruncated, bool DescriptionUnavailable);
