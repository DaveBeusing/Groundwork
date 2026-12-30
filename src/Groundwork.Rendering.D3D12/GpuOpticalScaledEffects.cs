using System.Numerics;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

/// <summary>EXPERIMENT, never merged as is. Media in a smaller image than the scene, for the temporal foreground route.</summary>
internal sealed unsafe partial class GpuDevice
{
    private const uint EffectTargets = 3;
    /// <summary>A scene with more pixels draws its media in an image of about this many pixels.</summary>
    internal int EffectMaximumPixels =
        int.TryParse(Environment.GetEnvironmentVariable("GROUNDWORK_DIAG_EFFECT_PIXELS"), out var pixels) ? pixels : 1920 * 1080;
    // Light, share of the background, depth.
    private readonly nint[] _effectTargets = new nint[EffectTargets];
    private ID3D12DescriptorHeap* _effectRtv;
    private ID3D12PipelineState* _effectDepthPipeline;
    private ID3D12PipelineState* _effectPassPipeline;
    private ID3D12PipelineState* _scaledForegroundPipeline;
    private int _effectWidth, _effectHeight;
    private bool _recordingScaledEffects;

    private uint EffectFirstDescriptor => CloudNoiseFirstDescriptor + CloudNoiseDescriptors;

    internal (int Width, int Height) EffectExtent(int width, int height)
    {
        var pixels = (long)width * height;
        if (pixels <= EffectMaximumPixels) return (width, height);
        var scale = Math.Sqrt((double)EffectMaximumPixels / pixels);
        return (Math.Max(1, (int)(width * scale)), Math.Max(1, (int)(height * scale)));
    }

    private static DXGI_FORMAT EffectFormat(uint index) =>
        index == 2 ? DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT : DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT;

    private bool TryPrepareScaledEffects(int width, int height)
    {
        if (_effectWidth != width || _effectHeight != height)
        {
            if (_effectWidth != 0 && !IsIdle) return false;
            ReleaseEffectTargets();
            var description = new D3D12_DESCRIPTOR_HEAP_DESC
            {
                Type = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV, NumDescriptors = EffectTargets,
            };
            ID3D12DescriptorHeap* heap = null;
            Check(_device->CreateDescriptorHeap(&description, __uuidof<ID3D12DescriptorHeap>(), (void**)&heap), "Create effect target heap");
            _effectRtv = heap;
            EnsureFrameSrv();
            for (uint index = 0; index < EffectTargets; index++)
            {
                var texture = Texture(width, height, EffectFormat(index), D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET);
                var clear = new D3D12_CLEAR_VALUE { Format = EffectFormat(index) };
                var resource = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, texture,
                    D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, &clear);
                _effectTargets[index] = (nint)resource;
                ObserveResource(resource, D3D12ResourceOwner.Optical, _device->GetResourceAllocationInfo(1, 1, &texture).SizeInBytes);
                _device->CreateRenderTargetView(resource, null, EffectTargetView(index));
                WriteTextureSrv(resource, EffectFormat(index), EffectFirstDescriptor + index);
            }
            _effectWidth = width;
            _effectHeight = height;
        }
        if (_effectDepthPipeline == null)
            _effectDepthPipeline = CreateCloudPassPipeline("SceneColor.EffectDepth.ps.dxil", _temporalCloudRoot, [EffectFormat(2)]);
        if (_effectPassPipeline == null)
            _effectPassPipeline = CreateCloudPassPipeline("SceneColor.EffectPass.ps.dxil", _temporalCloudRoot, [EffectFormat(0), EffectFormat(1)]);
        if (_scaledForegroundPipeline == null)
            _scaledForegroundPipeline = CreateFramePipeline(_temporalCloudRoot, sky: true, opticalComposite: true,
                volumeOpticalComposite: true, volumeForegroundOpticalComposite: true, scaledEffects: true);
        return true;
    }

    private D3D12_CPU_DESCRIPTOR_HANDLE EffectTargetView(uint index)
    {
        var handle = _effectRtv->GetCPUDescriptorHandleForHeapStart();
        handle.ptr += index * _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
        return handle;
    }

    private D3D12_GPU_DESCRIPTOR_HANDLE EffectTable(uint index)
    {
        var handle = _shadowSrv->GetGPUDescriptorHandleForHeapStart();
        handle.ptr += (EffectFirstDescriptor + index) *
            _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        return handle;
    }

    /// <summary>Records depth, cloud layers and media of the small image. The caller then draws them over the scene.</summary>
    private void DrawScaledEffects(ID3D12GraphicsCommandList* commands, in RenderSky sky, byte* frameConstants,
        D3D12_GPU_DESCRIPTOR_HANDLE sceneDepth, ref ShadowTimingLayout timingLayout)
    {
        // The same frame, with the pixels of the small image. Its slice follows those of the full frames.
        var offset = (_frames.Length + _nextFrame) * VolumeOpticalConstantStride;
        var constants = _volumeOpticalMapped + offset;
        System.Buffer.MemoryCopy(frameConstants, constants, VolumeOpticalConstantStride, VolumeOpticalConstantStride);
        var rays = _volumeOpticalAdmission.Rays with { ScreenScale = new Vector2(2f / _effectWidth, -2f / _effectHeight) };
        *(Vector4*)(constants + 320) = new(rays.ScreenScale.X, rays.ScreenScale.Y, rays.ScreenBias.X, rays.ScreenBias.Y);
        ((uint*)(constants + 336))[0] = (uint)_effectWidth;
        ((uint*)(constants + 336))[1] = (uint)_effectHeight;
        var address = _volumeOpticalConstants->GetGPUVirtualAddress() + (uint)offset;
        foreach (var target in _effectTargets) ObserveUse((ID3D12Resource*)target);

        commands->SetGraphicsRootSignature(_temporalCloudRoot);
        commands->SetGraphicsRootConstantBufferView(0, address);
        commands->SetGraphicsRootDescriptorTable(1, sceneDepth);
        commands->SetGraphicsRootDescriptorTable(2, sceneDepth);
        BindTemporalClouds(commands, TemporalCloudHistory);
        commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        DiagMark(commands, 104);
        DrawEffectPass(commands, _effectDepthPipeline, 2, 1);

        DrawTemporalClouds(commands, _effectWidth, _effectHeight, rays, sky, address, EffectTable(2), ref timingLayout);

        DiagMark(commands, 105);
        BindTemporalClouds(commands, TemporalCloudOutput);
        DrawEffectPass(commands, _effectPassPipeline, 0, 2);
        commands->OMSetRenderTargets(0, null, false, null);
    }

    private void DrawEffectPass(ID3D12GraphicsCommandList* commands, ID3D12PipelineState* pipeline, uint first, uint count)
    {
        for (var index = first; index < first + count; index++)
            RecordTransition(commands, (ID3D12Resource*)_effectTargets[index],
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
        var viewport = new D3D12_VIEWPORT { Width = _effectWidth, Height = _effectHeight, MaxDepth = 1 };
        var scissor = new TerraFX.Interop.Windows.RECT { right = _effectWidth, bottom = _effectHeight };
        commands->RSSetViewports(1, &viewport);
        commands->RSSetScissorRects(1, &scissor);
        var views = EffectTargetView(first);
        commands->OMSetRenderTargets(count, &views, true, null);
        // A discarded pixel covers nothing.
        var clear = stackalloc float[4];
        for (var index = first; index < first + count; index++) commands->ClearRenderTargetView(EffectTargetView(index), clear, 0, null);
        commands->SetPipelineState(pipeline);
        RecordSkyDraw(commands, 1);
        for (var index = first; index < first + count; index++)
            RecordTransition(commands, (ID3D12Resource*)_effectTargets[index],
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
    }

    private void ReleaseEffectTargets()
    {
        for (var index = 0; index < EffectTargets; index++)
        {
            ReleaseObservedResource((ID3D12Resource*)_effectTargets[index]);
            _effectTargets[index] = 0;
        }
        Release(_effectRtv);
        _effectRtv = null;
        _effectWidth = _effectHeight = 0;
    }

    private void ReleaseEffectPipelines()
    {
        Release(_effectDepthPipeline);
        Release(_effectPassPipeline);
        Release(_scaledForegroundPipeline);
        _effectDepthPipeline = null;
        _effectPassPipeline = null;
        _scaledForegroundPipeline = null;
    }
}
