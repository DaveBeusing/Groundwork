using System.Numerics;
using Groundwork.Rendering.Materials;
using Groundwork.Rendering.Textures;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpSceneOutputComposesDecodedTerrainMaterialMaps()
    {
        OffscreenFrame? legacy = null, actual = null;
        // Reuse the complete map/shadow/fence/retirement fixture; devices are closed sequentially.
        VerifyTerrainAppearance(true, true, false, materialWitness: frame => legacy = frame);
        VerifyTerrainAppearance(true, true, false, new(1, SmoothEdges: false), frame => actual = frame);
        Assert.IsNotNull(legacy);
        Assert.IsNotNull(actual);
        AssertSceneOutputMaterialEncoding(legacy, actual);
        SaveVolumeSeamEvidence(legacy, actual, "scene-output-textured-terrain");
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpSceneOutputComposesDecodedUvMapsAndPreservesCutout(bool cutout)
    {
        var references = Render(false);
        var encoded = Render(true);
        for (var index = 0; index < references.Length; index++)
            AssertSceneOutputMaterialEncoding(references[index], encoded[index]);
        SaveVolumeSeamEvidence(references[^1], encoded[^1], cutout
            ? "scene-output-textured-prop-cutout" : "scene-output-textured-prop");

        OffscreenFrame[] Render(bool output)
        {
            using var f = new PropUvFixture(true, alphaMaskRequired: cutout, varyingMaskUvs: cutout,
                sceneColorOutput: output ? new(1, SmoothEdges: false) : null);
            var albedo = PropUvTexture(MaterialTextureSemantic.BaseColor,
                [80, 140, 180, cutout ? (byte)0 : (byte)255], [80, 140, 180, 255]);
            var normal = PropUvTexture(MaterialTextureSemantic.Normal, [128, 230, 200, 255]);
            var roughness = PropUvTexture(MaterialTextureSemantic.Roughness, [24, 24, 24, 255]);
            CookedTexture[] textures = [albedo, normal, roughness];
            var targets = f.Publish(new(Vector3.One, .2f, .8f, 1, Vector3.Zero, 1,
                new(baseColor: new(MaterialTextureSemantic.BaseColor, albedo.AssetId),
                    normal: new(MaterialTextureSemantic.Normal, normal.AssetId),
                    roughness: new(MaterialTextureSemantic.Roughness, roughness.AssetId))),
                alphaMaskCutoff: cutout ? .5f : null);
            var frames = new OffscreenFrame[3];
            for (var index = 0; index < textures.Length; index++)
            {
                var semantic = index == 0 ? MaterialTextureSemantic.BaseColor
                    : index == 1 ? MaterialTextureSemantic.Normal : MaterialTextureSemantic.Roughness;
                f.Upload(targets.Single(target => target.Reference.Semantic == semantic), textures[index]);
                frames[index] = f.Draw(f.Capture(), lightScale: .15f);
                if (index > 0)
                    AssertMaterialMapChangesShading(frames[index - 1], frames[index], semantic.ToString());
            }
            if (!cutout)
            {
                // Match decoded sRGB albedo with its linear scalar descriptor, not display-space values.
                static float Linear(byte value) => MathF.Pow((value / 255f + .055f) / 1.055f, 2.4f);
                f.Publish(new(new(Linear(80), Linear(140), Linear(180)), .2f, .8f, 1, Vector3.Zero, 1));
                var scalar = f.Draw(f.Capture(), lightScale: .15f);
                for (var y = 0; y < scalar.Height; y++)
                for (var x = 0; x < scalar.Width; x++)
                {
                    Assert.AreEqual(frames[0].DepthAt(x, y), scalar.DepthAt(x, y));
                    for (var channel = 0; channel < 3; channel++)
                        Assert.AreEqual((int)frames[0].ColorAt(x, y)[channel], (int)scalar.ColorAt(x, y)[channel], 1,
                            "Decoded albedo agrees with linear descriptor in both output routes.");
                }
            }
            if (cutout)
            {
                Assert.AreEqual(1f, frames[^1].DepthAt(24, 32), "Discarded alpha writes no depth.");
                Assert.IsLessThan(1f, frames[^1].DepthAt(40, 32), "Opaque texels remain covered.");
            }
            return frames;
        }
    }

    private static void AssertMaterialMapChangesShading(OffscreenFrame before, OffscreenFrame after, string semantic)
    {
        var difference = 0;
        for (var y = 0; y < before.Height; y++)
        for (var x = 0; x < before.Width; x++)
        {
            Assert.AreEqual(before.DepthAt(x, y), after.DepthAt(x, y));
            if (before.DepthAt(x, y) >= 1) continue;
            for (var channel = 0; channel < 3; channel++)
                difference = Math.Max(difference, Math.Abs(before.ColorAt(x, y)[channel] - after.ColorAt(x, y)[channel]));
        }
        Assert.IsGreaterThan(0, difference, semantic + " must reach actual shaded pixels in each route.");
    }

    private static void AssertSceneOutputMaterialEncoding(OffscreenFrame legacy, OffscreenFrame actual)
    {
        Assert.AreEqual(legacy.Width, actual.Width);
        Assert.AreEqual(legacy.Height, actual.Height);
        var covered = 0;
        for (var y = 0; y < legacy.Height; y++)
        for (var x = 0; x < legacy.Width; x++)
        {
            Assert.AreEqual(legacy.DepthAt(x, y), actual.DepthAt(x, y), $"Depth/coverage {x},{y}");
            Assert.AreEqual(legacy.ColorAt(x, y)[3], actual.ColorAt(x, y)[3], $"Alpha {x},{y}");
            if (legacy.DepthAt(x, y) >= 1) continue;
            covered++;
            for (var channel = 0; channel < 3; channel++)
            {
                var sample = legacy.ColorAt(x, y)[channel];
                // The fixture is deliberately below the 0.8 shoulder. Never invert clipped LDR.
                Assert.IsLessThan(203, (int)sample, $"Bounded linear material channel {x},{y}/{channel}");
                var low = Math.Max(0, (sample - .5f) / 255f);
                var high = (sample + .5f) / 255f;
                var minimum = 255 * GpuDevice.EncodeSceneColor(new(low), 1).X;
                var maximum = 255 * GpuDevice.EncodeSceneColor(new(high), 1).X;
                // R16_FLOAT scene storage plus final UNORM rounding; the legacy interval is separate.
                var value = actual.ColorAt(x, y)[channel];
                Assert.IsTrue(value >= minimum - 1 && value <= maximum + 1,
                    $"Material encoding {x},{y}/{channel}: {value} outside [{minimum - 1},{maximum + 1}]");
            }
        }
        Assert.IsGreaterThan(64, covered, "The comparison must include actual material geometry.");
    }
}
