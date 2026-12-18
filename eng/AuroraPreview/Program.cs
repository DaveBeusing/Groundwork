using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Groundwork.Core;
using Groundwork.Platform.Windows;
using Groundwork.Rendering;
using Groundwork.Rendering.D3D12;
using Groundwork.Rendering.Optics;

namespace Groundwork.AuroraPreview;

internal static class Program
{
    private const float PlanetRadius = 4096;
    private const double FixedStep = 1.0 / 60;

    private static async Task<int> Main(string[] args)
    {
        try
        {
            var options = Options.Parse(args);
            if (options.Help)
            {
                PrintHelp();
                return 0;
            }
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("This source preview requires Windows x64 and D3D12.");
            return await RunAsync(options);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"Aurora preview failed: {error.Message}");
            return 1;
        }
    }

    private static async Task<int> RunAsync(Options options)
    {
        // Process-local opt-in, set before the render owner constructs its device.
        Environment.SetEnvironmentVariable("GROUNDWORK_OPTICAL_PREVIEW", "1");
        Environment.SetEnvironmentVariable("GROUNDWORK_TWILIGHT_PREVIEW", "1");
        var timing = new RuntimeTimingLimits(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(2));
        var quota = new ResourceQuota(1, 8,
            new JobQuota(2, 1, 2, 2, 2, 2, 2, 4096, 4096, 4096),
            new DiagnosticQuota(4, 8192, 12, 32768, 4, 4, 64, 1024));
        var budget = new ProcessResourceBudget(new ProcessResourceLimits(1, quota));
        using var reservation = budget.TryReserveRuntime(quota)
            ?? throw new InvalidOperationException("The preview runtime reservation was denied.");
        var runtime = RuntimeSafetyAuthority.Create(TimeProvider.System, timing, reservation);
        var context = new EngineModuleContext(TimeProvider.System, timing, runtime.Reporter, runtime.StopControl);
        using var cancellation = new CancellationTokenSource();
        ConsoleCancelEventHandler cancel = (_, input) => { input.Cancel = true; cancellation.Cancel(); };
        Console.CancelKeyPress += cancel;
        await using var window = new WindowsHostModule(
            new WindowsHostOptions($"Groundwork Aurora Source Preview (Unqualified) — initial clouds: {CloudName(options.Clouds)} / C cycles / Space pause", 960, 540, 128),
            runtime.UiWake, runtime.RuntimeOwnership);
        // The fixed geometry is created/uploaded once. Camera, activity and time never rebuild it.
        var meshes = BuildReferenceGeometry();
        await using var renderer = D3D12Renderer.CreateWithMeshes(window, runtime.RuntimeOwnership, meshes,
            new D3D12DiagnosticsOptions(true, true) { EnableResourceSnapshots = true },
            options.Warp, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10));
        var camera = new PreviewCamera(options);
        var simulationSeconds = options.Time % AuroraField.AnimationPeriodSeconds;
        var paused = options.Paused;
        var activity = options.Activity;
        var clouds = options.Clouds;
        var exitCode = 0;
        try
        {
            using var startup = CancellationTokenSource.CreateLinkedTokenSource(cancellation.Token);
            startup.CancelAfter(TimeSpan.FromSeconds(40));
            await window.InitializeAsync(context, startup.Token);
            await window.StartAsync(startup.Token);
            await renderer.InitializeAsync(context, startup.Token);
            await renderer.StartAsync(startup.Token);
            var diagnostics = renderer.ReadDiagnostics();
            Console.WriteLine("Groundwork source preview — unqualified; independent from WYU and any installed build.");
            PrintHelp();
            Console.WriteLine($"Adapter: {diagnostics.Adapter?.Description}; debug={diagnostics.DebugLayerEnabled}; DRED={diagnostics.DredEnabled}.");
            Console.WriteLine($"Seed={options.Seed}; initial simulation seconds={options.Time.ToString("R", CultureInfo.InvariantCulture)}; activity={activity}; quality={options.Quality}; light={options.LightSamples}/{options.LightDensityQuality}; clouds={CloudName(clouds)}; lighting={options.Lighting}.");
            var started = Stopwatch.GetTimestamp();
            var previous = started;
            var lastStatus = started;
            double accumulator = 0;
            ulong sequence = 0;
            ulong droppedCatchupTicks = 0;
            var stop = false;
            using var heartbeat = new PeriodicTimer(TimeSpan.FromSeconds(FixedStep));
            while (!stop && !cancellation.IsCancellationRequested)
            {
                var host = window.Read();
                var renderState = renderer.Read();
                if (host.Phase is HostWindowPhase.Closing or HostWindowPhase.Closed ||
                    renderState.Lifecycle is RendererLifecycle.Stopping or RendererLifecycle.Stopped ||
                    (runtime.State.Read().Conditions & SafetyCondition.TerminalStop) != 0)
                    break;
                if (options.Seconds > 0 && Stopwatch.GetElapsedTime(started).TotalSeconds >= options.Seconds)
                    break;
                var input = window.Capture();
                foreach (var transition in input.Events)
                {
                    if (transition.Kind != InputEventKind.Pressed) continue;
                    switch (transition.Control)
                    {
                        case InputControl.Escape: stop = true; break;
                        case InputControl.Space: paused = !paused; break;
                        case InputControl.R: simulationSeconds = options.Time % AuroraField.AnimationPeriodSeconds; break;
                        case InputControl.C:
                            clouds = clouds switch { null => CloudShape.Cumulus, CloudShape.Cumulus => CloudShape.Stratus,
                                CloudShape.Stratus => CloudShape.Cirrus, CloudShape.Cirrus => CloudShape.Cumulonimbus, _ => null };
                            Console.WriteLine($"Clouds={CloudName(clouds)}; lighting={options.Lighting}.");
                            break;
                        case InputControl.F1: camera.Surface(options.Seed, simulationSeconds, activity); break;
                        case InputControl.F2: camera.Orbit(); break;
                        case InputControl.LeftBracket: activity = Math.Clamp(activity - .05f, 0, 1); break;
                        case InputControl.RightBracket: activity = Math.Clamp(activity + .05f, 0, 1); break;
                    }
                }
                if (stop) break;
                var now = Stopwatch.GetTimestamp();
                accumulator += Math.Min(Stopwatch.GetElapsedTime(previous, now).TotalSeconds, .25);
                previous = now;
                var steps = 0;
                while (accumulator >= FixedStep && steps < 8)
                {
                    if (!paused) simulationSeconds += FixedStep;
                    camera.Step(input, (float)FixedStep);
                    accumulator -= FixedStep;
                    steps++;
                }
                // Bound catch-up work. This source preview slows rather than inventing elapsed simulation ticks.
                if (accumulator >= FixedStep)
                {
                    droppedCatchupTicks += (ulong)(accumulator / FixedStep);
                    accumulator %= FixedStep;
                }
                if (renderState.Surface == RenderSurfaceState.Drawable)
                {
                    camera.GetView(out var eye, out var forward, out var up, out var fieldOfView);
                    var scene = new RenderScene(Matrix4x4.Identity, Vector4.One,
                        Matrix4x4.CreateLookTo(eye, forward, up), fieldOfView, .5f, PlanetRadius * 32);
                    var sunDirection = options.Lighting switch
                    {
                        "day" => Vector3.Normalize(eye + Vector3.UnitZ * PlanetRadius),
                        "twilight" => Vector3.UnitZ,
                        _ => -Vector3.Normalize(eye),
                    };
                    var daylight = options.Lighting == "day" ? 8f : options.Lighting == "twilight" ? 3f : 0f;
                    var sky = new RenderSky(eye, forward, up, fieldOfView, PlanetRadius, PlanetRadius + 344,
                        64, 32, Vector3.Zero, Vector3.Zero,
                        new Vector3(.00025f, .0005f, .001f), new Vector3(.0001f),
                        sunDirection, daylight, .01f, options.Seed)
                    {
                        Celestial = new(Quaternion.Identity, 2, .3f),
                        Aurora = new(Quaternion.Identity, simulationSeconds, options.Seed, activity, 64, 96, 4),
                        Clouds = CreateCloudProfile(clouds, options.Seed, simulationSeconds) is { } cloud ? cloud with
                            { SourceRadiancePerMeter = options.Lighting == "authored" ? cloud.SourceRadiancePerMeter : Vector3.Zero } : null,
                        CloudLighting = clouds is null || options.Lighting == "authored" ? null : new CloudIllumination(
                            sunDirection, new(daylight, daylight * .95f, daylight * .85f),
                            options.Lighting == "night" ? new(.002f, .003f, .006f) : new(.5f, .7f, 1), .9f, 800, options.LightSamples) { LightDensityQuality = options.LightDensityQuality },
                        Optical = new(1, options.Quality) { ReferenceBody = true, SceneOrigin = new PropPoint(0, 0, 0) },
                    };
                    var result = renderer.TrySubmit(new RenderFrame(++sequence, new(0, 0, 0, 1), scene) { Sky = sky });
                    if (result is RenderSubmissionResult.InvalidFrame or RenderSubmissionResult.StaleSequence)
                        throw new InvalidOperationException($"The preview generated an invalid submission: {result}.");
                }
                if (Stopwatch.GetElapsedTime(lastStatus).TotalSeconds >= 1)
                {
                    lastStatus = Stopwatch.GetTimestamp();
                    var actual = renderer.TryReadResourceDiagnostics(out var snapshot)
                        ? $"actual={snapshot.OpticalStatus}, submitted frame={snapshot.FrameSequence}, fence={snapshot.DrawFence}"
                        : "actual status not yet published";
                    Console.WriteLine($"t={simulationSeconds:F3}s paused={paused} view={camera.Mode} altitude={camera.Altitude:F1}m activity={activity:F2} clouds={CloudName(clouds)}; {actual}; presented={renderer.Read().LastPresentedSequence}; dropped catch-up ticks={droppedCatchupTicks}.");
                }
                if (!await heartbeat.WaitForNextTickAsync(cancellation.Token)) break;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Ctrl+C still follows the same ordered stop and native cleanup.
        }
        finally
        {
            Console.CancelKeyPress -= cancel;
            runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try { await renderer.StopAsync(cleanup.Token); }
            catch (Exception error) { Console.Error.WriteLine($"Renderer stop failed: {error.Message}"); exitCode = 1; }
            try { await window.StopAsync(cleanup.Token); }
            catch (Exception error) { Console.Error.WriteLine($"Window stop failed: {error.Message}"); exitCode = 1; }
            var settlement = runtime.SettleStop();
            var state = renderer.Read();
            var diagnostics = renderer.ReadDiagnostics();
            Console.WriteLine($"Stop: settlement={settlement}; fault={state.FirstFault}; incomplete={state.IncompleteCleanup}; device removal={diagnostics.DeviceRemoval}.");
            if (diagnostics.DebugMessages is { } messages)
            {
                Console.WriteLine($"Debug: warnings={messages.Warnings}, errors={messages.Errors}, corruption={messages.Corruption}, live child objects={messages.LiveChildObjects}, report HRESULT={messages.LiveObjectReportResult}.");
                foreach (var detail in messages.Details) Console.WriteLine($"Debug detail: {detail}");
                if (messages.Warnings != 0 || messages.Errors != 0 || messages.Corruption != 0 || messages.LiveChildObjects is > 0)
                    exitCode = 1;
            }
            if (settlement != ShutdownSettlement.Released || state.FirstFault is not null ||
                state.IncompleteCleanup || diagnostics.DeviceRemoval is not null || window.Failure is not null)
                exitCode = 1;
        }
        return exitCode;
    }

    private static void PrintHelp()
    {
        Console.WriteLine("Space pause/resume; C cycles clouds off/cumulus/stratus/cirrus/cumulonimbus; F1 surface; F2 orbit; arrows turn; PageUp/PageDown continuous altitude; [/] activity; R reset time; Esc close.");
        Console.WriteLine("Arguments: --seed <uint> --time <seconds> --activity <0..1> --clouds <off|cumulus|stratus|cirrus|cumulonimbus> --lighting <day|twilight|night|authored> --quality <64|128> --light-samples <1..8> --light-density <full|shape> --seconds <1..3600> --paused --warp --help.");
        Console.WriteLine("This is a fixed-geometry Groundwork source diagnostic. Clouds optionally use bounded sun/sky single scattering and finite self-shadowing. No WYU world, hazards, package pin or installed qualification is changed.");
    }

    private static string CloudName(CloudShape? shape) => shape switch
    {
        CloudShape.Cumulus => "cumulus",
        CloudShape.Stratus => "stratus",
        CloudShape.Cirrus => "cirrus",
        CloudShape.Cumulonimbus => "cumulonimbus",
        _ => "off",
    };

    private static CloudProfile? CreateCloudProfile(CloudShape? shape, uint seed, double simulationSeconds) => shape switch
    {
        CloudShape.Cumulus => new CloudProfile(CloudShape.Cumulus, seed, simulationSeconds, 20, 40, 64,
            new(8, 0, 0), .55f, new(.04f), new(.010f, .012f, .016f)),
        CloudShape.Stratus => new CloudProfile(CloudShape.Stratus, seed, simulationSeconds, 28, 24, 128,
            new(8, 0, 0), .85f, new(.035f), new(.010f, .012f, .015f)),
        CloudShape.Cirrus => new CloudProfile(CloudShape.Cirrus, seed, simulationSeconds, 160, 24, 96,
            new(12, 0, 0), .55f, new(.012f), Vector3.Zero),
        CloudShape.Cumulonimbus => new CloudProfile(CloudShape.Cumulonimbus, seed, simulationSeconds, 20, 200, 80,
            new(8, 0, 0), .6f, new(.04f), Vector3.Zero),
        _ => null,
    };

    private static RenderMeshPair BuildReferenceGeometry()
    {
        const int latitudeBands = 64, longitudeBands = 128;
        var positions = new Vector3[(latitudeBands + 1) * (longitudeBands + 1)];
        var colours = new uint[positions.Length];
        var indices = new uint[latitudeBands * longitudeBands * 6];
        for (var latitude = 0; latitude <= latitudeBands; latitude++)
        for (var longitude = 0; longitude <= longitudeBands; longitude++)
        {
            var angle = -MathF.PI / 2 + MathF.PI * latitude / latitudeBands;
            var around = MathF.Tau * longitude / longitudeBands;
            var index = latitude * (longitudeBands + 1) + longitude;
            positions[index] = PlanetRadius * new Vector3(MathF.Cos(angle) * MathF.Cos(around),
                MathF.Sin(angle), MathF.Cos(angle) * MathF.Sin(around));
            var land = MathF.Sin(around * 5 + MathF.Sin(angle * 7)) + .5f * MathF.Sin(around * 11 - angle * 9) > .3f;
            colours[index] = land ? 0xff0a140cu : 0xff140c08u;
        }
        var next = 0;
        for (var latitude = 0; latitude < latitudeBands; latitude++)
        for (var longitude = 0; longitude < longitudeBands; longitude++)
        {
            var first = (uint)(latitude * (longitudeBands + 1) + longitude);
            var second = first + longitudeBands + 1u;
            indices[next++] = first; indices[next++] = second; indices[next++] = first + 1;
            indices[next++] = first + 1; indices[next++] = second; indices[next++] = second + 1;
        }
        var planet = RenderMesh.Create(positions, indices, colours);
        // A fixed near-surface opaque column makes foreground clipping visible without streaming.
        var observer = new Vector3(MathF.Sqrt(1 - .7326f * .7326f), .7326f, 0);
        var north = Vector3.Normalize(Vector3.UnitY - observer * observer.Y);
        var east = Vector3.Normalize(Vector3.Cross(observer, north));
        Vector3[] column = [-north * 8 - observer * 40 - east * 8, north * 8 - observer * 40 - east * 8,
            north * 8 + observer * 40 - east * 8, -north * 8 + observer * 40 - east * 8,
            -north * 8 - observer * 40 + east * 8, north * 8 - observer * 40 + east * 8,
            north * 8 + observer * 40 + east * 8, -north * 8 + observer * 40 + east * 8];
        uint[] faces = [0, 1, 2, 0, 2, 3, 5, 4, 7, 5, 7, 6, 4, 0, 3, 4, 3, 7,
            1, 5, 6, 1, 6, 2, 3, 2, 6, 3, 6, 7, 4, 5, 1, 4, 1, 0];
        var occluder = RenderMesh.Create(column, faces,
            [0xff252525u, 0xff252525u, 0xff252525u, 0xff252525u, 0xff252525u, 0xff252525u, 0xff252525u, 0xff252525u]);
        var point = Vector3.Normalize(observer * PlanetRadius + north * 90 + east * 25) * (PlanetRadius + 40);
        return new(new(planet, Vector3.Zero), new(occluder, point));
    }

    private sealed class PreviewCamera
    {
        private float _latitude;
        private float _yaw;
        private float _pitch;
        internal float Altitude { get; private set; }
        internal string Mode { get; private set; } = "surface";

        internal PreviewCamera(Options options) => Surface(options.Seed, options.Time, options.Activity);

        internal void Surface(uint seed, double time, float activity)
        {
            // One bounded CPU reference query at preset selection locates this recipe's actual seeded oval.
            var recipe = new RenderAurora(Quaternion.Identity, time, seed, MathF.Max(activity, .1f), 64, 96, 4);
            var maximum = -1f;
            var selected = .77f;
            for (var sample = 0; sample <= 512; sample++)
            {
                var latitude = .6f + .3f * sample / 512;
                var point = new Vector3(MathF.Sqrt(1 - latitude * latitude), latitude, 0) * (PlanetRadius + 100);
                if (AuroraField.TrySample(recipe, PlanetRadius, point, out var medium) && medium.SourceRadiancePerMeter.Y > maximum)
                { maximum = medium.SourceRadiancePerMeter.Y; selected = latitude; }
            }
            _latitude = selected - .035f;
            _yaw = 0;
            _pitch = .38f;
            Altitude = 8;
            Mode = "surface";
        }

        internal void Orbit()
        {
            Altitude = PlanetRadius * 1.35f;
            _yaw = 0;
            _pitch = -1.5f;
            Mode = "orbit";
        }

        internal void Step(InputSnapshot input, float seconds)
        {
            if (input.HeldControls.Contains(InputControl.Left)) _yaw -= seconds * .7f;
            if (input.HeldControls.Contains(InputControl.Right)) _yaw += seconds * .7f;
            if (input.HeldControls.Contains(InputControl.Up)) _pitch += seconds * .6f;
            if (input.HeldControls.Contains(InputControl.Down)) _pitch -= seconds * .6f;
            _yaw = MathF.IEEERemainder(_yaw, MathF.Tau);
            _pitch = Math.Clamp(_pitch, -1.55f, 1.55f);
            var speed = MathF.Max(60, 120 + Altitude * .7f);
            if (input.HeldControls.Contains(InputControl.PageUp)) Altitude += speed * seconds;
            if (input.HeldControls.Contains(InputControl.PageDown)) Altitude -= speed * seconds;
            Altitude = Math.Clamp(Altitude, 8, PlanetRadius * 8);
        }

        internal void GetView(out Vector3 eye, out Vector3 forward, out Vector3 up, out float fieldOfView)
        {
            var radial = new Vector3(MathF.Sqrt(1 - _latitude * _latitude), _latitude, 0);
            var north = Vector3.Normalize(Vector3.UnitY - radial * _latitude);
            var east = Vector3.Normalize(Vector3.Cross(radial, north));
            var horizontal = north * MathF.Cos(_yaw) + east * MathF.Sin(_yaw);
            eye = radial * (PlanetRadius + Altitude);
            forward = Vector3.Normalize(horizontal * MathF.Cos(_pitch) + radial * MathF.Sin(_pitch));
            up = Vector3.Normalize(radial - forward * Vector3.Dot(radial, forward));
            fieldOfView = Mode == "orbit" ? 1.25f : 1;
        }
    }

    private sealed record Options(uint Seed, double Time, float Activity, RenderOpticalQuality Quality,
        double Seconds, bool Paused, bool Warp, bool Help, CloudShape? Clouds, string Lighting, int LightSamples, CloudLightDensityQuality LightDensityQuality)
    {
        internal static Options Parse(string[] args)
        {
            uint seed = 7;
            double time = 0, seconds = 0;
            float activity = 1;
            var quality = RenderOpticalQuality.FullResolution128;
            var paused = false;
            var warp = false;
            var help = false;
            var hasDuration = false;
            CloudShape? clouds = null;
            var lighting = "night";
            var lightSamples = 4;
            var lightDensity = CloudLightDensityQuality.Full;
            for (var index = 0; index < args.Length; index++)
            {
                var option = args[index];
                if (option == "--paused") { paused = true; continue; }
                if (option == "--warp") { warp = true; continue; }
                if (option == "--help") { help = true; continue; }
                if (++index >= args.Length) throw new ArgumentException($"Missing value for {option}.");
                var value = args[index];
                switch (option)
                {
                    case "--seed": seed = uint.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture); break;
                    case "--time": time = double.Parse(value, CultureInfo.InvariantCulture); break;
                    case "--activity": activity = float.Parse(value, CultureInfo.InvariantCulture); break;
                    case "--clouds": clouds = value switch
                        { "off" => null, "cumulus" => CloudShape.Cumulus, "stratus" => CloudShape.Stratus, "cirrus" => CloudShape.Cirrus, "cumulonimbus" => CloudShape.Cumulonimbus,
                          _ => throw new ArgumentException("Unknown cloud profile.") }; break;
                    case "--lighting": lighting = value is "day" or "twilight" or "night" or "authored" ? value :
                        throw new ArgumentException("Lighting must be day, twilight, night or authored."); break;
                    case "--light-samples": lightSamples = int.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture); break;
                    case "--light-density": lightDensity = value switch
                        { "full" => CloudLightDensityQuality.Full, "shape" => CloudLightDensityQuality.ShapeOnly,
                          _ => throw new ArgumentException("Light density must be full or shape.") }; break;
                    case "--seconds": seconds = double.Parse(value, CultureInfo.InvariantCulture); hasDuration = true; break;
                    case "--quality": quality = value switch
                        { "64" => RenderOpticalQuality.FullResolution64, "128" => RenderOpticalQuality.FullResolution128,
                          _ => throw new ArgumentException("Quality must be 64 or 128.") }; break;
                    default: throw new ArgumentException($"Unknown argument {option}.");
                }
            }
            if (lightSamples is < 1 or > 8 || !double.IsFinite(time) || time is < 0 or > 1e12 || activity is not (>= 0 and <= 1) ||
                !double.IsFinite(seconds) || hasDuration && seconds is not (>= 1 and <= 3600))
                throw new ArgumentException("Light samples must be in [1,8], time finite in [0,1e12], activity in [0,1], and seconds in [1,3600].");
            return new(seed, time, activity, quality, seconds, paused, warp, help, clouds, lighting, lightSamples, lightDensity);
        }
    }
}
