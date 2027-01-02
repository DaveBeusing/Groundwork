using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Groundwork.Rendering.Assets;
using Groundwork.Rendering.Materials;
using Groundwork.Rendering.Textures;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpPropAuthoredUvsSelectLodsAndSurviveRotationAndRebase() => VerifyPropUvs(true);
    [TestMethod]
    public void WarpPropMaterialReplacementRetainsSubmittedTextureUntilFence() => VerifyPropMaterialFence(true);
    [TestMethod]
    public void WarpPropMaterialMapsAndFullWidthKeysReachPixels() => VerifyPropMaterialMaps(true);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void HardwarePropAuthoredUvsSelectLodsAndSurviveRotationAndRebase() => VerifyPropUvs(false);
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void HardwarePropMaterialReplacementRetainsSubmittedTextureUntilFence() => VerifyPropMaterialFence(false);
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void HardwarePropMaterialMapsAndFullWidthKeysReachPixels() => VerifyPropMaterialMaps(false);

    private static void VerifyPropUvs(bool warp)
    {
        byte[]? control = null;
        foreach (var rotation in new[] { Quaternion.Identity, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI) })
        {
            using var f = new PropUvFixture(warp, rotation: rotation);
            var legacy = f.Draw(null);
            var texture = PropUvTexture(MaterialTextureSemantic.BaseColor, [255, 0, 0, 255], [0, 0, 255, 255]);
            var target = f.Publish(new(Vector3.One, 0, .8f, 1, Vector3.Zero, 1,
                new(baseColor: new(MaterialTextureSemantic.BaseColor, texture.AssetId))));
            var pending = f.Draw(f.Capture());
            Assert.IsFalse(legacy.ColorAt(32, 32).SequenceEqual(pending.ColorAt(32, 32)));
            f.Upload(target[0], texture);
            var cut = f.Capture();
            var near = f.Draw(cut);
            Assert.IsLessThan(1f, near.DepthAt(32, 32));
            Assert.IsGreaterThan(near.ColorAt(32, 32)[2] + 8, (int)near.ColorAt(32, 32)[0]);
            Assert.AreEqual(legacy.DepthAt(32, 32), near.DepthAt(32, 32));
            var rebased = f.Draw(cut, originX: 8);
            AssertPropUvSamePixels(near, rebased);
            var far = f.Draw(cut, eyeZ: 22);
            var variant = rotation == Quaternion.Identity ? "identity" : "rotated";
            SavePropUvArtifact(near, $"{(warp ? "warp" : "hardware")}-near-{variant}");
            SavePropUvArtifact(far, $"{(warp ? "warp" : "hardware")}-far-{variant}");
            Assert.IsLessThan(1f, far.DepthAt(32, 32));
            Assert.IsGreaterThan(far.ColorAt(32, 32)[0] + 8, (int)far.ColorAt(32, 32)[2]);
            if (control is not null) CollectionAssert.AreEqual(control, near.ColorAt(32, 32).ToArray());
            control = near.ColorAt(32, 32).ToArray();
            var optedOut = f.Draw(null);
            AssertPropUvSamePixels(legacy, optedOut);
        }
    }

    private static void VerifyPropMaterialFence(bool warp)
    {
        using var f = new PropUvFixture(warp);
        var red = PropUvTexture(MaterialTextureSemantic.BaseColor, [255, 0, 0, 255]);
        var target = f.Publish(new(Vector3.One, 0, .8f, 1, Vector3.Zero, 1,
            new(baseColor: new(MaterialTextureSemantic.BaseColor, red.AssetId))))[0];
        f.Upload(target, red);
        var old = f.Capture();
        var before = f.Draw(old);
        var oldMap = f.Textures.Single();
        var blue = PropUvTexture(MaterialTextureSemantic.BaseColor, [0, 0, 255, 255]);
        target = f.Publish(new(Vector3.One, 0, .8f, 1, Vector3.Zero, 1,
            new(baseColor: new(MaterialTextureSemantic.BaseColor, blue.AssetId))))[0];
        Assert.AreEqual(oldMap.Key, f.Upload(target, blue));
        var next = f.Capture();
        var called = false;
        f.DuringSignal = device =>
        {
            called = true;
            Assert.IsFalse(device.TryReleaseTexture(oldMap.Value.Identity));
            device.SelectTerrainMaterials(next, f.Stream);
        };
        var submitted = f.Draw(old);
        Assert.IsTrue(called);
        AssertPropUvSamePixels(before, submitted);
        Assert.IsTrue(f.Gpu.TryReleaseTexture(oldMap.Value.Identity));
        Assert.IsTrue(f.Stream.Release(oldMap.Key));
        Assert.IsTrue(f.Textures.Remove(oldMap.Key));
        var after = f.Draw(next);
        Assert.AreEqual(before.DepthAt(32, 32), after.DepthAt(32, 32));
        Assert.IsGreaterThan(before.ColorAt(32, 32)[2] + 8, (int)before.ColorAt(32, 32)[0]);
        Assert.IsGreaterThan(after.ColorAt(32, 32)[0] + 8, (int)after.ColorAt(32, 32)[2]);
    }

    private static void VerifyPropMaterialMaps(bool warp)
    {
        foreach (var key in new uint[] { 0, 65_537, uint.MaxValue })
        {
            OffscreenFrame? normalControl = null;
            using (var f = new PropUvFixture(warp, key: key))
            {
                var numeric = f.Publish(new(new(.4f, .25f, .1f), .2f, .7f, .8f, new(.1f, .05f, .02f), 1));
                Assert.HasCount(0, numeric);
                var reference = f.Draw(f.Capture());
                Assert.IsLessThan(1f, reference.DepthAt(32, 32));
                foreach (var semantic in Enum.GetValues<MaterialTextureSemantic>())
                {
                    byte[] color = semantic switch
                    {
                        MaterialTextureSemantic.BaseColor => [80, 140, 220, 255],
                        MaterialTextureSemantic.Normal => [128, 230, 200, 255],
                        MaterialTextureSemantic.Emissive => [190, 80, 30, 255],
                        _ => [32, 32, 32, 255],
                    };
                    var texture = PropUvTexture(semantic, color);
                    var map = new MaterialTextureReference(semantic, texture.AssetId);
                    var maps = new MaterialTextureSet(
                        baseColor: semantic == MaterialTextureSemantic.BaseColor ? map : null,
                        emissive: semantic == MaterialTextureSemantic.Emissive ? map : null,
                        roughness: semantic == MaterialTextureSemantic.Roughness ? map : null,
                        metallic: semantic == MaterialTextureSemantic.Metallic ? map : null,
                        ambientOcclusion: semantic == MaterialTextureSemantic.AmbientOcclusion ? map : null,
                        normal: semantic == MaterialTextureSemantic.Normal ? map : null);
                    var descriptor = new PbrMaterialDescriptor(new(.4f, .25f, .1f), .2f, .7f, .8f, new(.1f, .05f, .02f), 1, maps);
                    var targets = f.Publish(descriptor);
                    var pending = f.Draw(f.Capture());
                    CollectionAssert.AreEqual(reference.ColorAt(32, 32).ToArray(), pending.ColorAt(32, 32).ToArray());
                    f.Upload(targets[0], texture);
                    var loaded = f.Draw(f.Capture());
                    Assert.AreEqual(reference.DepthAt(32, 32), loaded.DepthAt(32, 32));
                    Assert.IsFalse(reference.ColorAt(32, 32).SequenceEqual(loaded.ColorAt(32, 32)), $"{key}: {semantic} reaches shaded pixels");
                    if (semantic == MaterialTextureSemantic.Normal)
                    {
                        normalControl = loaded;
                        SavePropUvArtifact(loaded, $"{(warp ? "warp" : "hardware")}-normal-positive-{key}");
                    }
                }
                // A mid-gray sRGB map must match its linear numeric input, including direct BRDF lighting.
                var linearGray = MathF.Pow((128f / 255f + .055f) / 1.055f, 2.4f);
                f.Publish(new(new(linearGray), .2f, .7f, .8f, Vector3.Zero, 1));
                var linearControl = f.Draw(f.Capture());
                var gray = PropUvTexture(MaterialTextureSemantic.BaseColor, [128, 128, 128, 255]);
                var grayTarget = f.Publish(new(Vector3.One, .2f, .7f, .8f, Vector3.Zero, 1,
                    new(baseColor: new(MaterialTextureSemantic.BaseColor, gray.AssetId))));
                f.Upload(grayTarget[0], gray);
                var decoded = f.Draw(f.Capture());
                Assert.AreEqual(linearControl.DepthAt(32, 32), decoded.DepthAt(32, 32));
                for (var channel = 0; channel < 3; channel++)
                    Assert.AreEqual((int)linearControl.ColorAt(32, 32)[channel], (int)decoded.ColorAt(32, 32)[channel], 1, "sRGB decoding agrees with linear scalar input.");
            }
            // Dispose the first device before creating the comparison: live-object reporting is process-wide.
            using (var negative = new PropUvFixture(warp, key: key, handedness: -1))
            {
                var texture = PropUvTexture(MaterialTextureSemantic.Normal, [128, 230, 200, 255]);
                var descriptor = new PbrMaterialDescriptor(new(.4f, .25f, .1f), .2f, .7f, .8f,
                    new(.1f, .05f, .02f), 1, new(normal: new(MaterialTextureSemantic.Normal, texture.AssetId)));
                var targets = negative.Publish(descriptor);
                negative.Upload(targets[0], texture);
                var flipped = negative.Draw(negative.Capture());
                Assert.IsNotNull(normalControl);
                Assert.AreEqual(normalControl.DepthAt(32, 32), flipped.DepthAt(32, 32));
                Assert.IsFalse(normalControl.ColorAt(32, 32).SequenceEqual(flipped.ColorAt(32, 32)), "Only tangent handedness changes under a green normal map.");
                SavePropUvArtifact(flipped, $"{(warp ? "warp" : "hardware")}-normal-negative-{key}");
            }
        }
        VerifyAbsentPropMaterial(warp);
    }

    private static void VerifyAbsentPropMaterial(bool warp)
    {
        using var f = new PropUvFixture(warp, key: 65_537);
        var texture = PropUvTexture(MaterialTextureSemantic.BaseColor, [0, 255, 0, 255]);
        var targets = f.Publish(new(Vector3.One, 0, .8f, 1, Vector3.Zero, 1,
            new(baseColor: new(MaterialTextureSemantic.BaseColor, texture.AssetId))), paletteKey: 0);
        var pending = f.Draw(f.Capture());
        f.Upload(targets[0], texture);
        var resident = f.Draw(f.Capture());
        Assert.IsLessThan(1f, resident.DepthAt(32, 32));
        AssertPropUvSamePixels(pending, resident);
        Assert.IsGreaterThan(resident.ColorAt(32, 32)[1] + 8, (int)resident.ColorAt(32, 32)[0]);
        Assert.IsGreaterThan(resident.ColorAt(32, 32)[1] + 8, (int)resident.ColorAt(32, 32)[2]);
    }

    private static void SavePropUvArtifact(OffscreenFrame image, string name)
    {
        var directory = Environment.GetEnvironmentVariable("GROUNDWORK_PROP_UV_ARTIFACTS");
        if (string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        using var writer = new BinaryWriter(File.Create(Path.Combine(directory, name + ".bmp")));
        const int payloadBytes = 64 * 64 * 3;
        writer.Write((byte)'B'); writer.Write((byte)'M');
        writer.Write(54 + payloadBytes); writer.Write(0); writer.Write(54);
        writer.Write(40); writer.Write(64); writer.Write(-64);
        writer.Write((ushort)1); writer.Write((ushort)24);
        writer.Write(0); writer.Write(payloadBytes); writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
        for (var y = 0; y < 64; y++)
        for (var x = 0; x < 64; x++)
        {
            var rgba = image.ColorAt(x, y);
            writer.Write(rgba[2]); writer.Write(rgba[1]); writer.Write(rgba[0]);
        }
    }

    private static void AssertPropUvSamePixels(OffscreenFrame first, OffscreenFrame second)
    {
        for (var y = 0; y < first.Height; y++)
        for (var x = 0; x < first.Width; x++)
        {
            Assert.AreEqual(first.DepthAt(x, y), second.DepthAt(x, y));
            Assert.IsTrue(first.ColorAt(x, y).SequenceEqual(second.ColorAt(x, y)), $"Pixel {x},{y}");
        }
    }

    private static CookedTexture PropUvTexture(MaterialTextureSemantic semantic, byte[] left, byte[]? right = null)
    {
        var source = new byte[18 + 16];
        source[2] = 2; source[12] = source[14] = 2; source[16] = 32; source[17] = 0x28;
        for (var i = 0; i < 4; i++)
        {
            var rgba = (i & 1) == 0 ? left : right ?? left;
            source[18 + i * 4] = rgba[2]; source[19 + i * 4] = rgba[1];
            source[20 + i * 4] = rgba[0]; source[21 + i * 4] = rgba[3];
        }
        var srgb = semantic is MaterialTextureSemantic.BaseColor or MaterialTextureSemantic.Emissive;
        Assert.AreEqual(TextureCookError.None, TextureCooker.CookTga32(source,
            new(srgb ? TextureColorSpace.Srgb : TextureColorSpace.Linear,
                semantic == MaterialTextureSemantic.Normal ? TextureSemantic.Normal : srgb ? TextureSemantic.Color : TextureSemantic.Data, 1),
            new(34, 16, 1024, 2, 1), out var texture));
        return texture!;
    }

    private sealed class PropUvFixture : IDisposable
    {
        internal readonly GpuDevice Gpu;
        internal readonly D3D12PropCells Props;
        internal readonly D3D12TextureHandoff Stream = new(new(16, 16, 16_384, 16_384, 16_384, 2 * 1024 * 1024, 4 * 1024 * 1024, 16));
        internal readonly Dictionary<D3D12TextureTicket, GpuTerrainMap> Textures = new();
        internal Action<GpuDevice>? DuringSignal;
        private readonly VolumeViewIdentity _identity = new(1, 1, PlanetLocalFrame.Create(default));
        private readonly D3D12TextureView _view;
        private readonly uint _key;
        private readonly bool _debug;
        private bool _leavesObjects;
        private ulong _revision, _sequence;
        internal PropUvFixture(bool warp, uint key = 65_537, Quaternion? rotation = null, float handedness = 1, bool alphaMaskRequired = false, bool varyingMaskUvs = false, bool followingOpaque = false, bool includeLeadingMask = true, bool propMipTailPreview = false, float mipUvScale = 1, bool foregroundReference = false, bool transparent = false, GpuRetirementTestHooks? hooks = null, D3D12SceneColorOutput? sceneColorOutput = null, D3D12PropFade fade = default, RenderMeshRegion? terrain = null, bool castsShadow = false, Func<Guid, D3D12PropCells>? cells = null, bool debug = true, D3D12DeviceSession? session = null, D3D12PipelineTrace? trace = null, bool volumeForeground = false, GroundTextureSet? groundTextures = null)
        {
            _key = key;
            _view = new(Guid.NewGuid(), _identity, 1, 1);
            _debug = debug;
            if (cells is not null)
            {
                Props = cells(_view.World);
                Gpu = new(warp, enableDebugLayer: debug, enableDred: debug, region: terrain, retirementHooks: hooks, groundTextures: groundTextures,
                    twilightPreview: volumeForeground ? true : null, opticalPreview: volumeForeground ? true : null,
                    sceneColorOutput: sceneColorOutput, session: session, pipelineTrace: trace, volumeForegroundOpticalPreview: volumeForeground);
                Gpu.PropStream = Props;
                return;
            }
            var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)], [0, 1, 2, 0, 2, 3],
                [0xff808080, 0xff808080, 0xff808080, 0xff808080]);
            var firstAsset = new D3D12PropAsset(new(1, key, 2, 40, 20, 24), mesh, mesh)
            {
                AlphaMaskRequired = alphaMaskRequired,
                Transparent = transparent,
                CastsShadow = castsShadow,
                NearAttributes = transparent ? null : varyingMaskUvs ? PropMaskAttributes(false, mipUvScale) : PropUvAttributes(.25f, handedness),
                FarAttributes = transparent ? null : varyingMaskUvs ? PropMaskAttributes(true, mipUvScale) : PropUvAttributes(.75f, -handedness),
            };
            if (followingOpaque)
            {
                var opaqueMesh = RenderMesh.Create(mesh.Positions, mesh.Indices,
                    [0xffff0000, 0xffff0000, 0xffff0000, 0xffff0000]);
                Props = new(new(1, 1, 2, 2, 4), 2, 42, 1,
                    [firstAsset, new(new(2, checked(key + 1), 2, 40, 20, 24), opaqueMesh, opaqueMesh)], fade);
            }
            else Props = new(new(1, 1, 1, 1, 2), 1, 42, 1, [firstAsset], fade);
            Props.Publish(new(_view.World, 1, 1, 1), [default]);
            Assert.AreEqual(PropCellResult.Accepted, Props.TryRequest(default, followingOpaque && includeLeadingMask ? 2 : 1, out var request));
            PropPlacement[] placements = followingOpaque
                ? includeLeadingMask
                    ? [new(0, 0, new(-1.5f, 0, 0), Quaternion.Identity, 1, uint.MaxValue),
                       new(1, 1, new(1.5f, 0, 0), Quaternion.Identity, 1, uint.MaxValue)]
                    : [new(1, 1, new(1.5f, 0, 0), Quaternion.Identity, 1, uint.MaxValue)]
                : [new(0, 0, Vector3.Zero, rotation ?? Quaternion.Identity, 1, uint.MaxValue)];
            Assert.AreEqual(PropCellResult.Accepted, Props.TryStage(request, new(0, foregroundReference ? 4396 : 0, -5), placements));
            Gpu = new(warp, enableDebugLayer: debug, enableDred: debug,
                twilightPreview: foregroundReference || volumeForeground ? true : null, opticalPreview: foregroundReference || volumeForeground ? true : null,
                skySolarTable: foregroundReference ? false : null, fuseTerrainSky: foregroundReference ? false : null,
                region: terrain ?? new([new(RenderMesh.Create([], []), Vector3.Zero)]),
                retirementHooks: hooks ?? new(SignalFailure: (device, _) => { var pending = DuringSignal; DuringSignal = null; pending?.Invoke(device); return null; }),
                propMipTailPreview: propMipTailPreview, sceneColorOutput: sceneColorOutput, session: session, pipelineTrace: trace,
                volumeForegroundOpticalPreview: volumeForeground);
            AssertPlanetAdapter(Gpu.Adapter, warp);
            Assert.AreEqual(debug, Gpu.DredEnabled);
            Gpu.PropStream = Props;
        }
        internal D3D12TextureTarget[] Publish(PbrMaterialDescriptor material, uint? paletteKey = null, float? alphaMaskCutoff = null)
        {
            var targets = new List<D3D12TextureTarget>();
            var key = paletteKey ?? _key;
            _revision++;
            var maps = material.Textures;
            foreach (var map in new[] { maps.BaseColor, maps.Normal, maps.Roughness, maps.Metallic, maps.Emissive, maps.AmbientOcclusion })
                if (map is not null) targets.Add(new(D3D12TextureSlot.ForProp(key, map.Semantic), _revision, map));
            Assert.IsTrue(Stream.PublishMaterials(_view, new(_revision, []), new(_revision, [new(key, material) { AlphaMaskCutoff = alphaMaskCutoff }]), targets.ToArray()));
            return targets.ToArray();
        }
        internal GpuTerrainMaterialSet Capture()
        {
            var bindings = new D3D12TerrainTextureBinding[32];
            Assert.IsTrue(Stream.TryCaptureTerrainAppearance(_view, bindings, out var terrain, out var props, out var count));
            var maps = new List<GpuTerrainMap>();
            foreach (var binding in bindings.AsSpan(0, count))
                if (binding.Resident is { } ticket) maps.Add(Textures[ticket]);
            return new(_view, terrain!, bindings.AsSpan(0, count), maps.ToArray(), props);
        }
        internal OffscreenFrame Draw(GpuTerrainMaterialSet? cut, long originX = 0, double eyeZ = 0, int expectedDraws = 1, int expectedInstances = 1, float? fieldOfView = null, float lightScale = 1)
        {
            var identity = new VolumeViewIdentity(1, ++_sequence, PlanetLocalFrame.Create(new(originX, 0, 0)));
            Gpu.PropTerrain = new(1, 1, identity, default, 1, "props");
            var camera = new VolumeCamera(identity, new(0, 0, eyeZ), -Vector3.UnitZ, Vector3.UnitY,
                fieldOfView ?? MathF.PI / 4, .1f, 100, Vector4.One, Vector4.Zero)
                { Sunlight = new(Vector3.Normalize(new(0, 1, 1)), new(1.5f * lightScale), new(.15f * lightScale)) };
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, _sequence, out var frame));
            Gpu.SelectTerrainMaterials(cut, Stream);
            var image = GpuDevice.RenderOffscreen(Gpu, 64, 64, frame);
            Assert.AreEqual(expectedDraws, Props.ReadStatistics().Draws);
            Assert.AreEqual(expectedInstances, Props.ReadStatistics().Instances);
            return image;
        }
        /// <summary>Draws one sunlit camera with terrain shadows.</summary>
        internal OffscreenFrame DrawLit(GpuTerrainMaterialSet? cut, Func<VolumeCamera, VolumeCamera> change, int width = 64, int height = 64)
        {
            var identity = new VolumeViewIdentity(1, ++_sequence, PlanetLocalFrame.Create(default));
            Gpu.PropTerrain = new(1, 1, identity, default, 1, "props");
            var camera = change(new(identity, default, -Vector3.UnitZ, Vector3.UnitY, .8f, .1f, 100, Vector4.One, Vector4.Zero)
            {
                Sunlight = new(Vector3.Normalize(new(.5f, 0, 1)), new(.8f), new(.15f)),
                TerrainShadows = true,
            });
            Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, _sequence, out var frame));
            Gpu.SelectTerrainMaterials(cut, Stream);
            return GpuDevice.RenderOffscreen(Gpu, width, height, frame);
        }
        internal ulong Sequence => _sequence;
        internal RenderFrame CreateForegroundReferenceFrame(RenderSky sky)
        {
            var identity = new VolumeViewIdentity(1, ++_sequence, PlanetLocalFrame.Create(new(0, 4396, 0)));
            Gpu.PropTerrain = new(1, 1, identity, default, 1, "props");
            var scene = new RenderScene(Matrix4x4.Identity, new(1, 1, 1, .37f), Matrix4x4.Identity,
                sky.VerticalFieldOfView, .1f, 20000)
            {
                PropOrigin = new(0, 4396, 0), PropEye = new(0, 4396, 0),
                Fog = new(new(.2f, .3f, .4f), 0, 10, .6f)
            };
            return new RenderFrame(_sequence, Vector4.UnitW, scene) { Sky = sky };
        }
        internal void InvalidateForegroundPropView() => Props.Publish(new(_view.World, 1, 1, 2), [default]);

        internal D3D12TextureTicket Upload(D3D12TextureTarget target, CookedTexture texture, int sourceMip = 0, bool mipTail = false)
        {
            int sourceBytes = Math.Max(512, texture.CanonicalBytes.Length);
            int scratchBytes = Math.Max(512, texture.Payload.Length);
            Assert.IsTrue(Gpu.TryGetTextureTierRequirements(texture, sourceMip,
                new(sourceBytes, scratchBytes, texture.CanonicalBytes.Length, 2 * 1024 * 1024, 4 * 1024 * 1024),
                out var requirements, mipTail: mipTail));
            var reservation = new D3D12TextureReservation(sourceBytes, scratchBytes, texture.CanonicalBytes.Length,
                requirements.StagingAllocationBytes, requirements.TextureAllocationBytes);
            Assert.AreEqual(D3D12TextureResult.Accepted, Stream.TryRequest(_view, target, reservation, out var ticket));
            Assert.AreEqual(D3D12TextureResult.Accepted, Stream.TryComplete(ticket, texture));
            Assert.IsTrue(Stream.TryTake(_view, out var transfer));
            Assert.AreEqual(ticket, transfer.Ticket);
            Assert.IsTrue(Gpu.TrySubmitTexture(transfer.Texture, _identity.RendererEpoch, requirements, out var native));
            Assert.IsTrue(Stream.MarkCopySubmitted(ticket, requirements));
            var started = Stopwatch.GetTimestamp();
            while (!Gpu.TryRetireTextureCopy(out var retired) || retired != native)
            {
                Assert.IsLessThan(TimeSpan.FromSeconds(10), Stopwatch.GetElapsedTime(started));
                Thread.Sleep(1);
            }
            Assert.IsTrue(Stream.TryInstall(ticket, _view, out var previous));
            Assert.IsTrue(Gpu.TryGetTerrainMap(target, native, _identity.RendererEpoch, out var map));
            Textures.Add(ticket, map);
            return previous;
        }
        /// <summary>The last renderer outlives its session. The others leave objects to it, so their debug report counts them.</summary>
        internal void EndSession(D3D12DeviceSession session, bool last)
        {
            if (last) session.Dispose();
            _leavesObjects = !last;
        }
        public void Dispose()
        {
            Gpu.SelectTerrainMaterials(null, null);
            foreach (var pair in Textures)
            {
                Assert.IsTrue(Gpu.TryReleaseTexture(pair.Value.Identity));
                Assert.IsTrue(Stream.Release(pair.Key));
            }
            if (_debug) Assert.IsNull(Gpu.CaptureDred());
            Gpu.Dispose();
            Assert.AreEqual(0L, Props.ReadStatistics().NativeBytes);
            Assert.AreEqual(default, Stream.ReadUsage());
            if (_debug && !_leavesObjects) AssertCleanDiagnostics(new(Gpu.Adapter, Gpu.DebugLayerEnabled, Gpu.DredEnabled, Gpu.FinalDebugSummary, null), true);
        }
    }
    private static CookedVertexAttributes PropUvAttributes(float uv, float handedness) =>
        PropUvAttributes([new(uv, .25f), new(uv, .25f), new(uv, .25f), new(uv, .25f)], handedness);

    private static CookedVertexAttributes PropUvAttributes(Vector2[] uv, float handedness, Vector3? normal = null)
    {
        var bytes = new byte[16 + 4 * 36];
        "GWVA"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 7);
        for (var i = 0; i < 4; i++)
        {
            MemoryMarshal.Write(bytes.AsSpan(16 + i * 12), normal ?? Vector3.UnitZ);
            MemoryMarshal.Write(bytes.AsSpan(16 + 48 + i * 8), uv[i]);
            MemoryMarshal.Write(bytes.AsSpan(16 + 48 + 32 + i * 16), new Vector4(1, 0, 0, handedness));
        }
        Assert.AreEqual(CookedAssetReadError.None, CookedVertexAttributesReader.Read(bytes,
            Convert.ToHexStringLower(SHA256.HashData(bytes)), 4, new(bytes.Length, bytes.Length, 4), out var attributes));
        return attributes!;
    }
}
