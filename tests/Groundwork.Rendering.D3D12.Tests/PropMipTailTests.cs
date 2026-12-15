using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Numerics;
using Groundwork.Rendering.Materials;
using Groundwork.Rendering.Passes;
using Groundwork.Rendering.Textures;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PropMaterialPlanTests
{
    private static readonly int[] PropMipTailLevels = [0, 1, 2, 3];
    [TestMethod]
    public void PropMipTailResidencyIdentityDoesNotAliasSingleMipAtTheSameSourceTier()
    {
        Assert.IsFalse(new D3D12DiagnosticsOptions().PropMipTailPreview);
        var texture = PresentationSmokeTests.PropMipTailTexture(false);
        var view = new D3D12TextureView(Guid.NewGuid(), new(1, 1, Groundwork.Voxels.PlanetLocalFrame.Create(default)), 1, 1);
        var stream = new D3D12TextureHandoff(new(8, 8, 16384, 16384, 16384, 512 * 1024, 1024 * 1024, 8));
        var reference = new MaterialTextureReference(MaterialTextureSemantic.BaseColor, texture.AssetId);
        var descriptor = new PbrMaterialDescriptor(Vector3.One, 0, .8f, 1, Vector3.Zero, 1, new(baseColor: reference));
        var target = new D3D12TextureTarget(D3D12TextureSlot.ForProp(3, reference.Semantic), 1, reference);
        Assert.IsTrue(stream.PublishMaterials(view, new(1, []), new(1, [new(3, descriptor)]), [target]));
        var credit = new D3D12TextureReservation(16384, 16384, 16384, 65536, 65536);
        Assert.AreEqual(D3D12TextureResult.Accepted, stream.TryRequestTier(view, target, new(0, 3, 10, 20), 30, credit, credit, out var first));
        Assert.AreEqual(D3D12TextureResult.Accepted, stream.TryComplete(first, texture));
        Assert.IsTrue(stream.TryTake(view, out _));
        Assert.IsTrue(stream.MarkCopySubmitted(first, new(256, 4096, 65536, 65536, 2, 1)));
        Assert.IsTrue(stream.TryInstall(first, view, out _));
        Assert.AreEqual(D3D12TextureResult.Accepted, stream.TryRequestTier(view, target, new(0, 3, 10, 20), 0, credit, credit, out var pending));
        Assert.AreEqual(D3D12TextureResult.Accepted, stream.TryComplete(pending, texture));
        Assert.IsTrue(stream.TryTake(view, out _));
        Assert.IsFalse(stream.TryKeepResident(pending, view, 2, texture.Mips.Length - 2));
        Assert.IsTrue(stream.TryGetResident(view, target.Slot, out var retained));
        Assert.AreEqual(first, retained);
        Assert.IsTrue(stream.TryKeepResident(pending, view, 2, 1));
        Assert.IsTrue(stream.Release(first));
        Assert.AreEqual(default(D3D12TextureUsage), stream.ReadUsage());
    }

    [TestMethod]
    public void PropMipTailImportsEveryInitializedRelativeSubresource()
    {
        var shape = new GpuPassShape(64, 64, 0, true, false, true, false,
            ShadowPassKind.Disabled, ShadowPassKind.Disabled, false, true, PropMaterialConstants: true,
            MaterialMaps: ImmutableArray.Create(new GpuFrameTextureImport(RenderResourceFormat.Rgba8UnormSrgb, 8, 8, 4)));
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var plan));
        Assert.IsNotNull(plan);
        var map = plan.Resources.Single(r => r.Format == RenderResourceFormat.Rgba8UnormSrgb);
        Assert.AreEqual(4, map.MipLevels);
        CollectionAssert.AreEqual(PropMipTailLevels, map.ImportedRanges
            .Where(r => r.Initialized).SelectMany(r => Enumerable.Range(r.Range.First, r.Range.Count)).Order().ToArray());
        var reads = plan.Passes.Single(p => p.Id == GpuPassPlan.Props).Inputs.Where(i => i.Resource == map.Id);
        CollectionAssert.AreEqual(PropMipTailLevels, reads
            .SelectMany(i => Enumerable.Range(i.Range.First, i.Range.Count)).Distinct().Order().ToArray());
        foreach (int levels in new[] { 0, -1, 5 })
            Assert.IsFalse(GpuPassPlan.TryCreate(shape with { MaterialMaps = ImmutableArray.Create(
                new GpuFrameTextureImport(RenderResourceFormat.Rgba8UnormSrgb, 8, 8, levels)) }, out _));
        Assert.AreEqual(1, new GpuFrameTextureImport(RenderResourceFormat.Rgba8Unorm, 8, 8).MipLevels);
    }
}

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpPropMaterialMipTailCoarseTierAccountsAllLevelsAndRetainsPredecessorOnQuotaRefusal()
    {
        var texture = PropMipTailTexture(false);
        OffscreenFrame singleTierPixels;
        // The shifted bands put both bilinear neighbours at UV .25 in the
        // same sourceMip2 colour. Higher levels average to a different colour,
        // so an erroneous absolute source-index LOD cannot pass this comparison.
        using (var singleTier = new PropUvFixture(true))
        {
            var singleTarget = singleTier.Publish(new(Vector3.One, 0, .8f, 1, Vector3.Zero, 1,
                new(baseColor: new(MaterialTextureSemantic.BaseColor, texture.AssetId))))[0];
            singleTier.Upload(singleTarget, texture, sourceMip: 2);
            Assert.AreEqual(1, singleTier.Textures.Values.Single().Import.MipLevels);
            var image = singleTier.Draw(singleTier.Capture());
            // Carry only copied managed values beyond the device's full disposal.
            var colors = new byte[image.Width * image.Height * 4];
            var depths = new float[image.Width * image.Height];
            for (int y = 0; y < image.Height; y++)
            for (int x = 0; x < image.Width; x++)
            {
                image.ColorAt(x, y).CopyTo(colors.AsSpan((y * image.Width + x) * 4, 4));
                depths[y * image.Width + x] = image.DepthAt(x, y);
            }
            singleTierPixels = new(image.Width, colors, depths);
        }
        // A D3D12 device is a singleton per adapter. Complete the first fixture's
        // clean live-object report before opening the second WARP wrapper.
        using var f = new PropUvFixture(true, propMipTailPreview: true);
        Assert.IsTrue(f.Gpu.TryGetTextureRequirements(texture, 2, out var single));
        Assert.AreEqual(1, single.MipCount, "The legacy terrain/default requirements stay one mip.");
        var credit = new D3D12TextureReservation(16384, 16384, 16384, 2 * 1024 * 1024, 4 * 1024 * 1024);
        Assert.IsTrue(f.Gpu.TryGetTextureTierRequirements(texture, 2, credit, out var tail, mipTail: true));
        Assert.AreEqual(2, tail.SourceMip);
        Assert.AreEqual(texture.Mips.Length - 2, tail.MipCount);
        Assert.AreEqual(texture.Mips.ToArray().Skip(2).Sum(m => m.ByteLength), tail.PayloadBytes);
        Assert.IsGreaterThan(single.PayloadBytes, tail.PayloadBytes);
        Assert.IsGreaterThanOrEqualTo(tail.PayloadBytes, tail.StagingBytes);
        Assert.IsLessThanOrEqualTo(2 * 1024 * 1024, tail.StagingBytes);
        var target = f.Publish(new(Vector3.One, 0, .8f, 1, Vector3.Zero, 1,
            new(baseColor: new(MaterialTextureSemantic.BaseColor, texture.AssetId))))[0];
        f.Upload(target, texture, sourceMip: 2, mipTail: true);
        var cut = f.Capture();
        var map = f.Textures.Values.Single();
        Assert.AreEqual(texture.Mips[2].Width, map.Import.Width);
        Assert.AreEqual(tail.MipCount, map.Import.MipLevels);
        var before = f.Draw(cut);
        AssertPropUvSamePixels(singleTierPixels, before);
        var statistics = f.Gpu.TextureStatistics;
        Assert.IsFalse(f.Gpu.TryGetTextureTierRequirements(texture, 2, credit with { PayloadBytes = 1 }, out _, mipTail: true));
        Assert.IsFalse(f.Gpu.TryGetTextureTierRequirements(texture, 2, credit with { StagingBytes = 1 }, out _, mipTail: true));
        Assert.IsFalse(f.Gpu.TryGetTextureTierRequirements(texture, 2, credit with { NativeBytes = 1 }, out _, mipTail: true));
        Assert.IsFalse(f.Gpu.TrySubmitTexture(texture, 1, tail with { MipCount = tail.MipCount - 1 }, out _));
        Assert.AreEqual(statistics, f.Gpu.TextureStatistics, "Denied upload must leave the resident predecessor untouched.");
        AssertPropUvSamePixels(before, f.Draw(cut));
    }

    [TestMethod]
    public void WarpPropMaterialMipTailMinifiedCutoutUsesCookedTailAndDefaultRemainsSingleMip()
    {
        var texture = PropMipTailTexture(true);
        var evidenceDirectory = Environment.GetEnvironmentVariable("GROUNDWORK_PROP_MIP_EVIDENCE_DIRECTORY");
        if (!string.IsNullOrEmpty(evidenceDirectory))
        {
            if (!Path.IsPathFullyQualified(evidenceDirectory) || Directory.Exists(evidenceDirectory) || File.Exists(evidenceDirectory))
                throw new InvalidOperationException("Mip evidence requires a fresh absolute CI output directory.");
            Directory.CreateDirectory(evidenceDirectory);
        }
        OffscreenFrame? legacy = null;
        foreach (bool preview in new[] { false, true })
        {
            using var f = new PropUvFixture(true, alphaMaskRequired: true, varyingMaskUvs: true,
                propMipTailPreview: preview);
            var target = f.Publish(new(Vector3.One, 0, .8f, 1, Vector3.Zero, 1,
                new(baseColor: new(MaterialTextureSemantic.BaseColor, texture.AssetId))), alphaMaskCutoff: .5f)[0];
            f.Upload(target, texture, mipTail: preview);
            Assert.AreEqual(preview ? texture.Mips.Length : 1, f.Textures.Values.Single().Import.MipLevels);
            var cut = f.Capture();
            var image = f.Draw(cut, eyeZ: 22);
            var paused = f.Draw(cut, eyeZ: 22);
            AssertPropUvSamePixels(image, paused);
            if (!string.IsNullOrEmpty(evidenceDirectory))
            {
                Assert.AreEqual(64, image.Width);
                Assert.AreEqual(64, image.Height);
                WriteSkyDepthBitmap(Path.Combine(evidenceDirectory,
                    preview ? "mip-cutout-tail.bmp" : "mip-cutout-legacy.bmp"), 64, 64, image);
            }
            int visible = 0, lit = 0, changed = 0;
            for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                if (image.DepthAt(x, y) < 1)
                {
                    visible++;
                    if (image.ColorAt(x, y)[0] > 4) lit++;
                }
                if (legacy is not null && !legacy.ColorAt(x, y).SequenceEqual(image.ColorAt(x, y))) changed++;
            }
            Assert.IsGreaterThan(0, visible);
            Assert.IsGreaterThan(0, lit, "Minified tail must read initialized colour, not undefined/zero subresources.");
            if (preview) Assert.IsGreaterThan(0, changed, "Genuine minified cutout must exercise the preview sampler.");
            else legacy = image;
        }
    }

    [TestMethod]
    public void WarpPropMaterialMipTailInitializesEveryNativeLevelOnOneResidentTexture()
    {
        // BC1 accepts a complete authored block chain. Solid 565 primaries give
        // distinct valid per-level sentinels, with exact sRGB endpoints zero/one.
        ushort[] colours = [0xf800, 0x07e0, 0x001f, 0xffe0, 0xf81f, 0x07ff];
        var payload = new byte[696];
        int offset = 0;
        for (int level = 0; level < colours.Length; level++)
        {
            int blocks = (Math.Max(1, 32 >> level) + 3) / 4;
            for (int block = 0; block < blocks * blocks; block++)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(offset), colours[level]);
                // Endpoint1 and all selector bits remain zero: every texel uses endpoint0.
                offset += 8;
            }
        }
        Assert.AreEqual(payload.Length, offset);
        Assert.AreEqual(TextureCookError.None, TextureCooker.CookBc1(payload, 32, 32,
            new(TextureColorSpace.Srgb, TextureSemantic.Color, 6), new(16384, 16384, 16384, 32, 6), out var cooked));
        Assert.IsNotNull(cooked);
        using var f = new PropUvFixture(true, varyingMaskUvs: true, propMipTailPreview: true, mipUvScale: 32);
        var target = f.Publish(new(Vector3.One, 0, .8f, 1, Vector3.Zero, 1,
            new(baseColor: new(MaterialTextureSemantic.BaseColor, cooked.AssetId))))[0];
        f.Upload(target, cooked, mipTail: true);
        var cut = f.Capture();
        Assert.AreEqual(6, f.Textures.Values.Single().Import.MipLevels);
        var uploaded = f.Gpu.TextureStatistics.UploadedBytes;
        // At fixed eye distance5 and quad width2, UV range32 in a64px viewport
        // gives rho=80*tan(FOV/2). Vary only the camera to request each relative LOD.
        for (int level = 0; level < colours.Length; level++)
        {
            float fov = (float)(2 * Math.Atan(Math.ScaleB(1, level) / 80));
            var image = f.Draw(cut, fieldOfView: fov);
            Assert.IsLessThan(1f, image.DepthAt(32, 32));
            var pixel = image.ColorAt(32, 32);
            bool red = (colours[level] & 0xf800) != 0;
            bool green = (colours[level] & 0x07e0) != 0;
            bool blue = (colours[level] & 0x001f) != 0;
            bool[] active = [red, green, blue];
            for (int channel = 0; channel < 3; channel++)
                if (active[channel])
                    for (int other = 0; other < 3; other++)
                        if (!active[other]) Assert.IsGreaterThan((int)pixel[other] + 8, (int)pixel[channel],
                            $"Native relative mip{level} did not expose its authored colour sentinel.");
            Assert.AreEqual(uploaded, f.Gpu.TextureStatistics.UploadedBytes, "Camera-only LOD sampling uploads nothing.");
        }
    }

    internal static CookedTexture PropMipTailTexture(bool cutout)
    {
        const int edge = 32;
        var source = new byte[18 + edge * edge * 4];
        source[2] = 2; source[12] = source[14] = edge; source[16] = 32; source[17] = 0x28;
        for (int y = 0; y < edge; y++)
        for (int x = 0; x < edge; x++)
        {
            int p = 18 + (y * edge + x) * 4;
            byte color = (byte)((((x + 4) / 8) & 1) == 0 ? 255 : 16);
            source[p] = source[p + 1] = source[p + 2] = color;
            source[p + 3] = (byte)(cutout && x < 8 ? 0 : 255);
        }
        Assert.AreEqual(TextureCookError.None, TextureCooker.CookTga32(source,
            new(TextureColorSpace.Srgb, TextureSemantic.Color, 6) { AlphaMaskCutoff = cutout ? .5f : null },
            new(source.Length, 16384, 16384, edge, 6), out var texture));
        return texture!;
    }
}
