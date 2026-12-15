using System.Numerics;
using System.Runtime.InteropServices;
using Groundwork.Audio;

namespace Groundwork.Platform.Windows.Tests;

[TestClass]
public sealed class WindowsAudioBufferFillTests
{
    private const int DeviceLost = unchecked((int)0x88890004);

    [TestMethod]
    public void PacketFaultsReturnRawStatusWithoutAllocationAndBalanceEveryAcquisition()
    {
        var mixer = new SpatialAudioMixer(new(), [new PcmClip(new float[] { 0.01f })]);
        for (int i = 0; i < 32; i++)
            Assert.IsTrue(mixer.TryPlay(0, Vector3.Zero, 1, 1, 0, 0, true, out _));
        var cases = new[]
        {
            new Case(512, 0, 0, 0, 0, false, 0, 1, 1, 0),
            new Case(512, 512, 0, 0, 0, false, 0, 0, 0, 0),
            new Case(512, 0, DeviceLost, 0, 0, false, DeviceLost, 0, 0, 0),
            new Case(512, 513, 0, 0, 0, false, WindowsAudioBufferFill.InvalidPacket, 0, 0, 0),
            new Case(512, 0, 0, DeviceLost, 0, false, DeviceLost, 1, 0, 0),
            new Case(512, 0, 0, 0, 0, true, WindowsAudioBufferFill.NullPacket, 1, 1, 2),
            new Case(512, 0, 0, 0, DeviceLost, true, WindowsAudioBufferFill.NullPacket, 1, 1, 2),
            new Case(512, 0, 0, 0, DeviceLost, false, DeviceLost, 1, 1, 0),
            new Case(0, 0, 0, 0, 0, false, WindowsAudioBufferFill.InvalidPacket, 0, 0, 0),
            new Case(16385, 0, 0, 0, 0, false, WindowsAudioBufferFill.InvalidPacket, 0, 0, 0),
        };
        var results = new Measurement[cases.Length];
        var buffers = new Buffer[cases.Length];
        for (int index = 0; index < cases.Length; index++) buffers[index] = new Buffer(cases[index]);
        var calibration = new long[2];
        var allocationSink = new object[1];
        Exception? workerError = null;
        // Match the dedicated production consumer: no test-runner assertions or
        // diagnostic formatting execute on this owner, inside or between windows.
        var worker = new Thread(() =>
        {
            try
            {
                for (int index = 0; index < cases.Length; index++)
                    for (int warm = 0; warm < 128; warm++)
                        _ = WindowsAudioBufferFill.Fill(mixer, buffers[index], cases[index].Capacity);
                _ = GC.GetAllocatedBytesForCurrentThread();
                long empty = GC.GetAllocatedBytesForCurrentThread();
                calibration[0] = GC.GetAllocatedBytesForCurrentThread() - empty;
                long positive = GC.GetAllocatedBytesForCurrentThread();
                allocationSink[0] = new object();
                calibration[1] = GC.GetAllocatedBytesForCurrentThread() - positive;
                for (int index = 0; index < cases.Length; index++)
                {
                    var test = cases[index];
                    var buffer = buffers[index];
                    buffer.ResetCounters();
                    int mismatches = 0;
                    const int repetitions = 1024;
                    long before = GC.GetAllocatedBytesForCurrentThread();
                    for (int i = 0; i < repetitions; i++)
                        if (WindowsAudioBufferFill.Fill(mixer, buffer, test.Capacity) != test.Expected) mismatches++;
                    long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
                    results[index] = new(allocated, mismatches, buffer.Gets, buffer.Releases, buffer.ReleasedFrames, buffer.Flags);
                }
            }
            catch (Exception error) { workerError = error; }
            finally { foreach (var buffer in buffers) buffer.Dispose(); }
        }) { IsBackground = true };
        try { worker.Start(); }
        catch { foreach (var buffer in buffers) buffer.Dispose(); throw; }
        Assert.IsTrue(worker.Join(TimeSpan.FromSeconds(20)), "Packet fixture owner did not settle.");
        Assert.IsNull(workerError);
        Assert.AreEqual(0L, calibration[0], "Empty counter bracket allocated.");
        Assert.IsGreaterThan(0L, calibration[1], "Counter missed an escaped managed allocation.");
        Assert.IsNotNull(allocationSink[0]);
        for (int index = 0; index < cases.Length; index++)
        {
            var test = cases[index];
            var result = results[index];
            Assert.AreEqual(0L, result.Allocated, $"Packet case {test}");
            Assert.AreEqual(0, result.Mismatches);
            Assert.AreEqual(test.Gets * 1024, result.Gets);
            Assert.AreEqual(test.Releases * 1024, result.Releases);
            if (test.Releases != 0)
            {
                Assert.AreEqual(test.Capacity - test.Padding, result.Frames);
                Assert.AreEqual(test.Flags, result.Flags);
            }
        }
    }

    private readonly record struct Measurement(long Allocated, int Mismatches, int Gets, int Releases, uint Frames, uint Flags);

    private readonly record struct Case(uint Capacity, uint Padding, int PaddingStatus, int GetStatus,
        int ReleaseStatus, bool Null, int Expected, int Gets, int Releases, uint Flags);

    private sealed class Buffer : IWindowsAudioBuffer, IDisposable
    {
        private readonly Case test;
        private readonly GCHandle pin;
        private readonly nint pointer;
        internal int Gets, Releases;
        internal uint ReleasedFrames, Flags;
        internal Buffer(Case test)
        {
            this.test = test;
            pin = GCHandle.Alloc(new float[1024], GCHandleType.Pinned);
            pointer = pin.AddrOfPinnedObject();
        }
        public int GetPadding(out uint padding) { padding = test.Padding; return test.PaddingStatus; }
        public int GetBuffer(uint frames, out nint data)
        {
            Gets++;
            data = test.Null ? 0 : pointer;
            return test.GetStatus;
        }
        public int ReleaseBuffer(uint frames, uint flags)
        {
            Releases++; ReleasedFrames = frames; Flags = flags;
            return test.ReleaseStatus;
        }
        internal void ResetCounters() { Gets = Releases = 0; ReleasedFrames = Flags = 0; }
        public void Dispose() => pin.Free();
    }
}
