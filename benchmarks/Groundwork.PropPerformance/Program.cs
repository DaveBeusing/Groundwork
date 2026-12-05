using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using Groundwork.Rendering;

// Reflection binds internal diagnostic entry points once, outside measured windows.
// This benchmark does not change the renderer's measurement definitions or gates.
const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
static T Bind<T>(string name) where T : Delegate => typeof(PropCellAdmission).GetMethod(name, flags)!.CreateDelegate<T>();
var begin = Bind<Action<PropCellAdmission>>("BeginFrame");
var abort = Bind<Action<PropCellAdmission>>("AbortFrame");
var select = Bind<Select>("SelectFrame");
var measured = Bind<Measured>("SelectFrameMeasured");
var readFrame = Bind<Read>("TryReadFrame");
var originMethod = typeof(PropCellAdmission).GetMethod("ReadFrameOrigin", flags);
var readOrigin = originMethod?.CreateDelegate<Func<PropCellAdmission, uint, PropPoint>>();
var readGroups = typeof(PropCellAdmission).GetMethod("get_SelectedGroupCounts", flags)?.CreateDelegate<ReadGroups>();
var samples = args.Length > 0 ? int.Parse(args[0], System.Globalization.CultureInfo.InvariantCulture) : 2000;
if (samples is < 100 or > 10000) throw new ArgumentOutOfRangeException(nameof(args));
var processor = args.Length > 1 ? int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : -1;
if (processor >= 0) ThreadCycles.Pin(processor);
var fixture = args.Length > 2 ? args[2] : "mixed";
if (fixture is not ("mixed" or "wp16")) throw new ArgumentException("Expected mixed or wp16 fixture", nameof(args));
var stress = fixture == "wp16";
var rawDirectory = args.Length > 3 ? args[3] : null;
var grouping = args.Length > 4 ? args[4] : "none";
if (grouping is not ("none" or "scan" or "counts" or "emit")) throw new ArgumentException("Expected none, scan, counts or emit grouping");
if (grouping == "counts" && readGroups is null) throw new InvalidOperationException("Group counts unavailable");
if (rawDirectory is not null) Directory.CreateDirectory(rawDirectory);
PropModel[] models = stress ? [new(1, 1, .06f, 128, 20, 24), new(2, 2, 1.35f, 128, 30, 35), new(3, 3, .217f, 128, 30, 35)] :
    [new(7, 20, .1f, 100, 4, 8), new(1, 3, .1f, 100, 4, 8), new(7, 2, .1f, 100, 4, 8)];
PropCellKey[] keys = stress ? Enumerable.Range(0, 53).Select(i => new PropCellKey(i, 0, 0)).ToArray() :
    [new(9, -1, 5), new(-3, 10, 2), new(9, -2, 8), new(9, -1, -6)];
var owner = new PropCellAdmission(new(keys.Length, keys.Length, 52001, 52001, 6), 42, 1, models);
var selectionOrder = typeof(PropCellAdmission).GetField("_selectionOrder", flags)!.GetValue(owner)!;
var emit = selectionOrder.GetType().GetMethod("SortGroups", flags)!.CreateDelegate<Emit>(selectionOrder);
owner.Publish(new(new Guid("00000000-0000-0000-0000-000000000042"), 1, 1, 1), keys);
for (var slot = 0; slot < keys.Length; slot++)
{
    var placements = new PropPlacement[stress ? slot == 52 ? 1 : 1000 : 13000 + (slot == 0 ? 1 : 0)];
    for (var i = 0; i < placements.Length; i++)
    {
        var index = slot * 1000 + i;
        var model = stress ? slot < 50 ? 0 : slot < 52 ? 1 : 2 : (i + slot) % models.Length;
        var position = !stress ? new Vector3(i % 8, i % 6, i % 4) : slot < 50 ?
            new((index % 224 - 111.5f) * .09f, -25, (index / 224 - 111.5f) * .09f) : slot < 52 ?
            new((i % 40 - 19.5f) * .3f, slot == 50 ? -20 : -40, (i / 40 - 12) * .3f) : new Vector3(14, -25, 0);
        placements[i] = new((uint)(i * 3), model, position, Quaternion.Identity, stress && model == 1 ? .1f : 1, uint.MaxValue);
    }
    if (owner.TryRequest(keys[slot], placements.Length, out var request) != PropCellResult.Accepted ||
        owner.TryStage(request, default, placements) != PropCellResult.Accepted ||
        owner.TryInstall(request) != PropCellResult.Accepted) throw new InvalidOperationException("Fixture admission failed");
}
PropFrustumPlane[] planes = [new(Vector3.UnitX, 64), new(-Vector3.UnitX, 64),
    new(Vector3.UnitY, 64), new(-Vector3.UnitY, 64), new(Vector3.UnitZ, 64), new(-Vector3.UnitZ, 64)];
var output = new VisibleProp[52001];
var referenceOrigins = new Vector3[output.Length];
var results = new List<object>();
foreach (var phase in new[] { "inside", "boundary", "rejected" })
{
    planes[0] = new(Vector3.UnitX, phase == "inside" ? 64 : phase == "boundary" ? -3.5 : -64);
    foreach (var diagnostic in new[] { false, true })
    {
        var ticks = new long[samples];
        var readTicks = new long[samples];
        var allocations = new long[samples];
        var totalTicks = new long[samples];
        var groupTicks = new long[samples];
        int groupChecksum = 0;
        int count = 0;
        for (var warm = 0; warm < 128; warm++) Step(default, out _, out _, out _);
        // Wait-free fixed inputs, no placement work, recording or GPU. Keep GC policy unchanged.
        for (var i = 0; i < samples; i++)
        {
            var eye = new PropPoint((i % 7) * .001, 0, 0);
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            Step(eye, out var selection, out var read, out var grouped);
            ticks[i] = selection - start;
            readTicks[i] = read - selection;
            totalTicks[i] = grouped - start;
            groupTicks[i] = grouped - read;
            allocations[i] = GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(output[..count]);
        if (rawDirectory is not null)
        {
            using var raw = new StreamWriter(new FileStream(Path.Combine(rawDirectory, phase + "-" + diagnostic + ".csv"), FileMode.CreateNew));
            raw.WriteLine("sample,selectionTicks,readTicks,groupTicks,totalTicks,allocatedBytes");
            for (var i = 0; i < samples; i++) raw.WriteLine(FormattableString.Invariant($"{i},{ticks[i]},{readTicks[i]},{groupTicks[i]},{totalTicks[i]},{allocations[i]}"));
        }
        results.Add(new { phase, diagnostic, count, selection = Quantiles(ticks), readReferences = Quantiles(readTicks),
            total = Quantiles(totalTicks),
            groups = Quantiles(groupTicks), groupChecksum,
            allocated = allocations.Sum(), nonzeroAllocationWindows = allocations.Count(x => x != 0),
            visibleSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) });
        void Step(PropPoint eye, out long selection, out long read, out long grouped)
        {
            begin(owner);
            count = diagnostic ? measured(owner, eye, planes, output, out _, out _) : select(owner, eye, planes, output);
            selection = Stopwatch.GetTimestamp();
            var slot = uint.MaxValue;
            PropPoint cached = default;
            for (var j = 0; j < count; j++)
            {
                PropPoint point;
                if (readOrigin is null)
                {
                    if (!ReadBefore(owner, output[j], out _, out point)) throw new InvalidOperationException("Invalid reference");
                }
                else
                {
                    if (output[j].CellSlot != slot) { slot = output[j].CellSlot; cached = readOrigin(owner, slot); }
                    point = cached;
                }
                referenceOrigins[j] = new((float)point.X, (float)point.Y, (float)point.Z);
            }
            abort(owner);
            read = Stopwatch.GetTimestamp();
            if (grouping == "scan") groupChecksum = ScanGroups(output.AsSpan(0, count));
            else if (grouping == "counts") groupChecksum = CountGroups(readGroups!(owner));
            else if (grouping == "emit") emit(output, count);
            grouped = grouping == "none" ? read : Stopwatch.GetTimestamp();
        }
        bool ReadBefore(PropCellAdmission admission, VisibleProp visible, out PropInstanceData data, out PropPoint origin) =>
            readFrame(admission, visible, out data, out origin);
    }
}
Console.WriteLine(JsonSerializer.Serialize(new { runtime = Environment.Version.ToString(), architecture = RuntimeInformation.ProcessArchitecture.ToString(),
    cpuCount = Environment.ProcessorCount, stopwatchFrequency = Stopwatch.Frequency, samples,
    processor, fixture, grouping,
    instanceBytes = PrivateInstanceBytes(), visibleBytes = Unsafe.SizeOf<VisibleProp>(), results }));
static int PrivateInstanceBytes() => Marshal.SizeOf(typeof(PropCellAdmission).GetNestedType("Instance", BindingFlags.NonPublic)!);
[MethodImpl(MethodImplOptions.NoInlining)]
static int ScanGroups(ReadOnlySpan<VisibleProp> visible)
{
    var checksum = 0;
    for (var start = 0; start < visible.Length;)
    {
        var first = visible[start];
        var end = start + 1;
        while (end < visible.Length && first.Model == visible[end].Model &&
            first.Material == visible[end].Material && first.Lod == visible[end].Lod) end++;
        checksum = unchecked(checksum * 31 + start + end);
        start = end;
    }
    return checksum;
}
[MethodImpl(MethodImplOptions.NoInlining)]
static int CountGroups(ReadOnlySpan<int> counts)
{
    var checksum = 0;
    var start = 0;
    foreach (var count in counts)
    {
        if (count == 0) continue;
        var end = start + count;
        checksum = unchecked(checksum * 31 + start + end);
        start = end;
    }
    return checksum;
}
static object Quantiles(long[] data)
{
    Array.Sort(data);
    double At(double percentile) => data[(int)Math.Ceiling(data.Length * percentile) - 1] * 1_000_000d / Stopwatch.Frequency;
    return new { p50Us = At(.50), p95Us = At(.95), p99Us = At(.99) };
}
delegate int Select(PropCellAdmission owner, PropPoint eye, ReadOnlySpan<PropFrustumPlane> frustum, Span<VisibleProp> output);
delegate int Measured(PropCellAdmission owner, PropPoint eye, ReadOnlySpan<PropFrustumPlane> frustum, Span<VisibleProp> output, out double visibility, out double lod);
delegate bool Read(PropCellAdmission owner, VisibleProp visible, out PropInstanceData data, out PropPoint origin);
delegate ReadOnlySpan<int> ReadGroups(PropCellAdmission owner);
delegate void Emit(Span<VisibleProp> output, int count);
