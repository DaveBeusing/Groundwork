using System.Numerics;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

/// <summary>The opaque scene, as levels of nearest depth and of color. Water and wet ground that reflect the scene read both.
/// SceneReflection explains the steps. Other frames never reach this.</summary>
internal sealed unsafe partial class GpuDevice
{
    private const int MirrorLevels = SceneReflectionImage.ColorLevels;
    private const DXGI_FORMAT MirrorDepthFormat = DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT;
    // Depth and color of the scene, once for each target that can hold it, and the levels to write.
    private const uint MirrorSceneViews = 0, MirrorOpticalViews = 2, MirrorDepthWrites = 4, MirrorColorWrites = MirrorDepthWrites + MirrorLevels,
        // Wet ground writes its marks and then reads the depth, both finished textures and the marks.
        MirrorMarkWrite = MirrorColorWrites + MirrorLevels, MirrorGroundViews = MirrorMarkWrite + 1, MirrorViews = MirrorGroundViews + 4;
    // Behind the views of water in the heap of the scene color: both finished textures.
    private const int WaterMirror = 4;
    private const D3D12_RESOURCE_STATES MirrorIdle = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
    private ID3D12RootSignature* _mirrorRoot;
    private ID3D12PipelineState* _mirrorDepthPipeline;
    private ID3D12PipelineState* _mirrorColorPipeline;
    private ID3D12PipelineState* _mirrorWaterPipeline;
    private ID3D12PipelineState* _mirrorWaterOpticalPipeline;
    private ID3D12RootSignature* _groundMirrorRoot;
    private ID3D12PipelineState* _mirrorMarkPipeline;
    private ID3D12PipelineState* _groundMirrorPipeline;
    private ID3D12PipelineState* _groundMirrorOpticalPipeline;
    private ID3D12DescriptorHeap* _mirrorHeap;
    private ID3D12Resource* _mirrorDepth;
    private ID3D12Resource* _mirrorColor;
    private ID3D12Resource* _mirrorMarks;
    private ID3D12Resource* _mirrorOptical;
    private bool _mirrorUnavailable;
    private bool _recordingMirror;
    private bool _recordingGroundMirror;
    internal Func<int>? MirrorFailureForTests { get; set; }

    // Layout of the constants in SceneReflection.hlsl. Without fog in the image its strength is zero.
    private readonly record struct MirrorConstants(int Width, int Height, float DepthOffset, float DepthScale, Vector3 Sky, float FogOpacity,
        float FogStart, float FogScale);

    // Layout of the constants in GroundReflection.hlsl.
    private readonly record struct GroundMirrorConstants(float EdgeX, float EdgeY, float DepthOffset, float DepthScale, Vector3 Up, float Near,
        Vector3 Sky, float SceneFog, Vector3 Fog, float TargetFog, int Width, int Height, float FogOpacity, float FogStart, float FogScale);

    // The first frame with reflections creates everything, and a new extent new textures. After a failure water and ground keep the computed sky.
    private void PrepareMirror(GpuTarget target, in RenderFrame frame, WaterView water, bool followed)
    {
        _recordingMirror = _recordingGroundMirror = false;
        var onWater = water == WaterView.Surface && frame.Scene is { Water: { Reflections: true, Simple: false } };
        // Without sunlight wet ground reflects nothing. A second scene would reflect another sky.
        var onGround = UsesSceneColor && !followed && water != WaterView.Underwater &&
            frame.Scene is { Sunlight: not null, Rain: { GroundReflections: true, GroundWet: > 0 } };
        if (_mirrorUnavailable || !onWater && !onGround)
            return;
        try
        {
            Check(MirrorFailureForTests?.Invoke() ?? 0, "Prepare reflections");
            if (_mirrorColorPipeline == null)
                PrepareMirrorPipelines();
            if (onWater && _mirrorWaterPipeline == null)
                _mirrorWaterPipeline = ShareWaterPipeline(D3D12DeviceSession.AtlasPipelineSet.MirrorWaterColor, "WaterMirror.ps.dxil", SceneColorFormat);
            if (onWater && _recordingVolumeForeground && _mirrorWaterOpticalPipeline == null)
                _mirrorWaterOpticalPipeline = ShareWaterPipeline(D3D12DeviceSession.AtlasPipelineSet.MirrorWaterOptical, "WaterMirror.ps.dxil", OpticalSceneFormat);
            if (onGround && _groundMirrorPipeline == null)
                PrepareGroundMirrorPipelines();
            if (onGround && _recordingVolumeForeground && _groundMirrorOpticalPipeline == null)
            {
                _groundMirrorOpticalPipeline = AcquirePipeline(_session, _device, D3D12DeviceSession.AtlasPipelineSet.GroundMirrorOptical);
                if (_groundMirrorOpticalPipeline == null)
                {
                    _groundMirrorOpticalPipeline = CreateGroundMirrorPipeline(OpticalSceneFormat);
                    _session?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.GroundMirrorOptical, [(nint)_groundMirrorOpticalPipeline]);
                }
            }
            if (_mirrorHeap == null)
                _mirrorHeap = CreateImageHeap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV, MirrorViews,
                    D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE);
            if (_mirrorColor == null)
                CreateMirrorTextures(target);
            if (onGround && _mirrorMarks == null)
                CreateMirrorMarks();
            if (_recordingVolumeForeground && _mirrorOptical != _opticalColor)
            {
                WriteMirrorScene(_opticalColor, MirrorOpticalViews);
                _mirrorOptical = _opticalColor;
            }
            (_recordingMirror, _recordingGroundMirror) = (onWater, onGround);
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // Later frames do not try again. Earlier frames can still use what exists, so only the device releases it.
            _mirrorUnavailable = true;
        }
    }

    private void PrepareMirrorPipelines()
    {
        Span<nint> objects = stackalloc nint[3];
        if (_session?.TryAcquireAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.Mirror, objects) == true)
        {
            _mirrorRoot = (ID3D12RootSignature*)objects[0];
            _mirrorDepthPipeline = (ID3D12PipelineState*)objects[1];
            _mirrorColorPipeline = (ID3D12PipelineState*)objects[2];
            return;
        }
        _mirrorRoot = CreateMirrorRoot();
        _mirrorDepthPipeline = CreateCloudNoisePipeline("MirrorDepth.cs.dxil", _mirrorRoot);
        _mirrorColorPipeline = CreateCloudNoisePipeline("MirrorColor.cs.dxil", _mirrorRoot);
        _session?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.Mirror,
            [(nint)_mirrorRoot, (nint)_mirrorDepthPipeline, (nint)_mirrorColorPipeline]);
    }

    // The extent changes only with an idle queue, which releases the old textures together with the depth.
    private void CreateMirrorTextures(GpuTarget target)
    {
        var (width, height) = SceneReflectionImage.Extent(_depthWidth, _depthHeight, 0);
        _mirrorDepth = Create(MirrorDepthFormat, MirrorDepthWrites, 0);
        _mirrorColor = Create(SceneColorFormat, MirrorColorWrites, 1);
        WriteMirrorScene(target.Buffer, MirrorSceneViews);

        ID3D12Resource* Create(DXGI_FORMAT format, uint writes, int read)
        {
            var description = Texture(width, height, format, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS);
            description.MipLevels = MirrorLevels;
            var resource = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, description, MirrorIdle);
            ObserveResource(resource, D3D12ResourceOwner.SceneColor);
            _device->CreateShaderResourceView(resource, null, SceneColorDescriptor(WaterMirror + read));
            for (uint level = 0; level < MirrorLevels; level++)
            {
                var view = new D3D12_UNORDERED_ACCESS_VIEW_DESC { Format = format, ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D };
                view.Texture2D.MipSlice = level;
                _device->CreateUnorderedAccessView(resource, null, &view, ImageView(_mirrorHeap, writes + level));
            }
            return resource;
        }
    }

    // One value for each pixel: whether this is wet ground, how much of a puddle, and its share of the reflected sky.
    private void CreateMirrorMarks()
    {
        var resource = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, Texture(_depthWidth, _depthHeight,
            DXGI_FORMAT.DXGI_FORMAT_R16_FLOAT, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS), MirrorIdle);
        ObserveResource(resource, D3D12ResourceOwner.SceneColor);
        _mirrorMarks = resource;
        _device->CreateUnorderedAccessView(resource, null, null, ImageView(_mirrorHeap, MirrorMarkWrite));
        WriteMirrorDepth(MirrorGroundViews);
        _device->CreateShaderResourceView(_mirrorDepth, null, ImageView(_mirrorHeap, MirrorGroundViews + 1));
        _device->CreateShaderResourceView(_mirrorColor, null, ImageView(_mirrorHeap, MirrorGroundViews + 2));
        _device->CreateShaderResourceView(resource, null, ImageView(_mirrorHeap, MirrorGroundViews + 3));
    }

    private void WriteMirrorScene(ID3D12Resource* color, uint index)
    {
        WriteMirrorDepth(index);
        _device->CreateShaderResourceView(color, null, ImageView(_mirrorHeap, index + 1));
    }

    private void WriteMirrorDepth(uint index)
    {
        var depth = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
            Shader4ComponentMapping = 5768, // Identity component mapping.
        };
        depth.Texture2D.MipLevels = 1;
        _device->CreateShaderResourceView(_depth, &depth, ImageView(_mirrorHeap, index));
    }

    /// <param name="optical">The world lies in the optical target instead of the scene color target.</param>
    private void WriteMirror(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderScene scene, bool optical)
    {
        const D3D12_RESOURCE_STATES read = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE,
            write = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
        var color = optical ? _opticalColor : target.Buffer;
        ObserveUse(color);
        ObserveUse(_depth);
        ObserveUse(_mirrorDepth);
        ObserveUse(_mirrorColor);
        // The render target of the pass before must be unbound while this one reads it.
        commands->OMSetRenderTargets(0, null, false, null);
        RecordTransition(commands, color, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET, read);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE, read);
        RecordTransition(commands, _mirrorDepth, MirrorIdle, write);
        RecordTransition(commands, _mirrorColor, MirrorIdle, write);
        var heap = _mirrorHeap;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetComputeRootSignature(_mirrorRoot);
        var view = SceneReflection.Prepare(scene.VerticalFieldOfView, target.Width, target.Height, scene.NearPlane, scene.FarPlane);
        // The optical target gets its fog later.
        var (fogOpacity, fogStart, fogScale) = MirrorFog(optical ? null : scene.Fog);
        var constants = new MirrorConstants(target.Width, target.Height, view.DepthOffset, view.DepthScale,
            _recordingGroundMirror ? scene.Rain!.Value.Light : default, fogOpacity, fogStart, fogScale);
        commands->SetComputeRoot32BitConstants(0, (uint)(sizeof(MirrorConstants) / sizeof(uint)), &constants, 0);
        commands->SetComputeRootDescriptorTable(1, MirrorView(optical ? MirrorOpticalViews : MirrorSceneViews));
        var (width, height) = SceneReflectionImage.Extent(target.Width, target.Height, 0);
        // One group writes all levels of its square, and neither pass waits for the other one.
        const int group = SceneReflectionImage.Tile / 2;
        commands->SetPipelineState(_mirrorDepthPipeline);
        commands->SetComputeRootDescriptorTable(2, MirrorView(MirrorDepthWrites));
        commands->Dispatch((uint)(width / group), (uint)(height / group), 1);
        commands->SetPipelineState(_mirrorColorPipeline);
        commands->SetComputeRootDescriptorTable(2, MirrorView(MirrorColorWrites));
        commands->Dispatch((uint)(width / group), (uint)(height / group), 1);
        if (_recordingGroundMirror)
        {
            ObserveUse(_mirrorMarks);
            RecordTransition(commands, _mirrorMarks, MirrorIdle, write);
            commands->SetPipelineState(_mirrorMarkPipeline);
            commands->SetComputeRootDescriptorTable(2, MirrorView(MirrorMarkWrite));
            commands->Dispatch((uint)(target.Width + 7) / 8, (uint)(target.Height + 7) / 8, 1);
            RecordTransition(commands, _mirrorMarks, write, MirrorIdle);
        }
        RecordTransition(commands, _mirrorColor, write, MirrorIdle);
        RecordTransition(commands, _mirrorDepth, write, MirrorIdle);
        RecordTransition(commands, _depth, read, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);
        RecordTransition(commands, color, read, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
    }

    /// <summary>Puts the reflected scene on the wet ground, in the place of the sky that is there.</summary>
    /// <param name="optical">The world lies in the optical target, which gets its fog later.</param>
    /// <param name="keepsWorld">The scene color target holds the same world with its fog.</param>
    private void DrawGroundMirror(ID3D12GraphicsCommandList* commands, GpuTarget target, D3D12_CPU_DESCRIPTOR_HANDLE rtv, in RenderScene scene,
        bool optical, bool keepsWorld)
    {
        ObserveUse(target.Buffer);
        if (optical) ObserveUse(_opticalColor);
        ObserveUse(_depth);
        ObserveUse(_mirrorDepth);
        ObserveUse(_mirrorColor);
        ObserveUse(_mirrorMarks);
        BindFrameRaster(commands, target);
        BindTemporalOffset(commands, target);
        commands->OMSetRenderTargets(1, &rtv, false, null);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        var heap = _mirrorHeap;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetGraphicsRootSignature(_groundMirrorRoot);
        commands->SetGraphicsRootDescriptorTable(1, MirrorView(MirrorGroundViews));
        var rain = scene.Rain!.Value;
        var view = SceneReflection.Prepare(scene.VerticalFieldOfView, target.Width, target.Height, scene.NearPlane, scene.FarPlane);
        // The camera looks along its negative axis.
        var up = Vector3.TransformNormal(rain.Up, scene.View) * new Vector3(1, 1, -1);
        var (fogOpacity, fogStart, fogScale) = MirrorFog(scene.Fog);
        var fog = scene.Fog?.Color ?? default;
        Draw(optical ? _groundMirrorOpticalPipeline : _groundMirrorPipeline, targetFog: !optical);
        if (keepsWorld)
        {
            var world = target.Rtv;
            commands->OMSetRenderTargets(1, &world, false, null);
            Draw(_groundMirrorPipeline, targetFog: true);
        }
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);

        void Draw(ID3D12PipelineState* pipeline, bool targetFog)
        {
            var constants = new GroundMirrorConstants(view.RayX, view.RayY, view.DepthOffset, view.DepthScale, up, view.Near, rain.Light, optical ? 0 : 1,
                fog, targetFog ? 1 : 0, view.Width, view.Height, fogOpacity, fogStart, fogScale);
            commands->SetPipelineState(pipeline);
            commands->SetGraphicsRoot32BitConstants(0, (uint)(sizeof(GroundMirrorConstants) / sizeof(uint)), &constants, 0);
            commands->DrawInstanced(3, 1, 0, 0);
        }
    }

    private static (float Opacity, float Start, float Scale) MirrorFog(in RenderFog? fog) =>
        fog is { } value ? (value.MaxOpacity, value.StartDepthMeters, 1 / (value.EndDepthMeters - value.StartDepthMeters)) : default;

    private D3D12_GPU_DESCRIPTOR_HANDLE MirrorView(uint index)
    {
        var handle = _mirrorHeap->GetGPUDescriptorHandleForHeapStart();
        handle.ptr += index * _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        return handle;
    }

    private void PrepareGroundMirrorPipelines()
    {
        Span<nint> objects = stackalloc nint[3];
        if (_session?.TryAcquireAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.GroundMirror, objects) == true)
        {
            _groundMirrorRoot = (ID3D12RootSignature*)objects[0];
            _mirrorMarkPipeline = (ID3D12PipelineState*)objects[1];
            _groundMirrorPipeline = (ID3D12PipelineState*)objects[2];
            return;
        }
        _groundMirrorRoot = CreateGroundMirrorRoot();
        _mirrorMarkPipeline = CreateCloudNoisePipeline("MirrorMark.cs.dxil", _mirrorRoot);
        _groundMirrorPipeline = CreateGroundMirrorPipeline(SceneColorFormat);
        _session?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.GroundMirror,
            [(nint)_groundMirrorRoot, (nint)_mirrorMarkPipeline, (nint)_groundMirrorPipeline]);
    }

    private ID3D12PipelineState* CreateGroundMirrorPipeline(DXGI_FORMAT format)
    {
        const string shader = "GroundReflection.ps.dxil";
        var vertexShader = LoadShader("Water.vs.dxil");
        var pixelShader = LoadShader(shader);
        fixed (byte* vs = vertexShader, ps = pixelShader)
        {
            var description = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = _groundMirrorRoot,
                VS = new D3D12_SHADER_BYTECODE { pShaderBytecode = vs, BytecodeLength = (nuint)vertexShader.Length },
                PS = new D3D12_SHADER_BYTECODE { pShaderBytecode = ps, BytecodeLength = (nuint)pixelShader.Length },
                SampleMask = uint.MaxValue,
                RasterizerState = new D3D12_RASTERIZER_DESC
                {
                    FillMode = D3D12_FILL_MODE.D3D12_FILL_MODE_SOLID, CullMode = D3D12_CULL_MODE.D3D12_CULL_MODE_NONE, DepthClipEnable = true,
                },
                PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE.D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE,
                NumRenderTargets = 1,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            };
            description.RTVFormats[0] = format;
            // The difference to the sky can be negative. The alpha of an opaque pixel replaces the mark.
            description.BlendState.RenderTarget[0] = new D3D12_RENDER_TARGET_BLEND_DESC
            {
                BlendEnable = true,
                SrcBlend = D3D12_BLEND.D3D12_BLEND_ONE, DestBlend = D3D12_BLEND.D3D12_BLEND_ONE, BlendOp = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                SrcBlendAlpha = D3D12_BLEND.D3D12_BLEND_ONE, DestBlendAlpha = D3D12_BLEND.D3D12_BLEND_ZERO, BlendOpAlpha = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                RenderTargetWriteMask = (byte)D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_ALL,
            };
            ID3D12PipelineState* pipeline = null;
            var created = CreateGraphicsState(&description, &pipeline, shader);
            if (created.Value < 0)
                Release(pipeline);
            Check(created, "Create ground reflection pipeline");
            return pipeline;
        }
    }

    private ID3D12RootSignature* CreateGroundMirrorRoot()
    {
        var range = new D3D12_DESCRIPTOR_RANGE { RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = 4 };
        var parameters = stackalloc D3D12_ROOT_PARAMETER[2];
        parameters[0] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
            Constants = new() { Num32BitValues = (uint)(sizeof(GroundMirrorConstants) / sizeof(uint)) },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        parameters[1] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &range },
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
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        return CreateOpticalRoot(new D3D12_ROOT_SIGNATURE_DESC
        {
            NumParameters = 2, pParameters = parameters, NumStaticSamplers = 1, pStaticSamplers = &sampler,
        });
    }

    private ID3D12RootSignature* CreateMirrorRoot()
    {
        var ranges = stackalloc D3D12_DESCRIPTOR_RANGE[2];
        ranges[0] = new() { RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = 2 };
        ranges[1] = new() { RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_UAV, NumDescriptors = MirrorLevels };
        var parameters = stackalloc D3D12_ROOT_PARAMETER[3];
        parameters[0] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS, Constants = new() { Num32BitValues = (uint)(sizeof(MirrorConstants) / sizeof(uint)) },
        };
        for (var index = 0; index < 2; index++)
            parameters[index + 1] = new()
            {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
                DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = ranges + index },
            };
        // CreateOpticalRoot only serializes the description and creates the root.
        return CreateOpticalRoot(new D3D12_ROOT_SIGNATURE_DESC { NumParameters = 3, pParameters = parameters });
    }

    // The scene target leaves together with these. ReleaseOpticalTarget forgets its own, because a new one can get the same address.
    private void ReleaseMirrorTextures()
    {
        ReleaseObservedResource(_mirrorDepth);
        ReleaseObservedResource(_mirrorColor);
        ReleaseObservedResource(_mirrorMarks);
        _mirrorDepth = _mirrorColor = _mirrorMarks = null;
    }

    private void ReleaseMirror()
    {
        ReleaseMirrorTextures();
        Release(_mirrorHeap);
        Release(_groundMirrorOpticalPipeline);
        Release(_groundMirrorPipeline);
        Release(_mirrorMarkPipeline);
        Release(_groundMirrorRoot);
        Release(_mirrorWaterOpticalPipeline);
        Release(_mirrorWaterPipeline);
        Release(_mirrorColorPipeline);
        Release(_mirrorDepthPipeline);
        Release(_mirrorRoot);
        _mirrorHeap = null;
        _mirrorWaterOpticalPipeline = _mirrorWaterPipeline = _mirrorColorPipeline = _mirrorDepthPipeline = null;
        _groundMirrorOpticalPipeline = _groundMirrorPipeline = _mirrorMarkPipeline = null;
        _groundMirrorRoot = _mirrorRoot = null;
        _mirrorOptical = null;
    }
}
