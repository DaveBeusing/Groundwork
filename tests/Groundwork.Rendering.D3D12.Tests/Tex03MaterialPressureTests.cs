using System.Numerics;
using Groundwork.Rendering.Materials;
using Groundwork.Rendering.Passes;
using Groundwork.Rendering.Textures;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(true)]
    [DataRow(false)]
    public void CanonicalMaterialDemotionPreservesHeldBindingUnderNativePressure(bool warp)
    {
        const int width = 160, height = 96, rockX = 65, oreX = 115, y = height / 2;
        var fixture = new Int01Textures(256, 9);
        var targets = Targets(fixture.Palette);
        var target = targets.Single(t => t.Slot == new D3D12TextureSlot(Int01Textures.Rock, MaterialTextureSemantic.BaseColor));
        var asset = fixture[target.Reference];
        var identity = new VolumeViewIdentity(1, 1, PlanetLocalFrame.Create(default));
        var view = new D3D12TextureView(new Guid("42e9fb67-6dbb-4437-89eb-70f641c290aa"), identity, 1, 1);
        var region = new RenderMeshRegion([
            new(MappedQuad(-8, 0, 5, -24, Int01Textures.Rock), Vector3.Zero),
            new(MappedQuad(0, 8, 5, -24, Int01Textures.Ore), Vector3.Zero),
        ]);
        Action<GpuDevice>? duringDraw = null;
        var hooks = new GpuRetirementTestHooks(SignalFailure: (device, _) =>
        {
            if (!device.HasTextureCopy)
                duringDraw?.Invoke(device);
            return null;
        });
        var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true, retirementHooks: hooks, region: region);
        D3D12TextureHandoff? stream = null;
        var maps = new Dictionary<D3D12TextureTicket, GpuTerrainMap>();
        ulong sequence = 0;
        using (gpu)
        {
            AssertPlanetAdapter(gpu.Adapter, warp);
            Assert.IsTrue(gpu.DebugLayerEnabled);
            Assert.IsTrue(gpu.DredEnabled);
            Assert.HasCount(8, targets);
            Assert.AreEqual(TextureColorSpace.Srgb, asset.ColorSpace);
            Assert.IsTrue(gpu.TryGetTextureRequirements(asset, 0, out var fine));
            Assert.IsTrue(gpu.TryGetTextureRequirements(asset, 2, out var coarse));
            Assert.IsLessThan(fine.TextureAllocationBytes, coarse.TextureAllocationBytes);
            var physical = targets.ToDictionary(t => t, t =>
            {
                Assert.IsTrue(gpu.TryGetTextureRequirements(fixture[t.Reference], 0, out var requirements));
                return requirements;
            });
            var residentBytes = physical.Values.Sum(p => p.TextureAllocationBytes);
            var sourceLimit = targets.Max(t => fixture[t.Reference].CanonicalBytes.Length);
            var stagingLimit = physical.Values.Max(p => p.StagingAllocationBytes);
            // Actual texture allocations set the cap: another full tier cannot fit,
            // while a smaller tier plus the material constant backing can fit.
            var nativeLimit = residentBytes + fine.TextureAllocationBytes - 1;
            stream = new(new(8, 9, sourceLimit, 1, sourceLimit, stagingLimit, nativeLimit, 9));
            Assert.IsTrue(stream.PublishTerrainAppearance(view, fixture.Palette, targets));
            foreach (var t in targets)
            {
                var cooked = fixture[t.Reference];
                var credit = Credit(cooked, physical[t]);
                Assert.AreEqual(D3D12TextureResult.Accepted, stream.TryRequest(view, t, credit, out var ticket));
                Assert.AreEqual(default, Upload(ticket, t, cooked, physical[t]));
            }
            var original = Capture();
            var initial = Read(original);
            Assert.IsLessThan(1f, initial.DepthAt(rockX, y));
            Assert.IsFalse(initial.ColorAt(rockX, y).SequenceEqual(initial.ColorAt(oreX, y)));
            var before = stream.ReadUsage();
            var materialBytes = before.NativeBytes - residentBytes;
            Assert.IsGreaterThan(0L, materialBytes);
            Assert.IsLessThanOrEqualTo(nativeLimit, before.NativeBytes + coarse.TextureAllocationBytes);
            Assert.AreEqual(new D3D12TextureUsage(0, 0, 0, 8, 0, 0, 0, 0, residentBytes + materialBytes), before);
            Assert.AreEqual(before.NativeBytes, gpu.TextureStatistics.NativeBytes);
            Assert.IsTrue(stream.TryGetResident(view, target.Slot, out var oldTicket));
            var oldMap = maps[oldTicket];
            Assert.AreEqual(RenderResourceFormat.Rgba8UnormSrgb, oldMap.Import.Format);
            var fineCredit = Credit(asset, fine);
            var coarseCredit = Credit(asset, coarse);
            var policy = new D3D12TextureMipPolicy(0, 2, 10, 30);
            var observedHeldDraw = false;
            duringDraw = device =>
            {
                observedHeldDraw = true;
                Assert.IsFalse(device.TryReleaseTexture(oldMap.Identity));
                Assert.IsFalse(device.TrySubmitTexture(asset, identity.RendererEpoch, coarse, out _));
                Assert.AreEqual(D3D12TextureResult.Quota,
                    stream.TryRequestTier(view, target, policy, 40, fineCredit, fineCredit, out _));
                Assert.AreEqual(before, stream.ReadUsage());
                Assert.AreEqual(before.NativeBytes, device.TextureStatistics.NativeBytes);
                Assert.IsTrue(stream.TryGetResident(view, target.Slot, out var retained));
                Assert.AreEqual(oldTicket, retained);
            };
            var held = Read(original);
            duringDraw = null;
            Assert.IsTrue(observedHeldDraw);
            CollectionAssert.AreEqual(initial.ColorAt(rockX, y).ToArray(), held.ColorAt(rockX, y).ToArray());
            CollectionAssert.AreEqual(initial.ColorAt(oreX, y).ToArray(), held.ColorAt(oreX, y).ToArray());

            Assert.AreEqual(D3D12TextureResult.Accepted,
                stream.TryRequestTier(view, target, policy, 40, fineCredit, coarseCredit, out var demotion));
            Assert.AreEqual(new D3D12TextureUsage(1, 1, 1, 9, coarseCredit.SourceBytes, 0,
                coarseCredit.PayloadBytes, coarseCredit.StagingBytes, before.NativeBytes + coarseCredit.NativeBytes), stream.ReadUsage());
            var previous = Upload(demotion, target, asset, coarse);
            Assert.AreEqual(oldTicket, previous);
            var smaller = maps[demotion];
            Assert.AreEqual(oldMap.Target, smaller.Target);
            Assert.AreEqual(oldMap.Import.Format, smaller.Import.Format);
            Assert.AreEqual(oldMap.Import.Width / 4, smaller.Import.Width);
            Assert.AreEqual(oldMap.Import.Height / 4, smaller.Import.Height);
            Assert.AreEqual(new D3D12TextureResidency(2, 2, coarse.TextureAllocationBytes),
                ReadResidency());
            // The retiring charge is derived from the exact predecessor identity,
            // not from a counter whose total also includes current residents.
            Assert.AreEqual(before.NativeBytes + coarse.TextureAllocationBytes, gpu.TextureStatistics.NativeBytes);
            Assert.AreEqual(new D3D12TextureUsage(0, 0, 0, 9, 0, 0, 0, 0,
                before.NativeBytes + coarse.TextureAllocationBytes), stream.ReadUsage());
            Assert.IsTrue(gpu.TryReleaseTexture(oldMap.Identity));
            Assert.IsTrue(stream.Release(previous));
            Assert.IsTrue(maps.Remove(previous));
            var settledBytes = residentBytes - fine.TextureAllocationBytes + coarse.TextureAllocationBytes;
            Assert.AreEqual(settledBytes + materialBytes, gpu.TextureStatistics.NativeBytes);
            Assert.AreEqual(0L, gpu.TextureStatistics.StagingBytes);
            Assert.AreEqual(new D3D12TextureUsage(0, 0, 0, 8, 0, 0, 0, 0,
                settledBytes + materialBytes), stream.ReadUsage());
            var demoted = Read(Capture());
            Assert.AreEqual(initial.DepthAt(rockX, y), demoted.DepthAt(rockX, y));
            CollectionAssert.AreEqual(initial.ColorAt(oreX, y).ToArray(), demoted.ColorAt(oreX, y).ToArray());
            Assert.IsFalse(demoted.ColorAt(rockX, y).SequenceEqual(demoted.ColorAt(oreX, y)));
            Assert.AreEqual((ulong)(physical.Values.Sum(p => (long)p.PayloadBytes) + coarse.PayloadBytes),
                gpu.TextureStatistics.UploadedBytes);
            if (Int01VisualCapture.RequestedDirectory(warp, diagnostics: true) is { } captureDirectory)
                Int01VisualCapture.Write(Path.Combine(captureDirectory, "tex03-material-demotion"), width, height,
                    new
                    {
                        Scenario = "Canonical material mip demotion under texture native cap; no terrain/prop edit pressure",
                        Adapter = gpu.Adapter, target.Reference.AssetId, ColorSpace = asset.ColorSpace.ToString(),
                        Fine = fine, Coarse = coarse, NativeLimit = nativeLimit, MaterialBackingBytes = materialBytes,
                        Before = before, Settled = stream.ReadUsage(), RockPixel = new { X = rockX, Y = y },
                        OrePixel = new { X = oreX, Y = y },
                    }, ("fine", initial), ("held-fine", held), ("demoted", demoted));
            gpu.SelectTerrainMaterials(null, null);
            foreach (var pair in maps)
            {
                Assert.IsTrue(gpu.TryReleaseTexture(pair.Value.Identity));
                Assert.IsTrue(stream.Release(pair.Key));
            }
            Assert.IsNull(gpu.CaptureDred());
        }
        Assert.AreEqual(default(D3D12TextureUsage), stream!.ReadUsage());
        Assert.AreEqual(0L, gpu.TextureStatistics.NativeBytes);
        Assert.AreEqual(0L, gpu.TextureStatistics.StagingBytes);
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);

        static D3D12TextureReservation Credit(CookedTexture texture, GpuTextureRequirements requirements) =>
            new(texture.CanonicalBytes.Length, 0, texture.CanonicalBytes.Length,
                requirements.StagingAllocationBytes, requirements.TextureAllocationBytes);

        D3D12TextureResidency ReadResidency()
        {
            Assert.IsTrue(stream!.TryReadResidency(view, target, out var residency));
            return residency;
        }

        D3D12TextureTicket Upload(D3D12TextureTicket ticket, D3D12TextureTarget t, CookedTexture texture,
            GpuTextureRequirements requirements)
        {
            Assert.AreEqual(D3D12TextureResult.Accepted, stream!.TryComplete(ticket, texture));
            Assert.IsTrue(stream.TryTake(view, out var transfer));
            Assert.AreEqual(ticket, transfer.Ticket);
            Assert.AreEqual(texture.AssetId, transfer.Texture.AssetId);
            Assert.IsTrue(gpu.TrySubmitTexture(transfer.Texture, identity.RendererEpoch, requirements, out var native));
            Assert.IsTrue(stream.MarkCopySubmitted(ticket, requirements));
            Assert.AreEqual(native, GpuTestWait.AwaitTexture(gpu));
            Assert.IsTrue(stream.TryInstall(ticket, view, out var predecessor));
            Assert.IsTrue(gpu.TryGetTerrainMap(t, native, identity.RendererEpoch, out var map));
            maps.Add(ticket, map);
            return predecessor;
        }

        GpuTerrainMaterialSet Capture()
        {
            Span<D3D12TerrainTextureBinding> bindings = new D3D12TerrainTextureBinding[8];
            Assert.IsTrue(stream!.TryCaptureTerrainAppearance(view, bindings, out var palette, out var count));
            Assert.AreSame(fixture.Palette, palette);
            Assert.AreEqual(8, count);
            var selected = new List<GpuTerrainMap>(count);
            foreach (var binding in bindings[..count])
            {
                if (binding.Resident is { } resident)
                    selected.Add(maps[resident]);
                else
                    Assert.Fail("Every canonical material map must remain resident.");
            }
            return new(view, palette!, bindings[..count], selected.ToArray());
        }

        OffscreenFrame Read(GpuTerrainMaterialSet materials)
        {
            var camera = new VolumeCamera(identity, default, -Vector3.UnitZ, Vector3.UnitY,
                .65f, .1f, 100, Vector4.One, Vector4.Zero)
            {
                Sunlight = new(Vector3.Normalize(new(1, 0, 1)), new(2.25f), new(.32f)),
                TerrainShadows = false,
            };
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, ++sequence, out var frame));
            gpu.SelectTerrainMaterials(materials, stream);
            return GpuDevice.RenderOffscreen(gpu, width, height, frame);
        }
    }
}
