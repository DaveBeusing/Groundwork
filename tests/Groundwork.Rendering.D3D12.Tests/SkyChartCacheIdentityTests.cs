using System.Reflection;
using System.Runtime.CompilerServices;

namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class SkyChartCacheIdentityTests
{
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void SkyRatesFollowOnlyAcceptedChartModeChanges(bool initialAirOnly)
    {
        // Exercise the real cache admission and submission-publication code without
        // creating a device. Optical inputs and viewport remain exactly unchanged.
        var gpu = (GpuDevice)RuntimeHelpers.GetUninitializedObject(typeof(GpuDevice));
        var constantsType = typeof(GpuDevice).GetNestedType("SkyConstants", BindingFlags.NonPublic)!;
        var inputs = Activator.CreateInstance(constantsType)!;
        var needsDispatch = typeof(GpuDevice).GetMethod("NeedsSkyVrsDispatch", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var publish = typeof(GpuDevice).GetMethod("PublishSkyAtlasPrefilter", BindingFlags.Instance | BindingFlags.NonPublic)!;
        Set("_publishedSkyVrs", true);
        Set("_publishedSkyPrefilter", true);
        Set("_hasSubmittedSkyVrsInputs", true);
        Set("_submittedSkyVrsInputs", inputs);
        Set("_submittedSkyVrsAirOnlyChart", initialAirOnly);
        Set("_submittedAirOnlyChart", initialAirOnly);

        Assert.IsFalse(Needs(initialAirOnly), "An unchanged submitted chart can reuse its rates.");
        Assert.IsTrue(Needs(!initialAirOnly), "A same-camera mode switch must reclassify the changed chart.");

        // Record the opposite mode but discard it, as failed/rejected recordings
        // do before the accepted-submission publisher is reached.
        Record(!initialAirOnly);
        Assert.IsFalse(Needs(initialAirOnly), "Recording alone must not replace the submitted rate key.");
        Assert.IsTrue(Needs(!initialAirOnly));
        Assert.AreEqual(initialAirOnly, Get("_submittedAirOnlyChart"));
        Set("_recordedSkyPrefilter", false);
        publish.Invoke(gpu, null);
        Assert.IsTrue(Needs(!initialAirOnly), "Discarded work must not publish the pending mode.");
        Assert.AreEqual(initialAirOnly, Get("_submittedAirOnlyChart"));

        Record(!initialAirOnly);
        publish.Invoke(gpu, null);
        Assert.IsFalse(Needs(!initialAirOnly), "Accepted work publishes the chart and its matching rates together.");
        Assert.IsTrue(Needs(initialAirOnly), "Returning to the previous style must reclassify again.");
        Assert.AreEqual(!initialAirOnly, Get("_submittedAirOnlyChart"));

        Record(initialAirOnly);
        publish.Invoke(gpu, null);
        Assert.IsFalse(Needs(initialAirOnly));
        Assert.IsTrue(Needs(!initialAirOnly));
        Assert.AreEqual(initialAirOnly, Get("_submittedAirOnlyChart"));

        bool Needs(bool airOnly) => (bool)needsDispatch.Invoke(gpu, [inputs, airOnly])!;
        object? Get(string name) => typeof(GpuDevice).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(gpu);
        void Set(string name, object value) => typeof(GpuDevice).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(gpu, value);
        void Record(bool airOnly)
        {
            Set("_recordedSkyPrefilter", true);
            Set("_recordedSkyPrefilterDispatch", true);
            Set("_recordedPrefilterInputs", inputs);
            Set("_recordedAirOnlyChart", airOnly);
            Set("_recordedSkyVrs", true);
            Set("_recordedSkyVrsDispatch", true);
            Set("_recordedSkyVrsInputs", inputs);
            Set("_recordedSkyVrsAirOnlyChart", airOnly);
        }
    }
}
