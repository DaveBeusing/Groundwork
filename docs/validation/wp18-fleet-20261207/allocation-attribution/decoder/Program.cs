using System.Reflection;
using Microsoft.Diagnostics.Tracing.Parsers.Clr;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Etlx;

if ((args.Length != 3 && (args.Length != 5 || args[3] != "--windows")) || !int.TryParse(args[1], out int pid) || pid <= 0)
{
    Console.Error.WriteLine("WP18AllocationTraceDecoder INPUT.nettrace PID FRESH-output.json [--windows allocation-report-directory]");
    return 2;
}
try { return Decode.Run(args[0], pid, args[2], args.Length == 5 ? args[4] : null); }
catch (Exception error)
{
    Console.Error.WriteLine("BLOCKED: " + error.GetType().Name + ": " + error.Message);
    Console.Error.WriteLine("No successful decode or zero-allocation conclusion is established by this failure.");
    return 1;
}

internal static class Decode
{
    private const long MaxInput = 256L * 1024 * 1024, MaxOutput = 256L * 1024 * 1024, MaxEtlx = 512L * 1024 * 1024;
    private const int MaxEvents = 2_000_000, MaxDepth = 128, MaxNames = 65_536, MaxThreads = 8192, MaxLabel = 16_384;
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly PropertyInfo EventQpc = typeof(TraceEvent).GetProperty("TimeStampQPC", Flags)
        ?? throw new MissingMemberException("TraceEvent.TimeStampQPC metadata unavailable");
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal static int Run(string inputArgument, int targetPid, string outputArgument, string? windowDirectory)
    {
        string input = Path.GetFullPath(inputArgument), output = Path.GetFullPath(outputArgument);
        var info = new FileInfo(input);
        if (!info.Exists || info.Length is <= 0 or > MaxInput) throw new InvalidDataException("Input must be nonempty and <=256MiB.");
        if (!input.EndsWith(".nettrace", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("An EventPipe .nettrace file is required.");
        if (string.Equals(input, output, StringComparison.OrdinalIgnoreCase) || File.Exists(output) || Directory.Exists(output))
            throw new InvalidDataException("Output must be a fresh file, distinct from input.");
        string inputHash = Hash(input);
        var preflight = Preflight(input, targetPid);
        var windows = windowDirectory is null ? null : ReadWindows.Load(windowDirectory, preflight.Frequency, preflight.Start, preflight.End);
        string directory = Path.GetDirectoryName(output)!;
        Directory.CreateDirectory(directory);
        string work = Path.Combine(directory, Path.GetFileName(output) + ".decode-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        string etlx = Path.Combine(work, "trace.etlx"), temporaryOutput = Path.Combine(work, "output.partial.json");
        if (File.Exists(etlx) || File.Exists(temporaryOutput)) throw new IOException("Fresh work files required.");
        int conversionCallbacks = 0;
        long? conversionLost = null;
        bool conversionTruncated = false;
        var options = new TraceLogOptions
        {
            KeepAllEvents = true, MaxEventCount = MaxEvents, LocalSymbolsOnly = true,
            ShouldResolveSymbols = _ => false, ContinueOnError = false,
            OnLostEvents = (truncated, lost, count) =>
            {
                conversionCallbacks++;
                conversionLost = Math.Max(conversionLost ?? 0, lost);
                conversionTruncated |= truncated;
                if (truncated) throw new InvalidDataException("TraceLog conversion truncated the event stream.");
            }
        };
        TraceLog.CreateFromEventPipeDataFile(input, etlx, options);
        if (new FileInfo(etlx).Length > MaxEtlx) throw new InvalidDataException("Converted ETLX exceeds512MiB.");
        using var log = new TraceLog(etlx);
        if (log.EventCount > MaxEvents || log.Truncated) throw new InvalidDataException("ETLX event bound/truncation violation.");
        long? logLoss = TryLoss(log);
        var runtimeCounts = new Dictionary<string, long>(StringComparer.Ordinal);
        var allEventCounts = new Dictionary<string, long>(StringComparer.Ordinal);
        var allTypeCounts = new Dictionary<string, AllocationTypeCount>(StringComparer.Ordinal);
        long emittedAllocations = 0, outsideAllocations = 0, unresolvedTypes = 0, selectedUnresolvedTypes = 0;
        var threadSamples = new Dictionary<int, long>();
        var methodPresence = new Dictionary<int, Dictionary<string, long>>();
        int methodKeys = 0;
        long scanned = 0, targetEvents = 0, allocations = 0, samples = 0, sampleStacksMissing = 0;
        long sampleStacksTruncated = 0, sampleUnresolvedFrames = 0, allocationStacksMissing = 0, allocationStacksTruncated = 0, allocationUnresolvedFrames = 0;
        long first = long.MaxValue, last = long.MinValue;
        using (var bounded = new BoundedWriteStream(temporaryOutput, MaxOutput))
        using (var writer = new Utf8JsonWriter(bounded, new JsonWriterOptions { Indented = false }))
        {
            writer.WriteStartObject();
            Property(writer, "schema", "wp18-allocation-trace-decoder-v1");
            Property(writer, "targetPid", targetPid);
            Property(writer, "input", new { path = input, bytes = info.Length, sha256 = inputHash });
            Property(writer, "decoder", new
            {
                framework = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                assemblySha256 = Hash(Assembly.GetExecutingAssembly().Location),
                traceEventVersion = typeof(TraceEvent).Assembly.GetName().Version?.ToString(),
                traceEventAssemblySha256 = Hash(typeof(TraceEvent).Assembly.Location),
                packagePin = "Microsoft.Diagnostics.Tracing.TraceEvent[4.0.0]"
            });
            Property(writer, "bounds", new { maximumInputBytes = MaxInput, maximumScannedEvents = MaxEvents, maximumStackDepth = MaxDepth, maximumOutputBytes = MaxOutput, maximumEtlxBytes = MaxEtlx });
            Property(writer, "qpcMetadata", new
            {
                frequency = preflight.Frequency, start = preflight.Start, end = preflight.End,
                availability = preflight.Frequency is > 0 && preflight.Start is > 0 && preflight.End >= preflight.Start ? "AVAILABLE_FROM_NAMED_TRACEEVENT_METADATA" : "UNAVAILABLE_OR_INVALID_DO_NOT_INFER_JOIN",
                unit = "RAW_QPC_TICKS_NOT_MILLISECONDS"
            });
            Property(writer, "allocationDetailFilter", windows?.Declaration ?? new { enabled = false, scope = "ALL_TARGET_ALLOCATION_EVENTS", omissionIsNotZeroAllocation = true });
            Property(writer, "bulkTypePreflight", new { definitions = preflight.TypeDefinitions, uniqueKeys = preflight.Types.Count, conflictingNames = preflight.Types.Count(p => p.Value.Conflict), join = "PID-scoped(ClrInstanceID,TypeID); conflicting type names are unavailable, never guessed" });
            writer.WritePropertyName("sampledAllocationEvents"); writer.WriteStartArray();
            foreach (var data in log.Events)
            {
                if (++scanned > MaxEvents) throw new InvalidDataException("More than2M converted events.");
                if (data.ProcessID != targetPid) continue;
                targetEvents++;
                long qpc = RawQpc(data);
                first = Math.Min(first, qpc); last = Math.Max(last, qpc);
                bool runtime = data.ProviderName is "Microsoft-Windows-DotNETRuntime" or "Microsoft-Windows-DotNETRuntimeRundown";
                bool sample = data.ProviderName == "Microsoft-DotNETCore-SampleProfiler";
                Increment(allEventCounts, data.ProviderName + "/" + data.EventName, MaxNames);
                if (runtime) Increment(runtimeCounts, data.ProviderName + "/" + data.EventName, MaxNames);
                bool objectSample = data.ProviderName == "Microsoft-Windows-DotNETRuntime" && (int)data.ID is 20 or 32;
                bool allocation = runtime && (objectSample || data.EventName.Contains("AllocationTick", StringComparison.OrdinalIgnoreCase) || data.EventName.Contains("AllocationSampled", StringComparison.OrdinalIgnoreCase));
                if (allocation)
                {
                    allocations++;
                    bool selected = windows is null || windows.Contains(data.ThreadID, qpc);
                    if (selected) emittedAllocations++; else outsideAllocations++;
                    var stack = Stack(log, data, retainFrames: selected);
                    if (!stack.Available) allocationStacksMissing++;
                    if (stack.Truncated) allocationStacksTruncated++;
                    allocationUnresolvedFrames += stack.UnresolvedFrames;
                    bool tick = data.EventName.Contains("AllocationTick", StringComparison.OrdinalIgnoreCase);
                    object? rawTypeName = Payload(data, "TypeName", tick ? 2 : 0);
                    object? rawTypeId = Payload(data, "TypeID", tick ? 2 : 0);
                    object? rawClr = Payload(data, "ClrInstanceID", tick ? 1 : 0);
                    string? typeName = rawTypeName is string text && !string.IsNullOrEmpty(text) ? text : null;
                    string resolution = typeName is not null ? "INLINE_PAYLOAD" : "UNRESOLVED_TYPE_ID";
                    ulong? typeId = Unsigned(rawTypeId);
                    int? clrId = rawClr is null ? null : Convert.ToInt32(rawClr);
                    if (typeName is null && typeId is { } id && clrId is { } clr && preflight.Types.TryGetValue((clr, id), out var definition))
                    {
                        if (definition.Conflict) resolution = "CONFLICTING_BULK_TYPE_NAMES_UNAVAILABLE";
                        else { typeName = definition.Name; resolution = "BULK_TYPE_PREFLIGHT_CLR_AND_TYPE_ID"; }
                    }
                    if (typeName is null) { unresolvedTypes++; if (selected) selectedUnresolvedTypes++; }
                    string typeKey = (clrId?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown-clr") + ":" +
                        (typeId?.ToString("x", System.Globalization.CultureInfo.InvariantCulture) ?? "unknown-id") + ":" + (typeName ?? "UNRESOLVED");
                    if (!allTypeCounts.TryGetValue(typeKey, out var typeCount))
                    {
                        if (allTypeCounts.Count == MaxNames) throw new InvalidDataException("Allocation type aggregate bound exceeded.");
                        allTypeCounts[typeKey] = typeCount = new(typeName, rawTypeId, rawClr);
                    }
                    typeCount.AllEvents++;
                    if (selected) typeCount.InsideWindows++; else typeCount.OutsideWindows++;
                    if (!stack.Available) typeCount.MissingStacks++;
                    if (selected)
                    {
                        PropertyValue(writer, new
                        {
                            ordinal = scanned, rawQpc = qpc, osThreadId = data.ThreadID,
                            provider = data.ProviderName, eventName = data.EventName, eventId = (int)data.ID, version = data.Version,
                            typeName, rawTypeName, typeResolution = resolution,
                            allocationAmount64 = tick ? Payload(data, "AllocationAmount64", 2) : null,
                            objectSize = Payload(data, "ObjectSize", tick ? 4 : 0),
                            allocationAmount = Payload(data, "AllocationAmount", 0),
                            typeId = rawTypeId, clrInstanceId = rawClr,
                            address = Payload(data, "Address", tick ? 3 : 0),
                            objectCountForTypeSample = objectSample ? Payload(data, "ObjectCountForTypeSample", 0) : null,
                            totalSizeForTypeSample = objectSample ? Payload(data, "TotalSizeForTypeSample", 0) : null,
                            allocationKind = Payload(data, "AllocationKind", 0),
                            sampledEventOnly = true, stack,
                            amountInterpretation = "AllocationAmount64 and TotalSizeForTypeSample/ObjectCountForTypeSample are raw event sample/counter payloads. They are NOT an individual object size or per-frame attribution. ObjectSize is populated only when actually reported; null is unavailable, never zero."
                        });
                        writer.Flush();
                    }
                }
                if (sample)
                {
                    samples++;
                    Increment(threadSamples, data.ThreadID, MaxThreads);
                    var stack = Stack(log, data);
                    if (!stack.Available) sampleStacksMissing++;
                    if (stack.Truncated) sampleStacksTruncated++;
                    sampleUnresolvedFrames += stack.UnresolvedFrames;
                    var seen = new HashSet<string>(StringComparer.Ordinal);
                    foreach (var frame in stack.Frames)
                    {
                        // A managed MethodDef token is explicit evidence; unresolved/native/dynamic frames stay unclassified.
                        if (!frame.ManagedMetadataMethod || frame.MethodName is null || !seen.Add(frame.MethodName)) continue;
                        if (!methodPresence.TryGetValue(data.ThreadID, out var map))
                        {
                            if (methodPresence.Count == MaxThreads) throw new InvalidDataException("Thread summary bound exceeded.");
                            methodPresence[data.ThreadID] = map = new(StringComparer.Ordinal);
                        }
                        if (!map.ContainsKey(frame.MethodName) && ++methodKeys > MaxNames) throw new InvalidDataException("Method summary bound exceeded.");
                        Increment(map, frame.MethodName, MaxNames);
                    }
                }
            }
            writer.WriteEndArray();
            if (targetEvents == 0) throw new InvalidDataException("No target events after conversion.");
            Property(writer, "summary", new
            {
                preflightEvents = preflight.Count, convertedEventsScanned = scanned, targetEvents, sampledAllocationEvents = allocations,
                emittedAllocationDetails = emittedAllocations, allocationEventsOutsideSelectedWindows = outsideAllocations,
                unresolvedTypeIds = unresolvedTypes, selectedUnresolvedTypeIds = selectedUnresolvedTypes,
                wholeTraceAllocationTypeCounts = allTypeCounts, wholeTraceAllEventCounts = allEventCounts,
                firstTargetEventQpc = first, lastTargetEventQpc = last,
                loss = new
                {
                    rawSourceEventsLostReported = preflight.Loss, traceLogEventsLostReported = logLoss,
                    conversionLossCallbacks = conversionCallbacks, conversionEventsLostReported = conversionLost,
                    conversionTruncated,
                    status = preflight.Loss is null || logLoss is null ? "UNAVAILABLE_DO_NOT_ASSUME_ZERO" : preflight.Loss > 0 || logLoss > 0 || conversionLost > 0 ? "REPORTED_LOSS_BLOCKED" : "REPORTED_ZERO_NOT_PROOF_OF_NO_LOSS"
                },
                allocationStacks = new { missing = allocationStacksMissing, truncated = allocationStacksTruncated, unresolvedFrames = allocationUnresolvedFrames },
                sampleProfiler = new
                {
                    samplesObserved = samples, samplesPerOsThread = threadSamples,
                    missingStacks = sampleStacksMissing, truncatedStacks = sampleStacksTruncated, unresolvedFrames = sampleUnresolvedFrames,
                    inclusiveManagedMethodPresencePerOsThread = methodPresence,
                    interpretation = "One count per resolved managed MethodDef name per sampled stack. Presence/inclusive counts ONLY; NOT exact CPU time, scheduling, continuation identity, or exclusive cost. Dynamic/native/unresolved frames do not become zero work."
                },
                runtimeEventCounts = runtimeCounts,
                eventCoverage = "Only enabled providers/events present in this trace are observable. Missing GC/suspend/thread/JIT event categories are UNAVAILABLE, not proven zero."
            });
            Property(writer, "limitations", new[]
            {
                "Absence of sampled allocation ticks or a sampled type/frame NEVER proves zero allocation. Rare allocations can be absent from sampled evidence.",
                "AllocationAmount64 is not per-object/per-method allocation attribution and is not summed into object totals.",
                "Stacks use recorded managed rundown/JIT names; external PDB lookup is disabled. Missing frames, dynamic methods without MethodDef tokens and stack-depth truncation remain explicit.",
                "Synthetic child-process fixture evidence only. No process attach, administrator access, scheduling or native-driver attribution, product qualification or policy change.",
                "Raw QPC values require an independently verified clock-domain join to external phase counters. Optional --windows declares a user-selected QPC/thread filter, not an automatic causal or clock-domain proof. Omitted details remain counted over the whole trace and NEVER establish zero allocation.",
                "Sampled-object IDs20/32 carry ObjectCountForTypeSample and TotalSizeForTypeSample, not ObjectSize. Type IDs are joined only to unambiguous CLR-instance-scoped BulkType names."
            });
            writer.WriteEndObject(); writer.Flush();
        }
        // Re-hash after the two reads. Never publish evidence for an input that changed during decoding.
        if (new FileInfo(input).Length != info.Length || Hash(input) != inputHash) throw new InvalidDataException("Input changed during decoding.");
        File.Move(temporaryOutput, output, overwrite: false);
        Console.WriteLine(output);
        return preflight.Loss is null || logLoss is null || preflight.Loss > 0 || logLoss > 0 || conversionLost > 0 ? 3 : 0;
    }

    private static PreflightResult Preflight(string input, int pid)
    {
        using var source = new EventPipeEventSource(input);
        source.Clr.All += _ => { };
        source.Dynamic.All += _ => { };
        new Microsoft.Diagnostics.Tracing.EventPipe.SampleProfilerTraceEventParser(source).All += _ => { };
        long count = 0, target = 0, definitions = 0;
        var types = new Dictionary<(int Clr, ulong Id), TypeDefinition>();
        source.Clr.TypeBulkType += data =>
        {
            if (data.ProcessID != pid) return;
            for (int i = 0; i < data.Count; i++)
            {
                if (++definitions > 262144) throw new InvalidDataException("BulkType definition bound exceeded.");
                var value = data.Values(i);
                string name = Label(value.TypeName);
                if (string.IsNullOrEmpty(name)) continue;
                var key = ((int)data.ClrInstanceID, (ulong)value.TypeID);
                if (types.TryGetValue(key, out var old)) types[key] = new(old.Name, old.Conflict || old.Name != name);
                else { if (types.Count == MaxNames) throw new InvalidDataException("BulkType key bound exceeded."); types.Add(key, new(name, false)); }
            }
        };
        source.AllEvents += data =>
        {
            if (++count > MaxEvents) throw new InvalidDataException("Input exceeds2M raw events.");
            if (data.ProcessID > 0 && data.ProcessID != pid) throw new InvalidDataException("Foreign PID in single-child trace.");
            if (data.ProcessID == pid) { target++; _ = RawQpc(data); }
        };
        source.Process();
        if (target == 0) throw new InvalidDataException("Target PID not observed.");
        return new(count, TryLoss(source), Header(source, "QPCFreq", false), Header(source, "sessionStartTimeQPC", true), Header(source, "sessionEndTimeQPC", true), definitions, types);
    }

    private static long RawQpc(TraceEvent data)
    {
        if (EventQpc.GetValue(data) is not long qpc || qpc <= 0) throw new InvalidDataException("Missing/nonpositive raw QPC.");
        return qpc;
    }
    private static long? Header(TraceEventSource source, string name, bool field)
    {
        object? value = field ? typeof(TraceEventSource).GetField(name, Flags)?.GetValue(source) : typeof(TraceEventSource).GetProperty(name, Flags)?.GetValue(source);
        return value is long number ? number : null;
    }
    private static long? TryLoss(TraceEventSource source)
    {
        try { return source.EventsLost; } catch (NotSupportedException) { return null; }
    }
    private static object? Payload(TraceEvent data, string name, int minimumVersion)
    {
        if (data.Version < minimumVersion || !data.PayloadNames.Contains(name, StringComparer.Ordinal)) return null;
        try
        {
            object? value = data.PayloadByName(name);
            return value switch
            {
                string text => Label(text), byte or sbyte or short or ushort or int or uint or long or ulong or float or double or bool => value,
                IntPtr pointer => pointer.ToInt64(), UIntPtr pointer => pointer.ToUInt64(),
                Enum enumeration => Convert.ToInt64(enumeration), _ => null
            };
        }
        catch (Exception error) when (error is ArgumentException or IndexOutOfRangeException or NotSupportedException) { return null; }
    }
    private static StackData Stack(TraceLog log, TraceEvent data, bool retainFrames = true)
    {
        var cursor = log.GetCallStackForEvent(data);
        var frames = new List<FrameData>(retainFrames ? Math.Min(cursor?.Depth ?? 0, MaxDepth) : 0);
        bool available = cursor is not null;
        int unresolved = 0, depth = 0;
        while (cursor is not null && depth++ < MaxDepth)
        {
            var address = cursor.CodeAddress;
            string? methodName = string.IsNullOrEmpty(address.FullMethodName) ? null : Label(address.FullMethodName);
            int? token = address.Method?.MethodToken;
            bool managed = token is { } known && (known & unchecked((int)0xff000000)) == 0x06000000;
            if (methodName is null) unresolved++;
            if (retainFrames) frames.Add(new(address.Address, methodName, string.IsNullOrEmpty(address.ModuleName) ? null : Label(address.ModuleName), token, managed));
            cursor = cursor.Caller;
        }
        return new(available, cursor is not null, unresolved, frames);
    }
    private static string Label(string text) => text.Length <= MaxLabel ? text : throw new InvalidDataException("Trace label exceeds16384chars.");
    private static void Increment<T>(Dictionary<T, long> values, T key, int maximum) where T : notnull
    {
        if (!values.TryGetValue(key, out long previous) && values.Count >= maximum) throw new InvalidDataException("Summary key bound exceeded.");
        values[key] = checked(previous + 1);
    }
    private static string Hash(string path) { using var stream = File.OpenRead(path); return Convert.ToHexStringLower(SHA256.HashData(stream)); }
    private static void Property<T>(Utf8JsonWriter writer, string name, T value) { writer.WritePropertyName(name); JsonSerializer.Serialize(writer, value, JsonOptions); }
    private static void PropertyValue<T>(Utf8JsonWriter writer, T value) => JsonSerializer.Serialize(writer, value, JsonOptions);
    private sealed record PreflightResult(long Count, long? Loss, long? Frequency, long? Start, long? End, long TypeDefinitions, Dictionary<(int Clr, ulong Id), TypeDefinition> Types);
    private sealed record TypeDefinition(string Name, bool Conflict);
    private sealed class AllocationTypeCount(string? typeName, object? typeId, object? clrInstanceId)
    {
        public string? TypeName { get; } = typeName;
        public object? TypeId { get; } = typeId;
        public object? ClrInstanceId { get; } = clrInstanceId;
        public long AllEvents { get; set; }
        public long InsideWindows { get; set; }
        public long OutsideWindows { get; set; }
        public long MissingStacks { get; set; }
    }
    private static ulong? Unsigned(object? value) => value switch
    { ulong n => n, long n => unchecked((ulong)n), uint n => n, int n => unchecked((ulong)(long)n), _ => null };
    private sealed record FrameData(ulong Address, string? MethodName, string? ModuleName, int? MethodToken, bool ManagedMetadataMethod);
    private sealed record StackData(bool Available, bool Truncated, int UnresolvedFrames, List<FrameData> Frames);
}

internal sealed class BoundedWriteStream : Stream
{
    private readonly FileStream inner;
    private readonly long maximum;
    internal BoundedWriteStream(string path, long maximumBytes) { inner = new(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read); maximum = maximumBytes; }
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
    public override void Flush() => inner.Flush();
    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (buffer.Length > maximum - inner.Position) throw new InvalidDataException("JSON output exceeds256MiB; no complete report published.");
        inner.Write(buffer);
    }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
}
