using System.Numerics;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.D3D12DeviceSession.AtlasPipelineSet;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    private const int SkyAtlasSliceWidth = 64;
    private const int SkyAtlasChartHeight = 176;
    private const int SkyAtlasSliceHeight = 56 + SkyAtlasChartHeight;
    // Match SkyChartGroupWidth and SkyChartGroupHeight in SkyScatteringAtlas.hlsl.
    private const uint SkyAtlasInteriorChartGroupWidth = 8;
    private const uint SkyAtlasExteriorChartGroupWidth = 16;
    private const int SkyAtlasChartGroupHeight = 8;
    private const int SkyParallelChartGroupHeight = 4;
    private readonly bool _enableSkyAtlasPrefilter;
    private readonly bool _enableParallelSkyChart;
    private readonly bool _enableAirOnlyChart = Environment.GetEnvironmentVariable("GROUNDWORK_SKY_AIR_ONLY_CHART") == "1";
    private bool _airOnlyChartUnavailable;
    private ID3D12PipelineState* _skyAirOnlyChartCompute;
    private bool _recordedAirOnlyChart;
    private bool _submittedAirOnlyChart;
    internal ulong SkyAirOnlyChartDispatchesForTests { get; private set; }
    private bool _parallelSkyChartUnavailable;
    private bool _parallelSkyChartPrewarmAttempted;
    private ID3D12PipelineState* _skyParallelExteriorCompute;
    private bool _recordedParallelSkyChart;
    private readonly bool _enableSkySplitDraw = Environment.GetEnvironmentVariable("GROUNDWORK_SKY_SPLIT_DRAW") == "1";

    private const int SkyVrsTileSize = 16;
    private const int SkyVrsGroupSize = 8;
    private const int SkyVrsMaximumWidth = 1920;
    private const int SkyVrsMaximumHeight = 1080;
    private const int SkyVrsSrvDescriptorIndex = AtlasResourceCount + 2;
    private const int SkyVrsUavDescriptorIndex = SkyVrsSrvDescriptorIndex + 1;
    private const int SkyVrsInvalidArgument = unchecked((int)0x80070057);
    private static readonly Lock SkyVrsLeaseGate = new();
    private static bool _skyVrsImageLeased;
    private bool? _supportsAdaptiveSkyRates;
    private ID3D12RootSignature* _skyFineTileRoot;
    private ID3D12PipelineState* _skyFineTileGraphics;
    private ID3D12PipelineState* _skyExteriorFineTileGraphics;
    private ID3D12PipelineState* _skyAdaptiveRateGraphics;
    private ID3D12PipelineState* _skyExteriorAdaptiveRateGraphics;
    private ID3D12RootSignature* _skyVrsRoot;
    private ID3D12PipelineState* _skyVrsPipeline;
    private ID3D12Resource* _skyVrsImage;
    private ulong _skyVrsBytes;
    private bool _skyVrsUnavailable;
    private bool _skyRateGraphicsUnavailable;
    private bool _publishedSkyVrs;
    private bool _recordedSkyVrs;
    private bool _recordedSkyVrsDispatch;
    private SkyConstants _recordedSkyVrsInputs;
    private SkyConstants _submittedSkyVrsInputs;
    private bool _hasSubmittedSkyVrsInputs;
    private bool _recordedSkyVrsAirOnlyChart;
    private bool _submittedSkyVrsAirOnlyChart;

    private ID3D12RootSignature* _skyPrefilterComputeRoot;
    private ID3D12RootSignature* _skyPrefilterGraphicsRoot;
    private ID3D12PipelineState* _skyPrefilterGraphics;
    private ID3D12PipelineState* _skyExteriorPrefilterGraphics;
    private ID3D12PipelineState* _skyPrefilterCompute;
    private ID3D12PipelineState* _skyExteriorPrefilterCompute;
    private ID3D12DescriptorHeap* _skyPrefilterDescriptors;
    private ID3D12Resource* _skyPrefilterFields;
    private ulong _skyPrefilterBytes;
    private bool _skyPrefilterUnavailable;
    private bool _skyPrefilterGraphicsUnavailable;
    private bool _skyPrefilterGraphicsRootUnavailable;
    private bool _recordedSkyPrefilter;
    private bool _recordedSkyExteriorPrefilter;
    private bool _publishedSkyPrefilter;
    private bool _publishedSkyExteriorPrefilter;
    private SkyConstants _recordedPrefilterInputs;
    private SkyConstants _submittedPrefilterInputs;
    private bool _recordedSkyPrefilterDispatch;
    private bool _hasSubmittedPrefilterInputs;
    private bool _submittedSkyExteriorPrefilter;
    private bool _recordedSkyDecodeReuse;
    // Compute-only flag; never publish it in chart, graphics, or VRS inputs.
    private const uint SkyChartOnlyFlag = 1u << 31;

    internal ulong SkyVrsBytesForTests => _skyVrsBytes;
    internal ulong SkyVrsDispatchesForTests { get; private set; }

    internal ulong SkyPrefilterDispatchesForTests { get; private set; }
    internal ulong SkyParallelChartDispatchesForTests { get; private set; }
    internal nint SkyParallelChartPipelineForTests => (nint)_skyParallelExteriorCompute;
    internal ulong SkyPrefilterReusesForTests { get; private set; }
    internal ulong SkyPrefilterDecodeReusesForTests { get; private set; }
    internal ulong SkyExteriorChartDrawsForTests { get; private set; }
    internal ulong SkyAdaptiveSingleDrawsForTests { get; private set; }
    internal (nint Interior, nint Exterior) SkyPrefilterGraphicsForTests =>
        ((nint)_skyPrefilterGraphics, (nint)_skyExteriorPrefilterGraphics);
    internal nint SkyPrefilterComputeForTests => (nint)_skyPrefilterCompute;
    internal nint SkyPrefilterGraphicsRootForTests => (nint)_skyPrefilterGraphicsRoot;
    internal (nint Interior, nint Exterior) SkyRateGraphicsForTests =>
        ((nint)_skyAdaptiveRateGraphics, (nint)_skyExteriorAdaptiveRateGraphics);
    internal (nint Root, nint Compute, nint Image) SkyClassifierForTests =>
        ((nint)_skyVrsRoot, (nint)_skyVrsPipeline, (nint)_skyVrsImage);

    private ID3D12GraphicsCommandList5* BindSkyAtlasPrefilter(ID3D12GraphicsCommandList* commands,
        GpuTarget target, in SkyConstants constants, ref ShadowTimingLayout timingLayout,
        bool fused = false, bool fallbackAtlas = false)
    {
        _recordedSkyVrs = false;
        _recordedSkyMeshCorrection = false;
        _recordedParallelSkyChart = false;
        _recordedAirOnlyChart = false;
        if (!_enableSkyAtlasPrefilter || _skyPrefilterUnavailable)
            return null;

        var eye = new Vector3(constants.EyeOuter.X, constants.EyeOuter.Y, constants.EyeOuter.Z);
        float radiusSquared = eye.LengthSquared();
        float inner = constants.EyeOuter.W - 0.0001f;
        float outer = constants.EyeOuter.W + 0.0001f;
        bool exterior = radiusSquared > outer * outer;
        // Near the atmosphere shell, the original geometry handles rounding
        // at either side of a subpixel intersection.
        if ((!exterior && radiusSquared >= inner * inner) || !TryPrepareSkyAtlasPrefilter())
            return null;
        // Warm only after the first opted-in near owner already needs this
        // root/resources. A later far owner borrows the immutable session PSO.
        if (_enableParallelSkyChart && _session is not null && !exterior && !_parallelSkyChartPrewarmAttempted)
        {
            _parallelSkyChartPrewarmAttempted = true;
            _ = TryPrepareParallelSkyChart();
        }
        var rates = AcquireSkyVrsCommands(commands, target);
        try
        {
            if (rates != null && (!TryPrepareSkyVrs() || (!fused && !TryPrepareSkyRateGraphics())))
            {
                Release(rates);
                rates = null;
            }
            if (fused && rates == null)
                return null;
            // Fused and adaptive draws never bind the full-rate graphics pair.
            // Prepare it before recording any chart work only when needed.
            if (!fused && rates == null && !TryPrepareSkyPrefilterGraphics())
                return null;

            RecordAndBindSkyAtlas(commands, target, constants, rates, exterior, fused, fallbackAtlas, ref timingLayout);
            var bound = rates;
            rates = null;
            return bound;
        }
        finally
        {
            Release(rates);
        }
    }

    private void RecordAndBindSkyAtlas(ID3D12GraphicsCommandList* commands, GpuTarget target,
        in SkyConstants constants, ID3D12GraphicsCommandList5* rates, bool exterior, bool fused, bool fallbackAtlas,
        ref ShadowTimingLayout timingLayout)
    {
        // Exterior uses this word for viewport width. Interior includes the fallback
        // atlas opt-in in the same cache key as the chart's other compute inputs.
        var chartInputs = constants with
        {
            Padding = exterior && SupportsAdaptiveSkyRates() ? (uint)target.Width : fallbackAtlas ? 1u : 0u,
        };
        var chartReadState = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
        if (SupportsAdaptiveSkyRates())
            chartReadState |= D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;

        ObserveUse(_skyPrefilterFields);
        var heap = _skyPrefilterDescriptors;
        commands->SetDescriptorHeaps(1, &heap);
        var uav = heap->GetGPUDescriptorHandleForHeapStart();
        var srv = uav;
        var descriptorIncrement = _device->GetDescriptorHandleIncrementSize(
            D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        srv.ptr += descriptorIncrement;
        _recordedSkyPrefilterDispatch = !_hasSubmittedPrefilterInputs ||
            !SamePrefilterInputs(in _submittedPrefilterInputs, in chartInputs);
        _recordedSkyDecodeReuse = _recordedSkyPrefilterDispatch && !exterior &&
            _hasSubmittedPrefilterInputs && !_submittedSkyExteriorPrefilter &&
            SamePrefilterDecodeInputs(in _submittedPrefilterInputs, in chartInputs);
        if (_recordedSkyPrefilterDispatch)
        {
            if (_hasSubmittedPrefilterInputs)
                RecordTransition(commands, _skyPrefilterFields, chartReadState,
                    D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS);

            // The fallback-atlas helper contains its own 64-thread barriers.
            // Keep that independent experimental path on the serial shader.
            _recordedParallelSkyChart = _enableParallelSkyChart && exterior && !fallbackAtlas && TryPrepareParallelSkyChart();
            _recordedAirOnlyChart = _enableAirOnlyChart && !exterior && !fallbackAtlas &&
                IsWithinAirOnlySurfaceLayer(in chartInputs) && TryPrepareAirOnlyChart();
            var compute = _recordedAirOnlyChart ? _skyAirOnlyChartCompute : _recordedParallelSkyChart
                ? _skyParallelExteriorCompute
                : exterior ? _skyExteriorPrefilterCompute : _skyPrefilterCompute;
            commands->SetPipelineState(compute);
            commands->SetComputeRootSignature(_skyPrefilterComputeRoot);
            var computeInputs = chartInputs;
            if (_recordedSkyDecodeReuse)
                computeInputs = computeInputs with { FallbackMask = computeInputs.FallbackMask | SkyChartOnlyFlag };
            commands->SetComputeRoot32BitConstants(0, SkyConstantCount, &computeInputs, 0);
            commands->SetComputeRootDescriptorTable(1, uav);
            commands->SetComputeRootDescriptorTable(2, srv);
            var groupWidth = exterior && !_recordedParallelSkyChart ? SkyAtlasExteriorChartGroupWidth : SkyAtlasInteriorChartGroupWidth;
            var groupHeight = _recordedParallelSkyChart ? SkyParallelChartGroupHeight : SkyAtlasChartGroupHeight;
            var timing = _terrainTiming is { MeasuresComputeEdges: true } atlasTiming ? atlasTiming : null;
            if (timing is not null)
                timingLayout.AtlasDispatchStart = timing.Stamp(commands, ref timingLayout);
            commands->Dispatch(SkyAtlasSliceWidth / groupWidth,
                (uint)(SkyAtlasChartHeight / groupHeight), 1);
            if (timing is not null)
                timingLayout.AtlasDispatchEnd = timing.Stamp(commands, ref timingLayout);
            RecordTransition(commands, _skyPrefilterFields, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
                chartReadState);
            _recordedPrefilterInputs = chartInputs;
        }
        var vrsUav = uav;
        vrsUav.ptr += (ulong)SkyVrsUavDescriptorIndex * descriptorIncrement;
        if (rates != null)
            RecordSkyVrs(commands, target, in constants, exterior,
                _recordedSkyPrefilterDispatch ? _recordedAirOnlyChart : _submittedAirOnlyChart,
                vrsUav, srv, rates, fused, ref timingLayout);
        if (!fused)
        {
            var fullRate = exterior ? _skyExteriorPrefilterGraphics : _skyPrefilterGraphics;
            var adaptiveRate = exterior ? _skyExteriorAdaptiveRateGraphics : _skyAdaptiveRateGraphics;
            commands->SetPipelineState(rates == null ? fullRate : adaptiveRate);
            commands->SetGraphicsRootSignature(_skyPrefilterGraphicsRoot);
            commands->SetGraphicsRootDescriptorTable(2, srv);
        }
        _recordedSkyPrefilter = true;
        _recordedSkyExteriorPrefilter = exterior;
    }

    private const D3D12_RESOURCE_STATES SkyVrsReadState =
        D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_SHADING_RATE_SOURCE |
        D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;

    private bool CanBindSkyVrs(GpuTarget target) => SupportsAdaptiveSkyRates() && !_skyVrsUnavailable &&
        target.Width is > 0 and <= SkyVrsMaximumWidth && target.Height is > 0 and <= SkyVrsMaximumHeight &&
        // Coarse blocks require complete 4x4 footprints at viewport edges.
        (target.Width & 3) == 0 && (target.Height & 3) == 0;

    private ID3D12GraphicsCommandList5* AcquireSkyVrsCommands(ID3D12GraphicsCommandList* commands, GpuTarget target)
    {
        if (!CanBindSkyVrs(target))
            return null;

        ID3D12GraphicsCommandList5* rates = null;
        if (commands->QueryInterface(__uuidof<ID3D12GraphicsCommandList5>(), (void**)&rates).Value < 0)
        {
            _skyVrsUnavailable = true;
            return null;
        }
        return rates;
    }

    private void RecordSkyVrs(ID3D12GraphicsCommandList* commands, GpuTarget target,
        in SkyConstants constants, bool exterior, bool airOnlyChart, D3D12_GPU_DESCRIPTOR_HANDLE uav, D3D12_GPU_DESCRIPTOR_HANDLE srv,
        ID3D12GraphicsCommandList5* rates, bool fused, ref ShadowTimingLayout timingLayout)
    {
        ObserveUse(_skyVrsImage);
        // Include the render extent, which the chart's aspect alone does not identify.
        var inputs = AdaptiveSkyGraphicsInputs(constants, target) with { FallbackMask = exterior ? 1u : 0u };
        // The classifier reads chart validity as well as optical inputs. Its
        // cached rates must describe the chart actually resident on the queue.
        _recordedSkyVrsDispatch = NeedsSkyVrsDispatch(in inputs, airOnlyChart);
        if (_recordedSkyVrsDispatch)
        {
            if (_hasSubmittedSkyVrsInputs)
                RecordTransition(commands, _skyVrsImage, SkyVrsReadState,
                    D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
            commands->SetPipelineState(_skyVrsPipeline);
            commands->SetComputeRootSignature(_skyVrsRoot);
            commands->SetComputeRoot32BitConstants(0, SkyConstantCount, &inputs, 0);
            commands->SetComputeRootDescriptorTable(1, uav);
            commands->SetComputeRootDescriptorTable(2, srv);
            var tilesX = DivideRoundUp((uint)target.Width, SkyVrsTileSize);
            var tilesY = DivideRoundUp((uint)target.Height, SkyVrsTileSize);
            var timing = _terrainTiming is { MeasuresComputeEdges: true } vrsTiming ? vrsTiming : null;
            if (timing is not null)
                timingLayout.VrsDispatchStart = timing.Stamp(commands, ref timingLayout);
            commands->Dispatch(DivideRoundUp(tilesX, SkyVrsGroupSize), DivideRoundUp(tilesY, SkyVrsGroupSize), 1);
            if (timing is not null)
                timingLayout.VrsDispatchEnd = timing.Stamp(commands, ref timingLayout);
            RecordTransition(commands, _skyVrsImage, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS,
                SkyVrsReadState);
            _recordedSkyVrsInputs = inputs;
            _recordedSkyVrsAirOnlyChart = airOnlyChart;
        }

        if (!fused)
            BindSkyRasterRates(rates, fused: false);
        _recordedSkyVrs = true;
    }

    private bool NeedsSkyVrsDispatch(in SkyConstants inputs, bool airOnlyChart) =>
        !_hasSubmittedSkyVrsInputs || _submittedSkyVrsAirOnlyChart != airOnlyChart ||
        !SamePrefilterInputs(in _submittedSkyVrsInputs, in inputs);

    private void BindSkyRasterRates(ID3D12GraphicsCommandList5* rates, bool fused)
    {
        var combiners = stackalloc D3D12_SHADING_RATE_COMBINER[2]
        {
            fused ? D3D12_SHADING_RATE_COMBINER.D3D12_SHADING_RATE_COMBINER_OVERRIDE :
                D3D12_SHADING_RATE_COMBINER.D3D12_SHADING_RATE_COMBINER_PASSTHROUGH,
            fused ? D3D12_SHADING_RATE_COMBINER.D3D12_SHADING_RATE_COMBINER_MIN :
                D3D12_SHADING_RATE_COMBINER.D3D12_SHADING_RATE_COMBINER_OVERRIDE,
        };
        rates->RSSetShadingRate(D3D12_SHADING_RATE.D3D12_SHADING_RATE_1X1, combiners);
        rates->RSSetShadingRateImage(_skyVrsImage);
    }

    private void DrawSkyFineTiles(ID3D12GraphicsCommandList* commands, GpuTarget target,
        in SkyConstants graphicsInputs)
    {
        // GpuSky unbinds the rate image before reading it as a shader resource.
        var srv = _skyPrefilterDescriptors->GetGPUDescriptorHandleForHeapStart();
        srv.ptr += _device->GetDescriptorHandleIncrementSize(
            D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        commands->SetGraphicsRootSignature(_skyFineTileRoot);
        commands->SetGraphicsRootDescriptorTable(2, srv);
        fixed (SkyConstants* inputs = &graphicsInputs)
            commands->SetGraphicsRoot32BitConstants(0, SkyConstantCount, inputs, 0);
        var tileCount = DivideRoundUp((uint)target.Width, SkyVrsTileSize) *
            DivideRoundUp((uint)target.Height, SkyVrsTileSize);
        if (!TryRecordSkyMeshCorrection(commands, tileCount))
        {
            commands->SetPipelineState(_recordedSkyExteriorPrefilter ? _skyExteriorFineTileGraphics : _skyFineTileGraphics);
            RecordSkyDraw(commands, tileCount);
        }
    }

    private static uint DivideRoundUp(uint value, uint divisor) => (value + divisor - 1) / divisor;

    // Adaptive PSOs and their classifier agree on Star.zw = width, height.
    // The original chart compute and full-rate PS keep their existing ABI.
    private static SkyConstants AdaptiveSkyGraphicsInputs(in SkyConstants constants, GpuTarget target) =>
        constants with { TargetHeight = (uint)target.Width, Padding = (uint)target.Height };

    private bool SupportsAdaptiveSkyRates()
    {
        if (_supportsAdaptiveSkyRates is { } supported)
            return supported;
        if (_retirementHooks?.DisableSkyAdaptiveRates == true)
        {
            _supportsAdaptiveSkyRates = false;
            return false;
        }

        D3D12_FEATURE_DATA_D3D12_OPTIONS precision = default;
        D3D12_FEATURE_DATA_D3D12_OPTIONS6 options = default;
        var shader = new D3D12_FEATURE_DATA_SHADER_MODEL { HighestShaderModel = D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_4 };
        var format = new D3D12_FEATURE_DATA_FORMAT_SUPPORT { Format = DXGI_FORMAT.DXGI_FORMAT_R8_UINT };
        supported = _device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_D3D12_OPTIONS, &precision,
                (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS)).Value >= 0 && precision.DoublePrecisionFloatShaderOps &&
            _device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_D3D12_OPTIONS6, &options,
                (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS6)).Value >= 0 &&
            options.VariableShadingRateTier >= D3D12_VARIABLE_SHADING_RATE_TIER.D3D12_VARIABLE_SHADING_RATE_TIER_2 &&
            options.ShadingRateImageTileSize == SkyVrsTileSize && options.AdditionalShadingRatesSupported &&
            _device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_SHADER_MODEL, &shader,
                (uint)sizeof(D3D12_FEATURE_DATA_SHADER_MODEL)).Value >= 0 &&
            shader.HighestShaderModel >= D3D_SHADER_MODEL.D3D_SHADER_MODEL_6_4 &&
            _device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_FORMAT_SUPPORT, &format,
                (uint)sizeof(D3D12_FEATURE_DATA_FORMAT_SUPPORT)).Value >= 0 &&
            (format.Support2 & D3D12_FORMAT_SUPPORT2.D3D12_FORMAT_SUPPORT2_UAV_TYPED_STORE) != 0;
        _supportsAdaptiveSkyRates = supported;
        return supported;
    }

    private bool TryPrepareSkyVrs()
    {
        if (_skyVrsImage != null)
            return true;

        // Fixed metadata extent. Only texels covering the current viewport participate.
        var texture = Texture((int)DivideRoundUp(SkyVrsMaximumWidth, SkyVrsTileSize),
            (int)DivideRoundUp(SkyVrsMaximumHeight, SkyVrsTileSize), DXGI_FORMAT.DXGI_FORMAT_R8_UINT,
            D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS);
        var bytes = _device->GetResourceAllocationInfo(1, 1, &texture).SizeInBytes;
        if (bytes == 0 || bytes > 64UL * 1024)
        {
            _skyVrsUnavailable = true;
            return false;
        }
        lock (SkyVrsLeaseGate)
        {
            // Reserve one rate image across overlapping renderer owners, including
            // the headroom needed by the shared atlas while it still has staging.
            if (_skyVrsImageLeased || !D3D12SharedSkyTable.TryReserveTransient(bytes))
                return false;
            _skyVrsImageLeased = true;
            _skyVrsBytes = bytes;
        }

        try
        {
            _skyVrsImage = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, texture,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
            ObserveResource(_skyVrsImage, D3D12ResourceOwner.Texture, bytes);
            var handle = _skyPrefilterDescriptors->GetCPUDescriptorHandleForHeapStart();
            var increment = _device->GetDescriptorHandleIncrementSize(
                D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
            handle.ptr += (nuint)SkyVrsSrvDescriptorIndex * increment;
            var rateView = new D3D12_SHADER_RESOURCE_VIEW_DESC
            {
                Format = texture.Format,
                ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
                Shader4ComponentMapping = 5768,
                Texture2D = new() { MipLevels = 1 },
            };
            _device->CreateShaderResourceView(_skyVrsImage, &rateView, handle);
            handle.ptr += increment;
            var uav = new D3D12_UNORDERED_ACCESS_VIEW_DESC
            {
                Format = texture.Format,
                ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D,
            };
            _device->CreateUnorderedAccessView(_skyVrsImage, null, &uav, handle);
            PrepareSkyClassifier();
            return true;
        }
        catch (GpuNativeException error) when (error.HResult is (TextureOutOfMemory or TextureUnsupported or SkyVrsInvalidArgument) && !IsRemoved)
        {
            ReleaseSkyVrs();
            _skyVrsUnavailable = true;
            return false;
        }
        catch
        {
            ReleaseSkyVrs();
            throw;
        }
    }

    private bool TryPrepareSkyAtlasPrefilter()
    {
        if (_skyPrefilterFields != null)
            return true;

        var texture = Texture(SkyAtlasSliceWidth, SkyAtlasSliceHeight, DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT,
            D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS);
        var bytes = _device->GetResourceAllocationInfo(1, 1, &texture).SizeInBytes;
        if (!D3D12SharedSkyTable.TryReserveTransient(bytes))
            return false;
        _skyPrefilterBytes = bytes;

        try
        {
            _skyPrefilterFields = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, texture,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS);
            ObserveResource(_skyPrefilterFields, D3D12ResourceOwner.Texture, bytes);
            var heapDescription = new D3D12_DESCRIPTOR_HEAP_DESC
            {
                Type = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV,
                NumDescriptors = (uint)(AtlasResourceCount + (SupportsAdaptiveSkyRates() ? 4 : 2)),
                Flags = D3D12_DESCRIPTOR_HEAP_FLAGS.D3D12_DESCRIPTOR_HEAP_FLAG_SHADER_VISIBLE,
            };
            fixed (ID3D12DescriptorHeap** heap = &_skyPrefilterDescriptors)
                Check(_device->CreateDescriptorHeap(&heapDescription, __uuidof<ID3D12DescriptorHeap>(), (void**)heap),
                    "Create sky atlas prefilter descriptors");
            var increment = _device->GetDescriptorHandleIncrementSize(heapDescription.Type);
            var handle = _skyPrefilterDescriptors->GetCPUDescriptorHandleForHeapStart();
            var uav = new D3D12_UNORDERED_ACCESS_VIEW_DESC
            {
                Format = texture.Format,
                ViewDimension = D3D12_UAV_DIMENSION.D3D12_UAV_DIMENSION_TEXTURE2D,
            };
            _device->CreateUnorderedAccessView(_skyPrefilterFields, null, &uav, handle);
            for (int i = 0; i < AtlasResourceCount; i++)
            {
                handle.ptr += increment;
                var atlas = (ID3D12Resource*)_skyAtlasResources[i];
                var view = CreateAtlasView(i, atlas->GetDesc().Format);
                _device->CreateShaderResourceView(atlas, &view, handle);
            }
            handle.ptr += increment;
            var srv = new D3D12_SHADER_RESOURCE_VIEW_DESC
            {
                Format = texture.Format,
                ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
                Shader4ComponentMapping = 5768,
                Texture2D = new() { MipLevels = 1 },
            };
            _device->CreateShaderResourceView(_skyPrefilterFields, &srv, handle);
            PrepareSkyPrefilterPipelines();
            return true;
        }
        catch (GpuNativeException error) when (error.HResult is (TextureOutOfMemory or TextureUnsupported) && !IsRemoved)
        {
            ReleaseSkyAtlasPrefilter();
            _skyPrefilterUnavailable = true;
            return false;
        }
        catch
        {
            ReleaseSkyAtlasPrefilter();
            throw;
        }
    }

    private void PrepareSkyClassifier()
    {
        Span<nint> objects = stackalloc nint[2];
        if (_session?.TryAcquireAtlasPipelines(_device, Classifier, objects) == true)
        {
            _skyVrsRoot = (ID3D12RootSignature*)objects[0];
            _skyVrsPipeline = (ID3D12PipelineState*)objects[1];
            return;
        }
        _skyVrsRoot = CreateSkyLookupRoot(AtlasResourceCount + 1, computeSampler: true);
        _skyVrsPipeline = CreateSkyPrefilterComputePipeline(_skyVrsRoot, "Preview.SkyClassifyAdaptiveRate.cs.dxil");
        _session?.RetainAtlasPipelines(_device, Classifier, [(nint)_skyVrsRoot, (nint)_skyVrsPipeline]);
    }

    private bool TryPrepareSkyRateGraphics()
    {
        if (_skyRateGraphicsUnavailable)
            return false;
        if (_skyAdaptiveRateGraphics != null)
            return true;
        if (!TryPrepareSkyPrefilterGraphicsRoot())
            return false;
        try
        {
            if (_enableSkySplitDraw)
            {
                PrepareSkyRatePipelines();
                if (Environment.GetEnvironmentVariable("GROUNDWORK_SKY_DIAGNOSTIC_NO_MESH") != "1")
                    TryPrepareSkyMeshCorrection();
            }
            else
                PrepareSkySingleDrawRatePipelines();
            return true;
        }
        catch (GpuNativeException error) when (error.HResult is (TextureOutOfMemory or TextureUnsupported or SkyVrsInvalidArgument) && !IsRemoved)
        {
            // Earlier fused submissions may still reference the classifier/image.
            ReleaseSkyRateGraphics();
            _skyRateGraphicsUnavailable = true;
            return false;
        }
        catch
        {
            ReleaseSkyRateGraphics();
            throw;
        }
    }

    private ID3D12PipelineState* CreateSkyRateGraphics(bool exterior, bool singleDraw)
    {
        if (_retirementHooks?.SkyRateGraphicsCreationFailure?.Invoke(exterior) is { } failure)
            Check(failure, "Injected adaptive sky graphics creation");
        return CreateFramePipeline(_skyPrefilterGraphicsRoot, sky: true,
            skySolarTable: true, skyAtlasPrefilter: true, skyExteriorPrefilter: exterior,
            skyAdaptiveRate: true, skyAdaptiveSingleDraw: singleDraw);
    }

    private void PrepareSkyRatePipelines()
    {
        Span<nint> objects = stackalloc nint[5];
        if (_session?.TryAcquireAtlasPipelines(_device, Rates, objects) == true)
        {
            _skyFineTileRoot = (ID3D12RootSignature*)objects[0];
            _skyAdaptiveRateGraphics = (ID3D12PipelineState*)objects[1];
            _skyExteriorAdaptiveRateGraphics = (ID3D12PipelineState*)objects[2];
            _skyFineTileGraphics = (ID3D12PipelineState*)objects[3];
            _skyExteriorFineTileGraphics = (ID3D12PipelineState*)objects[4];
            return;
        }

        _skyAdaptiveRateGraphics = CreateSkyRateGraphics(exterior: false, singleDraw: false);
        _skyExteriorAdaptiveRateGraphics = CreateSkyRateGraphics(exterior: true, singleDraw: false);
        _skyFineTileRoot = CreateSkyLookupRoot(AtlasResourceCount + 2);
        _skyFineTileGraphics = CreateFramePipeline(_skyFineTileRoot, sky: true,
            skySolarTable: true, skyAtlasPrefilter: true, skyFineTile: true);
        _skyExteriorFineTileGraphics = CreateFramePipeline(_skyFineTileRoot, sky: true,
            skySolarTable: true, skyAtlasPrefilter: true, skyExteriorPrefilter: true, skyFineTile: true);
        _session?.RetainAtlasPipelines(_device, Rates, [(nint)_skyFineTileRoot,
            (nint)_skyAdaptiveRateGraphics, (nint)_skyExteriorAdaptiveRateGraphics,
            (nint)_skyFineTileGraphics, (nint)_skyExteriorFineTileGraphics]);
    }

    private void PrepareSkySingleDrawRatePipelines()
    {
        Span<nint> objects = stackalloc nint[2];
        if (_session?.TryAcquireAtlasPipelines(_device, SingleDrawRates, objects) == true)
        {
            _skyAdaptiveRateGraphics = (ID3D12PipelineState*)objects[0];
            _skyExteriorAdaptiveRateGraphics = (ID3D12PipelineState*)objects[1];
            return;
        }

        _skyAdaptiveRateGraphics = CreateSkyRateGraphics(exterior: false, singleDraw: true);
        _skyExteriorAdaptiveRateGraphics = CreateSkyRateGraphics(exterior: true, singleDraw: true);
        _session?.RetainAtlasPipelines(_device, SingleDrawRates,
            [(nint)_skyAdaptiveRateGraphics, (nint)_skyExteriorAdaptiveRateGraphics]);
    }

    private void PrepareSkyPrefilterPipelines()
    {
        Span<nint> objects = stackalloc nint[3];
        if (_session?.TryAcquireAtlasPipelines(_device, Prefilter, objects) == true)
        {
            _skyPrefilterComputeRoot = (ID3D12RootSignature*)objects[0];
            _skyPrefilterCompute = (ID3D12PipelineState*)objects[1];
            _skyExteriorPrefilterCompute = (ID3D12PipelineState*)objects[2];
            return;
        }

        _skyPrefilterComputeRoot = CreateSkyLookupRoot(AtlasResourceCount, computeSampler: true);
        _skyPrefilterCompute = CreateSkyPrefilterComputePipeline(_skyPrefilterComputeRoot, "Preview.SkyAtlasPrefilter.cs.dxil");
        _skyExteriorPrefilterCompute = CreateSkyPrefilterComputePipeline(_skyPrefilterComputeRoot, "Preview.SkyExteriorPrefilter.cs.dxil");
        _session?.RetainAtlasPipelines(_device, Prefilter, [(nint)_skyPrefilterComputeRoot,
            (nint)_skyPrefilterCompute, (nint)_skyExteriorPrefilterCompute]);
    }

    private bool TryPrepareSkyPrefilterGraphicsRoot()
    {
        if (_skyPrefilterGraphicsRootUnavailable)
            return false;
        if (_skyPrefilterGraphicsRoot != null)
            return true;
        Span<nint> objects = stackalloc nint[1];
        if (_session?.TryAcquireAtlasPipelines(_device, PrefilterGraphicsRoot, objects) == true)
        {
            _skyPrefilterGraphicsRoot = (ID3D12RootSignature*)objects[0];
            return true;
        }
        try
        {
            if (_retirementHooks?.SkyPrefilterGraphicsRootCreationFailure?.Invoke() is { } failure)
                Check(failure, "Injected standalone sky root creation");
            _skyPrefilterGraphicsRoot = CreateSkyLookupRoot(AtlasResourceCount + 1);
            _session?.RetainAtlasPipelines(_device, PrefilterGraphicsRoot, [(nint)_skyPrefilterGraphicsRoot]);
            return true;
        }
        catch (GpuNativeException error) when (error.HResult is (TextureOutOfMemory or TextureUnsupported or SkyVrsInvalidArgument) && !IsRemoved)
        {
            Release(_skyPrefilterGraphicsRoot);
            _skyPrefilterGraphicsRoot = null;
            _skyPrefilterGraphicsRootUnavailable = true;
            return false;
        }
        catch
        {
            Release(_skyPrefilterGraphicsRoot);
            _skyPrefilterGraphicsRoot = null;
            throw;
        }
    }

    private bool TryPrepareSkyPrefilterGraphics()
    {
        if (_skyPrefilterGraphicsUnavailable)
            return false;
        if (_skyPrefilterGraphics != null)
            return true;
        if (!TryPrepareSkyPrefilterGraphicsRoot())
            return false;
        Span<nint> objects = stackalloc nint[2];
        if (_session?.TryAcquireAtlasPipelines(_device, PrefilterGraphics, objects) == true)
        {
            _skyPrefilterGraphics = (ID3D12PipelineState*)objects[0];
            _skyExteriorPrefilterGraphics = (ID3D12PipelineState*)objects[1];
            return true;
        }
        try
        {
            if (_retirementHooks?.SkyPrefilterGraphicsCreationFailure?.Invoke(false) is { } interiorFailure)
                Check(interiorFailure, "Injected interior prefilter graphics creation");
            _skyPrefilterGraphics = CreateFramePipeline(_skyPrefilterGraphicsRoot, sky: true,
                skySolarTable: true, skyAtlasPrefilter: true);
            if (_retirementHooks?.SkyPrefilterGraphicsCreationFailure?.Invoke(true) is { } exteriorFailure)
                Check(exteriorFailure, "Injected exterior prefilter graphics creation");
            _skyExteriorPrefilterGraphics = CreateFramePipeline(_skyPrefilterGraphicsRoot, sky: true,
                skySolarTable: true, skyAtlasPrefilter: true, skyExteriorPrefilter: true);
            _session?.RetainAtlasPipelines(_device, PrefilterGraphics,
                [(nint)_skyPrefilterGraphics, (nint)_skyExteriorPrefilterGraphics]);
            return true;
        }
        catch (GpuNativeException error) when (error.HResult is (TextureOutOfMemory or TextureUnsupported) && !IsRemoved)
        {
            // Preserve compute, roots and storage for adaptive/fused draws.
            Release(_skyPrefilterGraphics);
            Release(_skyExteriorPrefilterGraphics);
            _skyPrefilterGraphics = null;
            _skyExteriorPrefilterGraphics = null;
            _skyPrefilterGraphicsUnavailable = true;
            return false;
        }
        catch
        {
            Release(_skyPrefilterGraphics);
            Release(_skyExteriorPrefilterGraphics);
            _skyPrefilterGraphics = null;
            _skyExteriorPrefilterGraphics = null;
            throw;
        }
    }

    private bool TryPrepareParallelSkyChart()
    {
        if (_skyParallelExteriorCompute != null)
            return true;
        if (_parallelSkyChartUnavailable)
            return false;
        Span<nint> objects = stackalloc nint[1];
        if (_session?.TryAcquireAtlasPipelines(_device, ParallelChart, objects) == true)
        {
            _skyParallelExteriorCompute = (ID3D12PipelineState*)objects[0];
            return true;
        }
        try
        {
            _skyParallelExteriorCompute = CreateSkyPrefilterComputePipeline(_skyPrefilterComputeRoot,
                "Preview.SkyParallelExterior.cs.dxil");
            _session?.RetainAtlasPipelines(_device, ParallelChart,
                [(nint)_skyParallelExteriorCompute]);
            return true;
        }
        catch (GpuNativeException error) when (error.HResult is (TextureOutOfMemory or TextureUnsupported or SkyVrsInvalidArgument) && !IsRemoved)
        {
            Release(_skyParallelExteriorCompute);
            _skyParallelExteriorCompute = null;
            _parallelSkyChartUnavailable = true;
            try { Console.WriteLine($"SKY PARALLEL CHART unavailable: native pipeline {error.HResult:X8}; using the serial chart."); }
            catch (IOException) { }
            return false;
        }
    }

    private static bool IsWithinAirOnlySurfaceLayer(in SkyConstants constants)
    {
        var inverseHeight = constants.RayleighScale.W;
        var eye = new Vector3(constants.EyeOuter.X, constants.EyeOuter.Y, constants.EyeOuter.Z);
        var eyeSquared = Vector3.Dot(eye, eye);
        if (!float.IsFinite(inverseHeight) || inverseHeight <= 0 || !float.IsFinite(eyeSquared) || eyeSquared <= 1)
            return false;
        var layerRadius = 1f + 1f / inverseHeight;
        var layerSquared = layerRadius * layerRadius;
        return float.IsFinite(layerSquared) && eyeSquared <= layerSquared;
    }

    private bool TryPrepareAirOnlyChart()
    {
        if (_skyAirOnlyChartCompute != null)
            return true;
        if (_airOnlyChartUnavailable)
            return false;
        Span<nint> objects = stackalloc nint[1];
        if (_session?.TryAcquireAtlasPipelines(_device, AirOnlyChart, objects) == true)
        {
            _skyAirOnlyChartCompute = (ID3D12PipelineState*)objects[0];
            return true;
        }
        try
        {
            _skyAirOnlyChartCompute = CreateSkyPrefilterComputePipeline(_skyPrefilterComputeRoot,
                "Preview.SkyAirOnlyChart.cs.dxil");
            _session?.RetainAtlasPipelines(_device, AirOnlyChart,
                [(nint)_skyAirOnlyChartCompute]);
            return true;
        }
        catch (GpuNativeException error) when (error.HResult is (TextureOutOfMemory or TextureUnsupported or SkyVrsInvalidArgument) && !IsRemoved)
        {
            Release(_skyAirOnlyChartCompute);
            _skyAirOnlyChartCompute = null;
            _airOnlyChartUnavailable = true;
            try { Console.WriteLine($"SKY AIR ONLY CHART unavailable: native pipeline {error.HResult:X8}; using the serial chart."); }
            catch (IOException) { }
            return false;
        }
    }

    private ID3D12PipelineState* CreateSkyPrefilterComputePipeline(ID3D12RootSignature* root, string resource)
    {
        var shader = LoadShader(resource);
        fixed (byte* code = shader)
        {
            var pipeline = new D3D12_COMPUTE_PIPELINE_STATE_DESC
            {
                pRootSignature = root,
                CS = new() { pShaderBytecode = code, BytecodeLength = (nuint)shader.Length },
            };
            ID3D12PipelineState* state = null;
            Check(_device->CreateComputePipelineState(&pipeline, __uuidof<ID3D12PipelineState>(), (void**)&state),
                "Create sky atlas prefilter compute pipeline");
            return state;
        }
    }

    private static bool SamePrefilterInputs(in SkyConstants left, in SkyConstants right)
    {
        // Match the root constants verbatim, including the bit pattern of
        // floating-point inputs and the packed integer seed.
        fixed (SkyConstants* first = &left, second = &right)
            return new ReadOnlySpan<byte>(first, sizeof(SkyConstants))
                .SequenceEqual(new ReadOnlySpan<byte>(second, sizeof(SkyConstants)));
    }

    private static bool SamePrefilterDecodeInputs(in SkyConstants left, in SkyConstants right)
    {
        // Decoded atlas rows and the optional fallback slab use eye and optics.
        // Screen projection and stars belong to the full chart and VRS keys.
        static SkyConstants OpticalInputs(in SkyConstants value) => value with
        {
            ForwardTan = Vector4.Zero,
            RightAspect = Vector4.Zero,
            UpDisk = new Vector4(0, 0, 0, value.UpDisk.W),
            StarSeed = 0,
            TargetHeight = 0,
        };
        var first = OpticalInputs(in left);
        var second = OpticalInputs(in right);
        return SamePrefilterInputs(in first, in second);
    }

    private void PublishSkyAtlasPrefilter()
    {
        if (!_recordedSkyPrefilter)
            return;
        if (_recordedSkyPrefilterDispatch)
        {
            // The accepted command list writes this chart ahead of all future
            // lists on the same direct queue. A rejected recording never updates it.
            _submittedPrefilterInputs = _recordedPrefilterInputs;
            _submittedAirOnlyChart = _recordedAirOnlyChart;
            _hasSubmittedPrefilterInputs = true;
            SkyPrefilterDispatchesForTests++;
            if (_recordedAirOnlyChart && ++SkyAirOnlyChartDispatchesForTests == 1)
            {
                try { Console.WriteLine("SKY AIR ONLY CHART active within one Rayleigh scale height with air-only admission and unchanged exact ground-ray pixel fallback; grid64x176."); }
                catch (IOException) { }
            }
            if (_recordedParallelSkyChart && ++SkyParallelChartDispatchesForTests == 1)
            {
                try { Console.WriteLine("SKY PARALLEL CHART active for exterior views with eight ordered samples per virtual node."); }
                catch (IOException) { }
            }
            if (_recordedSkyDecodeReuse)
                SkyPrefilterDecodeReusesForTests++;
        }
        else
        {
            SkyPrefilterReusesForTests++;
        }
        // Exterior clears row 55, which belongs to the interior decode cache.
        // Only accepted submissions can change the resident texture's mode.
        _submittedSkyExteriorPrefilter = _recordedSkyExteriorPrefilter;
        if (_recordedSkyExteriorPrefilter)
        {
            SkyExteriorChartDrawsForTests++;
            if (!_publishedSkyExteriorPrefilter)
            {
                _publishedSkyExteriorPrefilter = true;
                try { Console.WriteLine("SKY EXTERIOR CHART active, sharing the private prefilter texture."); }
                catch (IOException) { }
            }
        }
        if (_recordedSkyVrs)
        {
            if (!_enableSkySplitDraw && !_recordedFusedTerrainSky)
                SkyAdaptiveSingleDrawsForTests++;
            if (_recordedSkyVrsDispatch)
            {
                // A rejected recording neither changes the resource state nor caches its inputs.
                SkyVrsDispatchesForTests++;
                _submittedSkyVrsInputs = _recordedSkyVrsInputs;
                _submittedSkyVrsAirOnlyChart = _recordedSkyVrsAirOnlyChart;
                _hasSubmittedSkyVrsInputs = true;
            }
            if (!_publishedSkyVrs)
            {
                _publishedSkyVrs = true;
                try
                {
                    Console.WriteLine($"SKY ADAPTIVE VRS active tier 2, {SkyVrsTileSize}px tiles, " +
                        $"R8_UINT {_submittedSkyVrsInputs.TargetHeight}x{_submittedSkyVrsInputs.Padding} viewport, " +
                        $"{_skyVrsBytes} native DEFAULT bytes, {(_recordedFusedTerrainSky ? "fused terrain/sky draw" :
                            _enableSkySplitDraw ? "split sky draw" : "single sky draw")}.");
                }
                catch (IOException) { }
            }
        }
        PublishSkyMeshCorrection();
        if (_publishedSkyPrefilter)
            return;
        _publishedSkyPrefilter = true;
        try { Console.WriteLine($"SKY SCATTERING PREFILTER active, native DEFAULT bytes {_skyPrefilterBytes}."); }
        catch (IOException) { }
    }

    private void ReleaseSkyRateGraphics()
    {
        ReleaseSkyMeshCorrection();
        Release(_skyFineTileGraphics);
        Release(_skyExteriorFineTileGraphics);
        Release(_skyFineTileRoot);
        _skyFineTileGraphics = null;
        _skyExteriorFineTileGraphics = null;
        _skyFineTileRoot = null;
        Release(_skyAdaptiveRateGraphics);
        Release(_skyExteriorAdaptiveRateGraphics);
        _skyAdaptiveRateGraphics = null;
        _skyExteriorAdaptiveRateGraphics = null;
    }

    private void ReleaseSkyVrs()
    {
        ReleaseSkyRateGraphics();
        Release(_skyVrsPipeline);
        Release(_skyVrsRoot);
        ReleaseObservedResource(_skyVrsImage);
        _skyVrsPipeline = null;
        _skyVrsRoot = null;
        _skyVrsImage = null;
        if (_skyVrsBytes != 0)
        {
            lock (SkyVrsLeaseGate)
            {
                D3D12SharedSkyTable.ReleaseTransient(_skyVrsBytes);
                _skyVrsBytes = 0;
                _skyVrsImageLeased = false;
            }
        }
        _hasSubmittedSkyVrsInputs = false;
        _submittedSkyVrsAirOnlyChart = false;
    }

    private void ReleaseSkyAtlasPrefilter()
    {
        Release(_skyAirOnlyChartCompute);
        _skyAirOnlyChartCompute = null;
        Release(_skyParallelExteriorCompute);
        _skyParallelExteriorCompute = null;
        ReleaseSkyVrs();
        Release(_skyPrefilterCompute);
        Release(_skyExteriorPrefilterCompute);
        Release(_skyPrefilterGraphics);
        Release(_skyExteriorPrefilterGraphics);
        Release(_skyPrefilterComputeRoot);
        Release(_skyPrefilterGraphicsRoot);
        Release(_skyPrefilterDescriptors);
        ReleaseObservedResource(_skyPrefilterFields);
        D3D12SharedSkyTable.ReleaseTransient(_skyPrefilterBytes);
        _skyPrefilterBytes = 0;
        _hasSubmittedPrefilterInputs = false;
        _submittedAirOnlyChart = false;
        _submittedSkyExteriorPrefilter = false;
        _recordedSkyDecodeReuse = false;
        _skyPrefilterCompute = null;
        _skyExteriorPrefilterCompute = null;
        _skyPrefilterGraphics = null;
        _skyExteriorPrefilterGraphics = null;
        _skyPrefilterComputeRoot = null;
        _skyPrefilterGraphicsRoot = null;
        _skyPrefilterDescriptors = null;
        _skyPrefilterFields = null;
    }
}
