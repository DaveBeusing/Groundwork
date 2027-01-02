using System.Numerics;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    private const DXGI_FORMAT SceneColorFormat = DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT;
    // Fog below a sky is authored against the display-mapped sky. Four times reference white bounds its inverse.
    private const float MaximumDisplayColor = 0.8f;
    private readonly D3D12SceneColorOutput? _sceneColorOutput;
    private GpuTarget? _sceneColorTarget;
    private ID3D12DescriptorHeap* _sceneColorSrv;
    private ID3D12RootSignature* _sceneOutputRoot;
    private ID3D12PipelineState* _sceneOutputPipeline;

    private bool _sceneImagePresented;
    private bool _sceneImageInherited;

    /// <summary>The linear target still holds the scene or mask that the window shows.</summary>
    internal bool HasPresentedSceneImage => _sceneImagePresented && _sceneColorTarget is not null;

    internal void KeepPresentedSceneImage() => _sceneImagePresented = UsesSceneColor;

    /// <summary>Accepts the image of the preceding orbital renderer as the one in the window, if this device has it.</summary>
    /// <returns>True the one time that the image is accepted.</returns>
    internal bool KeepInheritedSceneImage()
    {
        var accepted = _sceneImageInherited;
        _sceneImagePresented |= accepted;
        _sceneImageInherited = false;
        return accepted;
    }

    /// <summary>Leaves the image in the window to the next renderer of the session. Call it only right before the disposal.</summary>
    internal void ParkOrbitalSceneImage()
    {
        // The next renderer has no exposure and no glow for it, so an image with them stays here. Its interface then waits.
        if (!HasPresentedSceneImage || _imageSubmitted is not null || !IsIdle || IsRemoved || ReadObservedCustody() != D3D12CustodyStatus.None ||
            _session?.TryParkOrbitalSceneImage(_device, _sceneColorTarget!.Buffer, _sceneColorOutput!, _keptImageSmoothed) != true)
            return;
        _sceneColorTarget!.Forget();
        ReleaseSceneColorTarget();
    }

    internal bool UsesSceneColor => _sceneColorOutput is not null;

    // Every scene pass draws into the linear target if there is one. It can be smaller than the caller's buffer.
    private GpuTarget SceneTarget(GpuTarget output) => _sceneColorTarget ?? output;

    // Extent of the scene and scene pixels per output pixel. A scale of exactly one keeps the unscaled path.
    private readonly record struct SceneOutputConstants(float InverseWidth, float InverseHeight, float Exposure, uint SmoothEdges,
        float ScaleX, float ScaleY);

    // Fog must meet the sky at the horizon. The linear sky no longer applies x / (1 + x), so undo it for fog as well.
    private static RenderFrame SceneLinearFrame(in RenderFrame frame) =>
        frame.Sky.HasValue && frame.Scene is { Fog: { } fog } scene
            ? frame with { Scene = scene with { Fog = fog with { Color = SceneLinear(fog.Color) } } } : frame;

    internal static Vector3 SceneLinear(Vector3 display)
    {
        display = Vector3.Clamp(display, Vector3.Zero, new(MaximumDisplayColor));
        return display / (Vector3.One - display);
    }

    /// <summary>CPU reference for the tone curve and sRGB encode in SceneOutput.hlsl.</summary>
    internal static Vector3 EncodeSceneColor(Vector3 linear, float exposure)
    {
        const float shoulder = 0.8f, range = 1 - shoulder;
        var color = Vector3.Max(linear * exposure, Vector3.Zero);
        var peak = MathF.Max(color.X, MathF.Max(color.Y, color.Z));
        if (peak > shoulder)
        {
            var mapped = 1 - range * range / (peak - shoulder + range);
            color = Vector3.Lerp(color * (mapped / peak), new(mapped), 1 - 1 / (0.15f * (peak - mapped) + 1));
        }
        return new(Srgb(color.X), Srgb(color.Y), Srgb(color.Z));

        static float Srgb(float value) => value <= 0.0031308f ? value * 12.92f : 1.055f * MathF.Pow(value, 1 / 2.4f) - 0.055f;
    }

    private void CreateSceneColorTarget(int width, int height)
    {
        if (_sceneOutputPipeline == null)
            CreateSceneOutputPipeline();
        var clear = new D3D12_CLEAR_VALUE { Format = SceneColorFormat };
        var smoothed = false;
        var color = _session == null ? null : _session.TakeOrbitalSceneImage(_device, width, height, _sceneColorOutput!, out smoothed);
        var inherited = color != null;
        if (!inherited) color = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT,
            Texture(width, height, SceneColorFormat, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET),
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON, &clear);
        try
        {
            // The heap is rewritten only with an idle queue, together with the depth target.
            var view = _sceneColorSrv->GetCPUDescriptorHandleForHeapStart();
            _device->CreateShaderResourceView(color, null, view);
            // Water reads the depth of the scene behind it.
            var depth = new D3D12_SHADER_RESOURCE_VIEW_DESC
            {
                Format = DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT,
                ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
                Shader4ComponentMapping = 5768, // Identity component mapping.
            };
            depth.Texture2D.MipLevels = 1;
            view.ptr += _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
            _device->CreateShaderResourceView(_depth, &depth, view);
            _sceneColorTarget = new GpuTarget(this, color, width, height, _depthGeneration,
                preservesColorOnPresent: false, D3D12ResourceOwner.SceneColor);
            _sceneImageInherited = inherited;
            if (inherited) _keptImageSmoothed = smoothed;
        }
        catch
        {
            Release(color);
            throw;
        }
    }

    private void CreateSceneOutputPipeline()
    {
        if (_sceneColorSrv == null)
        {
            var heapDescription = new D3D12_DESCRIPTOR_HEAP_DESC
            {
                Type = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,
                // Color, depth, and for water the shade of the clouds and the shadows of the lamps: each one that stays empty and one with the map. Then what water reflects.
                NumDescriptors = 8,
                Flags = D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,
            };
            ID3D12DescriptorHeap* heap = null;
            Check(_device->CreateDescriptorHeap(&heapDescription, __uuidof<ID3D12DescriptorHeap>(), (void**)&heap),
                "Create scene output descriptor heap");
            _sceneColorSrv = heap;
            CreateCloudShadowView(null, SceneColorDescriptor(WaterNoCloudShadow));
            _waterFindsCloudShadow = false;
            WriteLampShadowDescriptor(false, SceneColorDescriptor(WaterNoLampShadows));
            _waterFindsLampShadows = false;
        }
        if (TryAcquirePipeline(SceneColorSession, _device, D3D12DeviceSession.AtlasPipelineSet.SceneOutput,
            ref _sceneOutputRoot, ref _sceneOutputPipeline))
            return;
        if (_sceneOutputRoot == null)
            _sceneOutputRoot = CreateSceneOutputRoot();

        var vertexShader = LoadShader("SceneOutput.vs.dxil");
        var pixelShader = LoadShader("SceneOutput.ps.dxil");
        fixed (byte* vs = vertexShader, ps = pixelShader)
        {
            var description = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = _sceneOutputRoot,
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
            description.BlendState.RenderTarget[0].RenderTargetWriteMask =
                (byte)D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_ALL;
            ID3D12PipelineState* pipeline = null;
            var created = CreateGraphicsState(&description, &pipeline, "SceneOutput.ps.dxil");
            if (created.Value < 0)
                Release(pipeline);
            Check(created, "Create scene output pipeline");
            _sceneOutputPipeline = pipeline;
        }
        SceneColorSession?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.SceneOutput,
            [(nint)_sceneOutputRoot, (nint)_sceneOutputPipeline]);
    }

    private ID3D12RootSignature* CreateSceneOutputRoot()
    {
        var range = new D3D12_DESCRIPTOR_RANGE
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV,
            NumDescriptors = 1,
        };
        D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[2];
        parameters[0] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
            Constants = new() { Num32BitValues = (uint)(sizeof(SceneOutputConstants) / sizeof(uint)) },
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
            Filter = D3D12_FILTER.D3D12_FILTER_MIN_MAG_LINEAR_MIP_POINT,
            AddressU = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressV = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressW = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_NEVER,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        var description = new D3D12_ROOT_SIGNATURE_DESC
        {
            NumParameters = 2,
            pParameters = parameters,
            NumStaticSamplers = 1,
            pStaticSamplers = &sampler,
        };
        ID3DBlob* blob = null;
        ID3DBlob* error = null;
        try
        {
            Check(SerializeRootSignature(&description, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1,
                &blob, &error), "Serialize scene output root");
            ID3D12RootSignature* root = null;
            var result = _device->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(),
                __uuidof<ID3D12RootSignature>(), (void**)&root);
            if (result.Value < 0)
                Release(root);
            Check(result, "Create scene output root");
            return root;
        }
        finally
        {
            Release(error);
            Release(blob);
        }
    }

    private void DrawSceneOutput(ID3D12GraphicsCommandList* commands, GpuTarget source, GpuTarget output, bool kept = false)
    {
        ObserveUse(source.Buffer);
        ObserveUse(output.Buffer);
        commands->OMSetRenderTargets(0, null, false, null);
        // The steps before this one already read the image. A presented scene repeats none of them.
        var readable = !kept && (RecordsImageExposure || RecordsImageGlow);
        if (!readable)
            RecordTransition(commands, source.Buffer, kept ? D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON : D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET, ImageRead);
        RecordTransition(commands, output.Buffer, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PRESENT,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
        var rtv = output.Rtv;
        BindFrameRaster(commands, output);
        commands->OMSetRenderTargets(1, &rtv, false, null);
        var constants = new SceneOutputConstants(1f / source.Width, 1f / source.Height,
            _sceneColorOutput!.Exposure, _sceneColorOutput.SmoothEdges && !(kept ? _keptImageSmoothed : TemporalSmoothsEdges) ? 1u : 0u,
            source.Width == output.Width ? 1 : (float)source.Width / output.Width,
            source.Height == output.Height ? 1 : (float)source.Height / output.Height);
        if (_imageRecorded is { } image)
            BindImageOutput(commands, image, constants);
        else
        {
            commands->SetPipelineState(_sceneOutputPipeline);
            commands->SetGraphicsRootSignature(_sceneOutputRoot);
            var heap = _sceneColorSrv;
            commands->SetDescriptorHeaps(1, &heap);
            commands->SetGraphicsRoot32BitConstants(0, (uint)(sizeof(SceneOutputConstants) / sizeof(uint)), &constants, 0);
            commands->SetGraphicsRootDescriptorTable(1, heap->GetGPUDescriptorHandleForHeapStart());
        }
        commands->DrawInstanced(3, 1, 0, 0);
        // The next frame starts from the same common state as a presented buffer.
        RecordTransition(commands, source.Buffer, readable ? ImageReadAnywhere : ImageRead, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON);
    }

    private void ReleaseSceneColorTarget()
    {
        ReleaseSmokeTargets();
        ReleaseImageTargets();
        _sceneColorTarget?.Dispose();
        _sceneColorTarget = null;
        _sceneImagePresented = _sceneImageInherited = false;
    }

    private void ReleaseSceneOutput()
    {
        ReleaseImageEffects();
        ReleaseSceneColorTarget();
        Release(_sceneOutputPipeline);
        Release(_sceneOutputRoot);
        Release(_sceneColorSrv);
        _sceneOutputPipeline = null;
        _sceneOutputRoot = null;
        _sceneColorSrv = null;
    }
}
