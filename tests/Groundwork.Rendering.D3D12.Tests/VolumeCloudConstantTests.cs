using System.Numerics;
using System.Reflection;
using System.Runtime.InteropServices;
using Groundwork.Rendering.Optics;

namespace Groundwork.Rendering.D3D12.Tests;

public sealed partial class PresentationSmokeTests
{
    [TestMethod]
    public void VolumeCloudOpticalConstantsPreserveRasterPrefixAndPackBlendedPhase()
    {
        const BindingFlags flags = BindingFlags.NonPublic;
        var cloudType = typeof(GpuDevice).GetNestedType("CloudConstants", flags)!;
        Assert.AreEqual(128, Marshal.SizeOf(cloudType));
        Assert.AreEqual(384, Marshal.SizeOf(typeof(GpuDevice).GetNestedType("ReferenceOpticalConstants", flags)!));
        var stride = (int)typeof(GpuDevice).GetField("VolumeOpticalConstantStride",
            flags | BindingFlags.Static)!.GetRawConstantValue()!;
        Assert.AreEqual(1024, stride);
        Assert.AreEqual(96, Marshal.SizeOf<OpticalRasterPrefixPlanes>());
        var prefixOffset = (int)typeof(GpuDevice).GetField("VolumePrefixPlaneOffset",
            flags | BindingFlags.Static)!.GetRawConstantValue()!;
        Assert.AreEqual(768, prefixOffset, "All existing raster/cloud/fog/depth offsets are unchanged.");
        Assert.IsLessThanOrEqualTo(stride, prefixOffset + Marshal.SizeOf<OpticalRasterPrefixPlanes>());
        var offset = (int)typeof(GpuDevice).GetField("VolumeCloudConstantOffset",
            flags | BindingFlags.Static)!.GetRawConstantValue()!;
        Assert.AreEqual(432, offset);
        Assert.AreEqual(352 + ((GpuOpticalRasterCoverage.WordCount + 3) / 4) * 16, offset,
            "The complete HLSL uint4 tile array, including padding, precedes clouds.");
        Assert.IsLessThanOrEqualTo(stride, offset + Marshal.SizeOf(cloudType));
        var sky = VolumeCloudSky();
        var raw = new Vector4(.25001f, .25f, .25f, .25f);
        var profile = sky.Clouds!.Value with { FormationWeights = raw,
            AdvectionOffsetCells = new Vector3(1, 2, 3), SimulationTimeSeconds = double.MaxValue };
        Assert.IsTrue(profile.IsValid(sky.PlanetRadiusMeters));
        var method = typeof(GpuDevice).GetMethod("PrepareCloudConstants", flags | BindingFlags.Static)!;
        var constants = method.Invoke(null, [sky with { Clouds = profile }])!;
        Assert.AreEqual(4u, (uint)cloudType.GetProperty("Shape")!.GetValue(constants)!);
        Assert.AreEqual(new Vector4(1, 2, 3, 0), (Vector4)cloudType.GetProperty("Offset")!.GetValue(constants)!);
        Assert.AreEqual(raw / (raw.X + raw.Y + raw.Z + raw.W),
            (Vector4)cloudType.GetProperty("BlendWeights")!.GetValue(constants)!);
        var zeroCoverage = method.Invoke(null, [sky with { Clouds = profile with { Coverage = 0 } }])!;
        Assert.AreEqual(1u, (uint)cloudType.GetProperty("Enabled")!.GetValue(zeroCoverage)!);
        var shell = (Vector4)cloudType.GetProperty("Shell")!.GetValue(zeroCoverage)!;
        Assert.AreEqual(profile.BaseAltitudeMeters / sky.PlanetRadiusMeters, shell.X);
        Assert.AreEqual(profile.ThicknessMeters / sky.PlanetRadiusMeters, shell.Y);
        Assert.AreEqual(sky.PlanetRadiusMeters / profile.FeatureSizeMeters, shell.Z);
        Assert.AreEqual(0f, shell.W);
        var referenceZero = method.Invoke(null, [sky with {
            Clouds = profile with { Coverage = 0 }, Optical = new RenderOpticalProfile(1) { ReferenceBody = true } }])!;
        Assert.AreEqual(0u, (uint)cloudType.GetProperty("Enabled")!.GetValue(referenceZero)!);
        var otherClock = method.Invoke(null, [sky with { Clouds = profile with { SimulationTimeSeconds = 0 } }])!;
        Assert.AreEqual(constants, otherClock, "Explicit bounded phase overrides clock-derived displacement.");
        var unblended = profile with { FormationWeights = null, AdvectionOffsetCells = null };
        var legacy = method.Invoke(null, [sky with { Clouds = unblended }])!;
        Assert.AreEqual((uint)unblended.Shape, (uint)cloudType.GetProperty("Shape")!.GetValue(legacy)!);
        Assert.AreEqual(Vector4.Zero, (Vector4)cloudType.GetProperty("BlendWeights")!.GetValue(legacy)!);
    }
}
