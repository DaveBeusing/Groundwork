using System.Security.Cryptography;

namespace Groundwork.Rendering.Assets;

/// <summary>Controlled rejection of a cooked sidecar before it can be admitted to rendering.</summary>
public enum CookedAssetReadError
{
    None,
    SourceLimit,
    DecodedLimit,
    VertexLimit,
    InvalidDigest,
    DigestMismatch,
    InvalidHeader,
    UnsupportedVersion,
    InvalidLayout,
    InvalidData,
}

internal static class CookedAssetHash
{
    internal static bool IsCanonical(string? digest)
    {
        if (digest is null || digest.Length != 64)
            return false;
        foreach (var digit in digest)
        {
            if (digit is not (>= '0' and <= '9' or >= 'a' and <= 'f'))
                return false;
        }
        return true;
    }

    internal static CookedAssetReadError Verify(ReadOnlySpan<byte> source, string? expectedSha256)
    {
        if (!IsCanonical(expectedSha256))
            return CookedAssetReadError.InvalidDigest;
        Span<byte> actual = stackalloc byte[32];
        SHA256.HashData(source, actual);
        const string digits = "0123456789abcdef";
        for (var index = 0; index < actual.Length; index++)
        {
            if (expectedSha256![index * 2] != digits[actual[index] >> 4] ||
                expectedSha256[index * 2 + 1] != digits[actual[index] & 15])
                return CookedAssetReadError.DigestMismatch;
        }
        return CookedAssetReadError.None;
    }
}
