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
var samples = args.Length > 0 ? int.Parse(args[0], System.Globalization.CultureInfo.InvariantCulture) : 2000;
if (samples is < 100 or > 10000) throw new ArgumentOutOfRangeException(nameof(args));
var processor = args.Length > 1 ? int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture) : -1;
if (processor >= 0) ThreadCycles.Pin(processor);
PropModel[] models = [new(7, 20, .1f, 100, 4, 8), new(1, 3, .1f, 100, 4, 8), new(7, 2, .1f, 100, 4, 8)];
PropCellKey[] keys = [new(9, -1, 5), new(-3, 10, 2), new(9, -2, 8), new(9, -1, -6)];
var owner = new PropCellAdmission(new(4, 4, 52001, 52001, 6), 42, 1, models);
owner.Publish(new(new Guid("00000000-0000-0000-0000-000000000042"), 1, 1, 1), keys);
for (var slot = 0; slot < keys.Length; slot++)
{
    var placements = new PropPlacement[13000 + (slot == 0 ? 1 : 0)];
    for (var i = 0; i < placements.Length; i++)
        placements[i] = new((uint)(i * 3), (i + slot) % models.Length,
            new(i % 8, i % 6, i % 4), Quaternion.Identity, 1, uint.MaxValue);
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
        int count = 0;
        for (var warm = 0; warm < 128; warm++) Step(default, out _, out _);
        // Wait-free fixed inputs, no placement work, recording or GPU. Keep GC policy unchanged.
        for (var i = 0; i < samples; i++)
        {
            var eye = new PropPoint((i % 7) * .001, 0, 0);
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var start = Stopwatch.GetTimestamp();
            Step(eye, out var selection, out var read);
            ticks[i] = selection - start;
            readTicks[i] = read - selection;
            allocations[i] = GC.GetAllocatedBytesForCurrentThread() - allocated;
        }
        var bytes = JsonSerializer.SerializeToUtf8Bytes(output[..count]);
        results.Add(new { phase, diagnostic, count, selection = Quantiles(ticks), readReferences = Quantiles(readTicks),
            allocated = allocations.Sum(), nonzeroAllocationWindows = allocations.Count(x => x != 0),
            visibleSha256 = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)) });
        void Step(PropPoint eye, out long selection, out long read)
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
        }
        bool ReadBefore(PropCellAdmission admission, VisibleProp visible, out PropInstanceData data, out PropPoint origin) =>
            readFrame(admission, visible, out data, out origin);
    }
}
Console.WriteLine(JsonSerializer.Serialize(new { runtime = Environment.Version.ToString(), architecture = RuntimeInformation.ProcessArchitecture.ToString(),
    cpuCount = Environment.ProcessorCount, stopwatchFrequency = Stopwatch.Frequency, samples,
    processor,
    instanceBytes = PrivateInstanceBytes(), visibleBytes = Unsafe.SizeOf<VisibleProp>(), results }));
static int PrivateInstanceBytes() => Marshal.SizeOf(typeof(PropCellAdmission).GetNestedType("Instance", BindingFlags.NonPublic)!);
static object Quantiles(long[] data)
{
    Array.Sort(data);
    double At(double percentile) => data[(int)Math.Ceiling(data.Length * percentile) - 1] * 1_000_000d / Stopwatch.Frequency;
    return new { p50Us = At(.50), p95Us = At(.95), p99Us = At(.99) };
}
delegate int Select(PropCellAdmission owner, PropPoint eye, ReadOnlySpan<PropFrustumPlane> frustum, Span<VisibleProp> output);
delegate int Measured(PropCellAdmission owner, PropPoint eye, ReadOnlySpan<PropFrustumPlane> frustum, Span<VisibleProp> output, out double visibility, out double lod);
delegate bool Read(PropCellAdmission owner, VisibleProp visible, out PropInstanceData data, out PropPoint origin);
