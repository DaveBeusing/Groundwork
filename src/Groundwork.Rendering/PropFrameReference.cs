namespace Groundwork.Rendering;

// Recording-local reference. The render owner holds the stream gate and validates
// its publication/version before submission; public identities remain VisibleProp.
internal readonly record struct PropFrameReference(uint Model, uint Material, byte Lod, uint CellSlot, int InstanceIndex);
