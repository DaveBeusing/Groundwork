using System.Numerics;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;

namespace Groundwork.Rendering.D3D12;

// Opt-in shadows on opaque props without a material. They read the two terrain shadow maps in the pixel shader, so the vertex
// shaders and the draws stay the same. Only the root signature and the pixel shader differ from the ordinary prop pipelines.
internal sealed unsafe partial class GpuDevice
{
    // After the frame constants and the fade, which the ordinary fade root has in the same place.
    private const uint PropReceiverConstantCount = 8;
    private const uint PropReceiverOffset = FrameConstantCount + PropFadeConstantCount;
    private const uint PropReceiverTable = 3;
    // The cloud shadow follows the last parameter of each prop root.
    private uint PropCloudTable => _propsReceive ? PropReceiverTable + 1 : PropReceiverTable;
    // The range of the terrain can end below the top of a tree. Props need their own shadow there as well.
    private const float PropShadowHeadroomMeters = 40;
    private ID3D12RootSignature* _propReceiverRoot;
    private ID3D12PipelineState* _propReceiverPipeline;
    private ID3D12PipelineState* _propReceiverFadePipeline;
    private bool _propReceiverUnavailable;
    // Set while opaque props are recorded with shadows.
    private bool _propsReceive;
    private PropReceiverConstants _propReceiver;
    private ShadowConstants _recordedShadows;

    // The shader derives the axes of the light from the sun, as ShadowBasis does.
    private readonly record struct PropReceiverConstants(Vector3 Near, float Start, Vector3 Far, float InverseDepth);

    private static bool ReceivesPropShadows(in RenderScene scene) =>
        scene is { PropReceiveShadows: true, PropSunlight: true, Sunlight: not null, ShadowOrigin: not null };

    private ID3D12PipelineState* OpaquePropPipeline => _propsReceive ? _propReceiverPipeline : _propPipeline;
    private ID3D12PipelineState* OpaquePropFadePipeline => _propsReceive ? _propReceiverFadePipeline : _propFadePipeline;

    private void SelectPropReceiver(in RenderScene scene)
    {
        _propsReceive = _recordedShadows.Enabled && ReceivesPropShadows(scene) && TryPreparePropReceiver();
        if (!_propsReceive) return;
        PreparePropWindReceiver();
        var (near, far) = (_recordedShadows.Near, _recordedShadows.Far);
        // A scale of zero marks a map without content.
        _propReceiver = new(near.W == 0 ? default : new(near.X, near.Y, near.Z), _recordedShadows.LightX.W,
            far.W == 0 ? default : new(far.X, far.Y, far.Z), _recordedShadows.LightY.W);
        if (near.W != 0) ObserveUse(_nearShadow);
        if (far.W != 0) ObserveUse(_farShadow);
    }

    private void BindPropReceiver(ID3D12GraphicsCommandList* commands, ID3D12RootSignature* root)
    {
        commands->SetGraphicsRootSignature(root);
        var heap = _shadowSrv;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetGraphicsRootDescriptorTable(PropReceiverTable, heap->GetGPUDescriptorHandleForHeapStart());
        fixed (PropReceiverConstants* data = &_propReceiver)
            commands->SetGraphicsRoot32BitConstants(0, PropReceiverConstantCount, data, PropReceiverOffset);
    }

    private bool TryPreparePropReceiver()
    {
        if (_propReceiverUnavailable) return false;
        if (_propReceiverPipeline != null) return true;
        try
        {
            nint root = 0, pipeline = 0, fade = 0;
            var shared = TryAcquirePeers(D3D12DeviceSession.AtlasPipelineSet.PropReceiver, new(ref root), new(ref pipeline));
            _propReceiverRoot = shared ? (ID3D12RootSignature*)root :
                CreateFrameRoot(PropReceiverOffset + PropReceiverConstantCount, shadow: true, props: true);
            if (_propFadePipeline != null)
            {
                if (TryAcquirePeers(D3D12DeviceSession.AtlasPipelineSet.PropReceiverFade, [], new(ref fade)))
                    _propReceiverFadePipeline = (ID3D12PipelineState*)fade;
                else
                {
                    _propReceiverFadePipeline = CreateFramePipeline(_propReceiverRoot, sky: false, shadow: true, props: true, propFade: true);
                    RetainPeers(D3D12DeviceSession.AtlasPipelineSet.PropReceiverFade, [], [(nint)_propReceiverFadePipeline]);
                }
            }
            if (shared)
                _propReceiverPipeline = (ID3D12PipelineState*)pipeline;
            else
            {
                _propReceiverPipeline = CreateFramePipeline(_propReceiverRoot, sky: false, shadow: true, props: true);
                RetainPeers(D3D12DeviceSession.AtlasPipelineSet.PropReceiver, [(nint)_propReceiverRoot], [(nint)_propReceiverPipeline]);
            }
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // Props stay lit as without the option, and later frames do not try again.
            ReleasePropReceiver();
            _propReceiverUnavailable = true;
            return false;
        }
    }

    private void ReleasePropReceiver()
    {
        Release(_propReceiverFadePipeline);
        Release(_propReceiverPipeline);
        Release(_propReceiverRoot);
        _propReceiverFadePipeline = _propReceiverPipeline = null;
        _propReceiverRoot = null;
        _propsReceive = false;
    }
}
