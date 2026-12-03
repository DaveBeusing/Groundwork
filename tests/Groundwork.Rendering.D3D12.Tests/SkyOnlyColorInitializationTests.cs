using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using Groundwork.Rendering.Passes;
using TerraFX.Interop.DirectX;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    [DataRow(false, true)]
    [DataRow(true, false)]
    [DataRow(true, true)]
    public void SkyOnlyColorPlanInitializesBeforeNativeTerminals(bool readback, bool present)
    {
        var shape = new GpuPassShape(163, 97, 0, Scene: false, Sky: true, Props: false, FollowOn: false,
            ShadowPassKind.Disabled, ShadowPassKind.Disabled, Readback: readback, Present: present,
            SkyAfterOpaque: true, SkyInitializesColor: true);
        Assert.IsTrue(GpuPassPlan.TryCreate(shape, out var plan));
        Assert.IsNotNull(plan);
        var expected = new List<RenderPassId> { GpuPassPlan.DepthClear, GpuPassPlan.Sky };
        if (readback) expected.Add(GpuPassPlan.Copy);
        if (present) expected.Add(GpuPassPlan.Present);
        if (readback) expected.Add(GpuPassPlan.Readback);
        CollectionAssert.AreEqual(expected, plan.Passes.Select(pass => pass.Id).ToArray());

        var color = plan.Resources.Single(resource => resource.Format == RenderResourceFormat.Rgba8Unorm);
        var depth = plan.Resources.Single(resource => resource.Format == RenderResourceFormat.Depth32Float);
        Assert.IsFalse(color.ImportedRanges[0].Initialized);
        var cleared = plan.Passes[0].Outputs.Single();
        Assert.AreEqual(depth.Id, cleared.Resource);
        Assert.AreEqual(RenderResourceState.DepthWrite, cleared.State);
        Assert.AreEqual(RenderLoadAction.Clear, cleared.Load);
        var sky = plan.Passes[1];
        var skyDepth = sky.Inputs.Single();
        Assert.AreEqual(depth.Id, skyDepth.Resource);
        Assert.AreEqual(RenderResourceState.DepthRead, skyDepth.State);
        var output = sky.Outputs.Single();
        Assert.AreEqual(color.Id, output.Resource);
        Assert.AreEqual(RenderResourceState.ColorAttachment, output.State);
        Assert.AreEqual(RenderLoadAction.Discard, output.Load);
        Assert.AreEqual(RenderWriteCoverage.Complete, output.Coverage);
    }

    [TestMethod]
    public void SkyOnlyColorPlanRejectsUnprovedCoverage()
    {
        var shape = new GpuPassShape(163, 97, 0, Scene: false, Sky: true, Props: false, FollowOn: false,
            ShadowPassKind.Disabled, ShadowPassKind.Disabled, Readback: false, Present: true,
            SkyAfterOpaque: true, SkyInitializesColor: true);
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Scene = true }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Sky = false }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { SkyAfterOpaque = false }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Scene = true, SkyReplacesColorClear = true }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Scene = true, FollowOn = true }, out _));
        Assert.IsFalse(GpuPassPlan.TryCreate(shape with { Scene = true, PreserveColor = true }, out _));
    }

    [TestMethod]
    public void WarpSkyOnlyDirectReplacesClearAtEveryPixel() => VerifySkyOnlyColorInitialization(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaSkyOnlyDirectReplacesClearAtEveryPixel() => VerifySkyOnlyColorInitialization(false);

    private static void VerifySkyOnlyColorInitialization(bool warp)
    {
        VerifyPair(preview: true, lookup: false);
        VerifyPair(preview: true, lookup: true);
        VerifyPair(preview: false, lookup: false);

        void VerifyPair(bool preview, bool lookup)
        {
            var clearCalls = 0;
            var coveredCalls = 0;
            var clearDraws = 0;
            var coveredDraws = 0;
            var clearLedger = new ResourceDiagnostics();
            var coveredLedger = new ResourceDiagnostics();
            using var clear = Create(false, clearLedger, () => clearCalls++, () => clearDraws++);
            using var covered = Create(true, coveredLedger, () => coveredCalls++, () => coveredDraws++);
            AssertPlanetAdapter(covered.Adapter, warp);
            Assert.IsTrue(covered.DebugLayerEnabled);
            var baselineColor = new Vector4(.89f, .13f, .67f, .17f);
            var alternateColor = new Vector4(.11f, .73f, .19f, .8f);
            var poses = DirectSkyShadowPoses();
            ulong sequence = 0;
            Draw(1, 1, poses[1], expectSunlit: false);
            Draw(161, 97, poses[2], expectSunlit: true);
            Draw(163, 99, poses[3], expectSunlit: false);
            Draw(97, 161, poses[0], expectSunlit: false);
            Draw(163, 99, null, expectSunlit: false);
            Assert.IsNull(clear.CaptureDred());
            Assert.IsNull(covered.CaptureDred());
            clear.Dispose();
            covered.Dispose();
            AssertCleanDiagnostics(new(covered.Adapter, covered.DebugLayerEnabled, covered.DredEnabled,
                covered.FinalDebugSummary, null), true);

            GpuDevice Create(bool replace, ResourceDiagnostics ledger, Action colorClear, Action skyDraw) =>
                new(warp, enableDebugLayer: true, enableDred: true, twilightPreview: preview,
                    skyLookupPrototype: lookup, skySolarTable: false, replaceSkyColorClear: replace,
                    retirementHooks: new(SkyDrawRecorded: skyDraw) { ColorClearRecorded = colorClear },
                    resourceDiagnostics: ledger);

            void Draw(int width, int height, RenderSky? sky, bool expectSunlit)
            {
                var beforeClear = clearCalls;
                var beforeCovered = coveredCalls;
                var beforeClearDraw = clearDraws;
                var beforeCoveredDraw = coveredDraws;
                var mayReplace = preview && !lookup && sky.HasValue;
                var frame = new RenderFrame(++sequence, baselineColor) { Sky = sky };
                var expected = GpuDevice.RenderOffscreen(clear, width, height, frame);
                var actual = GpuDevice.RenderOffscreen(covered, width, height, frame with
                {
                    ClearColor = sky.HasValue ? alternateColor : baselineColor,
                });
                Assert.AreEqual(1, clearCalls - beforeClear);
                Assert.AreEqual(mayReplace ? 0 : 1, coveredCalls - beforeCovered);
                Assert.AreEqual(sky.HasValue ? 1 : 0, clearDraws - beforeClearDraw);
                Assert.AreEqual(sky.HasValue ? 1 : 0, coveredDraws - beforeCoveredDraw);
                if (mayReplace)
                {
                    Assert.AreEqual(expectSunlit, clear.SkySunlitSelectedForTests);
                    Assert.AreEqual(expectSunlit, covered.SkySunlitSelectedForTests);
                }
                AssertClearUses(clearLedger, 2);
                AssertClearUses(coveredLedger, mayReplace ? 1 : 2);
                for (var y = 0; y < height; y++)
                for (var x = 0; x < width; x++)
                {
                    Assert.IsTrue(expected.ColorAt(x, y).SequenceEqual(actual.ColorAt(x, y)));
                    if (sky.HasValue) Assert.AreEqual((byte)255, actual.ColorAt(x, y)[3]);
                    Assert.AreEqual(1f, expected.DepthAt(x, y));
                    Assert.AreEqual(1f, actual.DepthAt(x, y));
                }
            }
        }

        static void AssertClearUses(ResourceDiagnostics ledger, int expected)
        {
            Assert.IsTrue(ledger.TryRead(out var snapshot));
            Assert.IsTrue(snapshot.TryGetPass(GpuPassPlan.Clear, out var pass));
            Assert.AreEqual(expected, pass.ResourceUses);
        }
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaSkyOnlyColorInitializationReportsWarnings()
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_SKY_ONLY_DIAGNOSTIC") != "1")
            Assert.Inconclusive("Opt into the bounded native warning diagnostic explicitly.");

        // The persistent target uses zero as its optimized clear color. Run
        // the off-color clear last so its report cannot mask the controls.
        foreach (var (replace, arbitrary) in new[] { (false, false), (true, false), (true, true), (false, true) })
        {
            using var gpu = new GpuDevice(false, enableDebugLayer: true, enableDred: true,
                twilightPreview: true, skyLookupPrototype: false, skySolarTable: false, replaceSkyColorClear: replace);
            AssertPlanetAdapter(gpu.Adapter, false);
            Assert.IsTrue(gpu.DebugLayerEnabled);
            var before = WriteSkyOnlyDebugMessages(gpu, null);
            gpu.EnableSkyTimingForTests();
            using var target = gpu.CreateSkyTimingTargetForTests(1920, 1080);
            var color = arbitrary ? new Vector4(.89f, .13f, .67f, .17f) : Vector4.Zero;
            for (ulong sequence = 1; sequence <= 2; sequence++)
            {
                Assert.AreEqual(GpuFrameSubmitResult.Submitted,
                    gpu.TryRenderSkyTimingForTests(target, new RenderFrame(sequence, color) { Sky = DirectSkyShadowPoses()[1] }));
                var started = Stopwatch.GetTimestamp();
                while (!gpu.IsIdle)
                {
                    Assert.IsFalse(gpu.IsRemoved);
                    Assert.IsLessThan(TimeSpan.FromSeconds(10), Stopwatch.GetElapsedTime(started));
                    Thread.Sleep(1);
                }
            }
            WriteSkyOnlyDebugMessages(gpu, $"replace={replace}, arbitraryClear={arbitrary}", before);
            target.Dispose();
            Assert.IsNull(gpu.CaptureDred());
            gpu.Dispose();
            AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled, gpu.FinalDebugSummary, null), true);
        }
    }

    private static unsafe ulong WriteSkyOnlyDebugMessages(GpuDevice gpu, string? stage, ulong start = 0)
    {
        ID3D12InfoQueue* queue = null;
        if (gpu.Device->QueryInterface(__uuidof<ID3D12InfoQueue>(), (void**)&queue).Value < 0)
            return 0;
        try
        {
            var end = queue->GetNumStoredMessagesAllowedByRetrievalFilter();
            if (stage is null)
                return end;

            Console.WriteLine($"Sky-only {stage}: stored={end}, first={start}, " +
                $"discarded={queue->GetNumMessagesDiscardedByMessageCountLimit()}");
            var storage = stackalloc byte[4096];
            var written = 0;
            for (var index = start; index < end && written < 8; index++)
            {
                nuint size = 4096;
                var message = (D3D12_MESSAGE*)storage;
                if (queue->GetMessage(index, message, &size).Value < 0 || message->Severity is not
                    (D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_WARNING or
                     D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_ERROR or
                     D3D12_MESSAGE_SEVERITY.D3D12_MESSAGE_SEVERITY_CORRUPTION))
                    continue;
                var description = Marshal.PtrToStringUTF8((nint)message->pDescription,
                    checked((int)Math.Min(message->DescriptionByteLength, 4095U)))?.TrimEnd('\0');
                Console.WriteLine($"Sky-only {stage}: {(int)message->ID} {message->ID}: {description}");
                written++;
            }
            return end;
        }
        finally { queue->Release(); }
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaSkyOnlyColorInitializationCollectsPaired1080pTimings()
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_SKY_ONLY_TIMING") != "1")
            Assert.Inconclusive("Opt into the isolated sky-only clear timing fixture explicitly.");
        var output = Environment.GetEnvironmentVariable("GROUNDWORK_SKY_ONLY_OUTPUT");
        Assert.IsFalse(string.IsNullOrEmpty(output), "Use a separate output directory per run.");
        var reverse = Environment.GetEnvironmentVariable("GROUNDWORK_SKY_ONLY_TIMING_REVERSE") == "1";
        const int width = 1920, height = 1080, warmup = 40, count = 400;
        var clearCalls = 0;
        var coveredCalls = 0;
        using var clear = Create(false, () => clearCalls++);
        using var covered = Create(true, () => coveredCalls++);
        AssertPlanetAdapter(covered.Adapter, false);
        Assert.IsTrue(covered.DebugLayerEnabled);
        clear.EnableSkyTimingForTests();
        covered.EnableSkyTimingForTests();
        using var clearTarget = clear.CreateSkyTimingTargetForTests(width, height);
        using var coveredTarget = covered.CreateSkyTimingTargetForTests(width, height);
        var samples = new List<object>(count * 4 * 6);
        ulong sequence = 0;
        var poses = DirectSkyShadowPoses();
        foreach (var phase in new[] { (Name: "night", Sky: poses[0]), (Name: "twilight", Sky: poses[1]),
            (Name: "day", Sky: poses[2]), (Name: "solar-disk", Sky: poses[3]), (Name: "ground", Sky: poses[21]),
            (Name: "high-sun-limb", Sky: poses[27]) })
        for (var arm = 0; arm < 4; arm++)
        {
            var replace = (arm is 1 or 2) != reverse;
            var gpu = replace ? covered : clear;
            var target = replace ? coveredTarget : clearTarget;
            for (var index = -warmup; index < count; index++)
            {
                var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, index * .0005f);
                var sky = phase.Sky with
                {
                    EyeMeters = phase.Sky.EyeMeters + new Vector3(index * .005f, 0, 0),
                    Forward = Vector3.Transform(phase.Sky.Forward, rotation),
                    Up = Vector3.Transform(phase.Sky.Up, rotation),
                    SunDirection = Vector3.Transform(phase.Sky.SunDirection,
                        Quaternion.CreateFromAxisAngle(Vector3.UnitZ, index * .00005f)),
                };
                // Match the timing target's optimized clear value on the reference path.
                var clearColor = Vector4.Zero;
                var before = replace ? coveredCalls : clearCalls;
                Assert.AreEqual(GpuFrameSubmitResult.Submitted,
                    gpu.TryRenderSkyTimingForTests(target, new RenderFrame(++sequence, clearColor) { Sky = sky }));
                var colorClears = (replace ? coveredCalls : clearCalls) - before;
                Assert.AreEqual(replace ? 0 : 1, colorClears);
                var started = Stopwatch.GetTimestamp();
                while (!gpu.IsIdle)
                {
                    Assert.IsFalse(gpu.IsRemoved);
                    Assert.IsLessThan(TimeSpan.FromSeconds(10), Stopwatch.GetElapsedTime(started));
                    Thread.Sleep(1);
                }
                var timing = gpu.ReadSkyTimingForTests(sequence);
                Assert.IsTrue(timing.HasSky);
                Assert.IsGreaterThan(timing.PassEdges.DrawStart, timing.PassEdges.DrawEnd);
                if (index >= 0)
                    samples.Add(new { phase = phase.Name, arm, index, replace, sequence, sky, timing, colorClears,
                        sunlitVariantSelected = gpu.SkySunlitSelectedForTests });
            }
        }

        var directory = Path.GetFullPath(output!);
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "timings.json"), JsonSerializer.Serialize(new
        {
            covered.Adapter, width, height, warmup, count, order = reverse ? "BAAB" : "ABBA",
            rendererSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(typeof(GpuDevice).Assembly.Location))),
            scope = "Matched offscreen Direct GPU timings with/without standalone color clear; frame timing ends before copy.",
            samples,
        }, DirectShadowEvidenceOptions));
        WriteSkyOnlyDebugMessages(clear, "paired timing baseline before cleanup");
        WriteSkyOnlyDebugMessages(covered, "paired timing candidate before cleanup");
        clearTarget.Dispose();
        coveredTarget.Dispose();
        Assert.IsNull(clear.CaptureDred());
        Assert.IsNull(covered.CaptureDred());
        clear.Dispose();
        covered.Dispose();
        AssertCleanDiagnostics(new(covered.Adapter, covered.DebugLayerEnabled, covered.DredEnabled,
            covered.FinalDebugSummary, null), true);

        static GpuDevice Create(bool replace, Action observe) => new(false, enableDebugLayer: true,
            enableDred: true, twilightPreview: true, skyLookupPrototype: false, skySolarTable: false,
            replaceSkyColorClear: replace, retirementHooks: new(AfterSkyGpuPassDetailsRetired: (_, _, _, _, _, _) => { })
            { ColorClearRecorded = observe });
    }
}
