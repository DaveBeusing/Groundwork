#pragma warning disable MSTEST0032 // Intentional fixed ABI constant assertions guard changes to the shader/vertex contract.
using System.Buffers.Binary;
using System.Numerics;
using Groundwork.Rendering.Materials;
using Groundwork.Rendering.Textures;
using Groundwork.Voxels;
namespace Groundwork.Rendering.D3D12.Tests;
[TestClass]
public sealed class PropMaterialHandoffTests
{
    private static readonly D3D12TextureReservation Credit = new(1024, 512, 4096, 65536, 65536);
    private static D3D12TextureView View() => new(Guid.NewGuid(), new(1, 1, PlanetLocalFrame.Create(default)), 1, 1);
    private static D3D12TextureHandoff Stream() => new(new(32, 32, 65536, 65536, 262144, 4194304, 4194304, 32));
    private static CookedTexture Texture(TextureSemantic semantic = TextureSemantic.Color)
    {
        Assert.AreEqual(TextureCookError.None, TextureCooker.CookBc1(new byte[8], 4, 4,
            new(semantic == TextureSemantic.Color ? TextureColorSpace.Srgb : TextureColorSpace.Linear, semantic, 1),
            new(1024, 1024, 1024, 4, 1), out var texture));
        return texture!;
    }
    private static PbrMaterialDescriptor Descriptor(MaterialTextureSet? textures = null) => new(Vector3.One, 0, 1, 1, default, 0, textures);
    [TestMethod]
    public void CombinedDomainsCompleteInReverseAndDoNotAliasFullWidthOrZeroKeys()
    {
        var view = View(); var stream = Stream(); var texture = Texture();
        var reference = new MaterialTextureReference(MaterialTextureSemantic.BaseColor, texture.AssetId);
        var descriptor = Descriptor(new(baseColor: reference));
        uint[] keys = [0, 1, 65537, uint.MaxValue];
        var props = new PropMaterialPalette(1, keys.Select(key => new PropMaterialPaletteEntry(key, descriptor)).ToArray());
        D3D12TextureTarget[] targets = [new(new(1, reference.Semantic), 1, reference),
            .. keys.Select(key => new D3D12TextureTarget(D3D12TextureSlot.ForProp(key, reference.Semantic), 1, reference))];
        Assert.AreEqual(5, targets.Select(target => target.Slot).Distinct().Count());
        Assert.IsTrue(stream.PublishMaterials(view, new(1, [new(1, descriptor)]), props, targets));
        var tickets = new D3D12TextureTicket[targets.Length];
        for (var i = 0; i < targets.Length; i++) Assert.AreEqual(D3D12TextureResult.Accepted, stream.TryRequest(view, targets[i], Credit, out tickets[i]));
        // A global visual revision preserves exact independent targets and workers.
        Assert.IsTrue(stream.PublishMaterials(view, new(2, [new(1, descriptor)]), new(2, props.Entries), targets));
        for (var i = targets.Length - 1; i >= 0; i--) Assert.AreEqual(D3D12TextureResult.Accepted, stream.TryComplete(tickets[i], texture));
        for (var i = 0; i < targets.Length; i++)
        {
            Assert.IsTrue(stream.TryTake(view, out var transfer));
            Assert.AreEqual(tickets[i], transfer.Ticket);
            Assert.IsTrue(stream.MarkCopySubmitted(transfer.Ticket));
            Assert.IsTrue(stream.TryInstall(transfer.Ticket, view, out _));
            Assert.IsTrue(stream.TryGetResident(view, targets[i].Slot, out var resident));
            Assert.AreEqual(tickets[i], resident);
        }
        Assert.AreEqual(5, stream.ReadUsage().Descriptors);
    }
    [TestMethod]
    public void PublicationRejectsConflictsCapsAndStaleCompletionsWithoutErasingCurrentCut()
    {
        var view = View(); var stream = Stream(); var texture = Texture();
        var reference = new MaterialTextureReference(MaterialTextureSemantic.BaseColor, texture.AssetId);
        var descriptor = Descriptor(new(baseColor: reference));
        var target = new D3D12TextureTarget(D3D12TextureSlot.ForProp(65537, reference.Semantic), 1, reference);
        var terrain = new MaterialPalette(1, []); var props = new PropMaterialPalette(1, [new(65537, descriptor)]);
        Assert.IsFalse(stream.PublishMaterials(view, terrain, props, [target with { Slot = target.Slot with { Material = 1 } }]));
        Assert.IsTrue(stream.PublishMaterials(view, terrain, props, [target]));
        Assert.AreEqual(D3D12TextureResult.Accepted, stream.TryRequest(view, target, Credit, out var worker));
        Assert.IsFalse(stream.PublishMaterials(view, terrain, new(2, props.Entries), [target]));
        Assert.IsFalse(stream.PublishMaterials(view, terrain, new(1, [new(65537, Descriptor())]), [target]));
        Assert.IsFalse(stream.PublishMaterials(view, new(2, [new(1, descriptor)]),
            new(2, Enumerable.Range(0, 32).Select(key => new PropMaterialPaletteEntry((uint)key, descriptor)).ToArray()), []));
        Assert.IsTrue(stream.PublishMaterials(view, new(2, []), new(2, props.Entries), [target with { Sequence = 2 }]));
        Assert.AreEqual(1, stream.ReadUsage().Workers);
        Assert.AreEqual(D3D12TextureResult.Stale, stream.TryComplete(worker, texture));
        Assert.AreEqual(default(D3D12TextureUsage), stream.ReadUsage());
    }
    [TestMethod]
    public void EveryPropSemanticRequiresExactDescriptorReferenceAndTextureBinding()
    {
        var color = Texture(); var data = Texture(TextureSemantic.Data); var normal = Texture(TextureSemantic.Normal);
        var baseColor = new MaterialTextureReference(MaterialTextureSemantic.BaseColor, color.AssetId);
        var emissive = new MaterialTextureReference(MaterialTextureSemantic.Emissive, color.AssetId);
        var roughness = new MaterialTextureReference(MaterialTextureSemantic.Roughness, data.AssetId);
        var metallic = new MaterialTextureReference(MaterialTextureSemantic.Metallic, data.AssetId);
        var ao = new MaterialTextureReference(MaterialTextureSemantic.AmbientOcclusion, data.AssetId);
        var normalMap = new MaterialTextureReference(MaterialTextureSemantic.Normal, normal.AssetId);
        MaterialTextureReference[] references = [baseColor, emissive, roughness, metallic, ao, normalMap];
        var descriptor = Descriptor(new(baseColor, emissive, roughness, metallic, ao, normalMap));
        var targets = references.Select(reference => new D3D12TextureTarget(D3D12TextureSlot.ForProp(0, reference.Semantic), 1, reference)).ToArray();
        var stream = Stream(); var view = View();
        Assert.IsTrue(stream.PublishMaterials(view, new(1, []), new(1, [new(0, descriptor)]), targets));
        for (var i = 0; i < targets.Length; i++)
        {
            Assert.AreEqual(D3D12TextureResult.Accepted, stream.TryRequest(view, targets[i], Credit, out var ticket));
            var texture = i < 2 ? color : i == 5 ? normal : data;
            Assert.AreEqual(D3D12TextureResult.Accepted, stream.TryComplete(ticket, texture));
        }
        Assert.IsFalse(stream.PublishMaterials(view, new(2, []), new(2, [new(0, Descriptor())]), targets));
    }
    [TestMethod]
    public void PropPayloadPreservesKeysFallbackAndAllSixMapOffsetsWithoutTerrainAliasing()
    {
        var descriptor = Descriptor(); var props = new PropMaterialPalette(1, [new(0, descriptor), new(uint.MaxValue, descriptor)]);
        var reference = new MaterialTextureReference(MaterialTextureSemantic.BaseColor, Texture().AssetId);
        GpuTerrainMap[] maps = [new(new(new(1, reference.Semantic), 1, reference), new(1, 1, 2, 1), default),
            new(new(D3D12TextureSlot.ForProp(0, reference.Semantic), 1, reference), new(1, 1, 7, 9), default)];
        var combined = new GpuTerrainMaterialSet(View(), new(1, [new(1, descriptor)]), [], maps, props);
        var child = combined.PropMaterials!;
        Assert.AreEqual(0, child.FindRow(0)); Assert.AreEqual(1, child.FindRow(uint.MaxValue)); Assert.AreEqual(32, child.FindRow(1));
        Assert.AreEqual(2816, GpuPropMaterialSet.ConstantStride);
        // Key zero is valid, but missing keys must never inherit any of its six maps.
        for (var offset = 48; offset <= 68; offset += 4)
            Assert.AreEqual(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(child.Payload.Slice(16 + offset, 4)));
        Assert.AreEqual(7u, BinaryPrimitives.ReadUInt32LittleEndian(child.Payload.Slice(16 + 80 + 48, 4)));
        Assert.AreEqual(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(child.Payload.Slice(16 + 80 + 52, 4)));
        Assert.AreEqual(uint.MaxValue, BinaryPrimitives.ReadUInt32LittleEndian(child.Payload.Slice(16 + 160 + 40, 4)));
        Assert.AreEqual(2u, BinaryPrimitives.ReadUInt32LittleEndian(combined.Payload.Slice(16 + 64 + 48, 4)));
        Assert.AreEqual(1, child.Maps.Length); Assert.AreEqual(9ul, child.Maps[0].Identity.Generation);
        Assert.IsFalse(combined.Matches(combined.View, combined.Palette, [], new(2, props.Entries)));
    }
    [TestMethod]
    public void MaterialBackingSharesTheNativeCeilingAndReturnsEachResourceCredit()
    {
        var stream = new D3D12TextureHandoff(new(1, 1, 1, 0, 1, 1, 100, 1));
        Assert.IsTrue(stream.TryReserveMaterialBacking(40)); Assert.IsTrue(stream.TryReserveMaterialBacking(60));
        Assert.IsFalse(stream.TryReserveMaterialBacking(1)); Assert.AreEqual(100L, stream.ReadUsage().NativeBytes);
        Assert.ThrowsExactly<InvalidOperationException>(() => stream.ReleaseMaterialBacking(41));
        stream.ReleaseMaterialBacking(40); Assert.AreEqual(60L, stream.ReadUsage().NativeBytes);
        stream.ReleaseMaterialBacking(60); Assert.AreEqual(0L, stream.ReadUsage().NativeBytes);
    }
}

#pragma warning restore MSTEST0032


