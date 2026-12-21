using System.Globalization;
using System.Numerics;
using Groundwork.Audio;

namespace Groundwork.Platform.Windows.Tests;

// Needs a real default endpoint. The class name stays outside the CI "WindowsAudio" filter.
[TestClass]
public sealed class AudioDeviceSmokeTests
{
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void DefaultEndpointReportsTimingWithAndWithoutMultimediaPriorityUnderLoad()
    {
        using var stop = new CancellationTokenSource();
        var load = new Thread[Environment.ProcessorCount];
        for (int i = 0; i < load.Length; i++)
        {
            load[i] = new Thread(() => { while (!stop.IsCancellationRequested) Thread.SpinWait(64); }) { IsBackground = true };
            load[i].Start();
        }
        try
        {
            for (int pair = 0; pair < 3; pair++)
            {
                // Alternate the order so a drifting system load does not favor one arm.
                Measure(multimedia: pair % 2 != 0);
                Measure(multimedia: pair % 2 == 0);
            }
        }
        finally
        {
            stop.Cancel();
            foreach (var thread in load) thread.Join();
        }
    }

    private static void Measure(bool multimedia)
    {
        // Silent full-capacity voices: the mixer does its complete work without audible output.
        var mixer = new SpatialAudioMixer(new(), [new PcmClip(new float[48_000])]);
        for (int i = 0; i < mixer.Options.VoiceCapacity; i++)
            Assert.IsTrue(mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 0, true, out _));
        var output = new WindowsAudioOutput(mixer, () => new WindowsAudioDevice(mixer.Options.SampleRate),
            priority: multimedia ? new WindowsAudioThreadPriority() : null);
        try
        {
            if (!SpinWait.SpinUntil(() => output.State == WindowsAudioOutputState.Running, 5000))
                Assert.Inconclusive($"No usable audio endpoint (0x{output.LastError:X8}).");
            Thread.Sleep(TimeSpan.FromSeconds(10));
            Assert.AreEqual(WindowsAudioOutputState.Running, output.State);
        }
        finally { output.Dispose(); }
        var timing = output.Timing!.Value;
        Assert.IsGreaterThan(0L, timing.Callbacks);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"requested={(multimedia ? "mmcss" : "ordinary")} {timing} fillP99PercentOfPeriod={100 * timing.FillP99 / timing.PeriodMicroseconds:F2}"));
    }
}
