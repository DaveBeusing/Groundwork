using System.Buffers.Binary;
using System.Security.Cryptography;
using Groundwork.Voxels;

namespace Groundwork.Physics.Bepu.Tests;

internal sealed class SolverReplayHarness : IDisposable
{
    internal static readonly string[] Scenarios = ["contacts", "gravity", "constraint", "rebase-pause", "edit-coverage", "fleet-max"];
    internal const int TickCount = 10000;
    internal SolverPrototypeHost Host { get; } = new();
    internal SolverBody[] Bodies { get; }
    private readonly string scenario;
    private readonly bool reverse;
    private readonly bool renderRebase;
    private PlanetLocalFrame renderFrame;
    private readonly SolverBallSocket[] joints;
    internal int Held { get; private set; }
    internal int Paused { get; private set; }
    internal int Accepted { get; private set; }
    internal int RenderRebases { get; private set; }
    internal int PhysicsOriginChanges { get; private set; }
    internal long ScannedTriangles { get; private set; }
    internal long TerrainSweeps { get; private set; }
    internal int MaximumContacts { get; private set; }
    internal long MaximumPoolBytes { get; private set; }
    private PlanetVector previousOrigin;
    private bool hasOrigin;

    internal SolverReplayHarness(string scenario, bool reverse = false, bool renderRebase = true)
    {
        this.scenario = scenario; this.reverse = reverse; this.renderRebase = renderRebase;
        int count = scenario == "fleet-max" ? 16 : scenario is "contacts" or "constraint" ? 2 : 1;
        Bodies = new SolverBody[count]; var states = new AggregateBodyState[count];
        for (int i = 0; i < count; i++)
        {
            PlanetVector position = scenario switch
            {
                "contacts" => new(i == 0 ? -1 : 1, 0, 18),
                "constraint" => new(i == 0 ? -0.5 : 0.5, 0, 18),
                "fleet-max" => new((i % 4 - 1.5) * 1.5, (i / 4 - 1.5) * 1.5, 18),
                "rebase-pause" => new(3.5, 0, 18),
                _ => new(0, 0, 17)
            };
            var velocity = scenario switch
            {
                "contacts" => new PlanetVector(i == 0 ? 0.1 : -0.1, 0, 0),
                "constraint" => new(0, i == 0 ? 0.05 : -0.05, 0),
                "rebase-pause" => new(0.04, 0, 0),
                _ => default
            };
            Bodies[i] = SolverFixtures.Body((ulong)(i + 1) * 100, scenario is "contacts" or "rebase-pause" ? SolverShapeKind.Sphere : SolverShapeKind.AggregateBoxes,
                parts: scenario == "fleet-max" ? 4 : 1);
            states[i] = SolverFixtures.State(Bodies[i], position, velocity);
        }
        Host.SetStates(states);
        joints = scenario == "constraint" ? [new(1, Bodies[0].Definition.Id, Bodies[1].Definition.Id, new(0.5, 0, 0), new(-0.5, 0, 0))] : [];
        renderFrame = PlanetLocalFrame.Create(states[0].Anchor);
    }

    internal SolverStatus Advance(int tick)
    {
        if (scenario == "edit-coverage")
        {
            if (tick == 1000)
            {
                var elements = Bodies[0].Definition.Elements.ToArray(); elements[0] = elements[0] with { Mass = 2 };
                var edit = AggregateDynamics.Rebuild(Bodies[0].Definition, Host.States[0], elements,
                    Bodies[0].Definition.Connections, Bodies[0].Definition.Revision + 1);
                SolverPrototypeHost.Check(edit.Status == AggregateStatus.Ready, "Replay edit");
                Bodies[0] = Bodies[0] with { Definition = edit.Definition }; Host.SetStates([edit.State]);
            }
            if (tick == 2000) Host.ReplaceTerrain(18);
            if (tick == 2010) Host.ReplaceTerrain(16);
            if (tick == 3000) Host.RevokeCoverage();
            if (tick == 3010) Host.RestoreCoverage();
        }
        bool pause = scenario == "rebase-pause" && tick is >= 4000 and < 4100;
        var gravity = scenario is "gravity" or "edit-coverage" ? new PlanetVector(0, 0, -1) : default;
        var status = Host.Advance(Bodies, gravity, joints, pause, reverse);
        if (status == SolverStatus.Ready) Accepted++;
        else if (status == SolverStatus.Paused) Paused++;
        else if (status == SolverStatus.CoverageUnavailable && scenario == "edit-coverage") Held++;
        else throw new InvalidOperationException($"{scenario}/{tick}: {status}");
        if (Host.Last.Status == SolverStatus.Ready)
        {
            if (hasOrigin && Host.Last.Origin != previousOrigin) PhysicsOriginChanges++;
            previousOrigin = Host.Last.Origin; hasOrigin = true;
        }
        ScannedTriangles += Host.Last.ScannedTriangles; TerrainSweeps += Host.Last.TerrainSweeps;
        MaximumContacts = Math.Max(MaximumContacts, Host.Last.ContactCount); MaximumPoolBytes = Math.Max(MaximumPoolBytes, Host.Adapter.PoolHighWaterBytes);
        if (renderRebase && renderFrame.TryRebase(new(Host.States[0].Anchor.X + (tick / 100 % 2 == 0 ? 32 : -32), Host.States[0].Anchor.Y, Host.States[0].Anchor.Z), out var updated)) { renderFrame = updated; RenderRebases++; }
        return status;
    }

    internal string ReplayHash()
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (int tick = 0; tick < TickCount; tick++)
        {
            var status = Advance(tick); Append(hash, (long)status); Append(hash, checked((long)Host.GlobalTick));
            Append(hash, checked((long)Host.Last.Terrain.TerrainRevision)); Append(hash, Host.ContactValues.Length);
            foreach (var contact in Host.ContactValues)
            {
                Append(hash, checked((long)contact.BodyA)); Append(hash, checked((long)contact.BodyB));
                Vector(hash, contact.Position, 1e-4); Vector(hash, contact.Normal, 1e-6); Number(hash, contact.Depth, 1e-4);
            }
            foreach (var state in Host.States)
            {
                Append(hash, checked((long)state.BodyId)); Append(hash, checked((long)state.Revision)); Append(hash, checked((long)state.Tick));
                Vector(hash, state.Anchor, 1e-4); Number(hash, state.Orientation.X, 1e-6); Number(hash, state.Orientation.Y, 1e-6);
                Number(hash, state.Orientation.Z, 1e-6); Number(hash, state.Orientation.W, 1e-6);
                Vector(hash, state.LinearMomentum, 1e-4); Vector(hash, state.AngularMomentum, 1e-4);
            }
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    private static void Vector(IncrementalHash hash, PlanetVector p, double q) { Number(hash, p.X, q); Number(hash, p.Y, q); Number(hash, p.Z, q); }
    private static void Number(IncrementalHash hash, double value, double q) => Append(hash, checked((long)Math.Round(value / q, MidpointRounding.ToEven)));
    private static void Append(IncrementalHash hash, long value) { Span<byte> bytes = stackalloc byte[8]; BinaryPrimitives.WriteInt64LittleEndian(bytes, value); hash.AppendData(bytes); }
    public void Dispose() => Host.Dispose();
}

internal static class SolverFixtures
{
    internal static SolverBody Body(ulong id, SolverShapeKind shape = SolverShapeKind.AggregateBoxes, int parts = 1, double mass = 1)
    {
        var elements = new AggregateElement[parts]; var links = new AggregateConnection[parts - 1];
        for (int i = 0; i < parts; i++)
        {
            elements[i] = new(id + (ulong)i, mass, parts == 1 ? default : new((i % 2 - 0.5) * 0.25, (i / 2 - 0.5) * 0.25, 0),
                parts == 1 ? new(1, 1, 1) : new(0.25, 0.25, 0.25), PlanetFlightOrientation.Identity);
            if (i > 0) links[i - 1] = new(id + (ulong)i - 1, id + (ulong)i);
        }
        SolverPrototypeHost.Check(AggregateConstruction.TryBuild(elements, links, out var bodies, out _), "Aggregate fixture");
        return new(bodies[0], shape, 0.5);
    }
    internal static AggregateBodyState State(SolverBody body, PlanetVector position, PlanetVector velocity = default, PlanetVector spin = default)
    {
        SolverPrototypeHost.Check(AggregateDynamics.TryCreateState(body.Definition, position, PlanetFlightOrientation.Identity,
            velocity, spin, out var state), "State fixture");
        return state;
    }
}
