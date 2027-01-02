using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

/// <summary>Clouds of smoke: a light grid for each, one ray for four pixels, then the full image.</summary>
internal sealed unsafe partial class GpuDevice
{
    private const uint SmokeReads = 7, SmokeWrites = 2, SmokeDescriptors = SmokeReads + SmokeWrites;
    private const D3D12_RESOURCE_STATES SmokeIdle = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
    private static readonly int s_smokeStride = (sizeof(SmokeFrameConstants) + RenderSmokes.Maximum * sizeof(SmokeConstants) + 255) & ~255;
    private readonly SmokeConstants[] _smokes = new SmokeConstants[RenderSmokes.Maximum];
    private int _smokeCount;
    private ID3D12RootSignature* _smokeRoot;
    private ID3D12PipelineState* _smokeNoisePipeline;
    private ID3D12PipelineState* _smokeLightPipeline;
    private ID3D12PipelineState* _smokeTracePipeline;
    private ID3D12PipelineState* _smokePipeline;
    private ID3D12DescriptorHeap* _smokeHeap;
    private ID3D12DescriptorHeap* _smokeRtv;
    private ID3D12Resource* _smokeConstants;
    private ID3D12Resource* _smokeNoise;
    private ID3D12Resource* _smokeLight;
    // One texel for each block of four pixels. They change with the scene target, and only with an idle queue.
    private ID3D12Resource* _smokeTraced;
    private ID3D12Resource* _smokeReach;
    private byte* _smokeMapped;
    private bool _smokeUnavailable;
    private bool _smokeNoiseWritten, _smokeNoiseRecorded;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct SmokeFrameConstants(Vector3 Right, uint Count, Vector3 Rise, float NearTimesFar, Vector3 Forward, float Far,
        Vector2 Size, float DepthRange, float LampRange, Vector4 SunDirection, Vector4 SunDirect, Vector4 SunAmbient, Vector4 EyeLocal,
        ShadowConstants Shadows, Vector4 FogColorOpacity, Vector4 FogDepth);

    // The first frame that shows smoke creates everything. Other frames never reach this.
    private bool PrepareSmoke(in RenderFrame frame, GpuTarget target)
    {
        _smokeCount = 0;
        // A list that was recorded but refused must not count as run with the next one.
        _smokeNoiseRecorded = false;
        if (_smokeUnavailable || !UsesSceneColor || frame.Scene is not { Smokes: { Visible: > 0 } smokes } scene)
            return false;
        var (right, up, forward) = SmokeAxes(scene, target);
        _smokeCount = SmokeVolume.Prepare(smokes, forward, MathF.Sqrt(right.LengthSquared() + up.LengthSquared()), _smokes);
        if (_smokeCount == 0)
            return false;
        try
        {
            if (_smokeMapped == null) CreateSmoke();
            if (_smokeTraced == null) CreateSmokeTargets((uint)(target.Width + 1) / 2, (uint)(target.Height + 1) / 2);
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // The frame stays without smoke, and later frames do not try again.
            _smokeUnavailable = true;
            ReleaseSmoke();
            return false;
        }
    }

    // The sides of the image at a distance of one, and the view.
    private static (Vector3 Right, Vector3 Up, Vector3 Forward) SmokeAxes(in RenderScene scene, GpuTarget target)
    {
        var view = scene.View;
        var tangent = MathF.Tan(scene.VerticalFieldOfView / 2);
        return (new Vector3(view.M11, view.M21, view.M31) * (tangent * target.Width / target.Height),
            new Vector3(view.M12, view.M22, view.M32) * tangent, -new Vector3(view.M13, view.M23, view.M33));
    }

    private void CreateSmoke()
    {
        _smokeRoot = CreateSmokeRoot();
        _smokeNoisePipeline = CreateCloudNoisePipeline("SmokeNoise.cs.dxil", _smokeRoot);
        _smokeLightPipeline = CreateCloudNoisePipeline("SmokeLight.cs.dxil", _smokeRoot);
        _smokeTracePipeline = CreateSmokePipeline("SmokeTrace.ps.dxil", blends: false);
        _smokePipeline = CreateSmokePipeline("Smoke.ps.dxil", blends: true);
        _smokeHeap = CreateHeap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV, (uint)_frames.Length * SmokeDescriptors,
            D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE);
        _smokeRtv = CreateHeap(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV, 2, D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_NONE);
        _smokeNoise = CreateVolume(SmokeVolume.NoiseTexels, SmokeVolume.NoiseTexels, DXGI_FORMAT.DXGI_FORMAT_R8_UNORM);
        _smokeLight = CreateVolume(SmokeVolume.LightCells, SmokeVolume.LightCells * RenderSmokes.Maximum, SceneColorFormat);
        _smokeConstants = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
            Buffer((ulong)(_frames.Length * s_smokeStride)), D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
        ObserveResource(_smokeConstants, D3D12ResourceOwner.SceneColor);
        void* mapped = null;
        var unread = new D3D12_RANGE();
        Check(_smokeConstants->Map(0, &unread, &mapped), "Map smoke constants");
        _smokeMapped = (byte*)mapped;

        ID3D12DescriptorHeap* CreateHeap(D3D12_DESCRIPTOR_HEAP_TYPE type, uint count, D3D12_DESCRIPTOR_HEAP_FLAGS flags)
        {
            var description = new D3D12_DESCRIPTOR_HEAP_DESC { Type = type, NumDescriptors = count, Flags = flags };
            ID3D12DescriptorHeap* heap = null;
            Check(_device->CreateDescriptorHeap(&description, __uuidof<ID3D12DescriptorHeap>(), (void**)&heap), "Create smoke descriptor heap");
            return heap;
        }

        ID3D12Resource* CreateVolume(int width, int depth, DXGI_FORMAT format)
        {
            var description = Texture(width, width, format, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS) with
            {
                Dimension = D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE3D, DepthOrArraySize = (ushort)depth,
            };
            var volume = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, description, SmokeIdle);
            ObserveResource(volume, D3D12ResourceOwner.SceneColor);
            return volume;
        }
    }

    private void CreateSmokeTargets(uint width, uint height)
    {
        _smokeTraced = Create(0);
        _smokeReach = Create(1);

        ID3D12Resource* Create(uint index)
        {
            var texture = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT,
                Texture((int)width, (int)height, SceneColorFormat, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET), SmokeIdle);
            ObserveResource(texture, D3D12ResourceOwner.SceneColor);
            _device->CreateRenderTargetView(texture, null, SmokeRtv(index));
            return texture;
        }
    }

    private D3D12_CPU_DESCRIPTOR_HANDLE SmokeRtv(uint index)
    {
        var handle = _smokeRtv->GetCPUDescriptorHandleForHeapStart();
        handle.ptr += index * _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
        return handle;
    }

    private void DrawSmoke(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderScene scene, in ShadowConstants shadows)
    {
        const D3D12_RESOURCE_STATES compute = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
        const D3D12_RESOURCE_STATES write = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
        const D3D12_RESOURCE_STATES draw = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET;
        var clouds = _smokes.AsSpan(0, _smokeCount);
        var (right, up, forward) = SmokeAxes(scene, target);
        var offset = _nextFrame * s_smokeStride;
        WriteSmokeConstants(offset, target, scene, shadows, right, up, forward);
        var (reads, writes) = WriteSmokeDescriptors(shadows.Enabled);
        var (low, high) = SmokeVolume.Area(clouds, forward, right, up);
        TerraFX.Interop.Windows.RECT area = new()
        {
            left = Math.Clamp((int)MathF.Floor((low.X + 1) / 2 * target.Width) - 1, 0, target.Width),
            right = Math.Clamp((int)MathF.Ceiling((high.X + 1) / 2 * target.Width) + 1, 0, target.Width),
            top = Math.Clamp((int)MathF.Floor((1 - high.Y) / 2 * target.Height) - 1, 0, target.Height),
            bottom = Math.Clamp((int)MathF.Ceiling((1 - low.Y) / 2 * target.Height) + 1, 0, target.Height),
        };
        int width = (target.Width + 1) / 2, height = (target.Height + 1) / 2;
        // The filter of the full image also reads the blocks next to the area.
        TerraFX.Interop.Windows.RECT blocks = new()
        {
            left = Math.Max(area.left / 2 - 1, 0), right = Math.Min(area.right / 2 + 2, width),
            top = Math.Max(area.top / 2 - 1, 0), bottom = Math.Min(area.bottom / 2 + 2, height),
        };

        ObserveUse(target.Buffer);
        ObserveUse(_depth);
        ObserveUse(_smokeConstants);
        ObserveUse(_smokeNoise);
        ObserveUse(_smokeLight);
        ObserveUse(_smokeTraced);
        ObserveUse(_smokeReach);
        var heap = _smokeHeap;
        commands->SetDescriptorHeaps(1, &heap);
        var constants = _smokeConstants->GetGPUVirtualAddress() + (ulong)offset;
        commands->SetComputeRootSignature(_smokeRoot);
        commands->SetComputeRootConstantBufferView(0, constants);
        commands->SetComputeRootDescriptorTable(2, reads);
        commands->SetComputeRootDescriptorTable(3, writes);
        // A rejected list never ran. The noise counts as written after the submission.
        _smokeNoiseRecorded = !_smokeNoiseWritten;
        if (_smokeNoiseRecorded)
        {
            RecordTransition(commands, _smokeNoise, SmokeIdle, write);
            commands->SetPipelineState(_smokeNoisePipeline);
            commands->Dispatch(SmokeVolume.NoiseTexels / 4, SmokeVolume.NoiseTexels / 4, SmokeVolume.NoiseTexels / 4);
            RecordTransition(commands, _smokeNoise, write, compute);
        }
        else
            RecordTransition(commands, _smokeNoise, SmokeIdle, compute);
        RecordTransition(commands, _smokeLight, SmokeIdle, write);
        if (shadows.Enabled)
        {
            RecordTransition(commands, _nearShadow, SmokeIdle, compute);
            RecordTransition(commands, _farShadow, SmokeIdle, compute);
        }
        commands->SetPipelineState(_smokeLightPipeline);
        for (uint index = 0; index < clouds.Length; index++)
        {
            commands->SetComputeRoot32BitConstants(1, 1, &index, 0);
            var cells = (uint)clouds[(int)index].Cells;
            commands->Dispatch(cells / 8, cells / 8, cells / 4);
        }
        if (shadows.Enabled)
        {
            RecordTransition(commands, _nearShadow, compute, SmokeIdle);
            RecordTransition(commands, _farShadow, compute, SmokeIdle);
        }
        RecordTransition(commands, _smokeLight, write, SmokeIdle);
        RecordTransition(commands, _smokeNoise, compute, SmokeIdle);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE, SmokeIdle);

        commands->SetGraphicsRootSignature(_smokeRoot);
        commands->SetGraphicsRootConstantBufferView(0, constants);
        commands->SetGraphicsRootDescriptorTable(2, reads);
        commands->SetGraphicsRootDescriptorTable(3, writes);
        RecordTransition(commands, _smokeTraced, SmokeIdle, draw);
        RecordTransition(commands, _smokeReach, SmokeIdle, draw);
        var viewport = new D3D12_VIEWPORT { Width = width, Height = height, MaxDepth = 1 };
        commands->RSSetViewports(1, &viewport);
        commands->RSSetScissorRects(1, &blocks);
        commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        var traced = SmokeRtv(0);
        commands->OMSetRenderTargets(2, &traced, true, null);
        commands->SetPipelineState(_smokeTracePipeline);
        commands->DrawInstanced(3, 1, 0, 0);
        RecordTransition(commands, _smokeTraced, draw, SmokeIdle);
        RecordTransition(commands, _smokeReach, draw, SmokeIdle);

        BindFrameRaster(commands, target);
        var rtv = target.Rtv;
        commands->OMSetRenderTargets(1, &rtv, false, null);
        commands->RSSetScissorRects(1, &area);
        commands->SetPipelineState(_smokePipeline);
        commands->DrawInstanced(3, 1, 0, 0);
        TerraFX.Interop.Windows.RECT all = new() { right = target.Width, bottom = target.Height };
        commands->RSSetScissorRects(1, &all);
        RecordTransition(commands, _depth, SmokeIdle, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);
    }

    private void WriteSmokeConstants(int offset, GpuTarget target, in RenderScene scene, in ShadowConstants shadows,
        Vector3 right, Vector3 up, Vector3 forward)
    {
        var view = scene.View;
        // A rigid view: the rows of its inverse are the columns of its turn.
        var eye = -(new Vector3(view.M11, view.M21, view.M31) * view.M41 + new Vector3(view.M12, view.M22, view.M32) * view.M42 +
            new Vector3(view.M13, view.M23, view.M33) * view.M43);
        var sun = scene.Sunlight ?? new(Vector3.UnitY, Vector3.Zero, Vector3.One);
        var fog = scene.Fog is { MaxOpacity: > 0 } haze ? (new Vector4(haze.Color, haze.MaxOpacity), GetFogDepthConstants(haze)) : default;
        var mapped = new Span<byte>(_smokeMapped + offset, s_smokeStride);
        var frame = new SmokeFrameConstants(right, (uint)_smokeCount, up, scene.NearPlane * scene.FarPlane, forward, scene.FarPlane,
            new(target.Width, target.Height), scene.FarPlane - scene.NearPlane, sun.EyeRangeMeters, new(sun.Direction, 0), new(sun.Direct, 0),
            new(sun.Ambient, 0), new(eye, 0), shadows, fog.Item1, fog.Item2);
        MemoryMarshal.Write(mapped, in frame);
        MemoryMarshal.AsBytes(_smokes.AsSpan(0, _smokeCount)).CopyTo(mapped[sizeof(SmokeFrameConstants)..]);
    }

    // Each frame in flight has its own views, so new targets or shadow maps never change one that is in use.
    private (D3D12_GPU_DESCRIPTOR_HANDLE Reads, D3D12_GPU_DESCRIPTOR_HANDLE Writes) WriteSmokeDescriptors(bool shadows)
    {
        var increment = _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        var start = (uint)_nextFrame * SmokeDescriptors * increment;
        var handle = _smokeHeap->GetCPUDescriptorHandleForHeapStart();
        handle.ptr += start;
        Read(_depth, DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT, volume: false);
        Read(shadows ? _nearShadow : null, DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT, volume: false);
        Read(shadows ? _farShadow : null, DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT, volume: false);
        Read(_smokeNoise, DXGI_FORMAT.DXGI_FORMAT_R8_UNORM, volume: true);
        Read(_smokeLight, SceneColorFormat, volume: true);
        Read(_smokeTraced, SceneColorFormat, volume: false);
        Read(_smokeReach, SceneColorFormat, volume: false);
        Write(_smokeNoise, DXGI_FORMAT.DXGI_FORMAT_R8_UNORM, SmokeVolume.NoiseTexels);
        Write(_smokeLight, SceneColorFormat, SmokeVolume.LightCells * RenderSmokes.Maximum);
        var reads = _smokeHeap->GetGPUDescriptorHandleForHeapStart();
        reads.ptr += start;
        var writes = reads;
        writes.ptr += SmokeReads * increment;
        return (reads, writes);

        void Read(ID3D12Resource* resource, DXGI_FORMAT format, bool volume)
        {
            var description = new D3D12_SHADER_RESOURCE_VIEW_DESC
            {
                Format = format, Shader4ComponentMapping = 5768, // Identity component mapping.
                ViewDimension = volume ? D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE3D : D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
            };
            if (volume) description.Texture3D.MipLevels = 1;
            else description.Texture2D.MipLevels = 1;
            _device->CreateShaderResourceView(resource, &description, handle);
            handle.ptr += increment;
        }

        void Write(ID3D12Resource* resource, DXGI_FORMAT format, int depth)
        {
            var description = new D3D12_UNORDERED_ACCESS_VIEW_DESC { Format = format, ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE3D };
            description.Texture3D.WSize = (uint)depth;
            _device->CreateUnorderedAccessView(resource, null, &description, handle);
            handle.ptr += increment;
        }
    }

    private void PublishSmoke()
    {
        _smokeNoiseWritten |= _smokeNoiseRecorded;
        _smokeNoiseRecorded = false;
    }

    private ID3D12PipelineState* CreateSmokePipeline(string pixelName, bool blends)
    {
        var vertexShader = LoadShader("Smoke.vs.dxil");
        var pixelShader = LoadShader(pixelName);
        fixed (byte* vs = vertexShader, ps = pixelShader)
        {
            var description = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = _smokeRoot,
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
                NumRenderTargets = blends ? 1u : 2,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            };
            description.RTVFormats[0] = SceneColorFormat;
            const byte color = (byte)(D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_RED |
                D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_GREEN | D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_BLUE);
            if (blends)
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
                    RenderTargetWriteMask = color,
                };
            else
            {
                description.RTVFormats[1] = SceneColorFormat;
                description.BlendState.RenderTarget[0].RenderTargetWriteMask = (byte)D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_ALL;
            }
            ID3D12PipelineState* pipeline = null;
            var created = CreateGraphicsState(&description, &pipeline, pixelName);
            if (created.Value < 0)
                Release(pipeline);
            Check(created, "Create smoke pipeline");
            return pipeline;
        }
    }

    private ID3D12RootSignature* CreateSmokeRoot()
    {
        var ranges = stackalloc D3D12_DESCRIPTOR_RANGE[2];
        ranges[0] = new() { RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = SmokeReads };
        ranges[1] = new() { RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_UAV, NumDescriptors = SmokeWrites };
        var parameters = stackalloc D3D12_ROOT_PARAMETER[4];
        parameters[0] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV };
        parameters[1] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
            Constants = new() { ShaderRegister = 1, Num32BitValues = 1 },
        };
        var samplers = stackalloc D3D12_STATIC_SAMPLER_DESC[2];
        for (uint index = 0; index < 2; index++)
        {
            parameters[2 + index] = new()
            {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
                DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = ranges + index },
            };
            // The noise repeats, and the light grid ends at its border.
            samplers[index] = CloudNoiseSampler(1 - index) with { ShaderRegister = index, ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_ALL };
        }
        return CreateOpticalRoot(new D3D12_ROOT_SIGNATURE_DESC { NumParameters = 4, pParameters = parameters, NumStaticSamplers = 2, pStaticSamplers = samplers });
    }

    private void ReleaseSmokeTargets()
    {
        ReleaseObservedResource(_smokeReach);
        ReleaseObservedResource(_smokeTraced);
        _smokeReach = _smokeTraced = null;
    }

    private void ReleaseSmoke()
    {
        ReleaseSmokeTargets();
        if (_smokeMapped != null) _smokeConstants->Unmap(0, null);
        ReleaseObservedResource(_smokeConstants);
        ReleaseObservedResource(_smokeLight);
        ReleaseObservedResource(_smokeNoise);
        Release(_smokeRtv);
        Release(_smokeHeap);
        Release(_smokePipeline);
        Release(_smokeTracePipeline);
        Release(_smokeLightPipeline);
        Release(_smokeNoisePipeline);
        Release(_smokeRoot);
        _smokeConstants = _smokeLight = _smokeNoise = null;
        _smokeMapped = null;
        _smokeRtv = _smokeHeap = null;
        _smokePipeline = _smokeTracePipeline = _smokeLightPipeline = _smokeNoisePipeline = null;
        _smokeRoot = null;
        _smokeNoiseWritten = _smokeNoiseRecorded = false;
    }
}
