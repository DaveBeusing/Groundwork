using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Groundwork.Audio;

namespace Groundwork.Audio.Tests;

[TestClass]
public sealed class SpatialAudioMixerTests
{
    private static PcmClip Tone(int count = 513) => new(Enumerable.Range(0, count).Select(i => (float)Math.Sin(i * 0.17) * 0.1f).ToArray());
    private static SpatialAudioMixer Mixer(int voices = 32, int queue = 256) =>
        new(new AudioMixerOptions(VoiceCapacity: voices, CommandCapacity: queue), new[] { Tone() });

    [TestMethod]
    public void MonoClipOwnsItsSamplesAndRejectsUnboundedOrInvalidContent()
    {
        float[] source = [0.25f];
        var clip = new PcmClip(source);
        source[0] = 1;
        var mixer = new SpatialAudioMixer(new(), new[] { clip });
        Assert.IsTrue(mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 0, false, out var id));
        float[] output = new float[4];
        mixer.Render(output);
        Assert.AreEqual(0.25f * MathF.Sqrt(0.5f), output[0], 0.000001f);
        Assert.AreEqual(output[0], output[1]);
        Assert.AreEqual(0f, output[2]);
        Assert.IsFalse(mixer.IsActive(id));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PcmClip([]));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new PcmClip(new float[PcmClip.MaximumSamples + 1]));
        Assert.ThrowsExactly<ArgumentException>(() => new PcmClip(new float[] { float.NaN }));
        Assert.ThrowsExactly<ArgumentException>(() => new PcmClip(new float[] { 1.01f }));
        Assert.ThrowsExactly<ArgumentException>(() => new SpatialAudioMixer(new(), new[] { new PcmClip(new float[1], 44_100) }));
        var large = new PcmClip(new float[PcmClip.MaximumSamples]);
        Assert.ThrowsExactly<ArgumentException>(() => new SpatialAudioMixer(new(), new[] { large, large, large, large, large }));
    }

    [TestMethod]
    public void SpatialDirectionsListenerRotationAndDistanceHaveExpectedGains()
    {
        var mixer = new SpatialAudioMixer(new(), new[] { new PcmClip(new float[] { 1 }) });
        Assert.IsTrue(mixer.TryPlay(0, Vector3.UnitX, 2, 1, 0, 0, true, out var id));
        float[] output = new float[2];
        mixer.Render(output);
        Assert.AreEqual(0f, output[0]);
        Assert.AreEqual(0.5f, output[1]);
        Assert.IsTrue(mixer.TrySetListener(Vector3.Zero, -Vector3.UnitX * 5));
        mixer.Render(output);
        Assert.AreEqual(0.5f, output[0]);
        Assert.AreEqual(0f, output[1]);
        Assert.IsTrue(mixer.TrySetPosition(id, new Vector3(3, 0, 0)));
        mixer.Render(output);
        Assert.AreEqual(0f, output[0]);
        Assert.AreEqual(0f, output[1]);
        Assert.IsTrue(mixer.IsActive(id));
    }

    [TestMethod]
    public void CommandOrderBusesMuteAndTimelineRemainDeterministic()
    {
        var mixer = new SpatialAudioMixer(new(), new[] { new PcmClip(new float[] { 0.2f, 0.4f, 0.8f }) });
        Assert.IsTrue(mixer.TryPlay(0, Vector3.Zero, 1, 1, 1, 0, false, out var id));
        Assert.IsTrue(mixer.TrySetBusGain(1, 0.5f));
        Assert.IsTrue(mixer.TrySetMasterGain(0.5f));
        Assert.IsTrue(mixer.TrySetMuted(true));
        float[] output = new float[2];
        mixer.Render(output);
        Assert.AreEqual(0f, output[0]);
        Assert.IsTrue(mixer.TrySetMuted(false));
        mixer.Render(output);
        Assert.AreEqual(0.4f * 0.25f * MathF.Sqrt(0.5f), output[0], 0.000001f);
        mixer.Render(output);
        Assert.IsFalse(mixer.IsActive(id));
        mixer.Render(output);
        Assert.AreEqual(0f, output[0]);
    }

    [TestMethod]
    public void OutputSilenceBypassesFullQueueAndKeepsAdvancingVoiceTimelines()
    {
        var mixer = new SpatialAudioMixer(new(CommandCapacity: 4),
            [new PcmClip(new float[] { 0.2f, 0.4f, 0.6f, 0.8f })]);
        float[] output = new float[2];
        Assert.IsTrue(mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 0, true, out var loop));
        mixer.Render(output);
        Assert.IsGreaterThan(0f, output[0]);
        Assert.IsTrue(mixer.TrySetMasterGain(1));
        Assert.IsTrue(mixer.TrySetBusGain(0, 1));
        Assert.IsTrue(mixer.TrySetMuted(false));
        Assert.IsTrue(mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 0, false, out var transient));
        Assert.IsFalse(mixer.TryStop(loop));
        long refusals = mixer.QueueRefusals;
        mixer.SetOutputSilenced(true);
        // No subsequent producer call or queue retry is needed for silence.
        for (int i = 0; i < 4; i++)
        {
            mixer.Render(output);
            Assert.AreEqual(0f, output[0]);
            Assert.AreEqual(0f, output[1]);
        }
        Assert.AreEqual(refusals, mixer.QueueRefusals);
        Assert.IsTrue(mixer.IsActive(loop));
        Assert.IsFalse(mixer.IsActive(transient));
        Assert.AreEqual(2L, mixer.GetStatistics().StartedVoices);
        mixer.SetOutputSilenced(false);
        mixer.Render(output);
        Assert.AreEqual(0.4f * MathF.Sqrt(0.5f), output[0], 0.000001f);
        Assert.AreEqual(output[0], output[1]);
    }

    [TestMethod]
    public void ReleasingSilenceAppliesPrecedingStopBeforeReplacementOnset()
    {
        var mixer = Mixer(queue: 2);
        float[] output = new float[2];
        Assert.IsTrue(mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 0, true, out var previous));
        mixer.Render(output);
        mixer.SetOutputSilenced(true);
        Assert.IsTrue(mixer.TryStop(previous));
        Assert.IsTrue(mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 0, true, out var replacement));
        mixer.SetOutputSilenced(false);
        mixer.Render(output);
        Assert.IsFalse(mixer.IsActive(previous));
        Assert.IsTrue(mixer.IsActive(replacement));
        Assert.AreEqual(1, mixer.GetStatistics().ActiveVoices);
        Assert.AreEqual(2L, mixer.GetStatistics().StartedVoices);
    }

    [TestMethod]
    public void ReleasingOutputSilencePreservesQueuedUserMuteAndGain()
    {
        var mixer = new SpatialAudioMixer(new(), [new PcmClip(new float[] { 0.4f })]);
        float[] output = new float[2];
        Assert.IsTrue(mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 0, true, out _));
        Assert.IsTrue(mixer.TrySetMuted(true));
        mixer.SetOutputSilenced(true);
        mixer.Render(output);
        mixer.SetOutputSilenced(false);
        mixer.Render(output);
        Assert.AreEqual(0f, output[0]);
        Assert.IsTrue(mixer.TrySetMuted(false));
        Assert.IsTrue(mixer.TrySetMasterGain(0));
        mixer.SetOutputSilenced(true);
        mixer.Render(output);
        mixer.SetOutputSilenced(false);
        mixer.Render(output);
        Assert.AreEqual(0f, output[0]);
        Assert.IsTrue(mixer.TrySetMasterGain(0.5f));
        mixer.Render(output);
        Assert.AreEqual(0.2f * MathF.Sqrt(0.5f), output[0], 0.000001f);
    }

    [TestMethod]
    public void AdmissionUsesLowestPriorityThenOldestAndStaleIdsCannotStopReplacement()
    {
        var mixer = Mixer(2);
        float[] output = new float[2];
        Assert.IsTrue(mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 2, true, out var first));
        Assert.IsTrue(mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 3, true, out var second));
        Assert.IsTrue(mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 1, true, out var denied));
        mixer.Render(output);
        Assert.IsFalse(mixer.IsActive(denied));
        Assert.AreEqual(1L, mixer.GetStatistics().RefusedVoices);
        Assert.IsTrue(mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 3, true, out var third));
        Assert.IsTrue(mixer.TryStop(first));
        mixer.Render(output);
        Assert.IsTrue(mixer.IsActive(third));
        Assert.IsTrue(mixer.IsActive(second));
        Assert.AreEqual(first, mixer.GetStatistics().LastEvicted);
        Assert.IsTrue(mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 3, true, out var fourth));
        mixer.Render(output);
        Assert.AreEqual(second, mixer.GetStatistics().LastEvicted);
        Assert.IsTrue(mixer.IsActive(fourth));
        Assert.IsTrue(mixer.TryStop(third));
        mixer.Render(output);
        Assert.IsFalse(mixer.IsActive(third));
        Assert.IsTrue(mixer.IsActive(fourth));
    }

    [TestMethod]
    public void QueueOverflowIsExplicitAndCanBeRetriedWithoutLosingIds()
    {
        var mixer = Mixer(queue: 1);
        Assert.IsTrue(mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 0, true, out var first));
        Assert.IsFalse(mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 0, true, out var dropped));
        Assert.AreEqual(default, dropped);
        Assert.AreEqual(1L, mixer.QueueRefusals);
        mixer.Render(new float[2]);
        Assert.IsTrue(mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 0, true, out var next));
        Assert.AreEqual(first.Value + 1, next.Value);
    }

    [TestMethod]
    public void InvalidCommandsNeverReachRenderAndExtremeFiniteCoordinatesStayFinite()
    {
        var mixer = Mixer();
        Assert.IsFalse(mixer.TryPlay(-1, Vector3.Zero, 1, 1, 0, 0, false, out _));
        Assert.IsFalse(mixer.TryPlay(0, Vector3.Zero, 0, 1, 0, 0, false, out _));
        Assert.IsFalse(mixer.TryPlay(0, Vector3.Zero, 1, float.NaN, 0, 0, false, out _));
        Assert.IsFalse(mixer.TryPlay(0, Vector3.Zero, 1, 1, 4, 0, false, out _));
        Assert.IsFalse(mixer.TrySetListener(Vector3.Zero, Vector3.Zero));
        Assert.IsFalse(mixer.TrySetListener(new Vector3(float.NaN), Vector3.UnitX));
        Assert.IsFalse(mixer.TrySetPosition(default, Vector3.Zero));
        Assert.IsFalse(mixer.TrySetBusGain(-1, 1));
        Assert.IsFalse(mixer.TrySetMasterGain(float.PositiveInfinity));
        Assert.IsFalse(mixer.TryStop(default));
        Assert.IsTrue(mixer.TrySetListener(new Vector3(-float.MaxValue), new Vector3(float.MaxValue)));
        Assert.IsTrue(mixer.TryPlay(0, new Vector3(float.MaxValue), float.MaxValue, 1, 0, 0, true, out _));
        float[] output = new float[512];
        mixer.Render(output);
        Assert.IsTrue(output.All(float.IsFinite));
        Assert.AreEqual(0, output.Count(x => x != 0));
        Assert.ThrowsExactly<ArgumentException>(() => mixer.Render(new float[3]));
        Assert.ThrowsExactly<ArgumentException>(() => mixer.Render(new float[514]));
        Assert.ThrowsExactly<ArgumentOutOfRangeException>(() => new SpatialAudioMixer(new(VoiceCapacity: 0), new[] { Tone() }));
    }

    [TestMethod]
    public void EmptyRenderDoesNotConsumeCommandsAndStopBeforeOnsetIsSilent()
    {
        var mixer = Mixer();
        Assert.IsTrue(mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 0, true, out var id));
        mixer.Render([]);
        Assert.AreEqual(0L, mixer.GetStatistics().StartedVoices);
        Assert.IsTrue(mixer.TryStop(id));
        float[] output = new float[512];
        mixer.Render(output);
        Assert.IsFalse(mixer.IsActive(id));
        Assert.IsTrue(output.All(x => x == 0));
    }

    [TestMethod]
    public void ManyVoicesClampFiniteOutputWithoutChangingAdmission()
    {
        var mixer = new SpatialAudioMixer(new(), new[] { new PcmClip(new float[] { 1 }) });
        for (int i = 0; i < 32; i++)
            Assert.IsTrue(mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 0, true, out _));
        float[] output = new float[512];
        mixer.Render(output);
        Assert.IsTrue(output.All(x => x == 1));
        Assert.AreEqual(32, mixer.GetStatistics().ActiveVoices);
    }

    [TestMethod]
    public void DeviceBufferSplittingAndCommonRebasePreserveThePcmTimeline()
    {
        var first = Mixer();
        var split = Mixer();
        Assert.IsTrue(first.TrySetListener(new Vector3(3, 5, 7), Vector3.UnitX));
        Assert.IsTrue(first.TryPlay(0, new Vector3(11, 5, 7), 100, 1, 0, 0, true, out _));
        Assert.IsTrue(split.TrySetListener(new Vector3(10_003, 10_005, 10_007), Vector3.UnitX));
        Assert.IsTrue(split.TryPlay(0, new Vector3(10_011, 10_005, 10_007), 100, 1, 0, 0, true, out _));
        float[] whole = new float[512], parts = new float[512];
        for (int block = 0; block < 10; block++)
        {
            first.Render(whole);
            for (int start = 0; start < parts.Length; start += 128)
                split.Render(parts.AsSpan(start, 128));
            Assert.IsTrue(MemoryMarshal.AsBytes(whole.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(parts.AsSpan())));
        }
    }

    [TestMethod]
    public void TenThousandPilotBlocksReplayBitExactPcmAndAdmissionChoices()
    {
        var first = Mixer();
        var second = Mixer();
        float[] a = new float[512], b = new float[512];
        for (int block = 0; block < 10_000; block++)
        {
            foreach (SpatialAudioMixer mixer in new[] { first, second })
            {
                Assert.IsTrue(mixer.TrySetListener(new Vector3(block % 11, 0, 0), Vector3.UnitX));
                Assert.IsTrue(mixer.TrySetMuted(block % 127 == 0));
                Assert.IsTrue(mixer.TrySetBusGain(block % 4, (block % 5) * 0.25f));
                Assert.IsTrue(mixer.TryPlay(0, new Vector3(block % 17, 0, block % 7), 100, 0.1f,
                    block % 4, (byte)(block % 5), block % 3 == 0, out _));
            }
            first.Render(a);
            second.Render(b);
            Assert.IsTrue(MemoryMarshal.AsBytes(a.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(b.AsSpan())));
            Assert.AreEqual(first.GetStatistics(), second.GetStatistics());
        }
        Assert.IsGreaterThan(0L, first.GetStatistics().EvictedVoices);
        Assert.IsGreaterThan(0L, first.GetStatistics().RefusedVoices);
    }

    [TestMethod]
    public void WarmedRenderAndCommandIngressAllocateZeroBytes()
    {
        var mixer = Mixer();
        float[] output = new float[512];
        for (int i = 0; i < 32; i++) mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 0, true, out _);
        for (int i = 0; i < 512; i++) { mixer.SetOutputSilenced((i & 1) == 0); mixer.TrySetMuted(false); mixer.Render(output); }
        long start = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10_000; i++)
        {
            mixer.SetOutputSilenced((i & 1) == 0);
            mixer.TrySetListener(Vector3.Zero, Vector3.UnitX);
            mixer.TrySetBusGain(0, 0.5f);
            mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 0, true, out _);
            mixer.Render(output);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - start;
        Assert.AreEqual(0L, allocated);
        Assert.AreEqual(32, mixer.GetStatistics().ActiveVoices);
    }

    [TestMethod]
    public void SpscPublicationSurvivesConcurrentSaturationWithoutLossOrDuplicateAdmission()
    {
        var mixer = Mixer(queue: 8);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        int finished = 0;
        Task producer = Task.Run(() =>
        {
            try
            {
                for (int i = 0; i < 10_000; i++)
                {
                    mixer.SetOutputSilenced((i & 1) == 0);
                    while (!mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 0, true, out _))
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        Thread.Yield();
                    }
                }
            }
            finally { Volatile.Write(ref finished, 1); }
        }, cancellation.Token);
        float[] output = new float[2];
        var clock = Stopwatch.StartNew();
        while (Volatile.Read(ref finished) == 0 && clock.Elapsed < TimeSpan.FromSeconds(15))
            mixer.Render(output);
        Assert.IsTrue(producer.Wait(TimeSpan.FromSeconds(2)), "Producer did not settle.");
        mixer.Render(output);
        var stats = mixer.GetStatistics();
        Assert.AreEqual(10_000L, stats.StartedVoices);
        Assert.AreEqual(9_968L, stats.EvictedVoices);
        Assert.AreEqual(10_000L, stats.LastStarted.Value);
    }
}
