using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    // The view, the table of heat and every plume, rounded up to the alignment of a view.
    private static readonly int s_plumeConstantStride = (sizeof(PlumeView) + BlackBody.Entries * 16 +
        RenderPlumes.Maximum * sizeof(PlumeConstants) + 255) & ~255;
    private ID3D12RootSignature* _plumeRoot;
    private ID3D12PipelineState* _plumePipeline;
    private ID3D12Resource* _plumeConstants;
    private byte* _plumeMapped;
    private bool _plumesUnavailable;

    private readonly record struct PlumeDrawConstants(uint Index, float Reference);

    // The first frame with a burning engine creates everything. Other frames never reach this.
    private bool PreparePlumes(in RenderFrame frame)
    {
        if (_plumesUnavailable || !UsesSceneColor || frame.Scene is not { Plumes.Visible: > 0 })
            return false;
        if (_plumeMapped != null)
            return true;
        try
        {
            _plumeRoot = CreatePlumeRoot();
            _plumePipeline = CreatePlumePipeline();
            _plumeConstants = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                Buffer((ulong)(_frames.Length * s_plumeConstantStride)), D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            ObserveResource(_plumeConstants, D3D12ResourceOwner.SceneColor);
            void* mapped = null;
            var unread = new D3D12_RANGE();
            Check(_plumeConstants->Map(0, &unread, &mapped), "Map plume constants");
            _plumeMapped = (byte*)mapped;
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // The frame stays without plumes, and later frames do not try again.
            _plumesUnavailable = true;
            ReleasePlumes();
            return false;
        }
    }

    private void DrawPlumes(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderScene scene)
    {
        var offset = _nextFrame * s_plumeConstantStride;
        var mapped = new Span<byte>(_plumeMapped + offset, s_plumeConstantStride);
        var view = EnginePlume.PrepareView(scene, (float)target.Width / target.Height);
        Span<PlumeConstants> plumes = stackalloc PlumeConstants[RenderPlumes.Maximum];
        var count = EnginePlume.Prepare(scene.Plumes!, view.Forward, scene.Fog, plumes);
        MemoryMarshal.Write(mapped, in view);
        mapped = mapped[sizeof(PlumeView)..];
        MemoryMarshal.AsBytes(BlackBody.Table).CopyTo(mapped);
        MemoryMarshal.AsBytes(plumes[..count]).CopyTo(mapped[(BlackBody.Entries * 16)..]);

        ObserveUse(target.Buffer);
        ObserveUse(_depth);
        ObserveUse(_plumeConstants);
        BindFrameRaster(commands, target);
        var rtv = target.Rtv;
        commands->OMSetRenderTargets(1, &rtv, false, null);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        var heap = _sceneColorSrv;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetPipelineState(_plumePipeline);
        commands->SetGraphicsRootSignature(_plumeRoot);
        commands->SetGraphicsRootConstantBufferView(0, _plumeConstants->GetGPUVirtualAddress() + (ulong)offset);
        // Water reads the same view of the depth.
        var depth = heap->GetGPUDescriptorHandleForHeapStart();
        depth.ptr += _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        commands->SetGraphicsRootDescriptorTable(2, depth);
        for (var index = 0; index < count; index++)
        {
            var draw = new PlumeDrawConstants((uint)index, BlackBody.Reference);
            commands->SetGraphicsRoot32BitConstants(1, (uint)(sizeof(PlumeDrawConstants) / sizeof(uint)), &draw, 0);
            commands->DrawInstanced(EnginePlume.Vertices, 1, 0, 0);
        }
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);
    }

    private ID3D12PipelineState* CreatePlumePipeline()
    {
        var vertexShader = LoadShader("EnginePlume.vs.dxil");
        var pixelShader = LoadShader("EnginePlume.ps.dxil");
        fixed (byte* vs = vertexShader, ps = pixelShader)
        {
            var description = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = _plumeRoot,
                VS = new D3D12_SHADER_BYTECODE { pShaderBytecode = vs, BytecodeLength = (nuint)vertexShader.Length },
                PS = new D3D12_SHADER_BYTECODE { pShaderBytecode = ps, BytecodeLength = (nuint)pixelShader.Length },
                SampleMask = uint.MaxValue,
                // The inner sides of the prism cover each pixel once, also for a camera inside. The shader reads the depth of the
                // scene, so neither its surfaces nor the far plane may cut them.
                RasterizerState = new D3D12_RASTERIZER_DESC
                {
                    FillMode = D3D12_FILL_MODE.D3D12_FILL_MODE_SOLID,
                    CullMode = D3D12_CULL_MODE.D3D12_CULL_MODE_FRONT,
                    FrontCounterClockwise = true,
                    DepthClipEnable = false,
                },
                PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE.D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE,
                NumRenderTargets = 1,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            };
            description.RTVFormats[0] = SceneColorFormat;
            description.BlendState.RenderTarget[0] = new D3D12_RENDER_TARGET_BLEND_DESC
            {
                BlendEnable = true,
                SrcBlend = D3D12_BLEND.D3D12_BLEND_ONE,
                DestBlend = D3D12_BLEND.D3D12_BLEND_INV_SRC_ALPHA,
                BlendOp = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                SrcBlendAlpha = D3D12_BLEND.D3D12_BLEND_ZERO,
                DestBlendAlpha = D3D12_BLEND.D3D12_BLEND_ONE,
                BlendOpAlpha = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                // Scene color alpha carries the point source mark of the sky.
                RenderTargetWriteMask = (byte)(D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_RED |
                    D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_GREEN | D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_BLUE),
            };
            ID3D12PipelineState* pipeline = null;
            var created = CreateGraphicsState(&description, &pipeline, "EnginePlume.ps.dxil");
            if (created.Value < 0)
                Release(pipeline);
            Check(created, "Create plume pipeline");
            return pipeline;
        }
    }

    private ID3D12RootSignature* CreatePlumeRoot()
    {
        var range = new D3D12_DESCRIPTOR_RANGE
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV,
            NumDescriptors = 1,
        };
        D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[3];
        parameters[0] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_ALL,
        };
        parameters[1] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
            Constants = new() { ShaderRegister = 1, Num32BitValues = (uint)(sizeof(PlumeDrawConstants) / sizeof(uint)) },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_ALL,
        };
        parameters[2] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &range },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        var description = new D3D12_ROOT_SIGNATURE_DESC { NumParameters = 3, pParameters = parameters };
        ID3DBlob* blob = null;
        ID3DBlob* error = null;
        try
        {
            Check(SerializeRootSignature(&description, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1,
                &blob, &error), "Serialize plume root");
            ID3D12RootSignature* root = null;
            var result = _device->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(),
                __uuidof<ID3D12RootSignature>(), (void**)&root);
            if (result.Value < 0)
                Release(root);
            Check(result, "Create plume root");
            return root;
        }
        finally
        {
            Release(error);
            Release(blob);
        }
    }

    private void ReleasePlumes()
    {
        if (_plumeMapped != null) _plumeConstants->Unmap(0, null);
        ReleaseObservedResource(_plumeConstants);
        Release(_plumePipeline);
        Release(_plumeRoot);
        _plumeConstants = null;
        _plumeMapped = null;
        _plumePipeline = null;
        _plumeRoot = null;
    }
}
