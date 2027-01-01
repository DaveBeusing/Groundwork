namespace Groundwork.Rendering;

public sealed partial class PropCellAdmission
{
    // Fixed work ceiling per query, independent of resident count. Exhaustion
    // retains the existing refusal, never admission of a partially checked scene.
    internal const int MaximumBoundsCertificatesPerQuery = 64;
    // Receipts describe completed placement results, never absent/unrequested cells.
    private readonly PropCellKey[] _opticalEmpty;
    // Zero is unclassified, not an assertion that the registry is transparent or empty.
    private readonly ulong _opticalOpaqueModelMask;
    // Set only with a mask of the renderer registry. A model outside of that mask is transparent.
    private readonly bool _opticalModelsClassified;
    private int _opticalEmptyCount;
    private bool _opticalVersionExhausted;
    internal ulong OpticalVersion { get; private set; }
    internal bool MatchesOpticalVersion(ulong version) => !_opticalVersionExhausted && version == OpticalVersion;
    private long OpticalReceiptPayloadBytes => (long)_opticalEmpty.Length * 24;

    private void MarkOpticalMutation()
    {
        if (OpticalVersion == ulong.MaxValue)
            _opticalVersionExhausted = true;
        else
            OpticalVersion++;
    }

    private bool HasOpticalEmpty(PropCellKey key) =>
        _opticalEmpty.AsSpan(0, _opticalEmptyCount).Contains(key);

    private void AddOpticalEmpty(PropCellKey key)
    {
        if (HasOpticalEmpty(key)) return;
        if (_opticalEmptyCount == _opticalEmpty.Length)
            throw new InvalidOperationException("Optical empty receipts exceed declared prop coverage.");
        _opticalEmpty[_opticalEmptyCount++] = key;
    }

    private bool RemoveOpticalEmpty(PropCellKey key)
    {
        var index = _opticalEmpty.AsSpan(0, _opticalEmptyCount).IndexOf(key);
        if (index < 0) return false;
        _opticalEmpty[index] = _opticalEmpty[--_opticalEmptyCount];
        _opticalEmpty[_opticalEmptyCount] = default;
        return true;
    }

    private void RetainOpticalEmpty(bool sameOwner, bool sameRevision, IReadOnlySet<PropCellKey>? invalidated)
    {
        for (var index = _opticalEmptyCount - 1; index >= 0; index--)
        {
            var key = _opticalEmpty[index];
            if (!sameOwner || !_coverage.Contains(key) || !sameRevision && invalidated is null ||
                invalidated?.Contains(key) == true)
                RemoveOpticalEmpty(key);
        }
    }

    // Owner-thread only. The D3D12 caller holds its existing stream Gate. No view/range/LOD
    // filtering: every declared cell and every installed instance contributes to this proof.
    internal bool TryGetOpticalOpaqueBounds(PropPoint camera, double clearanceRadius, out double outerRadius) =>
        TryGetOpticalOpaqueBounds(camera, clearanceRadius, out outerRadius, out _);

    internal bool TryGetOpticalOpaqueBounds(PropPoint camera, double clearanceRadius, out double outerRadius,
        out double vertexExtentMeters) => TryGetOpticalOpaqueBoundsDiagnostic(camera, clearanceRadius, out outerRadius, out vertexExtentMeters, out _);

    internal bool TryGetOpticalOpaqueBoundsDiagnostic(PropPoint camera, double clearanceRadius,
        out double outerRadius, out double vertexExtentMeters, out PropOpticalRefusalReason refusal)
        => TryGetOpticalOpaqueBoundsDiagnostic(camera, clearanceRadius, out outerRadius, out vertexExtentMeters, out refusal, out _);

    internal bool TryGetOpticalOpaqueBoundsDiagnostic(PropPoint camera, double clearanceRadius,
        out double outerRadius, out double vertexExtentMeters, out PropOpticalRefusalReason refusal, out uint overlapModel)
        => TryGetOpticalOpaqueBoundsDiagnostic(camera, clearanceRadius, out outerRadius, out vertexExtentMeters, out refusal, out overlapModel, out _);

    internal bool TryGetOpticalOpaqueBoundsDiagnostic(PropPoint camera, double clearanceRadius,
        out double outerRadius, out double vertexExtentMeters, out PropOpticalRefusalReason refusal, out uint overlapModel,
        out PropOpticalOverlapObservation overlapObservation)
        => TryGetPreciseOpticalOpaqueBoundsDiagnostic(camera, clearanceRadius, null, out outerRadius, out vertexExtentMeters, out refusal, out overlapModel, out overlapObservation);

    internal bool TryGetPreciseOpticalOpaqueBoundsDiagnostic(PropPoint camera, double clearanceRadius,
        PropPrecisePositionContext? precise, out double outerRadius, out double vertexExtentMeters, out PropOpticalRefusalReason refusal)
        => TryGetPreciseOpticalOpaqueBoundsDiagnostic(camera, clearanceRadius, precise, out outerRadius, out vertexExtentMeters, out refusal, out _);

    internal bool TryGetPreciseOpticalOpaqueBoundsDiagnostic(PropPoint camera, double clearanceRadius,
        PropPrecisePositionContext? precise, out double outerRadius, out double vertexExtentMeters,
        out PropOpticalRefusalReason refusal, out uint overlapModel)
        => TryGetPreciseOpticalOpaqueBoundsDiagnostic(camera, clearanceRadius, precise, out outerRadius, out vertexExtentMeters, out refusal, out overlapModel, out _);

    internal bool TryGetPreciseOpticalOpaqueBoundsDiagnostic(PropPoint camera, double clearanceRadius,
        PropPrecisePositionContext? precise, out double outerRadius, out double vertexExtentMeters,
        out PropOpticalRefusalReason refusal, out uint overlapModel, out PropOpticalOverlapObservation overlapObservation)
        => TryMeasureOpticalOpaqueBounds(camera, clearanceRadius, precise, drawn: false, out outerRadius,
            out vertexExtentMeters, out refusal, out overlapModel, out overlapObservation);

    /// <summary>
    /// Bounds everything the next frame can draw: resident instances and staged ones that it may install.
    /// </summary>
    /// <remarks>
    /// For a composite that reads the depth of each pixel. Work without a result draws nothing and does not refuse,
    /// and neither does an instance around the camera. Transparent instances write no depth and follow the composite,
    /// so they do not count. It proves no complete scene and no near clearance.
    /// </remarks>
    internal bool TryGetDrawnOpaqueBounds(PropPoint camera, PropPrecisePositionContext? precise,
        out double outerRadius, out double vertexExtentMeters, out PropOpticalRefusalReason refusal)
        => TryMeasureOpticalOpaqueBounds(camera, 0, precise, drawn: true, out outerRadius, out vertexExtentMeters,
            out refusal, out _, out _);

    private bool TryMeasureOpticalOpaqueBounds(PropPoint camera, double clearanceRadius,
        PropPrecisePositionContext? precise, bool drawn, out double outerRadius, out double vertexExtentMeters,
        out PropOpticalRefusalReason refusal, out uint overlapModel, out PropOpticalOverlapObservation overlapObservation)
    {
        overlapObservation = default;
        overlapModel = 0;
        outerRadius = 0;
        vertexExtentMeters = 0;
        refusal = PropOpticalRefusalReason.None;
        if (_opticalVersionExhausted || !_publication.IsValid || !camera.IsValid ||
            !double.IsFinite(clearanceRadius) || clearanceRadius < 0 || _limits.Cells > 4096)
        {
            refusal = PropOpticalRefusalReason.InvalidState;
            return false;
        }
        if (!drawn && (_workers.Count != 0 || Usage.PendingCells != 0 || Usage.PendingInstances != 0))
        {
            refusal = PropOpticalRefusalReason.PendingWork;
            return false;
        }
        foreach (var key in _coverage)
        {
            if (drawn) break;
            if (_slots.TryGetValue(key, out var slot))
            {
                var cell = _cells[slot];
                if (cell is null || cell.Key != key || cell.Request != 0 || cell.Staged is not null ||
                    cell.Instances.Length == 0)
                {
                    refusal = PropOpticalRefusalReason.IncompleteCoveredCell;
                    return false;
                }
            }
            else if (!HasOpticalEmpty(key))
            {
                refusal = PropOpticalRefusalReason.MissingCoveredDisposition;
                return false;
            }
        }
        var boundsCertificates = 0;
        for (var index = 0; index < (drawn ? 2 : 1) * _cells.Length; index++)
        {
            var cell = _cells[index % _cells.Length];
            if (cell is null) continue;
            if (!_coverage.Contains(cell.Key) || !cell.Origin.IsValid ||
                !drawn && (cell.Request != 0 || cell.Staged is not null))
            {
                refusal = PropOpticalRefusalReason.IncompleteResidentCell;
                return false;
            }
            var staged = index >= _cells.Length;
            if ((staged ? cell.Staged : cell.Instances) is not { } instances) continue;
            var origin = staged ? cell.StagedOrigin : cell.Origin;
            var relative = origin.RelativeTo(camera);
            foreach (ref readonly var instance in instances.AsSpan())
            {
                // Dormant descriptors are irrelevant; every actual installed model must
                // have an immutable classification from the renderer registry, even offscreen.
                if (_models.Length is < 1 or > 48 || (uint)instance.Model >= (uint)_models.Length ||
                    (_opticalOpaqueModelMask & (1UL << instance.Model)) == 0 && !(drawn && _opticalModelsClassified))
                {
                    refusal = PropOpticalRefusalReason.UnclassifiedModel;
                    return false;
                }
                if ((_opticalOpaqueModelMask & (1UL << instance.Model)) == 0) continue;
                var data = instance.Data;
                var t = data.Translation;
                var radius = (double)data.Scale * _models[instance.Model].Radius;
                // Packed SNORM components are finite and nonzero. Shader normalize produces
                // a unit quaternion up to FP32 error. Even the loose triangle-inequality bound
                // ||v + 2*w*(q x v) + 2*q x(q x v)|| <= (1+2*||q||^2)*||v||
                // is below 4*||v|| for this profile, leaving ample operation-rounding margin.
                // Refuse scales that could overflow the shader's intermediate arithmetic.
                if (!double.IsFinite(radius) || radius < 0 || radius > float.MaxValue / 16d || data.Rotation == 0)
                {
                    refusal = PropOpticalRefusalReason.InvalidGeometry;
                    return false;
                }
                var uninflatedRadius = radius;
                radius = Math.BitIncrement(4 * radius);
                var geometricRadius = radius;
                if (precise is { } context && !context.TryRadius(origin, camera, t, uninflatedRadius, radius, out geometricRadius))
                {
                    refusal = PropOpticalRefusalReason.InvalidGeometry;
                    return false;
                }
                // Fixed FP32 profile guard for cell-offset conversion and local additions.
                // 2^-16 exceeds accumulated unit-roundoff for the finite arithmetic above;
                // use the actual camera-relative magnitudes, never a nominal cell radius.
                var guard = Math.ScaleB(Math.Abs(relative.X) + Math.Abs(relative.Y) + Math.Abs(relative.Z) +
                    Math.Abs(t.X) + Math.Abs(t.Y) + Math.Abs(t.Z) + radius + 1, -16);
                var x = relative.X + t.X;
                var y = relative.Y + t.Y;
                var z = relative.Z + t.Z;
                var distance = Math.Sqrt(x * x + y * y + z * z);
                var inflated = Math.BitIncrement(geometricRadius + guard);
                var extent = Math.BitIncrement(Math.Max(Math.Abs(x), Math.Max(Math.Abs(y), Math.Abs(z))) + inflated);
                if (!double.IsFinite(extent))
                {
                    refusal = PropOpticalRefusalReason.InvalidGeometry;
                    return false;
                }
                vertexExtentMeters = Math.Max(vertexExtentMeters, extent);
                // Keep the sphere as the first proof. A finite overlap may additionally
                // be separated only by the authenticated shader graph and actual registry
                // geometry. Successful separation still reaches the original wide envelopes.
                var separated = false;
                if (double.IsFinite(distance) &&
                    !drawn && distance <= Math.BitIncrement(clearanceRadius + inflated) &&
                    precise is { } separationContext &&
                    (uint)instance.Model < (uint)_opticalModelBounds.Length &&
                    _opticalModelBounds[instance.Model].Available &&
                    boundsCertificates < MaximumBoundsCertificatesPerQuery)
                {
                    boundsCertificates++;
                    separated = PropPreciseBoundsSeparation.TrySeparate(in _opticalModelBounds[instance.Model],
                        in separationContext, origin, camera, in data, clearanceRadius, guard);
                }
                if (!double.IsFinite(distance) ||
                    !drawn && distance <= Math.BitIncrement(clearanceRadius + inflated) && !separated)
                {
                    // This is the existing conservative bounding-volume test, not a geometry collision.
                    refusal = double.IsFinite(distance) ? PropOpticalRefusalReason.CameraBoundsOverlap
                        : PropOpticalRefusalReason.InvalidGeometry;
                    if (refusal == PropOpticalRefusalReason.CameraBoundsOverlap)
                    {
                        overlapModel = _models[instance.Model].Model;
                        overlapObservation = new(instance.Id, instance.Model, _models[instance.Model], data,
                            origin, camera, precise?.SceneOrigin, _publication, OpticalVersion,
                            uninflatedRadius, radius, geometricRadius, guard, inflated, clearanceRadius, distance);
                    }
                    return false;
                }
                var worldX = origin.X + t.X;
                var worldY = origin.Y + t.Y;
                var worldZ = origin.Z + t.Z;
                var worldDistance = Math.Sqrt(worldX * worldX + worldY * worldY + worldZ * worldZ);
                // Repeated outward steps cover binary64 center additions, squared norm and sqrt.
                outerRadius = Math.Max(outerRadius, Math.BitIncrement(worldDistance + inflated));
                if (!double.IsFinite(outerRadius))
                {
                    refusal = PropOpticalRefusalReason.InvalidGeometry;
                    return false;
                }
            }
        }
        return true;
    }
}
