using System.Numerics;
using System.Runtime.InteropServices;
using Groundwork.Rendering.Optics;
using Groundwork.Voxels;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class GroundFogNativeConstantsTests
{
    private static readonly GroundFogProfile Profile = new(GroundFogShape.ValleyMist,
        -1, 16, 8, .25f, new(.001f, .002f, 0), new(.003f, 0, .004f));
    private static readonly NorthGroundFogFootprint Footprint = new(-.5, .5, -.25, .75, 50);

    [TestMethod]
    public void BlendUsesExistingScalarWithoutChangingLayoutOrHeightAuthority()
    {
        float[] heights = new float[16];
        foreach (float weight in new[] { 0f, .25f, .5f, .75f, 1f })
        {
            Assert.IsTrue(GroundFogNativeConstants.TryCreate(Profile with { MountainHazeBlend = weight },
                100, Footprint, heights, 0xA55A, out var constants));
            Assert.AreEqual(weight, constants.Extinction.W);
            Assert.AreEqual(0xA55A, (int)constants.Source.W);
            Assert.AreEqual(128, Marshal.SizeOf<GroundFogNativeConstants>());
        }
        foreach (float weight in new[] { float.NaN, float.PositiveInfinity, float.Epsilon, -.1f, 1.1f })
            Assert.IsFalse(GroundFogNativeConstants.TryCreate(Profile with { MountainHazeBlend = weight },
                100, Footprint, heights, ushort.MaxValue, out _));
    }
    [TestMethod]
    public void AbiAndSparseMaskPreserveAllSixteenHeightSlots()
    {
        Assert.AreEqual(128, Marshal.SizeOf<GroundFogNativeConstants>());
        Assert.AreEqual(0, Marshal.OffsetOf<GroundFogNativeConstants>("Radial").ToInt32());
        Assert.AreEqual(48, Marshal.OffsetOf<GroundFogNativeConstants>("Chart").ToInt32());
        Assert.AreEqual(64, Marshal.OffsetOf<GroundFogNativeConstants>("Heights0").ToInt32());
        Assert.AreEqual(112, Marshal.OffsetOf<GroundFogNativeConstants>("Heights3").ToInt32());
        Span<float> heights = stackalloc float[16];
        for (int n = 0; n < 16; n++) heights[n] = n - 8;
        Assert.IsTrue(GroundFogNativeConstants.TryCreate(Profile, 100, Footprint, heights, 0xA55A, out var c));
        Assert.AreEqual(0xA55A, (int)c.Source.W);
        Assert.AreEqual(new Vector4(-.5f, .5f, -.25f, .75f), c.Chart);
        Assert.AreEqual((float)GroundFogShape.ValleyMist, c.Extinction.W);
        for (int n = 0; n < 16; n++)
        {
            float packed = Height(c, n);
            if ((0xA55A & (1 << n)) == 0) Assert.AreEqual(0f, packed);
            else Assert.IsGreaterThanOrEqualTo((double)heights[n] / 100, (double)packed);
        }
    }

    [TestMethod]
    public void OutwardUpperAltitudesSurviveNativeFtzForEitherSign()
    {
        Span<float> heights = stackalloc float[16];
        float[] values = [0, 100, -.1f, .1f, float.Epsilon, -float.Epsilon, MathF.BitDecrement(-100),
            MathF.BitIncrement(-100), float.NaN, float.PositiveInfinity, 101, -100, 1, -1, 33, -33];
        values.CopyTo(heights);
        Assert.IsTrue(GroundFogNativeConstants.TryCreate(Profile, 100, Footprint, heights, ushort.MaxValue, out var c));
        for (int n = 0; n < 16; n++)
        {
            bool valid = float.IsFinite(heights[n]) && heights[n] > -100 && heights[n] <= 100;
            Assert.AreEqual(valid, (((ushort)c.Source.W) & (1 << n)) != 0);
            float packed = Height(c, n);
            Assert.IsTrue(packed == 0 || float.IsNormal(packed), "No packed endpoint may be flushed inward.");
            if (valid) Assert.IsGreaterThanOrEqualTo((double)heights[n] / 100, (double)packed);
            else Assert.AreEqual(0f, packed);
        }
        Assert.AreEqual(0f, Height(c, 0));
        Assert.AreEqual(1f, Height(c, 1));
        Assert.IsGreaterThan(0f, Height(c, 4));
        Assert.AreEqual(0f, Height(c, 5));
    }

    [TestMethod]
    public void EmptyMediumNeedsNoTerrainButStillRequiresAValidProfile()
    {
        Assert.IsTrue(GroundFogNativeConstants.TryCreate(Profile with { Density = 0 }, 100,
            default, [], 0, out var c));
        Assert.AreEqual(default, c);
        Assert.IsTrue(GroundFogNativeConstants.TryCreate(Profile with
            { ExtinctionPerMeter = Vector3.Zero, SourceRadiancePerMeter = Vector3.Zero }, 100,
            default, [], 0, out c));
        Assert.AreEqual(default, c);
        Assert.IsFalse(GroundFogNativeConstants.TryCreate(Profile with
            { Density = 0, MaximumHeightAboveTerrainMeters = float.NaN }, 100, default, [], 0, out c));
        Assert.AreEqual(default, c);
    }

    [TestMethod]
    public void UnsupportedChartsAndNonrepresentableProfilesFailClosed()
    {
        Span<float> heights = stackalloc float[16];
        heights.Clear();
        foreach (var chart in new[] { Footprint with { MinimumU = -.1 }, Footprint with { MaximumV = double.NaN },
                     Footprint with { MaximumU = Footprint.MinimumU }, Footprint with { MaximumV = 1.01 } })
        {
            Assert.IsFalse(GroundFogNativeConstants.TryCreate(Profile, 100, chart, heights, 1, out var c));
            Assert.AreEqual(default, c);
        }
        Assert.IsFalse(GroundFogNativeConstants.TryCreate(Profile, 100, Footprint, heights[..15], 1, out _));
        Assert.IsFalse(GroundFogNativeConstants.TryCreate(Profile, 100, Footprint, heights, 0, out _));
        Assert.IsFalse(GroundFogNativeConstants.TryCreate(Profile with { Density = float.Epsilon },
            100, Footprint, heights, 1, out _));
        Assert.IsFalse(GroundFogNativeConstants.TryCreate(Profile with { ExtinctionPerMeter = new(float.Epsilon, 0, 0) },
            100, Footprint, heights, 1, out _));
        heights.Fill(float.NaN);
        Assert.IsFalse(GroundFogNativeConstants.TryCreate(Profile, 100, Footprint, heights, ushort.MaxValue, out var failed));
        Assert.AreEqual(default, failed);
    }

    [TestMethod]
    public void NormalizedRadialSupportNeverExpandsAuthoredBounds()
    {
        Span<float> heights = stackalloc float[16];
        heights.Clear();
        foreach (float radius in new[] { 100f, 4093f, 8191f })
        foreach (float minimum in new[] { -1.1f, 0f, .1f })
        {
            var profile = Profile with { MinimumRadialAltitudeMeters = minimum,
                MaximumRadialAltitudeMeters = 16.3f, MaximumHeightAboveTerrainMeters = 8.7f };
            Assert.IsTrue(GroundFogNativeConstants.TryCreate(profile, radius, Footprint,
                heights, ushort.MaxValue, out var c));
            Assert.IsGreaterThanOrEqualTo((double)minimum, (double)c.Radial.X * radius,
                "Rounded radial minimum expanded fog below its authored support.");
            Assert.IsLessThanOrEqualTo((double)profile.MaximumRadialAltitudeMeters, (double)c.Radial.Y * radius,
                "Rounded radial maximum expanded fog above its authored support.");
            Assert.IsLessThanOrEqualTo((double)profile.MaximumHeightAboveTerrainMeters, (double)c.Radial.Z * radius,
                "Rounded terrain-relative height expanded fog above its authored support.");
        }
    }

    [TestMethod]
    public void CodecAllocatesNoRetainedHeightStorage()
    {
        Span<float> heights = stackalloc float[16];
        heights.Fill(1);
        for (int i = 0; i < 32; i++)
            Assert.IsTrue(GroundFogNativeConstants.TryCreate(Profile, 100, Footprint, heights, ushort.MaxValue, out _));
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool success = true;
        for (int i = 0; i < 100; i++)
            success &= GroundFogNativeConstants.TryCreate(Profile, 100, Footprint, heights, ushort.MaxValue, out _);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.IsTrue(success);
        Assert.AreEqual(0L, allocated);
    }

    private static float Height(in GroundFogNativeConstants c, int index)
    {
        var vector = (index / 4) switch { 0 => c.Heights0, 1 => c.Heights1, 2 => c.Heights2, _ => c.Heights3 };
        return (index % 4) switch { 0 => vector.X, 1 => vector.Y, 2 => vector.Z, _ => vector.W };
    }
}
