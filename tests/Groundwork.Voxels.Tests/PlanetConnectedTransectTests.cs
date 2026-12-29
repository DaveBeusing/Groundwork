namespace Groundwork.Voxels.Tests;

// CPU regression controls, not independent visual acceptance or installed qualification.
// Frozen from the existing V3 feature definition and WYU CavePlanet recipe; never search
// for a matching feature or derive expected coordinates from the field under test.
[TestClass]
public sealed class PlanetConnectedTransectTests
{
    private const int Units = PlanetDensityField.UnitsPerCell;
    private const double Radius = 4148;
    private static readonly PlanetLandformRecipe Flat =
        new(61, 0, 0, new(17, 0), new(11, 0), new(5, 0), 13, 7, 19);
    private static PlanetGeologyRecipe Geology(PlanetLandformRecipe landform) =>
        new(landform, 4, 92, 19, 1, 7, 0, 8, 104, 65536, 65536, 21, 22, 24, 26);
    private static readonly PlanetConnectedRecipe Recipe = new(Geology(Flat), 2, 512, 384, 256, 128);
    private static readonly Guid World = new("00112233-4455-6677-8899-aabbccddeeff");
    private static readonly Guid Planet = new("a15674a1-cc47-49fc-8c0a-abd0ae90e036");

    // Phase translations and actual level-2 +Y cube samples, order: ridge/main/tributary/cut/off.
    // The full canonical inputs and tolerances are recorded in docs/wp17-a01-connected-relief.md.
    private static readonly Controls[] Cases =
    [
        new(42, 16, 498, [new(-16,512,-32),new(0,512,-16),new(-128,512,-112),new(-448,512,-112),new(16,512,0)]),
        new(20261111, 82, 222, [new(176,512,0),new(-144,512,-32),new(128,512,-16),new(256,512,16),new(0,512,0)]),
        new(ulong.MaxValue, 280, 38, [new(16,512,16),new(96,512,48),new(-240,512,-64),new(16,512,352),new(0,512,0)])
    ];

    [TestMethod]
    public void FixedCrossSectionsRetainSignedFeaturesAndOffFeatureControlsForThreeSeeds()
    {
        foreach (var controls in Cases)
        {
            var field = Open(controls.Seed);
            var ridge = field.SampleConnectedRelief(Point(controls, -92, 128));
            var main = field.SampleConnectedRelief(Point(controls, 24, 128));
            var tributary = field.SampleConnectedRelief(Point(controls, 67, 128));
            Assert.AreEqual(new PlanetConnectedSample(512, 0, 0, 0), ridge);
            Assert.AreEqual(new PlanetConnectedSample(0, 384, 0, 0), main);
            Assert.AreEqual(0L, tributary.Ridge);
            Assert.AreEqual(0L, tributary.MainValley);
            Assert.IsGreaterThanOrEqualTo(240L, tributary.Tributary);
            Assert.IsLessThanOrEqualTo(256L, tributary.Tributary);
            Assert.IsGreaterThan(0L, ridge.Elevation);
            Assert.IsLessThan(0L, main.Elevation);
            Assert.IsLessThan(0L, tributary.Elevation);
            Assert.IsLessThan(tributary.Elevation, main.Elevation);

            // Fixed transverse spacing: 8m ridge/main, 4m tributary. The shoulders
            // must decline on both sides; a constant or flattened field cannot pass.
            long previousRidge = 512, previousMain = 384, previousTributary = tributary.Tributary;
            for (int step = 1; step <= 8; step++)
            {
                long left = field.SampleConnectedRelief(Point(controls, -92 - step * 8, 128)).Ridge;
                long right = field.SampleConnectedRelief(Point(controls, -92 + step * 8, 128)).Ridge;
                Assert.AreEqual(left, right);
                Assert.IsLessThanOrEqualTo(previousRidge, left);
                previousRidge = left;
                long valley = field.SampleConnectedRelief(Point(controls, 24 + step * 8, 128)).MainValley;
                Assert.AreEqual(valley, field.SampleConnectedRelief(Point(controls, 24 - step * 8, 128)).MainValley);
                Assert.IsLessThanOrEqualTo(previousMain, valley);
                previousMain = valley;
                long branch = field.SampleConnectedRelief(Point(controls, 67 + step * 4, 128)).Tributary;
                Assert.IsLessThanOrEqualTo(previousTributary, branch);
                previousTributary = branch;
            }
            Assert.AreEqual(0L, previousRidge);
            Assert.AreEqual(0L, previousMain);
            Assert.AreEqual(0L, previousTributary);
            Assert.AreEqual(default, field.SampleConnectedRelief(Point(controls, 256, 128)));
            Assert.AreEqual(default, field.SampleConnectedRelief(Point(controls, 320, 128)));
        }
    }

    [TestMethod]
    public void FrozenLongitudinalProfilesKeepTheRidgeValleyAndTributaryJoinAndBoundedCut()
    {
        int[] z = [64,96,128,160,192,224,256];
        int[] ridgeX = [-124,-108,-92,-100,-108,-116,-124];
        int[] mainX = [0,12,24,12,0,-12,-24];
        int[] branchX = [64,65,67,44,21,-1,-24];
        foreach (var controls in Cases)
        {
            var field = Open(controls.Seed);
            for (int i = 0; i < z.Length; i++)
            {
                Assert.AreEqual(512L, field.SampleConnectedRelief(Point(controls, ridgeX[i], z[i])).Ridge);
                Assert.AreEqual(384L, field.SampleConnectedRelief(Point(controls, mainX[i], z[i])).MainValley);
                var branch = field.SampleConnectedRelief(Point(controls, branchX[i], z[i]));
                Assert.IsLessThan(0L, branch.Elevation);
                Assert.IsGreaterThanOrEqualTo(0L, branch.Tributary);
                Assert.IsLessThanOrEqualTo(256L, branch.Tributary);
                if (i == 0) Assert.AreEqual(256L, branch.Tributary);
                if (i == z.Length - 1)
                {
                    Assert.AreEqual(mainX[i], branchX[i]);
                    Assert.AreEqual(0L, branch.Tributary);
                    Assert.AreEqual(384L, branch.MainValley);
                }
            }
            Assert.AreEqual(128L, field.SampleConnectedRelief(Point(controls, -122, 336)).Cut);
            long previous = 128;
            for (int step = 1; step <= 9; step++)
            {
                long cut = field.SampleConnectedRelief(Point(controls, -122 + step * 4, 336)).Cut;
                Assert.AreEqual(cut, field.SampleConnectedRelief(Point(controls, -122 - step * 4, 336)).Cut);
                Assert.IsLessThanOrEqualTo(previous, cut);
                previous = cut;
                if (step >= 6) Assert.AreEqual(0L, cut);
            }
            Assert.AreEqual(0L, field.SampleConnectedRelief(Point(controls, -122, 312)).Cut);
            Assert.AreEqual(0L, field.SampleConnectedRelief(Point(controls, -122, 360)).Cut);
            var notch = field.SampleConnectedRelief(Point(controls, -122, 336));
            Assert.IsGreaterThan(0L, notch.Elevation); // The cut indents, rather than removes, the ridge.
            Assert.IsLessThan(notch.Ridge, notch.Elevation);
        }
    }

    [TestMethod]
    public void SharedUncarvedReliefAndGeologyMatchFixedDepthControls()
    {
        (int X,int Z)[] points = [(-92,128),(24,128),(67,128),(-122,336),(256,128)];
        foreach (var controls in Cases)
        {
            var field = Open(controls.Seed);
            var baseline = new PlanetDensityField(Describe(controls.Seed, 1, Flat.ParameterSha256), Flat);
            foreach (var (x,z) in points)
            {
                var point = Point(controls,x,z);
                long relief = field.SampleConnectedRelief(point).Elevation;
                var constant = new PlanetLandformRecipe(61, checked((int)relief), checked((int)relief),
                    new(17,0),new(11,0),new(5,0),13,7,19);
                var geology = Geology(constant);
                var equivalent = new PlanetGeologyField(Describe(controls.Seed, 2, geology.ParameterSha256), geology);
                long surfaceY = (long)Math.Floor(Math.Sqrt(Radius * Radius - (double)point.X * point.X - (double)point.Z * point.Z));
                foreach (int depth in new[] {-4,32,64,112})
                {
                    var sample = point with {Y=surfaceY-depth};
                    Assert.AreEqual(relief, field.SampleLandform(sample).Elevation);
                    Assert.AreEqual(baseline.SampleDensity(sample)-relief, field.SampleUncarvedDensity(sample));
                    Assert.AreEqual(equivalent.SampleUncarvedDensity(sample), field.SampleUncarvedDensity(sample));
                    Assert.AreEqual(equivalent.SampleDensity(sample), field.SampleDensity(sample));
                    Assert.AreEqual(equivalent.SampleMaterial(sample), field.SampleMaterial(sample));
                }
            }
        }
    }

    [TestMethod]
    public void FixedLevelTwoOrbitProfilesAgreeWithInterpolatedUncarvedDensityAtTheirResolvedSamples()
    {
        foreach (var controls in Cases)
        {
            var field = Open(controls.Seed);
            var patches = new Dictionary<PlanetPatchKey,PlanetPatchMesh>();
            double[] anchors = new double[5];
            for (int feature=0; feature<controls.Orbit.Length; feature++)
            {
                var anchor=controls.Orbit[feature];
                double low=double.PositiveInfinity, high=double.NegativeInfinity;
                for (int offset=-64; offset<=64; offset+=16)
                {
                    var sample=anchor with {X=anchor.X+offset};
                    int tileU=Math.Min(3,(sample.X+512)/256), tileV=Math.Min(3,(-sample.Z+512)/256);
                    var key=new PlanetPatchKey(PlanetFace.PositiveY,2,tileU,tileV);
                    if (!patches.TryGetValue(key,out var mesh))
                    {
                        mesh=PlanetPatchMesh.Build(key,Radius,s=>OrbitHeight(field,s));
                        patches.Add(key,mesh);
                    }
                    int u=(sample.X+512-tileU*256)/16, v=(-sample.Z+512-tileV*256)/16;
                    Assert.AreEqual(sample,mesh.Samples[v*17+u]);
                    var p=mesh.Positions[v*17+u];
                    double orbit=Math.Sqrt(p.X*p.X+p.Y*p.Y+p.Z*p.Z)-Radius;
                    double near=DensityHeight(field,PlanetCoordinates.Direction(sample));
                    Assert.AreEqual(orbit,near,0.12,$"Seed {controls.Seed}, feature {feature}, sample {sample}");
                    low=Math.Min(low,orbit); high=Math.Max(high,orbit);
                    if (offset==0) anchors[feature]=orbit;
                }
                if(feature<4) Assert.IsGreaterThan(0.5,high-low,$"Flattened orbital transect for seed {controls.Seed}, feature {feature}.");
            }
            Assert.IsGreaterThanOrEqualTo(1.5,anchors[0]); Assert.IsLessThanOrEqualTo(2.0+1e-9,anchors[0]);
            Assert.IsGreaterThanOrEqualTo(-1.5-1e-9,anchors[1]); Assert.IsLessThanOrEqualTo(-1.25,anchors[1]);
            Assert.IsGreaterThanOrEqualTo(-1.0,anchors[2]); Assert.IsLessThanOrEqualTo(-0.7,anchors[2]);
            Assert.IsGreaterThan(0.5,anchors[3]); Assert.IsLessThan(anchors[0],anchors[3]);
            Assert.AreEqual(0.0,anchors[4],1e-9);
            Assert.IsLessThan(anchors[2],anchors[1]);
        }
    }

    // Dense one-sample cross-sections through the frozen ridge and main-valley anchors. The orbital relief
    // (SampleLandform elevation, as the patch meshes use it) and the near-field surface (zero crossing of the
    // interpolated uncarved density) must put the crest and the valley floor at the same sample within one cell,
    // and the quantized near-field profiles are frozen so any drift of the landform is detected.
    [TestMethod]
    public void DenseCrossSectionsPlaceCrestAndValleyFloorWithinOneCellFromGroundAndOrbit()
    {
        const int halfWidth = 48;
        var digests = new List<string>();
        var quantized = new byte[8];
        foreach (var controls in Cases.Take(2))
        {
            var field = Open(controls.Seed);
            using var hash = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
            // Frozen near-field crest and main-valley centre lines (see the fixed cross-section test).
            foreach (var (feature, centreX, crest) in new[] { (0, -92, true), (1, 24, false) })
            {
                var near = new double[2 * halfWidth + 1];
                var orbit = new double[near.Length];
                for (var i = 0; i < near.Length; i++)
                {
                    var point = Point(controls, centreX - halfWidth + i, 128);
                    var length = Math.Sqrt((double)point.X * point.X + (double)point.Y * point.Y + (double)point.Z * point.Z);
                    var direction = new PlanetVector(point.X / length, point.Y / length, point.Z / length);
                    orbit[i] = OrbitHeight(field, direction);
                    near[i] = DensityHeight(field, direction);
                    Assert.AreEqual(orbit[i], near[i], 0.12, $"Seed {controls.Seed}, feature {feature}, point {point}");
                    System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(quantized, (long)Math.Round(near[i] * 1024));
                    hash.AppendData(quantized);
                }
                var nearExtremum = Extremum(near, crest);
                var orbitExtremum = Extremum(orbit, crest);
                Assert.IsLessThanOrEqualTo(1, Math.Abs(nearExtremum - orbitExtremum),
                    $"Seed {controls.Seed}, feature {feature}: near {nearExtremum}, orbit {orbitExtremum}.");
                // The extremum lies inside the section with relief on both sides, not on a flat or clipped edge.
                Assert.IsTrue(nearExtremum is > 4 and < 2 * halfWidth - 4, $"Seed {controls.Seed}, feature {feature} at {nearExtremum}.");
                var sign = crest ? 1 : -1;
                Assert.IsGreaterThan(0.5, sign * (near[nearExtremum] - near[0]));
                Assert.IsGreaterThan(0.5, sign * (near[nearExtremum] - near[^1]));
            }
            digests.Add(Convert.ToHexString(hash.GetHashAndReset()));
        }
        Assert.AreNotEqual(digests[0], digests[1], "Seeds must not share one landform profile.");
        CollectionAssert.AreEqual(ExpectedProfileDigests, digests.ToArray(), string.Join(",", digests));

        static int Extremum(double[] profile, bool maximum)
        {
            // Centre of the extreme plateau, so a flat crest or floor cannot bias one representation to an edge.
            var best = maximum ? profile.Max() : profile.Min();
            var first = Array.FindIndex(profile, value => Math.Abs(value - best) <= 1e-9);
            var last = Array.FindLastIndex(profile, value => Math.Abs(value - best) <= 1e-9);
            return (first + last) / 2;
        }
    }

    // The same crest, main valley and tributary, read from published bricks instead of the evaluator. Caves are
    // disabled, because an entrance may open anywhere on a transect.
    [TestMethod]
    public void PublishedBricksPlaceEveryTransectWithinOneCellOfTheOrbitalRelief()
    {
        int[] z = [64, 96, 128, 160, 192, 224, 256];
        int[][] lines = [[-124, -108, -92, -100, -108, -116, -124], [0, 12, 24, 12, 0, -12, -24], [64, 65, 67, 44, 21, -1, -24]];
        var geology = new PlanetGeologyRecipe(Flat, 4, 92, 19, 1, 7, 0, 8, 104, 0, 0, 21, 22, 24, 26);
        var recipe = new PlanetConnectedRecipe(geology, 2, 512, 384, 256, 128);
        foreach (var controls in Cases)
        {
            var field = PlanetTerrainGenerator.CreateConnected(Describe(controls.Seed, 3, recipe.ParameterSha256), recipe);
            var store = new PlanetBrickStore(field, 128L * PlanetBrickStore.BrickPayloadBytes, 1);
            foreach (var line in lines)
            for (var i = 0; i < z.Length; i++)
            {
                var point = Point(controls, line[i], z[i]);
                var elevation = field.SampleLandform(point).Elevation / (double)Units;
                var expected = Math.Sqrt(Radius * Radius - (double)point.X * point.X - (double)point.Z * point.Z) + elevation;
                var surface = point with { Y = (long)Math.Floor(expected) };
                // Exactly one change from solid to empty within eight cells, next to the orbital height.
                var changes = Enumerable.Range(-8, 16).Select(offset => surface with { Y = surface.Y + offset })
                    .Where(vertex => Read(vertex) < 0 && Read(vertex with { Y = vertex.Y + 1 }) >= 0).ToArray();
                Assert.HasCount(1, changes, $"Seed {controls.Seed}, {point}");
                Assert.AreEqual(expected, changes[0].Y + 0.5, 1.0, $"Seed {controls.Seed}, {point}");
            }

            long Read(LatticeCoordinate vertex)
            {
                var (brick, x, y, z) = vertex.Locate();
                Assert.IsTrue(store.TryGenerate(brick));
                using var lease = store.TryAcquire(brick)!;
                return lease.ReadDensity(x, y, z);
            }
        }
    }

    private static readonly string[] ExpectedProfileDigests =
    [
        "DF10D9FD288FBF70C688BBE22B237BC70E314C9A46832242C8C6D64D142A490D",
        "62D68325EA8352AB6983DC415A66285784B0D928A75A43280C9B75FA87488A4C",
    ];

    private static double OrbitHeight(PlanetGeologyField field,PlanetSampleKey sample)=>
        OrbitHeight(field,PlanetCoordinates.Direction(sample));

    private static double OrbitHeight(PlanetGeologyField field,PlanetVector direction)
    {
        double height=0;
        for(int pass=0;pass<3;pass++)
        {
            var point=new PlanetVector(direction.X*(Radius+height),direction.Y*(Radius+height),direction.Z*(Radius+height));
            double next=field.SampleLandform(field.Descriptor.SampleAt(point).Vertex).Elevation/(double)Units;
            if(next==height)break;
            height=next;
        }
        return height;
    }

    private static double DensityHeight(PlanetGeologyField field,PlanetVector direction)
    {
        double low=-4,high=4;
        Assert.IsLessThan(0.0,Density(low)); Assert.IsGreaterThan(0.0,Density(high));
        for(int iteration=0;iteration<24;iteration++)
        {
            double middle=(low+high)*0.5;
            if(Density(middle)<0)low=middle;else high=middle;
        }
        return (low+high)*0.5;
        double Density(double height)
        {
            double x=direction.X*(Radius+height), y=direction.Y*(Radius+height), z=direction.Z*(Radius+height);
            long lx=(long)Math.Floor(x),ly=(long)Math.Floor(y),lz=(long)Math.Floor(z);
            double result=0;
            for(int dz=0;dz<2;dz++)for(int dy=0;dy<2;dy++)for(int dx=0;dx<2;dx++)
                result+=field.SampleUncarvedDensity(new(lx+dx,ly+dy,lz+dz))*
                    (dx==0?1-(x-lx):x-lx)*(dy==0?1-(y-ly):y-ly)*(dz==0?1-(z-lz):z-lz);
            return result/Units;
        }
    }

    private static LatticeCoordinate Point(Controls c,int x,int z)=>new(x-c.OffsetX,(long)Radius,z-c.OffsetZ);
    private static PlanetDescriptor Describe(ulong seed,uint version,string digest)=>new(World,Planet,seed,version,1,2,digest,Radius);
    private static PlanetGeologyField Open(ulong seed)=>PlanetTerrainGenerator.CreateConnected(Describe(seed,3,Recipe.ParameterSha256),Recipe);
    private sealed record Controls(ulong Seed,int OffsetX,int OffsetZ,PlanetSampleKey[] Orbit);
}
