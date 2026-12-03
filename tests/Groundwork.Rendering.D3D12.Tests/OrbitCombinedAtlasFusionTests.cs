using System.Diagnostics;
using System.Numerics;
using Groundwork.Voxels;
using TerraFX.Interop.DirectX;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(1, 4097f, -.02f)]
    [DataRow(130, 4097f, -.02f)]
    [DataRow(1, 4149f, .05f)]
    [DataRow(1, 4198f, -.35f)]
    [DataRow(1, 4300f, .05f)]
    public void NvidiaMappedTerrainAndShadowsIncludeFusedAtlasBackground(int firstTriangleCopies, float eyeRadius, float sunHeight)
        => VerifyMappedTerrainAndShadowsIncludeFusedAtlasBackground(firstTriangleCopies, eyeRadius, sunHeight);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaAirOnlyAndFallbackAtlasStylesReclassifyOnlyAcceptedTransitions() =>
        VerifyMappedTerrainAndShadowsIncludeFusedAtlasBackground(1, 4097f, -.02f, mixedAirOnly: true);

    private static void VerifyMappedTerrainAndShadowsIncludeFusedAtlasBackground(
        int firstTriangleCopies, float eyeRadius, float sunHeight, bool mixedAirOnly = false)
    {
        var width = mixedAirOnly ? 1920 : 160;
        var height = mixedAirOnly ? 1080 : 96;
        const int wideWidth = 1916, wideHeight = 1076;
        var sampleY = height / 2;
        var fixture = new Int01Textures();
        var identity = new VolumeViewIdentity(1, 1, PlanetLocalFrame.Create(default));
        var view = new D3D12TextureView(new Guid("00112233-4455-6677-8899-aabbccddeeff"), identity, 1, 1);
        var region = new RenderMeshRegion([
            new(ExpandOrbitFusionMesh(MappedQuad(-8, 0, 5, -24, Int01Textures.Rock)), Vector3.Zero),
            new(ExpandOrbitFusionMesh(MappedQuad(0, 8, 5, -24, Int01Textures.Ore)), Vector3.Zero),
            new(ExpandOrbitFusionMesh(MappedQuad(-1, 1, 1, -21.5f, Int01Textures.OrbitProxy), firstTriangleCopies), Vector3.Zero),
        ]);
        var sky = SkyFixture() with
        {
            EyeMeters = new(0, eyeRadius, 0), AtmosphereRadiusMeters = 4208,
            RayleighHeightMeters = 40, AerosolHeightMeters = 14,
            SunDirection = Vector3.Normalize(new(0, sunHeight, -1)),
        };

        using var session = new D3D12DeviceSession(useWarp: false);
        var reference = Capture(fuse: false);
        var candidate = Capture(fuse: true);
        var captureRoot = Environment.GetEnvironmentVariable("GROUNDWORK_FUSED_SKY_CAPTURE_DIR");
        if (!string.IsNullOrEmpty(captureRoot))
        {
            var captureIdentity = FormattableString.Invariant($"{firstTriangleCopies}-{eyeRadius}-{sunHeight}-{mixedAirOnly}");
            var directory = Path.Combine(Path.GetFullPath(captureRoot), captureIdentity);
            Directory.CreateDirectory(directory);
            WriteFusedSkyCapture(Path.Combine(directory, "lit.bin.gz"), candidate.Lit, width, height);
            WriteFusedSkyCapture(Path.Combine(directory, "shadow.bin.gz"), candidate.Shadowed, width, height);
            WriteFusedSkyCapture(Path.Combine(directory, "wide.bin.gz"), candidate.Wide, wideWidth, wideHeight);
            if (mixedAirOnly)
                WriteFusedSkyCapture(Path.Combine(directory, "return.bin.gz"), candidate.ReturningLit, width, height);
        }
        CompareOrbitFusionFrames(reference.Lit, candidate.Lit, width, height);
        CompareOrbitFusionFrames(reference.Shadowed, candidate.Shadowed, width, height);
        CompareOrbitFusionFrames(reference.Wide, candidate.Wide, wideWidth, wideHeight);
        if (mixedAirOnly) CompareOrbitFusionFrames(reference.Lit, candidate.ReturningLit, width, height);
        var attenuation = 0;
        for (var x = 57 * width / 160; x <= 73 * width / 160; x++)
            attenuation = Math.Max(attenuation, reference.Lit.ColorAt(x, sampleY)[0] -
                reference.Shadowed.ColorAt(x, sampleY)[0]);
        Assert.IsGreaterThan(8, attenuation, "The mapped rock receiver must contain a visible shadow.");

        (OffscreenFrame Lit, OffscreenFrame Shadowed, OffscreenFrame Wide, OffscreenFrame ReturningLit) Capture(bool fuse)
        {
            var stream = new D3D12TextureHandoff(new(16, 16, 16_384, 16_384, 16_384, 2 * 1024 * 1024,
                4 * 1024 * 1024, 16));
            var draws = 0;
            var visibilityPreparations = 0;
            ulong rejected = 0;
            var hooks = new GpuRetirementTestHooks(SkyDrawRecorded: () => draws++,
                RejectRecordedPlan: sequence => sequence == rejected)
            {
                MeshVisibilityPrepared = () => visibilityPreparations++,
            };
            var previousAirOnly = Environment.GetEnvironmentVariable("GROUNDWORK_SKY_AIR_ONLY_CHART");
            GpuDevice created;
            try
            {
                Environment.SetEnvironmentVariable("GROUNDWORK_SKY_AIR_ONLY_CHART", mixedAirOnly && fuse ? "1" : null);
                created = new GpuDevice(warp: false, enableDebugLayer: true, enableDred: true, region: region,
                retirementHooks: hooks, session: session, twilightPreview: true, skyLookupPrototype: false, skySolarTable: true,
                fuseTerrainSky: fuse, skyAtlasPrefilter: true, flatFusedSky: false,
                skyFallbackAtlas: fuse);
            }
            finally { Environment.SetEnvironmentVariable("GROUNDWORK_SKY_AIR_ONLY_CHART", previousAirOnly); }
            using var gpu = created;
            AssertPlanetAdapter(gpu.Adapter, false);
            if (!SupportsOrbitFusionVrs(gpu))
                Assert.Inconclusive("The adapter lacks the required adaptive Atlas shader or VRS features.");

            ulong sequence = 0;
            RenderFrame Frame(bool shadows)
            {
                var camera = new VolumeCamera(identity, default, -Vector3.UnitZ, Vector3.UnitY, .65f, .1f, 100,
                    Vector4.One, Vector4.Zero)
                {
                    Sunlight = new(Vector3.Normalize(new(1, 0, 1)), new(2.25f), new(.32f)),
                    TerrainShadows = shadows,
                };
                Assert.IsTrue(D3D12Renderer.TryCreateVolumeFrame(camera, ++sequence, out var frame));
                return frame with { Sky = sky };
            }

            var colorOnly = GpuDevice.RenderOffscreen(gpu, width, height, Frame(shadows: false));
            if (fuse)
            {
                Assert.AreEqual(0, draws, "The first terrain frame must borrow the retired session Atlas.");
                Assert.AreEqual(1UL, gpu.SkyFusedTerrainDrawsForTests);
                Assert.AreEqual((nint)0, gpu.SkyPrefilterGraphicsRootForTests,
                    "Fused rendering must not acquire the standalone graphics root.");
                Assert.AreEqual(((nint)0, (nint)0), gpu.SkyRateGraphicsForTests,
                    "Fused rendering needs the classifier, not standalone VRS graphics.");
                Assert.AreEqual(((nint)0, (nint)0), gpu.SkyPrefilterGraphicsForTests,
                    "Fused rendering must not acquire unused full-rate sky PSOs.");
            }
            var targets = Targets(fixture.Palette);
            Assert.IsTrue(stream.PublishTerrainAppearance(view, fixture.Palette, targets));
            var maps = new Dictionary<D3D12TextureTicket, GpuTerrainMap>();
            foreach (var target in targets)
            {
                var texture = fixture[target.Reference];
                Assert.IsTrue(gpu.TryGetTextureRequirements(texture, out var physical));
                var reservation = new D3D12TextureReservation(512, 512, texture.CanonicalBytes.Length,
                    physical.StagingAllocationBytes, physical.TextureAllocationBytes);
                Assert.AreEqual(D3D12TextureResult.Accepted, stream.TryRequest(view, target, reservation, out var ticket));
                Assert.AreEqual(D3D12TextureResult.Accepted, stream.TryComplete(ticket, texture));
                Assert.IsTrue(stream.TryTake(view, out var transfer));
                Assert.AreEqual(ticket, transfer.Ticket);
                Assert.IsTrue(gpu.TrySubmitTexture(transfer.Texture, identity.RendererEpoch, physical, out var native));
                Assert.IsTrue(stream.MarkCopySubmitted(ticket));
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

            Span<D3D12TerrainTextureBinding> bindings = new D3D12TerrainTextureBinding[8];
            Assert.IsTrue(stream.TryCaptureTerrainAppearance(view, bindings, out var palette, out var count));
            Assert.IsNotNull(palette);
            Assert.AreEqual(8, count);
            var resident = new GpuTerrainMap[count];
            for (var i = 0; i < count; i++)
            {
                var ticket = bindings[i].Resident;
                Assert.IsTrue(ticket.HasValue);
                resident[i] = maps[ticket.GetValueOrDefault()];
            }
            gpu.SelectTerrainMaterials(new(view, palette, bindings[..count], resident), stream);
            for (var pending = 0; pending < gpu.AtlasResourcesForTests.Length + 2; pending++)
                GpuDevice.RenderOffscreen(gpu, width, height, Frame(shadows: false));

            OffscreenFrame Read(bool shadows, int renderWidth = 0, int renderHeight = 0)
            {
                if (renderWidth == 0) renderWidth = width;
                if (renderHeight == 0) renderHeight = height;
                var standalone = draws;
                var fused = gpu.SkyFusedTerrainDrawsForTests;
                var adaptive = gpu.SkyAdaptiveSingleDrawsForTests;
                var prefixes = gpu.SkyFusedMaterialPrefixesForTests;
                var prepared = visibilityPreparations;
                var frame = GpuDevice.RenderOffscreen(gpu, renderWidth, renderHeight, Frame(shadows));
                if (fuse)
                    Assert.AreEqual(prepared + 1, visibilityPreparations,
                        "Fused admission and draw share one visibility preparation.");
                Assert.AreEqual(fuse ? 0 : 1, draws - standalone);
                Assert.AreEqual(fuse ? 1UL : 0UL, gpu.SkyFusedTerrainDrawsForTests - fused);
                Assert.AreEqual(fuse && firstTriangleCopies > 1 ? 1UL : 0UL, gpu.SkyFusedMaterialPrefixesForTests - prefixes);
                Assert.AreEqual(fuse ? 0UL : 1UL, gpu.SkyAdaptiveSingleDrawsForTests - adaptive);
                return frame;
            }

            var lit = Read(shadows: false);
            Assert.IsFalse(colorOnly.ColorAt(65 * width / 160, sampleY).SequenceEqual(lit.ColorAt(65 * width / 160, sampleY)),
                "The installed material cut must affect the rock receiver.");
            var rates = gpu.SkyVrsDispatchesForTests;
            if (mixedAirOnly && fuse)
            {
                Read(shadows: false);
                Assert.AreEqual(rates, gpu.SkyVrsDispatchesForTests, "Unchanged Appearance must reuse classification.");
                rejected = sequence + 1;
                Assert.Throws<InvalidOperationException>(() => Read(shadows: true));
                Assert.AreEqual(rates, gpu.SkyVrsDispatchesForTests, "Rejected style changes must not publish classification.");
            }
            var shadowed = Read(shadows: true);
            if (mixedAirOnly && fuse)
            {
                Assert.AreEqual(rates + 1, gpu.SkyVrsDispatchesForTests, "Appearance to Shadow changes effective chart mode.");
                Read(shadows: true);
                Assert.AreEqual(rates + 1, gpu.SkyVrsDispatchesForTests, "Unchanged Shadow must reuse classification.");
            }
            var returningLit = mixedAirOnly ? Read(shadows: false) : lit;
            if (mixedAirOnly && fuse)
            {
                Assert.AreEqual(rates + 2, gpu.SkyVrsDispatchesForTests, "Shadow to Appearance must classify its original chart again.");
                Assert.IsGreaterThan(0UL, gpu.SkyAirOnlyChartDispatchesForTests);
            }
            Assert.IsGreaterThanOrEqualTo(2UL, gpu.RecordedShadowPasses);
            // Include coarse VRS tiles and a partial last tile in the full-frame comparison.
            var wide = Read(shadows: false, renderWidth: wideWidth, renderHeight: wideHeight);
            gpu.SelectTerrainMaterials(null, null);
            foreach (var (ticket, map) in maps)
            {
                Assert.IsTrue(gpu.TryReleaseTexture(map.Identity));
                Assert.IsTrue(stream.Release(ticket));
            }
            Assert.IsNull(gpu.CaptureDred());
            Assert.IsGreaterThan(0UL, session.RetainedSharedSkyBytesForTests);
            // Check for leaks after releasing the intentionally retained session objects
            // on the last owner. The reference owner must leave them for the handoff.
            if (fuse)
                session.Dispose();
            gpu.Dispose();
            if (fuse)
                AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
            else if (gpu.DebugLayerEnabled)
            {
                Assert.IsNotNull(gpu.FinalDebugSummary);
                Assert.AreEqual(0UL, gpu.FinalDebugSummary.Errors);
                Assert.AreEqual(0UL, gpu.FinalDebugSummary.Corruption);
            }
            return (lit, shadowed, wide, returningLit);
        }
    }

    private static void WriteFusedSkyCapture(string path, OffscreenFrame frame, int width, int height)
    {
        using var stream = File.Create(path);
        using var compressed = new System.IO.Compression.GZipStream(stream, System.IO.Compression.CompressionLevel.Fastest);
        using var writer = new BinaryWriter(compressed);
        writer.Write(width);
        writer.Write(height);
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            writer.Write(frame.ColorAt(x, y));
            writer.Write(frame.DepthAt(x, y));
        }
    }

    private static RenderMesh ExpandOrbitFusionMesh(RenderMesh source, int firstTriangleCopies = 1)
    {
        var prefix = (firstTriangleCopies - 1) * 3;
        var count = source.Indices.Length + prefix;
        var positions = new Vector3[count];
        var colors = new uint[count];
        var indices = new uint[count];
        var normals = new uint[count];
        var appearance = new TerrainAppearanceVertex[count];
        for (var i = 0; i < count; i++)
        {
            var index = (int)source.Indices[i < prefix ? i % 3 : i - prefix];
            positions[i] = source.Positions[index];
            colors[i] = source.Colors[index];
            indices[i] = (uint)i;
            normals[i] = source.PackedNormals[index];
            appearance[i] = source.TerrainAppearance[index];
        }
        return RenderMesh.CreateWithTerrainNormals(positions, indices, colors, normals, appearance);
    }

    private static void CompareOrbitFusionFrames(OffscreenFrame reference, OffscreenFrame candidate, int width, int height)
    {
        var terrainPixels = 0;
        var skyPixels = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            var depth = reference.DepthAt(x, y);
            var expected = reference.ColorAt(x, y);
            var actual = candidate.ColorAt(x, y);
            if (depth < 1)
            {
                terrainPixels++;
                Assert.AreEqual(depth, candidate.DepthAt(x, y), $"Terrain depth at {x},{y}.");
                Assert.IsTrue(expected.SequenceEqual(actual), $"Terrain RGBA at {x},{y}.");
            }
            else
            {
                skyPixels++;
                Assert.AreEqual(MathF.BitDecrement(1), candidate.DepthAt(x, y), $"Sky depth at {x},{y}.");
                Assert.AreEqual(expected[3], actual[3], $"Sky alpha at {x},{y}.");
                for (var channel = 0; channel < 3; channel++)
                    Assert.IsLessThanOrEqualTo(1, Math.Abs(expected[channel] - actual[channel]), $"Sky RGB at {x},{y}.");
            }
        }
        Assert.IsGreaterThan(0, terrainPixels);
        Assert.IsGreaterThan(0, skyPixels);
    }

    private static unsafe bool SupportsOrbitFusionVrs(GpuDevice gpu)
    {
        D3D12_FEATURE_DATA_D3D12_OPTIONS precision = default;
        D3D12_FEATURE_DATA_D3D12_OPTIONS6 rates = default;
        var shader = new D3D12_FEATURE_DATA_SHADER_MODEL { HighestShaderModel = D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_4 };
        var format = new D3D12_FEATURE_DATA_FORMAT_SUPPORT { Format = DXGI_FORMAT.DXGI_FORMAT_R8_UINT };
        return gpu.Device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_D3D12_OPTIONS, &precision,
                (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS)).Value >= 0 && precision.DoublePrecisionFloatShaderOps &&
            gpu.Device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_D3D12_OPTIONS6, &rates,
                (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS6)).Value >= 0 &&
            rates.VariableShadingRateTier >= D3D12_VARIABLE_SHADING_RATE_TIER.D3D12_VARIABLE_SHADING_RATE_TIER_2 &&
            rates.ShadingRateImageTileSize == 16 && rates.AdditionalShadingRatesSupported &&
            gpu.Device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_SHADER_MODEL, &shader,
                (uint)sizeof(D3D12_FEATURE_DATA_SHADER_MODEL)).Value >= 0 &&
            shader.HighestShaderModel >= D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_4 &&
            gpu.Device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_FORMAT_SUPPORT, &format,
                (uint)sizeof(D3D12_FEATURE_DATA_FORMAT_SUPPORT)).Value >= 0 &&
            (format.Support2 & D3D12_FORMAT_SUPPORT2.D3D12_FORMAT_SUPPORT2_UAV_TYPED_STORE) != 0;
    }
}
