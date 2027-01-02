using System.Buffers.Binary;
using System.Numerics;
using Groundwork.Rendering.Materials;
using Groundwork.Rendering.Textures;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    /// <summary>A plate whose roughness map holds lost bumps, seen and lit from several sides. With the switch each pixel holds the light
    /// of the CPU reference, and without it the plain light.</summary>
    [TestMethod]
    [DataRow(0f, 0.6f, 0.25f, 0f)]
    [DataRow(1.2f, 0.6f, 0.25f, 0f)]
    [DataRow(-1.2f, 0.6f, 0.25f, 1f)]
    [DataRow(1.2f, 0.5f, 0.45f, 0f)]
    [DataRow(1.2f, 0.4f, 0.4f, 0f)]
    public void WarpPropMaterialBumpLightFollowsTheReference(float tilt, float roughness, float fine, float metallic)
    {
        // Slopes that take turns from texel to texel. From the second level on all texels are equal and have lost them.
        var texture = WidenedChecker(MathF.Sqrt(MathF.Pow(roughness, 4) - MathF.Pow(fine, 4)), fine);
        var level = texture.Mips[1].Offset;
        byte red = texture.Payload[level], green = texture.Payload[level + 1];
        Assert.AreEqual(roughness, red / 255f, 0.02f);
        Assert.AreEqual(fine, green / 255f, 0.01f);

        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, tilt);
        var material = new PbrMaterialDescriptor(new(0.4f, 0.3f, 0.2f), metallic, 1, 1, Vector3.Zero, 1,
            new(roughness: new(MaterialTextureSemantic.Roughness, texture.AssetId)));
        var normal = Vector3.Transform(Vector3.UnitZ, turn);
        int compared = 0, changed = 0;
        foreach (var keeps in new[] { false, true })
        {
            using var fixture = new PropUvFixture(warp: true, propMipTailPreview: true, rotation: turn);
            fixture.Upload(fixture.Publish(material with { KeepsBumpLight = keeps })[0], texture, sourceMip: 1, mipTail: true);
            var cut = fixture.Capture();
            _ = Draw(Vector3.UnitZ); // The first frame uploads the prop.
            foreach (var side in new[] { -0.9f, -0.3f, 0.3f, 0.9f })
            foreach (var height in new[] { 0f, 0.5f })
            {
                // From the mirror direction of the eye to both sides of it.
                var mirror = Vector3.Reflect(-Vector3.UnitZ, normal);
                var sun = Vector3.Normalize(mirror + side * Vector3.UnitX + height * Vector3.UnitY);
                if (Vector3.Dot(sun, normal) < 0.05f)
                    continue;
                var picture = Draw(sun);
                var full = height == 0 ? Draw(sun, full: true) : null;
                for (var y = 26; y < 38; y += 2)
                for (var x = 31; x < 34; x++)
                {
                    Assert.IsLessThan(1f, picture.DepthAt(x, y));
                    var ray = new Vector3(((x + 0.5f) / 32 - 1) * MathF.Tan(0.4f), (1 - (y + 0.5f) / 32) * MathF.Tan(0.4f), -1);
                    var view = -Vector3.Normalize(ray);
                    var color = material.BaseColor * (128 / 255f);
                    var plain = BumpLight.Evaluate(normal, view, sun, color, metallic, red / 255.0, red / 255.0);
                    var light = keeps ? BumpLight.Evaluate(normal, view, sun, color, metallic, red / 255.0, green / 255.0) : plain;
                    for (var channel = 0; channel < 3; channel++)
                    {
                        Assert.AreEqual(Math.Min(255, 255 * light[channel]), picture.ColorAt(x, y)[channel], 1.5, $"Pixel {x}, {y} sun {sun} {keeps}");
                        if (full is not null)
                            Assert.AreEqual(Math.Min(255, 255 * Math.PI * light[channel]), full.ColorAt(x, y)[channel], 3, $"Full sunlight at {x}, {y} sun {sun} {keeps}");
                    }
                    compared++;
                    changed += 255 * (light - plain).Length() > 3 ? 1 : 0;
                }
            }

            OffscreenFrame Draw(Vector3 sun, bool full = false) => fixture.DrawLit(cut, camera => camera with
            {
                TerrainShadows = false, Sunlight = new(sun, Vector3.One, default) { FullOnMaterials = full },
            });
        }
        Assert.IsGreaterThan(200, compared);
        if (fine < roughness && tilt != 0)
            Assert.IsGreaterThan(20, changed);
        if (fine == roughness)
            Assert.AreEqual(0, changed);
    }

    internal static CookedTexture WidenedChecker(float slope, float fine)
    {
        var limits = new TextureLimits(2048, 1024, 1024, 16, 5);
        var normal = Cook(TextureSemantic.Normal, (x, y) => Vector3.Normalize(new((x + y) % 2 == 0 ? slope : -slope, 0, 1)) * 0.5f + new Vector3(0.5f));
        Assert.AreEqual(TextureCookError.None, TextureCooker.WidenRoughness(normal, Cook(TextureSemantic.Data, (_, _) => new(fine)), 1, 1, limits, out var widened));
        return widened!;

        CookedTexture Cook(TextureSemantic semantic, Func<int, int, Vector3> color)
        {
            var map = new byte[18 + 4 * 16];
            (map[2], map[16], map[17]) = (2, 32, 0x28);
            BinaryPrimitives.WriteUInt16LittleEndian(map.AsSpan(12), 4);
            BinaryPrimitives.WriteUInt16LittleEndian(map.AsSpan(14), 4);
            for (var index = 0; index < 16; index++)
            {
                var value = color(index % 4, index / 4) * 255 + new Vector3(0.5f);
                (map[18 + 4 * index], map[19 + 4 * index], map[20 + 4 * index], map[21 + 4 * index]) = ((byte)value.Z, (byte)value.Y, (byte)value.X, 255);
            }
            Assert.AreEqual(TextureCookError.None, TextureCooker.CookTga32(map, new(TextureColorSpace.Linear, semantic, 3), limits, out var texture));
            return texture!;
        }
    }
}

public sealed partial class PropMaterialPlanTests
{
    [TestMethod]
    public void BumpLightTakesOnlyWidenedRoughness()
    {
        var widened = PresentationSmokeTests.WidenedChecker(0.3f, 0.3f);
        var view = new D3D12TextureView(Guid.NewGuid(), new(1, 1, Groundwork.Voxels.PlanetLocalFrame.Create(default)), 1, 1);
        var credit = new D3D12TextureReservation(16384, 16384, 16384, 65536, 65536);
        var tga = new byte[18 + 4 * 16];
        (tga[2], tga[16], tga[17], tga[12], tga[14]) = (2, 32, 0x28, 4, 4);
        Assert.AreEqual(TextureCookError.None, TextureCooker.CookTga32(tga, new(TextureColorSpace.Linear, TextureSemantic.Data, 3),
            new(1024, 1024, 1024, 16, 5), out var plain));
        Assert.AreEqual(D3D12TextureResult.Accepted, Complete(plain!, false));
        Assert.AreEqual(D3D12TextureResult.Invalid, Complete(plain!, true));
        Assert.AreEqual(D3D12TextureResult.Accepted, Complete(widened, true));

        D3D12TextureResult Complete(CookedTexture texture, bool keeps)
        {
            var stream = new D3D12TextureHandoff(new(8, 8, 16384, 16384, 16384, 512 * 1024, 1024 * 1024, 8));
            var reference = new MaterialTextureReference(MaterialTextureSemantic.Roughness, texture.AssetId);
            var target = new D3D12TextureTarget(D3D12TextureSlot.ForProp(3, reference.Semantic), 1, reference);
            Assert.IsTrue(stream.PublishMaterials(view, new(1, []), new(1, [new(3, new(Vector3.One, 0, 1, 1, Vector3.Zero, 1,
                new(roughness: reference)) { KeepsBumpLight = keeps })]), [target]));
            Assert.AreEqual(D3D12TextureResult.Accepted, stream.TryRequest(view, target, credit, out var ticket));
            return stream.TryComplete(ticket, texture);
        }
    }
}
