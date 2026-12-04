using System.Buffers.Binary;
using System.Security.Cryptography;
using Groundwork.Voxels;

namespace Groundwork.Voxels.Tests;

// Shared by the tests and the standalone measurement executable. No test-framework dependency.
internal sealed class AggregateReplayHarness
{
    internal static readonly string[] Scenarios = ["isotropic", "anisotropic", "gravity", "wrench", "edit-pause-rebase", "fleet", "fleet-max"];
    internal const int TickCount = 10_000;
    private readonly string scenario;
    private readonly bool rebase;
    private PlanetLocalFrame frame;
    internal AggregateDefinition[] Definitions { get; }
    internal AggregateBodyState[] States { get; }
    internal double MaximumQuaternionError { get; private set; }
    internal double InitialEnergy { get; }
    internal int Rebases { get; private set; }

    internal AggregateReplayHarness(string scenario, bool reverse = false, bool rebase = true)
    {
        this.scenario = scenario;
        this.rebase = rebase;
        int bodies = scenario is "fleet" or "fleet-max" ? 64 : 1;
        int parts = scenario is "wrench" or "fleet-max" ? 64 : scenario is "gravity" or "edit-pause-rebase" ? 2 : 1;
        var elements = new List<AggregateElement>();
        var connections = new List<AggregateConnection>();
        for (int body = 0; body < bodies; body++)
        {
            for (int part = 0; part < parts; part++)
            {
                ulong id = (ulong)(body * parts + part + 1);
                elements.Add(new(id, 2, new(part * 0.5, 0, 0), scenario == "isotropic" || scenario == "fleet" ? new(1, 1, 1) : new(1, 2, 3), PlanetFlightOrientation.Identity));
                if (part > 0) connections.Add(new(id - 1, id));
            }
        }
        if (reverse) { elements.Reverse(); connections.Reverse(); }
        if (!AggregateConstruction.TryBuild(elements.ToArray(), connections.ToArray(), out var definitions, out var status))
            throw new InvalidOperationException($"Fixture build failed: {status}");
        Definitions = definitions;
        States = new AggregateBodyState[bodies];
        for (int i = 0; i < bodies; i++)
            if (!AggregateDynamics.TryCreateState(Definitions[i], new(1_000_000 + i * 10, 200, -300), PlanetFlightOrientation.Identity, new(2, 1, -0.5), new(0.13, 0.21, 0.34), out States[i]))
                throw new InvalidOperationException("Fixture state failed.");
        frame = PlanetLocalFrame.Create(States[0].Anchor);
        InitialEnergy = Energy();
    }

    internal void Advance(int tick)
    {
        for (int i = 0; i < States.Length; i++)
        {
            if (scenario == "edit-pause-rebase" && tick == 5000)
            {
                var elements = Definitions[i].Elements.ToArray();
                elements[1] = elements[1] with { Mass = 3, LocalCenter = new(0.75, 0, 0) };
                var edit = AggregateDynamics.Rebuild(Definitions[i], States[i], elements, Definitions[i].Connections, Definitions[i].Revision + 1);
                if (edit.Status != AggregateStatus.Ready) throw new InvalidOperationException($"Edit failed: {edit.Status}");
                Definitions[i] = edit.Definition;
                States[i] = edit.State;
            }
            var wrench = scenario == "wrench" ? new AggregateWrench(new(0.25, 0.5, -0.125), new(0.01, -0.02, 0.03)) : default;
            var gravity = scenario == "gravity" ? new PlanetVector(0, -1, 0) : default;
            bool paused = scenario == "edit-pause-rebase" && tick is >= 4000 and < 4100;
            var next = AggregateDynamics.Step(Definitions[i], States[i], wrench, gravity, paused);
            if (next.Status != (paused ? AggregateStatus.Paused : AggregateStatus.Advanced))
                throw new InvalidOperationException($"{scenario}/{tick}/{i}: {next.Status}");
            States[i] = next.State;
            var q = next.State.Orientation;
            MaximumQuaternionError = Math.Max(MaximumQuaternionError, Math.Abs(q.X * q.X + q.Y * q.Y + q.Z * q.Z + q.W * q.W - 1));
        }
        if (scenario == "edit-pause-rebase" && rebase && frame.TryRebase(States[0].Anchor, out var nextFrame))
        {
            frame = nextFrame;
            Rebases++;
            var position = AggregateDynamics.GetCenterOfMass(Definitions[0], States[0]);
            if (frame.ToPlanetDouble(frame.ToLocalDouble(position)) != position) throw new InvalidOperationException("Rebase round-trip changed authoritative coordinates.");
        }
    }

    internal double Energy()
    {
        var omega = AggregateDynamics.GetAngularVelocity(Definitions[0], States[0]);
        var l = States[0].AngularMomentum;
        return 0.5 * (omega.X * l.X + omega.Y * l.Y + omega.Z * l.Z);
    }

    internal long OwnedPayloadBytes => Definitions.Sum(d => 96L * d.Elements.Length + 16L * d.Connections.Length + 96L) + States.Length * 128L;

    internal string ReplayHash()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        Span<byte> bytes = stackalloc byte[8];
        for (int tick = 0; tick < TickCount; tick++)
        {
            Advance(tick);
            foreach (var state in States)
            {
                BinaryPrimitives.WriteUInt64LittleEndian(bytes, state.BodyId); hash.AppendData(bytes);
                BinaryPrimitives.WriteUInt64LittleEndian(bytes, state.Revision); hash.AppendData(bytes);
                BinaryPrimitives.WriteUInt64LittleEndian(bytes, state.Tick); hash.AppendData(bytes);
                AppendVector(hash, state.Anchor, 1e-6);
                AppendNumber(hash, state.Orientation.X, 1e-10); AppendNumber(hash, state.Orientation.Y, 1e-10);
                AppendNumber(hash, state.Orientation.Z, 1e-10); AppendNumber(hash, state.Orientation.W, 1e-10);
                AppendVector(hash, state.LinearMomentum, 1e-9); AppendVector(hash, state.AngularMomentum, 1e-9);
            }
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static void AppendVector(IncrementalHash hash, PlanetVector value, double quantum)
    {
        AppendNumber(hash, value.X, quantum); AppendNumber(hash, value.Y, quantum); AppendNumber(hash, value.Z, quantum);
    }

    private static void AppendNumber(IncrementalHash hash, double value, double quantum)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(bytes, checked((long)Math.Round(value / quantum, MidpointRounding.ToEven)));
        hash.AppendData(bytes);
    }
}
