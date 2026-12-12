namespace Groundwork.Rendering;

/// <summary>First finite conservative actor-bounds overlap observed during optical admission.
/// Diagnostic only; not a collision, admission receipt or geometry/fence authority.</summary>
public readonly record struct PropOpticalOverlapObservation
{
    internal PropOpticalOverlapObservation(PropInstanceId instanceId,
        int modelIndex,
        PropModel model,
        PropInstanceData instanceData,
        PropPoint cellOrigin,
        PropPoint camera,
        PropPoint? preciseSceneOrigin,
        PropPublication publication,
        ulong opticalVersion,
        double scaledModelRadius,
        double fourRRadius,
        double geometricRadius,
        double guard,
        double inflatedRadius,
        double clearanceRadius,
        double distance)
    {
        InstanceId = instanceId;
        ModelIndex = modelIndex;
        Model = model;
        InstanceData = instanceData;
        CellOrigin = cellOrigin;
        Camera = camera;
        PreciseSceneOrigin = preciseSceneOrigin;
        Publication = publication;
        OpticalVersion = opticalVersion;
        ScaledModelRadius = scaledModelRadius;
        FourRRadius = fourRRadius;
        GeometricRadius = geometricRadius;
        Guard = guard;
        InflatedRadius = inflatedRadius;
        ClearanceRadius = clearanceRadius;
        Distance = distance;
    }

    /// <summary>False for the default/unavailable observation; registered model keys are nonzero.</summary>
    public bool Available => Model.Model != 0;
    public PropInstanceId InstanceId { get; }
    public int ModelIndex { get; }
    public PropModel Model { get; }
    public PropInstanceData InstanceData { get; }
    public PropPoint CellOrigin { get; }
    public PropPoint Camera { get; }
    public PropPoint? PreciseSceneOrigin { get; }
    public PropPublication Publication { get; }
    public ulong OpticalVersion { get; }
    public double ScaledModelRadius { get; }
    public double FourRRadius { get; }
    public double GeometricRadius { get; }
    public double Guard { get; }
    public double InflatedRadius { get; }
    public double ClearanceRadius { get; }
    public double Distance { get; }
}
