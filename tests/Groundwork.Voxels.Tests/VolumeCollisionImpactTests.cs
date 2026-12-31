using System.Numerics;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class VolumeCollisionImpactTests
{
    [TestMethod]
    public void SphereHeadOnMatchesAnalyticTimeOfImpact()
    {
        var x=new CollisionVector(-4,-4,0);var y=new CollisionVector(4,-4,0);var z=new CollisionVector(0,4,0);
        var a=new CollisionVector(0,0,2);
        var outcome=VolumeCollision.CapsuleTriangleImpact(a,a,new(0,0,-2),.5,x,y,z,out var time,out var start);
        Assert.AreEqual(VolumeImpactOutcome.Hit,outcome);
        Assert.AreEqual(2d,start,1e-12);
        Assert.AreEqual(.75,time,1e-12);
        Assert.IsLessThanOrEqualTo(.75,time);
        // Oblique capsule hitting a vertex: axis endpoint reaches the triangle corner sphere.
        outcome=VolumeCollision.CapsuleTriangleImpact(new(3,0,0),new(3,0,2),new(-3,0,0),.25,
            new(0,0,1),new(-1,1,1),new(-1,-1,1),out time,out _);
        Assert.AreEqual(VolumeImpactOutcome.Hit,outcome);
        Assert.AreEqual((3-.25)/3,time,1e-12);
    }

    [TestMethod]
    public void TangentialAndSeparatingMotionIsCertifiedClear()
    {
        var x=new CollisionVector(-4,-4,0);var y=new CollisionVector(4,-4,0);var z=new CollisionVector(0,4,0);
        // Parallel to the face just outside the threshold, across the whole triangle.
        Assert.AreEqual(VolumeImpactOutcome.None,VolumeCollision.CapsuleTriangleImpact(new(-2,0,.2500001),new(-2,0,1.5),
            new(4,0,0),.25,x,y,z,out _,out _));
        Assert.AreEqual(VolumeImpactOutcome.None,VolumeCollision.CapsuleTriangleImpact(new(0,0,.3),new(0,0,1),
            new(0,0,3),.25,x,y,z,out _,out _));
        // A shallow dip below the threshold in the middle of a long motion is still found.
        var hit=VolumeCollision.CapsuleTriangleImpact(new(-20,0,.26),new(-20,0,1),new(40,0,-.02),.25,x,y,z,out var time,out _);
        Assert.AreEqual(VolumeImpactOutcome.Hit,hit);
        Assert.IsTrue(time is >.4 and <.6,time.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    [TestMethod]
    public void NonFiniteInputIsUncertainNeverClear()
    {
        var x=new CollisionVector(0,0,0);var y=new CollisionVector(1,0,0);var z=new CollisionVector(0,1,0);
        Assert.AreEqual(VolumeImpactOutcome.Uncertain,VolumeCollision.CapsuleTriangleImpact(new(double.NaN,0,1),new(0,0,2),
            new(1,0,0),.25,x,y,z,out _,out _));
        Assert.AreEqual(VolumeImpactOutcome.Uncertain,VolumeCollision.CapsuleTriangleImpact(new(0,0,1),new(0,0,2),
            new(double.PositiveInfinity,0,0),.25,x,y,z,out _,out _));
        Assert.AreEqual(VolumeImpactOutcome.Uncertain,VolumeCollision.CapsuleTriangleImpact(new(0,0,1),new(0,0,2),
            new(1,0,0),0,x,y,z,out _,out _));
    }

    [TestMethod]
    public void RandomCapsuleTrianglePairsAgreeWithIndependentReference()
    {
        var random=new Random(329);
        int hits=0,clear=0,starts=0;
        for(var i=0;i<1500;i++)
        {
            var x=RandomPoint(random,2);var y=RandomPoint(random,2);var z=RandomPoint(random,2);
            var a=RandomPoint(random,3);
            var b=random.Next(4)==0?a:a+RandomPoint(random,1.2);
            var motion=RandomPoint(random,3);
            if(i%5==0)
            {
                // Bias towards grazing: aim the motion so that the axis passes near the triangle.
                var target=(x+y+z)*(1d/3)+RandomPoint(random,.6);
                motion=target-a;
            }
            var threshold=.05+random.NextDouble()*.5;
            var outcome=VolumeCollision.CapsuleTriangleImpact(a,b,motion,threshold,x,y,z,out var time,out var start);
            Assert.AreNotEqual(VolumeImpactOutcome.Uncertain,outcome,$"case {i}");
            Assert.AreEqual(Reference(a,b,motion,0,x,y,z),start,1e-9,$"case {i}");
            const int samples=400;
            if(outcome==VolumeImpactOutcome.None)
            {
                clear++;
                for(var s=0;s<=samples;s++)
                    Assert.IsGreaterThan(threshold-1e-7,Reference(a,b,motion,s/(double)samples,x,y,z),$"case {i} sample {s}");
                continue;
            }
            if(start<=threshold){starts++;Assert.AreEqual(0d,time);continue;}
            hits++;
            Assert.IsTrue(time is >=0 and <=1,$"case {i}");
            // No sampled time before the reported impact is inside the threshold (no tunnelling) ...
            for(var s=0;s<=samples;s++)
            {
                var t=time*s/samples;
                Assert.IsGreaterThan(threshold-1e-7,Reference(a,b,motion,t,x,y,z),$"case {i} before {t}");
            }
            // ... and the impact is real: the reference reaches the threshold at the reported time.
            Assert.AreEqual(threshold,Reference(a,b,motion,time,x,y,z),2e-6,$"case {i} at {time}");
        }
        Assert.IsGreaterThan(200,hits);Assert.IsGreaterThan(200,clear);Assert.IsGreaterThan(10,starts);
    }

    [TestMethod]
    public void OnePassMatchesExhaustiveConservativeSweepClassification()
    {
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Edge(),
            WalkingNoPolicyIterationTests.Wall());
        var random=new Random(116);
        int compared=0,contacts=0;
        for(var i=0;i<600;i++)
        {
            var a=new CollisionVector(30+random.NextDouble()*5,30+random.NextDouble()*5,30.5+random.NextDouble()*4);
            var b=random.Next(3)==0?a:a+new CollisionVector(random.NextDouble()*.4-.2,random.NextDouble()*.4-.2,.4+random.NextDouble());
            var body=new VolumeCapsule(fixture.Position(a),fixture.Position(b),.25);
            var motion=new PlanetVector(random.NextDouble()*4-2,random.NextDouble()*4-2,random.NextDouble()*4-2);
            var oracle=VolumeCollision.Sweep(fixture.Generation,body,motion,new(16_000_000,256),exhaustive:true);
            var exact=VolumeCollision.SweepImpact(fixture.Generation,body,motion,VolumeQueryLimits.Default,0,out var uncertain);
            Assert.IsFalse(uncertain,$"case {i}");
            if(exact.Status is VolumeQueryStatus.Clear or VolumeQueryStatus.Contact)
                Assert.AreEqual(2,exact.TriangleTests,$"case {i}"); // One logical charge per ordinal.
            if(oracle.Status is not (VolumeQueryStatus.Clear or VolumeQueryStatus.Contact or VolumeQueryStatus.InitialOverlap))continue;
            if(oracle.Status==VolumeQueryStatus.InitialOverlap){Assert.AreEqual(oracle.Status,exact.Status,$"case {i}");compared++;continue;}
            if(exact.Status==VolumeQueryStatus.Contact)
            {
                // The exact result is never later than the conservative one.
                if(oracle.Status==VolumeQueryStatus.Contact)
                {
                    contacts++;
                    Assert.IsLessThanOrEqualTo(oracle.Fraction+1e-9,exact.Fraction,$"case {i}");
                    Assert.AreEqual(oracle.Fraction,exact.Fraction,2e-4,$"case {i}");
                    Assert.IsGreaterThan(.99,Dot(oracle.Normal,exact.Normal),$"case {i}");
                }
                else Assert.AreEqual(VolumeQueryStatus.Clear,oracle.Status);
            }
            else Assert.AreEqual(VolumeQueryStatus.Clear,oracle.Status,$"case {i} exact={exact} oracle={oracle}");
            compared++;
        }
        Assert.IsGreaterThan(300,compared);Assert.IsGreaterThan(50,contacts);
    }

    [TestMethod]
    public void BandApproachKeepsRMinusSkinUnderEndpointDeviation()
    {
        // #329 review: the mean motion runs parallel to the floor, so the approach test certifies
        // no approach, but endpoint A descends by the endpoint deviation. Passing would end the
        // pass below r-skin; the band rule must block at the start. Floor at z=48, cell size 1.
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Floor());
        const double r=.25,skin=1e-4,deviation=2.4e-5;
        foreach(var (height,blocks) in new[]{(r-skin+1e-5,true),(r-skin+deviation+1e-6,false)})
        {
            var a=new CollisionVector(64,64,48+height);var b=a+new CollisionVector(0,0,1);
            var endA=a+new CollisionVector(.1,0,-deviation);var endB=b+new CollisionVector(.1,0,deviation);
            var result=VolumeCollision.SweepImpact(fixture.Generation,fixture.Body(a,b),new(.1,0,0),
                VolumeQueryLimits.Default,0,out var uncertain,fixture.Position(endA),fixture.Position(endB));
            Assert.IsFalse(uncertain,$"{height}");
            if(blocks)
            {
                Assert.IsLessThan(r-skin,endA.Z-48,"The unblocked pass would end below r-skin.");
                Assert.AreEqual(VolumeQueryStatus.Contact,result.Status,$"{height}");
                Assert.AreEqual(0d,result.Fraction);
            }
            else
            {
                Assert.IsGreaterThanOrEqualTo(r-skin,endA.Z-48);
                Assert.AreEqual(VolumeQueryStatus.Clear,result.Status,$"{height}");
            }
        }
    }

    [TestMethod]
    public void PassChargesEveryOrdinalAndExhaustionFailsClosed()
    {
        using var terrain=new Terrain();
        var count=terrain.Generation.Artifacts!.Meshes.Sum(m=>m.Triangles.Length);
        var body=Terrain.Body(new(0,0,2001.2));
        var full=VolumeCollision.SweepImpact(terrain.Generation,body,new(.06,0,0),VolumeQueryLimits.Default,1e-4,out var uncertain);
        Assert.IsFalse(uncertain);
        Assert.AreEqual(count,full.TriangleTests);
        foreach(var limit in new[]{1,count/2,count-1})
        {
            var limited=VolumeCollision.SweepImpact(terrain.Generation,body,new(.06,0,0),new(limit,64),1e-4,out uncertain);
            Assert.AreEqual(VolumeQueryStatus.BudgetExceeded,limited.Status);
            Assert.AreEqual(limit,limited.TriangleTests);
        }
        var exact=VolumeCollision.SweepImpact(terrain.Generation,body,new(.06,0,0),new(count,1),1e-4,out _);
        Assert.AreEqual(full,exact);
    }

    [TestMethod]
    public void ExactSlideWalksBumpyTerrainWhereConservativeAdvancementExhausts()
    {
        using var terrain=new Terrain();
        var count=terrain.Generation.Artifacts!.Meshes.Sum(m=>m.Triangles.Length);
        var oldExhausted=Walk(terrain.Generation,exact:false,out _,out _);
        Assert.IsGreaterThan(0,oldExhausted,"The retained conservative path must reproduce exhaustion.");
        var newHeld=Walk(terrain.Generation,exact:true,out var moved,out var maximumTests);
        Assert.AreEqual(0,newHeld);
        Assert.AreEqual(240,moved);
        // Validation, initial support, horizontal, destination support, fall and clearance stay
        // within the unchanged 2M allowance; each horizontal pass charges one ordinal sweep.
        Assert.IsLessThanOrEqualTo(10*count,maximumTests);
        Console.WriteLine($"triangles={count} conservative exhausted={oldExhausted}/240 exact maximum step charge={maximumTests}");
    }

    [TestMethod]
    public void ExactSlideNeverPenetratesAWallAndSlidesAlongIt()
    {
        using var terrain=new Terrain(wall:true);
        var state=new PlanetWalkState(new(0,0,2001.2),new(1,0,0),default);
        var wallX=terrain.WallX;
        var sideways=0d;
        for(var i=0;i<180;i++)
        {
            var result=VolumeWalker.StepWithExactSlide(terrain.Generation,state,.8,-.6,VolumeQueryLimits.Default,out var status);
            Assert.AreEqual(VolumeQueryStatus.Clear,status,$"step {i}");
            Assert.AreEqual(VolumeQueryStatus.Clear,VolumeWalker.Validate(terrain.Generation,result.State,VolumeQueryLimits.Default).Status,$"step {i}");
            Assert.IsLessThan(wallX-.25,result.State.Position.X,$"step {i}");
            if(result.State.Position.X>wallX-.3)sideways+=Math.Abs(result.State.Position.Y-state.Position.Y);
            state=result.State;
        }
        Assert.IsGreaterThan(1d,sideways,"The body must slide along the wall instead of sticking.");
        // Straight into the wall: held in place, never through it.
        for(var i=0;i<30;i++)
        {
            state=VolumeWalker.StepWithExactSlide(terrain.Generation,state,1,0,VolumeQueryLimits.Default,out var status).State;
            Assert.AreEqual(VolumeQueryStatus.Clear,status);
            Assert.IsLessThan(wallX-.25,state.Position.X);
        }
    }

    [TestMethod]
    [DataRow(.1,0)]
    [DataRow(.1,.002)]
    [DataRow(.1,-.002)]
    [DataRow(-.1,0)]
    [DataRow(-.1,.002)]
    [DataRow(-.1,-.002)]
    [DataRow(0,.002)]
    public void ExactSlideKeepsWalkingAlongAStaticWallOnSlopedGround(double slope,double lean)
    {
        // The ground rises or falls towards the wall, and the wall leans a little because it is not exactly radial.
        using var terrain=new Terrain(slope:slope);
        var wall=Wall(lean);
        var state=new PlanetWalkState(new(1,3,2000.02+slope),new(1,0,0),default);
        for(var i=0;i<120;i++)
        {
            var result=VolumeWalker.StepWithExactSlide(terrain.Generation,state,.8,.6,VolumeQueryLimits.Default,out var status,wall);
            Assert.AreEqual(VolumeQueryStatus.Clear,status,$"step {i}");
            Assert.AreEqual(VolumeQueryStatus.Clear,VolumeWalker.Validate(terrain.Generation,result.State,VolumeQueryLimits.Default).Status,$"step {i}");
            Assert.AreEqual(VolumeQueryStatus.Clear,wall(Foot(result.State),Foot(result.State)).Status,$"step {i}");
            if(i>=60)
            {
                Assert.IsTrue(result.Grounded,$"step {i}");
                Assert.IsGreaterThan(.55*PlanetSurfaceWalker.WalkSpeed*PlanetSurfaceWalker.StepSeconds,
                    Math.Abs(result.State.Position.Y-state.Position.Y),$"step {i}");
            }
            state=result.State;
        }
        Assert.AreEqual(1.75,state.Position.X,.01,"The body must stay at the wall.");
    }

    [TestMethod]
    [DataRow(0,0)]
    [DataRow(.002,0)]
    [DataRow(-.002,0)]
    [DataRow(.002,1)]
    [DataRow(-.002,1)]
    public void ExactSlideFallsBesideAStaticWallThatLeans(double lean,double forward)
    {
        using var terrain=new Terrain(slope:0);
        var wall=Wall(lean);
        // The body touches the wall one metre above the ground.
        var foot=new PlanetVector(1.7499,0,2001);
        foot=foot with { X=foot.X+Math.Min(0,Separation(Foot(new(foot,new(1,0,0),default)),lean)) };
        var state=new PlanetWalkState(foot,new(1,0,0),default);
        var grounded=false;
        for(var i=0;i<60 && !grounded;i++)
        {
            var result=VolumeWalker.StepWithExactSlide(terrain.Generation,state,forward,0,VolumeQueryLimits.Default,out var status,wall);
            Assert.AreEqual(VolumeQueryStatus.Clear,status,$"step {i}");
            state=result.State;grounded=result.Grounded;
        }
        Assert.IsTrue(grounded,"The body must not hang on the wall.");
        Assert.AreEqual(2000d,state.Position.Z,.03);
    }

    [TestMethod]
    public void ExactSlideFallsInACornerOfTwoLeaningStaticWalls()
    {
        using var terrain=new Terrain(slope:0);
        var wall=Wall(.002);
        VolumeSweepResult Corner(VolumeCapsule start,VolumeCapsule end)
        {
            // The second wall is the first one with x and y exchanged.
            var one=wall(start,end);var two=wall(Swap(start),Swap(end));
            two=two with { Normal=new(two.Normal.Y,two.Normal.X,two.Normal.Z) };
            return one.Status==VolumeQueryStatus.Clear||two.Status==VolumeQueryStatus.Contact&&two.Fraction<one.Fraction?two:one;
        }
        static VolumeCapsule Swap(VolumeCapsule body)=>new(new(body.A.Y,body.A.X,body.A.Z),new(body.B.Y,body.B.X,body.B.Z),body.Radius);
        var state=new PlanetWalkState(new(1.745,1.745,2001),new(1,0,0),default);
        var grounded=false;
        for(var i=0;i<60 && !grounded;i++)
        {
            var result=VolumeWalker.StepWithExactSlide(terrain.Generation,state,1,-1,VolumeQueryLimits.Default,out var status,Corner);
            Assert.AreEqual(VolumeQueryStatus.Clear,status,$"step {i}");
            state=result.State;grounded=result.Grounded;
        }
        Assert.IsTrue(grounded,"The body must not hang in the corner.");
        Assert.IsGreaterThan(1.7,Math.Min(state.Position.X,state.Position.Y));
    }

    // A plane at x = 2 that faces the body. It uses the tolerance and the parallel rule of a host box sweep.
    private static Func<VolumeCapsule,VolumeCapsule,VolumeSweepResult> Wall(double lean)=>(start,end)=>
    {
        const double tolerance=1e-7;
        var normal=new PlanetVector(-Math.Cos(lean),0,Math.Sin(lean));
        var from=Separation(start,lean);var to=Separation(end,lean);
        return from<-tolerance?new(VolumeQueryStatus.InitialOverlap,0,normal,default,0)
            :to>=-tolerance?new(VolumeQueryStatus.Clear,1,default,default,0)
            :new(VolumeQueryStatus.Contact,from<=tolerance?0:(from-tolerance/2)/(from-to),normal,default,0);
    };

    private static double Separation(VolumeCapsule body,double lean)
    {
        var normal=new PlanetVector(-Math.Cos(lean),0,Math.Sin(lean));
        double At(PlanetVector p)=>Dot(new(p.X-2,p.Y,p.Z-2001),normal)-body.Radius;
        return Math.Min(At(body.A),At(body.B));
    }

    private static VolumeCapsule Foot(PlanetWalkState state)
    {
        var length=Math.Sqrt(Dot(state.Position,state.Position));
        PlanetVector At(double height)=>new(state.Position.X*(1+height/length),state.Position.Y*(1+height/length),
            state.Position.Z*(1+height/length));
        return new(At(PlanetSurfaceWalker.BodyRadius),At(PlanetSurfaceWalker.BodyHeight-PlanetSurfaceWalker.BodyRadius),
            PlanetSurfaceWalker.BodyRadius);
    }

    [TestMethod]
    public void WaterCarriesTheBodyAtTheSpeedOfTheHost()
    {
        using var terrain=new Terrain(slope:0);
        // An earlier fall does not count, because the host sets the speed of every step.
        var state=new PlanetWalkState(new(0,0,2002),new(1,0,0),new(0,0,-9));
        Swim(30,.5,0);
        Assert.AreEqual(2002,Length(state.Position),1e-4);
        Assert.AreEqual(1,state.Position.X,1e-3);
        Swim(30,0,1);
        Assert.AreEqual(2002.5,Length(state.Position),1e-4);
        Swim(30,0,-2);
        Assert.AreEqual(2001.5,Length(state.Position),1e-4);
        Assert.AreEqual(-2,state.Velocity.Z,.01);
        var landed=Swim(60,0,-2);
        Assert.IsTrue(landed.Grounded);
        Assert.AreEqual(0,Length(state.Velocity));
        Assert.AreEqual(2000,Length(state.Position),.01);
        // A rise leaves the ground. A walking step then falls again.
        Assert.IsFalse(Swim(10,0,2).Grounded);
        var height=Length(state.Position);
        var fall=VolumeWalker.StepWithExactSlide(terrain.Generation,state,0,0,VolumeQueryLimits.Default,out _);
        Assert.AreEqual(2-PlanetSurfaceWalker.GravityStrength/60,(Length(fall.State.Position)-height)*60,1e-3);

        PlanetWalkResult Swim(int steps,double forward,double speed)
        {
            PlanetWalkResult result=default;
            for(var i=0;i<steps;i++)
            {
                result=VolumeWalker.StepInWater(terrain.Generation,state,forward,0,speed,VolumeQueryLimits.Default,out var status);
                Assert.AreEqual(VolumeQueryStatus.Clear,status,$"step {i}");
                state=result.State;
            }
            return result;
        }
        static double Length(PlanetVector v)=>Math.Sqrt(v.X*v.X+v.Y*v.Y+v.Z*v.Z);
    }

    [TestMethod]
    [DataRow(.3,true)]
    [DataRow(.9,true)]
    [DataRow(1.5,false)]
    public void ASwimmerReachesTheShoreAndNeverEntersIt(double slope,bool walkable)
    {
        using var terrain=new Terrain(slope:slope);
        var state=new PlanetWalkState(new(-1,0,2000.5),new(1,0,0),default);
        var grounded=false;
        for(var i=0;i<90;i++)
        {
            var result=VolumeWalker.StepInWater(terrain.Generation,state,1,0,0,VolumeQueryLimits.Default,out var status);
            Assert.AreEqual(VolumeQueryStatus.Clear,status,$"step {i}");
            Assert.AreEqual(VolumeQueryStatus.Clear,VolumeWalker.Validate(terrain.Generation,result.State,VolumeQueryLimits.Default).Status,$"step {i}");
            state=result.State;
            grounded=result.Grounded;
        }
        Assert.AreEqual(walkable,grounded);
        if(walkable)Assert.IsGreaterThan(2001d,state.Position.Z);
    }

    [TestMethod]
    [DataRow(0,1.45)]
    [DataRow(-.01,1.45)]
    [DataRow(-.05,1.45)]
    [DataRow(-.2,1.35)]
    [DataRow(-.5,1.1)]
    [DataRow(-1.2,0)]
    public void ASwimmerRisesAlongAWallThatLeansOver(double lean,double least)
    {
        using var terrain=new Terrain(slope:0);
        var wall=Wall(lean);
        foreach(var forward in new[]{0d,1})
        {
            // The body touches the wall one metre above the ground.
            var foot=new PlanetVector(1.7,0,2001);
            for(var i=0;i<3;i++)foot=foot with { X=foot.X+(Separation(Foot(new(foot,new(1,0,0),default)),lean)-1e-6)/Math.Cos(lean) };
            var state=new PlanetWalkState(foot,new(1,0,0),default);
            for(var i=0;i<60;i++)
            {
                var result=VolumeWalker.StepInWater(terrain.Generation,state,forward,0,1.5,VolumeQueryLimits.Default,out var status,wall);
                Assert.AreEqual(VolumeQueryStatus.Clear,status,$"step {i}");
                Assert.IsGreaterThan(-1e-6,Separation(Foot(result.State),lean),$"step {i}");
                state=result.State;
            }
            Console.WriteLine($"lean {lean}, forward {forward}: {state.Position.Z-2001:F3} m");
            // A ceiling that is nearly level still holds the body.
            if(least>0)Assert.IsGreaterThan(least,state.Position.Z-2001,$"forward {forward}");
            else Assert.IsLessThan(.6,state.Position.Z-2001,$"forward {forward}");
        }
    }

    [TestMethod]
    public void ASwimmerSlidesAlongAWall()
    {
        using var terrain=new Terrain(wall:true);
        var state=new PlanetWalkState(new(0,0,2001.2),new(1,0,0),default);
        for(var i=0;i<120;i++)
        {
            state=VolumeWalker.StepInWater(terrain.Generation,state,.8,-.6,i<60?.5:-.5,VolumeQueryLimits.Default,out var status).State;
            Assert.AreEqual(VolumeQueryStatus.Clear,status,$"step {i}");
            Assert.IsLessThan(terrain.WallX-.25,state.Position.X,$"step {i}");
        }
        Assert.IsGreaterThan(1d,Math.Abs(state.Position.Y));
    }

    [TestMethod]
    public void ExactSlidePreservesClearStepsBitExactAndAllocatesNothingWarm()
    {
        using var fixture=new WalkingNoPolicyIterationTests.Fixture(WalkingNoPolicyIterationTests.Floor());
        var state=new PlanetWalkState(new(0,0,16),new(1,0,0),default);
        foreach(var input in new[]{(0d,0d),(1d,0d),(-1d,0d),(0d,1d)})
        {
            var old=VolumeWalker.Step(fixture.Generation,state,input.Item1,input.Item2,VolumeQueryLimits.Default,out var oldStatus);
            var exact=VolumeWalker.StepWithExactSlide(fixture.Generation,state,input.Item1,input.Item2,VolumeQueryLimits.Default,out var status);
            Assert.AreEqual(VolumeQueryStatus.Clear,oldStatus);Assert.AreEqual(oldStatus,status);
            Assert.AreEqual(old,exact);
        }
        using var terrain=new Terrain(wall:true);
        var walker=new PlanetWalkState(new(0,0,2001.2),new(1,0,0),default);
        for(var i=0;i<16;i++)_=Batch(terrain.Generation,walker);
        var before=GC.GetAllocatedBytesForCurrentThread();
        var checksum=0L;
        for(var i=0;i<32;i++)checksum+=Batch(terrain.Generation,walker);
        Assert.AreEqual(0L,GC.GetAllocatedBytesForCurrentThread()-before);
        Assert.IsGreaterThan(0L,checksum);
    }

    [TestMethod]
    public void ExactSlideRespectsStaticObstaclesAndInvalidInput()
    {
        using var terrain=new Terrain();
        var state=new PlanetWalkState(new(0,0,2001.2),new(1,0,0),default);
        var blocked=VolumeWalker.StepWithExactSlide(terrain.Generation,state,1,0,VolumeQueryLimits.Default,out var status,
            static (start,end)=>start==end?new(VolumeQueryStatus.Clear,1,default,default,0):new(VolumeQueryStatus.Contact,.5,Unit(start,end),default,0));
        Assert.AreEqual(VolumeQueryStatus.Clear,status);
        var free=VolumeWalker.StepWithExactSlide(terrain.Generation,state,1,0,VolumeQueryLimits.Default,out _);
        var blockedTravel=new CollisionVector(blocked.State.Position)-new CollisionVector(state.Position);
        var freeTravel=new CollisionVector(free.State.Position)-new CollisionVector(state.Position);
        Assert.IsLessThan(freeTravel.Length*.6,Math.Abs(blockedTravel.X));
        var refused=VolumeWalker.StepWithExactSlide(terrain.Generation,state,1,0,VolumeQueryLimits.Default,out status,
            static (start,end)=>start==end?new(VolumeQueryStatus.Clear,1,default,default,0):new(VolumeQueryStatus.Contact,.5,new(0,0,2),default,0));
        Assert.AreEqual(VolumeQueryStatus.Invalid,status);Assert.AreEqual(PlanetWalkStatus.Held,refused.Status);
        _=VolumeWalker.StepWithExactSlide(terrain.Generation,state,double.NaN,0,VolumeQueryLimits.Default,out status);
        Assert.AreEqual(VolumeQueryStatus.Invalid,status);
        var starved=VolumeWalker.StepWithExactSlide(terrain.Generation,state,1,0,new(1000,64),out status);
        Assert.AreEqual(VolumeQueryStatus.BudgetExceeded,status);Assert.AreEqual(PlanetWalkStatus.Held,starved.Status);
        static PlanetVector Unit(VolumeCapsule start,VolumeCapsule end)=>new(-1,0,0);
    }

    private static long Batch(VolumeGeneration generation,PlanetWalkState state)
    {
        long sum=0;
        sum+=(long)(VolumeWalker.StepWithExactSlide(generation,state,1,0,VolumeQueryLimits.Default,out var a).State.Position.X*1e6);
        sum+=(long)(VolumeWalker.StepWithExactSlide(generation,state,.8,-.6,VolumeQueryLimits.Default,out var b).State.Position.X*1e6);
        return sum+(int)a+(int)b;
    }

    private static int Walk(VolumeGeneration generation,bool exact,out int moved,out int maximumTests)
    {
        var state=new PlanetWalkState(new(0,0,2001.2),new(1,0,0),default);
        int held=0;moved=0;maximumTests=0;
        for(var i=0;i<240;i++)
        {
            var (forward,right)=i<120?(1d,0d):(.6,.8);
            var result=exact?VolumeWalker.StepWithExactSlide(generation,state,forward,right,VolumeQueryLimits.Default,out var status)
                :VolumeWalker.Step(generation,state,forward,right,VolumeQueryLimits.Default,out status);
            if(status!=VolumeQueryStatus.Clear){held++;continue;}
            if(result.Status==PlanetWalkStatus.Moved)moved++;
            Assert.AreEqual(VolumeQueryStatus.Clear,VolumeWalker.Validate(generation,result.State,VolumeQueryLimits.Default).Status,$"step {i}");
            if(exact)maximumTests=Math.Max(maximumTests,StepCharge(generation,state,forward,right));
            state=result.State;
        }
        return held;
    }

    private static int StepCharge(VolumeGeneration generation,PlanetWalkState state,double forward,double right)
    {
        // Smallest allowance that still completes the step equals its total logical charge.
        int low=1,high=VolumeQueryLimits.Default.TriangleTests;
        while(low<high)
        {
            var middle=low+(high-low)/2;
            _=VolumeWalker.StepWithExactSlide(generation,state,forward,right,new(middle,64),out var status);
            if(status==VolumeQueryStatus.Clear)high=middle;else low=middle+1;
        }
        return low;
    }

    private static double Dot(PlanetVector a,PlanetVector b)=>a.X*b.X+a.Y*b.Y+a.Z*b.Z;
    private static CollisionVector RandomPoint(Random random,double scale)=>
        new((random.NextDouble()*2-1)*scale,(random.NextDouble()*2-1)*scale,(random.NextDouble()*2-1)*scale);

    // Independent reference: segment/triangle distance by golden search along the axis over an
    // independently written point/triangle distance (convex in the axis parameter).
    private static double Reference(CollisionVector a,CollisionVector b,CollisionVector motion,double t,
        CollisionVector x,CollisionVector y,CollisionVector z)
    {
        var p=a+motion*t;var q=b+motion*t;
        if(SegmentCrosses(p,q,x,y,z))return 0;
        double low=0,high=1;
        for(var i=0;i<90;i++)
        {
            var m1=low+(high-low)/3;var m2=high-(high-low)/3;
            if(PointTriangle(p+(q-p)*m1,x,y,z)<=PointTriangle(p+(q-p)*m2,x,y,z))high=m2;else low=m1;
        }
        return Math.Min(PointTriangle(p+(q-p)*((low+high)/2),x,y,z),Math.Min(PointTriangle(p,x,y,z),PointTriangle(q,x,y,z)));
    }

    private static bool SegmentCrosses(CollisionVector p,CollisionVector q,CollisionVector x,CollisionVector y,CollisionVector z)
    {
        var n=CollisionVector.Cross(y-x,z-x);
        var sp=CollisionVector.Dot(p-x,n);var sq=CollisionVector.Dot(q-x,n);
        if(sp*sq>0||sp==sq)return false;
        var hit=p+(q-p)*(sp/(sp-sq));
        return Inside(hit,x,y,z,n);
    }

    private static bool Inside(CollisionVector p,CollisionVector x,CollisionVector y,CollisionVector z,CollisionVector n)=>
        CollisionVector.Dot(CollisionVector.Cross(y-x,p-x),n)>=0&&CollisionVector.Dot(CollisionVector.Cross(z-y,p-y),n)>=0&&
        CollisionVector.Dot(CollisionVector.Cross(x-z,p-z),n)>=0;

    private static double PointTriangle(CollisionVector p,CollisionVector x,CollisionVector y,CollisionVector z)
    {
        var n=CollisionVector.Cross(y-x,z-x);var length=n.Length;
        var best=Math.Min(PointSegment(p,x,y),Math.Min(PointSegment(p,y,z),PointSegment(p,z,x)));
        if(length==0)return best;
        n/=length;
        var height=CollisionVector.Dot(p-x,n);
        var projected=p-n*height;
        return Inside(projected,x,y,z,n)?Math.Min(best,Math.Abs(height)):best;
    }

    private static double PointSegment(CollisionVector p,CollisionVector a,CollisionVector b)
    {
        var d=b-a;var length=CollisionVector.Dot(d,d);
        var s=length==0?0:Math.Clamp(CollisionVector.Dot(p-a,d)/length,0,1);
        return (p-(a+d*s)).Length;
    }

    internal sealed class Terrain:IDisposable
    {
        private readonly VolumeArtifacts artifacts;
        internal VolumeGeneration Generation{get;}
        internal double WallX{get;}
        // Bumpy heightfield 2 km from the planet centre: 8,192 triangles, half-cell spacing.
        // A slope replaces the bumps with one plane that rises along x.
        internal Terrain(bool wall=false,double? slope=null)
        {
            var source=new UniformCollisionTestSource();
            var selection=VolumeStreamingSelection.Select(source.Descriptor,new(0,0,2000),new(-1,0,0));
            var store=new PlanetBrickStore(source,(long)selection.Requests.Length*PlanetBrickStore.BrickPayloadBytes,selection.Requests.Length);
            foreach(var request in selection.Requests)Assert.IsTrue(store.TryGenerate(request.Brick));
            var plan=VolumeMeshPlan.TryCreate(store,selection.Requests,1,long.MaxValue);
            Assert.IsNotNull(plan);
            var origin=selection.Minimum.Vertex(0,0,0);
            var baseZ=2000f-origin.Z;var cx=(float)-origin.X;var cy=(float)-origin.Y;
            float Height(float x,float y)=>slope is {} rise?baseZ+(float)rise*(x-cx):baseZ+.35f*MathF.Sin((x-cx)*.9f)*MathF.Cos((y-cy)*.7f)+.2f*MathF.Sin((x-cx)*2.3f+(y-cy)*1.7f);
            var triangles=new List<VolumeTriangle>();
            const float step=.5f;
            for(var i=0;i<64;i++)for(var j=0;j<64;j++)
            {
                float x=cx-16+i*step,y=cy-16+j*step;
                Vector3 P(float u,float v)=>new(u,v,Height(u,v));
                var a=P(x,y);var b=P(x+step,y);var c=P(x+step,y+step);var d=P(x,y+step);
                triangles.Add(Triangle(a,b,c));triangles.Add(Triangle(a,c,d));
            }
            if(wall)
            {
                var wx=cx+3;WallX=3;
                for(var k=0;k<16;k++)
                {
                    float y0=cy-8+k,y1=y0+1;
                    triangles.Add(Triangle(new(wx,y0,baseZ-2),new(wx,y1,baseZ-2),new(wx,y1,baseZ+4)));
                    triangles.Add(Triangle(new(wx,y0,baseZ-2),new(wx,y1,baseZ+4),new(wx,y0,baseZ+4)));
                }
            }
            artifacts=new(store,plan,[new PlanetVolumeMesh(source.Descriptor,origin,1,0,plan.Identity,[..triangles])]);
            Generation=new(1,VolumeWorkClass.Movement,selection,0,1,default,100000,default,source){Artifacts=artifacts};
        }
        internal static VolumeCapsule Body(PlanetVector foot)=>new(new(foot.X,foot.Y,foot.Z+.25),new(foot.X,foot.Y,foot.Z+1.45),.25);
        public void Dispose()=>artifacts.Dispose();
        private static VolumeTriangle Triangle(Vector3 a,Vector3 b,Vector3 c)=>new(new(a,Vector3.UnitZ,1),new(b,Vector3.UnitZ,1),new(c,Vector3.UnitZ,1));
    }
}
