using System.Globalization;
using System.Text;

namespace Groundwork.Voxels.Tests;

// Formatting controls only: these tests never invoke an allocation counter or walking probe.
internal static class WalkingWarmAllocationReport
{
    internal static string Format(long originalBytes,ReadOnlySpan<long> deltas,long emptyBytes,int scalar,long positiveBytes)
    {
        if(deltas.Length!=64)throw new ArgumentException("Exactly 64 post-failure samples required.",nameof(deltas));
        var text=new StringBuilder(2048);
        text.Append("WALKING_WARM_ALLOCATION_POST_FAILURE originalBytes=").Append(originalBytes.ToString(CultureInfo.InvariantCulture));
        text.Append("; postFailureOnly=true; attribution=UNRESOLVED; perCallRawBytes=[");
        for(var i=0;i<deltas.Length;i++)
        {
            if(i!=0)text.Append(',');
            text.Append(deltas[i].ToString(CultureInfo.InvariantCulture));
        }
        text.Append("]; emptyScalarRawBytes=").Append(emptyBytes.ToString(CultureInfo.InvariantCulture));
        text.Append("; scalarSum=").Append(scalar.ToString(CultureInfo.InvariantCulture));
        text.Append("; escapingPositiveRawBytes=").Append(positiveBytes.ToString(CultureInfo.InvariantCulture));
        text.Append("; unqualified follow-up only; counters include observer/JIT/runtime effects, not original allocation type or cause.");
        var report=text.ToString();
        if(Encoding.UTF8.GetByteCount(report)>8192)throw new InvalidOperationException("Diagnostic message cap exceeded.");
        return report;
    }
}

[TestClass]
public sealed class WalkingWarmAllocationReportTests
{
    [TestMethod]
    public void FormattingRetainsRawExtremesAndBoundsTheCompleteMessage()
    {
        var values=Enumerable.Repeat(long.MinValue,64).ToArray();values[1]=long.MaxValue;
        var text=WalkingWarmAllocationReport.Format(7264,values,-1,2016,long.MaxValue);
        Assert.IsTrue(text.Contains("originalBytes=7264",StringComparison.Ordinal));
        Assert.IsTrue(text.Contains("-9223372036854775808,9223372036854775807",StringComparison.Ordinal));
        Assert.IsTrue(text.Contains("emptyScalarRawBytes=-1",StringComparison.Ordinal));
        Assert.IsTrue(text.Contains("postFailureOnly=true; attribution=UNRESOLVED",StringComparison.Ordinal));
        Assert.IsLessThanOrEqualTo(8192,Encoding.UTF8.GetByteCount(text));
    }

    [TestMethod]
    public void IncompleteSamplesCannotBecomeACompleteDiagnostic()
    {
        Assert.ThrowsExactly<ArgumentException>(()=>WalkingWarmAllocationReport.Format(7264,new long[63],0,2016,24));
        Assert.ThrowsExactly<ArgumentException>(()=>WalkingWarmAllocationReport.Format(7264,new long[65],0,2016,24));
    }
}
