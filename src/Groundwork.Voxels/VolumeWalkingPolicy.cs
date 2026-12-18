namespace Groundwork.Voxels;

/// <summary>Explicit per-step walking behavior. Selection does not change publication authority or work limits.</summary>
public enum VolumeWalkingPolicy
{
    /// <summary>Use the existing collision-checked movement behavior.</summary>
    None = 0,
    /// <summary>Allow a certified horizontal obstruction to hold horizontal motion, subject to all remaining step checks.</summary>
    CertifiedHorizontalBlock = 1,
    /// <summary>Resolve horizontal motion with one-pass exact time of impact and up to four collide-and-slide passes.</summary>
    /// <remarks>Opt-in preview. Support, fall and final clearance stages and all work limits stay unchanged.</remarks>
    ExactSlide = 2
}
