using System.Runtime.InteropServices;
using Groundwork.Rendering.UserInterface;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    private const int InterfaceSlotBytes = InterfaceList.MaximumQuads * InterfaceInstance.Bytes;
    private ID3D12RootSignature* _interfaceRoot;
    private ID3D12PipelineState* _interfacePipeline;
    private ID3D12Resource* _interfaceQuads;
    private byte* _interfaceMapped;
    // The list in each part of the buffer. An unchanged list is not written again.
    private readonly InterfaceList?[] _interfaceWritten = new InterfaceList?[2];
    private InterfaceTexture? _interfaceTexture;
    private InterfaceTexture? _retiredInterfaceTexture;
    private bool _recordedInterface;

    private readonly record struct InterfaceFrameConstants(float ToClipX, float ToClipY, float InverseAtlasWidth, float InverseAtlasHeight);

    /// <summary>The interface over the next frames. Null draws none.</summary>
    internal InterfaceList? CurrentInterface { get; set; }

    /// <summary>The device could not create the resources of the interface. Frames stay without it.</summary>
    internal bool InterfaceUnavailable { get; private set; }

    // The first frame with an interface creates everything. Frames without one never reach this.
    private bool PrepareInterface()
    {
        if (InterfaceUnavailable || CurrentInterface is not { Count: > 0 } list)
            return false;
        try
        {
            if (_interfacePipeline == null)
                CreateInterfacePipeline();
            if (_interfaceMapped == null)
                CreateInterfaceBuffer();
            PrepareInterfaceTexture(list.Atlas ?? InterfaceAtlas.Empty);
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // The scene matters more than its interface. The owner reports this to the host.
            InterfaceUnavailable = true;
            return false;
        }
    }

    private void CreateInterfaceBuffer()
    {
        if (_interfaceQuads == null)
        {
            _interfaceQuads = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                Buffer((ulong)(_frames.Length * InterfaceSlotBytes)), D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            ObserveResource(_interfaceQuads, D3D12ResourceOwner.UserInterface);
        }
        void* mapped = null;
        var unread = new D3D12_RANGE();
        Check(_interfaceQuads->Map(0, &unread, &mapped), "Map interface quads");
        _interfaceMapped = (byte*)mapped;
    }

    private void PrepareInterfaceTexture(InterfaceAtlas atlas)
    {
        // The frame that is about to be recorded reuses the older of two contexts, so at most one other submission runs.
        var completed = ReadCompletedValue();
        if (_retiredInterfaceTexture is { } retired && _retirement.CanReuse(completed, retired.LastUse))
        {
            retired.Dispose();
            _retiredInterfaceTexture = null;
        }
        if (_interfaceTexture is { } current)
        {
            if (ReferenceEquals(current.Atlas, atlas))
            {
                if (current.Uploaded && _retirement.CanReuse(completed, current.UploadFence))
                    current.ReleaseStaging();
                return;
            }
            // Only the atlas of the last submission can still be in use. One that was never submitted goes at once.
            if (_retirement.CanReuse(completed, current.LastUse))
                current.Dispose();
            else if (_retiredInterfaceTexture is null)
                _retiredInterfaceTexture = current;
            else
                throw new InvalidOperationException("More than one interface atlas waits for the GPU.");
            _interfaceTexture = null;
        }
        _interfaceTexture = new(this, atlas);
    }

    private void DrawInterface(ID3D12GraphicsCommandList* commands, GpuTarget output)
    {
        var list = CurrentInterface!;
        var texture = _interfaceTexture!;
        var offset = _nextFrame * InterfaceSlotBytes;
        if (!ReferenceEquals(_interfaceWritten[_nextFrame], list))
        {
            MemoryMarshal.AsBytes(list.Instances).CopyTo(new Span<byte>(_interfaceMapped + offset, InterfaceSlotBytes));
            _interfaceWritten[_nextFrame] = list;
        }
        if (!texture.Uploaded)
            texture.RecordUpload(commands);

        ObserveUse(output.Buffer);
        ObserveUse(_interfaceQuads);
        ObserveUse(texture.Texture);
        BindFrameRaster(commands, output);
        var rtv = output.Rtv;
        commands->OMSetRenderTargets(1, &rtv, false, null);
        commands->SetPipelineState(_interfacePipeline);
        commands->SetGraphicsRootSignature(_interfaceRoot);
        var heap = texture.View;
        commands->SetDescriptorHeaps(1, &heap);
        var constants = new InterfaceFrameConstants(2f / output.Width, 2f / output.Height, 1f / texture.Atlas.Width, 1f / texture.Atlas.Height);
        commands->SetGraphicsRoot32BitConstants(0, (uint)(sizeof(InterfaceFrameConstants) / sizeof(uint)), &constants, 0);
        commands->SetGraphicsRootShaderResourceView(1, _interfaceQuads->GetGPUVirtualAddress() + (ulong)offset);
        commands->SetGraphicsRootDescriptorTable(2, heap->GetGPUDescriptorHandleForHeapStart());
        commands->DrawInstanced((uint)(6 * list.Count), 1, 0, 0);
        _recordedInterface = true;
    }

    internal GpuFrameSubmitResult TryRenderInterface(GpuTarget target) => TryRenderInterface(target, null, present: true);

    /// <summary>Encodes the kept scene image again and draws the current interface over it. Nothing of the scene is drawn.</summary>
    private GpuFrameSubmitResult TryRenderInterface(GpuTarget target, Readback? readback, bool present)
    {
        var completed = ReadCompletedValue();
        if (completed == ulong.MaxValue)
            throw new GpuNativeException("Read GPU retirement fence after device removal", RemovedReason);
        var context = _frames[_nextFrame];
        if (!_retirement.CanReuse(completed, context.Retirement))
            return GpuFrameSubmitResult.Busy;
        if (!HasPresentedSceneImage || _sceneColorTarget is not { } source || !source.IsCurrent(this, _depthGeneration) ||
            !target.IsCurrent(this, _depthGeneration) || readback is not null && !readback.Matches(this, target))
            return GpuFrameSubmitResult.Rejected;
        RepeatImageEffects();
        // Without its resources the image returns without an interface, so no outdated one stays in the window.
        var shape = new GpuPassShape(source.Width, source.Height, 0, Scene: false, Sky: false, Props: false, FollowOn: false,
            ShadowPassKind.Disabled, ShadowPassKind.Disabled, Readback: readback is not null, Present: present, SceneColor: true,
            OutputWidth: target.Width, OutputHeight: target.Height, ImageExposure: RecordsImageExposure, ImageGlow: RecordsImageGlow,
            UserInterface: PrepareInterface(), PresentedScene: true);
        if (GetPassPlan(shape) is not { } plan)
            return GpuFrameSubmitResult.Rejected;

        Check(context.Allocator->Reset(), "Reset allocator");
        Check(context.Commands->Reset(context.Allocator, null), "Reset command list");
        _recordedInterface = false;
        _resourceDiagnostics?.BeginRecording();
        foreach (var pass in plan.Passes.AsSpan())
        {
            _resourceDiagnostics?.BeginPass(pass.Id);
            if (pass.Id == GpuPassPlan.SceneOutput)
                DrawSceneOutput(context.Commands, source, target, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON);
            else if (pass.Id == GpuPassPlan.UserInterface)
                DrawInterface(context.Commands, target);
            else if (pass.Id == GpuPassPlan.Copy)
                readback!.Record(context.Commands, target.Buffer, _depth);
            else if (pass.Id == GpuPassPlan.Present && readback is null)
                RecordTransition(context.Commands, target.Buffer, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET,
                    D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PRESENT);
        }
        Check(context.Commands->Close(), "Close command list");

        var commands = (ID3D12CommandList*)context.Commands;
        var next = BeginQueueWork();
        _resourceDiagnostics?.BeginInterfaceDraw(next);
        _queue->ExecuteCommandLists(1, &commands);
        Check(SignalQueueWork(next), "Signal queue");
        _resourceDiagnostics?.Signal(next, draw: true);
        context.Retirement = next;
        _nextFrame = (_nextFrame + 1) % _frames.Length;
        PublishInterface(next);
        // An orbital capture describes the draws of a scene. This frame has none.
        target.CaptureRenderOwner = target.CaptureColorOwner = 0;
        target.CaptureRenderSequence = target.CaptureColorSequence = 0;
        target.CaptureRenderFence = target.CaptureColorFence = 0;
        return GpuFrameSubmitResult.Submitted;
    }

    // Only a submitted list has copied the atlas. An aborted recording starts again.
    private void PublishInterface(ulong fence)
    {
        if (!_recordedInterface)
            return;
        _interfaceTexture!.Submitted(fence);
        _recordedInterface = false;
    }

    private void CreateInterfacePipeline()
    {
        // The target is always the window, so every renderer of a session uses the same pipeline.
        if (TryAcquirePipeline(_session, _device, D3D12DeviceSession.AtlasPipelineSet.UserInterface,
            ref _interfaceRoot, ref _interfacePipeline))
            return;
        if (_interfaceRoot == null)
            _interfaceRoot = CreateInterfaceRoot();
        var vertexShader = LoadShader("Interface.vs.dxil");
        var pixelShader = LoadShader("Interface.ps.dxil");
        fixed (byte* vs = vertexShader, ps = pixelShader)
        {
            var description = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = _interfaceRoot,
                VS = new D3D12_SHADER_BYTECODE { pShaderBytecode = vs, BytecodeLength = (nuint)vertexShader.Length },
                PS = new D3D12_SHADER_BYTECODE { pShaderBytecode = ps, BytecodeLength = (nuint)pixelShader.Length },
                SampleMask = uint.MaxValue,
                RasterizerState = new D3D12_RASTERIZER_DESC
                {
                    FillMode = D3D12_FILL_MODE.D3D12_FILL_MODE_SOLID,
                    CullMode = D3D12_CULL_MODE.D3D12_CULL_MODE_NONE,
                    DepthClipEnable = true,
                },
                PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE.D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE,
                NumRenderTargets = 1,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            };
            description.RTVFormats[0] = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;
            description.BlendState.RenderTarget[0] = new D3D12_RENDER_TARGET_BLEND_DESC
            {
                BlendEnable = true,
                SrcBlend = D3D12_BLEND.D3D12_BLEND_ONE,
                DestBlend = D3D12_BLEND.D3D12_BLEND_INV_SRC_ALPHA,
                BlendOp = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                SrcBlendAlpha = D3D12_BLEND.D3D12_BLEND_ZERO,
                DestBlendAlpha = D3D12_BLEND.D3D12_BLEND_ONE,
                BlendOpAlpha = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                RenderTargetWriteMask = (byte)(D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_RED |
                    D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_GREEN | D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_BLUE),
            };
            ID3D12PipelineState* pipeline = null;
            var created = CreateGraphicsState(&description, &pipeline, "Interface.ps.dxil");
            if (created.Value < 0)
                Release(pipeline);
            Check(created, "Create interface pipeline");
            _interfacePipeline = pipeline;
        }
        _session?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.UserInterface,
            [(nint)_interfaceRoot, (nint)_interfacePipeline]);
    }

    private ID3D12RootSignature* CreateInterfaceRoot()
    {
        var range = new D3D12_DESCRIPTOR_RANGE
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV,
            NumDescriptors = 1,
            BaseShaderRegister = 1,
        };
        D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[3];
        parameters[0] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
            Constants = new() { Num32BitValues = (uint)(sizeof(InterfaceFrameConstants) / sizeof(uint)) },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_ALL,
        };
        parameters[1] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_VERTEX,
        };
        parameters[2] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &range },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        var sampler = new D3D12_STATIC_SAMPLER_DESC
        {
            Filter = D3D12_FILTER.D3D12_FILTER_MIN_MAG_LINEAR_MIP_POINT,
            AddressU = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressV = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressW = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_NEVER,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        var description = new D3D12_ROOT_SIGNATURE_DESC
        {
            NumParameters = 3,
            pParameters = parameters,
            NumStaticSamplers = 1,
            pStaticSamplers = &sampler,
        };
        ID3DBlob* blob = null;
        ID3DBlob* error = null;
        try
        {
            Check(SerializeRootSignature(&description, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1,
                &blob, &error), "Serialize interface root");
            ID3D12RootSignature* root = null;
            var result = _device->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(),
                __uuidof<ID3D12RootSignature>(), (void**)&root);
            if (result.Value < 0)
                Release(root);
            Check(result, "Create interface root");
            return root;
        }
        finally
        {
            Release(error);
            Release(blob);
        }
    }

    private void ReleaseInterface()
    {
        _interfaceTexture?.Dispose();
        _retiredInterfaceTexture?.Dispose();
        _interfaceTexture = _retiredInterfaceTexture = null;
        if (_interfaceMapped != null) _interfaceQuads->Unmap(0, null);
        ReleaseObservedResource(_interfaceQuads);
        Release(_interfacePipeline);
        Release(_interfaceRoot);
        _interfaceQuads = null;
        _interfaceMapped = null;
        _interfacePipeline = null;
        _interfaceRoot = null;
        Array.Clear(_interfaceWritten);
    }

    /// <summary>An atlas on the GPU with its own view, so that it can retire as a whole.</summary>
    private sealed class InterfaceTexture : IDisposable
    {
        private readonly GpuDevice _owner;
        private readonly D3D12_PLACED_SUBRESOURCE_FOOTPRINT _footprint;
        private ID3D12Resource* _texture;
        private ID3D12Resource* _staging;
        private ID3D12DescriptorHeap* _view;

        internal InterfaceTexture(GpuDevice owner, InterfaceAtlas atlas)
        {
            (_owner, Atlas) = (owner, atlas);
            var device = owner._device;
            try
            {
                var description = Texture(atlas.Width, atlas.Height, DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_NONE);
                _texture = CreateResource(device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, description,
                    D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
                owner.ObserveResource(_texture, D3D12ResourceOwner.UserInterface);
                D3D12_PLACED_SUBRESOURCE_FOOTPRINT footprint;
                ulong bytes;
                device->GetCopyableFootprints(&description, 0, 1, 0, &footprint, null, null, &bytes);
                _footprint = footprint;
                _staging = CreateResource(device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD, Buffer(bytes),
                    D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
                owner.ObserveResource(_staging, D3D12ResourceOwner.UserInterface);
                Write();
                var heapDescription = new D3D12_DESCRIPTOR_HEAP_DESC
                {
                    Type = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,
                    NumDescriptors = 1,
                    Flags = D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,
                };
                ID3D12DescriptorHeap* heap = null;
                Check(device->CreateDescriptorHeap(&heapDescription, __uuidof<ID3D12DescriptorHeap>(), (void**)&heap),
                    "Create interface descriptor heap");
                _view = heap;
                device->CreateShaderResourceView(_texture, null, heap->GetCPUDescriptorHandleForHeapStart());
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal InterfaceAtlas Atlas { get; }
        internal ID3D12Resource* Texture => _texture;
        internal ID3D12DescriptorHeap* View => _view;
        internal bool Uploaded { get; private set; }
        internal ulong UploadFence { get; private set; }
        internal ulong LastUse { get; private set; }

        private void Write()
        {
            void* mapped = null;
            var unread = new D3D12_RANGE();
            Check(_staging->Map(0, &unread, &mapped), "Map interface atlas");
            var rowBytes = Atlas.Width * InterfaceAtlas.BytesPerTexel;
            for (var row = 0; row < Atlas.Height; row++)
                Atlas.Texels.Slice(row * rowBytes, rowBytes).CopyTo(
                    new Span<byte>((byte*)mapped + _footprint.Offset + (long)row * _footprint.Footprint.RowPitch, rowBytes));
            _staging->Unmap(0, null);
        }

        internal void RecordUpload(ID3D12GraphicsCommandList* commands)
        {
            _owner.ObserveUse(_staging);
            var source = new D3D12_TEXTURE_COPY_LOCATION
            {
                pResource = _staging,
                Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT,
            };
            source.PlacedFootprint = _footprint;
            var destination = new D3D12_TEXTURE_COPY_LOCATION
            {
                pResource = _texture,
                Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
            };
            commands->CopyTextureRegion(&destination, 0, 0, 0, &source, null);
            _owner.RecordTransition(commands, _texture, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        }

        internal void Submitted(ulong fence)
        {
            if (!Uploaded)
                (Uploaded, UploadFence) = (true, fence);
            LastUse = fence;
        }

        internal void ReleaseStaging()
        {
            _owner.ReleaseObservedResource(_staging);
            _staging = null;
        }

        public void Dispose()
        {
            ReleaseStaging();
            _owner.ReleaseObservedResource(_texture);
            Release(_view);
            _texture = null;
            _view = null;
        }
    }
}
