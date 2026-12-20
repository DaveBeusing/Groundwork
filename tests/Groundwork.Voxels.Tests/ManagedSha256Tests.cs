using System.Buffers.Binary;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace Groundwork.Voxels.Tests;

[TestClass]
public sealed class ManagedSha256Tests
{
    private static readonly PlanetDescriptor Descriptor = new(new Guid("00112233-4455-6677-8899-aabbccddeeff"),
        new Guid("10213243-5465-7687-98a9-bacbdcedfe0f"),42,1,1,1,new string('a',64),128);

    [TestMethod]
    [DataRow("", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")]
    [DataRow("abc", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
    [DataRow("abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq", "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1")]
    public void StandardVectorsMatch(string message, string expected)
    {
        var hash = new ManagedSha256(); hash.Append(Encoding.ASCII.GetBytes(message));
        Span<byte> actual = stackalloc byte[32]; hash.Finish(actual);
        Assert.AreEqual(expected, Convert.ToHexStringLower(actual));
    }

    [TestMethod]
    public void MillionAStandardVectorUsesRepeatedBoundedBlocks()
    {
        Span<byte> block = stackalloc byte[1000]; block.Fill((byte)'a');
        var hash = new ManagedSha256();
        for (int i = 0; i < 1000; i++) hash.Append(block);
        Span<byte> actual = stackalloc byte[32]; hash.Finish(actual);
        Assert.AreEqual("cdc76e5c9914fb9281a1c7e284d73e67f1809a48a497200e046d39ccc7112cd0", Convert.ToHexStringLower(actual));
    }

    [TestMethod]
    [DataRow(0)] [DataRow(1)] [DataRow(55)] [DataRow(56)] [DataRow(63)] [DataRow(64)]
    [DataRow(65)] [DataRow(119)] [DataRow(120)] [DataRow(127)] [DataRow(128)] [DataRow(129)] [DataRow(2528)]
    public void EverySplitMatchesPlatformPaddingAndChunkBoundaries(int length)
    {
        var bytes = new byte[length];
        for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)(i * 73 + 19);
        byte[] expected = SHA256.HashData(bytes);
        Span<byte> actual = stackalloc byte[32];
        for (int split = 0; split <= length; split++)
        {
            var hash = new ManagedSha256(); hash.Append(bytes.AsSpan(0, split)); hash.Append([]);
            hash.Append(bytes.AsSpan(split)); hash.Finish(actual);
            Assert.IsTrue(actual.SequenceEqual(expected), $"length={length} split={split}");
        }
        var oneByte = new ManagedSha256();
        for (int i = 0; i < bytes.Length; i++) oneByte.Append(bytes.AsSpan(i, 1));
        oneByte.Finish(actual); Assert.IsTrue(actual.SequenceEqual(expected));
    }

    [TestMethod]
    public void RefusedOutputAndLengthOverflowDoNotConsumeState()
    {
        var hash = new ManagedSha256(); hash.Append("abc"u8);
        Span<byte> shortOutput = stackalloc byte[31]; shortOutput.Fill(0x5a);
        try { hash.Finish(shortOutput); Assert.Fail("Short output must fail."); }
        catch (ArgumentException) { }
        foreach (byte value in shortOutput) Assert.AreEqual((byte)0x5a, value);
        Span<byte> actual = stackalloc byte[32]; hash.Finish(actual);
        Assert.AreEqual("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", Convert.ToHexStringLower(actual));
        Assert.ThrowsExactly<InvalidOperationException>(() => hash.Append([]));
        Assert.ThrowsExactly<InvalidOperationException>(() => hash.Finish(new byte[32]));
        var invalid = default(ManagedSha256);
        Assert.ThrowsExactly<InvalidOperationException>(() => invalid.Append([]));
        // Reflection reaches the otherwise impractical SHA-256 bit-length boundary without a product hook.
        object boxed = new ManagedSha256();
        var count = typeof(ManagedSha256).GetField("_bytes", BindingFlags.NonPublic | BindingFlags.Instance)!;
        count.SetValue(boxed, ManagedSha256.MaximumInputBytes); var atLimit = (ManagedSha256)boxed;
        Assert.ThrowsExactly<InvalidOperationException>(() => atLimit.Append([1]));
        object after = atLimit; Assert.AreEqual(ManagedSha256.MaximumInputBytes, count.GetValue(after));
    }

    [TestMethod]
    public void MixedLodCanonicalMeshDigestsRemainByteIdenticalToLegacyProvider()
    {
        var a = new VolumeVertex(new(-0.0f,1.25f,-2.5f), new(0.25f,-0.5f,1), ushort.MaxValue);
        var b = new VolumeVertex(new(3,4,5), Vector3.UnitZ, 1);
        var c = new VolumeVertex(new(6,7,8), Vector3.UnitY, 2);
        var triangle = new VolumeTriangle(a,b,c);
        VolumeTriangle[][] cases =
        [
            [], [triangle], [triangle with { IsTransition=true }],
            [triangle,triangle with { A=a with { Material=3, Normal=Vector3.UnitX } }],
            [triangle with { IsTransition=true },triangle],
            [triangle,triangle with { IsTransition=true }],
            Enumerable.Range(0,65).Select(i => triangle with { A=a with { Position=new(i,1,2) },IsTransition=(i&1)!=0 }).ToArray(),
        ];
        Span<byte> actual = stackalloc byte[32]; Span<byte> expected = stackalloc byte[32];
        foreach (byte lodMask in (ReadOnlySpan<byte>)[0,1,21,63])
        {
            foreach (var triangles in cases)
            {
                var mesh = new PlanetVolumeMesh(Descriptor,new(-64,128,256),7,lodMask,"plan",triangles);
                var legacy = VolumeMeshWorkFingerprint.Capture(mesh,0,default);
                Convert.FromHexString(legacy.GeometrySha256,expected,out _,out _);
                VolumeMeshGeometrySha256.Capture(mesh,actual);
                Assert.IsTrue(actual.SequenceEqual(expected));
                var metadata = VolumeCollisionMeshMetadata.Build([mesh])[0].Region.Fingerprint;
                Assert.AreEqual(new VolumePhysicsMeshFingerprint(BinaryPrimitives.ReadUInt64LittleEndian(expected),
                    BinaryPrimitives.ReadUInt64LittleEndian(expected[8..]),BinaryPrimitives.ReadUInt64LittleEndian(expected[16..]),
                    BinaryPrimitives.ReadUInt64LittleEndian(expected[24..])),metadata);
            }
        }
    }

    // The measured loop is compiled fully optimized up front. In the test method itself it starts at tier 0 and
    // crosses the on-stack-replacement threshold inside the measured window, so runtime work could be counted
    // as an allocation by the digest. Only allocations made by Capture itself remain observable.
    [MethodImpl(MethodImplOptions.NoInlining | MethodImplOptions.AggressiveOptimization)]
    private static long AllocatedByCaptures(PlanetVolumeMesh mesh, Span<byte> digest, int count)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < count; i++) VolumeMeshGeometrySha256.Capture(mesh,digest);
        return GC.GetAllocatedBytesForCurrentThread()-before;
    }

    [TestMethod]
    public void WarmedDigestUsesFixedValueStorageAndNoManagedAllocations()
    {
        var a = new VolumeVertex(Vector3.Zero,Vector3.UnitZ,1);
        var mesh = new PlanetVolumeMesh(Descriptor,default,1,0,"plan",[new(a,a with { Position=Vector3.UnitX },a with { Position=Vector3.UnitY })]);
        Span<byte> digest = stackalloc byte[32];
        _ = AllocatedByCaptures(mesh,digest,128);
        long allocated = AllocatedByCaptures(mesh,digest,1024);
        Assert.AreEqual(0L,allocated);
        Assert.IsLessThanOrEqualTo(128, Unsafe.SizeOf<ManagedSha256>());
        // Eight state words + one byte count + one count/flags +64-byte inline block; schedule is64 stack words.
        Assert.AreEqual(32, digest.Length);
    }
}
