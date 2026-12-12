using System.Security.Cryptography;

namespace Groundwork.Rendering.D3D12;

// The build emits exactly two SHA-256 identities from the existing shader manifest.
// Zero/absent entries mean UNADMITTED, never permission to use a source-only profile.
internal static class GpuPropPositionProfile
{
    // Owner bool <=8 aligned bytes + static identities64 + conservative arrayheader32.
    // Charged conservatively per stream against existing capacity, never a quota increase.
    internal const int FixedCpuUpperBoundBytes = 104;
    private static readonly byte[] Identities = ReadIdentities(); // 64 process-static payload bytes.

    internal static bool Matches(ReadOnlySpan<byte> vertex, bool material)
    {
        if (Identities.Length != 64) return false;
        var expected = Identities.AsSpan(material ? 32 : 0, 32);
        return MatchesIdentity(vertex, expected);
    }

    internal static bool MatchesIdentity(ReadOnlySpan<byte> vertex, ReadOnlySpan<byte> expected)
    {
        if (expected.Length != 32) return false;
        var nonzero = false;
        foreach (var value in expected) nonzero |= value != 0;
        if (!nonzero) return false;
        Span<byte> actual = stackalloc byte[32];
        SHA256.HashData(vertex, actual);
        return actual.SequenceEqual(expected);
    }

    private static byte[] ReadIdentities()
    {
        using var stream = typeof(GpuDevice).Assembly.GetManifestResourceStream("prop-position-profile.bin");
        if (stream is null || stream.Length != 64) return [];
        var bytes = new byte[64];
        stream.ReadExactly(bytes);
        return bytes;
    }
}

internal sealed unsafe partial class GpuDevice
{
    // One byte in existing owner; no per-instance payload, cache, pool or callback.
    private bool _precisePropPositionVerified;

    private void VerifyPropPositionProfile(byte[] actualVertex, bool material)
    {
        // Both actual normal/material arrays have one canonical embedded loader;
        // optical peers retain the very same VS bytecode in their cloned descriptor.
        var peer = LoadShader(material ? "Props.vs.dxil" : "PropsMaterial.vs.dxil");
        _precisePropPositionVerified = GpuPropPositionProfile.Matches(actualVertex, material) &&
            GpuPropPositionProfile.Matches(peer, !material);
    }
}
