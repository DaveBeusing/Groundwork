namespace Groundwork.Voxels;

public sealed partial class VolumeStreamingCoordinator
{
    // Conservative .NET 10 x64 bound for one engine-held cached proof, five weak
    // identity handles, the transient envelope/fine metadata and a 64-char digest.
    // Caller-retained returned values do not extend any native/reader custody.
    internal const int OpticalMetadataBytes = 1024;
    private static VolumeResources OpticalMetadataCharge => new(OpticalMetadataBytes, 0, 0, 0, 0, 0, 0, 0, 0);

    internal const int GroundFogMetadataBytes = 4096;
    private static VolumeResources GroundFogMetadataCharge => new(GroundFogMetadataBytes, 0, 0, 0, 0, 0, 0, 0, 0);
    internal bool TryChargeGroundFogMetadata(VolumeGeneration generation)
    {
        lock (_gate)
        {
            if (generation.Released || generation.Readers <= 0 ||
                !GroundFogMetadataCharge.Fits(_limits.Envelope(VolumeWorkClass.Baseline) - _used[(int)VolumeWorkClass.Baseline])) return false;
            _used[(int)VolumeWorkClass.Baseline] += GroundFogMetadataCharge;
            UpdatePeak(); return true;
        }
    }
    internal void ReleaseGroundFogMetadata()
    {
        lock (_gate) _used[(int)VolumeWorkClass.Baseline] -= GroundFogMetadataCharge;
    }

    internal bool TryChargeGroundFogScratch(VolumeGeneration generation, long bytes)
    {
        if (bytes < 4096 || bytes > GroundFogTriangleUnion.ScratchBytes(VolumeGroundFogCoverage.MaximumTriangles)) return false;
        var charge = new VolumeResources(bytes, 0, 0, 0, 0, 0, 0, 0, 0);
        lock (_gate)
        {
            if (_stopped || generation.Released || generation.Readers <= 0 ||
                !charge.Fits(_limits.Envelope(VolumeWorkClass.Baseline) - _used[(int)VolumeWorkClass.Baseline])) return false;
            _used[(int)VolumeWorkClass.Baseline] += charge;
            UpdatePeak(); return true;
        }
    }

    internal void ReleaseGroundFogScratch(long bytes)
    {
        lock (_gate) _used[(int)VolumeWorkClass.Baseline] -= new VolumeResources(bytes, 0, 0, 0, 0, 0, 0, 0, 0);
    }

    internal bool TryChargeOpticalMetadata(VolumeGeneration generation)
    {
        lock (_gate)
        {
            if (generation.Released || generation.Readers <= 0 ||
                !OpticalMetadataCharge.Fits(_limits.Envelope(VolumeWorkClass.Baseline) - _used[(int)VolumeWorkClass.Baseline]))
                return false;
            _used[(int)VolumeWorkClass.Baseline] += OpticalMetadataCharge;
            UpdatePeak();
            return true;
        }
    }

    internal void ReleaseOpticalMetadata()
    {
        lock (_gate)
            _used[(int)VolumeWorkClass.Baseline] -= OpticalMetadataCharge;
    }
}
