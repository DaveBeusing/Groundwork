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
    private ID3D12RootSignature* _propWindReceiverRoot;
    private ID3D12PipelineState* _propWindReceiverPipeline;
    private ID3D12PipelineState* _propWindReceiverFadePipeline;
    private bool _propWindReceiverUnavailable;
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
        new() { SemanticName = semantic, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_UINT, InputSlot = 2 };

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
            PropStream is not { WindModels.IsEmpty: false } stream || _propUnavailable || !TryInitializePropWind(stream))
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

    private bool WindPropsReceive => _propsReceive && _propWindReceiverPipeline != null;
    private ID3D12PipelineState* WindPropFadePipeline => WindPropsReceive ? _propWindReceiverFadePipeline : _propWindFadePipeline;

    // Moving props receive shadows like the ones that stand still, with a root that holds the inputs of both.
    // This root takes all 64 DWORDs that D3D12 allows, so another constant for props has to move to a buffer first.
    private void PreparePropWindReceiver()
    {
        if (!_propWindFrame.Moving || _propWindReceiverPipeline != null || _propWindReceiverUnavailable) return;
        try
        {
            _propWindReceiverRoot = CreateFrameRoot(PropReceiverOffset + PropReceiverConstantCount, shadow: true, props: true, propWind: true);
            if (_propWindFadePipeline != null)
                _propWindReceiverFadePipeline = CreateFramePipeline(_propWindReceiverRoot, sky: false, shadow: true, props: true, propFade: true, propWind: true);
            _propWindReceiverPipeline = CreateFramePipeline(_propWindReceiverRoot, sky: false, shadow: true, props: true, propWind: true);
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // Moving plants stay lit as without the option, and later frames do not try again.
            ReleasePropWindReceiver();
            _propWindReceiverUnavailable = true;
        }
    }

    // Both passes ask this, so a plant never moves without its shadow.
    private bool MovesInWind(int asset) =>
        _propWindFrame.Moving && _propWindViews is { } views && views[asset].SizeInBytes != 0;

    // Binds everything except the references of the draw.
    private bool BindPropWindGroup(ID3D12GraphicsCommandList* commands, int asset, in DrawConstants constants)
    {
        if (!MovesInWind(asset)) return false;
        var receives = WindPropsReceive;
        commands->SetPipelineState(receives ? _propWindReceiverPipeline : _propWindPipeline);
        if (receives)
            BindPropReceiver(commands, _propWindReceiverRoot);
        else
            commands->SetGraphicsRootSignature(_propWindRoot);
        fixed (DrawConstants* data = &constants)
            commands->SetGraphicsRoot32BitConstants(0, FrameConstantCount, data, 0);
        commands->SetGraphicsRootShaderResourceView(1, _propData->GetGPUVirtualAddress());
        var clouds = receives ? PropReceiverTable + 1 : PropReceiverTable;
        BindPropCloudShadow(commands, clouds);
        BindPropWindInputs(commands, asset, clouds + 1);
        return true;
    }

    private void BindPropWindInputs(ID3D12GraphicsCommandList* commands, int asset, uint rootParameter)
    {
        ObserveUse(_propWindConstants);
        commands->SetGraphicsRootConstantBufferView(rootParameter,
            _propWindConstants->GetGPUVirtualAddress() + (ulong)PropWindOffset(asset));
        var weights = _propWindViews![asset];
        commands->IASetVertexBuffers(2, 1, &weights); // The attributes of textured props take the slot before.
    }

    private void ReleasePropWind()
    {
        ReleasePropWindObjects();
        _propWindViews = null;
        _propWindFrame = default;
    }

    private void ReleasePropWindReceiver()
    {
        Release(_propWindReceiverFadePipeline);
        Release(_propWindReceiverPipeline);
        Release(_propWindReceiverRoot);
        _propWindReceiverFadePipeline = _propWindReceiverPipeline = null;
        _propWindReceiverRoot = null;
    }

    private void ReleasePropWindObjects()
    {
        ReleasePropWindReceiver();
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
