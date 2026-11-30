using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using CopyState = TerraFX.Interop.DirectX.D3D12_RESOURCE_STATES;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    private const int AtlasRectExtent = 256;
    private ID3D12Resource* _atlasRectTexture;
    private ulong _atlasRectBytes;
    private AtlasRectKey? _atlasRect;
    private AtlasRectKey? _recordedAtlasRectCapture;
    private bool _recordedAtlasRectRestore;
    private bool _recordedAtlasTerrainOverPreservedColor;

    internal ulong AtlasRectCapturesForTests { get; private set; }
    internal ulong AtlasRectRestoresForTests { get; private set; }
    internal ulong AtlasTerrainOverPreservedColorForTests { get; private set; }
    internal ulong AtlasRectBytesForTests => _atlasRectBytes;

    private readonly record struct AtlasRectKey(RenderSky Sky, int Width, int Height, ScreenDamage Bounds);

    private bool CanRestoreAtlasRect(in AtlasRectKey request) =>
        _atlasRect is { } cached && cached.Sky == request.Sky && cached.Width == request.Width &&
        cached.Height == request.Height && cached.Bounds.Left <= request.Bounds.Left &&
        cached.Bounds.Top <= request.Bounds.Top && cached.Bounds.Right >= request.Bounds.Right &&
        cached.Bounds.Bottom >= request.Bounds.Bottom;

    private void RecordAtlasRectRestore(ID3D12GraphicsCommandList* commands, GpuTarget target, ScreenDamage damage,
        bool renderTargetFollows)
    {
        var bounds = _atlasRect!.Value.Bounds;
        var box = AtlasCopyBox(damage, bounds.Left, bounds.Top);
        ObserveUse(_atlasRectTexture);
        ObserveUse(target.Buffer);
        RecordTransition(commands, target.Buffer, CopyState.D3D12_RESOURCE_STATE_PRESENT, CopyState.D3D12_RESOURCE_STATE_COPY_DEST);
        CopyAtlasRect(commands, _atlasRectTexture, target.Buffer, (uint)damage.Left, (uint)damage.Top, box);
        if (renderTargetFollows)
            RecordTransition(commands, target.Buffer, CopyState.D3D12_RESOURCE_STATE_COPY_DEST, CopyState.D3D12_RESOURCE_STATE_RENDER_TARGET);
        _recordedAtlasRectRestore = true;
    }

    private bool RecordAtlasRectCapture(ID3D12GraphicsCommandList* commands, GpuTarget target, in AtlasRectKey key,
        bool renderTargetFollows)
    {
        var rect = key.Bounds;
        if (rect.Right - rect.Left > AtlasRectExtent || rect.Bottom - rect.Top > AtlasRectExtent ||
            !TryAllocateAtlasRect())
            return false;

        ObserveUse(_atlasRectTexture);
        ObserveUse(target.Buffer);
        RecordTransition(commands, target.Buffer, CopyState.D3D12_RESOURCE_STATE_RENDER_TARGET, CopyState.D3D12_RESOURCE_STATE_COPY_SOURCE);
        RecordTransition(commands, _atlasRectTexture, CopyState.D3D12_RESOURCE_STATE_COPY_SOURCE, CopyState.D3D12_RESOURCE_STATE_COPY_DEST);
        CopyAtlasRect(commands, target.Buffer, _atlasRectTexture, 0, 0, AtlasCopyBox(rect, 0, 0));
        RecordTransition(commands, _atlasRectTexture, CopyState.D3D12_RESOURCE_STATE_COPY_DEST, CopyState.D3D12_RESOURCE_STATE_COPY_SOURCE);
        if (renderTargetFollows)
            RecordTransition(commands, target.Buffer, CopyState.D3D12_RESOURCE_STATE_COPY_SOURCE, CopyState.D3D12_RESOURCE_STATE_RENDER_TARGET);
        _recordedAtlasRectCapture = key;
        return true;
    }

    private bool TryAllocateAtlasRect()
    {
        if (_atlasRectTexture != null)
            return true;

        var description = Texture(AtlasRectExtent, AtlasRectExtent, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
            D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_NONE);
        var bytes = _device->GetResourceAllocationInfo(1, 1, &description).SizeInBytes;
        if (!D3D12SharedSkyTable.TryReserveTransient(bytes))
            return false;

        try
        {
            _atlasRectTexture = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, description,
                CopyState.D3D12_RESOURCE_STATE_COPY_SOURCE);
            _atlasRectBytes = bytes;
            ObserveResource(_atlasRectTexture, D3D12ResourceOwner.Texture, bytes);
            return true;
        }
        catch (GpuNativeException error) when (error.HResult is (TextureOutOfMemory or TextureUnsupported) && !IsRemoved)
        {
            return false;
        }
        finally
        {
            if (_atlasRectTexture == null)
                D3D12SharedSkyTable.ReleaseTransient(bytes);
        }
    }

    private static D3D12_BOX AtlasCopyBox(ScreenDamage rect, int left, int top) => new()
    {
        left = (uint)(rect.Left - left), top = (uint)(rect.Top - top),
        right = (uint)(rect.Right - left), bottom = (uint)(rect.Bottom - top), back = 1,
    };

    private static void CopyAtlasRect(ID3D12GraphicsCommandList* commands, ID3D12Resource* source,
        ID3D12Resource* destination, uint x, uint y, D3D12_BOX box)
    {
        var src = new D3D12_TEXTURE_COPY_LOCATION { pResource = source };
        var dst = new D3D12_TEXTURE_COPY_LOCATION { pResource = destination };
        commands->CopyTextureRegion(&dst, x, y, 0, &src, &box);
    }

    private void PublishAtlasRect()
    {
        // The same direct queue orders consumers after the accepted capture.
        if (_recordedAtlasRectCapture is { } captured)
        {
            _atlasRect = captured;
            AtlasRectCapturesForTests++;
        }
        if (_recordedAtlasRectRestore)
            AtlasRectRestoresForTests++;
        if (_recordedAtlasTerrainOverPreservedColor)
            AtlasTerrainOverPreservedColorForTests++;
    }

    private void ReleaseAtlasRect()
    {
        ReleaseObservedResource(_atlasRectTexture);
        _atlasRectTexture = null;
        _atlasRect = null;
        if (_atlasRectBytes != 0)
        {
            D3D12SharedSkyTable.ReleaseTransient(_atlasRectBytes);
            _atlasRectBytes = 0;
        }
    }
}
