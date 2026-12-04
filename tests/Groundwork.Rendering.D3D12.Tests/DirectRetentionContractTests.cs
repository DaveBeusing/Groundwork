using System.Numerics;
using System.Text.Json;
using TerraFX.Interop.DirectX;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    private static readonly bool[] DirectRetentionColdReuseExpected = [false];
    private static readonly bool[] DirectRetentionWarmReuseExpected = [true, true];

    [TestMethod]
    [DataRow(false, false)]
    [DataRow(true, false)]
    [DataRow(false, true)]
    [DataRow(true, true)]
    public void WarpMixedDirectSkyRetentionMatchesNativeObjectIdentityAcrossOwnerHandoffs(bool sunlitFirst, bool reuseDirectQueue) =>
        VerifyMixedDirectSkyRetention(sunlitFirst, warp: true, reuseDirectQueue);

    [TestMethod]
    [TestCategory("WindowsDesktopSmoke")]
    [DataRow(false)]
    [DataRow(true)]
    public void NvidiaMixedDirectSkyRetentionMatchesNativeObjectIdentityAcrossOwnerHandoffs(bool sunlitFirst) =>
        VerifyMixedDirectSkyRetention(sunlitFirst, warp: false, reuseDirectQueue: true);

    private static void VerifyMixedDirectSkyRetention(bool sunlitFirst, bool warp, bool reuseDirectQueue)
    {
        using var session = new D3D12DeviceSession(QualificationDiagnostics, useWarp: warp, reuseDirectQueue: reuseDirectQueue);
        var sessionIdentity = session.RetentionIdentity;
        var basis = SkyFixture() with { EyeMeters = new(0, 4097, 0), SunDirection = Vector3.UnitY };
        (nint Root, nint Graphics, nint Compute) direct = default, sunlit = default;
        byte[]? directPixels = null, sunlitPixels = null;
        D3D12DeviceSession.NamedPreviewObject[]? mixedNames = null;
        for (var owner = 0; owner < 4; owner++)
        {
            var reuse = new List<bool>(2);
            using var gpu = new GpuDevice(warp, enableDebugLayer: true, enableDred: true,
                session: session, twilightPreview: true, skyLookupPrototype: false, skySolarTable: false,
                retirementHooks: new(AfterSkyPipelineReady: (_, _, hit) => reuse.Add(hit)));
            AssertPlanetAdapter(gpu.Adapter, warp);
            ulong sequence = 0;
            if (owner < 2)
            {
                // Cold admission of each variant is isolated. The second owner adds
                // one distinct PSO, with a root that the native device may intern.
                RenderVariant(owner == 0 ? sunlitFirst : !sunlitFirst);
                CollectionAssert.AreEqual(DirectRetentionColdReuseExpected, reuse);
            }
            else
            {
                for (var round = 0; round < 2; round++)
                {
                    RenderVariant(sunlitFirst);
                    RenderVariant(!sunlitFirst);
                    _ = GpuDevice.RenderOffscreen(gpu, 96, 64, new RenderFrame(++sequence, Vector4.Zero));
                    Assert.IsFalse(gpu.SkySunlitSelectedForTests,
                        "A sky-off recording must clear the selected-variant diagnostic.");
                }
                CollectionAssert.AreEqual(DirectRetentionWarmReuseExpected, reuse,
                    "Each previously cached variant must be acquired once; warm frames cannot grow the cache.");
            }

            var expectedHandles = new HashSet<nint>();
            if (direct.Root != 0)
            {
                expectedHandles.Add(direct.Root);
                expectedHandles.Add(direct.Graphics);
            }
            if (sunlit.Root != 0)
            {
                expectedHandles.Add(sunlit.Root);
                expectedHandles.Add(sunlit.Graphics);
            }
            Assert.DoesNotContain((nint)0, expectedHandles);
            if (owner > 0)
            {
                Assert.AreNotEqual(direct.Graphics, sunlit.Graphics,
                    "Base and specialized sunlit shaders require distinct pipeline state objects.");
                if (owner == 1)
                {
                    var addedVariant = sunlitFirst ? "BaseDirect" : "DirectSunlit";
                    var addedPipeline = sunlitFirst ? direct.Graphics : sunlit.Graphics;
                    Console.WriteLine($"Second owner addedVariant={addedVariant}, addedPSO=0x{addedPipeline:X}." );
                }
                var rootsAliased = direct.Root == sunlit.Root;
                Assert.HasCount(rootsAliased ? 3 : 4, expectedHandles);
                Console.WriteLine($"Direct sky retention owner {owner}, sunlitFirst={sunlitFirst}, " +
                    $"rootAliased={rootsAliased}, basePSO=0x{direct.Graphics:X}, sunlitPSO=0x{sunlit.Graphics:X}, " +
                    $"uniqueNativeObjects={expectedHandles.Count}.");
            }

            if (owner == 3)
            {
                // Session references disappear while both variants remain owned by
                // this attached renderer. Re-rendering must use those same objects.
                session.Dispose();
                var released = session.CaptureRetainedDebugObjects();
                Assert.IsNull(released.Queue);
                Assert.HasCount(0, released.Preview);
                RenderVariant(sunlitFirst);
                RenderVariant(!sunlitFirst);
                CollectionAssert.AreEqual(DirectRetentionWarmReuseExpected, reuse);
            }
            Assert.AreEqual(0UL, gpu.SkyLookupAllocatedBytesForTests);
            Assert.AreEqual(0UL, gpu.SkyLookupDispatchesForTests);
            Assert.AreEqual(0UL, session.ParkedSkyLookupBytes);
            gpu.Dispose();
            Console.WriteLine(JsonSerializer.Serialize(gpu.FinalDebugSummary));
            if (owner == 3)
            {
                AssertCleanDiagnostics(new(gpu.Adapter, gpu.DebugLayerEnabled, gpu.DredEnabled,
                    gpu.FinalDebugSummary, null), diagnosticsRequested: true);
                Assert.AreEqual(0, gpu.FinalDebugSummary!.RetainedSessionPreviewObjects);
                Assert.IsFalse(gpu.FinalDebugSummary.RetainedSessionQueue);
                Assert.IsTrue(D3D12DirectRetentionValidation.IsValid(gpu.FinalDebugSummary,
                    D3D12RetentionPhase.SessionEnded, sessionIdentity));
                Assert.IsFalse(D3D12DirectRetentionValidation.IsValid(gpu.FinalDebugSummary,
                    D3D12RetentionPhase.ActiveSessionHandoff, sessionIdentity));
            }
            else
            {
                AssertSkyLookupSharedOwnerDiagnostics(gpu);
                var retained = session.CaptureRetainedDebugObjects();
                if (reuseDirectQueue)
                    Assert.IsNotNull(retained.Queue);
                else
                    Assert.IsNull(retained.Queue);
                Assert.HasCount(expectedHandles.Count, retained.Preview,
                    "The diagnostic manifest must name each actual native object once, including interned roots.");
                Assert.AreEqual(expectedHandles.Count, gpu.FinalDebugSummary!.RetainedSessionPreviewObjects);
                Assert.AreEqual(expectedHandles.Count + (reuseDirectQueue ? 1 : 0), gpu.FinalDebugSummary.LiveChildObjects,
                    "Every live child must be an exactly identified session cache object; no count allowance hides leaks.");
                Assert.AreEqual(reuseDirectQueue, gpu.FinalDebugSummary.RetainedSessionQueue);
                Assert.IsTrue(D3D12DirectRetentionValidation.IsValid(gpu.FinalDebugSummary,
                    D3D12RetentionPhase.ActiveSessionHandoff, sessionIdentity));
                Assert.IsFalse(D3D12DirectRetentionValidation.IsValid(gpu.FinalDebugSummary,
                    D3D12RetentionPhase.SessionEnded, sessionIdentity));
                Assert.AreEqual(owner == 0
                    ? sunlitFirst ? D3D12DirectSkyVariants.Sunlit : D3D12DirectSkyVariants.Base
                    : D3D12DirectSkyVariants.Base | D3D12DirectSkyVariants.Sunlit,
                    gpu.FinalDebugSummary.DirectRetention!.PreparedVariants);
                AssertDirectRetentionRoles(retained.Preview, direct.Root != 0, sunlit.Root != 0,
                    direct.Root != 0 && sunlit.Root != 0 && direct.Root == sunlit.Root);
                if (owner == 1)
                    mixedNames = retained.Preview;
                else if (owner == 2)
                    CollectionAssert.AreEquivalent(mixedNames!, retained.Preview,
                        "Repeated owners must retain the same bounded object identities and debug names.");
            }

            void RenderVariant(bool useSunlit)
            {
                var sky = useSunlit ? basis : basis with { EyeMeters = new(0, basis.AtmosphereRadiusMeters + 48, 0) };
                var frame = GpuDevice.RenderOffscreen(gpu, 96, 64,
                    new RenderFrame(++sequence, Vector4.Zero) { Sky = sky });
                Assert.AreEqual(useSunlit, gpu.SkySunlitSelectedForTests);
                var handles = gpu.SkyLookupPipelineHandlesForTests;
                Assert.AreNotEqual((nint)0, handles.Root);
                Assert.AreNotEqual((nint)0, handles.Graphics);
                Assert.AreEqual((nint)0, handles.Compute);
                var pixels = SkyLookupPixels(frame, 96, 64);
                if (useSunlit)
                {
                    if (sunlit.Root == 0)
                        sunlit = handles;
                    else
                        Assert.AreEqual(sunlit, handles, "Sunlit handoffs must reuse the exact native pair.");
                    sunlitPixels ??= pixels;
                    CollectionAssert.AreEqual(sunlitPixels, pixels);
                }
                else
                {
                    if (direct.Root == 0)
                        direct = handles;
                    else
                        Assert.AreEqual(direct, handles, "Base handoffs must reuse the exact native pair.");
                    directPixels ??= pixels;
                    CollectionAssert.AreEqual(directPixels, pixels);
                }
            }
        }
    }

    private static void AssertDirectRetentionRoles(D3D12DeviceSession.NamedPreviewObject[] objects,
        bool hasDirect, bool hasSunlit, bool rootsAliased)
    {
        var roots = objects.Where(item => item.Kind == D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_ROOTSIGNATURE).ToArray();
        var pipelines = objects.Where(item => item.Kind == D3D12_MESSAGE_ID.D3D12_MESSAGE_ID_LIVE_PIPELINESTATE).ToArray();
        var variantCount = (hasDirect ? 1 : 0) + (hasSunlit ? 1 : 0);
        Assert.HasCount(rootsAliased ? 1 : variantCount, roots);
        Assert.HasCount(variantCount, pipelines);
        Assert.HasCount(roots.Length + pipelines.Length, objects,
            "Direct sky retention admits no textures, descriptor heaps, compute PSOs or other object kinds.");
        Assert.HasCount(objects.Length, objects.Select(item => item.Name).Distinct(StringComparer.Ordinal));
        if (hasDirect)
            Assert.HasCount(1, pipelines.Where(item => item.Name.EndsWith(":DirectDraw:0|", StringComparison.Ordinal)));
        if (hasSunlit)
            Assert.HasCount(1, pipelines.Where(item => item.Name.EndsWith(":Atlas:DirectSunlit:1|", StringComparison.Ordinal)));
        foreach (var root in roots)
        {
            Assert.IsTrue(root.Name.EndsWith(":DirectRoot:0|", StringComparison.Ordinal) ||
                root.Name.EndsWith(":Atlas:DirectSunlit:0|", StringComparison.Ordinal),
                "Only a base or sunlit root may appear in this session's native identity manifest.");
        }
    }
}
