using System.Numerics;
using System.Runtime.InteropServices;

namespace Groundwork.Rendering.D3D12;

/// <summary>Outward represented-depth coefficients; not source or frame authority.</summary>
[StructLayout(LayoutKind.Sequential)]
internal readonly struct VolumeForegroundDepthConstants(
    Vector4 origin, Vector4 direction, Vector4 projection, Vector4 fineMinimum, Vector4 fineMaximum)
{
    internal readonly Vector4 Origin = origin;
    internal readonly Vector4 Direction = direction;
    internal readonly Vector4 Projection = projection; // k, radius, marker, final-position residual error
    internal readonly Vector4 FineMinimum = fineMinimum; // inward XYZ, final-position W error
    internal readonly Vector4 FineMaximum = fineMaximum;
}
