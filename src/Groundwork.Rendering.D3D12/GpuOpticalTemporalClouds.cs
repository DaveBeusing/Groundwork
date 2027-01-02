using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

/// <summary>Cloud layers distributed over four frames, for the Volume routes with linear scene output.</summary>
internal sealed unsafe partial class GpuDevice
{
    internal const int TemporalCloudScale = 2;
    // All targets together. They need about 58 MiB at the largest admitted extent.
    internal const ulong TemporalCloudMaximumAlignedBytes = 64 * 1024 * 1024;
    private const uint TemporalTraceTargets = 3;
    private const uint TemporalHistoryTargets = 2;
    private const uint TemporalCloudDescriptors = TemporalTraceTargets + 2 * TemporalHistoryTargets;
    private const DXGI_FORMAT TemporalRadianceFormat = DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT;
    private const DXGI_FORMAT TemporalTransmissionFormat = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;
    private const DXGI_FORMAT TemporalDistanceFormat = DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT;

    [System.Runtime.CompilerServices.InlineArray((int)TemporalCloudDescriptors)]
    private struct TemporalCloudResources
    {
        private nint _first;
    }

    // Radiance, transmission and distance of the marched pixels, then radiance and transmission of two images. One image
    // holds the last submitted frame while the other one is written.
    private TemporalCloudResources _temporalCloudTargets;
    private ID3D12DescriptorHeap* _temporalCloudRtv;
    private ID3D12RootSignature* _temporalCloudRoot;
    private ID3D12PipelineState* _temporalTracePipeline;
    private ID3D12PipelineState* _temporalGroundTracePipeline;
    private ID3D12PipelineState* _temporalResolvePipeline;
    private ID3D12PipelineState* _temporalSkyPipeline;
    private ID3D12PipelineState* _temporalForegroundPipeline;
    private ID3D12PipelineState* _temporalDetailTracePipeline;
    private ID3D12PipelineState* _temporalDetailGroundTracePipeline;
    private ID3D12PipelineState* _temporalDetailSkyPipeline;
    private ID3D12PipelineState* _temporalDetailForegroundPipeline;
    private int _temporalCloudWidth, _temporalCloudHeight;
    private bool _recordingTemporalClouds;
    private uint _temporalCloudFrame;
    private uint _temporalCloudImage;
    private TemporalCloudView? _temporalCloudLast;
    private TemporalCloudView? _temporalCloudRecorded;
    internal Func<int?>? TemporalCloudFailureForTests;
    internal bool TemporalCloudHistoryUsedForTests { get; private set; }
    internal bool TemporalGroundMarchedForTests { get; private set; }

    private uint TemporalCloudOutput => TemporalTraceTargets + (1 - _temporalCloudImage) * TemporalHistoryTargets;
    private uint TemporalCloudHistory => TemporalTraceTargets + _temporalCloudImage * TemporalHistoryTargets;

    private bool RequestsTemporalClouds(in RenderSky sky) => UsesSceneColor &&
        sky is { CloudLayers: not null, CloudLighting: not null, Optical: { Quality: RenderOpticalQuality.TemporalCloudLayers } };

    private ref ID3D12PipelineState* TemporalTracePipeline(bool ground, bool detail)
    {
        if (ground) return ref detail ? ref _temporalDetailGroundTracePipeline : ref _temporalGroundTracePipeline;
        return ref detail ? ref _temporalDetailTracePipeline : ref _temporalTracePipeline;
    }

    private ref ID3D12PipelineState* TemporalPipeline(bool foreground, bool detail)
    {
        if (foreground) return ref detail ? ref _temporalDetailForegroundPipeline : ref _temporalForegroundPipeline;
        return ref detail ? ref _temporalDetailSkyPipeline : ref _temporalSkyPipeline;
    }

    /// <summary>Prepares every resource of the temporal route. On failure the caller marches every pixel.</summary>
    private bool TryPrepareTemporalClouds(int width, int height, bool foreground, bool detail)
    {
        _temporalCloudRecorded = null;
        try
        {
            Check(TemporalCloudFailureForTests?.Invoke() ?? 0, "Prepare temporal clouds");
            if (_temporalCloudWidth != width || _temporalCloudHeight != height)
            {
                if (_temporalCloudWidth != 0 && !IsIdle) return false;
                ReleaseTemporalCloudTargets();
                if (!TryCreateTemporalCloudTargets(width, height)) return false;
            }
            PrepareCloudNoise();
            ref var composite = ref TemporalPipeline(foreground, detail);
            if (foreground && composite == null) AcquireTemporalForegroundPipelines(detail);
            if (_temporalCloudRoot == null) _temporalCloudRoot = CreateVolumeOpticalRoot(temporalClouds: true, cloudNoise: true);
            PrepareTrace(ground: false);
            // Only the globe needs it, but the renderer of the world compiles it while loading, so that a flight does not wait.
            if (foreground) PrepareTrace(ground: true);
            if (_temporalResolvePipeline == null)
                _temporalResolvePipeline = CreateCloudPassPipeline("SceneColor.TemporalCloudResolve.ps.dxil", _temporalCloudRoot,
                    [TemporalRadianceFormat, TemporalTransmissionFormat]);
            if (composite == null)
            {
                composite = CreateFramePipeline(_temporalCloudRoot, sky: true, opticalComposite: true,
                    volumeOpticalComposite: true, volumeCloudOpticalComposite: !foreground, volumeForegroundOpticalComposite: foreground,
                    temporalClouds: true, cloudDetail: detail);
                if (foreground)
                    _session?.RetainAtlasPipelines(_device, TemporalPipelineSet(detail),
                        [(nint)_temporalCloudRoot, (nint)_temporalResolvePipeline, (nint)TemporalTracePipeline(false, detail),
                            (nint)TemporalTracePipeline(true, detail), (nint)composite]);
            }
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // Targets without a published extent were never recorded.
            if (_temporalCloudWidth == 0) ReleaseTemporalCloudTargets();
            return false;
        }

        void PrepareTrace(bool ground)
        {
            ref var trace = ref TemporalTracePipeline(ground, detail);
            if (trace == null) trace = CreateCloudPassPipeline(
                $"SceneColor.TemporalCloudTrace{(ground ? "Ground" : "")}{(detail ? "Detail" : "")}.ps.dxil", _temporalCloudRoot,
                [TemporalRadianceFormat, TemporalTransmissionFormat, TemporalDistanceFormat]);
        }
    }

    private static D3D12DeviceSession.AtlasPipelineSet TemporalPipelineSet(bool detail) => detail
        ? D3D12DeviceSession.AtlasPipelineSet.TemporalForegroundCloudDetail : D3D12DeviceSession.AtlasPipelineSet.TemporalForegroundClouds;

    /// <summary>Takes the pipelines of the last renderer of the session. A driver can need more than a second to compile
    /// them again, which would stop the image when a flight changes from the ground to the globe.</summary>
    private void AcquireTemporalForegroundPipelines(bool detail)
    {
        // This route always targets scene color, so the descriptions are equal for every renderer of a session.
        Span<nint> objects = stackalloc nint[5];
        if (_session?.TryAcquireAtlasPipelines(_device, TemporalPipelineSet(detail), objects) != true)
            return;
        // This renderer can already have some of them, from the sky route or with the other setting of the detail. The root
        // signatures come from the same description, so they fit every pipeline.
        if (_temporalCloudRoot == null) _temporalCloudRoot = (ID3D12RootSignature*)objects[0];
        else Release((ID3D12RootSignature*)objects[0]);
        Take(ref _temporalResolvePipeline, objects[1]);
        Take(ref TemporalTracePipeline(false, detail), objects[2]);
        Take(ref TemporalTracePipeline(true, detail), objects[3]);
        Take(ref TemporalPipeline(true, detail), objects[4]);

        static void Take(ref ID3D12PipelineState* pipeline, nint shared)
        {
            if (pipeline == null) pipeline = (ID3D12PipelineState*)shared;
            else Release((ID3D12PipelineState*)shared);
        }
    }

    private bool TryCreateTemporalCloudTargets(int width, int height)
    {
        var descriptions = stackalloc D3D12_RESOURCE_DESC[(int)TemporalCloudDescriptors];
        var allocations = stackalloc ulong[(int)TemporalCloudDescriptors];
        ulong total = 0;
        for (var index = 0; index < TemporalCloudDescriptors; index++)
        {
            var scale = index < TemporalTraceTargets ? TemporalCloudScale : 1;
            descriptions[index] = Texture((width + scale - 1) / scale, (height + scale - 1) / scale, TemporalCloudFormat(index),
                D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET);
            allocations[index] = _device->GetResourceAllocationInfo(1, 1, &descriptions[index]).SizeInBytes;
            // An unsupported description reports the largest value.
            if (allocations[index] == 0 || allocations[index] > TemporalCloudMaximumAlignedBytes) return false;
            total += allocations[index];
        }
        if (total > TemporalCloudMaximumAlignedBytes) return false;
        var heapDescription = new D3D12_DESCRIPTOR_HEAP_DESC
        {
            Type = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV, NumDescriptors = TemporalCloudDescriptors,
        };
        ID3D12DescriptorHeap* heap = null;
        Check(_device->CreateDescriptorHeap(&heapDescription, __uuidof<ID3D12DescriptorHeap>(), (void**)&heap),
            "Create temporal cloud target heap");
        _temporalCloudRtv = heap;
        EnsureFrameSrv();
        for (var index = 0; index < TemporalCloudDescriptors; index++)
        {
            var format = TemporalCloudFormat(index);
            var clear = new D3D12_CLEAR_VALUE { Format = format };
            var resource = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, descriptions[index],
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, &clear);
            _temporalCloudTargets[index] = (nint)resource;
            ObserveResource(resource, D3D12ResourceOwner.Optical, allocations[index]);
            _device->CreateRenderTargetView(resource, null, TemporalCloudTargetView((uint)index));
            WriteTextureSrv(resource, format, OpticalFirstDescriptor + 5 + (uint)index);
        }
        _temporalCloudWidth = width;
        _temporalCloudHeight = height;
        return true;
    }

    private static DXGI_FORMAT TemporalCloudFormat(int index) => index switch
    {
        0 or 3 or 5 => TemporalRadianceFormat,
        2 => TemporalDistanceFormat,
        _ => TemporalTransmissionFormat,
    };

    private D3D12_CPU_DESCRIPTOR_HANDLE TemporalCloudTargetView(uint index)
    {
        var handle = _temporalCloudRtv->GetCPUDescriptorHandleForHeapStart();
        handle.ptr += index * _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
        return handle;
    }

    /// <summary>Records inside the optical composite. Depth is readable and the frame constants are written.</summary>
    private void DrawTemporalClouds(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderSky sky, ulong frameConstants,
        D3D12_GPU_DESCRIPTOR_HANDLE depth, ref ShadowTimingLayout timingLayout)
    {
        var globe = _volumeOpticalAdmission.SessionGlobe;
        var view = new TemporalCloudView(globe ? default : _volumeOpticalAdmission.Coverage.Descriptor.WorldId, globe,
            target.Width, target.Height, sky.PlanetRadiusMeters, _volumeOpticalAdmission.Rays,
            sky.CloudLayers!.Value, sky.CloudLighting!.Value, _cloudFlashes != 0);
        TemporalCloudConstants constants;
        if (_temporalCloudLast is { } last) TemporalCloudHistoryUsedForTests = view.TryContinue(last, _temporalCloudFrame, out constants);
        else
        {
            TemporalCloudHistoryUsedForTests = false;
            constants = TemporalCloudView.WithoutHistory(_temporalCloudFrame);
        }
        for (var index = 0; index < TemporalCloudDescriptors; index++)
            ObserveUse((ID3D12Resource*)_temporalCloudTargets[index]);
        commands->SetGraphicsRootSignature(_temporalCloudRoot);
        commands->SetGraphicsRootConstantBufferView(0, frameConstants);
        BindCloudFlashes(commands, 7, frameConstants);
        commands->SetGraphicsRoot32BitConstants(5, TemporalCloudConstants.Dwords, &constants, 0);
        // These passes read no scene color. The depth view keeps the shared root complete.
        commands->SetGraphicsRootDescriptorTable(1, depth);
        commands->SetGraphicsRootDescriptorTable(2, depth);
        commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        BindTemporalClouds(commands, TemporalCloudHistory);
        DrawTemporalCloudPass(commands, TemporalTracePipeline(MarchesGround(globe, sky), HasCloudDetail(sky)), 0, TemporalTraceTargets, TemporalCloudScale);
        var timing = _terrainTiming is { MeasuresSky: true } enabled ? enabled : null;
        if (timing is not null) timingLayout.CloudTraceEnd = timing.Stamp(commands, ref timingLayout);
        DrawTemporalCloudPass(commands, _temporalResolvePipeline, TemporalCloudOutput, TemporalHistoryTargets, 1);
        if (timing is not null) timingLayout.CloudResolveEnd = timing.Stamp(commands, ref timingLayout);
        commands->OMSetRenderTargets(0, null, false, null);
        _temporalCloudRecorded = view;
    }

    /// <summary>Below every layer there is only air in front of the ground. The composite marches it for less than the slower
    /// trace costs. Both traces write the same targets, so the history goes on when the camera passes the base.</summary>
    private bool MarchesGround(bool globe, in RenderSky sky)
    {
        var eye = sky.EyeMeters;
        var marches = globe && TemporalTracePipeline(true, HasCloudDetail(sky)) != null &&
            Math.Sqrt((double)eye.X * eye.X + (double)eye.Y * eye.Y + (double)eye.Z * eye.Z) > sky.CloudRadiiMeters.Base;
        TemporalGroundMarchedForTests = marches;
        return marches;
    }

    private void DrawTemporalCloudPass(ID3D12GraphicsCommandList* commands, ID3D12PipelineState* pipeline, uint first, uint count, int scale)
    {
        for (var index = first; index < first + count; index++)
            RecordTransition(commands, (ID3D12Resource*)_temporalCloudTargets[(int)index],
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
        var width = (_temporalCloudWidth + scale - 1) / scale;
        var height = (_temporalCloudHeight + scale - 1) / scale;
        var viewport = new D3D12_VIEWPORT { Width = width, Height = height, MaxDepth = 1 };
        var scissor = new TerraFX.Interop.Windows.RECT { right = width, bottom = height };
        commands->RSSetViewports(1, &viewport);
        commands->RSSetScissorRects(1, &scissor);
        // The views of one pass are consecutive.
        var views = TemporalCloudTargetView(first);
        commands->OMSetRenderTargets(count, &views, true, null);
        commands->SetPipelineState(pipeline);
        RecordSkyDraw(commands, 1);
        for (var index = first; index < first + count; index++)
            RecordTransition(commands, (ID3D12Resource*)_temporalCloudTargets[(int)index],
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
    }

    /// <summary>Binds the marched pixels, one image and the noise to the temporal root.</summary>
    private void BindTemporalClouds(ID3D12GraphicsCommandList* commands, uint image)
    {
        var increment = _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        var descriptor = _shadowSrv->GetGPUDescriptorHandleForHeapStart();
        descriptor.ptr += (OpticalFirstDescriptor + 5) * increment;
        commands->SetGraphicsRootDescriptorTable(3, descriptor);
        descriptor.ptr += image * increment;
        commands->SetGraphicsRootDescriptorTable(4, descriptor);
        commands->SetGraphicsRootDescriptorTable(6, CloudNoiseTable(0));
    }

    /// <summary>Runs after every accepted submission. A rejected list never ran, so it must not become the last image. A frame
    /// without this route ends the history.</summary>
    private void PublishTemporalClouds()
    {
        _temporalCloudLast = _recordingTemporalClouds ? _temporalCloudRecorded : null;
        _temporalCloudRecorded = null;
        if (_temporalCloudLast is null) return;
        _temporalCloudImage = 1 - _temporalCloudImage;
        _temporalCloudFrame++;
    }

    private void ReleaseTemporalCloudTargets()
    {
        for (var index = 0; index < TemporalCloudDescriptors; index++)
        {
            ReleaseObservedResource((ID3D12Resource*)_temporalCloudTargets[index]);
            _temporalCloudTargets[index] = 0;
        }
        Release(_temporalCloudRtv);
        _temporalCloudRtv = null;
        _temporalCloudWidth = _temporalCloudHeight = 0;
        _temporalCloudLast = _temporalCloudRecorded = null;
    }

    private void ReleaseTemporalCloudPipelines()
    {
        Release(_temporalTracePipeline);
        Release(_temporalGroundTracePipeline);
        Release(_temporalResolvePipeline);
        Release(_temporalSkyPipeline);
        Release(_temporalForegroundPipeline);
        Release(_temporalDetailTracePipeline);
        Release(_temporalDetailGroundTracePipeline);
        Release(_temporalDetailSkyPipeline);
        Release(_temporalDetailForegroundPipeline);
        Release(_temporalCloudRoot);
        _temporalTracePipeline = null;
        _temporalGroundTracePipeline = null;
        _temporalResolvePipeline = null;
        _temporalSkyPipeline = null;
        _temporalForegroundPipeline = null;
        _temporalDetailTracePipeline = null;
        _temporalDetailGroundTracePipeline = null;
        _temporalDetailSkyPipeline = null;
        _temporalDetailForegroundPipeline = null;
        _temporalCloudRoot = null;
    }
}
