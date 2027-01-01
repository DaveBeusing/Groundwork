namespace Groundwork.Rendering;

/// <summary>Owner-thread prop admission and visibility. Prop slots are independent of terrain admission.</summary>
/// <remarks>Call publication, installation and selection serially at frame boundaries. Workers receive only request values.</remarks>
public sealed partial class PropCellAdmission
{
    private readonly record struct Instance(PropInstanceId Id, int Model, PropInstanceData Data);
    private sealed class Cell
    {
        internal PropCellKey Key;
        internal ulong Request;
        internal int Reservation;
        internal Instance[]? Staged;
        internal bool[]? StagedNear;
        internal PropPoint Origin;
        internal PropPoint StagedOrigin;
        internal double Radius;
        internal double StagedRadius;
        internal Instance[] Instances = [];
        internal bool[] Near = [];
        // Present only while packed selection is enabled.
        internal PackedCell? Packed;
        internal PackedCell? StagedPacked;
        // Present only while the shadow table is enabled and a model of the cell casts.
        internal ShadowColumns? Shadow;
        internal ShadowColumns? StagedShadow;
    }

    private sealed class FrameSelection(PropCellLimits limits)
    {
        internal readonly bool[] Replacements = new bool[limits.Cells];
        internal readonly int[] InstallSlots = new int[limits.PendingCells];
        internal readonly bool[] Near = new bool[limits.ResidentInstances];
        internal int Installs;
        internal int Residents;
        internal bool Active;
        internal bool Selected;
        internal bool Packed; // The current selection is the packed one.
    }

    private readonly PropCellLimits _limits;
    private readonly ulong _seed;
    private readonly uint _recipe;
    private readonly PropModel[] _models;
    private readonly PropOpticalModelBounds[] _opticalModelBounds = [];
    private readonly Cell?[] _cells;
    private readonly Dictionary<PropCellKey, int> _slots;
    private int _firstFree; // No slot below it is free.
    private readonly HashSet<PropCellKey> _coverage = [];
    private readonly Dictionary<PropCellRequest, int> _workers = new();
    private ulong _generation;
    private PropPublication _publication;
    private FrameSelection? _frame;
    private readonly SelectionOrder _selectionOrder;

    // Actual array payload bytes, not reservations. Collections and CLR headers are excluded.
    internal (long Resident, long Pending, long Scratch) MeasureOwnedArrayBytes()
    {
        long resident = 0, pending = 0;
        foreach (var cell in _cells)
        {
            if (cell is null) continue;
            resident += (long)cell.Instances.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<Instance>() + cell.Near.Length +
                (cell.Packed?.ArrayBytes ?? 0) + (cell.Shadow?.ArrayBytes ?? 0);
            if (cell.Staged is { } staged)
                pending += (long)staged.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<Instance>() + (cell.StagedNear?.Length ?? 0) +
                    (cell.StagedPacked?.ArrayBytes ?? 0) + (cell.StagedShadow?.ArrayBytes ?? 0);
        }
        long scratch = (long)_cells.Length * IntPtr.Size + (long)_models.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<PropModel>() +
            _selectionOrder.OwnedArrayBytes + OpticalReceiptPayloadBytes +
            (long)_opticalModelBounds.Length * System.Runtime.CompilerServices.Unsafe.SizeOf<PropOpticalModelBounds>();
        scratch += (_packed?.ArrayBytes ?? 0) + (_blend?.ArrayBytes ?? 0) + (_shadowTable?.ArrayBytes ?? 0);
        scratch += (_fadeRadius?.Length ?? 0) * (long)sizeof(double);
        if (_frame is { } frame)
            scratch += frame.Replacements.Length + (long)frame.InstallSlots.Length * sizeof(int) + frame.Near.Length;
        return (resident, pending, scratch);
    }

    // Conservative retained managed bound for .NET 10 x64: 32 bytes per array, 256 per cell,
    // 128 per collection/object, and 128-byte entries plus 4-byte bucket slots. These exceed
    // the current private entry layouts (including the largest PropCellRequest dictionary key).
    // EnsureCapacity(0) observes current capacity without growing or allocating.
    internal long MeasureRetainedCpuUpperBoundBytes()
    {
        var payload = MeasureOwnedArrayBytes();
        long bound = payload.Resident + payload.Pending + payload.Scratch + 512 + 4 * 128 + 3 * 32 + 2 * 128 + 7 * 32;
        if (_opticalModelBounds.Length != 0) bound += 32; // Derived immutable geometry array header.
        bound += 32 + sizeof(ulong); // Receipt array header plus immutable optical model-classification mask.
        bound += 132L * (_slots.EnsureCapacity(0) + _coverage.EnsureCapacity(0) + _workers.EnsureCapacity(0));
        foreach (var cell in _cells)
        {
            if (cell is null) continue;
            bound += 256 + 2 * 32;
            if (cell.Staged is not null) bound += 2 * 32;
            if (cell.Packed is not null) bound += 192 + 9 * 32;
            if (cell.StagedPacked is not null) bound += 192 + 9 * 32;
            if (cell.Shadow is not null) bound += 64 + 32;
            if (cell.StagedShadow is not null) bound += 64 + 32;
        }
        if (_packed is not null) bound += 128 + 5 * 32;
        if (_blend is not null) bound += 64 + 32;
        if (_shadowTable is not null) bound += 128 + 7 * 32;
        if (_fadeRadius is not null) bound += 32;
        if (_frame is not null) bound += 128 + 3 * 32;
        return bound;
    }

    public PropCellUsage Usage { get; private set; }
    public PropCellUsage Peak { get; private set; }
    internal double MaximumModelRange { get; }
    private readonly double _maximumNearExit;
    internal double MaximumAcceptedScaledRadius { get; private set; }
    /// <summary>No accepted instance of the model is larger. Streams without a fade know only the largest one of all models.</summary>
    internal double LargestScaledRadius(int model) => _fadeRadius?[model] ?? MaximumAcceptedScaledRadius;
    internal ulong ResidentColorRevision { get; private set; }

    /// <summary>Most models of one stream. Opaque models, shadow casters and fading models are sets of 64 bits.</summary>
    public const int MaximumModels = 64;

    public PropCellAdmission(PropCellLimits limits, ulong seed, uint recipe, ReadOnlySpan<PropModel> models)
    {
        if (limits.Cells <= 0 || limits.PendingCells <= 0 || limits.PendingCells > limits.Cells ||
            limits.PendingInstances <= 0 || limits.ResidentInstances <= 0 || limits.Groups is <= 0 or > 2 * MaximumModels)
            throw new ArgumentOutOfRangeException(nameof(limits));
        if (recipe == 0 || models.IsEmpty || models.Length > limits.Groups / 2)
            throw new ArgumentOutOfRangeException(nameof(models));

        var identities = new HashSet<(uint, uint)>();
        foreach (var model in models)
        {
            if (!model.IsValid || !identities.Add((model.Model, model.Material)))
                throw new ArgumentException("Invalid or duplicate prop model.", nameof(models));
            MaximumModelRange = Math.Max(MaximumModelRange, model.Range);
            _maximumNearExit = Math.Max(_maximumNearExit, model.NearExit);
        }

        _limits = limits;
        _seed = seed;
        _recipe = recipe;
        _models = models.ToArray();
        _cells = new Cell[limits.Cells];
        _slots = new(limits.Cells);
        _coverage.EnsureCapacity(limits.Cells);
        _selectionOrder = new(this);
        _opticalEmpty = new PropCellKey[limits.Cells];
    }

    // The native registry derives this mask from the same immutable copied assets and model
    // indices it draws. Public callers cannot classify their model descriptors as opaque.
    internal PropCellAdmission(PropCellLimits limits, ulong seed, uint recipe, PropModel[] models,
        ulong opticalOpaqueModelMask) : this(limits, seed, recipe, models.AsSpan())
    {
        // A shift by 64 would change nothing, and all 64 bits are models then.
        if (_models.Length < MaximumModels && (opticalOpaqueModelMask >> _models.Length) != 0)
            throw new ArgumentOutOfRangeException(nameof(opticalOpaqueModelMask));
        _opticalOpaqueModelMask = opticalOpaqueModelMask;
        _opticalModelsClassified = true;
    }

    // Only the renderer registry supplies bounds derived from its actual immutable meshes.
    // Copy the bounded values; caller-owned temporary storage never becomes authority.
    internal PropCellAdmission(PropCellLimits limits, ulong seed, uint recipe, PropModel[] models,
        ulong opticalOpaqueModelMask, ReadOnlySpan<PropOpticalModelBounds> opticalModelBounds)
        : this(limits, seed, recipe, models, opticalOpaqueModelMask)
    {
        if (opticalModelBounds.Length != _models.Length)
            throw new ArgumentException("Geometry bounds must match the renderer model registry.", nameof(opticalModelBounds));
        _opticalModelBounds = opticalModelBounds.ToArray();
    }

    /// <summary>Replace the eligible coverage cut. Null invalidation drops older terrain revisions in full.</summary>
    public void Publish(PropPublication publication, ReadOnlySpan<PropCellKey> coveredCells,
        IReadOnlySet<PropCellKey>? invalidated = null)
    {
        if (!publication.IsValid || coveredCells.Length > _limits.Cells ||
            (_publication.World == publication.World &&
             (publication.RendererEpoch < _publication.RendererEpoch ||
              (publication.RendererEpoch == _publication.RendererEpoch &&
               (publication.CoverageGeneration <= _publication.CoverageGeneration ||
                publication.TerrainRevision < _publication.TerrainRevision)))))
            throw new ArgumentException("Invalid or out-of-order prop publication.", nameof(publication));

        _coverage.Clear();
        foreach (var key in coveredCells)
            _coverage.Add(key);
        var sameOwner = _publication.World == publication.World && _publication.RendererEpoch == publication.RendererEpoch;
        var sameRevision = _publication.TerrainRevision == publication.TerrainRevision;
        MarkOpticalMutation();
        RetainOpticalEmpty(sameOwner, sameRevision, invalidated);
        for (var slot = 0; slot < _cells.Length; slot++)
        {
            if (_cells[slot] is not { } cell)
                continue;
            Cancel(cell);
            if (!sameOwner || !_coverage.Contains(cell.Key) ||
                (!sameRevision && invalidated is null) || invalidated?.Contains(cell.Key) == true ||
                cell.Instances.Length == 0)
                Remove(slot, cell);
        }
        _publication = publication;
    }

    internal void ReviseCoverage(HashSet<PropCellKey> coveredCells, HashSet<PropCellKey> invalidated)
    {
        // A scene change inside this terrain cut leaves unaffected workers and residents charged.
        _coverage.Clear();
        _coverage.UnionWith(coveredCells);
        MarkOpticalMutation();
        RetainOpticalEmpty(true, true, invalidated);
        for (var slot = 0; slot < _cells.Length; slot++)
        {
            if (_cells[slot] is not { } cell || coveredCells.Contains(cell.Key) && !invalidated.Contains(cell.Key))
                continue;
            Cancel(cell);
            Remove(slot, cell);
        }
    }

    internal bool IsCurrent(PropCellRequest request) => TryMatch(request, out _);

    internal bool HasResident(PropCellKey key) =>
        _slots.TryGetValue(key, out var slot) && _cells[slot] is { Instances.Length: > 0 };

    /// <summary>Reserve placement capacity before creating a worker or allocating its result.</summary>
    public PropCellResult TryRequest(PropCellKey key, int maxInstances, out PropCellRequest request)
    {
        request = default;
        if (maxInstances <= 0)
            return PropCellResult.Invalid;
        if (!_coverage.Contains(key))
            return PropCellResult.MissingCoverage;
        var exists = _slots.TryGetValue(key, out var slot);
        if (exists && _cells[slot]!.Request != 0)
            return PropCellResult.Pending;
        if (Usage.PendingCells == _limits.PendingCells || maxInstances > _limits.PendingInstances - Usage.PendingInstances ||
            (!exists && Usage.Cells == _limits.Cells))
            return PropCellResult.Quota;

        MarkOpticalMutation();
        RemoveOpticalEmpty(key);
        var generation = checked(++_generation);
        if (!exists)
        {
            slot = Array.IndexOf(_cells, null, _firstFree);
            _firstFree = slot + 1;
            _cells[slot] = new Cell { Key = key };
            _selectionOrder.Invalidate();
            _slots.Add(key, slot);
        }
        var cell = _cells[slot]!;
        cell.Request = generation;
        cell.Reservation = maxInstances;
        Usage = new(_slots.Count, Usage.PendingCells + 1, Usage.PendingInstances + maxInstances, Usage.ResidentInstances);
        Peak = new(Math.Max(Peak.Cells, Usage.Cells), Math.Max(Peak.PendingCells, Usage.PendingCells),
            Math.Max(Peak.PendingInstances, Usage.PendingInstances), Math.Max(Peak.ResidentInstances, Usage.ResidentInstances));
        request = new(key, _publication, generation);
        _workers.Add(request, maxInstances);
        return PropCellResult.Accepted;
    }

    /// <summary>Stage a validated copy after the worker has stopped and released its terrain lease.</summary>
    /// <remarks>Placements arrive in strictly increasing ordinal order. On failure, retry staging or call CompleteWorker after releasing the result.</remarks>
    public PropCellResult TryStage(PropCellRequest request, PropPoint origin, ReadOnlySpan<PropPlacement> placements)
    {
        if (!TryMatch(request, out var slot))
            return PropCellResult.Stale;
        var cell = _cells[slot]!;
        if (cell.Staged is not null)
            return PropCellResult.Pending;
        if (placements.Length > cell.Reservation)
            return PropCellResult.Quota;
        if (!origin.IsValid)
            return PropCellResult.Invalid;

        var radius = 0d;
        var scaledRadius = 0d;
        uint previous = 0;
        for (var i = 0; i < placements.Length; i++)
        {
            ref readonly var item = ref placements[i];
            var rotationLength = item.Orientation.LengthSquared();
            if ((i != 0 && item.Ordinal <= previous) || (uint)item.ModelIndex >= (uint)_models.Length ||
                !float.IsFinite(item.Scale) || item.Scale <= 0 ||
                !(MathF.Abs(rotationLength - 1) <= 0.0001f) ||
                !(MathF.Abs(item.Translation.X) <= 4096 && MathF.Abs(item.Translation.Y) <= 4096 && MathF.Abs(item.Translation.Z) <= 4096))
                return PropCellResult.Invalid;
            previous = item.Ordinal;
            var instanceRadius = (double)item.Scale * _models[item.ModelIndex].Radius;
            var offset = new PropPoint(item.Translation.X, item.Translation.Y, item.Translation.Z);
            radius = Math.Max(radius, Math.Sqrt(offset.LengthSquared) + instanceRadius);
            scaledRadius = Math.Max(scaledRadius, instanceRadius);
        }

        var instances = new Instance[placements.Length];
        for (var i = 0; i < instances.Length; i++)
        {
            ref readonly var item = ref placements[i];
            instances[i] = new(new(_seed, _recipe, cell.Key, item.Ordinal), item.ModelIndex,
                PropInstanceData.Pack(item, (uint)slot));
        }
        MarkOpticalMutation();
        cell.StagedOrigin = origin;
        cell.StagedRadius = radius;
        cell.StagedNear = new bool[instances.Length];
        cell.Staged = instances;
        cell.StagedPacked = _packed is null ? null : new(instances, _models.Length, _blend is not null);
        cell.StagedShadow = _shadowTable?.Pack(instances, _models);
        // Include staged and resident meshes for any later renderer cut.
        MaximumAcceptedScaledRadius = Math.Max(MaximumAcceptedScaledRadius, scaledRadius);
        RecordFadeRadius(placements);
        _workers.Remove(request);
        return PropCellResult.Accepted;
    }

    /// <summary>Copy an entire staged cell for upload, independent of the current visibility selection.</summary>
    /// <remarks>The required count is returned on Quota. No partial payload is written.</remarks>
    public PropCellResult CopyStaged(PropCellRequest request, Span<PropInstanceData> destination, out int count, out PropPoint origin)
    {
        count = 0;
        origin = default;
        if (!TryMatch(request, out var slot))
            return PropCellResult.Stale;
        var cell = _cells[slot]!;
        if (cell.Staged is not { } instances)
            return PropCellResult.Pending;
        count = instances.Length;
        if (destination.Length < count)
            return PropCellResult.Quota;

        for (var i = 0; i < count; i++)
            destination[i] = instances[i].Data;
        origin = cell.StagedOrigin;
        return PropCellResult.Accepted;
    }

    internal void BeginFrame()
    {
        var frame = _frame ??= new(_limits);
        if (frame.Active)
            throw new InvalidOperationException("A prop frame is already being prepared.");
        frame.Residents = Usage.ResidentInstances;
        frame.Active = true;
    }

    internal int GetResidentCount(int slot) => _cells[slot]?.Instances.Length ?? 0;

    internal PropCellResult ReadStagedLength(PropCellRequest request, out int slot, out int count) =>
        ReadStagedLength(request, _frame is { Active: true } frame ? frame.Residents : Usage.ResidentInstances,
            out slot, out count);

    private PropCellResult ReadStagedLength(PropCellRequest request, int residents, out int slot, out int count)
    {
        count = 0;
        if (!TryMatch(request, out slot))
            return PropCellResult.Stale;
        var cell = _cells[slot]!;
        if (cell.Staged is not { } instances)
            return PropCellResult.Pending;
        count = instances.Length;
        var otherResidents = residents - cell.Instances.Length;
        return count > _limits.ResidentInstances - otherResidents ? PropCellResult.Quota : PropCellResult.Accepted;
    }

    internal void CopyStagedRange(int slot, int offset, Span<PropInstanceData> destination)
    {
        var source = _cells[slot]!.Staged!.AsSpan(offset, destination.Length);
        for (var i = 0; i < source.Length; i++)
            destination[i] = source[i].Data;
    }

    public PropCellResult TryInstall(PropCellRequest request)
    {
        var result = ReadStagedLength(request, Usage.ResidentInstances, out var slot, out _);
        if (result != PropCellResult.Accepted)
            return result;
        var cell = _cells[slot]!;
        RetainNear(cell);
        Install(slot, cell);
        return PropCellResult.Accepted;
    }

    internal void PrepareFrameInstall(PropCellRequest request, int slot)
    {
        var frame = ActiveFrame();
        if (frame.Selected || frame.Replacements[slot] ||
            ReadStagedLength(request, frame.Residents, out var currentSlot, out var count) != PropCellResult.Accepted ||
            currentSlot != slot)
            throw new InvalidOperationException("The prop replacement is no longer eligible for this frame.");

        frame.Replacements[slot] = true;
        frame.InstallSlots[frame.Installs++] = slot;
        frame.Residents += count - _cells[slot]!.Instances.Length;
    }

    private static void RetainNear(Cell cell)
    {
        var instances = cell.Staged!;
        var near = cell.StagedNear!;
        var resident = 0;
        for (var i = 0; i < instances.Length; i++)
            near[i] = WasNear(cell, instances[i], ref resident);
    }

    private static bool WasNear(Cell cell, in Instance instance, ref int resident)
    {
        var ordinal = instance.Id.Ordinal;
        while (resident < cell.Instances.Length && cell.Instances[resident].Id.Ordinal < ordinal)
            resident++;
        return resident < cell.Instances.Length && cell.Instances[resident].Id.Ordinal == ordinal &&
            cell.Instances[resident].Model == instance.Model && cell.Near[resident];
    }

    private void Install(int slot, Cell cell)
    {
        MarkOpticalMutation();
        var retained = Usage.ResidentInstances - cell.Instances.Length;
        var instances = cell.Staged!;
        cell.Origin = cell.StagedOrigin;
        cell.Radius = cell.StagedRadius;
        cell.Instances = instances;
        cell.Near = cell.StagedNear!;
        cell.Packed = cell.StagedPacked;
        cell.Shadow = cell.StagedShadow;
        _shadowTable?.Install(slot, cell.Shadow, cell.Origin, cell.Radius);
        Cancel(cell);
        Usage = Usage with { ResidentInstances = retained + instances.Length };
        Peak = Peak with { ResidentInstances = Math.Max(Peak.ResidentInstances, Usage.ResidentInstances) };
        if (instances.Length == 0)
        {
            AddOpticalEmpty(cell.Key);
            Remove(slot, cell);
        }
    }

    // The renderer validates that no producer mutation intervened before calling CommitFrame.
    internal void CommitFrame()
    {
        var frame = ActiveFrame();
        var colorChanged = frame.Installs != 0;
        if (frame.Packed)
            colorChanged |= CommitPackedNear(frame);
        else if (frame.Selected)
        {
            var offset = 0;
            for (var slot = 0; slot < _cells.Length; slot++)
            {
                if (_cells[slot] is not { } cell)
                    continue;
                var near = frame.Replacements[slot] ? cell.StagedNear! : cell.Near;
                var selected = frame.Near.AsSpan(offset, near.Length);
                colorChanged = colorChanged || !selected.SequenceEqual(near);
                selected.CopyTo(near);
                InvalidatePackedNear(slot, cell);
                offset += near.Length;
            }
        }
        for (var i = 0; i < frame.Installs; i++)
        {
            var slot = frame.InstallSlots[i];
            var cell = _cells[slot]!;
            if (!frame.Selected)
                RetainNear(cell);
            Install(slot, cell);
        }
        if (colorChanged)
            ResidentColorRevision++;
        AbortFrame();
    }

    internal void AbortFrame()
    {
        if (_frame is not { Active: true } frame)
            return;
        for (var i = 0; i < frame.Installs; i++)
            frame.Replacements[frame.InstallSlots[i]] = false;
        frame.Installs = 0;
        frame.Selected = false;
        frame.Packed = false;
        frame.Active = false;
    }

    private FrameSelection ActiveFrame() => _frame is { Active: true } frame ? frame :
        throw new InvalidOperationException("No prop frame is being prepared.");

    /// <summary>Release an unstaged reservation after the worker, its terrain lease and its result have settled.</summary>
    /// <remarks>Also call for requests that were never dispatched. An invalidated token can still settle once.</remarks>
    public bool CompleteWorker(PropCellRequest request)
    {
        if (!_workers.Remove(request, out var reservation))
            return false;
        MarkOpticalMutation();
        if (TryMatch(request, out var slot))
        {
            var cell = _cells[slot]!;
            ClearRequest(cell);
            if (cell.Instances.Length == 0)
                Remove(slot, cell);
        }
        ReleasePending(reservation);
        return true;
    }

    public bool TryCancel(PropCellRequest request)
    {
        if (!TryMatch(request, out var slot))
            return false;
        MarkOpticalMutation();
        var cell = _cells[slot]!;
        Cancel(cell);
        if (cell.Instances.Length == 0)
            Remove(slot, cell);
        return true;
    }

    public bool TryEvict(PropCellKey key)
    {
        if (!_slots.TryGetValue(key, out var slot))
        {
            if (!RemoveOpticalEmpty(key)) return false;
            MarkOpticalMutation();
            return true;
        }
        MarkOpticalMutation();
        RemoveOpticalEmpty(key);
        var cell = _cells[slot]!;
        Cancel(cell);
        Remove(slot, cell);
        return true;
    }

    /// <summary>Produce sorted references into resident cells, without allocations or truncation.</summary>
    public int Select(PropPoint eye, ReadOnlySpan<PropFrustumPlane> frustum, Span<VisibleProp> output) =>
        Select(eye, frustum, output, null);

    internal int SelectFrame(PropPoint eye, ReadOnlySpan<PropFrustumPlane> frustum, Span<VisibleProp> output) =>
        Select(eye, frustum, output, ActiveFrame());

    private int Select(PropPoint eye, ReadOnlySpan<PropFrustumPlane> frustum, Span<VisibleProp> output,
        FrameSelection? frame)
    {
        if (!eye.IsValid || frustum.Length != 6)
            throw new ArgumentException("A finite eye and six frustum planes are required.");
        foreach (var plane in frustum)
            if (!plane.IsValid)
                throw new ArgumentException("Frustum planes must have unit normals.", nameof(frustum));
        if (output.Length < (frame?.Residents ?? Usage.ResidentInstances))
            throw new ArgumentException("Visibility scratch must fit the resident instance count.", nameof(output));

        var count = 0;
        _selectionOrder.Prepare(frame);
        foreach (var slot in _selectionOrder.Slots)
        {
            if (_cells[slot] is not { } cell)
                continue;
            var replacing = frame?.Replacements[slot] == true;
            var instances = replacing ? cell.Staged! : cell.Instances;
            if (instances.Length == 0)
                continue;
            var center = (replacing ? cell.StagedOrigin : cell.Origin).RelativeTo(eye);
            var radius = replacing ? cell.StagedRadius : cell.Radius;
            var cellVisible = Classify(center, radius, frustum, out var planes);
            Span<bool> near = frame is null ? cell.Near : frame.Near.AsSpan(_selectionOrder.NearOffset(slot), instances.Length);
            if (frame is null)
                InvalidatePackedNear(slot, cell);
            var (allFar, outOfRange) = CellDistance(center, radius);
            if (allFar)
            {
                near.Clear();
                if (!cellVisible || outOfRange)
                    continue;
            }
            var resident = 0;
            for (var i = 0; i < instances.Length; i++)
            {
                ref readonly var instance = ref instances[i];
                var model = _models[instance.Model];
                var t = instance.Data.Translation;
                var position = new PropPoint(center.X + t.X, center.Y + t.Y, center.Z + t.Z);
                var distance = position.LengthSquared;
                if (!allFar)
                {
                    var wasNear = replacing ? WasNear(cell, instance, ref resident) : cell.Near[i];
                    var threshold = (double)(wasNear ? model.NearExit : model.NearEnter);
                    near[i] = distance <= threshold * threshold;
                }
                if (cellVisible && distance <= (double)model.Range * model.Range &&
                    (planes == 0 || Intersects(position, (double)instance.Data.Scale * model.Radius, frustum, planes)))
                {
                    var lod = near[i] ? (byte)0 : (byte)1;
                    _selectionOrder.Record(count++, instance.Model, lod,
                        new(instance.Id, model.Model, model.Material, lod, (uint)slot, i));
                }
            }
        }
        _selectionOrder.SortGroups(output, count);
        if (frame is not null)
            frame.Selected = true;
        return count;
    }

    internal int SelectFrameMeasured(PropPoint eye, ReadOnlySpan<PropFrustumPlane> frustum, Span<VisibleProp> output,
        out double visibilityMicroseconds, out double lodMicroseconds)
    {
        var frame = ActiveFrame();
        long visibilityTicks = 0, lodTicks = 0;
        if (!eye.IsValid || frustum.Length != 6)
            throw new ArgumentException("A finite eye and six frustum planes are required.");
        foreach (var plane in frustum)
            if (!plane.IsValid)
                throw new ArgumentException("Frustum planes must have unit normals.", nameof(frustum));
        if (output.Length < (frame?.Residents ?? Usage.ResidentInstances))
            throw new ArgumentException("Visibility scratch must fit the resident instance count.", nameof(output));

        var count = 0;
        _selectionOrder.Prepare(frame);
        foreach (var slot in _selectionOrder.Slots)
        {
            if (_cells[slot] is not { } cell)
                continue;
            var replacing = frame?.Replacements[slot] == true;
            var instances = replacing ? cell.Staged! : cell.Instances;
            if (instances.Length == 0)
                continue;
            var center = (replacing ? cell.StagedOrigin : cell.Origin).RelativeTo(eye);
            var radius = replacing ? cell.StagedRadius : cell.Radius;
            var cellVisible = Classify(center, radius, frustum, out var planes);
            Span<bool> near = frame is null ? cell.Near : frame.Near.AsSpan(_selectionOrder.NearOffset(slot), instances.Length);
            var (allFar, outOfRange) = CellDistance(center, radius);
            var phase = System.Diagnostics.Stopwatch.GetTimestamp();
            var resident = 0;
            if (allFar)
                near.Clear();
            for (var i = 0; !allFar && i < instances.Length; i++)
            {
                ref readonly var instance = ref instances[i];
                var model = _models[instance.Model];
                var t = instance.Data.Translation;
                var position = new PropPoint(center.X + t.X, center.Y + t.Y, center.Z + t.Z);
                var distance = position.LengthSquared;
                var wasNear = replacing ? WasNear(cell, instance, ref resident) : cell.Near[i];
                var threshold = (double)(wasNear ? model.NearExit : model.NearEnter);
                near[i] = distance <= threshold * threshold;
            }
            lodTicks += System.Diagnostics.Stopwatch.GetTimestamp() - phase;
            phase = System.Diagnostics.Stopwatch.GetTimestamp();
            for (var i = 0; cellVisible && !outOfRange && i < instances.Length; i++)
            {
                ref readonly var instance = ref instances[i];
                var model = _models[instance.Model];
                var t = instance.Data.Translation;
                var position = new PropPoint(center.X + t.X, center.Y + t.Y, center.Z + t.Z);
                var distance = position.LengthSquared;
                if (cellVisible && distance <= (double)model.Range * model.Range &&
                    (planes == 0 || Intersects(position, (double)instance.Data.Scale * model.Radius, frustum, planes)))
                {
                    var lod = near[i] ? (byte)0 : (byte)1;
                    _selectionOrder.Record(count++, instance.Model, lod,
                        new(instance.Id, model.Model, model.Material, lod, (uint)slot, i));
                }
            }
            visibilityTicks += System.Diagnostics.Stopwatch.GetTimestamp() - phase;
        }
        var sorting = System.Diagnostics.Stopwatch.GetTimestamp();
        _selectionOrder.SortGroups(output, count);
        if (frame is not null)
            frame.Selected = true;
        visibilityTicks += System.Diagnostics.Stopwatch.GetTimestamp() - sorting;
        visibilityMicroseconds = visibilityTicks * 1_000_000d / System.Diagnostics.Stopwatch.Frequency;
        lodMicroseconds = lodTicks * 1_000_000d / System.Diagnostics.Stopwatch.Frequency;
        return count;
    }

    /// <summary>Valid until the next owner mutation. The native owner must charge and retain its own uploaded copy.</summary>
    public bool TryRead(VisibleProp visible, out PropInstanceData data, out PropPoint origin) =>
        TryRead(visible, null, out data, out origin);

    internal bool TryReadFrame(VisibleProp visible, out PropInstanceData data, out PropPoint origin) =>
        TryRead(visible, ActiveFrame(), out data, out origin);

    private bool TryRead(VisibleProp visible, FrameSelection? frame, out PropInstanceData data, out PropPoint origin)
    {
        if (visible.CellSlot < (uint)_cells.Length && _cells[(int)visible.CellSlot] is { } cell)
        {
            var replacing = frame?.Replacements[visible.CellSlot] == true;
            var instances = replacing ? cell.Staged! : cell.Instances;
            if ((uint)visible.InstanceIndex < (uint)instances.Length && instances[visible.InstanceIndex].Id == visible.Id)
            {
                data = instances[visible.InstanceIndex].Data;
                origin = replacing ? cell.StagedOrigin : cell.Origin;
                return true;
            }
        }
        data = default;
        origin = default;
        return false;
    }

    internal void Close()
    {
        MarkOpticalMutation();
        _opticalEmptyCount = 0;
        _coverage.Clear();
        for (var slot = 0; slot < _cells.Length; slot++)
        {
            if (_cells[slot] is not { } cell)
                continue;
            Cancel(cell);
            Remove(slot, cell);
        }
    }

    private bool TryMatch(PropCellRequest request, out int slot)
    {
        slot = -1;
        return request.Generation != 0 && request.Publication == _publication &&
            _slots.TryGetValue(request.Cell, out slot) && _cells[slot]!.Request == request.Generation;
    }

    private void Cancel(Cell cell)
    {
        if (cell.Request == 0)
            return;
        // Unstaged work remains charged through its worker token after invalidation.
        if (cell.Staged is not null)
            ReleasePending(cell.Reservation);
        ClearRequest(cell);
    }

    private void ReleasePending(int reservation) =>
        Usage = Usage with { PendingCells = Usage.PendingCells - 1, PendingInstances = Usage.PendingInstances - reservation };

    private static void ClearRequest(Cell cell)
    {
        cell.Request = 0;
        cell.Reservation = 0;
        cell.Staged = null;
        cell.StagedNear = null;
        cell.StagedPacked = null;
        cell.StagedShadow = null;
    }

    private void Remove(int slot, Cell cell)
    {
        _cells[slot] = null;
        _shadowTable?.Remove(slot);
        _firstFree = Math.Min(_firstFree, slot);
        _selectionOrder.Invalidate();
        _slots.Remove(cell.Key);
        Usage = Usage with { Cells = _slots.Count, ResidentInstances = Usage.ResidentInstances - cell.Instances.Length };
    }

    // Lower bound on every instance distance: |center| - radius, with a rounding allowance. Beyond every model's
    // NearExit no instance can be near, whatever its hysteresis state; beyond every range none can be selected.
    private (bool AllFar, bool OutOfRange) CellDistance(PropPoint center, double radius)
    {
        var length = Math.Sqrt(center.LengthSquared);
        var minimum = length - radius - (length + radius + 1) * 1e-9;
        return (minimum > _maximumNearExit, minimum > MaximumModelRange);
    }

    // Tests the cell sphere and returns the planes it straddles (#114). The cell radius bounds |t| + r of every
    // instance, so a plane that keeps the whole cell inside, with the normal-length and rounding allowance below,
    // keeps every instance inside: its instance test could only pass. Instances test only the straddled planes,
    // and a cell fully inside the frustum accepts its instances without a plane test. Results are unchanged.
    private static bool Classify(PropPoint center, double radius, ReadOnlySpan<PropFrustumPlane> frustum, out int planes)
    {
        planes = 0;
        // Unit normals are admitted within 1e-4 in squared length, so |n| <= 1.00005; 1.0001 covers it.
        var inside = radius * 1.0001 + (Math.Abs(center.X) + Math.Abs(center.Y) + Math.Abs(center.Z) + radius + 1) * 1e-9;
        for (var index = 0; index < frustum.Length; index++)
        {
            var distance = frustum[index].Evaluate(center);
            if (distance < -radius * 1.0001)
                return false;
            if (!(distance >= inside))
                planes |= 1 << index;
        }
        return true;
    }

    private static bool Intersects(PropPoint center, double radius, ReadOnlySpan<PropFrustumPlane> frustum, int planes)
    {
        for (var rest = planes; rest != 0; rest &= rest - 1)
            if (frustum[System.Numerics.BitOperations.TrailingZeroCount(rest)].Evaluate(center) < -radius * 1.0001)
                return false;
        return true;
    }
}
