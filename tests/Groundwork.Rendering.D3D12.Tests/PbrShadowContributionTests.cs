using System.Diagnostics;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Rendering.Materials;
using Groundwork.Rendering.Textures;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static readonly JsonSerializerOptions PbrShadowEvidenceOptions = new() { IncludeFields = true, WriteIndented = true };

    [TestMethod]
    public void WarpPreviewPbrShadowContributionPreservesFullAndPartialShadows() => VerifyPbrShadowContribution(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaPreviewPbrShadowContributionPreservesFullAndPartialShadows() => VerifyPbrShadowContribution(false);

    private static void VerifyPbrShadowContribution(bool warp)
    {
        const int width = 320, height = 180;
        var output = Environment.GetEnvironmentVariable("GROUNDWORK_PBR_SHADOW_OUTPUT");
        var directory = string.IsNullOrEmpty(output) ? null : Path.Combine(Path.GetFullPath(output), warp ? "warp" : "nvidia");
        if (directory is not null)
            Directory.CreateDirectory(directory);

        foreach (var phase in new[] { "full", "lit", "mixed" })
        {
            using var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
                region: PbrShadowRegion(phase), twilightPreview: true);
            AssertPlanetAdapter(gpu.Adapter, warp);
            Assert.IsTrue(gpu.DebugLayerEnabled);
            var scene = PbrShadowScene();
            var shaded = Read(1, "shadow", scene);
            var lit = Read(2, "unshadowed", scene with { ShadowOrigin = null });
            var ambient = Read(3, "ambient", scene with { ShadowOrigin = null,
                Sunlight = scene.Sunlight.GetValueOrDefault() with { Direct = Vector3.Zero } });
            Assert.AreEqual(2UL, gpu.RecordedShadowPasses);
            var dark = 0;
            var bright = 0;
            var partial = 0;
            for (var y = 16; y < height - 16; y++)
            for (var x = 16; x < width - 16; x++)
            {
                var depth = shaded.DepthAt(x, y);
                Assert.IsLessThan(1f, depth);
                Assert.AreEqual(depth, lit.DepthAt(x, y));
                Assert.AreEqual(depth, ambient.DepthAt(x, y));
                var shadowCode = shaded.ColorAt(x, y)[0];
                var litCode = lit.ColorAt(x, y)[0];
                var ambientCode = ambient.ColorAt(x, y)[0];
                Assert.IsGreaterThan(ambientCode + 12, litCode, "The receiver must face nonzero direct light.");
                if (shadowCode == ambientCode) dark++;
                else if (shadowCode == litCode) bright++;
                else if (shadowCode > ambientCode + 1 && shadowCode < litCode - 1) partial++;
            }
            Console.WriteLine($"PBR preview {phase}: {dark} fully shaded, {bright} lit and {partial} PCF transition pixels.");
            var pixels = (width - 32) * (height - 32);
            if (phase == "full") Assert.AreEqual(pixels, dark);
            if (phase == "lit") Assert.AreEqual(pixels, bright);
            if (phase == "mixed")
            {
                Assert.IsGreaterThan(pixels / 4, dark);
                Assert.IsGreaterThan(pixels / 4, bright);
                Assert.IsGreaterThan(0, partial, "Fractional PCF must retain a nonzero direct term.");
            }
            Assert.IsNull(gpu.CaptureDred());
            gpu.Dispose();
            AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);

            OffscreenFrame Read(ulong sequence, string label, RenderScene input)
            {
                var image = GpuDevice.RenderOffscreen(gpu, width, height, new RenderFrame(sequence, Vector4.Zero, input));
                if (directory is not null)
                {
                    using var writer = new BinaryWriter(File.Create(Path.Combine(directory, $"pbr-{phase}-{label}.rgba-depth")));
                    for (var y = 0; y < height; y++)
                    for (var x = 0; x < width; x++)
                    {
                        writer.Write(image.ColorAt(x, y));
                        writer.Write(image.DepthAt(x, y));
                    }
                }
                return image;
            }
        }
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaPreviewPbrShadowContributionCollects1080pTimings()
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_PBR_SHADOW_TIMING") != "1")
            Assert.Inconclusive("Opt into the isolated PBR shadow timing diagnostic explicitly.");
        var output = Environment.GetEnvironmentVariable("GROUNDWORK_PBR_SHADOW_OUTPUT");
        Assert.IsFalse(string.IsNullOrEmpty(output), "Use a separate output directory per version and run.");
        var directory = Path.GetFullPath(output!);
        const int width = 1920, height = 1080, warmup = 40, count = 400;
        var samples = new List<object>(count * 3);
        object? adapter = null;
        foreach (var phase in new[] { "full", "lit", "mixed" })
        {
            using var gpu = new GpuDevice(warp: false, enableDebugLayer: true, enableDred: true,
                region: PbrShadowRegion(phase), twilightPreview: true,
                retirementHooks: new(AfterSkyGpuPassDetailsRetired: (_, _, _, _, _, _) => { }));
            AssertPlanetAdapter(gpu.Adapter, false);
            Assert.IsTrue(gpu.DebugLayerEnabled);
            adapter ??= gpu.Adapter;
            gpu.EnableSkyTimingForTests();
            using var target = gpu.CreateSkyTimingTargetForTests(width, height);
            var scene = PbrShadowScene();
            for (var index = -warmup; index < count; index++)
            {
                ulong sequence = (ulong)(index + warmup + 1);
                var frame = new RenderFrame(sequence, Vector4.Zero, scene);
                Assert.AreEqual(GpuFrameSubmitResult.Submitted, gpu.TryRenderSkyTimingForTests(target, frame));
                var start = Stopwatch.GetTimestamp();
                while (!gpu.IsIdle)
                {
                    Assert.IsFalse(gpu.IsRemoved);
                    Assert.IsLessThan(TimeSpan.FromSeconds(10), Stopwatch.GetElapsedTime(start));
                    Thread.Sleep(1);
                }
                var timing = gpu.ReadSkyTimingForTests(sequence);
                Assert.IsFalse(timing.HasSky);
                Assert.IsGreaterThan(timing.PassEdges.TerrainStart, timing.PassEdges.TerrainEnd);
                if (index >= 0)
                    samples.Add(new { phase, index, sequence, timing });
            }
            Assert.AreEqual(2UL, gpu.RecordedShadowPasses, "All measured frames must render against stable shadow maps.");
            target.Dispose();
            Assert.IsNull(gpu.CaptureDred());
            gpu.Dispose();
            AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
        }

        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "timings.json"), JsonSerializer.Serialize(new
        {
            adapter, width, height, warmup, count,
            rendererSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(GpuDevice).Assembly.Location))),
            scope = "Offscreen Preview numeric PBR, one receiver and one offscreen caster, stable cached shadow maps.",
            samples,
        }, PbrShadowEvidenceOptions));
    }

    private static RenderScene PbrShadowScene() => new(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, .65f, .1f, 100)
    {
        Sunlight = new(new(.8f, 0, .6f), new(1.4f), new(.12f)),
        ShadowOrigin = new(0, 0, 0),
        TerrainMaterial = new PbrMaterialDescriptor(new(.58f, .31f, .12f), 0, .65f, .8f, new(.01f), 1),
    };

    private static RenderMeshRegion PbrShadowRegion(string phase)
    {
        // The angled light moves the caster's shadow into the camera frustum.
        // The caster remains entirely to the right of that frustum itself.
        const float casterShift = 14 * .8f / .6f;
        var casterLeft = phase switch { "full" => casterShift - 13, "lit" => casterShift + 16, _ => casterShift };
        var casterTilt = phase == "mixed" ? .2f : 0;
        return new([
            new(Quad(-16, 16, 10, -18), Vector3.Zero),
            new(Quad(casterLeft, casterLeft + 26, 10, -4, casterTilt), Vector3.Zero),
        ]);

        static RenderMesh Quad(float left, float right, float height, float z, float tilt = 0)
        {
            var normal = PackedTerrainNormal.Encode(Vector3.UnitZ);
            return RenderMesh.CreateWithTerrainNormals(
                [new(left - tilt, -height, z), new(right, -height, z), new(right, height, z), new(left + tilt, height, z)],
                [0, 1, 2, 0, 2, 3], [], [normal, normal, normal, normal]);
        }
    }

    [TestMethod]
    public void WarpPreviewMappedPbrShadowContributionPreservesFullAndPartialShadows() => VerifyMappedPbrShadowContribution(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaPreviewMappedPbrShadowContributionPreservesFullAndPartialShadows() => VerifyMappedPbrShadowContribution(false);

    private static void VerifyMappedPbrShadowContribution(bool warp)
    {
        const int width = 320, height = 180;
        var fixture = new Int01Textures();
        var packedNormal = MakePackedShadowNormal();
        var packedReference = new MaterialTextureReference(MaterialTextureSemantic.Normal, packedNormal.AssetId);
        var rock = fixture.Palette.Resolve(Int01Textures.Rock);
        var emissive = new Vector3(.01f, .02f, .03f);
        var separateRock = new PbrMaterialDescriptor(rock.BaseColor, rock.Metallic, rock.Roughness,
            rock.AmbientOcclusion, emissive, rock.NormalStrength, rock.Textures);
        var packedRock = new PbrMaterialDescriptor(rock.BaseColor, .1f, rock.Roughness,
            rock.AmbientOcclusion, emissive, rock.NormalStrength,
            MaterialTextureSet.FromPackedNormalRoughness(packedReference, rock.Textures.BaseColor));
        var output = Environment.GetEnvironmentVariable("GROUNDWORK_PBR_SHADOW_OUTPUT");
        var directory = string.IsNullOrEmpty(output) ? null : Path.Combine(Path.GetFullPath(output), warp ? "warp" : "nvidia");
        if (directory is not null)
            Directory.CreateDirectory(directory);

        foreach (var packed in new[] { false, true })
        foreach (var phase in new[] { "full", "lit", "mixed" })
        {
            var diagnostics = new ResourceDiagnostics();
            using var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
                region: MappedPbrShadowRegion(phase), twilightPreview: true, resourceDiagnostics: diagnostics);
            AssertPlanetAdapter(gpu.Adapter, warp);
            Assert.IsTrue(gpu.DebugLayerEnabled);
            var palette = new MaterialPalette(1,
                [new(Int01Textures.Rock, packed ? packedRock : separateRock),
                 new(Int01Textures.Ore, fixture.Palette.Resolve(Int01Textures.Ore)),
                 new(Int01Textures.OrbitProxy, fixture.Palette.Resolve(Int01Textures.OrbitProxy))]);
            var stream = BindMappedShadowMaterials(gpu, palette,
                reference => reference == packedReference ? packedNormal : fixture[reference]);
            var scene = PbrShadowScene() with { TerrainMaterial = null, Fog = new(new(.07f, .11f, .18f), 5, 65, .25f) };
            var shaded = Read(1, "shadow", scene);
            Assert.AreEqual(2UL, gpu.RecordedShadowPasses);
            Assert.IsTrue(diagnostics.TryRead(out var snapshot));
            Assert.IsTrue(snapshot.TryGetPass(GpuPassPlan.Terrain, out var pass));
            Assert.AreEqual(packed ? 12 : 14, pass.ResourceUses,
                "Terrain must bind the native packed/separate texture sets and both shadow maps.");
            var lit = Read(2, "unshadowed", scene with { ShadowOrigin = null });
            var ambient = Read(3, "ambient", scene with
            {
                ShadowOrigin = null,
                Sunlight = scene.Sunlight.GetValueOrDefault() with { Direct = Vector3.Zero },
            });

            var dark = 0;
            var bright = 0;
            var partial = 0;
            for (var y = 16; y < height - 16; y++)
            for (var x = 16; x < width - 16; x++)
            {
                var depth = shaded.DepthAt(x, y);
                Assert.IsLessThan(1f, depth);
                Assert.AreEqual(depth, lit.DepthAt(x, y));
                Assert.AreEqual(depth, ambient.DepthAt(x, y));
                var shadowPixel = shaded.ColorAt(x, y);
                var litPixel = lit.ColorAt(x, y);
                var ambientPixel = ambient.ColorAt(x, y);
                var channel = 0;
                for (var c = 1; c < 3; c++)
                    if (litPixel[c] - ambientPixel[c] > litPixel[channel] - ambientPixel[channel])
                        channel = c;
                if (litPixel[channel] - ambientPixel[channel] <= 4)
                    continue;
                if (shadowPixel[channel] == ambientPixel[channel]) dark++;
                else if (shadowPixel[channel] == litPixel[channel]) bright++;
                else if (shadowPixel[channel] > ambientPixel[channel] && shadowPixel[channel] < litPixel[channel]) partial++;
            }
            var layout = packed ? "packed" : "separate";
            Console.WriteLine($"Mapped PBR {layout} {phase}: {dark} fully shaded, {bright} lit and {partial} PCF transition pixels.");
            var pixels = (width - 32) * (height - 32);
            if (phase == "full") Assert.IsGreaterThan(pixels * 3 / 4, dark);
            if (phase == "lit") Assert.IsGreaterThan(pixels * 3 / 4, bright);
            if (phase == "mixed")
            {
                Assert.IsGreaterThan(pixels / 4, dark);
                Assert.IsGreaterThan(pixels / 4, bright);
                Assert.IsGreaterThan(0, partial, "Fractional PCF must retain a nonzero direct term.");
            }
            Assert.IsNull(gpu.CaptureDred());
            gpu.Dispose();
            AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
            GC.KeepAlive(stream);

            OffscreenFrame Read(ulong sequence, string label, RenderScene input)
            {
                var image = GpuDevice.RenderOffscreen(gpu, width, height, new RenderFrame(sequence, Vector4.Zero, input));
                if (directory is not null)
                {
                    using var writer = new BinaryWriter(File.Create(Path.Combine(directory,
                        $"mapped-{(packed ? "packed" : "separate")}-{phase}-{label}.rgba-depth")));
                    for (var y = 0; y < height; y++)
                    for (var x = 0; x < width; x++)
                    {
                        writer.Write(image.ColorAt(x, y));
                        writer.Write(image.DepthAt(x, y));
                    }
                }
                return image;
            }
        }
    }

    private static RenderMeshRegion MappedPbrShadowRegion(string phase)
    {
        var input = PbrShadowRegion(phase).Instances;
        var mapped = new RenderMeshInstance[input.Length];
        for (var meshIndex = 0; meshIndex < input.Length; meshIndex++)
        {
            var mesh = input[meshIndex].Mesh;
            var appearance = new TerrainAppearanceVertex[mesh.Positions.Length];
            var material = meshIndex == 0 ? Int01Textures.Rock : Int01Textures.Ore;
            for (var vertex = 0; vertex < appearance.Length; vertex++)
                appearance[vertex] = new(mesh.Positions[vertex] * PlanetTriplanarMapping.TexelsPerMeter,
                    material | TerrainAppearanceVertex.MappingBit);
            mapped[meshIndex] = new(RenderMesh.CreateWithTerrainNormals(mesh.Positions, mesh.Indices,
                [], mesh.PackedNormals, appearance), input[meshIndex].Translation);
        }
        return new(mapped);
    }

    private static D3D12TextureHandoff BindMappedShadowMaterials(GpuDevice gpu, MaterialPalette palette,
        Func<MaterialTextureReference, CookedTexture> resolve, bool mipTail = false)
    {
        var identity = new VolumeViewIdentity(1, 1, PlanetLocalFrame.Create(default));
        var view = new D3D12TextureView(new Guid("00112233-4455-6677-8899-aabbccddeeff"), identity, 1, 1);
        var stream = new D3D12TextureHandoff(new(16, 16, 16_384, 16_384, 16_384, 2 * 1024 * 1024, 4 * 1024 * 1024, 16));
        var targets = Targets(palette);
        Assert.IsTrue(stream.PublishTerrainAppearance(view, palette, targets));
        var maps = new Dictionary<D3D12TextureTicket, GpuTerrainMap>();
        foreach (var target in targets)
        {
            var texture = resolve(target.Reference);
            var physical = default(GpuTextureRequirements);
            Assert.IsTrue(mipTail
                ? gpu.TryGetTextureTierRequirements(texture, 0, new(512, 512, 16_384, 128 * 1024, 128 * 1024), out physical, mipTail: true)
                : gpu.TryGetTextureRequirements(texture, out physical));
            var reservation = new D3D12TextureReservation(512, 512, texture.CanonicalBytes.Length,
                physical.StagingAllocationBytes, physical.TextureAllocationBytes);
            Assert.AreEqual(D3D12TextureResult.Accepted, stream.TryRequest(view, target, reservation, out var ticket));
            Assert.AreEqual(D3D12TextureResult.Accepted, stream.TryComplete(ticket, texture));
            Assert.IsTrue(stream.TryTake(view, out var transfer));
            Assert.AreEqual(ticket, transfer.Ticket);
            Assert.IsTrue(gpu.TrySubmitTexture(transfer.Texture, identity.RendererEpoch, physical, out var native));
            Assert.IsTrue(stream.MarkCopySubmitted(ticket, physical));
            var started = Stopwatch.GetTimestamp();
            while (!gpu.TryRetireTextureCopy(out var retired) || retired != native)
            {
                Assert.IsLessThan(TimeSpan.FromSeconds(10), Stopwatch.GetElapsedTime(started));
                Thread.Sleep(1);
            }
            Assert.IsTrue(stream.TryInstall(ticket, view, out _));
            Assert.IsTrue(gpu.TryGetTerrainMap(target, native, identity.RendererEpoch, out var map));
            maps.Add(ticket, map);
        }
        var bindings = new D3D12TerrainTextureBinding[8];
        Assert.IsTrue(stream.TryCaptureTerrainAppearance(view, bindings, out var captured, out var count));
        Assert.IsNotNull(captured);
        Assert.AreEqual(targets.Length, count);
        var resident = new GpuTerrainMap[count];
        for (var i = 0; i < count; i++)
        {
            Assert.IsTrue(bindings[i].Resident.HasValue);
            resident[i] = maps[bindings[i].Resident.GetValueOrDefault()];
        }
        gpu.SelectTerrainMaterials(new(view, captured, bindings.AsSpan(0, count), resident), stream);
        return stream;
    }

    private static CookedTexture MakePackedShadowNormal()
    {
        const int headerBytes = 18;
        var pixels = new byte[headerBytes + 8 * 8 * 4];
        pixels[2] = 2;
        pixels[12] = pixels[14] = 8;
        pixels[16] = 32;
        pixels[17] = 0x28;
        for (var i = headerBytes; i < pixels.Length; i += 4)
        {
            pixels[i] = 255;
            pixels[i + 1] = pixels[i + 2] = 128;
            pixels[i + 3] = 160;
        }
        Assert.AreEqual(TextureCookError.None, TextureCooker.CookTga32(pixels,
            new(TextureColorSpace.Linear, TextureSemantic.Normal, 1), Int01Textures.Limits, out var texture));
        Assert.IsNotNull(texture);
        return texture;
    }
}
