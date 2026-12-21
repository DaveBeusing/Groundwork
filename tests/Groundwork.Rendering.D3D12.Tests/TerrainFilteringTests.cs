using System.Buffers.Binary;
using System.Numerics;
using Groundwork.Rendering.Materials;
using Groundwork.Rendering.Textures;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private const int FilterEdge = 32;
    private const int FilterLevels = 6;

    [TestMethod]
    public void TerrainMipTailPreviewIsDefaultOff() =>
        Assert.IsFalse(new D3D12DiagnosticsOptions().TerrainMipTailPreview);

    [TestMethod]
    public void WarpFilteredTerrainSamplesEveryResidentMipAndKeepsItsPredecessorOnRefusal()
    {
        ushort[] colours = [0xf800, 0x07e0, 0x001f, 0xffe0, 0xf81f, 0x07ff];
        var payload = new byte[696];
        var offset = 0;
        for (var level = 0; level < colours.Length; level++)
        {
            var blocks = (Math.Max(1, FilterEdge >> level) + 3) / 4;
            for (var block = 0; block < blocks * blocks; block++, offset += 8)
                BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(offset), colours[level]);
        }
        Assert.AreEqual(payload.Length, offset);
        Assert.AreEqual(TextureCookError.None, TextureCooker.CookBc1(payload, FilterEdge, FilterEdge,
            new(TextureColorSpace.Srgb, TextureSemantic.Color, FilterLevels), FilterLimits, out var cooked));
        Assert.IsNotNull(cooked);

        var (region, scene) = AxisSamplingInput(Vector3.UnitZ);
        using var gpu = FilteringDevice(region, filtered: true, twilight: true);
        Assert.IsTrue(gpu.UsesMipTail(new D3D12TextureSlot(Int01Textures.Rock, MaterialTextureSemantic.BaseColor)));
        Assert.IsFalse(gpu.UsesMipTail(D3D12TextureSlot.ForProp(1, MaterialTextureSemantic.BaseColor)),
            "The terrain option must not change prop residency.");
        BindFilteringMaps(gpu, cooked, null, filtered: true);
        var statistics = gpu.TextureStatistics;

        OffscreenFrame? first = null;
        for (var level = 0; level < colours.Length; level++)
        {
            // 32 texels span four metres. At 18 m and 64 pixels, the central texel footprint is 4.5 tan(fov / 2).
            var fov = 2 * MathF.Atan(MathF.ScaleB(1, level) / 4.5f);
            var image = GpuDevice.RenderOffscreen(gpu, 64, 64,
                new((ulong)level + 1, Vector4.Zero, scene with { VerticalFieldOfView = fov, Fog = null }));
            first ??= image;
            Assert.IsLessThan(1f, image.DepthAt(32, 32));
            var pixel = image.ColorAt(32, 32);
            bool[] active = [(colours[level] & 0xf800) != 0, (colours[level] & 0x07e0) != 0, (colours[level] & 0x001f) != 0];
            for (var channel = 0; channel < 3; channel++)
            for (var other = 0; other < 3; other++)
                if (active[channel] && !active[other])
                    Assert.IsGreaterThan(pixel[other] + 8, (int)pixel[channel], $"Mip {level} did not reach its sentinel.");
        }

        var credit = new D3D12TextureReservation(16_384, 16_384, 16_384, 128 * 1024, 128 * 1024);
        Assert.IsTrue(gpu.TryGetTextureTierRequirements(cooked, 0, credit, out var tail, mipTail: true));
        Assert.AreEqual(FilterLevels, tail.MipCount);
        Assert.IsFalse(gpu.TryGetTextureTierRequirements(cooked, 0, credit with { NativeBytes = 1 }, out _, mipTail: true));
        Assert.IsFalse(gpu.TrySubmitTexture(cooked, 1, tail with { MipCount = FilterLevels - 1 }, out _));
        Assert.AreEqual(statistics.UploadedBytes, gpu.TextureStatistics.UploadedBytes, "Sampling and refusal upload nothing.");
        var again = GpuDevice.RenderOffscreen(gpu, 64, 64, new(9, Vector4.Zero,
            scene with { VerticalFieldOfView = 2 * MathF.Atan(1 / 4.5f), Fog = null }));
        Assert.AreEqual(0, MaximumFilterError(first!, again, 0));
        CloseFilteringDevice(gpu);
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpFilteredTerrainKeepsMappingAndNormalOrientation(bool twilight)
    {
        const int width = 320, height = 180;
        // Phase-shifted triangle waves tile without a seam and distinguish both axes and their signs.
        var ramp = CookFilterMap(TextureColorSpace.Srgb, TextureSemantic.Color, static (x, y) =>
            Pixel(Wave(x + 5), Wave(y + 11), 96));
        var normal = CookFilterMap(TextureColorSpace.Linear, TextureSemantic.Normal, static (_, _) => Pixel(176, 96, 226));
        foreach (var (phase, direction) in AxisSamplingPoses.Where(pose => IsSingleAxisPose(pose.Name)))
        foreach (var shadowed in new[] { false, true })
        {
            var (region, scene) = AxisSamplingInput(direction);
            if (shadowed)
                scene = scene with { ShadowOrigin = new(0, 0, 0) };
            var expected = Draw(filtered: false);
            var actual = Draw(filtered: true);
            // Red follows the tangent and green the bitangent. Their screen directions depend on the projection axis.
            for (var channel = 0; channel < 2; channel++)
                Assert.IsGreaterThan(40, FilterContrast(expected, channel, 32),
                    $"{phase}: channel {channel} must remain visible, otherwise its orientation is untested.");
            // At about half a texel per pixel only the bilinear interpolation of adjacent ramp steps may differ.
            Assert.IsLessThan(5.0, MeanFilterError(expected, actual, 16), $"{phase}, shadowed {shadowed}");
            Assert.IsLessThanOrEqualTo(24, MaximumFilterError(expected, actual, 16), $"{phase}, shadowed {shadowed}");
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                Assert.AreEqual(expected.DepthAt(x, y), actual.DepthAt(x, y));

            OffscreenFrame Draw(bool filtered)
            {
                using var gpu = FilteringDevice(region, filtered, twilight);
                BindFilteringMaps(gpu, ramp, normal, filtered);
                var image = GpuDevice.RenderOffscreen(gpu, width, height, new(1, Vector4.Zero, scene));
                Assert.AreEqual(shadowed, gpu.RecordedShadowPasses != 0);
                Assert.AreEqual(!filtered && !shadowed && twilight ? 1UL : 0UL, gpu.TerrainSingleAxisBindingsForTests);
                CloseFilteringDevice(gpu);
                return image;
            }
        }

        static byte Wave(int value) => (byte)(24 + Math.Abs(((value % 32) + 32) % 32 - 16) * 14);
    }

    [TestMethod]
    [DataRow("positive-z")]
    [DataRow("negative-x")]
    [DataRow("two-axis")]
    [DataRow("three-axis")]
    public void WarpFilteredTerrainHalvesMinificationError(string pose)
    {
        const int width = 160, height = 96, scale = 8;
        var noise = CookFilterMap(TextureColorSpace.Srgb, TextureSemantic.Color, static (x, y) =>
        {
            var hash = ((uint)x * 73856093u ^ (uint)y * 19349663u) * 2654435761u;
            var value = (byte)((hash >> 17 & 1) * 255);
            return Pixel(value, value, value);
        });
        var direction = AxisSamplingPoses.Single(entry => entry.Name == pose).Normal;
        var (region, scene) = AxisSamplingInput(direction);
        // Four times the fixture distance covers about four texels per pixel.
        scene = scene with
        {
            View = Matrix4x4.CreateLookAt(54 * direction, Vector3.Zero, MathF.Abs(direction.Y) > .9f ? Vector3.UnitZ : Vector3.UnitY),
            Fog = null,
        };
        var error = new double[2];
        foreach (var filtered in new[] { false, true })
        {
            using var gpu = FilteringDevice(region, filtered, twilight: true);
            BindFilteringMaps(gpu, noise, null, filtered);
            var image = GpuDevice.RenderOffscreen(gpu, width, height, new(1, Vector4.Zero, scene));
            // Each route converges to its own projection blend. Compare it with a box-filtered 64-sample reference.
            var reference = GpuDevice.RenderOffscreen(gpu, width * scale, height * scale, new(2, Vector4.Zero, scene));
            double sum = 0;
            var count = 0;
            for (var y = 34; y < 62; y++)
            for (var x = 54; x < 106; x++)
            {
                var mean = 0.0;
                for (var sy = 0; sy < scale; sy++)
                for (var sx = 0; sx < scale; sx++)
                {
                    Assert.IsLessThan(1f, reference.DepthAt(x * scale + sx, y * scale + sy));
                    mean += reference.ColorAt(x * scale + sx, y * scale + sy)[0];
                }
                sum += Math.Abs(image.ColorAt(x, y)[0] - mean / (scale * scale));
                count++;
            }
            error[filtered ? 1 : 0] = sum / count;
            CloseFilteringDevice(gpu);
        }
        Console.WriteLine(FormattableString.Invariant($"Minification error {pose}: point {error[0]:F3}, filtered {error[1]:F3}."));
        Assert.IsLessThanOrEqualTo(error[0] / 2, error[1], "The planned acceptance requires at least 50 percent less error.");
    }

    [TestMethod]
    public void WarpFilteredTerrainStaysContinuousAcrossPlaneChanges()
    {
        const int width = 320, height = 180;
        var ramp = CookFilterMap(TextureColorSpace.Srgb, TextureSemantic.Color, static (x, y) =>
            Pixel((byte)(24 + Math.Abs((x + 5) % 32 - 16) * 14), (byte)(24 + Math.Abs((y + 11) % 32 - 16) * 14), 96));
        // Major/median exchange, then median/minor exchange. Each pair straddles the selection boundary.
        foreach (var (before, after) in new[]
        {
            (new Vector3(1, .1f, .995f), new Vector3(1, .1f, 1.005f)),
            (new Vector3(1, .495f, .505f), new Vector3(1, .505f, .495f)),
        })
            Assert.IsLessThan(8.0, MeanFilterError(Draw(before), Draw(after), 16), $"{before} to {after}");

        OffscreenFrame Draw(Vector3 direction)
        {
            var (region, scene) = AxisSamplingInput(Vector3.Normalize(direction));
            using var gpu = FilteringDevice(region, filtered: true, twilight: true);
            BindFilteringMaps(gpu, ramp, null, filtered: true);
            var image = GpuDevice.RenderOffscreen(gpu, width, height, new(1, Vector4.Zero, scene));
            CloseFilteringDevice(gpu);
            return image;
        }
    }

    [TestMethod]
    public void WarpFilteredTerrainKeepsFusedSessionPipelinesSeparate()
    {
        using var session = new D3D12DeviceSession(new(true, true), useWarp: true);
        Assert.AreNotEqual(0UL, Prepare(filtered: false));
        Assert.AreNotEqual(0UL, Prepare(filtered: true), "The filtered route must not adopt the default pipelines.");
        Assert.AreEqual(0UL, Prepare(filtered: false), "The filtered route must not replace the retained default pipelines.");

        ulong Prepare(bool filtered)
        {
            using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true, session: session,
                twilightPreview: true, skyLookupPrototype: false, skySolarTable: true, skyAtlasPrefilter: true,
                fuseTerrainSky: true, flatFusedSky: false, terrainMipTailPreview: filtered);
            foreach (var style in new[] { GpuDevice.FusedTerrainStyle.Appearance, GpuDevice.FusedTerrainStyle.AppearanceShadow })
            {
                Assert.IsTrue(gpu.TryPrepareFusedTerrainSkyPipeline(exterior: false, style));
                Assert.IsTrue(gpu.TryPrepareFusedTerrainSkyPipeline(exterior: true, style));
            }
            return gpu.FusedPipelineCreationsForTests;
        }
    }

    private static TextureLimits FilterLimits { get; } = new(16_384, 16_384, 16_384, FilterEdge, FilterLevels);

    private static GpuDevice FilteringDevice(RenderMeshRegion region, bool filtered, bool twilight)
    {
        var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true, region: region,
            twilightPreview: twilight, terrainMipTailPreview: filtered);
        AssertPlanetAdapter(gpu.Adapter, true);
        return gpu;
    }

    private static void CloseFilteringDevice(GpuDevice gpu)
    {
        Assert.IsNull(gpu.CaptureDred());
        gpu.Dispose();
        AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null),
            gpu.DebugLayerEnabled);
    }

    private static void BindFilteringMaps(GpuDevice gpu, CookedTexture baseColor, CookedTexture? normal, bool filtered)
    {
        var colorReference = new MaterialTextureReference(MaterialTextureSemantic.BaseColor, baseColor.AssetId);
        var normalReference = normal is null ? null : new MaterialTextureReference(MaterialTextureSemantic.Normal, normal.AssetId);
        var palette = new MaterialPalette(1, [new(Int01Textures.Rock, new(Vector3.One, 0, 1, 1, default, 1,
            new(baseColor: colorReference, normal: normalReference)))]);
        BindMappedShadowMaterials(gpu, palette, reference => reference == colorReference ? baseColor : normal!, filtered);
    }

    private static CookedTexture CookFilterMap(TextureColorSpace colorSpace, TextureSemantic semantic, Func<int, int, uint> pixel)
    {
        const int headerBytes = 18;
        var source = new byte[headerBytes + FilterEdge * FilterEdge * sizeof(uint)];
        source[2] = 2;
        source[12] = source[14] = FilterEdge;
        source[16] = 32;
        source[17] = 0x28;
        for (var y = 0; y < FilterEdge; y++)
        for (var x = 0; x < FilterEdge; x++)
            BinaryPrimitives.WriteUInt32LittleEndian(source.AsSpan(headerBytes + (y * FilterEdge + x) * sizeof(uint)), pixel(x, y));
        Assert.AreEqual(TextureCookError.None, TextureCooker.CookTga32(source,
            new(colorSpace, semantic, FilterLevels), FilterLimits, out var texture));
        Assert.IsNotNull(texture);
        return texture;
    }

    private static uint Pixel(byte red, byte green, byte blue) => 0xff000000u | (uint)red << 16 | (uint)green << 8 | blue;

    private static double MeanFilterError(OffscreenFrame expected, OffscreenFrame actual, int border)
    {
        double sum = 0;
        for (var y = border; y < expected.Height - border; y++)
        for (var x = border; x < expected.Width - border; x++)
        for (var channel = 0; channel < 3; channel++)
            sum += Math.Abs(expected.ColorAt(x, y)[channel] - actual.ColorAt(x, y)[channel]);
        return sum / (3.0 * (expected.Width - 2 * border) * (expected.Height - 2 * border));
    }

    private static int FilterContrast(OffscreenFrame image, int channel, int border)
    {
        int low = 255, high = 0;
        for (var y = border; y < image.Height - border; y++)
        for (var x = border; x < image.Width - border; x++)
        {
            var value = image.ColorAt(x, y)[channel];
            low = Math.Min(low, value);
            high = Math.Max(high, value);
        }
        return high - low;
    }

    private static int MaximumFilterError(OffscreenFrame expected, OffscreenFrame actual, int border)
    {
        var maximum = 0;
        for (var y = border; y < expected.Height - border; y++)
        for (var x = border; x < expected.Width - border; x++)
        for (var channel = 0; channel < 3; channel++)
            maximum = Math.Max(maximum, Math.Abs(expected.ColorAt(x, y)[channel] - actual.ColorAt(x, y)[channel]));
        return maximum;
    }
}
