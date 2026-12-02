using System.Diagnostics;
using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpSharesCompressedAtlasAcrossOverlappingQueues() => VerifyCompressedAtlasOverlap(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaSharesCompressedAtlasAcrossOverlappingQueues() => VerifyCompressedAtlasOverlap(false);

    private static unsafe void VerifyCompressedAtlasOverlap(bool warp)
    {
        var allowProducerCompletion = true;
        using var producer = new AtlasOwner(warp, hooks: new GpuRetirementTestHooks(
            CompletedValue: (_, actual) => allowProducerCompletion ? actual : 0,
            RejectRecordedPlan: sequence => sequence == 1));
        using var reader = new AtlasOwner(warp);
        var device = (nint)producer.Gpu.Device;
        try
        {
            Assert.AreEqual(device, (nint)reader.Gpu.Device);
            Assert.AreNotEqual((nint)producer.Gpu.Queue, (nint)reader.Gpu.Queue);
            Assert.AreEqual(GpuFrameSubmitResult.Rejected, producer.Draw(1));
            Assert.AreEqual(0UL, producer.Gpu.SkySolarTableDrawsForTests);
            Assert.AreNotEqual((nint)0, producer.Gpu.AtlasStagingForTests);
            Assert.IsTrue(producer.Gpu.AtlasResourcesForTests.ToArray().All(pointer => pointer != 0));
            var textures = producer.Gpu.AtlasResourcesForTests.ToArray();
            Assert.HasCount(6, textures, "Include the shared RG16F solar-depth texture in custody checks.");
            ulong committed = GpuDevice.SharedAtlasBytesForTests(device);
            Assert.IsGreaterThan(0UL, committed);
            Assert.IsTrue(producer.Ledger.TryRead(out var upload));
            ulong staged = AtlasBytes(upload, D3D12ResourceOwner.TextureStaging);
            Assert.IsGreaterThan(0UL, staged);
            Assert.IsLessThanOrEqualTo(4UL * 1024 * 1024, committed + staged);
            Assert.AreEqual(committed, AtlasBytes(upload, D3D12ResourceOwner.Texture));

            Assert.AreEqual(GpuFrameSubmitResult.Submitted, reader.Draw(1));
            reader.Wait();
            Assert.AreEqual(0UL, reader.Gpu.SkySolarTableDrawsForTests);
            Assert.IsTrue(reader.Gpu.AtlasResourcesForTests.ToArray().All(pointer => pointer == 0));
            allowProducerCompletion = false;
            Assert.AreEqual(GpuFrameSubmitResult.Submitted, producer.Draw(2));
            Assert.AreEqual(GpuFrameSubmitResult.Submitted, reader.Draw(2));
            reader.Wait();
            Assert.AreEqual(0UL, reader.Gpu.SkySolarTableDrawsForTests);
            Assert.AreEqual(committed, GpuDevice.SharedAtlasBytesForTests(device));

            allowProducerCompletion = true;
            producer.Wait();
            ulong readerSequence = 2;
            if (producer.Gpu.AtlasStagingForTests != 0)
            {
                Assert.AreEqual(GpuFrameSubmitResult.Submitted, reader.Draw(++readerSequence));
                reader.Wait();
                Assert.AreEqual(0UL, reader.Gpu.SkySolarTableDrawsForTests);
                Assert.IsTrue(reader.Gpu.AtlasResourcesForTests.ToArray().All(pointer => pointer == 0));
            }
            ulong producerSequence = 2;
            CompleteAtlasUpload(producer, ref producerSequence);
            Assert.AreEqual((nint)0, producer.Gpu.AtlasStagingForTests);
            Assert.AreEqual(GpuFrameSubmitResult.Submitted, reader.Draw(++readerSequence));
            reader.Wait();
            CollectionAssert.AreEqual(textures, reader.Gpu.AtlasResourcesForTests.ToArray());
            Assert.AreEqual((nint)0, reader.Gpu.AtlasStagingForTests);
            Assert.AreEqual(1UL, reader.Gpu.SkySolarTableDrawsForTests);
            Assert.IsTrue(reader.Ledger.TryRead(out var reading));
            ulong readerScratch = AtlasBytes(reading, D3D12ResourceOwner.Texture);
            bool prefilterEnabled = Environment.GetEnvironmentVariable("GROUNDWORK_SKY_ATLAS_PREFILTER") == "1";
            if (prefilterEnabled)
            {
                Assert.IsGreaterThan(0UL, readerScratch, "The reader must allocate the per-owner prefilter.");
                Assert.AreEqual(GpuFrameSubmitResult.Submitted, producer.Draw(++producerSequence));
                producer.Wait();
                Assert.IsTrue(producer.Ledger.TryRead(out var producing));
                ulong producerScratch = AtlasBytes(producing, D3D12ResourceOwner.Texture) - committed;
                ulong readerRate = reader.Gpu.SkyVrsBytesForTests;
                ulong producerRate = producer.Gpu.SkyVrsBytesForTests;
                Assert.IsTrue(readerRate == 0 || producerRate == 0, "Only one renderer may lease the shading-rate image.");
                Assert.IsLessThanOrEqualTo(64UL * 1024, readerRate + producerRate);
                Assert.IsGreaterThan(readerRate, readerScratch);
                Assert.IsGreaterThan(producerRate, producerScratch);
                Assert.AreEqual(readerScratch - readerRate, producerScratch - producerRate);
                ulong conservativePeak = committed + staged + readerScratch + producerScratch;
                Assert.IsLessThanOrEqualTo(4UL * 1024 * 1024, conservativePeak);
                Console.WriteLine($"Explicit conservative peak {conservativePeak} bytes, including both prefilters, full staging and {readerRate + producerRate} rate-image bytes.");
            }
            else
            {
                Assert.AreEqual(0UL, readerScratch);
            }
            Assert.AreEqual(0UL, AtlasBytes(reading, D3D12ResourceOwner.TextureStaging));
            Assert.IsFalse(reading.LedgerHasUnknownSizes || reading.LedgerOverflowed);
            Assert.IsTrue(reading.TryGetPass(GpuPassPlan.Sky, out var sampled));
            Assert.IsGreaterThanOrEqualTo(textures.Length, sampled.ResourceUses);

            producer.Dispose();
            Assert.AreEqual(committed, GpuDevice.SharedAtlasBytesForTests(device));
            Assert.AreEqual(GpuFrameSubmitResult.Submitted, reader.Draw(++readerSequence));
            reader.Wait();
            Assert.AreEqual(2UL, reader.Gpu.SkySolarTableDrawsForTests);
            Assert.IsNull(reader.Gpu.CaptureDred());
            reader.Dispose();
            Assert.AreEqual(0UL, GpuDevice.SharedAtlasBytesForTests(device));
            AssertCleanDiagnostics(new(reader.Gpu.Adapter, reader.Gpu.DebugLayerEnabled, reader.Gpu.DredEnabled,
                reader.Gpu.FinalDebugSummary, null), true);
            Console.WriteLine($"Shared atlas {committed} DEFAULT bytes, {staged} staging bytes, {textures.Length} borrowed resources, {sampled.ResourceUses} sky resource uses");
        }
        finally
        {
            allowProducerCompletion = true;
        }
    }

    [TestMethod]
    public unsafe void WarpSharesCompressedAtlasAcrossConsecutiveDeviceSessionOwners()
    {
        using var session = new D3D12DeviceSession(default, useWarp: true, reuseDirectQueue: true);
        nint device, queue, pipeline;
        ulong bytes;
        nint[] resources;
        using (var first = new AtlasOwner(true, session, prefilter: false))
        {
            device = (nint)first.Gpu.Device;
            queue = (nint)first.Gpu.Queue;
            Assert.AreEqual(GpuFrameSubmitResult.Submitted, first.Draw(1));
            first.Wait();
            ulong sequence = 1;
            CompleteAtlasUpload(first, ref sequence);
            if (first.Gpu.SkySolarTableDrawsForTests == 0)
            {
                Assert.AreEqual(GpuFrameSubmitResult.Submitted, first.Draw(++sequence));
                first.Wait();
            }
            Assert.AreEqual(1UL, first.Gpu.SkySolarTableDrawsForTests);
            resources = first.Gpu.AtlasResourcesForTests.ToArray();
            bytes = session.RetainedSharedSkyBytesForTests;
            pipeline = first.Gpu.AtlasSolarPipelineForTests;
            Assert.AreNotEqual((nint)0, pipeline);
            Assert.IsGreaterThan(0UL, bytes);
            Assert.IsLessThanOrEqualTo(4UL * 1024 * 1024, bytes);
        }
        Assert.AreEqual(bytes, GpuDevice.SharedAtlasBytesForTests(device));
        using (var second = new AtlasOwner(true, session, prefilter: false))
        {
            Assert.AreEqual(device, (nint)second.Gpu.Device);
            Assert.AreEqual(queue, (nint)second.Gpu.Queue);
            Assert.AreEqual(GpuFrameSubmitResult.Submitted, second.Draw(1));
            second.Wait();
            Assert.AreEqual(1UL, second.Gpu.SkySolarTableDrawsForTests);
            CollectionAssert.AreEqual(resources, second.Gpu.AtlasResourcesForTests.ToArray());
            Assert.AreEqual(pipeline, second.Gpu.AtlasSolarPipelineForTests);
            Assert.AreEqual((nint)0, second.Gpu.AtlasStagingForTests);
        }
        Assert.AreEqual(bytes, GpuDevice.SharedAtlasBytesForTests(device));
        session.Dispose();
        Assert.AreEqual(0UL, GpuDevice.SharedAtlasBytesForTests(device));
    }

    private static ulong AtlasBytes(in D3D12ResourceSnapshot snapshot, D3D12ResourceOwner owner)
    {
        var balance = snapshot.GetBalance(owner);
        return balance.LiveBytes + balance.RetainedBytes;
    }

    private static void CompleteAtlasUpload(AtlasOwner owner, ref ulong sequence)
    {
        int copied = 0;
        while (owner.Gpu.AtlasStagingForTests != 0 && copied++ < owner.Gpu.AtlasResourcesForTests.Length)
        {
            Assert.AreEqual(GpuFrameSubmitResult.Submitted, owner.Draw(++sequence));
            owner.Wait();
        }
        Assert.AreEqual((nint)0, owner.Gpu.AtlasStagingForTests);
    }

    private sealed class AtlasOwner : IDisposable
    {
        private readonly GpuTarget _target;
        private bool _disposed;
        internal GpuDevice Gpu { get; }
        internal ResourceDiagnostics Ledger { get; } = new();

        internal AtlasOwner(bool warp, D3D12DeviceSession? session = null, GpuRetirementTestHooks? hooks = null,
            bool? prefilter = null)
        {
            Gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true, session: session,
                retirementHooks: hooks, resourceDiagnostics: Ledger, twilightPreview: true,
                skyLookupPrototype: false, skySolarTable: true, skyAtlasPrefilter: prefilter);
            try
            {
                Gpu.EnableSkyTimingForTests();
                _target = Gpu.CreateSkyTimingTargetForTests(320, 180);
            }
            catch
            {
                Gpu.Dispose();
                throw;
            }
        }

        internal GpuFrameSubmitResult Draw(ulong sequence, Vector3? sunDirection = null)
        {
            var sky = SkyFixture() with
            {
                EyeMeters = new(0, 4097, 0),
                AtmosphereRadiusMeters = 4208,
                RayleighHeightMeters = 40,
                AerosolHeightMeters = 14,
                SunDirection = sunDirection ?? Vector3.Normalize(new(0, -.02f, -1)),
            };
            return Gpu.TryRenderSkyTimingForTests(_target, new RenderFrame(sequence, Vector4.Zero) { Sky = sky });
        }

        internal void Wait()
        {
            var start = Stopwatch.GetTimestamp();
            while (!Gpu.IsIdle)
            {
                Assert.IsFalse(Gpu.IsRemoved);
                Assert.IsLessThan(TimeSpan.FromSeconds(10), Stopwatch.GetElapsedTime(start));
                Thread.Sleep(1);
            }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            if (!Gpu.IsRemoved)
                Wait();
            _target.Dispose();
            Gpu.Dispose();
            _disposed = true;
        }
    }
}
