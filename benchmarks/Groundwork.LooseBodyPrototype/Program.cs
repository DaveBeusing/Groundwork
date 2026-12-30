using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.LooseBodyPrototype;
using Groundwork.Voxels;

// Reject unsupported combinations before any special mode can create output or a host.
FleetReferenceMeshArguments.Validate(args);
// The WP18 contact path (projected unless the variable is 0) applies to every serial FleetHost of this process.
FleetHost.ProjectedContact = Environment.GetEnvironmentVariable("GROUNDWORK_WP18_PROJECTED_CONTACT") != "0";

if (Array.IndexOf(args, "--reference-exact-second-proof") >= 0)
{
    string exactSecondOutput = args is ["--reference-exact-second-proof"]
        ? "artifacts/loose-body-prototype/reference-exact-second-proof/report.json"
        : args is ["--reference-exact-second-proof", "--output", var explicitExactSecondOutput] ? explicitExactSecondOutput
        : throw new ArgumentException("Usage: --reference-exact-second-proof [--output fresh-report.json]; cannot combine modes.");
    if (string.IsNullOrWhiteSpace(exactSecondOutput) || exactSecondOutput.StartsWith("--", StringComparison.Ordinal))
        throw new ArgumentException("Exact second comparison requires a nonempty output path, not another option.");
    Environment.ExitCode = FleetHost.RunReferenceExactSecondProof(exactSecondOutput); return;
}

if (Array.IndexOf(args, "--reference-mesh-hold-proof") >= 0)
{
    string referenceHoldOutput = args is ["--reference-mesh-hold-proof"]
        ? "artifacts/loose-body-prototype/reference-mesh-hold-proof/report.json"
        : args is ["--reference-mesh-hold-proof", "--output", var explicitReferenceHoldOutput] ? explicitReferenceHoldOutput
        : throw new ArgumentException("Usage: --reference-mesh-hold-proof [--output fresh-report.json]; cannot combine modes.");
    if (string.IsNullOrWhiteSpace(referenceHoldOutput) || referenceHoldOutput.StartsWith("--", StringComparison.Ordinal))
        throw new ArgumentException("Reference mesh hold proof requires a nonempty output path, not another option.");
    Environment.ExitCode = FleetHost.RunReferenceMeshHoldProof(referenceHoldOutput); return;
}

if (Array.IndexOf(args, "--terrain-dependency-proof") >= 0)
{
    var dependencyOutput = args is ["--terrain-dependency-proof"]
        ? "artifacts/loose-body-prototype/terrain-dependency/report.json"
        : args is ["--terrain-dependency-proof", "--output", var explicitDependencyOutput] ? explicitDependencyOutput
        : throw new ArgumentException("Usage: --terrain-dependency-proof [--output fresh-report.json]; cannot combine modes.");
    Environment.ExitCode = FleetHost.RunTerrainDependencyProof(dependencyOutput); return;
}
if(args.Length>0 && args[0] is "--batch-proof" or "--batch-control" or "--batch-allocation-positive-control" or "--batch-bootstrap-census" or "--batch-sequence-proof")
{
    string batchOutput=args.Length==1?$"artifacts/loose-body-prototype/{args[0][2..]}/report.json":
        args is [_,"--output",var explicitBatchOutput]?explicitBatchOutput:
        throw new ArgumentException("Batch experiment modes accept only --output fresh-report.json");
    Environment.ExitCode=BatchExperiment.Run(args[0],batchOutput); return;
}
#if WP18_COLLISION_WORK_DIAGNOSTIC
if (Array.IndexOf(args, "--stage-ledger-proof") >= 0)
{
    string stageProofOutput=args is ["--stage-ledger-proof"]
        ? "artifacts/loose-body-prototype/stage-ledger-proof/report.json"
        : args is ["--stage-ledger-proof","--output",var explicitStageProofOutput] ? explicitStageProofOutput
        : throw new ArgumentException("Usage: --stage-ledger-proof [--output fresh-report.json]; cannot combine modes.");
    Environment.ExitCode=CollisionWorkDiagnostic.RunProof(stageProofOutput); return;
}
if (Array.IndexOf(args, "--collision-work-diagnostic") >= 0)
{
    if(args is ["--collision-work-diagnostic"])
    {
        Environment.ExitCode=CollisionWorkDiagnostic.Run("artifacts/loose-body-prototype/collision-work-diagnostic/report.json"); return;
    }
    if(args is ["--collision-work-diagnostic", "--output", var collisionWorkOutput])
    {
        Environment.ExitCode=CollisionWorkDiagnostic.Run(collisionWorkOutput); return;
    }
    throw new ArgumentException("Usage: --collision-work-diagnostic [--output fresh-report.json]; cannot combine with other modes.");
}
#endif
if (Array.IndexOf(args, "--sequence-replay") >= 0)
{
    if (args is ["--sequence-replay"])
    {
        Environment.ExitCode = SequenceReplayQualification.Run("artifacts/loose-body-prototype/sequence-replay/report.json");
        return;
    }
    if (args is ["--sequence-replay", "--output", var sequenceOutput])
    {
        Environment.ExitCode = SequenceReplayQualification.Run(sequenceOutput);
        return;
    }
    throw new ArgumentException("Usage: --sequence-replay [--output fresh-report.json]; cannot combine with other modes.");
}
if (Array.IndexOf(args, "--hold-diagnostic-long") >= 0)
{
    if (args is ["--hold-diagnostic-long"])
    {
        Environment.ExitCode = FleetHost.RunHoldDiagnosticLong("artifacts/loose-body-prototype/hold-diagnostic-long/report.json");
        return;
    }
    if (args is ["--hold-diagnostic-long", "--output", var longHoldOutput])
    {
        Environment.ExitCode = FleetHost.RunHoldDiagnosticLong(longHoldOutput);
        return;
    }
    throw new ArgumentException("Usage: --hold-diagnostic-long [--output fresh-report.json]; cannot combine with other modes.");
}
if (Array.IndexOf(args, "--lifecycle-replay") >= 0)
{
    if (args is ["--lifecycle-replay"])
    {
        Environment.ExitCode = LifecycleQualification.Run("artifacts/loose-body-prototype/lifecycle-replay/report.json");
        return;
    }
    if (args is ["--lifecycle-replay", "--output", var lifecycleOutput])
    {
        Environment.ExitCode = LifecycleQualification.Run(lifecycleOutput);
        return;
    }
    throw new ArgumentException("Usage: --lifecycle-replay [--output fresh-report.json]; cannot combine with other modes.");
}

if (Array.IndexOf(args, "--incomplete-contact-diagnostic") >= 0)
{
    if (args is ["--incomplete-contact-diagnostic"])
    {
        Environment.ExitCode = IncompleteContactDiagnostic.Run("artifacts/loose-body-prototype/incomplete-contact-diagnostic/report.json");
        return;
    }
    if (args is ["--incomplete-contact-diagnostic", "--output", var incompleteOutput])
    {
        Environment.ExitCode = IncompleteContactDiagnostic.Run(incompleteOutput);
        return;
    }
    throw new ArgumentException("Usage: --incomplete-contact-diagnostic [--output fresh-report.json]; cannot combine with other modes.");
}

if (Array.IndexOf(args, "--writer-allocation-controls") >= 0)
{
    if (args is ["--writer-allocation-controls"])
    {
        Environment.ExitCode = WriterAllocationControls.Run("artifacts/loose-body-prototype/writer-allocation-controls/report.json");
        return;
    }
    if (args is ["--writer-allocation-controls", "--output", var writerOutput])
    {
        Environment.ExitCode = WriterAllocationControls.Run(writerOutput);
        return;
    }
    throw new ArgumentException("Usage: --writer-allocation-controls [--output fresh-report.json]; cannot combine with other modes.");
}

if (Array.IndexOf(args, "--region-equality-allocation-controls") >= 0)
{
    if (args is ["--region-equality-allocation-controls", "--case", var regionCase])
    {
        Environment.ExitCode = RegionEqualityAllocationControls.Run(regionCase, $"artifacts/loose-body-prototype/region-equality-allocation-controls/{regionCase}.json");
        return;
    }
    if (args is ["--region-equality-allocation-controls", "--case", var regionOutputCase, "--output", var regionOutput])
    {
        Environment.ExitCode = RegionEqualityAllocationControls.Run(regionOutputCase, regionOutput);
        return;
    }
    throw new ArgumentException("Usage: --region-equality-allocation-controls --case equal|origin-miss|fingerprint-miss [--output fresh-report.json]; cannot combine with other modes.");
}

if (Array.IndexOf(args, "--body-contacts") >= 0)
{
    string bodyContactOutput = args is ["--body-contacts"]
        ? "artifacts/loose-body-prototype/body-contacts/report.json"
        : args is ["--body-contacts", "--output", var explicitBodyContactOutput] ? explicitBodyContactOutput
        : throw new ArgumentException("Usage: --body-contacts [--output fresh-report.json]; cannot combine modes.");
    Environment.ExitCode = BodyContactDiagnostic.Run(bodyContactOutput); return;
}

if (Array.IndexOf(args, "--wake-diagnostic") >= 0)
{
    if (args is ["--wake-diagnostic"])
    {
        Environment.ExitCode = WakeQualification.Run("artifacts/loose-body-prototype/wake-diagnostic/report.json");
        return;
    }
    if (args is ["--wake-diagnostic", "--output", var wakeOutput])
    {
        Environment.ExitCode = WakeQualification.Run(wakeOutput);
        return;
    }
    throw new ArgumentException("Usage: --wake-diagnostic [--output fresh-report.json]; cannot combine with other modes.");
}

bool referenceMesh=false; bool sustainedProfile=false; bool legacyPublication=false; bool withoutCoherentCache=false; string? coldBoundary=null; bool cacheDiagnostic=false; bool captureRuntimeContext=false; bool memoryOverlap=false; bool memoryOverlapNoGc=false; bool allocationNoGc=false; bool profileOnly=false; bool allocationControls=false; bool holdDiagnostic=false; bool verifyOnly=false; bool diagnostic=false; bool allocationDiagnostic=false; bool outputSpecified=false; string output="artifacts/loose-body-prototype/report.json";
for(int i=0;i<args.Length;i++)
{
    if(args[i]=="--reference-mesh") { referenceMesh=true; continue; }
    if(args[i]=="--legacy-publication") { legacyPublication=true; continue; }
    if(args[i]=="--without-coherent-cache") { withoutCoherentCache=true; continue; }
    if(args[i]=="--cold-boundary-controls" && i+1<args.Length) { coldBoundary=args[++i]; continue; }
    if(args[i]=="--cache-diagnostic") { cacheDiagnostic=true; continue; }
    if(args[i]=="--runtime-context") { captureRuntimeContext=true; continue; }
    if(args[i]=="--memory-overlap") { memoryOverlap=true; continue; }
    if(args[i]=="--memory-overlap-no-gc-controls") { memoryOverlapNoGc=true; continue; }
    if(args[i]=="--allocation-no-gc-controls") { allocationNoGc=true; continue; }
    if(args[i]=="--sustained-profile") { profileOnly=true; sustainedProfile=true; continue; }
    if(args[i]=="--profile") { profileOnly=true; continue; }
    if(args[i]=="--allocation-controls") { allocationControls=true; continue; }
    if(args[i]=="--hold-diagnostic") { holdDiagnostic=true; continue; }
    if(args[i]=="--allocation-diagnostic") { allocationDiagnostic=true; continue; }
    if(args[i]=="--diagnostic") { diagnostic=true; continue; }
    if(args[i]=="--verify-only") { verifyOnly=true; continue; }
    if(args[i]=="--output"&&i+1<args.Length) { output=args[++i]; outputSpecified=true; continue; }
    throw new ArgumentException("Usage: Groundwork.LooseBodyPrototype [--verify-only] [--diagnostic] [--allocation-diagnostic] [--hold-diagnostic] [--allocation-controls] [--profile [--without-coherent-cache] [--legacy-publication]] [--sustained-profile] [--allocation-no-gc-controls] [--memory-overlap] [--memory-overlap-no-gc-controls] [--runtime-context] [--cache-diagnostic] [--cold-boundary-controls failure|region] [--output path]");
}
if(legacyPublication && (!profileOnly || coldBoundary is not null || cacheDiagnostic || captureRuntimeContext ||
    memoryOverlap || memoryOverlapNoGc || allocationNoGc || allocationControls || holdDiagnostic || verifyOnly || diagnostic || allocationDiagnostic))
    throw new ArgumentException("Legacy-publication is an allocating A/B control allowed only with profile mode.");
if(withoutCoherentCache && (!profileOnly || coldBoundary is not null || cacheDiagnostic || captureRuntimeContext ||
    memoryOverlap || memoryOverlapNoGc || allocationNoGc || allocationControls || holdDiagnostic || verifyOnly || diagnostic || allocationDiagnostic))
    throw new ArgumentException("Without-coherent-cache is an A/B diagnostic allowed only with profile mode.");
if(cacheDiagnostic)
{
    if(coldBoundary is not null||captureRuntimeContext||memoryOverlap||memoryOverlapNoGc||allocationNoGc||profileOnly||allocationControls||holdDiagnostic||verifyOnly||diagnostic||allocationDiagnostic)
        throw new ArgumentException("Cache diagnostic cannot be combined with other modes.");
    if(!outputSpecified) output="artifacts/loose-body-prototype/cache-diagnostic/report.json";
    Environment.ExitCode=CacheDiagnostic.Run(output);
    return;
}
if(coldBoundary is not null)
{
    if(coldBoundary is not ("failure" or "region") || cacheDiagnostic || memoryOverlap || memoryOverlapNoGc || allocationNoGc || profileOnly || allocationControls || holdDiagnostic || verifyOnly || diagnostic || allocationDiagnostic || captureRuntimeContext)
        throw new ArgumentException("Cold boundary controls require failure or region, without another mode.");
    if(!outputSpecified) output="artifacts/loose-body-prototype/cold-boundary-"+coldBoundary+"/report.json";
    Environment.ExitCode=ColdBoundaryControls.Run(coldBoundary,output);
    return;
}
if(captureRuntimeContext && (!allocationControls && !allocationDiagnostic || profileOnly || verifyOnly || diagnostic || holdDiagnostic || memoryOverlap || memoryOverlapNoGc || allocationNoGc))
    throw new ArgumentException("Runtime context observation requires allocation controls or allocation diagnostic only.");
if(memoryOverlap||memoryOverlapNoGc)
{
    if(memoryOverlap&&memoryOverlapNoGc || profileOnly||verifyOnly||diagnostic||allocationDiagnostic||holdDiagnostic||allocationControls||allocationNoGc) throw new ArgumentException("Memory overlap modes cannot be combined with other modes.");
    if(!outputSpecified) output=memoryOverlapNoGc?"artifacts/loose-body-prototype/memory-overlap-no-gc-controls":"artifacts/loose-body-prototype/memory-overlap";
    Environment.ExitCode=MemoryOverlapDiagnostic.Run(output,memoryOverlapNoGc);
    return;
}
if(allocationNoGc)
{
    if(profileOnly||verifyOnly||diagnostic||allocationDiagnostic||holdDiagnostic||allocationControls) throw new ArgumentException("No-GC controls cannot be combined with other modes.");
    if(!outputSpecified) output="artifacts/loose-body-prototype/allocation-no-gc-controls/report.json";
    AllocationNoGcControl.Run(output);
    return;
}
if(profileOnly)
{
    if(verifyOnly||diagnostic||allocationDiagnostic||holdDiagnostic||allocationControls) throw new ArgumentException("Profile mode cannot be combined with other modes.");
    diagnostic=true;
}
if(allocationControls)
{
    if(verifyOnly||diagnostic||allocationDiagnostic||holdDiagnostic) throw new ArgumentException("Allocation controls cannot be combined with other modes.");
    if(!outputSpecified) output="artifacts/loose-body-prototype/allocation-controls/report.json";
    AllocationControls.Run(output,captureRuntimeContext);
    return;
}
if(holdDiagnostic)
{
    if(verifyOnly||diagnostic||allocationDiagnostic) throw new ArgumentException("Hold diagnostics cannot be combined with other modes.");
    if(!outputSpecified) output="artifacts/loose-body-prototype/hold-diagnostic/report.json";
    FleetHost.RunHoldDiagnostic(output);
    return;
}
if(allocationDiagnostic)
{
    if(verifyOnly||diagnostic) throw new ArgumentException("Allocation diagnostics cannot be combined with verification or timing diagnostics.");
    if(!outputSpecified) output="artifacts/loose-body-prototype/allocation-diagnostic/report.json";
    AllocationDiagnostic.Run(output,captureRuntimeContext);
    return;
}
if(referenceMesh && !verifyOnly) throw new ArgumentException("Reference mesh timing is blocked.");
string directory=Path.GetDirectoryName(Path.GetFullPath(output))!; Directory.CreateDirectory(directory);
int repetitions=diagnostic?1:5, measuredTicks=profileOnly?(sustainedProfile?10000:1024):diagnostic?64:10000, warmupTicks=profileOnly?256:diagnostic?32:256;
var hashOptions=new JsonSerializerOptions { IncludeFields=true };
var verification=new List<object>(); var measurements=new List<object>();
foreach(string scenario in (string[])["mixed-lod-plane","mixed-lod-slope-wall"])
{
    var hashes=new string[2]; int verificationHeld=0; var verificationActiveStatuses=new long[6]; object? geometry=null,contacts=null,memory=null,coherentCacheMetadata=null;
    for(int repeat=0;repeat<2;repeat++)
    {
        Console.Error.WriteLine($"Verifying {scenario} repeat={repeat+1}");
        using var fixture=new FleetHost(scenario,enableCoherentCache:!withoutCoherentCache,enableValuePublication:!legacyPublication,referenceMesh:referenceMesh);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        FleetVerificationHash.Begin(hash);
        for(int tick=0;tick<128;tick++)
        {
            var stats=fixture.Advance(); verificationHeld+=stats.HeldBodies;
            for(int status=0;status<verificationActiveStatuses.Length;status++)
                verificationActiveStatuses[status]+=fixture.ActiveStatusCounts[status];
            FleetVerificationHash.AppendTick(hash,tick,stats,fixture.Snapshot);
        }
        hashes[repeat]=Convert.ToHexStringLower(hash.GetHashAndReset());
        Console.Error.WriteLine($"Verified {scenario} repeat={repeat+1} heldBodyTicksCumulative={verificationHeld}");
        coherentCacheMetadata=fixture.CaptureCoherentCacheMetadata();
        geometry=fixture.GeometryEvidence; contacts=fixture.ContactEvidence;memory=new { admitted=fixture.MemoryEvidence,stable=fixture.ActualMemoryEvidence,validatedSleepingBootstrapTicks=fixture.BootstrapTicks,fixture.QuietSleepersVerified };
    }
    FleetHost.Check(hashes[0]==hashes[1],"Deterministic replay "+scenario);
    verification.Add(new { publicationProfile=legacyPublication?"legacy-immutable-root-control":"core-participant-values-v1",scenario,ticks=128,verificationRepetitions=2,observedActiveBodyTicks=32768,activeEveryTick=128,sleepingEveryTick=1024,minimumSweepsEveryTick=128,
        hashSchema=FleetVerificationHash.Schema,hash=hashes[0],repeatHash=hashes[1],functionalInvariantStatus="PASSED",totalHeldBodyTicks=verificationHeld,
        contactQualification=verificationHeld==0?"PASSED":"NO-GO",
        activeStatusHistogram=verificationActiveStatuses.Select((count,status)=>new {status=((VolumeQueryStatus)status).ToString(),bodyTicks=count}).ToArray(),
        geometry,contacts,memory,coherentCacheMetadata });
    if(verifyOnly) continue;
    int sampleCount=repetitions*measuredTicks;
    var samples=new double[sampleCount]; var prepare=new double[sampleCount]; var sweeps=new int[sampleCount]; var held=new int[sampleCount]; var executed=new int[sampleCount]; var cachedHolds=new int[sampleCount];
    var actualChanges=new int[sampleCount]; var unchangedActive=new int[sampleCount]; var newAdoptions=new int[sampleCount];
    var allocations=new long[repetitions]; var prepareAllocations=new long[repetitions]; var managed=new long[repetitions]; var reserved=new long[repetitions];
    var lastHashes=new string[repetitions]; var perRepetition=new List<object>(); bool timingPassed=true;
    var statuses=new long[6]; var activeStatuses=new long[6];long incrementalCpuWorstCase=0,actualStableIncrementalCpu=0;
    for(int repeat=0;repeat<repetitions;repeat++)
    {
        using var fixture=new FleetHost(scenario,enableCoherentCache:!withoutCoherentCache,enableValuePublication:!legacyPublication,referenceMesh:referenceMesh);
        for(int tick=0;tick<warmupTicks;tick++) fixture.Advance();
        long before=GC.GetAllocatedBytesForCurrentThread();
        for(int tick=0;tick<measuredTicks;tick++)
        {
            long start=Stopwatch.GetTimestamp(); var stats=fixture.Advance();
            int index=repeat*measuredTicks+tick;
            samples[index]=Stopwatch.GetElapsedTime(start).TotalNanoseconds;
            prepare[index]=fixture.PrepareNanoseconds; prepareAllocations[repeat]+=fixture.PrepareAllocatedBytes;
            sweeps[index]=stats.Sweeps; held[index]=stats.HeldBodies; executed[index]=stats.ExecutedSweeps; cachedHolds[index]=stats.CachedHolds;
            actualChanges[index]=fixture.SuccessfulActiveStateChanges; unchangedActive[index]=fixture.SuccessfulActiveUnchanged; newAdoptions[index]=fixture.NewActiveAdoptions;
            for(int status=0;status<statuses.Length;status++) { statuses[status]+=fixture.StatusCounts[status]; activeStatuses[status]+=fixture.ActiveStatusCounts[status]; }
        }
        allocations[repeat]=GC.GetAllocatedBytesForCurrentThread()-before;
        var ordered=samples.AsSpan(repeat*measuredTicks,measuredTicks).ToArray(); Array.Sort(ordered);
        var orderedPrepare=prepare.AsSpan(repeat*measuredTicks,measuredTicks).ToArray(); Array.Sort(orderedPrepare);
        bool pass=Percentile(ordered,.95)<=1000000&&Percentile(ordered,.99)<=2000000;
        timingPassed &= pass;
        perRepetition.Add(new { repetition=repeat+1, fullStepNanoseconds=new {p50=Percentile(ordered,.5),p95=Percentile(ordered,.95),p99=Percentile(ordered,.99),max=ordered[^1]},
            prepareNanoseconds=new {p50=Percentile(orderedPrepare,.5),p95=Percentile(orderedPrepare,.95),p99=Percentile(orderedPrepare,.99),max=orderedPrepare[^1]},timingStatus=pass?"PASSED":"NO-GO",coherentCacheMetadata=fixture.CaptureCoherentCacheMetadata() });
        incrementalCpuWorstCase=fixture.IncrementalCpuWorstCaseBytes;actualStableIncrementalCpu=fixture.ActualStableIncrementalCpuBytes;
        managed[repeat]=GC.GetTotalMemory(false); reserved[repeat]=fixture.Terrain.Statistics.Peak.CpuBytes;
        lastHashes[repeat]=Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(fixture.Snapshot,hashOptions)));
    }
    string name=scenario+"-samples.csv.gz",path=Path.Combine(directory,name);
    using(var file=File.Create(path)) using(var gzip=new GZipStream(file,CompressionLevel.SmallestSize)) using(var writer=new StreamWriter(gzip))
    {
        writer.WriteLine("repetition,tick,totalNanoseconds,physicsPrepareNanoseconds,active,sleeping,logicalSweeps,executedSweeps,cachedHolds,held,successfulActiveStateChanges,unchangedSuccessfulActiveStates,newActiveAdoptions");
        for(int i=0;i<samples.Length;i++) writer.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{i/measuredTicks+1},{i%measuredTicks+warmupTicks},{samples[i]:R},{prepare[i]:R},128,1024,{sweeps[i]},{executed[i]},{cachedHolds[i]},{held[i]},{actualChanges[i]},{unchangedActive[i]},{newAdoptions[i]}"));
    }
    string sha=Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
    Array.Sort(samples);Array.Sort(prepare);
    measurements.Add(new { publicationProfile=legacyPublication?"legacy-immutable-root-control":"core-participant-values-v1",scenario,repetitions,warmupTicks,measuredTicksPerRepetition=measuredTicks,diagnostic,perRepetition,
        activeEveryTick=128,sleepingEveryTick=1024,minimumLogicalSweeps=sweeps.Min(),maximumLogicalSweeps=sweeps.Max(),totalExecutedSweeps=executed.Sum(),totalCachedHolds=cachedHolds.Sum(),
        totalStepNanoseconds=new {p50=Percentile(samples,.5),p95=Percentile(samples,.95),p99=Percentile(samples,.99),max=samples[^1]},
        physicsPrepareNanoseconds=new {p50=Percentile(prepare,.5),p95=Percentile(prepare,.95),p99=Percentile(prepare,.99),max=prepare[^1]},
        callingThreadAllocatedBytes=allocations,physicsPrepareAllocatedBytes=prepareAllocations,
        sampledManagedProcessBytes=managed,quotaChargedTerrainCpuPeakBytes=reserved,finalSnapshotHashes=lastHashes,
        raw=new {file=name,sha256=sha,chronologicalSamples=sampleCount},
        committedSnapshotStatusHistogram=statuses.Select((count,status)=>new {status=((VolumeQueryStatus)status).ToString(),bodyTicks=count}).ToArray(),
        activeCommittedStatusHistogram=activeStatuses.Select((count,status)=>new {status=((VolumeQueryStatus)status).ToString(),bodyTicks=count}).ToArray(),
        heldBodyTicks=held.Sum(),heldBodyTickFraction=held.Sum()/(128d*sampleCount),
        actualSuccessfulActiveStateChanges=actualChanges.Sum(),unchangedSuccessfulActiveStates=unchangedActive.Sum(),newActiveAdoptions=newAdoptions.Sum(),
        minimumActualActiveStateChanges=actualChanges.Min(),
        gates=new {timing=timingPassed?"PASSED":"NO-GO",zeroPhysicsPrepareAllocation=prepareAllocations.All(x=>x==0)?"PASSED":"NO-GO",
            sustainedCountsAndSweepLimit="PASSED",contactQualification=held.All(x=>x==0)&&actualChanges.All(x=>x==128)?"PASSED":"NO-GO",
            stableIncrementalCpu=actualStableIncrementalCpu<=8*1024*1024?"PASSED":"NO-GO",
            allAdmittedGenerationCreditIncrementalCpuReservation=incrementalCpuWorstCase<=8*1024*1024?"PASSED":"NO-GO",unaffectedSleepers="PASSED: validated1024sleeping quiet tick zero sweeps/rechecks",
            terrainRequestsUnchanged="BLOCKED: counter attribution required"},
        fullAcceptance="BLOCKED" });
}
using var process=Process.GetCurrentProcess();process.Refresh();
string? cpuModel=OperatingSystem.IsWindows() ? Microsoft.Win32.Registry.GetValue(
    @"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0","ProcessorNameString",null) as string : null;
string binarySha256=Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(Assembly.GetExecutingAssembly().Location)));
string voxelsBinarySha256=Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(typeof(VolumePhysicsRead).Assembly.Location)));
var report=new { schema="wp18-loose-body-fleet-v1",referenceMesh,verifyOnly,diagnostic,profileOnly,coherentCacheEnabled=!withoutCoherentCache,
    projectedContact=FleetHost.ProjectedContact && !withoutCoherentCache,
    environment=new { os=RuntimeInformation.OSDescription,runtime=RuntimeInformation.FrameworkDescription,architecture=RuntimeInformation.ProcessArchitecture.ToString(),
        processors=Environment.ProcessorCount,cpuModel,binarySha256,voxelsBinarySha256,cpuIdentifier=Environment.GetEnvironmentVariable("PROCESSOR_IDENTIFIER"),queryLimits=VolumeQueryLimits.Default,assembly=Assembly.GetExecutingAssembly().GetName().Version?.ToString(),stopwatchFrequency=Stopwatch.Frequency },
    workload="128 sustained active frictionless spinning spheres +1024 explicit sleepers, real published mixed-LOD terrain. No inter-body contacts. Every tick asserts128 active,1024sleeping,>=128 logical sweeps, exact per-body failed-query retention; executed sweeps and memoized holds are separate; held body ticks remain explicit NO-GO contact evidence. Total includes borrowed physics, Core commit/adoption, snapshot and BeginTick; physicsPrepare is separately observed.",
    verification,measurements,processPeakWorkingSetBytes=process.PeakWorkingSet64,
    limitations="Portable workstation evidence only; no native/GPU/installed or reference qualification. Source/commit and concurrent CPU window must be recorded externally. Cached BudgetExceeded outcomes remain held failures and cannot qualify successful active simulation." };
string json=JsonSerializer.Serialize(report,new JsonSerializerOptions {WriteIndented=true,IncludeFields=true});
File.WriteAllText(output,json);Console.WriteLine(json);
static double Percentile(double[] sorted,double value)=>sorted[(int)Math.Ceiling(value*sorted.Length)-1];
