namespace Groundwork.Rendering.D3D12.Tests;

[TestClass]
public sealed class DirectRetentionNameTests
{
    [TestMethod]
    [DataRow("Live root, Name: |session:root|, Refcount: 1", true)]
    [DataRow("Live root, Name: '|session:root|', Refcount: 1", true)]
    [DataRow("Live root, Name: \"|session:root|\", Refcount: 1", true)]
    [DataRow("Live root, Name: |session:root|suffix, Refcount: 1", false)]
    [DataRow("Live root, Name: prefix|session:root|, Refcount: 1", false)]
    [DataRow("Live root, Name: other, note: |session:root|", false)]
    [DataRow("Live root |session:root|", false)]
    [DataRow("Live root, Name: |session:root|", false)]
    [DataRow("Live root, Name: |Session:root|, Refcount: 1", false)]
    public void CompleteNativeNameFieldMustMatch(string description, bool expected) =>
        Assert.AreEqual(expected, GpuDevice.MatchesLiveObjectName(description, "|session:root|"));
}
