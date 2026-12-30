using System.Numerics;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    // EXPERIMENT, never merged as is. Clouds, aurora and fog in a smaller image than the terrain.
    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    [DataRow("day", .1f, false)]
    [DataRow("day", .3f, true)]
    [DataRow("night", .1f, true)]
    [DataRow("night", .3f, false)]
    public async Task WarpScaledEffectsLeaveNoSeamAtMountainEdges(string light, float rise, bool west)
    {
        await using var run = await VolumeAuroraNativeRun.Start(true, naturalProfile: true, foregroundPreview: true, naturalWidth: 4,
            naturalSelectionCenter: new(16, 4136.744680851064, 16), preparedGroundFog: GroundFogFootprint, sceneColor: PlainSceneOutput,
            distantRange: 400);
        await run.Resize(960, 540);
        var name = $"scaled-{light}-{(int)(rise * 10)}-{(west ? "west" : "east")}";
        // Every pixel marches its own ray: the best possible picture.
        run.Gpu.EffectMaximumPixels = int.MaxValue;
        var exact = await run.Draw(View(8, temporal: false));
        Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, exact.Snapshot.OpticalStatus, $"Refused: {exact.Snapshot.VolumeOpticalReason}.");
        int width = exact.Pixels.Width, height = exact.Pixels.Height;
        var (small, tall) = ScaledExtent(run.Gpu, width, height);
        var comparison = new ScaledEffectComparison(name, width, height, small, tall, .08f, 450);
        var plain = await run.Draw(View(8, temporal: false, media: false));
        int covered = 0, edgeSky = 0;
        for (var y = 0; y < height; y++)
        for (var x = 0; x < width; x++)
        {
            if (exact.Pixels.DepthAt(x, y) < 1 || !comparison.NearEdge(exact.Pixels, x, y)) continue;
            edgeSky++;
            if (!plain.Pixels.ColorAt(x, y).SequenceEqual(exact.Pixels.ColorAt(x, y))) covered++;
        }
        Console.WriteLine($"SCALED {name} sky at edges={edgeSky}, with media={covered}");
        Assert.IsGreaterThan(edgeSky / 2, covered, "The media must reach the edges of the mountains, or this test proves nothing.");
        // The current route at full size shows which errors the temporal clouds have on their own.
        var today = exact;
        run.Gpu.EffectMaximumPixels = int.MaxValue;
        for (var frame = 0; frame <= 8; frame++) today = await run.Draw(View(frame));
        // The factor of a maximised window of 5120x2054 over the current limit.
        await run.AwaitIdle();
        ScaledExtent(run.Gpu, width, height);
        var scaled = exact;
        for (var frame = 0; frame <= 8; frame++)
        {
            scaled = await run.Draw(View(frame));
            Assert.AreEqual(D3D12OpticalStatus.ReadyRasterForeground, scaled.Snapshot.OpticalStatus, $"Refused: {scaled.Snapshot.VolumeOpticalReason}.");
        }
        comparison.Check(exact.Pixels, today.Pixels, scaled.Pixels);

        VolumeCamera View(int frame, bool temporal = true, bool media = true)
        {
            var turn = rise + .0005f * frame;
            var natural = run.NaturalSky(west, turn);
            if (light == "day") natural = natural with { SunDirection = Vector3.Normalize(new Vector3(.5f, .6f, .3f)) };
            var sky = LayeredForegroundSky(natural);
            // As in the game. Without this the sky right above a far mountain has no proof and shows no clouds.
            sky = sky with { Optical = sky.Optical!.Value with { ClearDepthIsSky = true } };
            if (light == "day") sky = sky with { CloudLighting = sky.CloudLighting!.Value with { SunRadiance = new(3f, 2.8f, 2.5f) } };
            return run.NaturalCamera(west, turn) with { FarPlane = 450, Sky = !media ? sky with
                { CloudLayers = null, CloudLighting = null, Optical = null, Aurora = null, GroundFog = null } : temporal ? WithTemporalClouds(sky) : sky };
        }
    }

    private static (int Width, int Height) ScaledExtent(GpuDevice gpu, int width, int height)
    {
        gpu.EffectMaximumPixels = (int)(width * (long)height / 5.07);
        return gpu.EffectExtent(width, height);
    }

    [TestMethod, TestCategory("WindowsDesktopSmoke")]
    [DataRow(300f, -.7f, "orbit")]
    [DataRow(88f, -.2f, "inside")]
    [DataRow(125f, -.3f, "above")]
    public void WarpScaledEffectsLeaveNoSeamAtTheLimbOfThePlanet(float altitude, float slope, string name)
    {
        const int width = 960, height = 540;
        using var gpu = SessionGlobeDevice(diagnostics: false);
        var frame = SessionGlobeFrame(altitude, slope);
        frame = frame with { Sky = frame.Sky!.Value with { Aurora = WithGlobeAurora(frame, 1).Sky!.Value.Aurora } };
        var layered = WithGlobeLayers(frame, GlobeLayers);
        var temporal = layered with { Sky = WithTemporalClouds(layered.Sky!.Value) };
        gpu.EffectMaximumPixels = int.MaxValue;
        var exact = RenderSessionGlobe(gpu, layered, D3D12OpticalStatus.ReadyRasterForeground, width, height);
        var today = exact;
        for (var index = 0; index < 6; index++) today = RenderSessionGlobe(gpu, temporal, D3D12OpticalStatus.ReadyRasterForeground, width, height);
        gpu.EffectMaximumPixels = (int)(width * height / 5.07);
        var scaled = exact;
        for (var index = 0; index < 6; index++) scaled = RenderSessionGlobe(gpu, temporal, D3D12OpticalStatus.ReadyRasterForeground, width, height);
        var (small, tall) = gpu.EffectExtent(width, height);
        var scene = frame.Scene!.Value;
        new ScaledEffectComparison("scaled-globe-" + name, width, height, small, tall, scene.NearPlane, scene.FarPlane).Check(exact, today, scaled);
        CloseFilteringDevice(gpu);
    }

    private sealed class ScaledEffectComparison(string name, int width, int height, int small, int tall, float near, float far)
    {
        internal double SeamBias { get; private set; }

        // Steps of the displayed 8-bit image, apart for pixels within two pixels of an edge in the depth.
        internal (int Edge, int Other) Report(string route, OffscreenFrame full, OffscreenFrame actual)
        {
            var steps = new[] { new long[256], new long[256] };
            long opaque = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                Assert.AreEqual(full.DepthAt(x, y), actual.DepthAt(x, y));
                if (full.DepthAt(x, y) < 1) opaque++;
                var group = NearEdge(full, x, y) ? 0 : 1;
                var error = 0;
                for (var channel = 0; channel < 3; channel++)
                    error = Math.Max(error, Math.Abs(full.ColorAt(x, y)[channel] - actual.ColorAt(x, y)[channel]));
                steps[group][error]++;
            }
            SeamBias = Bias(full, actual);
            Console.WriteLine($"SCALED {name} {route} bias={SeamBias:0.00} {width}x{height} from {small}x{tall}; opaque={(double)opaque / width / height:P1}; " +
                $"edge {Describe(steps[0])}; other {Describe(steps[1])}; own rays at most={OwnRays(full):P2}");
            return (Percentile(steps[0], .001), Percentile(steps[1], .001));
        }

        static string Describe(long[] steps)
        {
            var total = Math.Max(1, steps.Sum());
            return $"n={steps.Sum()} mean={steps.Select((count, step) => (double)count * step).Sum() / total:0.000} p99={Percentile(steps, .01)} " +
                $"p99.9={Percentile(steps, .001)} max={Array.FindLastIndex(steps, count => count > 0)}";
        }
        static int Percentile(long[] steps, double share)
        {
            double above = 0, limit = steps.Sum() * share;
            var step = 255;
            while (step > 0 && (above += steps[step]) <= limit) step--;
            return step;
        }
        internal bool NearEdge(OffscreenFrame frame, int x, int y)
        {
            var centre = Distance(frame.DepthAt(x, y));
            for (var dy = -2; dy <= 2; dy++)
            for (var dx = -2; dx <= 2; dx++)
            {
                int px = Math.Clamp(x + dx, 0, width - 1), py = Math.Clamp(y + dy, 0, height - 1);
                var other = Distance(frame.DepthAt(px, py));
                if (other > centre * 1.5 || centre > other * 1.5) return true;
            }
            return false;
        }
        double Distance(float depth) => depth == 1 ? 1e9 : near * (double)far / (far - depth * (double)(far - near));

        // Repeats the choice of EffectScale.hlsli: the share of pixels without a usable small pixel.
        double OwnRays(OffscreenFrame frame)
        {
            var depths = new float[small, tall];
            for (var y = 0; y < tall; y++)
            for (var x = 0; x < small; x++)
            {
                int lowX = x * width / small, lowY = y * height / tall;
                int highX = Math.Min(((x + 1) * width + small - 1) / small, Math.Min(lowX + 4, width));
                int highY = Math.Min(((y + 1) * height + tall - 1) / tall, Math.Min(lowY + 4, height));
                var farthest = ((x + y) & 1) != 0;
                var chosen = farthest ? 0f : 1f;
                for (var py = lowY; py < highY; py++)
                for (var px = lowX; px < highX; px++)
                    chosen = farthest ? Math.Max(chosen, frame.DepthAt(px, py)) : Math.Min(chosen, frame.DepthAt(px, py));
                depths[x, y] = chosen;
            }
            long own = 0;
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                double px = (x + .5) * small / width - .5, py = (y + .5) * tall / height - .5, weights = 0;
                int lowX = (int)Math.Floor(px), lowY = (int)Math.Floor(py);
                var depth = frame.DepthAt(x, y);
                var mixed = false;
                for (var tap = 0; tap < 4; tap++)
                {
                    int ox = tap & 1, oy = tap >> 1;
                    var other = depths[Math.Clamp(lowX + ox, 0, small - 1), Math.Clamp(lowY + oy, 0, tall - 1)];
                    if (other < 1 != depth < 1) { mixed = true; continue; }
                    var weight = (ox == 1 ? px - lowX : 1 - px + lowX) * (oy == 1 ? py - lowY : 1 - py + lowY);
                    if (depth < 1)
                    {
                        var t = Math.Clamp((Math.Abs(Math.Log(Distance(depth) / Distance(other))) - .1) / .4, 0, 1);
                        weight *= 1 - t * t * (3 - 2 * t);
                        mixed |= t == 1;
                    }
                    weights += weight;
                }
                // At most this many: neighbours that agree still serve an edge.
                if (mixed || weights < .01) own++;
            }
            return (double)own / width / height;
        }

        // Largest mean error of one kind of pixel along sixteen pixels of an edge.
        private double Bias(OffscreenFrame full, OffscreenFrame actual)
        {
            var sums = new Dictionary<(int, int, bool), (double Sum, int Count)>();
            for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
            {
                if (!NearEdge(full, x, y)) continue;
                var key = (x / 16, y / 16, full.DepthAt(x, y) < 1);
                var (sum, count) = sums.GetValueOrDefault(key);
                for (var channel = 0; channel < 3; channel++) sum += (actual.ColorAt(x, y)[channel] - full.ColorAt(x, y)[channel]) / 3d;
                sums[key] = (sum, count + 1);
            }
            return sums.Values.Where(value => value.Count >= 16).Select(value => Math.Abs(value.Sum / value.Count)).DefaultIfEmpty().Max();
        }

        internal void Check(OffscreenFrame exact, OffscreenFrame today, OffscreenFrame scaled)
        {
            SaveVolumeSeamEvidence(exact, scaled, name);
            Report("today ", exact, today);
            // The temporal clouds err at edges on their own.
            var usual = SeamBias;
            var (edge, other) = Report("scaled", exact, scaled);
            // A seam is a line of pixels that are all too bright or all too dark. Softer clouds err to both sides, everywhere.
            Assert.IsLessThanOrEqualTo(Math.Max(3, usual), SeamBias, "A line along the edge is too bright or too dark.");
            Assert.IsLessThanOrEqualTo(Math.Max(8, other + 2), edge, "Pixels at edges must not stand out from the sky around.");
        }
    }
}
