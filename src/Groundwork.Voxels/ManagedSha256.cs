using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace Groundwork.Voxels;

// Fixed-storage SHA-256 for canonical collision identities. It never opens a native provider.
// This internal implementation does not supply authentication or replace platform cryptography APIs.
internal struct ManagedSha256
{
    [InlineArray(64)]
    private struct Block { private byte _element0; }

    private uint _a, _b, _c, _d, _e, _f, _g, _h;
    private ulong _bytes;
    private int _used;
    private bool _initialized, _finished;
    private Block _block;
    internal const ulong MaximumInputBytes = ulong.MaxValue / 8;

    public ManagedSha256()
    {
        _a = 0x6a09e667; _b = 0xbb67ae85; _c = 0x3c6ef372; _d = 0xa54ff53a;
        _e = 0x510e527f; _f = 0x9b05688c; _g = 0x1f83d9ab; _h = 0x5be0cd19;
        _bytes = 0; _used = 0; _initialized = true; _finished = false; _block = default;
    }

    internal void Append(ReadOnlySpan<byte> input)
    {
        EnsureActive();
        if ((ulong)input.Length > MaximumInputBytes - _bytes)
            throw new InvalidOperationException("SHA-256 input bit length is not representable.");
        _bytes += (ulong)input.Length;
        if (_used != 0)
        {
            int take = Math.Min(64 - _used, input.Length);
            input[..take].CopyTo(((Span<byte>)_block)[_used..]);
            _used += take; input = input[take..];
            if (_used != 64) return;
            Compress(_block); _used = 0;
        }
        while (input.Length >= 64) { Compress(input[..64]); input = input[64..]; }
        input.CopyTo(_block); _used = input.Length;
    }

    internal void Finish(Span<byte> digest)
    {
        EnsureActive();
        if (digest.Length < 32) throw new ArgumentException("SHA-256 requires 32 output bytes.", nameof(digest));
        Span<byte> block = _block;
        block[_used++] = 0x80;
        block[_used..].Clear();
        if (_used > 56) { Compress(block); block.Clear(); }
        BinaryPrimitives.WriteUInt64BigEndian(block[56..], _bytes * 8);
        Compress(block);
        BinaryPrimitives.WriteUInt32BigEndian(digest, _a); BinaryPrimitives.WriteUInt32BigEndian(digest[4..], _b);
        BinaryPrimitives.WriteUInt32BigEndian(digest[8..], _c); BinaryPrimitives.WriteUInt32BigEndian(digest[12..], _d);
        BinaryPrimitives.WriteUInt32BigEndian(digest[16..], _e); BinaryPrimitives.WriteUInt32BigEndian(digest[20..], _f);
        BinaryPrimitives.WriteUInt32BigEndian(digest[24..], _g); BinaryPrimitives.WriteUInt32BigEndian(digest[28..], _h);
        _finished = true;
    }

    private readonly void EnsureActive()
    {
        if (!_initialized || _finished) throw new InvalidOperationException("SHA-256 state is not active.");
    }

    private static ReadOnlySpan<uint> Constants =>
    [
        0x428a2f98,0x71374491,0xb5c0fbcf,0xe9b5dba5,0x3956c25b,0x59f111f1,0x923f82a4,0xab1c5ed5,
        0xd807aa98,0x12835b01,0x243185be,0x550c7dc3,0x72be5d74,0x80deb1fe,0x9bdc06a7,0xc19bf174,
        0xe49b69c1,0xefbe4786,0x0fc19dc6,0x240ca1cc,0x2de92c6f,0x4a7484aa,0x5cb0a9dc,0x76f988da,
        0x983e5152,0xa831c66d,0xb00327c8,0xbf597fc7,0xc6e00bf3,0xd5a79147,0x06ca6351,0x14292967,
        0x27b70a85,0x2e1b2138,0x4d2c6dfc,0x53380d13,0x650a7354,0x766a0abb,0x81c2c92e,0x92722c85,
        0xa2bfe8a1,0xa81a664b,0xc24b8b70,0xc76c51a3,0xd192e819,0xd6990624,0xf40e3585,0x106aa070,
        0x19a4c116,0x1e376c08,0x2748774c,0x34b0bcb5,0x391c0cb3,0x4ed8aa4a,0x5b9cca4f,0x682e6ff3,
        0x748f82ee,0x78a5636f,0x84c87814,0x8cc70208,0x90befffa,0xa4506ceb,0xbef9a3f7,0xc67178f2,
    ];

    private void Compress(ReadOnlySpan<byte> block)
    {
        Span<uint> schedule = stackalloc uint[64];
        for (int i = 0; i < 16; i++) schedule[i] = BinaryPrimitives.ReadUInt32BigEndian(block[(4 * i)..]);
        unchecked
        {
            for (int i = 16; i < 64; i++)
            {
                uint x = schedule[i - 15], y = schedule[i - 2];
                uint s0 = BitOperations.RotateRight(x, 7) ^ BitOperations.RotateRight(x, 18) ^ (x >> 3);
                uint s1 = BitOperations.RotateRight(y, 17) ^ BitOperations.RotateRight(y, 19) ^ (y >> 10);
                schedule[i] = schedule[i - 16] + s0 + schedule[i - 7] + s1;
            }
            uint a = _a, b = _b, c = _c, d = _d, e = _e, f = _f, g = _g, h = _h;
            ReadOnlySpan<uint> constants = Constants;
            for (int i = 0; i < 64; i++)
            {
                uint s1 = BitOperations.RotateRight(e, 6) ^ BitOperations.RotateRight(e, 11) ^ BitOperations.RotateRight(e, 25);
                uint choice = (e & f) ^ (~e & g);
                uint t1 = h + s1 + choice + constants[i] + schedule[i];
                uint s0 = BitOperations.RotateRight(a, 2) ^ BitOperations.RotateRight(a, 13) ^ BitOperations.RotateRight(a, 22);
                uint majority = (a & b) ^ (a & c) ^ (b & c);
                uint t2 = s0 + majority;
                h = g; g = f; f = e; e = d + t1; d = c; c = b; b = a; a = t1 + t2;
            }
            _a += a; _b += b; _c += c; _d += d; _e += e; _f += f; _g += g; _h += h;
        }
    }
}

internal static class VolumeMeshGeometrySha256
{
    internal static void Capture(PlanetVolumeMesh mesh, Span<byte> digest)
    {
        if (digest.Length < 32) throw new ArgumentException("SHA-256 requires 32 output bytes.", nameof(digest));
        var hash = new ManagedSha256();
        Span<byte> buffer = stackalloc byte[32 * VolumeMeshWorkFingerprint.TriangleBytes];
        int used = 0;
        foreach (var triangle in mesh.Triangles)
        {
            VolumeMeshWorkFingerprint.WriteTriangle(buffer.Slice(used, VolumeMeshWorkFingerprint.TriangleBytes), triangle);
            used += VolumeMeshWorkFingerprint.TriangleBytes;
            if (used == buffer.Length) { hash.Append(buffer); used = 0; }
        }
        hash.Append(buffer[..used]); hash.Finish(digest);
    }
}
