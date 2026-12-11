using System.Buffers.Binary;
using System.Security.Cryptography;
using Groundwork.Voxels;

namespace Groundwork.LooseBodyPrototype;

// Explicit canonical values, never runtime struct padding or JSON observer allocations.
// This v2 sequence format intentionally differs from historical JSON verification hashes.
internal static class FleetVerificationHash
{
    internal const string Schema = "wp18-binary-tick-state-v2";
    internal static void Begin(IncrementalHash hash) => hash.AppendData("wp18-binary-tick-state-v2\0"u8);

    internal static void AppendTick(IncrementalHash hash, int tick, LooseBodyFleetStatistics stats,
        ReadOnlySpan<LooseBodySnapshot> snapshot)
    {
        // One fixed stack buffer per tick, outside the body loop. Every appended byte is
        // written explicitly. Integers and IEEE floating bit patterns are little endian.
        Span<byte> bytes = stackalloc byte[142];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, tick);
        BinaryPrimitives.WriteInt32LittleEndian(bytes[4..], stats.Bodies);
        BinaryPrimitives.WriteInt32LittleEndian(bytes[8..], stats.Active);
        BinaryPrimitives.WriteInt32LittleEndian(bytes[12..], stats.Sleeping);
        BinaryPrimitives.WriteInt32LittleEndian(bytes[16..], stats.WakeDebt);
        BinaryPrimitives.WriteInt32LittleEndian(bytes[20..], stats.WakeRechecks);
        BinaryPrimitives.WriteInt32LittleEndian(bytes[24..], stats.Sweeps);
        BinaryPrimitives.WriteInt32LittleEndian(bytes[28..], stats.HeldBodies);
        BinaryPrimitives.WriteInt32LittleEndian(bytes[32..], stats.CachedHolds);
        BinaryPrimitives.WriteInt32LittleEndian(bytes[36..], stats.ExecutedSweeps);
        BinaryPrimitives.WriteInt32LittleEndian(bytes[40..], snapshot.Length);
        hash.AppendData(bytes[..44]);
        foreach (ref readonly var body in snapshot)
        {
            BinaryPrimitives.WriteInt32LittleEndian(bytes, body.Id.Slot);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes[4..], body.Id.Generation);
            Double(bytes,12,body.State.Position.X); Double(bytes,20,body.State.Position.Y); Double(bytes,28,body.State.Position.Z);
            Single(bytes,36,body.State.Orientation.X); Single(bytes,40,body.State.Orientation.Y);
            Single(bytes,44,body.State.Orientation.Z); Single(bytes,48,body.State.Orientation.W);
            Double(bytes,52,body.State.Velocity.X); Double(bytes,60,body.State.Velocity.Y); Double(bytes,68,body.State.Velocity.Z);
            Double(bytes,76,body.State.AngularVelocity.X); Double(bytes,84,body.State.AngularVelocity.Y); Double(bytes,92,body.State.AngularVelocity.Z);
            BinaryPrimitives.WriteInt32LittleEndian(bytes[100..], body.State.RestTicks);
            bytes[104] = body.State.Sleeping ? (byte)1 : (byte)0;
            Double(bytes,105,body.Settings.Radius); Double(bytes,113,body.Settings.Friction); Double(bytes,121,body.Settings.Restitution);
            BinaryPrimitives.WriteUInt64LittleEndian(bytes[129..], body.RequiredTerrainRevision);
            bytes[137] = body.WakePending ? (byte)1 : (byte)0;
            BinaryPrimitives.WriteInt32LittleEndian(bytes[138..], (int)body.LastStatus);
            hash.AppendData(bytes);
        }
    }

    private static void Double(Span<byte> bytes, int offset, double value) =>
        BinaryPrimitives.WriteInt64LittleEndian(bytes[offset..], BitConverter.DoubleToInt64Bits(value));
    private static void Single(Span<byte> bytes, int offset, float value) =>
        BinaryPrimitives.WriteInt32LittleEndian(bytes[offset..], BitConverter.SingleToInt32Bits(value));
}
