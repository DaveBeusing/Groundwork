namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public unsafe void AtlasGlobalReservationDefersForeignDeviceUntilLastSharedReaderReleases()
    {
        Assert.AreEqual(0UL, D3D12SharedSkyTable.ReservedBytesForTests);
        ulong foreignRequired;
        using (var probe = new AtlasOwner(false, prefilter: false))
        {
            Assert.AreEqual(GpuFrameSubmitResult.Submitted, probe.Draw(1));
            foreignRequired = D3D12SharedSkyTable.ReservedBytesForTests;
            Assert.IsGreaterThan(0UL, foreignRequired);
            Assert.IsLessThanOrEqualTo(D3D12SharedSkyTable.ExplicitByteLimit, foreignRequired);
        }
        Assert.AreEqual(0UL, D3D12SharedSkyTable.ReservedBytesForTests);
        ulong fixturePressure = 0;
        var allowProducerCompletion = true;
        using var producer = new AtlasOwner(true, hooks: new GpuRetirementTestHooks(
            CompletedValue: (_, actual) => allowProducerCompletion ? actual : 0,
            RejectRecordedPlan: sequence => sequence == 1), prefilter: false);
        using var foreign = new AtlasOwner(false, prefilter: false);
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

            // One measured bundle must fit alone; the resident producer and
            // a second upload cannot fit together under this fixture charge.
            ulong pressure = D3D12SharedSkyTable.ExplicitByteLimit - Math.Max(pendingBytes, foreignRequired);
            Assert.IsGreaterThan(D3D12SharedSkyTable.ExplicitByteLimit, firstStorage + foreignRequired + pressure);
            if (pressure != 0)
            {
                Assert.IsTrue(D3D12SharedSkyTable.TryReserveTransient(pressure));
                fixturePressure = pressure;
            }

            ExpectForeignDirect(1);
            Assert.AreEqual(pendingBytes + fixturePressure, D3D12SharedSkyTable.ReservedBytesForTests);

            allowProducerCompletion = false;
            Assert.AreEqual(GpuFrameSubmitResult.Submitted, producer.Draw(2));
            ExpectForeignDirect(2);
            Assert.AreEqual(pendingBytes + fixturePressure, D3D12SharedSkyTable.ReservedBytesForTests);

            allowProducerCompletion = true;
            producer.Wait();
            ulong producerSequence = 2;
            CompleteAtlasUpload(producer, ref producerSequence);
            Assert.AreEqual(firstStorage + fixturePressure, D3D12SharedSkyTable.ReservedBytesForTests);
            ExpectForeignDirect(3);

            using (var sameDeviceReader = new AtlasOwner(true, prefilter: false))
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
                Assert.AreEqual(firstStorage + fixturePressure, D3D12SharedSkyTable.ReservedBytesForTests);
                ExpectForeignDirect(4);
            }

            Assert.AreEqual(fixturePressure, D3D12SharedSkyTable.ReservedBytesForTests);
            // Releasing the last reader makes room while fixture pressure remains.
            Assert.AreEqual(GpuFrameSubmitResult.Submitted, foreign.Draw(5));
            ulong foreignStorage = GpuDevice.SharedAtlasBytesForTests(foreignDevice);
            Assert.IsGreaterThan(0UL, foreignStorage);
            Assert.IsGreaterThan(foreignStorage, foreignRequired);
            Assert.AreEqual(foreignRequired + fixturePressure, D3D12SharedSkyTable.ReservedBytesForTests);
            Assert.IsLessThanOrEqualTo(D3D12SharedSkyTable.ExplicitByteLimit, D3D12SharedSkyTable.ReservedBytesForTests);
            foreign.Wait();
            ulong sequence = 5;
            CompleteAtlasUpload(foreign, ref sequence);
            Assert.AreEqual(foreignStorage + fixturePressure, D3D12SharedSkyTable.ReservedBytesForTests);
            Assert.AreEqual(GpuFrameSubmitResult.Submitted, foreign.Draw(++sequence));
            foreign.Wait();
            Assert.AreEqual(1UL, foreign.Gpu.SkySolarTableDrawsForTests);
            Assert.IsNull(foreign.Gpu.CaptureDred());
            foreign.Dispose();
            Assert.AreEqual(fixturePressure, D3D12SharedSkyTable.ReservedBytesForTests);
            AssertCleanDiagnostics(new(foreign.Gpu.Adapter, foreign.Gpu.DebugLayerEnabled, foreign.Gpu.DredEnabled,
                foreign.Gpu.FinalDebugSummary, null), true);
            Console.WriteLine($"Foreign atlas deferred through {pendingBytes} pending and {firstStorage} resident bytes with {fixturePressure} fixture bytes; new exact device used {foreignRequired} pending and {foreignStorage} resident bytes");
        }
        finally
        {
            allowProducerCompletion = true;
            if (fixturePressure != 0)
                D3D12SharedSkyTable.ReleaseTransient(fixturePressure);
        }
        Assert.AreEqual(0UL, D3D12SharedSkyTable.ReservedBytesForTests);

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
