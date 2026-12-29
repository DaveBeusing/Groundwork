using System.Runtime.CompilerServices;

namespace Groundwork.Voxels.Tests;

[TestClass]
[DoNotParallelize]
public sealed class VolumePhysicsAllocationTests
{
    private const int Repetitions = 8;
    private const int SpinArm = 0, EnumArm = 1, EnvelopeArm = 2, ClassArm = 3, InterfaceArm = 4, PositiveArm = 5;
    private static readonly string[] ArmNames = ["SpinWait", "Enum.IsDefined<VolumeWorkClass>", "VolumeStreamingLimits.Envelope", "ClassCast", "InterfaceCast", "Positive64ByteArray"];
    private static long sink;

    public TestContext TestContext { get; set; } = null!;

    [TestMethod]
    public void AllocationTestsRunWithoutBackgroundCollections() =>
        Assert.AreEqual(System.Runtime.GCLatencyMode.Batch, System.Runtime.GCSettings.LatencyMode,
            "A background collection distorts GetAllocatedBytesForCurrentThread. See Directory.Build.props.");

    [TestMethod]
    public void EnvelopeValidationPreservesAllFiveClassesAndRejectsEveryOutOfRangeBoundary()
    {
        var envelopes = CreateEnvelopes();
        var limits = CreateLimits(envelopes);
        for (int i = 0; i < envelopes.Length; i++)
            Assert.AreEqual(envelopes[i], limits.Envelope((VolumeWorkClass)i));
        foreach (int value in (int[])[-1, 5, int.MinValue, int.MaxValue])
            Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => limits.Envelope((VolumeWorkClass)value));
    }

    [TestMethod]
    public void WarmedEnvelopeRemainsAllocationFreeAfterCollectionWithIndependentControls()
    {
        // Every report buffer, fixture and cast target exists before warmup or any measured interval.
        var limits = CreateLimits(CreateEnvelopes());
        object castTarget = new DerivedCastTarget();
        var normal = new long[ArmNames.Length][];
        var postCollection = new long[ArmNames.Length][];
        for (int arm = 0; arm < ArmNames.Length; arm++)
        {
            normal[arm] = new long[Repetitions];
            postCollection[arm] = new long[Repetitions];
        }
        _ = GC.GetAllocatedBytesForCurrentThread();
        for (int arm = 0; arm < ArmNames.Length; arm++) Warm(arm, limits, castTarget);
        for (int arm = 0; arm < ArmNames.Length; arm++)
        {
            Warm(arm, limits, castTarget);
            for (int repeat = 0; repeat < Repetitions; repeat++)
                normal[arm][repeat] = Measure(arm, limits, castTarget);
        }
        for (int arm = 0; arm < ArmNames.Length; arm++)
        for (int repeat = 0; repeat < Repetitions; repeat++)
        {
            // Return from no-inline warmup before collection, so its temporary metadata locals cannot stay live.
            Warm(arm, limits, castTarget);
            CollectOutsideMeasurement();
            postCollection[arm][repeat] = Measure(arm, limits, castTarget);
        }

        // Report ALL raw deltas before assertions, including negatives and any failed controls.
        // No Enum metadata or diagnostic-control allocations are deducted from the production Envelope arm.
        for (int arm = 0; arm < ArmNames.Length; arm++)
        {
            TestContext.WriteLine(ArmNames[arm] + ".warmed-no-explicit-GC=" + string.Join(',', normal[arm]));
            TestContext.WriteLine(ArmNames[arm] + ".post-GC=" + string.Join(',', postCollection[arm]));
        }
        TestContext.WriteLine("Runtime=" + System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription +
            "; architecture=" + System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture +
            "; serverGC=" + System.Runtime.GCSettings.IsServerGC + "; repetitions=" + Repetitions);

        for (int repeat = 0; repeat < Repetitions; repeat++)
        {
            Assert.AreEqual(64L, normal[PositiveArm][repeat], "The heap-allocation positive control must remain observable.");
            Assert.AreEqual(64L, postCollection[PositiveArm][repeat], "The post-GC heap-allocation control must remain observable.");
            Assert.AreEqual(0L, normal[SpinArm][repeat], "The warmed no-product-code control must allocate nothing.");
            Assert.AreEqual(0L, postCollection[SpinArm][repeat], "A post-GC no-product-code counter delta requires investigation.");
            Assert.AreEqual(0L, normal[ClassArm][repeat]);
            Assert.AreEqual(0L, postCollection[ClassArm][repeat]);
            Assert.AreEqual(0L, normal[InterfaceArm][repeat]);
            Assert.AreEqual(0L, postCollection[InterfaceArm][repeat]);
            Assert.AreEqual(0L, normal[EnumArm][repeat], "The direct Enum arm must have completed its ordinary warmup.");
            Assert.AreEqual(0L, normal[EnvelopeArm][repeat]);
            // Deliberately fails the old metadata-based implementation if its weak cache is recreated after GC.
            // Direct Enum post-GC behavior is diagnostic evidence, not an exemption or required runtime defect.
            Assert.AreEqual(0L, postCollection[EnvelopeArm][repeat], "A warmed production Envelope lookup must not allocate after GC.");
        }
        GC.KeepAlive(limits);
        GC.KeepAlive(castTarget);
    }

    private static VolumeResources[] CreateEnvelopes() =>
    [
        new(1, 0, 0, 0, 0, 0, 0, 0, 0), new(2, 0, 0, 0, 0, 0, 0, 0, 0), new(3, 0, 0, 0, 0, 0, 0, 0, 0),
        new(4, 0, 0, 0, 0, 0, 0, 0, 0), new(5, 0, 0, 0, 0, 0, 0, 0, 0)
    ];

    private static VolumeStreamingLimits CreateLimits(VolumeResources[] values) =>
        new(new(15, 0, 0, 0, 0, 0, 0, 0, 0), values[0], values[1], values[2], values[3], values[4], 1, 1, 1);

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CollectOutsideMeasurement()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Warm(int arm, VolumeStreamingLimits limits, object castTarget)
    {
        for (int repeat = 0; repeat < 32; repeat++) _ = Measure(arm, limits, castTarget);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long Measure(int arm, VolumeStreamingLimits limits, object castTarget) => arm switch
    {
        SpinArm => MeasureSpin(), EnumArm => MeasureEnum(), EnvelopeArm => MeasureEnvelope(limits),
        ClassArm => MeasureClassCast(castTarget), InterfaceArm => MeasureInterfaceCast(castTarget),
        PositiveArm => MeasurePositive(), _ => throw new ArgumentOutOfRangeException(nameof(arm))
    };

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long MeasureSpin()
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        Thread.SpinWait(1000);
        long after = GC.GetAllocatedBytesForCurrentThread();
        return after - before;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long MeasureEnum()
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool value = Enum.IsDefined(VolumeWorkClass.Baseline);
        long after = GC.GetAllocatedBytesForCurrentThread();
        Volatile.Write(ref sink, value ? 1 : 0);
        return after - before;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long MeasureEnvelope(VolumeStreamingLimits limits)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var value = limits.Envelope(VolumeWorkClass.Baseline);
        long after = GC.GetAllocatedBytesForCurrentThread();
        Volatile.Write(ref sink, value.CpuBytes);
        return after - before;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long MeasureClassCast(object target)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        int value = ((CastTarget)target).Value;
        long after = GC.GetAllocatedBytesForCurrentThread();
        Volatile.Write(ref sink, value);
        return after - before;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long MeasureInterfaceCast(object target)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        int value = ((ICastTarget)target).Value;
        long after = GC.GetAllocatedBytesForCurrentThread();
        Volatile.Write(ref sink, value);
        return after - before;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static long MeasurePositive()
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        byte[] value = AllocatePositive();
        long after = GC.GetAllocatedBytesForCurrentThread();
        GC.KeepAlive(value);
        return after - before;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static byte[] AllocatePositive() => new byte[37]; // 24-byte array header +37 bytes rounded to64 on x64.

    private interface ICastTarget { int Value { get; } }
    private class CastTarget : ICastTarget { public int Value => 7; }
    private sealed class DerivedCastTarget : CastTarget { }
}

