using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Groundwork.InterfaceAtlasCooker;
using Groundwork.Rendering.UserInterface;

namespace Groundwork.Rendering.Tests.UserInterface;

[TestClass]
public sealed class InterfaceAtlasCookerTests
{
    // The same on every operating system. Another value needs a higher AtlasCooker.Version, unless the recipe or font changed.
    private const string ExpectedSha256 = "2c2832eee4fa293b2a30067fce05000d48d9ca3efa708037c1ca12ba9f4e10be";

    [TestMethod]
    public void TheSameRecipeGivesTheSameBytesAndNamesItsSources()
    {
        var first = InterfaceArtFixture.Cooked;
        var second = AtlasCooker.Cook(InterfaceArtFixture.Open("interface-recipe.json"), InterfaceArtFixture.Open);
        CollectionAssert.AreEqual(first.File, second.File);
        CollectionAssert.AreEqual(first.Manifest, second.Manifest);
        Assert.AreEqual(ExpectedSha256, Hash(first.File));

        using var manifest = JsonDocument.Parse(first.Manifest);
        var root = manifest.RootElement;
        Assert.AreEqual(AtlasCooker.Version, root.GetProperty("toolVersion").GetInt32());
        Assert.AreEqual(ExpectedSha256, root.GetProperty("outputSha256").GetString());
        var font = root.GetProperty("fonts")[0];
        Assert.AreEqual("OFL-1.1", font.GetProperty("license").GetString());
        Assert.AreEqual(Hash(InterfaceArtFixture.Open("Barlow-Medium.ttf")), font.GetProperty("sha256").GetString());

        static string Hash(byte[] data) => Convert.ToHexStringLower(SHA256.HashData(data));
    }

    [TestMethod]
    [DataRow("M4 4H20V20H4Z", 256)]
    [DataRow("m4,4h16v16h-16z", 256)]
    [DataRow("M4 20 L20 20 20 4 4 4", 256)]
    [DataRow("M4 4H20V20H4ZM8 8V16H16V8Z", 192)]
    [DataRow("M2 12A10 10 0 0 0 22 12A10 10 0 0 0 2 12Z", 314.16)]
    [DataRow("M2 12A10 10 0 1 1 12 22L12 12Z", 235.62)]
    [DataRow("M2 12a10 10 0 0110-10L12 12z", 78.54)]
    [DataRow("M2 12a10 5 0 1020 0a10 5 0 10-20 0z", 157.08)]
    [DataRow("M4 20Q12-4 20 20Z", 128)]
    [DataRow("M4 12Q8 4 12 12T20 12V20H4Z", 128)]
    [DataRow("M4 20C4 4 20 4 20 20Z", 153.6)]
    public void PathsFillTheirArea(string path, double expected)
    {
        var art = CookIcon(path);
        Assert.IsTrue(art.TryGetIcon("icon", out var icon));
        var area = InterfaceArtFixture.Draw([icon.Draw(8, 8, 96, Vector4.One)], art.Atlas, 112, 112).Sum() / 16;
        Assert.AreEqual(expected, area, expected * 0.006);
    }

    [TestMethod]
    public void CornersStaySharpFarAboveTheSizeOfTheAtlas()
    {
        Assert.IsTrue(InterfaceArtFixture.Art.TryGetIcon("square", out var square));
        // The box has 24 units, so the square covers pixels 64 to 319.
        var image = InterfaceArtFixture.Draw([square.Draw(0, 0, 384, Vector4.One)], InterfaceArtFixture.Art.Atlas, 384, 384);
        foreach (var (inside, outside) in new[] { ((66, 66), (61, 66)), ((317, 66), (322, 66)), ((66, 317), (66, 322)), ((317, 317), (322, 317)) })
        {
            Assert.IsGreaterThan(0.95f, image[inside.Item2 * 384 + inside.Item1], $"{inside}");
            Assert.IsLessThan(0.05f, image[outside.Item2 * 384 + outside.Item1], $"{outside}");
        }
    }

    [TestMethod]
    public void AStrokeHasItsWidthAndRoundEnds()
    {
        Assert.IsTrue(InterfaceArtFixture.Art.TryGetIcon("check", out var check));
        var area = InterfaceArtFixture.Draw([check.Draw(0, 0, 96, Vector4.One)], InterfaceArtFixture.Art.Atlas, 96, 96).Sum() / 16;
        // Two lines, two half discs and the gusset of the round joint, minus the overlap inside of it.
        var lines = (Math.Sqrt(72) + Math.Sqrt(244)) * 2.5 + Math.PI * 1.25 * 1.25;
        Assert.AreEqual(lines, area, lines * 0.03);
    }

    [TestMethod]
    [DataRow("M4 4H20V20H4ZM8 8H16V16H8Z", "direction of its outline")]
    [DataRow("M4 4 X 3", "unknown")]
    [DataRow("M4", "needs a number")]
    [DataRow("4 4", "needs a command")]
    [DataRow("M4 4A3 2 30 0 0 9 9", "rotated")]
    [DataRow("", "empty")]
    public void InvalidPathsAreRejected(string path, string reason) =>
        StringAssert.Contains(Assert.ThrowsExactly<InvalidDataException>(() => CookIcon(path)).Message, reason);

    [TestMethod]
    public void ACharacterThatTheFontDoesNotHaveIsRejected()
    {
        var recipe = Encoding.UTF8.GetString(InterfaceArtFixture.Open("interface-recipe.json")).Replace("\"2212\"", "\"2212\", \"2603\"", StringComparison.Ordinal);
        var error = Assert.ThrowsExactly<InvalidDataException>(() => AtlasCooker.Cook(Encoding.UTF8.GetBytes(recipe), InterfaceArtFixture.Open));
        StringAssert.Contains(error.Message, "2603");
    }

    [TestMethod]
    public void DamagedFilesAreRejected()
    {
        var file = InterfaceArtFixture.Cooked.File;
        var atlas = InterfaceArtFixture.Art.Atlas;
        var header = file.Length - atlas.Width * atlas.Height * InterfaceAtlas.BytesPerTexel;
        for (var length = 0; length < header; length += 97)
            Assert.ThrowsExactly<InvalidDataException>(() => InterfaceArt.Read(file.AsSpan(0, length)));
        Assert.ThrowsExactly<InvalidDataException>(() => InterfaceArt.Read(file.AsSpan(0, file.Length - 1)));
        Assert.ThrowsExactly<InvalidDataException>(() => InterfaceArt.Read([.. file, 0]));

        // No changed byte of the description may cause anything but a clean refusal.
        for (var index = 0; index < header; index += 13)
        {
            var damaged = file.ToArray();
            damaged[index] ^= 0xff;
            try
            {
                InterfaceArt.Read(damaged);
            }
            catch (InvalidDataException)
            {
            }
        }
    }

    private static InterfaceArt CookIcon(string path)
    {
        var recipe = new
        {
            texelsPerEm = 48, distanceRange = 6, width = 128,
            icons = new[] { new { name = "icon", path, box = 24, source = "test", license = "Apache-2.0" } },
        };
        return InterfaceArt.Read(AtlasCooker.Cook(JsonSerializer.SerializeToUtf8Bytes(recipe), InterfaceArtFixture.Open).File);
    }
}
