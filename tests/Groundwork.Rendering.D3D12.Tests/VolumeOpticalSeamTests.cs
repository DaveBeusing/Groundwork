namespace Groundwork.Rendering.D3D12.Tests;

// The oracle deliberately visits every invalid rectangle, independently of the
// shader's bounded neighbouring-bit implementation. Synthetic masks stay CPU-only.
public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void VolumeAuroraSeamOraclePreservesFullMasksAndTinyProfiles()
    {
        foreach (var (width, height) in new[] { (320, 180), (321, 181), (1920, 1080), (17, 9) })
        {
            var full = SeamMask(static (_, _) => true);
            for (int y = 0; y < height; y += 7)
            for (int x = 0; x < width; x += 7)
                Assert.AreEqual(1d, VolumeSeamWeight(full, width, height, x, y));
        }
        var tinyIsland = SeamMask(static (x, y) => x == 16 && y == 9);
        Assert.AreEqual(1d, VolumeSeamWeight(tinyIsland, 32, 18, 16, 9));
        Assert.AreEqual(0d, VolumeSeamWeight(tinyIsland, 32, 18, 15, 9));
        // Empty tile rectangles in a sub-grid-sized target must not cause vignetting.
        var visibleOnly = SeamMask(static (x, y) => x % 2 == 0 && y % 2 == 0);
        for (int y = 0; y < 9; y++)
        for (int x = 0; x < 16; x++)
            Assert.AreEqual(1d, VolumeSeamWeight(visibleOnly, 16, 9, x, y));
    }

    [TestMethod]
    public void VolumeAuroraSeamOracleCoversHolesIslandsDiagonalsAndMovingMasks()
    {
        var hole = SeamMask(static (x, y) => x != 10 || y != 8);
        Assert.AreEqual(0d, VolumeSeamWeight(hole, 320, 180, 99, 85));
        Assert.AreEqual(.15625d, VolumeSeamWeight(hole, 320, 180, 98, 85));
        Assert.AreEqual(.5d, VolumeSeamWeight(hole, 320, 180, 97, 85));
        Assert.AreEqual(1d, VolumeSeamWeight(hole, 320, 180, 95, 85));
        // L-infinity distance makes the diagonal neighbour as close as an edge neighbour.
        Assert.AreEqual(0d, VolumeSeamWeight(hole, 320, 180, 99, 79));
        Assert.AreEqual(.15625d, VolumeSeamWeight(hole, 320, 180, 98, 78));
        var island = SeamMask(static (x, y) => x == 10 && y == 8);
        Assert.AreEqual(0d, VolumeSeamWeight(island, 320, 180, 100, 85));
        Assert.AreEqual(1d, VolumeSeamWeight(island, 320, 180, 104, 85));
        var movedHole = SeamMask(static (x, y) => x != 20 || y != 8);
        Assert.AreEqual(1d, VolumeSeamWeight(movedHole, 320, 180, 99, 85));
        Assert.AreEqual(0d, VolumeSeamWeight(hole, 320, 180, 99, 85), "The oracle retains no previous-mask state.");
        // Exact ceil partitions: tile10 begins at101 in a321-wide output.
        Assert.AreEqual(0d, VolumeSeamWeight(hole, 321, 181, 100, 85));
        Assert.AreEqual(.15625d, VolumeSeamWeight(hole, 321, 181, 99, 85));
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraAndCloudSeamsPreserveActualFallbackAndPausedPixels()
        => await VerifyVolumeSeams(false);

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    public async Task WarpVolumeAuroraForegroundCloudSeamsPreserveActualFallbackAndPausedPixels()
        => await VerifyVolumeSeams(true);

    private static async Task VerifyVolumeSeams(bool foreground)
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, foregroundPreview: foreground);
        run.CaptureOpticalTiles = true;
        try
        {
            // Resize uses the existing real window owner. Its actual client extent,
            // rather than the requested outer-window dimensions, drives the oracle.
            await run.Resize(337, 220);
            foreach (var sky in foreground ? new[] { WorldForegroundSky() } :
                new[] { VolumeAuroraNativeRun.Sky(), VolumeCloudSky() })
            {
                var baseline = await run.Draw(run.Camera());
                var actual = await run.Draw(run.Camera() with { Sky = sky });
                Assert.AreEqual(foreground ? D3D12OpticalStatus.ReadyRasterForeground : D3D12OpticalStatus.ReadyRasterSky,
                    actual.Snapshot.OpticalStatus);
                Assert.IsTrue(run.OpticalTileWords.TryGetValue(actual.Sequence, out var words));
                Assert.IsNotNull(words);
                int boundary = 0, opaque = 0, unproved = 0, interiorChanged = 0, fractional = 0, fractionalChanged = 0;
                int width = actual.Pixels.Width, height = actual.Pixels.Height;
                var observation = actual.Snapshot.VolumeOpticalRasterObservation;
                Assert.IsTrue(observation.Available, "An admitted partial mask must retain its actual classifier details.");
                Assert.IsTrue(observation.FinalCounts.IsComplete);
                Assert.AreEqual(words.Sum(static word => System.Numerics.BitOperations.PopCount(word)), observation.FinalAccepted,
                    "Observed accepted sky tiles must equal the actual frame-latched mask, not foreground opaque admission.");
                Assert.AreEqual(width, observation.Width);
                Assert.AreEqual(height, observation.Height);
                Console.WriteLine($"VOLUME SEAM foreground={foreground}; actual client extent={width}x{height}; sequence={actual.Sequence}; " +
                    $"actual tile words={string.Join(',', words.Select(word => word.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)))}");
                Assert.IsTrue(width % 32 != 0 || height % 18 != 0, "Exercise nondivisible actual client partitions.");
                for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    var depth = baseline.Pixels.DepthAt(x, y);
                    Assert.AreEqual(depth, actual.Pixels.DepthAt(x, y));
                    var weight = VolumeSeamWeight(words, width, height, x, y);
                    bool same = baseline.Pixels.ColorAt(x, y).SequenceEqual(actual.Pixels.ColorAt(x, y));
                    bool certified = SeamBit(words, x * 32 / width, y * 18 / height);
                    if (depth != 1) opaque++;
                    else if (!certified) unproved++;
                    else if (weight == 0) boundary++;
                    else if (weight == 1 && !same) interiorChanged++;
                    else if (weight > 0 && weight < 1)
                    {
                        fractional++;
                        if (!same) fractionalChanged++;
                        // Any convex blend with an RGBA8 endpoint is within this interval.
                        // This verifies attenuation bounds without pretending to know the
                        // unblended optical endpoint or injecting a forged coverage mask.
                        for (int c = 0; c < 4; c++)
                        {
                            double legacy = baseline.Pixels.ColorAt(x, y)[c];
                            double value = actual.Pixels.ColorAt(x, y)[c];
                            Assert.IsTrue(value >= (1 - weight) * legacy - .501 &&
                                value <= (1 - weight) * legacy + weight * 255 + .501,
                                $"Fractional seam exceeded convex byte bounds at({x},{y}) channel{c}.");
                        }
                    }
                    // Foreground opaque pixels have their own depth/prefix proof and
                    // support weight. A sky-mask oracle must never decide their colour.
                    if ((!foreground && depth != 1) || (depth == 1 && weight == 0))
                        Assert.IsTrue(same, $"Exact opaque/unproved/boundary fallback changed at({x},{y}).");
                }
                Assert.IsGreaterThan(0, opaque);
                Assert.IsGreaterThan(0, unproved);
                Assert.IsGreaterThan(0, boundary);
                Assert.IsGreaterThan(0, fractional);
                if (sky.Clouds is not null)
                    Assert.IsGreaterThan(0, fractionalChanged, "The cloud transition band must not collapse entirely to legacy.");
                Assert.IsGreaterThan(0, interiorChanged);
                Console.WriteLine($"VOLUME SEAM foreground={foreground}; opaque={opaque}; unproved={unproved}; " +
                    $"boundary={boundary}; fractional={fractional}; fractionalChanged={fractionalChanged}; interiorChanged={interiorChanged}");
                SaveVolumeSeamEvidence(baseline.Pixels, actual.Pixels,
                    foreground ? "foreground-clouds" : sky.Clouds is null ? "aurora" : "clouds");
                var paused = await run.Draw(run.Camera() with { Sky = sky });
                AssertVolumeAuroraSame(actual.Pixels, paused.Pixels);
                CollectionAssert.AreEqual(words, run.OpticalTileWords[paused.Sequence]);
                Assert.AreEqual(1, run.Executions[actual.Sequence]);
                Assert.AreEqual(1, run.Executions[paused.Sequence]);
            }
        }
        catch (Exception primary) { LogVolumeAuroraPrimaryFailure(primary); throw; }
    }

    // These are actual GPU readbacks, never screen captures or synthetic expected images.
    // CI opts into four fixed-size BMP files for independent visual inspection.
    private static void SaveVolumeSeamEvidence(OffscreenFrame legacy, OffscreenFrame actual, string profile)
    {
        var root = Environment.GetEnvironmentVariable("GROUNDWORK_OPTICAL_SEAM_EVIDENCE");
        if (string.IsNullOrEmpty(root)) return;
        if (!Path.IsPathFullyQualified(root) || actual.Width is < 1 or > 960 || actual.Height is < 1 or > 540)
            throw new InvalidOperationException("Invalid bounded seam evidence output.");
        Directory.CreateDirectory(root);
        Save(legacy, Path.Combine(root, profile + "-legacy.bmp"));
        Save(actual, Path.Combine(root, profile + "-transition.bmp"));

        static void Save(OffscreenFrame frame, string path)
        {
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            using var writer = new BinaryWriter(stream);
            int payloadBytes = checked(frame.Width * frame.Height * 4);
            writer.Write((ushort)0x4d42); writer.Write(checked(54 + payloadBytes));
            writer.Write(0); writer.Write(54); writer.Write(40);
            writer.Write(frame.Width); writer.Write(-frame.Height);
            writer.Write((ushort)1); writer.Write((ushort)32);
            writer.Write(0); writer.Write(payloadBytes);
            writer.Write(0); writer.Write(0); writer.Write(0); writer.Write(0);
            for (int y = 0; y < frame.Height; y++)
            for (int x = 0; x < frame.Width; x++)
            {
                var rgba = frame.ColorAt(x, y);
                writer.Write(rgba[2]); writer.Write(rgba[1]); writer.Write(rgba[0]); writer.Write(rgba[3]);
            }
        }
    }
    private static uint[] SeamMask(Func<int, int, bool> certified)
    {
        var words = new uint[18];
        for (int y = 0; y < 18; y++)
        for (int x = 0; x < 32; x++)
            if (certified(x, y)) words[y] |= 1u << x;
        return words;
    }

    private static bool SeamBit(uint[] words, int x, int y) => (words[y] & (1u << x)) != 0;

    private static double VolumeSeamWeight(uint[] words, int width, int height, int x, int y)
    {
        if (!SeamBit(words, x * 32 / width, y * 18 / height)) return 0;
        int radius = Math.Min(16, (Math.Min(width / 32, height / 18) - 1) / 2);
        if (radius <= 0) return 1;
        double distance = double.PositiveInfinity, px = x + .5, py = y + .5;
        for (int ty = 0; ty < 18; ty++)
        for (int tx = 0; tx < 32; tx++)
        {
            if (SeamBit(words, tx, ty)) continue;
            int left = (tx * width + 31) / 32, right = ((tx + 1) * width + 31) / 32;
            int top = (ty * height + 17) / 18, bottom = ((ty + 1) * height + 17) / 18;
            if (left == right || top == bottom) continue;
            double dx = Math.Max(Math.Max(left - px, px - right), 0);
            double dy = Math.Max(Math.Max(top - py, py - bottom), 0);
            distance = Math.Min(distance, Math.Max(dx, dy));
        }
        double t = Math.Clamp(Math.Max(distance - .5, 0) / radius, 0, 1);
        return t * t * (3 - 2 * t);
    }
}
