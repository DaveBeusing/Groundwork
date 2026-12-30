using System.Numerics;
namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class LooseBodyContactSolverTests
{
    private const double Dt = LooseSpherePhysics.StepSeconds;
    private static readonly CollisionVector Center = new(0, 0, 4096);

    private static LooseSphereState State(CollisionVector offset, CollisionVector velocity, CollisionVector spin = default)
    {
        var position = Center + offset;
        return new(position.Planet, Quaternion.Identity,
            (velocity + new CollisionVector(LooseBodyContactSolver.GravityCompensation(position.Planet))).Planet, spin.Planet);
    }

    private static LooseBodyContactSolver Solve(params (LooseSphereState State, LooseSphereSettings Settings)[] bodies)
    {
        var solver = new LooseBodyContactSolver();
        solver.Begin();
        for (int i = 0; i < bodies.Length; i++) solver.Add(i, bodies[i].State, bodies[i].Settings, false, default);
        for (int pass = 0; pass < LooseBodyContactSolver.MaximumPasses; pass++)
        {
            solver.BeginPass();
            if (solver.Solve()) break;
        }
        return solver;
    }

    [TestMethod]
    [DataRow(0, 0)]
    [DataRow(.5, 2)]
    [DataRow(1, 4)]
    public void HeadOnImpactReturnsTheRestitutionShareOfTheClosingSpeed(double restitution, double separating)
    {
        var settings = new LooseSphereSettings(.25, .4, restitution);
        var solver = Solve((State(new(-.26, 0, 0), new(2, 0, 0)), settings), (State(new(.26, 0, 0), new(-2, 0, 0)), settings));
        Assert.AreEqual(1, solver.LatchedContacts);
        // Without restitution the spheres still close the last 2 cm in this step.
        double expected = restitution == 0 ? -.02 / Dt : separating;
        Assert.AreEqual(expected, solver[1].Velocity.X - solver[0].Velocity.X, 1e-6);
        Assert.AreEqual(0, solver[1].Velocity.X + solver[0].Velocity.X, 1e-9);
    }

    [TestMethod]
    public void HeavierSphereKeepsMoreOfItsMotion()
    {
        var solver = Solve((State(new(-.51, 0, 0), new(3, 0, 0)), new(.5, 0, 0)), (State(new(.25, 0, 0), default), new(.25, 0, 0)));
        // Mass grows with the cube of the radius, here 8 to 1. The gap of 1 cm closes within the step.
        double common = 3 * 8 / 9d, gap = .01 / Dt;
        Assert.AreEqual(common + gap / 9, solver[0].Velocity.X, 1e-6);
        Assert.AreEqual(common - gap * 8 / 9, solver[1].Velocity.X, 1e-6);
    }

    [TestMethod]
    public void SpheresThatPassEachOtherAreNotStopped()
    {
        // The straight line between the centers closes far faster than the gap, but the paths miss by 1 cm.
        var settings = new LooseSphereSettings(.25, .4, .2);
        var first = State(new(-.6, 0, 0), new(60, 0, 0)); var second = State(new(0, .51, 0), default);
        var solver = Solve((first, settings), (second, settings));
        Assert.AreEqual(0, solver.LatchedContacts);
        Assert.IsFalse(solver[0].Touched); Assert.IsFalse(solver[1].Touched);
    }

    [TestMethod]
    public void RandomPairsConserveMomentumLoseEnergyAndDoNotOverlap()
    {
        var random = new Random(116);
        int met = 0;
        for (int trial = 0; trial < 4000; trial++)
        {
            CollisionVector Next(double scale) => new((random.NextDouble() - .5) * scale, (random.NextDouble() - .5) * scale, (random.NextDouble() - .5) * scale);
            var one = new LooseSphereSettings(.1 + random.NextDouble() * .4, random.NextDouble(), random.NextDouble());
            var two = new LooseSphereSettings(.1 + random.NextDouble() * .4, random.NextDouble(), random.NextDouble());
            double radii = one.Radius + two.Radius;
            var direction = Next(1); direction /= direction.Length;
            var offset = direction * (radii * (1 + random.NextDouble() * .5));
            CollisionVector v1 = Next(40), v2 = Next(40), w1 = Next(20), w2 = Next(20);
            var solver = Solve((State(default, v1, w1), one), (State(offset, v2, w2), two));
            if (solver.LatchedContacts == 0) continue;
            met++;
            double m1 = Math.Pow(one.Radius, 3), m2 = Math.Pow(two.Radius, 3);
            CollisionVector a = solver[0].Velocity, b = solver[1].Velocity, s = solver[0].Spin, t = solver[1].Spin;
            Assert.IsLessThanOrEqualTo(1e-9, (a * m1 + b * m2 - v1 * m1 - v2 * m2).Length);
            double Energy(CollisionVector p, CollisionVector q, CollisionVector x, CollisionVector y) =>
                m1 * CollisionVector.Dot(p, p) + m2 * CollisionVector.Dot(q, q) +
                .4 * m1 * one.Radius * one.Radius * CollisionVector.Dot(x, x) + .4 * m2 * two.Radius * two.Radius * CollisionVector.Dot(y, y);
            double before = Energy(v1, v2, w1, w2);
            Assert.IsLessThanOrEqualTo(before * (1 + 1e-9), Energy(a, b, s, t), $"trial {trial}");
            for (int i = 0; i <= 8; i++)
                Assert.IsGreaterThanOrEqualTo(radii - 1e-6, (offset + (b - a) * (Dt * i / 8)).Length, $"trial {trial} sample {i}");
        }
        Assert.IsGreaterThan(400, met);
    }

    [TestMethod]
    public void RecoveryOfAnOverlapMovesBodiesApartWithoutLastingSpeed()
    {
        var settings = new LooseSphereSettings(.25, .4, .2);
        var solver = Solve((State(default, default), settings), (State(new(.4, 0, 0), default), settings));
        Assert.AreEqual(1, solver[1].Biased.X - solver[0].Biased.X, 1e-6);
        Assert.AreEqual(0, solver[1].Velocity.X - solver[0].Velocity.X, 1e-6);
        // Coincident centers separate along planet up instead of producing an invalid number.
        solver = Solve((State(default, default), settings), (State(default, default), settings));
        Assert.IsTrue(solver[0].Biased.Finite); Assert.AreNotEqual(solver[0].Biased, solver[1].Biased);
    }

    [TestMethod]
    public void ContactsAboveTheCapacityAreCounted()
    {
        var bodies = new (LooseSphereState, LooseSphereSettings)[128];
        Array.Fill(bodies, (State(default, default), new LooseSphereSettings(.25, .4, .2)));
        var solver = Solve(bodies);
        Assert.AreEqual(128 * 127 / 2 - LooseBodyContactSolver.MaximumContacts, solver.Dropped);
        for (int i = 0; i < 128; i++) Assert.IsTrue(solver[i].Biased.Finite);
    }
}
