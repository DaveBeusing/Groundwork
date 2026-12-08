using System.Text.Json;
using System.Text.Json.Serialization;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

internal sealed partial class FleetHost
{
    private static readonly JsonSerializerOptions HoldReportOptions = new()
    { WriteIndented=true, IncludeFields=true, NumberHandling=JsonNumberHandling.AllowNamedFloatingPointLiterals };
    internal static void RunHoldDiagnostic(string output)
    {
        // All trace backing is allocated before the first borrowed diagnostic read.
        var trace=new LooseBodyHoldTrace();
        using var host=new FleetHost("mixed-lod-slope-wall");
        host.Fleet.HoldTrace=trace;
        int advanced=0;
        while(advanced<1024 && !trace.Frozen)
        {
            trace.Tick=host.tick;
            host.Advance();
            advanced++;
        }
        host.Fleet.HoldTrace=null;
        // Advance requires Completed before publication/adoption. Formatting starts after all reads exit.
        static object Export(LooseBodyHoldTrace t) => new
        {
            t.Tick, t.Body, t.CollisionIdentity, t.Stamp, t.Terrain, t.Input, t.Settings, t.Limits, t.Result,
            t.CellSizeMeters, skinLatticeUnits=1e-4,
            inputBits=new
            {
                position=Bits(t.Input.Position), velocity=Bits(t.Input.Velocity), angularVelocity=Bits(t.Input.AngularVelocity),
                settings=new[] { BitConverter.DoubleToInt64Bits(t.Settings.Radius), BitConverter.DoubleToInt64Bits(t.Settings.Friction), BitConverter.DoubleToInt64Bits(t.Settings.Restitution) },
                orientation=new[] { BitConverter.SingleToInt32Bits(t.Input.Orientation.X), BitConverter.SingleToInt32Bits(t.Input.Orientation.Y),
                    BitConverter.SingleToInt32Bits(t.Input.Orientation.Z), BitConverter.SingleToInt32Bits(t.Input.Orientation.W) }
            },
            t.Overflow, sweeps=t.Sweeps.AsSpan(0,t.SweepCount).ToArray(),
            iterations=t.Iterations.AsSpan(0,t.IterationCount).ToArray()
        };
        var report=new
        {
            schema="wp18-first-executed-hold-v1", scenario="mixed-lod-slope-wall", maximumTicks=1024, advancedTicks=advanced,
            found=trace.Frozen, actualCacheMiss=trace.Frozen,
            original=trace.Frozen?Export(trace):null,
            acceleratedReplay=trace.Frozen?Export(trace.AcceleratedReplay!):null,
            exhaustiveReplay=trace.Frozen?Export(trace.ExhaustiveReplay!):null,
            acceleratedEqual=trace.Frozen && trace.Result==trace.AcceleratedReplay!.Result,
            exhaustiveEqual=trace.Frozen && trace.Result==trace.ExhaustiveReplay!.Result,
            geometry=host.GeometryEvidence,
            limitations="Diagnostic only, no timing/allocation qualification. Original execution and both replays run in the same borrowed read. Existing solver and query limits are unchanged. Memoized holds never trigger capture."
        };
        string path=Path.GetFullPath(output);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path,JsonSerializer.Serialize(report,HoldReportOptions));
        Console.WriteLine(trace.Frozen ? "First executed hold captured; diagnostic report retained." : "Completed 1024 ticks without a newly executed hold; diagnostic only.");
    }
    private static long[] Bits(PlanetVector v) => [BitConverter.DoubleToInt64Bits(v.X),BitConverter.DoubleToInt64Bits(v.Y),BitConverter.DoubleToInt64Bits(v.Z)];
}
