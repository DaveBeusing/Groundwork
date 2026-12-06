using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
namespace Groundwork.Rendering.D3D12;
internal sealed unsafe partial class GpuDevice
{
    private ID3D12Resource* _propMaterialConstants;
    private byte* _mappedPropMaterialConstants;
    private long _propMaterialAllocationBytes;
    private D3D12TextureHandoff? _propMaterialAllocationOwner;
    private GpuPropMaterialSet?[]? _uploadedPropMaterialSets;
    private ulong FramePropMaterialAddress { get; set; }
    private void PrepareFramePropMaterials(bool scene)
    {
        FramePropMaterialAddress = 0;
        if (!scene || PropStream is not { HasMaterialAssets: true } || _frameTerrainMaterials?.PropMaterials is not { } materials ||
            _frameMaterialStream is not { } stream || !TryPreparePropMaterialPipeline() || !TryAllocatePropMaterialConstants(stream)) return;
        var offset = _nextFrame * GpuPropMaterialSet.ConstantStride;
        if (!ReferenceEquals(_uploadedPropMaterialSets![_nextFrame], materials))
        {
            materials.Payload.CopyTo(new Span<byte>(_mappedPropMaterialConstants + offset, GpuPropMaterialSet.PayloadBytes));
            _uploadedPropMaterialSets[_nextFrame] = materials;
        }
        FramePropMaterialAddress = _propMaterialConstants->GetGPUVirtualAddress() + (uint)offset;
    }
    private bool TryAllocatePropMaterialConstants(D3D12TextureHandoff stream)
    {
        if (_propMaterialConstants != null)
            return ReferenceEquals(_propMaterialAllocationOwner, stream);

        var desc = Buffer((ulong)(_frames.Length * GpuPropMaterialSet.ConstantStride));
        var allocation = _device->GetResourceAllocationInfo(1, 1, &desc).SizeInBytes;
        if (allocation is 0 or > long.MaxValue || !stream.TryReserveMaterialBacking((long)allocation))
            return false;

        ID3D12Resource* resource = null;
        var installed = false;
        try
        {
            var uploaded = new GpuPropMaterialSet?[_frames.Length];
            resource = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD, desc,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            D3D12_RANGE read = default;
            void* mapped = null;
            Check(resource->Map(0, &read, &mapped), "Map prop material constants");
            ObserveResource(resource, D3D12ResourceOwner.Texture, allocation);

            _propMaterialConstants = resource;
            _mappedPropMaterialConstants = (byte*)mapped;
            _propMaterialAllocationBytes = (long)allocation;
            _propMaterialAllocationOwner = stream;
            _uploadedPropMaterialSets = uploaded;
            var native = checked(TextureStatistics.NativeBytes + (long)allocation);
            TextureStatistics = TextureStatistics with
            {
                NativeBytes = native,
                NativePeakBytes = Math.Max(TextureStatistics.NativePeakBytes, checked(native + TextureStatistics.StagingBytes)),
            };
            installed = true;
            return true;
        }
        catch (GpuNativeException error) when (error.HResult == MaterialOutOfMemory && !IsRemoved)
        {
            return false;
        }
        finally
        {
            if (!installed)
            {
                Release(resource);
                stream.ReleaseMaterialBacking((long)allocation);
            }
        }
    }

    private void ObserveFramePropMaterials()
    {
        ObserveUse(_propMaterialConstants);
        foreach (ref readonly var map in _frameTerrainMaterials!.PropMaterials!.Maps)
            if (FindTexture(map.Identity) is { Ready: true } entry) ObserveUse(entry.Resource);
    }
    private void ReleasePropMaterialConstants()
    {
        if (_propMaterialConstants == null) return;
        _propMaterialConstants->Unmap(0, null);
        ReleaseObservedResource(_propMaterialConstants);
        TextureStatistics = TextureStatistics with { NativeBytes = TextureStatistics.NativeBytes - _propMaterialAllocationBytes };
        _propMaterialAllocationOwner!.ReleaseMaterialBacking(_propMaterialAllocationBytes);
        _propMaterialConstants = null;
        _mappedPropMaterialConstants = null;
        _propMaterialAllocationBytes = 0;
        _propMaterialAllocationOwner = null;
        _uploadedPropMaterialSets = null;
        FramePropMaterialAddress = 0;
    }
}
