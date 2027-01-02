using System.Numerics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void WarpSceneOutputSessionWaterAndAmbientOcclusionTakeThePipelinesOfTheLastRenderer()
    {
        var frame = WithGlobeWater(WithGlobeClouds(SessionGlobeFrame(125, -.3f)), -.3);
        frame = frame with { Scene = frame.Scene!.Value with { AmbientOcclusion = new(8, 1) } };
        // Clouds in front of the terrain need the water surface and the darkening in a second target format.
        VerifySessionPipelines((session, trace, last) =>
        {
            using var gpu = SessionGlobeDevice(deviceSession: session, trace: trace);
            var pixels = RenderSessionGlobe(gpu, frame, D3D12OpticalStatus.ReadyRasterForeground);
            if (last)
            {
                session.Dispose();
                CloseFilteringDevice(gpu);
            }
            return pixels;
        }, ("Cube.ps.dxil", 4), ("Water.ps.dxil", 2), ("WaterDepth.ps.dxil", 1), ("Underwater.ps.dxil", 1),
            ("AmbientOcclusion.ps.dxil", 1), ("AmbientOcclusionApply.ps.dxil", 2));
    }

    [TestMethod]
    public void WarpSceneOutputSessionNearLightTakesThePipelinesOfTheLastRenderer()
    {
        var frame = WithGlobeClouds(SessionGlobeFrame(125, -.3f));
        frame = frame with { Scene = frame.Scene!.Value with { NearLight = new(8, 1, 1) } };
        VerifySessionPipelines((session, trace, last) =>
        {
            using var gpu = SessionGlobeDevice(deviceSession: session, trace: trace);
            var pixels = RenderSessionGlobe(gpu, frame, D3D12OpticalStatus.ReadyRasterForeground);
            if (last)
            {
                session.Dispose();
                CloseFilteringDevice(gpu);
            }
            return pixels;
        }, ("NearLight.ps.dxil", 1), ("NearLightApply.ps.dxil", 2));
    }

    [TestMethod]
    public void WarpSceneOutputSessionRainAndSnowTakeThePipelinesOfTheLastRenderer()
    {
        var scene = new RenderScene(Matrix4x4.Identity, Vector4.One, Matrix4x4.Identity, 1, .1f, 100)
        {
            Rain = SceneRain(1, OpenColumn) with { Snow = .5f },
        };
        VerifySessionPipelines((session, trace, last) =>
        {
            using var gpu = new GpuDevice(warp: true, enableDebugLayer: true, enableDred: true, session: session,
                sceneColorOutput: new(), pipelineTrace: trace);
            var pixels = GpuDevice.RenderOffscreen(gpu, 96, 64, new(1, Vector4.UnitW, scene));
            if (last)
            {
                session.Dispose();
                CloseFilteringDevice(gpu);
            }
            return pixels;
        }, ("Rain.ps.dxil", 1), ("Snow.ps.dxil", 1));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void WarpSceneOutputSessionPropShadowsTakeThePipelinesOfTheLastRenderer(bool masked) =>
        VerifySessionPipelines((session, trace, last) =>
        {
            using var fixture = new PropUvFixture(true, alphaMaskRequired: masked, varyingMaskUvs: masked, terrain: PropShadowWall(),
                castsShadow: true, fade: TimeFade, sceneColorOutput: new(), session: session, trace: trace);
            fixture.Gpu.PropFadeClockForTests = () => 0;
            fixture.DrawLit(null, WithPropShadows);
            var pixels = fixture.DrawLit(null, WithPropShadows);
            fixture.EndSession(session, last);
            return pixels;
        }, [("PropShadow.vs.dxil", 1), ("PropShadowFade.ps.dxil", 1), ("PropShadowMask.ps.dxil", masked ? 1 : 0)]);

    // Each of these pipelines has an optical peer. Terrain and its shadow also have a variant with normals.
    [TestMethod]
    public void WarpSceneOutputSessionTerrainAndPropsTakeThePipelinesOfTheLastRenderer() =>
        VerifySessionPipelines((session, trace, last) =>
        {
            using var fixture = new PropUvFixture(true, terrain: PropShadowWall(), castsShadow: true, fade: TimeFade,
                sceneColorOutput: new(), session: session, trace: trace, volumeForeground: true);
            fixture.Gpu.PropFadeClockForTests = () => 0;
            fixture.DrawLit(null, Receiving);
            fixture.Gpu.PropFadeClockForTests = () => System.Diagnostics.Stopwatch.Frequency / 2;
            fixture.DrawLit(null, Receiving);
            var pixels = fixture.DrawLit(null, Receiving);
            fixture.EndSession(session, last);
            return pixels;
        }, ("Cube.ps.dxil", 4), ("ShadowTerrain.ps.dxil", 4), ("PropsColor.ps.dxil", 2), ("PropsFade.ps.dxil", 2),
            ("PropsShadowed.ps.dxil", 2), ("PropsShadowedFade.ps.dxil", 2));

    // Bark and outlined leaves of one model, with and without shadows on props.
    [TestMethod]
    public void WarpSceneOutputSessionPropSurfacesTakeThePipelinesOfTheLastRenderer()
    {
        var textures = SurfaceTextures(true); // A session shows one set.
        VerifySessionPipelines((session, trace, last) =>
        {
            using var fixture = SurfaceProp(0x00808080, 1, TimeFade, SurfaceForTests, leaves: LeavesForTests, session: session, trace: trace, textures: textures);
            fixture.Gpu.PropFadeClockForTests = () => 0;
            fixture.DrawLit(null, Receiving);
            fixture.Gpu.PropFadeClockForTests = () => System.Diagnostics.Stopwatch.Frequency / 2;
            fixture.DrawLit(null, camera => camera with { PropSunlight = true, PropSurfaces = true });
            fixture.DrawLit(null, camera => Receiving(camera) with { PropSurfaces = true });
            var pixels = fixture.DrawLit(null, camera => Receiving(camera) with { PropSurfaces = true });
            fixture.EndSession(session, last);
            return pixels;
        }, ("PropsSurface.ps.dxil", 2), ("PropsSurfaceFade.ps.dxil", 2), ("PropsSurfaceShadowed.ps.dxil", 2), ("PropsSurfaceShadowedFade.ps.dxil", 2),
            ("PropsLeaves.ps.dxil", 2), ("PropsLeavesFade.ps.dxil", 2), ("PropsLeavesShadowed.ps.dxil", 2), ("PropsLeavesShadowedFade.ps.dxil", 2),
            ("PropShadowLeaves.ps.dxil", 1));
    }

    private static VolumeCamera Receiving(VolumeCamera camera) =>
        camera with { PropShadows = true, PropSunlight = true, PropReceiveShadows = true };

    [TestMethod]
    public void WarpSceneOutputSessionPropShadowsWithAnotherSamplerKeepTheirOwnPipelines()
    {
        using var session = new D3D12DeviceSession(QualificationDiagnostics, useWarp: true);
        for (var index = 0; index < 3; index++)
        {
            var trace = new D3D12PipelineTrace();
            using var fixture = new PropUvFixture(true, terrain: PropShadowWall(), castsShadow: true,
                propMipTailPreview: index != 1, sceneColorOutput: new(), session: session, trace: trace);
            // The first frame uploads the prop, and the next one casts its shadow.
            fixture.DrawLit(null, WithPropShadows);
            fixture.DrawLit(null, WithPropShadows);
            Assert.AreEqual(1, trace.Read(out _).Count(record => record.Shader == "PropShadow.vs.dxil"), $"Renderer {index}");
            fixture.EndSession(session, index == 2);
        }
    }

    // The first renderer creates each pipeline and the second one none, for the same image. The last renderer ends the session
    // before it closes, so its debug report shows every reference that is left over.
    private static void VerifySessionPipelines(Func<D3D12DeviceSession, D3D12PipelineTrace, bool, OffscreenFrame> render,
        params (string Shader, int Created)[] expected)
    {
        using var session = new D3D12DeviceSession(QualificationDiagnostics, useWarp: true);
        var images = new OffscreenFrame[2];
        for (var index = 0; index < images.Length; index++)
        {
            var trace = new D3D12PipelineTrace();
            images[index] = render(session, trace, index == 1);
            var records = trace.Read(out var dropped);
            Assert.AreEqual(0L, dropped);
            foreach (var (shader, created) in expected)
                Assert.AreEqual(index == 0 ? created : 0, records.Count(record => record.Shader == shader), $"{shader} in renderer {index}");
        }
        AssertVolumeAuroraSame(images[0], images[1]);
    }
}
