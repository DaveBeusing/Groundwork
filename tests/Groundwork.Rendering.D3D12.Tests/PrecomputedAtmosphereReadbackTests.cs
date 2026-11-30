using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpPrecomputedAtmosphereAgreesWithDirect() => ComparePrecomputedAtmosphere(true);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    public void NvidiaPrecomputedAtmosphereAgreesWithDirect() => ComparePrecomputedAtmosphere(false);

    private static void ComparePrecomputedAtmosphere(bool warp)
    {
        var optics = SkyFixture() with
        {
            EyeMeters = new(0, 4097, 0),
            AtmosphereRadiusMeters = 4208,
            RayleighHeightMeters = 40,
            AerosolHeightMeters = 14,
        };
        var cases = new List<(string Label, int Width, int Height, RenderSky? Sky, bool ExactFallback)>();
        foreach (var (label, elevation, haze) in new[]
        {
            ("night", -24f, .14f), ("twilight-low", -6.125f, .52f),
            ("twilight-mid", -3.375f, .82f), ("sunrise", -.125f, 1f),
            ("low-sun", 3.75f, .32f), ("day", 43f, 0f),
        })
        {
            var angle = elevation * MathF.PI / 180;
            var aerosol = 1 + .35f * haze;
            cases.Add((label, 1920, 1080, optics with
            {
                SunDirection = new(0, MathF.Sin(angle), -MathF.Cos(angle)),
                AerosolScattering = new(.002f * aerosol),
                AerosolExtinction = new(.0024f * aerosol),
                StarSeed = label == "night" ? 20261111u : 42u,
            }, false));
        }
        foreach (var (label, altitude) in new[]
        {
            ("inside-shell", 4207.99f), ("outside-shell", 4208.01f),
            ("ascent", 4146f), ("orbit", 8192f),
        })
        {
            cases.Add((label, 1280, 720, optics with
            {
                EyeMeters = new(0, 0, altitude),
                SunDirection = Vector3.Normalize(new(1, .09f, -.27f)),
                VerticalFieldOfView = 1.25f,
            }, false));
        }
        var prefilterCases = new Dictionary<string, bool>();
        if (Environment.GetEnvironmentVariable("GROUNDWORK_SKY_ATLAS_PREFILTER") == "1")
        {
            var eyeDirection = Vector3.Normalize(new Vector3(.21f, .97f, .12f));
            foreach (var (label, radius, expected) in new[]
            {
                ("below-prefilter-limit", 4207.55f, true),
                ("above-prefilter-limit", 4207.63f, false),
            })
            {
                cases.Add((label, 643, 361, optics with { EyeMeters = radius * eyeDirection }, false));
                prefilterCases.Add(label, expected);
            }

            const float tangentRadius = 4170;
            var tangentY = -MathF.Sqrt(1 - MathF.Pow(4096 / tangentRadius, 2));
            var tangentZ = -4096 / tangentRadius;
            cases.Add(("interior-ground-tangent", 645, 363, optics with
            {
                EyeMeters = new(0, tangentRadius, 0),
                Forward = new(0, tangentY, tangentZ),
                Up = new(0, -tangentZ, tangentY),
                VerticalFieldOfView = .025f,
            }, false));
            prefilterCases.Add("interior-ground-tangent", true);
            cases.Add(("aligned-interior-ground-tangent", 644, 364, cases[^1].Sky, false));

            cases.Add(("interior-solar-edge", 647, 365, optics with
            {
                SunDirection = Vector3.Normalize(new(.009f, .0003f, -1)),
                VerticalFieldOfView = .028f,
            }, false));
            prefilterCases.Add("interior-solar-edge", true);
            cases.Add(("aligned-interior-solar-edge", 648, 364, cases[^1].Sky, false));
        }
        string? traceInput = Environment.GetEnvironmentVariable("GROUNDWORK_SKY_ATLAS_TRACE_INPUT");
        if (!string.IsNullOrEmpty(traceInput))
        {
            foreach (var (phase, pose, _) in ReadRecordedSkyPhases(traceInput))
            {
                cases.Add(($"installed-{phase}", 1920, 1080, pose, false));
                var nearPose = pose with
                {
                    VerticalFieldOfView = pose.VerticalFieldOfView * 1.015f,
                    SunDirection = Vector3.Normalize(pose.SunDirection + new Vector3(.001f, -.001f, .0007f)),
                };
                cases.Add(($"near-installed-{phase}", 1277, 721, nearPose, false));
                cases.Add(($"near-installed-aligned-{phase}", 1920, 1080, nearPose, false));
                prefilterCases.Add($"installed-{phase}", AdmitsSkyPrefilter(pose));
                prefilterCases.Add($"near-installed-{phase}", AdmitsSkyPrefilter(nearPose));
                for (int step = 0; step < 8; step++)
                {
                    var label = $"moving-{phase}-{step}";
                    float change = (step - 4) * .0016f;
                    var rotation = Quaternion.CreateFromAxisAngle(pose.Up, change);
                    var movingPose = pose with
                    {
                        EyeMeters = pose.EyeMeters + new Vector3(step * .32f, 0, 0),
                        Forward = Vector3.Transform(pose.Forward, rotation),
                        SunDirection = Vector3.Normalize(pose.SunDirection + new Vector3(0, change, 0)),
                    };
                    cases.Add((label, 901, 507, movingPose, false));
                    prefilterCases.Add(label, AdmitsSkyPrefilter(movingPose));
                }

                foreach (var (suffix, yaw) in new[] { ("left", -.0004f), ("right", .0004f) })
                {
                    string label = $"installed-{phase}-{suffix}";
                    var rotation = Quaternion.CreateFromAxisAngle(pose.Up, yaw);
                    var rotatedPose = pose with
                    {
                        Forward = Vector3.Transform(pose.Forward, rotation),
                        StarSeed = 20261111,
                    };
                    cases.Add((label, 1919, 1079, rotatedPose, false));
                    prefilterCases.Add(label, AdmitsSkyPrefilter(rotatedPose));
                }
            }
        }
        var tangency = optics with
        {
            EyeMeters = new(4208, 0, 6900),
            SunDirection = Vector3.Normalize(new(1, 0, -1)),
            VerticalFieldOfView = .13f,
        };
        cases.Add(("air-limb-tangent", 641, 359, tangency, false));
        cases.Add(("ground-limb-tangent", 641, 359, tangency with { EyeMeters = new(4096, 0, 6900) }, false));
        cases.Add(("aligned-ground-limb-tangent", 644, 360, cases[^1].Sky, false));
        cases.Add(("wide-low-resolution-solar-disk", 137, 79, optics with
        {
            SunDirection = Vector3.Normalize(new(.01f, .014f, -1)),
            VerticalFieldOfView = 1.8f,
        }, false));
        cases.Add(("unknown-profile", 321, 181, optics with { RayleighHeightMeters = 40.5f }, true));
        cases.Add(("disabled", 321, 181, null, true));

        var reference = new List<OffscreenFrame>();
        var previous = Create(false);
        using (previous)
        {
            foreach (var input in cases)
                reference.Add(Read(previous, input));
        }
        AssertCleanDiagnostics(new(previous.Adapter, previous.DebugLayerEnabled, previous.DredEnabled,
            previous.FinalDebugSummary, null), true);

        var nativeSkyDraws = 0;
        var candidate = Create(true, new GpuRetirementTestHooks(SkyDrawRecorded: () => nativeSkyDraws++));
        var failures = new List<string>();
        using (candidate)
        {
            for (int pending = 0; pending < candidate.AtlasResourcesForTests.Length; pending++)
                Read(candidate, ("atlas-staging", 321, 181, optics, false));
            for (int index = 0; index < cases.Count; index++)
            {
                var input = cases[index];
                nativeSkyDraws = 0;
                Compare(input, reference[index], Read(candidate, input), failures);
                if (Environment.GetEnvironmentVariable("GROUNDWORK_SKY_SPLIT_DRAW") != "1")
                    Assert.AreEqual(input.Sky.HasValue ? 1 : 0, nativeSkyDraws, input.Label);
                if (prefilterCases.TryGetValue(input.Label, out var expectedPrefilter))
                {
                    // Inspect this diagnostic build's selected path without changing the
                    // exact renderer assembly used for the installed replay.
                    var path = typeof(GpuDevice).GetField("_recordedSkyPrefilter",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        ?? throw new InvalidOperationException("Missing prefilter submission state.");
                    Assert.AreEqual(expectedPrefilter, (bool)path.GetValue(candidate)!, input.Label);
                }
            }
            foreach (var index in new[] { 5, 2, 0 })
                Compare(cases[index], reference[index], Read(candidate, cases[index]), failures);
            Assert.AreEqual((ulong)(cases.Count + 3 - cases.Count(input => input.ExactFallback)), candidate.SkySolarTableDrawsForTests,
                "The production shader must exercise the precomputed table for every eligible frame.");
            if (!warp && Environment.GetEnvironmentVariable("GROUNDWORK_TEST_EXPECT_ATLAS_SINGLE_DRAW") == "1")
                Assert.IsGreaterThan(0UL, candidate.SkyAdaptiveSingleDrawsForTests);
            Assert.IsNull(candidate.CaptureDred());
        }
        AssertCleanDiagnostics(new(candidate.Adapter, candidate.DebugLayerEnabled, candidate.DredEnabled,
            candidate.FinalDebugSummary, null), true);
        Assert.IsEmpty(failures, string.Join(Environment.NewLine, failures));

        GpuDevice Create(bool enabled, GpuRetirementTestHooks? hooks = null)
        {
            var device = new GpuDevice(warp, enableDebugLayer: true, enableDred: true, twilightPreview: true,
                retirementHooks: hooks, skyLookupPrototype: false, skySolarTable: enabled);
            AssertPlanetAdapter(device.Adapter, warp);
            return device;
        }

        static OffscreenFrame Read(GpuDevice device, (string Label, int Width, int Height, RenderSky? Sky, bool ExactFallback) input)
            => GpuDevice.RenderOffscreen(device, input.Width, input.Height, new RenderFrame(1, Vector4.Zero) { Sky = input.Sky });

        static void Compare((string Label, int Width, int Height, RenderSky? Sky, bool ExactFallback) input,
            OffscreenFrame expected, OffscreenFrame actual, List<string> failures)
        {
            int maximum = 0, overOne = 0, alpha = 0, depth = 0;
            for (int y = 0; y < input.Height; y++)
            for (int x = 0; x < input.Width; x++)
            {
                var first = expected.ColorAt(x, y);
                var second = actual.ColorAt(x, y);
                int error = Math.Max(Math.Abs(first[0] - second[0]),
                    Math.Max(Math.Abs(first[1] - second[1]), Math.Abs(first[2] - second[2])));
                maximum = Math.Max(maximum, error);
                if (error > 1)
                {
                    overOne++;
                    if (overOne <= 4)
                        Console.WriteLine($"SKY OUTLIER {input.Label} x={x} y={y} direct={first[0]},{first[1]},{first[2]} atlas={second[0]},{second[1]},{second[2]}");
                }
                if (first[3] != second[3])
                    alpha++;
                if (expected.DepthAt(x, y) != actual.DepthAt(x, y))
                    depth++;
            }
            var description = $"{input.Label} {input.Width}×{input.Height}: RGB max {maximum}, RGB over 1 LSB {overOne}, alpha {alpha}, depth {depth}";
            Console.WriteLine(description);
            if (maximum > (input.ExactFallback ? 0 : 1) || alpha != 0 || depth != 0)
                failures.Add(description);
        }
    }

    private static bool AdmitsSkyPrefilter(RenderSky pose)
    {
        if (Environment.GetEnvironmentVariable("GROUNDWORK_SKY_ATLAS_PREFILTER") != "1")
            return false;

        var eye = pose.EyeMeters / pose.PlanetRadiusMeters;
        var shell = pose.AtmosphereRadiusMeters / pose.PlanetRadiusMeters;
        var innerShell = shell - 0.0001f;
        var outerShell = shell + 0.0001f;
        return eye.LengthSquared() < innerShell * innerShell ||
            (Environment.GetEnvironmentVariable("GROUNDWORK_TEST_EXPECT_EXTERIOR") == "1" &&
                eye.LengthSquared() > outerShell * outerShell);
    }

    private static (string Name, RenderSky Sky, string Identity)[] ReadRecordedSkyPhases(string traceInput)
    {
        const string prefix = "PACKAGE G MEASURE ";
        var poses = new Dictionary<string, (RenderSky Sky, string Identity)>(StringComparer.Ordinal);
        foreach (var line in File.ReadLines(traceInput))
        {
            if (!line.StartsWith(prefix, StringComparison.Ordinal))
                continue;

            using var document = JsonDocument.Parse(line[prefix.Length..]);
            var row = document.RootElement;
            if (row.GetProperty("kind").GetString() != "phase-input")
                continue;

            var phase = row.GetProperty("phase").GetString();
            if (phase is not ("surface" or "ascent" or "orbit"))
                continue;

            var canonical = row.GetProperty("canonicalBase64").GetBytesFromBase64();
            string identity = Convert.ToHexString(SHA256.HashData(canonical));
            Assert.AreEqual(identity, row.GetProperty("identity").GetString(), phase);
            using var state = JsonDocument.Parse(canonical);
            var sky = state.RootElement.GetProperty("Sky");
            var pose = new RenderSky(
                Vector("EyeMeters"), Vector("Forward"), Vector("Up"), Scalar("VerticalFieldOfView"),
                Scalar("PlanetRadiusMeters"), Scalar("AtmosphereRadiusMeters"),
                Scalar("RayleighHeightMeters"), Scalar("AerosolHeightMeters"),
                Vector("RayleighScattering"), Vector("AerosolScattering"),
                Vector("RayleighExtinction"), Vector("AerosolExtinction"),
                Vector("SunDirection"), Scalar("SunRadiance"), Scalar("SunAngularRadius"),
                sky.GetProperty("StarSeed").GetUInt32());
            Assert.IsTrue(poses.TryAdd(phase, (pose, identity)), $"Duplicate phase-input record: {phase}.");

            float Scalar(string field) => sky.GetProperty(field).GetSingle();
            Vector3 Vector(string field)
            {
                var value = sky.GetProperty(field);
                return new(value.GetProperty("X").GetSingle(), value.GetProperty("Y").GetSingle(),
                    value.GetProperty("Z").GetSingle());
            }
        }

        var phases = new[] { "surface", "ascent", "orbit" };
        Assert.IsTrue(phases.All(poses.ContainsKey), "Expected one hash-verified phase-input record for each phase.");
        return phases.Select(phase => (phase, poses[phase].Sky, poses[phase].Identity)).ToArray();
    }

}
