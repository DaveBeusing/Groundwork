using System.Numerics;
using Groundwork.Core;
using Groundwork.Platform.Windows;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public unsafe void AtlasReturnMaskRequiresCleanCompletionOfTheImmediatePredecessor()
    {
        using var session = new D3D12DeviceSession();
        session.Attach(out _, out _);
        var unfinished = session.CurrentAttachmentStamp;
        session.Detach();
        session.Attach(out _, out _);
        Assert.IsFalse(session.FollowsRetiredOrbitalPresent());
        session.Detach();
        session.ConfirmRetiredOrbitalPresent(unfinished);
        session.Attach(out _, out _);
        Assert.IsFalse(session.FollowsRetiredOrbitalPresent());
        var finished = session.CurrentAttachmentStamp;
        session.Detach();
        session.ConfirmRetiredOrbitalPresent(finished);
        session.Attach(out _, out _);
        Assert.IsTrue(session.FollowsRetiredOrbitalPresent());
        session.Detach();
        session.Attach(out _, out _);
        Assert.IsFalse(session.FollowsRetiredOrbitalPresent());
        session.Detach();
    }

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(true)]
    [DataRow(false)]
    public async Task AtlasUsesNeutralReturnMaskOnlyAfterAnOrbitalScenePresents(bool presentScene)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var token = timeout.Token;
        using var run = new VolumeRun();
        var runtime = run.Fixture.Runtime;
        var timing = new RuntimeTimingLimits(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        var context = new EngineModuleContext(run.Fixture.Clock, timing, runtime.Reporter, runtime.StopControl);
        var orbitRuntime = CreateRuntime(timing);
        var orbitContext = new EngineModuleContext(TimeProvider.System, timing, orbitRuntime.Reporter, orbitRuntime.StopControl);
        var diagnostics = QualificationDiagnostics with { EnableResourceSnapshots = true };
        using var session = new D3D12DeviceSession(diagnostics, useWarp: true, reuseDirectQueue: true);
        await using var window = new WindowsHostModule(new WindowsHostOptions("Groundwork Atlas return mask", 360, 280, 32),
            runtime.UiWake, runtime.RuntimeOwnership);
        var view = run.Terrain.ChangeView(PlanetLocalFrame.Create(default), 2);
        var previewFlags = new (string Name, string? Value)[]
        {
            ("GROUNDWORK_TWILIGHT_PREVIEW", "1"),
            ("GROUNDWORK_SKY_LOOKUP_PROTOTYPE", null),
            ("GROUNDWORK_SKY_SCATTERING_ATLAS", "1"),
            ("GROUNDWORK_SKY_ATLAS_PREFILTER", "1"),
            ("GROUNDWORK_SKY_FUSE_TERRAIN", "1"),
            ("GROUNDWORK_SKY_FUSED_FLAT", null),
        };
        var priorFlags = previewFlags.Select(flag => (flag.Name, Environment.GetEnvironmentVariable(flag.Name))).ToArray();
        try
        {
            foreach (var (name, value) in previewFlags)
                Environment.SetEnvironmentVariable(name, value);
            await window.InitializeAsync(context, token);
            await window.StartAsync(token);
            var mesh = new RenderMeshInstance(RenderMesh.Create(
                [new(-2, -2, 8), new(2, -2, 8), new(0, 2, 8)], [0, 1, 2]), Vector3.Zero);
            var empty = new RenderMeshInstance(RenderMesh.Create([], []), Vector3.Zero);
            await using (var orbit = D3D12Renderer.CreateWithSessionMeshes(window, orbitRuntime.RuntimeOwnership,
                new(mesh, empty), session))
            {
                await orbit.InitializeAsync(orbitContext, token);
                await orbit.StartAsync(token);
                RenderScene? scene = presentScene
                    ? new(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, MathF.PI / 3, 0.1f, 100) : null;
                Assert.AreEqual(RenderSubmissionResult.Accepted, orbit.TrySubmit(new RenderFrame(1, Vector4.Zero, scene)));
                await AwaitStatus(orbit, state => state.LastPresentedSequence == 1, token);
                await orbit.StopAsync(token);
            }

            await using var volume = D3D12Renderer.CreateWithSessionVolumeTerrain(window, runtime.RuntimeOwnership,
                run.Terrain, view.RendererEpoch, session);
            await volume.InitializeAsync(context, token);
            await volume.StartAsync(token);
            var maskColor = new Vector4(0.25f, 0.5f, 0.75f, 1);
            Assert.AreEqual(RenderSubmissionResult.InvalidFrame, volume.TrySubmitVolumeMask(view, 2, maskColor, default(RenderSky)));
            await PresentMask(view, 2, expectSky: !presentScene);
            var next = run.Terrain.ChangeView(view.Frame, view.RendererEpoch);
            await PresentMask(next, 3, expectSky: true);
            await volume.StopAsync(token);

            async Task PresentMask(VolumeViewIdentity currentView, ulong sequence, bool expectSky)
            {
                Assert.AreEqual(RenderSubmissionResult.Accepted, volume.TrySubmitVolumeMask(currentView, sequence, maskColor, SkyFixture()));
                D3D12ResourceSnapshot recorded = default;
                await AwaitStatus(volume, state => state.LastPresentedSequence == sequence &&
                    volume.TryReadResourceDiagnostics(out recorded) && recorded.FrameSequence == sequence &&
                    recorded.RetiredPresentSequence == sequence, token);
                Assert.IsTrue(recorded.TryGetPass(GpuPassPlan.Clear, out _));
                Assert.AreEqual(expectSky, recorded.TryGetPass(GpuPassPlan.Sky, out _));
                Assert.IsTrue(run.Terrain.Statistics.MovementHeld);
            }
        }
        finally
        {
            foreach (var (name, value) in priorFlags)
                Environment.SetEnvironmentVariable(name, value);
            orbitRuntime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
            runtime.StopControl.RequestStop(HostStopReason.ExternalCancellation);
        }
    }
}
