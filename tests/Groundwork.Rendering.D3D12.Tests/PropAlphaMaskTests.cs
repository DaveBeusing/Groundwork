#pragma warning disable MSTEST0032 // Fixed material ABI and no-depth-write values are intentional contract assertions.
using System.Buffers.Binary;
using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Groundwork.Rendering.Assets;
using Groundwork.Rendering.Materials;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class PropAlphaMaskContractTests
{
    [TestMethod]
    public void MaskUsesExistingPaddingAndOnlyExactPropBaseColorReference()
    {
        var reference = new MaterialTextureReference(MaterialTextureSemantic.BaseColor, "sha256:" + new string('a', 64));
        var other = new MaterialTextureReference(MaterialTextureSemantic.BaseColor, "sha256:" + new string('b', 64));
        var descriptor = new PbrMaterialDescriptor(Vector3.One, 0, 1, 1, Vector3.Zero, 0, new(baseColor: reference));
        var palette = new PropMaterialPalette(1, [new(65537, descriptor) { AlphaMaskCutoff = .5f }]);
        var target = new D3D12TextureTarget(D3D12TextureSlot.ForProp(65537, MaterialTextureSemantic.BaseColor), 1, reference);
        var map = new GpuTerrainMap(target, new(7, 3, 5, 11), default);
        var set = new GpuPropMaterialSet(palette, [map]);
        Assert.AreEqual(80, GpuPropMaterialSet.RowBytes);
        Assert.AreEqual(2816, GpuPropMaterialSet.ConstantStride);
        Assert.AreEqual(0u, BinaryPrimitives.ReadUInt32LittleEndian(set.Payload.Slice(16 + 76, 4)));
        Assert.AreEqual(0x80000000u | BitConverter.SingleToUInt32Bits(.5f),
            BinaryPrimitives.ReadUInt32LittleEndian(set.Payload.Slice(16 + 80 + 76, 4)));
        Assert.IsTrue(set.HasAlphaMask(65537));
        Assert.IsFalse(set.HasAlphaMask(1));
        Assert.IsTrue(set.TryGetAlphaMaskMap(65537, out var exact));
        Assert.AreEqual(map, exact);
        foreach (var invalid in new[]
        {
            map with { Target = target with { Reference = other } },
            map with { Target = target with { Slot = new(1, MaterialTextureSemantic.BaseColor) } },
            map with { Target = target with { Slot = D3D12TextureSlot.ForProp(1, MaterialTextureSemantic.BaseColor) } },
        })
            Assert.IsFalse(new GpuPropMaterialSet(palette, [invalid]).TryGetAlphaMaskMap(65537, out _));
        Assert.IsFalse(new GpuPropMaterialSet(palette, []).TryGetAlphaMaskMap(65537, out _));
        Assert.IsFalse(new GpuPropMaterialSet(new(1, [new(65537, descriptor)]), [map]).TryGetAlphaMaskMap(65537, out _));
    }
}

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void PropAlphaMaskAssetsRequireBothCompleteOpaqueAttributeStreams()
    {
        var mesh = RenderMesh.Create([new(-1, -1, 0), new(1, -1, 0), new(1, 1, 0), new(-1, 1, 0)], [0, 1, 2, 0, 2, 3]);
        var asset = new D3D12PropAsset(new(1, 65537, 2, 40, 20, 24), mesh, mesh) { AlphaMaskRequired = true };
        D3D12PropCells Cells(D3D12PropAsset item) => new(new(1, 1, 1, 1, 2), 1, 42, 1, [item]);
        Assert.ThrowsExactly<ArgumentException>(() => Cells(asset));
        Assert.ThrowsExactly<ArgumentException>(() => Cells(asset with { NearAttributes = PropMaskAttributes(false) }));
        var complete = asset with { NearAttributes = PropMaskAttributes(false), FarAttributes = PropMaskAttributes(true) };
        _ = Cells(complete);
        Assert.ThrowsExactly<ArgumentException>(() => Cells(complete with { Transparent = true }));
    }

    [TestMethod]
    public void WarpPropAlphaMaskClipsColorAndDepthAcrossLodsRebaseAndMissingBindings() => VerifyPropAlphaMask(true);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public void HardwarePropAlphaMaskClipsColorAndDepthAcrossLodsRebaseAndMissingBindings() => VerifyPropAlphaMask(false);

    private static void VerifyPropAlphaMask(bool warp)
    {
        using var f = new PropUvFixture(warp, alphaMaskRequired: true, varyingMaskUvs: true);
        var absent = f.Draw(null, expectedDraws: 0);
        Assert.AreEqual(1f, absent.DepthAt(32, 32));
        var texture = PropUvTexture(MaterialTextureSemantic.BaseColor, [0, 255, 0, 0], [0, 255, 0, 255]);
        var descriptor = new PbrMaterialDescriptor(Vector3.One, 0, .8f, 1, Vector3.Zero, 1,
            new(baseColor: new(MaterialTextureSemantic.BaseColor, texture.AssetId)));
        var targets = f.Publish(descriptor, alphaMaskCutoff: .5f);
        var pending = f.Draw(f.Capture(), expectedDraws: 0);
        AssertPropUvSamePixels(absent, pending);
        f.Upload(targets[0], texture);
        var cut = f.Capture();
        var near = f.Draw(cut);
        Assert.AreEqual(1f, near.DepthAt(24, 32), "Discarded alpha must not write canonical depth.");
        Assert.IsTrue(near.ColorAt(24, 32).SequenceEqual(absent.ColorAt(24, 32)));
        Assert.IsLessThan(1f, near.DepthAt(40, 32));
        Assert.IsGreaterThan((int)near.ColorAt(40, 32)[0] + 8, (int)near.ColorAt(40, 32)[1]);
        AssertPropUvSamePixels(near, f.Draw(cut, originX: 8));
        // Far GWVA deliberately mirrors U, so these assertions also require actual far-LOD selection.
        var far = f.Draw(cut, eyeZ: 22);
        Assert.IsLessThan(1f, far.DepthAt(30, 32));
        Assert.AreEqual(1f, far.DepthAt(33, 32));
        SavePropUvArtifact(near, $"{(warp ? "warp" : "hardware")}-alpha-mask-near");
        SavePropUvArtifact(far, $"{(warp ? "warp" : "hardware")}-alpha-mask-far");
        var retained = f.Textures.Single();
        Assert.IsTrue(f.Gpu.TryReleaseTexture(retained.Value.Identity));
        Assert.IsTrue(f.Stream.Release(retained.Key));
        Assert.IsTrue(f.Textures.Remove(retained.Key));
        var stale = f.Draw(cut, expectedDraws: 0);
        AssertPropUvSamePixels(absent, stale);
    }

    [TestMethod]
    public void WarpPropAlphaMaskNeverUsesOpaqueFallbackForPsoOrContractMismatch()
    {
        var texture = PropUvTexture(MaterialTextureSemantic.BaseColor, [0, 255, 0, 255]);
        var descriptor = new PbrMaterialDescriptor(Vector3.One, 0, .8f, 1, Vector3.Zero, 1,
            new(baseColor: new(MaterialTextureSemantic.BaseColor, texture.AssetId)));
        foreach (var failure in new[] { "pso", "entry-opaque", "asset-opaque" })
        {
            using var f = new PropUvFixture(true, alphaMaskRequired: failure != "asset-opaque", varyingMaskUvs: true);
            var target = f.Publish(descriptor, alphaMaskCutoff: failure == "entry-opaque" ? null : .5f);
            f.Upload(target[0], texture);
            if (failure == "pso")
                typeof(GpuDevice).GetField("_propMaterialUnavailable", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(f.Gpu, true);
            var skipped = f.Draw(f.Capture(), expectedDraws: 0);
            Assert.AreEqual(1f, skipped.DepthAt(32, 32), failure);
        }
        // Existing opaque assets still use their ordinary numeric fallback without a material snapshot.
        using var opaque = new PropUvFixture(true);
        Assert.IsLessThan(1f, opaque.Draw(null).DepthAt(32, 32));
    }

    [TestMethod]
    public void WarpPropAlphaMaskSkippedGroupPreservesFollowingOpaqueReferenceOffset()
    {
        OffscreenFrame control;
        using (var opaqueOnly = new PropUvFixture(true, alphaMaskRequired: true,
            followingOpaque: true, includeLeadingMask: false))
            control = opaqueOnly.Draw(null);

        using var withLeadingMask = new PropUvFixture(true, alphaMaskRequired: true, followingOpaque: true);
        // Both models are selected. Model1/material65537 sorts before model2/material65538, but the
        // first asset has no required mask snapshot. Only the later blue opaque quad may draw.
        var actual = withLeadingMask.Draw(null, expectedDraws: 1, expectedInstances: 2);
        Assert.AreEqual(1f, actual.DepthAt(9, 32), "The skipped left mask must not become an opaque quad.");
        Assert.IsTrue(actual.ColorAt(9, 32).SequenceEqual(control.ColorAt(9, 32)));
        Assert.IsLessThan(1f, actual.DepthAt(55, 32), "The later opaque instance must retain its right-hand placement.");
        Assert.IsGreaterThan((int)actual.ColorAt(55, 32)[0] + 128, (int)actual.ColorAt(55, 32)[2]);
        Assert.AreEqual(control.DepthAt(55, 32), actual.DepthAt(55, 32));
        // A reset reference offset would draw the blue mesh at the skipped mask's position.
        // Compare every colour/depth sample against the independently rendered opaque-only control.
        AssertPropUvSamePixels(control, actual);
        SavePropUvArtifact(actual, "warp-alpha-mask-skipped-before-opaque");
    }

    private static CookedVertexAttributes PropMaskAttributes(bool mirrored, float uvScale = 1)
    {
        var bytes = new byte[16 + 4 * 36];
        "GWVA"u8.CopyTo(bytes);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(8), 4);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(12), 7);
        Vector2[] uvs = [new(0, 0), new(1, 0), new(1, 1), new(0, 1)];
        for (var i = 0; i < 4; i++)
        {
            MemoryMarshal.Write(bytes.AsSpan(16 + i * 12), Vector3.UnitZ);
            var uv = uvs[i];
            if (mirrored) uv.X = 1 - uv.X;
            uv *= uvScale;
            MemoryMarshal.Write(bytes.AsSpan(16 + 48 + i * 8), uv);
            MemoryMarshal.Write(bytes.AsSpan(16 + 48 + 32 + i * 16), new Vector4(mirrored ? -1 : 1, 0, 0, mirrored ? -1 : 1));
        }
        Assert.AreEqual(CookedAssetReadError.None, CookedVertexAttributesReader.Read(bytes,
            Convert.ToHexStringLower(SHA256.HashData(bytes)), 4, new(bytes.Length, bytes.Length, 4), out var result));
        return result!;
    }
}
#pragma warning restore MSTEST0032
