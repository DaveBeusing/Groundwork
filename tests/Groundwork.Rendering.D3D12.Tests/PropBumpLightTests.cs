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
        // Every level holds the same two values, so the picture does not depend on the mip.
        var map = new byte[18 + 4 * 16];
        (map[2], map[16], map[17]) = (2, 32, 0x28);
        BinaryPrimitives.WriteUInt16LittleEndian(map.AsSpan(12), 4);
        BinaryPrimitives.WriteUInt16LittleEndian(map.AsSpan(14), 4);
        byte red = (byte)MathF.Round(roughness * 255), green = (byte)MathF.Round(fine * 255);
        for (var index = 18; index < map.Length; index += 4)
            (map[index], map[index + 1], map[index + 2], map[index + 3]) = (0, green, red, 255);
        Assert.AreEqual(TextureCookError.None, TextureCooker.CookTga32(map, new(TextureColorSpace.Linear, TextureSemantic.Data, 3),
            new(1024, 1024, 1024, 16, 5), out var texture));

        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, tilt);
        var material = new PbrMaterialDescriptor(new(0.4f, 0.3f, 0.2f), metallic, 1, 1, Vector3.Zero, 1,
            new(roughness: new(MaterialTextureSemantic.Roughness, texture!.AssetId)));
        var normal = Vector3.Transform(Vector3.UnitZ, turn);
        int compared = 0, changed = 0;
        foreach (var keeps in new[] { false, true })
        {
            using var fixture = new PropUvFixture(warp: true, propMipTailPreview: true, rotation: turn);
            fixture.Upload(fixture.Publish(material with { KeepsBumpLight = keeps })[0], texture, mipTail: true);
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
                        Assert.AreEqual(Math.Min(255, 255 * light[channel]), picture.ColorAt(x, y)[channel], 1.5, $"Pixel {x}, {y} sun {sun} {keeps}");
                    compared++;
                    changed += 255 * (light - plain).Length() > 3 ? 1 : 0;
                }
            }

            OffscreenFrame Draw(Vector3 sun) => fixture.DrawLit(cut, camera => camera with { TerrainShadows = false, Sunlight = new(sun, Vector3.One, default) });
        }
        Assert.IsGreaterThan(200, compared);
        if (fine < roughness && tilt != 0)
            Assert.IsGreaterThan(20, changed);
        if (fine == roughness)
            Assert.AreEqual(0, changed);
    }
}
