using System.Numerics;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

// Light between near surfaces runs in the passes of ambient occlusion, with its own pipelines and target.
internal sealed unsafe partial class GpuDevice
{
    // Every table holds views that change only with their resource, and that only happens with an idle queue.
    private const uint NearLightDepthView = 0, NearLightSceneView = 1, NearLightOpticalView = 2, NearLightShadowViews = 3, NearLightFactorView = 5, NearLightViews = 6;
    private ID3D12RootSignature* _nearLightRoot;
    private ID3D12PipelineState* _nearLightPipeline;
    private ID3D12PipelineState* _nearLightApplyPipeline;
    private ID3D12PipelineState* _nearLightOpticalPipeline;
    private ID3D12DescriptorHeap* _nearLightSrv;
    private ID3D12DescriptorHeap* _nearLightRtv;
    private ID3D12Resource* _nearLight;
    private ID3D12Resource* _nearLightScene;
    private ID3D12Resource* _nearLightOptical;
    private ID3D12Resource* _nearLightNearMap;
    private ID3D12Resource* _nearLightFarMap;
    private bool _nearLightUnavailable;
    private bool _recordingNearLight;
    internal Func<int>? NearLightFailureForTests { get; set; }

    // The first frame with the effect creates everything, and a new extent a new target. Without it the frame keeps its ambient
    // occlusion, if it asks for that.
    private bool PrepareNearLight(GpuTarget target, in RenderFrame frame)
    {
        if (_nearLightUnavailable || !UsesSceneColor || frame.Scene is not { NearLight: { Strength: > 0 } })
            return false;
        try
        {
            Check(NearLightFailureForTests?.Invoke() ?? 0, "Prepare near light");
            if (_nearLightApplyPipeline == null)
                PrepareNearLightPipelines();
            if (_recordingVolumeForeground && _nearLightOpticalPipeline == null)
                _nearLightOpticalPipeline = AcquirePipeline(_session, _device, D3D12DeviceSession.AtlasPipelineSet.NearLightOptical);
            if (_recordingVolumeForeground && _nearLightOpticalPipeline == null)
            {
                _nearLightOpticalPipeline = CreateOcclusionPipeline(_nearLightRoot, "NearLightApply.ps.dxil", OpticalSceneFormat, multiplies: true);
                _session?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.NearLightOptical,
                    [(nint)_nearLightOpticalPipeline]);
            }
            if (_nearLight == null)
                CreateNearLightTarget();
            WriteNearLightView(target.Buffer, ref _nearLightScene, NearLightSceneView, SceneColorFormat);
            if (_recordingVolumeForeground)
                WriteNearLightView(_opticalColor, ref _nearLightOptical, NearLightOpticalView, OpticalSceneFormat);
            WriteNearLightView(_nearShadow, ref _nearLightNearMap, NearLightShadowViews, DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT);
            WriteNearLightView(_farShadow, ref _nearLightFarMap, NearLightShadowViews + 1, DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT);
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // Later frames do not try again. Earlier frames can still use what exists, so only the device releases it.
            _nearLightUnavailable = true;
            return false;
        }
    }

    private void PrepareNearLightPipelines()
    {
        Span<nint> objects = stackalloc nint[3];
        if (_session?.TryAcquireAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.NearLight, objects) == true)
        {
            _nearLightRoot = (ID3D12RootSignature*)objects[0];
            _nearLightPipeline = (ID3D12PipelineState*)objects[1];
            _nearLightApplyPipeline = (ID3D12PipelineState*)objects[2];
            return;
        }
        _nearLightRoot = CreateNearLightRoot();
        _nearLightPipeline = CreateOcclusionPipeline(_nearLightRoot, "NearLight.ps.dxil", SceneColorFormat, multiplies: false);
        _nearLightApplyPipeline = CreateOcclusionPipeline(_nearLightRoot, "NearLightApply.ps.dxil", SceneColorFormat, multiplies: true);
        _session?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.NearLight,
            [(nint)_nearLightRoot, (nint)_nearLightPipeline, (nint)_nearLightApplyPipeline]);
    }

    private void CreateNearLightTarget()
    {
        if (_nearLightRtv == null)
            _nearLightRtv = CreateHeap(_device, D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
        if (_nearLightSrv == null)
        {
            var description = new D3D12_DESCRIPTOR_HEAP_DESC
            {
                Type = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,
                NumDescriptors = NearLightViews,
                Flags = D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,
            };
            ID3D12DescriptorHeap* heap = null;
            Check(_device->CreateDescriptorHeap(&description, __uuidof<ID3D12DescriptorHeap>(), (void**)&heap), "Create near light descriptor heap");
            _nearLightSrv = heap;
            // Reading a view without a resource gives zero. Nothing reads the shadow maps while they do not exist.
            for (uint index = 0; index < NearLightViews; index++)
                WriteNearLightView(null, index, DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT);
        }
        // The pass writes every pixel, so the clear value is never used.
        var (width, height) = AmbientOcclusion.Reduced(_depthWidth, _depthHeight);
        var clear = new D3D12_CLEAR_VALUE { Format = SceneColorFormat };
        _nearLight = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT,
            Texture(width, height, SceneColorFormat, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET),
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, &clear);
        ObserveResource(_nearLight, D3D12ResourceOwner.SceneColor);
        _device->CreateRenderTargetView(_nearLight, null, _nearLightRtv->GetCPUDescriptorHandleForHeapStart());
        WriteNearLightView(_depth, NearLightDepthView, DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT);
        WriteNearLightView(_nearLight, NearLightFactorView, SceneColorFormat);
    }

    private void WriteNearLightView(ID3D12Resource* resource, ref ID3D12Resource* written, uint index, DXGI_FORMAT format)
    {
        if (resource == written || resource == null)
            return;
        WriteNearLightView(resource, index, format);
        written = resource;
    }

    private void WriteNearLightView(ID3D12Resource* resource, uint index, DXGI_FORMAT format)
    {
        var description = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = format,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
            Shader4ComponentMapping = 5768, // Identity component mapping.
        };
        description.Texture2D.MipLevels = 1;
        var handle = _nearLightSrv->GetCPUDescriptorHandleForHeapStart();
        handle.ptr += index * _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        _device->CreateShaderResourceView(resource, &description, handle);
    }

    /// <param name="optical">The world lies in the optical target instead of the scene color target.</param>
    private void DrawNearLight(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderScene scene, bool optical)
    {
        var color = optical ? _opticalColor : target.Buffer;
        ObserveUse(_nearLight);
        ObserveUse(color);
        if (_recordedShadows.Near.W != 0) ObserveUse(_nearShadow);
        if (_recordedShadows.Far.W != 0) ObserveUse(_farShadow);
        // The render target of the pass before must be unbound while this one reads it.
        commands->OMSetRenderTargets(0, null, false, null);
        RecordTransition(commands, color, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        RecordTransition(commands, _nearLight, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
        DrawNearLight(commands, target, _nearLightRtv->GetCPUDescriptorHandleForHeapStart(), _nearLightPipeline, scene,
            optical ? NearLightOpticalView : NearLightSceneView, filters: false);
        RecordTransition(commands, _nearLight, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        RecordTransition(commands, color, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
    }

    private void ApplyNearLight(ID3D12GraphicsCommandList* commands, GpuTarget target, D3D12_CPU_DESCRIPTOR_HANDLE rtv,
        in RenderScene scene, bool optical)
    {
        ObserveUse(_nearLight);
        ObserveUse(optical ? _opticalColor : target.Buffer);
        DrawNearLight(commands, target, rtv, optical ? _nearLightOpticalPipeline : _nearLightApplyPipeline, scene, 0, filters: true);
    }

    private void DrawNearLight(ID3D12GraphicsCommandList* commands, GpuTarget target, D3D12_CPU_DESCRIPTOR_HANDLE rtv,
        ID3D12PipelineState* pipeline, in RenderScene scene, uint color, bool filters)
    {
        ObserveUse(_depth);
        BindFrameRaster(commands, target);
        if (!filters)
        {
            var (width, height) = AmbientOcclusion.Reduced(target.Width, target.Height);
            var viewport = new D3D12_VIEWPORT { Width = width, Height = height, MaxDepth = 1 };
            var scissor = new TerraFX.Interop.Windows.RECT { right = width, bottom = height };
            commands->RSSetViewports(1, &viewport);
            commands->RSSetScissorRects(1, &scissor);
        }
        commands->OMSetRenderTargets(1, &rtv, false, null);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        var heap = _nearLightSrv;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetPipelineState(pipeline);
        commands->SetGraphicsRootSignature(_nearLightRoot);
        var constants = NearLightPass.Prepare(scene.NearLight!.Value, scene.View, scene.VerticalFieldOfView, target.Width, target.Height,
            scene.NearPlane, scene.FarPlane, scene.Sunlight is { } sun ? BelowClouds(sun, scene) : null, scene.Fog);
        if (_recordedShadows.Enabled)
        {
            var map = _recordedShadows;
            constants.ShadowX = NearLightPass.ShadowAxis(map.LightX.AsVector3(), 0, 1, scene.View);
            constants.ShadowY = NearLightPass.ShadowAxis(map.LightY.AsVector3(), 0, 1, scene.View);
            constants.ShadowZ = NearLightPass.ShadowAxis(map.LightZ.AsVector3(), map.LightX.W, map.LightY.W, scene.View);
            (constants.NearArea, constants.FarArea) = (map.Near, map.Far);
        }
        commands->SetGraphicsRoot32BitConstants(0, (uint)(sizeof(NearLightConstants) / sizeof(uint)), &constants, 0);
        commands->SetGraphicsRootDescriptorTable(1, View(NearLightDepthView));
        if (filters)
            commands->SetGraphicsRootDescriptorTable(4, View(NearLightFactorView));
        else
        {
            commands->SetGraphicsRootDescriptorTable(2, View(color));
            commands->SetGraphicsRootDescriptorTable(3, View(NearLightShadowViews));
        }
        commands->DrawInstanced(3, 1, 0, 0);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);

        D3D12_GPU_DESCRIPTOR_HANDLE View(uint index)
        {
            var handle = _nearLightSrv->GetGPUDescriptorHandleForHeapStart();
            handle.ptr += index * _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
            return handle;
        }
    }

    private ID3D12RootSignature* CreateNearLightRoot()
    {
        // Depth, color, both shadow maps, and the factors that the first pass writes. Each pass binds only the tables that it reads.
        const int tables = 4;
        uint* registers = stackalloc uint[tables] { 0, 1, 2, 4 };
        D3D12_DESCRIPTOR_RANGE* ranges = stackalloc D3D12_DESCRIPTOR_RANGE[tables];
        D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[tables + 1];
        parameters[0] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
            Constants = new() { Num32BitValues = (uint)(sizeof(NearLightConstants) / sizeof(uint)) },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        for (var index = 0; index < tables; index++)
        {
            ranges[index] = new()
            {
                RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV,
                NumDescriptors = index == 2 ? 2u : 1,
                BaseShaderRegister = registers[index],
            };
            parameters[index + 1] = new()
            {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
                DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = ranges + index },
                ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
            };
        }
        var sampler = new D3D12_STATIC_SAMPLER_DESC
        {
            Filter = D3D12_FILTER.D3D12_FILTER_MIN_MAG_MIP_POINT,
            AddressU = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressV = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressW = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_NEVER,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        var description = new D3D12_ROOT_SIGNATURE_DESC { NumParameters = tables + 1, pParameters = parameters, NumStaticSamplers = 1, pStaticSamplers = &sampler };
        ID3DBlob* blob = null;
        ID3DBlob* error = null;
        try
        {
            Check(SerializeRootSignature(&description, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1, &blob, &error), "Serialize near light root");
            ID3D12RootSignature* root = null;
            var result = _device->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(), __uuidof<ID3D12RootSignature>(), (void**)&root);
            if (result.Value < 0)
                Release(root);
            Check(result, "Create near light root");
            return root;
        }
        finally
        {
            Release(error);
            Release(blob);
        }
    }

    // The scene target leaves together with this one, and a new one can get the same address. ReleaseOpticalTarget forgets its own.
    private void ReleaseNearLightTarget()
    {
        ReleaseObservedResource(_nearLight);
        _nearLight = _nearLightScene = null;
    }

    private void ReleaseNearLight()
    {
        ReleaseNearLightTarget();
        Release(_nearLightSrv);
        Release(_nearLightRtv);
        Release(_nearLightOpticalPipeline);
        Release(_nearLightApplyPipeline);
        Release(_nearLightPipeline);
        Release(_nearLightRoot);
        _nearLightSrv = _nearLightRtv = null;
        _nearLightOpticalPipeline = _nearLightApplyPipeline = _nearLightPipeline = null;
        _nearLightRoot = null;
        _nearLightNearMap = _nearLightFarMap = null;
    }
}
