using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.DirectX.D3D12_PIPELINE_STATE_SUBOBJECT_TYPE;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    // Keep in sync with the thread group size in Preview.SkySparseTiles.ms.dxil.
    private const uint SkyMeshTilesPerGroup = 32;
    private ID3D12PipelineState* _skyFineMeshGraphics;
    private ID3D12PipelineState* _skyExteriorFineMeshGraphics;
    private bool _recordedSkyMeshCorrection;
    private bool _publishedSkyMeshCorrection;

    private void TryPrepareSkyMeshCorrection()
    {
        const D3D12DeviceSession.AtlasPipelineSet set = D3D12DeviceSession.AtlasPipelineSet.MeshCorrection;
        Span<nint> objects = stackalloc nint[2];
        if (_session?.TryAcquireAtlasPipelines(_device, set, objects) == true)
        {
            _skyFineMeshGraphics = (ID3D12PipelineState*)objects[0];
            _skyExteriorFineMeshGraphics = (ID3D12PipelineState*)objects[1];
            return;
        }

        D3D12_FEATURE_DATA_D3D12_OPTIONS7 options = default;
        if (_device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_D3D12_OPTIONS7, &options,
            (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS7)).Value < 0 ||
            options.MeshShaderTier == D3D12_MESH_SHADER_TIER.D3D12_MESH_SHADER_TIER_NOT_SUPPORTED)
            return;

        var shader = new D3D12_FEATURE_DATA_SHADER_MODEL { HighestShaderModel = D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_5 };
        if (_device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_SHADER_MODEL, &shader,
            (uint)sizeof(D3D12_FEATURE_DATA_SHADER_MODEL)).Value < 0 ||
            shader.HighestShaderModel < D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_5)
            return;

        ID3D12Device2* meshDevice = null;
        if (_device->QueryInterface(__uuidof<ID3D12Device2>(), (void**)&meshDevice).Value < 0)
            return;

        try
        {
            _skyFineMeshGraphics = CreateFramePipeline(_skyFineTileRoot, sky: true,
                skySolarTable: true, skyAtlasPrefilter: true, skyFineTile: true, meshDevice: meshDevice);
            _skyExteriorFineMeshGraphics = CreateFramePipeline(_skyFineTileRoot, sky: true,
                skySolarTable: true, skyAtlasPrefilter: true, skyExteriorPrefilter: true, skyFineTile: true,
                meshDevice: meshDevice);
            _session?.RetainAtlasPipelines(_device, set, [(nint)_skyFineMeshGraphics, (nint)_skyExteriorFineMeshGraphics]);
        }
        catch (GpuNativeException error) when (!IsRemoved)
        {
            ReleaseSkyMeshCorrection();
            try { Console.WriteLine($"SKY MESH CORRECTION unavailable, PSO HRESULT 0x{error.HResult:X8}."); }
            catch (IOException) { }
        }
        finally
        {
            Release(meshDevice);
        }
    }

    private bool TryRecordSkyMeshCorrection(ID3D12GraphicsCommandList* commands, uint tileCount)
    {
        var pipeline = _recordedSkyExteriorPrefilter ? _skyExteriorFineMeshGraphics : _skyFineMeshGraphics;
        if (pipeline == null)
            return false;

        ID3D12GraphicsCommandList6* mesh = null;
        if (commands->QueryInterface(__uuidof<ID3D12GraphicsCommandList6>(), (void**)&mesh).Value < 0)
            return false;

        try
        {
            mesh->SetPipelineState(pipeline);
            mesh->DispatchMesh(DivideRoundUp(tileCount, SkyMeshTilesPerGroup), 1, 1);
        }
        finally
        {
            Release(mesh);
        }

        _recordedSkyMeshCorrection = true;
        _retirementHooks?.SkyDrawRecorded?.Invoke();
        if (_retirementHooks?.AfterSkyRecordMeasured is not null)
            _skyRecordDrawCount++;
        return true;
    }

    private void PublishSkyMeshCorrection()
    {
        if (!_recordedSkyMeshCorrection || _publishedSkyMeshCorrection)
            return;

        _publishedSkyMeshCorrection = true;
        try { Console.WriteLine("SKY MESH CORRECTION active, using the shared R8_UINT rate image."); }
        catch (IOException) { }
    }

    private void ReleaseSkyMeshCorrection()
    {
        Release(_skyFineMeshGraphics);
        Release(_skyExteriorFineMeshGraphics);
        _skyFineMeshGraphics = null;
        _skyExteriorFineMeshGraphics = null;
    }

    private ID3D12PipelineState* CreateSkyMeshPipeline(ID3D12Device2* device,
        in D3D12_GRAPHICS_PIPELINE_STATE_DESC graphics, bool exterior, string pixelShader)
    {
        var shader = LoadShader(exterior ? "Preview.SkySparseExteriorTiles.ms.dxil" : "Preview.SkySparseTiles.ms.dxil");
        fixed (byte* code = shader)
        {
            Span<byte> stream = stackalloc byte[1024];
            stream.Clear();
            var offset = 0;
            var mesh = new D3D12_SHADER_BYTECODE { pShaderBytecode = code, BytecodeLength = (nuint)shader.Length };
            var targets = new D3D12_RT_FORMAT_ARRAY { NumRenderTargets = graphics.NumRenderTargets };
            targets.RTFormats[0] = graphics.RTVFormats[0];

            AppendPipelineSubobject(stream, ref offset, D3D12_PIPELINE_STATE_SUBOBJECT_TYPE_ROOT_SIGNATURE,
                (nuint)graphics.pRootSignature, IntPtr.Size);
            AppendPipelineSubobject(stream, ref offset, D3D12_PIPELINE_STATE_SUBOBJECT_TYPE_MS, mesh, IntPtr.Size);
            AppendPipelineSubobject(stream, ref offset, D3D12_PIPELINE_STATE_SUBOBJECT_TYPE_PS, graphics.PS, IntPtr.Size);
            AppendPipelineSubobject(stream, ref offset, D3D12_PIPELINE_STATE_SUBOBJECT_TYPE_BLEND, graphics.BlendState);
            AppendPipelineSubobject(stream, ref offset, D3D12_PIPELINE_STATE_SUBOBJECT_TYPE_SAMPLE_MASK, graphics.SampleMask);
            AppendPipelineSubobject(stream, ref offset, D3D12_PIPELINE_STATE_SUBOBJECT_TYPE_RASTERIZER, graphics.RasterizerState);
            AppendPipelineSubobject(stream, ref offset, D3D12_PIPELINE_STATE_SUBOBJECT_TYPE_DEPTH_STENCIL, graphics.DepthStencilState);
            AppendPipelineSubobject(stream, ref offset, D3D12_PIPELINE_STATE_SUBOBJECT_TYPE_PRIMITIVE_TOPOLOGY,
                graphics.PrimitiveTopologyType);
            AppendPipelineSubobject(stream, ref offset, D3D12_PIPELINE_STATE_SUBOBJECT_TYPE_RENDER_TARGET_FORMATS, targets);
            AppendPipelineSubobject(stream, ref offset, D3D12_PIPELINE_STATE_SUBOBJECT_TYPE_DEPTH_STENCIL_FORMAT,
                graphics.DSVFormat);
            AppendPipelineSubobject(stream, ref offset, D3D12_PIPELINE_STATE_SUBOBJECT_TYPE_SAMPLE_DESC, graphics.SampleDesc);

            fixed (byte* data = stream)
            {
                var description = new D3D12_PIPELINE_STATE_STREAM_DESC
                {
                    SizeInBytes = (nuint)offset,
                    pPipelineStateSubobjectStream = data,
                };
                ID3D12PipelineState* pipeline = null;
                var started = StartPipeline();
                var created = device->CreatePipelineState(&description, __uuidof<ID3D12PipelineState>(), (void**)&pipeline);
                RecordPipeline(pixelShader, started, created);
                if (created.Value < 0)
                    Release(pipeline);
                Check(created, "Create sky correction mesh pipeline");
                return pipeline;
            }
        }
    }

    private static void AppendPipelineSubobject<T>(Span<byte> stream, ref int offset,
        D3D12_PIPELINE_STATE_SUBOBJECT_TYPE type, T value, int valueAlignment = sizeof(int)) where T : unmanaged
    {
        // The D3D12 stream ABI aligns subobject starts to a pointer and each payload to its native alignment.
        MemoryMarshal.Write(stream[offset..], in type);
        MemoryMarshal.Write(stream[(offset + valueAlignment)..], in value);
        offset = (offset + valueAlignment + sizeof(T) + IntPtr.Size - 1) & -IntPtr.Size;
    }
}
