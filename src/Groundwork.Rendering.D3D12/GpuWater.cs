using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    private enum WaterView : byte { None, Surface, Underwater }

    private const int WaterConstantStride = 1280;
    private const DXGI_FORMAT OpticalSceneFormat = DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT;
    private readonly record struct WaterDrawConstants(float FogAmount, float NearPlane, int Width, int Height);
    private ID3D12RootSignature* _waterRoot;
    private ID3D12PipelineState* _waterPipeline;
    private ID3D12PipelineState* _waterOpticalPipeline;
    private ID3D12PipelineState* _simpleWaterPipeline;
    private ID3D12PipelineState* _simpleWaterOpticalPipeline;
    private ID3D12PipelineState* _waterDepthPipeline;
    private ID3D12PipelineState* _waterCopyPipeline;
    private ID3D12PipelineState* _underwaterPipeline;
    private ID3D12Resource* _waterConstants;
    private byte* _waterMapped;
    private bool _waterUnavailable;
    // The sea and the lakes of the recorded frame, each with constants of its own.
    private const int WaterSurfaces = 1 + RenderLakes.Maximum;
    private readonly (int Slot, TerraFX.Interop.Windows.RECT Area)[] _waterDraws = new (int, TerraFX.Interop.Windows.RECT)[WaterSurfaces];
    private int _waterDrawCount;

    // The block behind the constants of all frames stays zero.
    private ulong WaterZeros => _waterConstants->GetGPUVirtualAddress() + (ulong)(_frames.Length * WaterSurfaces * WaterConstantStride);

    // The first frame with water creates what it needs, and the other kind of sea follows with its first frame. Frames
    // without water never reach this.
    private WaterView PrepareWater(in RenderFrame frame)
    {
        if (_waterUnavailable || !UsesSceneColor || frame.Scene is not { Water: { } water })
            return WaterView.None;
        try
        {
            if (_waterMapped == null)
            {
                PrepareWaterPipelines();
                _waterConstants = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                    Buffer((ulong)((_frames.Length * WaterSurfaces + 1) * WaterConstantStride)), D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
                ObserveResource(_waterConstants, D3D12ResourceOwner.SceneColor);
                void* mapped = null;
                var unread = new D3D12_RANGE();
                Check(_waterConstants->Map(0, &unread, &mapped), "Map water constants");
                _waterMapped = (byte*)mapped;
            }
            var shader = water.Simple ? "WaterSimple.ps.dxil" : "Water.ps.dxil";
            ref var pipeline = ref WaterPipeline(water.Simple, optical: false);
            if (pipeline == null)
                pipeline = ShareWaterPipeline(water.Simple ? D3D12DeviceSession.AtlasPipelineSet.SimpleWaterColor
                    : D3D12DeviceSession.AtlasPipelineSet.WaterColor, shader, SceneColorFormat);
            // Clouds in front of terrain keep the world in a target of their own until the composite.
            if (_recordingVolumeForeground)
            {
                ref var opticalPipeline = ref WaterPipeline(water.Simple, optical: true);
                if (opticalPipeline == null)
                    opticalPipeline = ShareWaterPipeline(water.Simple ? D3D12DeviceSession.AtlasPipelineSet.SimpleWaterOptical
                        : D3D12DeviceSession.AtlasPipelineSet.WaterOptical, shader, OpticalSceneFormat);
            }
            if (_recordingVolumeForeground && _waterCopyPipeline == null)
                _waterCopyPipeline = CreateWaterPipeline("WaterCopy.ps.dxil", SceneColorFormat, blends: false);
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // The frame stays without water, and later frames do not try again.
            _waterUnavailable = true;
            // Once the constants are mapped, earlier frames can still use everything on the GPU. The device then releases it.
            if (_waterMapped == null)
                ReleaseWater();
            return WaterView.None;
        }
        return water.Eye.LengthSquared >= water.RadiusMeters * water.RadiusMeters && WaterSurface.FindFlooded(water) < 0
            ? WaterView.Surface : WaterView.Underwater;
    }

    // A failure leaves what exists to the caller.
    private void PrepareWaterPipelines()
    {
        Span<nint> objects = stackalloc nint[3];
        if (_session?.TryAcquireAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.Water, objects) == true)
        {
            _waterRoot = (ID3D12RootSignature*)objects[0];
            _waterDepthPipeline = (ID3D12PipelineState*)objects[1];
            _underwaterPipeline = (ID3D12PipelineState*)objects[2];
            return;
        }
        _waterRoot = CreateWaterRoot();
        _waterDepthPipeline = CreateWaterPipeline("WaterDepth.ps.dxil", DXGI_FORMAT.DXGI_FORMAT_UNKNOWN);
        _underwaterPipeline = CreateWaterPipeline("Underwater.ps.dxil", SceneColorFormat);
        _session?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.Water,
            [(nint)_waterRoot, (nint)_waterDepthPipeline, (nint)_underwaterPipeline]);
    }

    private ID3D12PipelineState* ShareWaterPipeline(D3D12DeviceSession.AtlasPipelineSet set, string shader, DXGI_FORMAT format)
    {
        var pipeline = AcquirePipeline(_session, _device, set);
        if (pipeline != null)
            return pipeline;
        pipeline = CreateWaterPipeline(shader, format);
        _session?.RetainAtlasPipelines(_device, set, [(nint)pipeline]);
        return pipeline;
    }

    private ref ID3D12PipelineState* WaterPipeline(bool simple, bool optical)
    {
        if (simple)
            return ref optical ? ref _simpleWaterOpticalPipeline : ref _simpleWaterPipeline;
        return ref optical ? ref _waterOpticalPipeline : ref _waterPipeline;
    }

    // Once for each frame, before the first water pass.
    private void WriteWaterConstants(GpuTarget target, in RenderScene scene)
    {
        var water = scene.Water!.Value;
        _waterDrawCount = 0;
        WriteWaterCloudShadow(scene);
        WriteWaterLamps(scene);
        // A camera in a lake sees the water of this lake alone.
        if (WaterSurface.FindFlooded(water) is >= 0 and var flooded)
        {
            Add(Lake(flooded, scene), (0, 0, target.Width, target.Height));
            return;
        }
        Add(WaterSurface.Prepare(water, scene.View, scene.VerticalFieldOfView, target.Width, target.Height,
            scene.NearPlane, scene.FarPlane, scene.Sunlight, scene.Fog), (0, 0, target.Width, target.Height));
        // Below the sea there is no lake in view.
        if (water.Lakes is not { } lakes || water.Eye.LengthSquared < water.RadiusMeters * water.RadiusMeters)
            return;
        for (var index = 0; index < lakes.Count; index++)
        {
            var lake = Lake(index, scene);
            if (WaterSurface.TryCover(lake, target.Width, target.Height, out var pixels))
                Add(lake, pixels);
        }

        WaterConstants Lake(int index, in RenderScene from) => WaterSurface.PrepareLake(from.Water!.Value, index, from.View,
            from.VerticalFieldOfView, target.Width, target.Height, from.NearPlane, from.FarPlane, from.Sunlight, from.Fog);

        void Add(in WaterConstants constants, (int Left, int Top, int Right, int Bottom) pixels)
        {
            var slot = _nextFrame * WaterSurfaces + _waterDrawCount;
            MemoryMarshal.Write(new Span<byte>(_waterMapped + slot * WaterConstantStride, WaterConstantStride), in constants);
            _waterDraws[_waterDrawCount++] = (slot, new() { left = pixels.Left, top = pixels.Top, right = pixels.Right, bottom = pixels.Bottom });
        }
    }

    private void DrawWater(ID3D12GraphicsCommandList* commands, GpuTarget target, D3D12_CPU_DESCRIPTOR_HANDLE rtv, bool simple, bool optical, float near)
    {
        ObserveUse(target.Buffer);
        if (optical) ObserveUse(_opticalColor);
        // The composite adds the fog of the optical target later.
        DrawWaterColor(commands, target, rtv, !_recordingMirror ? WaterPipeline(simple, optical) : optical ? _mirrorWaterOpticalPipeline : _mirrorWaterPipeline,
            optical ? 0 : 1, near);
    }

    private void DrawUnderwater(ID3D12GraphicsCommandList* commands, GpuTarget target)
    {
        ObserveUse(target.Buffer);
        DrawWaterColor(commands, target, target.Rtv, _underwaterPipeline, 0, 0);
    }

    // One triangle for each surface, limited to the pixels that it can cover. They never overlap in space.
    private void DrawWaterSurfaces(ID3D12GraphicsCommandList* commands, GpuTarget target)
    {
        for (var index = 0; index < _waterDrawCount; index++)
        {
            var (slot, area) = _waterDraws[index];
            commands->SetGraphicsRootConstantBufferView(0, _waterConstants->GetGPUVirtualAddress() + (ulong)(slot * WaterConstantStride));
            commands->RSSetScissorRects(1, &area);
            commands->DrawInstanced(3, 1, 0, 0);
        }
        if (_waterDrawCount == 1)
            return;
        TerraFX.Interop.Windows.RECT all = new() { right = target.Width, bottom = target.Height };
        commands->RSSetScissorRects(1, &all);
    }

    private void DrawWaterColor(ID3D12GraphicsCommandList* commands, GpuTarget target, D3D12_CPU_DESCRIPTOR_HANDLE rtv,
        ID3D12PipelineState* pipeline, float fog, float near)
    {
        ObserveUse(_depth);
        BindFrameRaster(commands, target);
        BindTemporalOffset(commands, target);
        commands->OMSetRenderTargets(1, &rtv, false, null);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        var heap = _sceneColorSrv;
        commands->SetDescriptorHeaps(1, &heap);
        BindWater(commands, pipeline);
        var constants = new WaterDrawConstants(fog, near, target.Width, target.Height);
        commands->SetGraphicsRoot32BitConstants(1, (uint)(sizeof(WaterDrawConstants) / sizeof(uint)), &constants, 0);
        var increment = _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        var depth = heap->GetGPUDescriptorHandleForHeapStart();
        depth.ptr += increment;
        commands->SetGraphicsRootDescriptorTable(2, depth);
        if (_recordingMirror)
        {
            ObserveUse(_mirrorDepth);
            ObserveUse(_mirrorColor);
            depth.ptr += (WaterMirror - 1) * increment;
            commands->SetGraphicsRootDescriptorTable(7, depth);
        }
        BindWaterCloudShadow(commands, 3);
        BindWaterLamps(commands, 5);
        DrawWaterSurfaces(commands, target);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);
    }

    private void DrawWaterDepth(ID3D12GraphicsCommandList* commands, GpuTarget target)
    {
        ObserveUse(_depth);
        BindFrameRaster(commands, target);
        BindTemporalOffset(commands, target);
        var dsv = _depthHeap->GetCPUDescriptorHandleForHeapStart();
        commands->OMSetRenderTargets(0, null, false, &dsv);
        BindWater(commands, _waterDepthPipeline);
        DrawWaterSurfaces(commands, target);
    }

    // The composite keeps the replayed world where it has no proof, mostly far away. The finished water goes there as it is, with
    // the fog that the optical world leaves out, instead of a second search for the waves.
    private void CopyForegroundWater(ID3D12GraphicsCommandList* commands, GpuTarget target)
    {
        ObserveUse(target.Buffer);
        ObserveUse(_opticalColor);
        ObserveUse(_depth);
        commands->OMSetRenderTargets(0, null, false, null);
        RecordTransition(commands, _opticalColor, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        var rtv = target.Rtv;
        BindFrameRaster(commands, target);
        commands->OMSetRenderTargets(1, &rtv, false, null);
        // The composite reads the same two textures.
        var heap = _shadowSrv;
        commands->SetDescriptorHeaps(1, &heap);
        BindWater(commands, _waterCopyPipeline);
        commands->SetGraphicsRootConstantBufferView(0, _waterConstants->GetGPUVirtualAddress() + (ulong)(_waterDraws[0].Slot * WaterConstantStride));
        var scene = heap->GetGPUDescriptorHandleForHeapStart();
        scene.ptr += OpticalFirstDescriptor * _device->GetDescriptorHandleIncrementSize(
            D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        commands->SetGraphicsRootDescriptorTable(2, scene);
        // The copy reads no shadow of clouds and lamps and no reflection, but the tables of the water before it belong to another heap.
        commands->SetGraphicsRootDescriptorTable(4, scene);
        commands->SetGraphicsRootDescriptorTable(6, scene);
        if (_recordingMirror) commands->SetGraphicsRootDescriptorTable(7, scene);
        commands->DrawInstanced(3, 1, 0, 0);
        commands->OMSetRenderTargets(0, null, false, null);
        RecordTransition(commands, _opticalColor, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);
    }

    private void BindWater(ID3D12GraphicsCommandList* commands, ID3D12PipelineState* pipeline)
    {
        ObserveUse(_waterConstants);
        commands->SetPipelineState(pipeline);
        commands->SetGraphicsRootSignature(_waterRoot);
    }

    // Without a color format, the pipeline writes the depth of the surface.
    private ID3D12PipelineState* CreateWaterPipeline(string shader, DXGI_FORMAT color, bool blends = true)
    {
        var writesDepth = color == DXGI_FORMAT.DXGI_FORMAT_UNKNOWN;
        var vertexShader = LoadShader("Water.vs.dxil");
        var pixelShader = LoadShader(shader);
        fixed (byte* vs = vertexShader, ps = pixelShader)
        {
            var description = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = _waterRoot,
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
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            };
            if (writesDepth)
            {
                description.DSVFormat = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT;
                description.DepthStencilState = new D3D12_DEPTH_STENCIL_DESC
                {
                    DepthEnable = true,
                    DepthWriteMask = D3D12_DEPTH_WRITE_MASK.D3D12_DEPTH_WRITE_MASK_ALL,
                    DepthFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_LESS,
                };
            }
            else
            {
                description.NumRenderTargets = 1;
                description.RTVFormats[0] = color;
                // The optical target has no marks of point sources. Its alpha marks the water for the copy.
                var marks = blends && color == OpticalSceneFormat;
                // The second output of the shader is the part of the scene that stays, for each color.
                description.BlendState.RenderTarget[0] = new D3D12_RENDER_TARGET_BLEND_DESC
                {
                    BlendEnable = blends,
                    SrcBlend = D3D12_BLEND.D3D12_BLEND_ONE,
                    DestBlend = D3D12_BLEND.D3D12_BLEND_SRC1_COLOR,
                    BlendOp = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                    SrcBlendAlpha = marks ? D3D12_BLEND.D3D12_BLEND_ONE : D3D12_BLEND.D3D12_BLEND_ZERO,
                    DestBlendAlpha = marks ? D3D12_BLEND.D3D12_BLEND_ZERO : D3D12_BLEND.D3D12_BLEND_ONE,
                    BlendOpAlpha = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                    // Scene color alpha carries the point source mark of the sky.
                    RenderTargetWriteMask = marks || !blends ? (byte)D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_ALL :
                        (byte)(D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_RED |
                        D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_GREEN | D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_BLUE),
                };
            }
            ID3D12PipelineState* pipeline = null;
            var created = CreateGraphicsState(&description, &pipeline, shader);
            if (created.Value < 0)
                Release(pipeline);
            Check(created, "Create water pipeline");
            return pipeline;
        }
    }

    private ID3D12RootSignature* CreateWaterRoot()
    {
        var range = new D3D12_DESCRIPTOR_RANGE
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV,
            // The depth of the scene, or for the copy the optical color and the depth.
            NumDescriptors = 2,
        };
        D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[8];
        parameters[0] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        parameters[1] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
            Constants = new() { ShaderRegister = 1, Num32BitValues = (uint)(sizeof(WaterDrawConstants) / sizeof(uint)) },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        parameters[2] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &range },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        var cloudShadow = new D3D12_DESCRIPTOR_RANGE
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = 1, RegisterSpace = 2,
        };
        parameters[3] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV, Descriptor = new() { ShaderRegister = 3 },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        parameters[4] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &cloudShadow },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        var lampShadows = new D3D12_DESCRIPTOR_RANGE
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = 1, BaseShaderRegister = 3, RegisterSpace = 2,
        };
        parameters[5] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV, Descriptor = new() { ShaderRegister = 2, RegisterSpace = 2 },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        parameters[6] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &lampShadows },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        var mirror = new D3D12_DESCRIPTOR_RANGE
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = 2, BaseShaderRegister = 2,
        };
        parameters[7] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &mirror },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        var sampler = new D3D12_STATIC_SAMPLER_DESC
        {
            Filter = D3D12_FILTER.D3D12_FILTER_MIN_MAG_MIP_LINEAR,
            AddressU = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressV = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressW = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_NEVER,
            MaxLOD = MirrorLevels,
            ShaderRegister = 1,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        var description = new D3D12_ROOT_SIGNATURE_DESC
        {
            NumParameters = 8, pParameters = parameters, NumStaticSamplers = 1, pStaticSamplers = &sampler,
        };
        ID3DBlob* blob = null;
        ID3DBlob* error = null;
        try
        {
            Check(SerializeRootSignature(&description, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1,
                &blob, &error), "Serialize water root");
            ID3D12RootSignature* root = null;
            var result = _device->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(),
                __uuidof<ID3D12RootSignature>(), (void**)&root);
            if (result.Value < 0)
                Release(root);
            Check(result, "Create water root");
            return root;
        }
        finally
        {
            Release(error);
            Release(blob);
        }
    }

    private void ReleaseWater()
    {
        if (_waterMapped != null) _waterConstants->Unmap(0, null);
        ReleaseObservedResource(_waterConstants);
        Release(_underwaterPipeline);
        Release(_waterDepthPipeline);
        Release(_waterCopyPipeline);
        Release(_simpleWaterOpticalPipeline);
        Release(_simpleWaterPipeline);
        Release(_waterOpticalPipeline);
        Release(_waterPipeline);
        Release(_waterRoot);
        _waterConstants = null;
        _waterMapped = null;
        _underwaterPipeline = _waterCopyPipeline = _waterDepthPipeline = _waterOpticalPipeline = _waterPipeline = null;
        _simpleWaterOpticalPipeline = _simpleWaterPipeline = null;
        _waterRoot = null;
    }
}
