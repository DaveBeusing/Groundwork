using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;

namespace Groundwork.Rendering.D3D12;

// Opt-in wind in the near meshes of props (#617). A moving group has its own vertex shader, and the vertex shader of props
// that stand still is not touched. Color and shadow maps read the same constants. A frame without wind creates nothing here.
internal sealed unsafe partial class GpuDevice
{
    private const int PropWindConstantStride = 256;
    private ID3D12RootSignature* _propWindRoot;
    private ID3D12PipelineState* _propWindPipeline;
    private ID3D12PipelineState* _propWindFadePipeline;
    private ID3D12PipelineState* _propWindShadowPipeline;
    private ID3D12PipelineState* _propWindShadowFadePipeline;
    private ID3D12Resource* _propWindConstants; // One block for each frame and model.
    private byte* _propWindMapped;
    private D3D12_VERTEX_BUFFER_VIEW[]? _propWindViews;
    private bool _propWindUnavailable;
    private PropWindState _propWindFrame;
    /// <summary>Lets a test fail the creation of the wind objects.</summary>
    internal Func<int?>? PropWindCreationFailureForTests;

    // Everything that decides where the plants of a frame are. The default value stands for no movement.
    private readonly record struct PropWindState(bool Moving, RenderWind Wind, PropPoint Eye, PropPoint Origin);

    internal static int PropWindBytes(PropWindWeights? weights) => weights is null ? 0 : weights.Vertices.Length * PropWindWeights.VertexBytes;

    private static D3D12_ROOT_PARAMETER PropWindParameter => new()
    {
        ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV,
        ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_VERTEX,
        Descriptor = new() { ShaderRegister = 4 },
    };

    private static D3D12_INPUT_ELEMENT_DESC PropWindElement(sbyte* semantic) =>
        new() { SemanticName = semantic, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_UINT, InputSlot = 1 };

    private void PackPropWind(PropWindWeights weights, int asset)
    {
        var bytes = PropWindBytes(weights);
        MemoryMarshal.AsBytes(weights.Vertices).CopyTo(new Span<byte>(_propGeometryMapped + _propGeometryOffset, bytes));
        _propWindViews![asset] = new()
        {
            BufferLocation = checked(_propGeometry->GetGPUVirtualAddress() + (ulong)_propGeometryOffset),
            SizeInBytes = (uint)bytes,
            StrideInBytes = PropWindWeights.VertexBytes,
        };
        _propGeometryOffset = checked(_propGeometryOffset + bytes);
    }

    // Runs once for each recording, before its shadow maps. The slot of this frame has retired.
    private void PreparePropWind(in RenderScene? scene)
    {
        _propWindFrame = default;
        if (scene is not { PropWind: { Strength: > 0 } wind, PropOrigin: { IsValid: true } origin, PropEye: { IsValid: true } eye } ||
            PropStream is not { WindModels: not 0 } stream || _propUnavailable || !TryInitializePropWind(stream))
            return;
        for (var asset = 0; asset < stream.Assets.Length; asset++)
            if (stream.Assets[asset].NearWind is { } weights)
                *(PropWindConstants*)(_propWindMapped + PropWindOffset(asset)) =
                    PropWind.Constants(wind, weights, stream.Assets[asset].Model, eye, origin);
        _propWindFrame = new(true, wind, eye, origin);
    }

    private int PropWindOffset(int asset) => (_nextFrame * PropStream!.Assets.Length + asset) * PropWindConstantStride;

    private bool TryInitializePropWind(D3D12PropCells stream)
    {
        if (_propWindUnavailable || _propWindMapped != null)
            return !_propWindUnavailable;
        try
        {
            if (PropWindCreationFailureForTests?.Invoke() is { } failure)
                throw new GpuNativeException("Create prop wind", failure);
            _propWindRoot = CreateFrameRoot(FrameConstantCount + PropFadeConstantCount, props: true, propWind: true);
            _propWindPipeline = CreateFramePipeline(_propWindRoot, sky: false, props: true, propWind: true);
            if (stream.Fade.IsEnabled)
                _propWindFadePipeline = CreateFramePipeline(_propWindRoot, sky: false, props: true, propFade: true, propWind: true);
            _propWindConstants = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                Buffer((ulong)(_frames.Length * stream.Assets.Length * PropWindConstantStride)), D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            ObserveResource(_propWindConstants, D3D12ResourceOwner.Props);
            _propWindMapped = MapProp(_propWindConstants);
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // Plants stand still in color and shadow, and later frames do not try again.
            ReleasePropWindObjects();
            _propWindUnavailable = true;
            return false;
        }
    }

    // Both passes ask this, so a plant never moves without its shadow.
    private bool MovesInWind(int asset) =>
        _propWindFrame.Moving && _propWindViews is { } views && views[asset].SizeInBytes != 0;

    // Binds everything except the references of the draw.
    private bool BindPropWindGroup(ID3D12GraphicsCommandList* commands, int asset, in DrawConstants constants)
    {
        if (!MovesInWind(asset)) return false;
        commands->SetPipelineState(_propWindPipeline);
        commands->SetGraphicsRootSignature(_propWindRoot);
        fixed (DrawConstants* data = &constants)
            commands->SetGraphicsRoot32BitConstants(0, FrameConstantCount, data, 0);
        commands->SetGraphicsRootShaderResourceView(1, _propData->GetGPUVirtualAddress());
        BindPropCloudShadow(commands, 3);
        BindPropWindInputs(commands, asset, rootParameter: 4);
        return true;
    }

    private void BindPropWindInputs(ID3D12GraphicsCommandList* commands, int asset, uint rootParameter)
    {
        ObserveUse(_propWindConstants);
        commands->SetGraphicsRootConstantBufferView(rootParameter,
            _propWindConstants->GetGPUVirtualAddress() + (ulong)PropWindOffset(asset));
        var weights = _propWindViews![asset];
        commands->IASetVertexBuffers(1, 1, &weights);
    }

    private void ReleasePropWind()
    {
        ReleasePropWindObjects();
        _propWindViews = null;
        _propWindFrame = default;
    }

    private void ReleasePropWindObjects()
    {
        if (_propWindMapped != null) _propWindConstants->Unmap(0, null);
        ReleaseObservedResource(_propWindConstants);
        Release(_propWindFadePipeline);
        Release(_propWindPipeline);
        Release(_propWindRoot);
        _propWindConstants = null;
        _propWindMapped = null;
        _propWindFadePipeline = _propWindPipeline = null;
        _propWindRoot = null;
    }
}
