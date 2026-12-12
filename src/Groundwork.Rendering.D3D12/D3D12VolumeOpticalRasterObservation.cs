using System.Numerics;

namespace Groundwork.Rendering.D3D12;

/// <summary>Terminal classifier branch counts; diagnostic only, never coverage authority.</summary>
public readonly record struct D3D12VolumeOpticalRasterCounts(
    int EmptyPixelTile, int DirectionRejected, int RemainingNonfinite, int BoundRejected, int FinePrefixRejected, int FarPrefixRejected, int AcceptedOutsideSupport, int AcceptedCoveredPrefix)
{
    public int Accepted => AcceptedOutsideSupport + AcceptedCoveredPrefix;
    public bool IsComplete =>
        EmptyPixelTile is >= 0 and <= 576 &&
        DirectionRejected is >= 0 and <= 576 &&
        RemainingNonfinite is >= 0 and <= 576 &&
        BoundRejected is >= 0 and <= 576 &&
        FinePrefixRejected is >= 0 and <= 576 &&
        FarPrefixRejected is >= 0 and <= 576 &&
        AcceptedOutsideSupport is >= 0 and <= 576 &&
        AcceptedCoveredPrefix is >= 0 and <= 576 &&
        EmptyPixelTile + DirectionRejected + RemainingNonfinite + BoundRejected + FinePrefixRejected + FarPrefixRejected + AcceptedOutsideSupport + AcceptedCoveredPrefix == 576;
}

internal readonly record struct D3D12VolumeOpticalRasterTrace(
    bool Available, D3D12VolumeOpticalRasterCounts Counts,
    Matrix4x4 View,
    Matrix4x4 Projection,
    PropPoint SceneOrigin,
    PropPoint FineMinimum,
    PropPoint FineMaximum,
    PropPoint VertexMinimum,
    PropPoint VertexMaximum,
    double OuterOpaqueRadius,
    int Width,
    int Height,
    float NormalizationRadius,
    OpticalRasterRays Rays,
    PropPoint ActualEyeMinimum,
    PropPoint ActualEyeMaximum,
    long SupportNormalX,
    long SupportNormalY,
    long SupportNormalZ,
    long SupportLength,
    double SupportMinimum,
    double SupportMaximum,
    double EyeSupportMinimum,
    double EyeSupportMaximum,
    double NearMinimum,
    double NearMaximum,
    double FarMinimum,
    double FarMaximum,
    double NearClipError,
    double FarClipError);

/// <summary>
/// Value-only observation of the two successful classifiers that actually refused all tiles.
/// World positions and vertex/fine bounds are canonical metres; ClipUniform maps origin-relative
/// world positions to clip. Near/far intervals are projection axial distances, while near
/// clearance is a radial distance. This data authenticates no source or rendering decision.
/// </summary>
public readonly struct D3D12VolumeOpticalRasterObservation
{
    private readonly D3D12VolumeOpticalRasterTrace _final;
    public bool Available => _final.Available;
    public D3D12VolumeOpticalRasterCounts FirstCounts { get; }
    public D3D12VolumeOpticalRasterCounts FinalCounts => _final.Counts;
    public int FirstAccepted => FirstCounts.Accepted;
    public int FinalAccepted => FinalCounts.Accepted;
    public double TerrainOuterRadius { get; }
    public double FinalOuterRadius => _final.OuterOpaqueRadius;
    public bool HasPropEnvelope { get; }
    public double PropOuterRadius { get; }
    public PropPoint FirstVertexMinimum { get; }
    public PropPoint FirstVertexMaximum { get; }
    public double FirstNearClipError { get; }
    public double FirstFarClipError { get; }
    public double FirstNearClearanceRadiusMeters { get; }
    public Matrix4x4 View => _final.View;
    public Matrix4x4 Projection => _final.Projection;
    public PropPoint SceneOrigin => _final.SceneOrigin;
    public PropPoint FineMinimum => _final.FineMinimum;
    public PropPoint FineMaximum => _final.FineMaximum;
    public PropPoint VertexMinimum => _final.VertexMinimum;
    public PropPoint VertexMaximum => _final.VertexMaximum;
    public int Width => _final.Width;
    public int Height => _final.Height;
    public float NormalizationRadius => _final.NormalizationRadius;
    public PropPoint ActualEyeMinimum => _final.ActualEyeMinimum;
    public PropPoint ActualEyeMaximum => _final.ActualEyeMaximum;
    public long SupportNormalX => _final.SupportNormalX;
    public long SupportNormalY => _final.SupportNormalY;
    public long SupportNormalZ => _final.SupportNormalZ;
    public long SupportLength => _final.SupportLength;
    public double SupportMinimum => _final.SupportMinimum;
    public double SupportMaximum => _final.SupportMaximum;
    public double EyeSupportMinimum => _final.EyeSupportMinimum;
    public double EyeSupportMaximum => _final.EyeSupportMaximum;
    public double NearMinimum => _final.NearMinimum;
    public double NearMaximum => _final.NearMaximum;
    public double FarMinimum => _final.FarMinimum;
    public double FarMaximum => _final.FarMaximum;
    public double NearClipError => _final.NearClipError;
    public double FarClipError => _final.FarClipError;
    public Vector3 Eye => _final.Rays.Eye;
    public Vector3 Forward => _final.Rays.Forward;
    public Vector3 Right => _final.Rays.Right;
    public Vector3 Up => _final.Rays.Up;
    public Vector2 ScreenScale => _final.Rays.ScreenScale;
    public Vector2 ScreenBias => _final.Rays.ScreenBias;
    public Matrix4x4 ClipUniform => _final.Rays.ClipUniform;
    public double EyeRadiusUpperBound => _final.Rays.EyeRadiusUpperBound;
    public double NearClearanceRadiusMeters => _final.Rays.NearClearanceRadiusMeters;

    internal bool IsValidNoTiles => Available && FirstCounts.IsComplete && FinalCounts.IsComplete && FinalAccepted == 0;

    private D3D12VolumeOpticalRasterObservation(in D3D12VolumeOpticalRasterTrace first,
        in D3D12VolumeOpticalRasterTrace final, bool hasPropEnvelope, double propOuterRadius)
    {
        _final = final;
        FirstCounts = first.Counts;
        TerrainOuterRadius = first.OuterOpaqueRadius;
        HasPropEnvelope = hasPropEnvelope;
        PropOuterRadius = hasPropEnvelope ? propOuterRadius : 0;
        FirstVertexMinimum = first.VertexMinimum;
        FirstVertexMaximum = first.VertexMaximum;
        FirstNearClipError = first.NearClipError;
        FirstFarClipError = first.FarClipError;
        FirstNearClearanceRadiusMeters = first.Rays.NearClearanceRadiusMeters;
    }

    internal static D3D12VolumeOpticalRasterObservation Create(
        in D3D12VolumeOpticalRasterTrace first, in D3D12VolumeOpticalRasterTrace final,
        bool hasPropEnvelope, double propOuterRadius)
    {
        if (!first.Available || !final.Available || !first.Counts.IsComplete ||
            !final.Counts.IsComplete || final.Counts.Accepted != 0 ||
            first.View != final.View || first.Projection != final.Projection ||
            first.SceneOrigin != final.SceneOrigin || first.FineMinimum != final.FineMinimum ||
            first.FineMaximum != final.FineMaximum || first.Width != final.Width ||
            first.Height != final.Height || first.NormalizationRadius != final.NormalizationRadius ||
            !(first.OuterOpaqueRadius > 0) || !double.IsFinite(first.OuterOpaqueRadius) ||
            (hasPropEnvelope && (!(propOuterRadius > 0) || !double.IsFinite(propOuterRadius))) ||
            final.OuterOpaqueRadius != (hasPropEnvelope ? Math.Max(first.OuterOpaqueRadius, propOuterRadius) : first.OuterOpaqueRadius))
            return default;
        return new(first, final, hasPropEnvelope, propOuterRadius);
    }
}
