namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public unsafe void AtlasGlobalReservationDefersForeignDeviceUntilLastSharedReaderReleases()
    {
        Assert.AreEqual(0UL, D3D12SharedSkyTable.ReservedBytesForTests);
        var allowProducerCompletion = true;
        using var producer = new AtlasOwner(true, hooks: new GpuRetirementTestHooks(
            CompletedValue: (_, actual) => allowProducerCompletion ? actual : 0,
            RejectRecordedPlan: sequence => sequence == 1));
        using var foreign = new AtlasOwner(false);
        nint firstDevice = (nint)producer.Gpu.Device;
        nint foreignDevice = (nint)foreign.Gpu.Device;
        Assert.AreNotEqual(firstDevice, foreignDevice);

        try
        {
            Assert.AreEqual(GpuFrameSubmitResult.Rejected, producer.Draw(1));
            ulong pendingBytes = D3D12SharedSkyTable.ReservedBytesForTests;
            ulong firstStorage = GpuDevice.SharedAtlasBytesForTests(firstDevice);
            Assert.IsGreaterThan(0UL, firstStorage);
            Assert.IsGreaterThan(firstStorage, pendingBytes);
            Assert.IsLessThanOrEqualTo(D3D12SharedSkyTable.ExplicitByteLimit, pendingBytes);
            Assert.AreEqual(0UL, producer.Gpu.SkySolarTableDrawsForTests);

            ExpectForeignDirect(1);
            Assert.AreEqual(pendingBytes, D3D12SharedSkyTable.ReservedBytesForTests);

            allowProducerCompletion = false;
            Assert.AreEqual(GpuFrameSubmitResult.Submitted, producer.Draw(2));
            ExpectForeignDirect(2);
            Assert.AreEqual(pendingBytes, D3D12SharedSkyTable.ReservedBytesForTests);

            allowProducerCompletion = true;
            producer.Wait();
            ulong producerSequence = 2;
            CompleteAtlasUpload(producer, ref producerSequence);
            Assert.AreEqual(firstStorage, D3D12SharedSkyTable.ReservedBytesForTests);
            ExpectForeignDirect(3);

            using (var sameDeviceReader = new AtlasOwner(true))
            {
                Assert.AreEqual(firstDevice, (nint)sameDeviceReader.Gpu.Device);
                Assert.AreEqual(GpuFrameSubmitResult.Submitted, sameDeviceReader.Draw(1));
                sameDeviceReader.Wait();
                Assert.AreEqual(1UL, sameDeviceReader.Gpu.SkySolarTableDrawsForTests);
                CollectionAssert.AreEqual(producer.Gpu.AtlasResourcesForTests.ToArray(),
                    sameDeviceReader.Gpu.AtlasResourcesForTests.ToArray());
                Assert.IsTrue(sameDeviceReader.Ledger.TryRead(out var reader));
                Assert.AreEqual(0UL, AtlasBytes(reader, D3D12ResourceOwner.Texture));
                Assert.IsTrue(reader.TryGetPass(GpuPassPlan.Sky, out var sky));
                Assert.IsGreaterThanOrEqualTo(5, sky.ResourceUses);

                producer.Dispose();
                Assert.AreEqual(firstStorage, D3D12SharedSkyTable.ReservedBytesForTests);
                ExpectForeignDirect(4);
            }

            Assert.AreEqual(0UL, D3D12SharedSkyTable.ReservedBytesForTests);
            // The same renderer retries on a later frame after pressure ends.
            Assert.AreEqual(GpuFrameSubmitResult.Submitted, foreign.Draw(5));
            ulong foreignPending = D3D12SharedSkyTable.ReservedBytesForTests;
            ulong foreignStorage = GpuDevice.SharedAtlasBytesForTests(foreignDevice);
            Assert.IsGreaterThan(0UL, foreignStorage);
            Assert.IsGreaterThan(foreignStorage, foreignPending);
            Assert.IsLessThanOrEqualTo(D3D12SharedSkyTable.ExplicitByteLimit, foreignPending);
            foreign.Wait();
            ulong sequence = 5;
            CompleteAtlasUpload(foreign, ref sequence);
            Assert.AreEqual(foreignStorage, D3D12SharedSkyTable.ReservedBytesForTests);
            Assert.AreEqual(GpuFrameSubmitResult.Submitted, foreign.Draw(++sequence));
            foreign.Wait();
            Assert.AreEqual(1UL, foreign.Gpu.SkySolarTableDrawsForTests);
            Assert.IsNull(foreign.Gpu.CaptureDred());
            foreign.Dispose();
            Assert.AreEqual(0UL, D3D12SharedSkyTable.ReservedBytesForTests);
            AssertCleanDiagnostics(new(foreign.Gpu.Adapter, foreign.Gpu.DebugLayerEnabled, foreign.Gpu.DredEnabled,
                foreign.Gpu.FinalDebugSummary, null), true);
            Console.WriteLine($"Foreign atlas deferred through {pendingBytes} pending and {firstStorage} resident bytes; new exact device used {foreignPending} pending and {foreignStorage} resident bytes");
        }
        finally
        {
            allowProducerCompletion = true;
        }

        void ExpectForeignDirect(ulong sequence)
        {
            Assert.AreEqual(GpuFrameSubmitResult.Submitted, foreign.Draw(sequence));
            foreign.Wait();
            Assert.AreEqual(0UL, foreign.Gpu.SkySolarTableDrawsForTests);
            Assert.AreEqual((nint)0, foreign.Gpu.AtlasStagingForTests);
            Assert.AreEqual(0UL, GpuDevice.SharedAtlasBytesForTests(foreignDevice));
            Assert.IsTrue(foreign.Ledger.TryRead(out var direct));
            Assert.AreEqual(0UL, AtlasBytes(direct, D3D12ResourceOwner.Texture));
            Assert.AreEqual(0UL, AtlasBytes(direct, D3D12ResourceOwner.TextureStaging));
        }
    }
}
