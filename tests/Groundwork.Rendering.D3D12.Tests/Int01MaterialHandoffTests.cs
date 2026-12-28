using Groundwork.Rendering.Materials;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class Int01MaterialHandoffTests
{
    // Managed accounting controls, not measured native allocation sizes.
    private const long MapBytes = 65_536;
    private const long MaterialBytes = 65_536;
    private static readonly D3D12TextureReservation Credit = new(512, 0, 512, MapBytes, MapBytes);

    [TestMethod]
    public void MixedMaterialResidentsSurviveRebaseAndCoverageChangesAtExactBudget()
    {
        var assets = new Int01Textures();
        var targets = Targets(assets.Palette);
        var view = View();
        var stream = Stream(view, targets.Length, targets.Length);
        var original = Install(stream, view, assets, targets);
        Assert.IsTrue(stream.TryReserveMaterialBacking(MaterialBytes));
        var usage = stream.ReadUsage();
        Assert.AreEqual(new D3D12TextureUsage(0, 0, 0, 8, 0, 0, 0, 0, 9 * MapBytes), usage);
        Assert.IsFalse(stream.TryReserveMaterialBacking(1));
        Assert.IsTrue(view.View.Frame.TryRebase(new(24, 0, 0), out var frame));

        var rebased = view with { View = new(view.View.RendererEpoch, view.View.View + 1, frame) };
        var nextCoverage = rebased with { CoverageGeneration = rebased.CoverageGeneration + 1 };
        var edited = nextCoverage with { TerrainRevision = nextCoverage.TerrainRevision + 1,
            CoverageGeneration = nextCoverage.CoverageGeneration + 1 };
        foreach (var next in new[] { rebased, nextCoverage, edited })
        {
            Assert.IsTrue(stream.PublishTerrainAppearance(next, assets.Palette, targets));
            Assert.IsFalse(stream.TryCaptureTerrainAppearance(view, new D3D12TerrainTextureBinding[8], out _, out _));
            var snapshot = Capture(stream, next, assets.Palette);
            CollectionAssert.AreEqual(original, snapshot);
            foreach (var binding in snapshot)
            {
                Assert.IsTrue(stream.IsCurrent(binding.Resident!.Value, next));
                Assert.IsFalse(stream.IsCurrent(binding.Resident.Value, view));
                Assert.AreEqual(D3D12TextureResult.Coalesced, stream.TryRequest(next, binding.Target, Credit, out _));
                Assert.AreEqual(D3D12TextureResult.Stale, stream.TryRequest(view, binding.Target, Credit, out _));
            }
            Assert.IsFalse(stream.HasReady(next));
            Assert.AreEqual(usage, stream.ReadUsage(), "A view change must not reserve another map or material backing.");
            view = next;
        }

        Assert.AreNotEqual(assets.Palette.Resolve(Int01Textures.Rock).Textures.BaseColor,
            assets.Palette.Resolve(Int01Textures.Ore).Textures.BaseColor);
        Assert.AreSame(MaterialTextureSet.Empty, assets.Palette.Resolve(Int01Textures.OrbitProxy).Textures);
        Assert.IsFalse(targets.Any(t => t.Slot.Material == Int01Textures.OrbitProxy));
        stream.Close();
        foreach (var binding in original)
            Assert.IsTrue(stream.Release(binding.Resident!.Value));
        stream.ReleaseMaterialBacking(MaterialBytes);
        Assert.AreEqual(default, stream.ReadUsage());
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ReplacementAfterRebaseKeepsSnapshotAndPredecessorCreditUntilRelease(bool descriptorLimited)
    {
        var assets = new Int01Textures();
        var targets = Targets(assets.Palette);
        var view = View();
        // Leave headroom in the other resource so each row independently exercises its ceiling.
        var stream = Stream(view, descriptorLimited ? 8 : 9, descriptorLimited ? 9 : 8);
        var original = Install(stream, view, assets, targets);
        Assert.IsTrue(stream.TryReserveMaterialBacking(MaterialBytes));
        var usage = stream.ReadUsage();
        var rock = assets.Palette.Resolve(Int01Textures.Rock);
        var ore = assets.Palette.Resolve(Int01Textures.Ore);
        var replacement = new PbrMaterialDescriptor(rock.BaseColor, rock.Metallic, rock.Roughness,
            rock.AmbientOcclusion, rock.Emissive, rock.NormalStrength,
            new(baseColor: ore.Textures.BaseColor, normal: rock.Textures.Normal,
                roughness: rock.Textures.Roughness, metallic: rock.Textures.Metallic));
        var palette = new MaterialPalette(2, assets.Palette.Entries.ToArray()
            .Select(e => e.MaterialId == Int01Textures.Rock ? new MaterialPaletteEntry(e.MaterialId, replacement) : e).ToArray());
        var index = Array.FindIndex(targets, t => t.Slot == new D3D12TextureSlot(Int01Textures.Rock, MaterialTextureSemantic.BaseColor));
        Assert.IsGreaterThanOrEqualTo(0, index);
        var old = original[index];
        targets[index] = old.Target with { Sequence = old.Target.Sequence + 1, Reference = ore.Textures.BaseColor! };
        Assert.IsTrue(view.View.Frame.TryRebase(new(24, 0, 0), out var frame));
        var next = view with { View = new(view.View.RendererEpoch, view.View.View + 1, frame) };
        Assert.IsTrue(stream.PublishTerrainAppearance(next, palette, targets));
        var pending = Capture(stream, next, palette);
        Assert.IsNull(pending[index].Resident, "The replacement uses numeric fallback until its own map is ready.");
        Assert.AreEqual(old, original[index], "A held snapshot must retain its original target and ticket.");
        Assert.AreEqual(rock, assets.Palette.Resolve(Int01Textures.Rock));
        Assert.IsFalse(stream.ShouldKeepResident(old.Resident!.Value, next));
        Assert.IsFalse(stream.TryGetResident(next, old.Target.Slot, out _));
        for (var i = 0; i < targets.Length; i++)
            if (i != index)
                Assert.AreEqual(original[i], pending[i], "Unrelated maps must keep their exact resident identity.");
        Assert.AreEqual(usage, stream.ReadUsage(), "Invalidation alone must not release predecessor credit.");
        Assert.AreEqual(D3D12TextureResult.Quota, stream.TryRequest(next, targets[index], Credit, out _));
        Assert.AreEqual(usage, stream.ReadUsage());

        // The render owner supplies retirement; this managed test does not simulate a GPU fence.
        Assert.IsTrue(stream.Release(old.Resident.Value));
        Assert.IsFalse(stream.Release(old.Resident.Value));
        Assert.AreEqual(usage with { Descriptors = 7, NativeBytes = usage.NativeBytes - MapBytes }, stream.ReadUsage());
        var installed = Upload(stream, next, assets, targets[index]);
        var current = Capture(stream, next, palette);
        Assert.AreEqual(installed, current[index].Resident);
        Assert.AreNotEqual(old.Resident.Value, installed);
        Assert.AreEqual(usage, stream.ReadUsage());
        Assert.AreEqual(old, original[index]);
        stream.Close();
        foreach (var binding in current)
            Assert.IsTrue(stream.Release(binding.Resident!.Value));
        stream.ReleaseMaterialBacking(MaterialBytes);
        Assert.AreEqual(default, stream.ReadUsage());
    }

    private static D3D12TextureView View() => new(Guid.NewGuid(), new(1, 1, PlanetLocalFrame.Create(default)), 1, 1);

    private static D3D12TextureHandoff Stream(D3D12TextureView view, int descriptors, int mapCapacity)
    {
        var stream = new D3D12TextureHandoff(new(8, 9, Credit.SourceBytes, 0, Credit.PayloadBytes,
            Credit.StagingBytes, mapCapacity * MapBytes + MaterialBytes, descriptors));
        stream.BindOwner(view.World, () => { }, view.View.RendererEpoch, retainTerrainResidents: true);
        return stream;
    }

    private static D3D12TerrainTextureBinding[] Install(D3D12TextureHandoff stream, D3D12TextureView view,
        Int01Textures assets, D3D12TextureTarget[] targets)
    {
        Assert.HasCount(8, targets);
        Assert.IsTrue(stream.PublishTerrainAppearance(view, assets.Palette, targets));
        foreach (var target in targets)
            Upload(stream, view, assets, target);
        return Capture(stream, view, assets.Palette);
    }

    private static D3D12TextureTicket Upload(D3D12TextureHandoff stream, D3D12TextureView view,
        Int01Textures assets, D3D12TextureTarget target)
    {
        Assert.AreEqual(D3D12TextureResult.Accepted, stream.TryRequest(view, target, Credit, out var ticket));
        Assert.AreEqual(D3D12TextureResult.Accepted, stream.TryComplete(ticket, assets[target.Reference]));
        Assert.IsTrue(stream.TryTake(view, out var transfer));
        Assert.AreEqual(ticket, transfer.Ticket);
        Assert.AreEqual(target, transfer.Target);
        Assert.IsTrue(stream.MarkCopySubmitted(ticket));
        Assert.IsTrue(stream.TryInstall(ticket, view, out var predecessor));
        Assert.AreEqual(default, predecessor);
        return ticket;
    }

    private static D3D12TerrainTextureBinding[] Capture(D3D12TextureHandoff stream, D3D12TextureView view, MaterialPalette expected)
    {
        var bindings = new D3D12TerrainTextureBinding[8];
        Assert.IsTrue(stream.TryCaptureTerrainAppearance(view, bindings, out var palette, out var count));
        Assert.AreSame(expected, palette);
        Assert.AreEqual(bindings.Length, count);
        return bindings;
    }

    private static D3D12TextureTarget[] Targets(MaterialPalette palette) => palette.Entries.ToArray()
        .SelectMany(entry => new[] { entry.Descriptor.Textures.BaseColor, entry.Descriptor.Textures.Normal,
                entry.Descriptor.Textures.Roughness, entry.Descriptor.Textures.Metallic }
            .OfType<MaterialTextureReference>().Select(map => new D3D12TextureTarget(new(entry.MaterialId, map.Semantic), 1, map)))
        .ToArray();
}
