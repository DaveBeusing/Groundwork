using System.Numerics;

namespace Groundwork.Rendering.D3D12;

/// <summary>Terminal classifier branch counts; diagnostic only, never coverage authority.</summary>
public readonly record struct D3D12VolumeOpticalRasterCounts(
    int EmptyPixelTile, int DirectionRejected, int RemainingNonfinite, int BoundRejected, int FinePrefixRejected, int FarPrefixRejected, int AcceptedOutsideSupport, int AcceptedCoveredPrefix)
{
    public int AcceptedGlobalSphereMiss { get; init; }
    public int Accepted => AcceptedOutsideSupport + AcceptedCoveredPrefix + AcceptedGlobalSphereMiss;
    public bool IsComplete =>
        EmptyPixelTile is >= 0 and <= 576 &&
        DirectionRejected is >= 0 and <= 576 &&
        RemainingNonfinite is >= 0 and <= 576 &&
        BoundRejected is >= 0 and <= 576 &&
        FinePrefixRejected is >= 0 and <= 576 &&
        FarPrefixRejected is >= 0 and <= 576 &&
        AcceptedOutsideSupport is >= 0 and <= 576 &&
        AcceptedCoveredPrefix is >= 0 and <= 576 &&
        AcceptedGlobalSphereMiss is >= 0 and <= 576 &&
        EmptyPixelTile + DirectionRejected + RemainingNonfinite + BoundRejected + FinePrefixRejected + FarPrefixRejected + AcceptedOutsideSupport + AcceptedCoveredPrefix + AcceptedGlobalSphereMiss == 576;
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
    double FarClipError)
{
    // Validate copied diagnostic shape only. Never rerun or influence classification.
    internal bool IsValid => Available && Counts.IsComplete &&
        Width is >= 1 and <= 16384 && Height is >= 1 and <= 16384 &&
        NormalizationRadius > 0 && NormalizationRadius <= 32768 && float.IsFinite(1f / NormalizationRadius) &&
        Point(SceneOrigin) && OrderedPoints(FineMinimum, FineMaximum, strict: true) &&
        OrderedPoints(VertexMinimum, VertexMaximum) && Radius(OuterOpaqueRadius) &&
        Affine(View) && Perspective(Projection) && MatrixFinite(Rays.ClipUniform) &&
        VectorBounded(Rays.Eye, 32768) && VectorBounded(Rays.Forward, 64) &&
        VectorBounded(Rays.Right, 64) && VectorBounded(Rays.Up, 64) &&
        Rays.ScreenScale.X > 0 && Rays.ScreenScale.X <= 2 &&
        Rays.ScreenScale.Y < 0 && Rays.ScreenScale.Y >= -2 &&
        Rays.ScreenBias == new Vector2(-1, 1) &&
        NonnegativeFinite(Rays.EyeRadiusUpperBound) && NonnegativeFinite(Rays.NearClearanceRadiusMeters) &&
        OrderedPoints(ActualEyeMinimum, ActualEyeMaximum) &&
        ActualEyeMinimum.X <= Rays.Eye.X && Rays.Eye.X <= ActualEyeMaximum.X &&
        ActualEyeMinimum.Y <= Rays.Eye.Y && Rays.Eye.Y <= ActualEyeMaximum.Y &&
        ActualEyeMinimum.Z <= Rays.Eye.Z && Rays.Eye.Z <= ActualEyeMaximum.Z &&
        SupportNormalX is >= -8388608 and <= 8388608 &&
        SupportNormalY is >= -8388608 and <= 8388608 &&
        SupportNormalZ is >= -8388608 and <= 8388608 &&
        (SupportNormalX != 0 || SupportNormalY != 0 || SupportNormalZ != 0) &&
        SupportLength is > 0 and <= 33554432 &&
        Ordered(SupportMinimum, SupportMaximum) && SupportMinimum >= 0 &&
        Ordered(EyeSupportMinimum, EyeSupportMaximum) &&
        Ordered(NearMinimum, NearMaximum) && NearMinimum > 0 &&
        Ordered(FarMinimum, FarMaximum) && FarMinimum > NearMaximum &&
        NonnegativeFinite(NearClipError) && NonnegativeFinite(FarClipError);

    internal static bool Radius(double value) => value > 0 && value <= 32768;
    internal static bool NonnegativeFinite(double value) => double.IsFinite(value) && value >= 0;
    internal static bool Ordered(double minimum, double maximum) =>
        double.IsFinite(minimum) && double.IsFinite(maximum) && minimum <= maximum;
    internal static bool Point(PropPoint value) =>
        double.IsFinite(value.X) && Math.Abs(value.X) <= 32768 &&
        double.IsFinite(value.Y) && Math.Abs(value.Y) <= 32768 &&
        double.IsFinite(value.Z) && Math.Abs(value.Z) <= 32768;
    internal static bool OrderedPoints(PropPoint minimum, PropPoint maximum, bool strict = false) =>
        Point(minimum) && Point(maximum) && (strict ?
            minimum.X < maximum.X && minimum.Y < maximum.Y && minimum.Z < maximum.Z :
            minimum.X <= maximum.X && minimum.Y <= maximum.Y && minimum.Z <= maximum.Z);
    private static bool VectorBounded(Vector3 value, float limit) =>
        float.IsFinite(value.X) && Math.Abs(value.X) <= limit &&
        float.IsFinite(value.Y) && Math.Abs(value.Y) <= limit &&
        float.IsFinite(value.Z) && Math.Abs(value.Z) <= limit;
    private static bool Affine(Matrix4x4 m) => MatrixFinite(m) &&
        m.M14 == 0 && m.M24 == 0 && m.M34 == 0 && m.M44 == 1 &&
        Math.Abs(m.M11) <= 4 && Math.Abs(m.M12) <= 4 && Math.Abs(m.M13) <= 4 &&
        Math.Abs(m.M21) <= 4 && Math.Abs(m.M22) <= 4 && Math.Abs(m.M23) <= 4 &&
        Math.Abs(m.M31) <= 4 && Math.Abs(m.M32) <= 4 && Math.Abs(m.M33) <= 4 &&
        Math.Abs(m.M41) <= 32768 && Math.Abs(m.M42) <= 32768 && Math.Abs(m.M43) <= 32768;
    private static bool Perspective(Matrix4x4 m) => MatrixFinite(m) &&
        m.M11 >= 1f / 64 && m.M11 <= 64 && m.M22 >= 1f / 64 && m.M22 <= 64 &&
        m.M33 < -1 && m.M34 == -1 && m.M43 < 0 && m.M44 == 0 &&
        m.M12 == 0 && m.M13 == 0 && m.M14 == 0 && m.M21 == 0 && m.M23 == 0 &&
        m.M24 == 0 && m.M31 == 0 && m.M32 == 0 && m.M41 == 0 && m.M42 == 0;
    private static bool MatrixFinite(Matrix4x4 m) =>
        float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M13) && float.IsFinite(m.M14) &&
        float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M23) && float.IsFinite(m.M24) &&
        float.IsFinite(m.M31) && float.IsFinite(m.M32) && float.IsFinite(m.M33) && float.IsFinite(m.M34) &&
        float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43) && float.IsFinite(m.M44);
}

/// <summary>
/// Value-only observation of the two actual classifiers for refused or admitted raster frames.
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

    internal bool IsValidNoTiles => IsValid && FinalAccepted == 0;

    internal bool IsValid => _final.IsValid && FirstCounts.IsComplete &&
        D3D12VolumeOpticalRasterTrace.Radius(TerrainOuterRadius) &&
        D3D12VolumeOpticalRasterTrace.OrderedPoints(FirstVertexMinimum, FirstVertexMaximum) &&
        D3D12VolumeOpticalRasterTrace.NonnegativeFinite(FirstNearClipError) &&
        D3D12VolumeOpticalRasterTrace.NonnegativeFinite(FirstFarClipError) &&
        D3D12VolumeOpticalRasterTrace.NonnegativeFinite(FirstNearClearanceRadiusMeters) &&
        D3D12VolumeOpticalRasterTrace.NonnegativeFinite(PropOuterRadius) &&
        (HasPropEnvelope || PropOuterRadius == 0) &&
        FinalOuterRadius == (HasPropEnvelope ? Math.Max(TerrainOuterRadius, PropOuterRadius) : TerrainOuterRadius);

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
        if (!first.IsValid || !final.IsValid ||
            first.View != final.View || first.Projection != final.Projection ||
            first.SceneOrigin != final.SceneOrigin || first.FineMinimum != final.FineMinimum ||
            first.FineMaximum != final.FineMaximum || first.Width != final.Width ||
            first.Height != final.Height || first.NormalizationRadius != final.NormalizationRadius ||
            !(first.OuterOpaqueRadius > 0) || !double.IsFinite(first.OuterOpaqueRadius) ||
            (hasPropEnvelope && (!(propOuterRadius >= 0) || !double.IsFinite(propOuterRadius))) ||
            final.OuterOpaqueRadius != (hasPropEnvelope ? Math.Max(first.OuterOpaqueRadius, propOuterRadius) : first.OuterOpaqueRadius))
            return default;
        return new(first, final, hasPropEnvelope, propOuterRadius);
    }
}
