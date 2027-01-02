using System.Numerics;
using Groundwork.Rendering.Materials;
using Groundwork.Rendering.Passes;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    private const uint VertexCount = 36;
    private const uint VertexStride = 3 * sizeof(float) + sizeof(uint);
    private const uint NormalVertexStride = VertexStride + sizeof(uint);
    private const uint FrameConstantCount = 40;
    private const uint ShadowConstantCount = 20;
    // The shadow descriptor table takes the 64th DWORD of the PBR shadow root signature.
    private const uint PbrConstantCount = FrameConstantCount + ShadowConstantCount + 3;
    private const int PipelineOutOfMemory = unchecked((int)0x8007000E);
    private ID3D12PipelineState* _normalPipeline;
    private ID3D12RootSignature* _pbrRoot;
    private ID3D12RootSignature* _pbrShadowRoot;
    private ID3D12PipelineState* _pbrPipeline;
    private ID3D12PipelineState* _pbrShadowPipeline;
    private bool _pbrUnavailable;
    private bool _pbrShadowUnavailable;
    private ID3D12RootSignature* _terrainAppearanceRoot;
    private ID3D12PipelineState* _terrainAppearancePipeline;
    private ID3D12PipelineState* _terrainAppearanceShadowPipeline;
    private ID3D12PipelineState* _terrainSingleAxisPipeline;
    private bool _terrainSingleAxisUnavailable;
    private readonly bool _skyInitializesColor;
    private bool _terrainAppearanceUnavailable;
    private bool _terrainAppearanceShadowUnavailable;

    private void CreatePipeline()
    {
        nint root = 0;
        Span<nint> pipelines = stackalloc nint[2];
        if (TryAcquirePeers(D3D12DeviceSession.AtlasPipelineSet.Terrain, new(ref root), pipelines))
        {
            _root = (ID3D12RootSignature*)root;
            _pipeline = (ID3D12PipelineState*)pipelines[0];
            _normalPipeline = (ID3D12PipelineState*)pipelines[1];
            return;
        }
        _root = CreateFrameRoot(FrameConstantCount, snowGround: true);
        _pipeline = CreateFramePipeline(_root, sky: false);
        _normalPipeline = CreateFramePipeline(_root, sky: false, normals: true);
        RetainTerrainPipelines();
    }

    // The first renderer creates its pipelines before the session knows the device, so it calls this again afterwards.
    private void RetainTerrainPipelines()
    {
        if (TerrainPipelineReadyForTests)
            RetainPeers(D3D12DeviceSession.AtlasPipelineSet.Terrain, [(nint)_root], [(nint)_pipeline, (nint)_normalPipeline]);
    }

    private bool TryPrepareTerrainPbr(RenderScene? scene, bool shadows)
    {
        if (scene?.TerrainMaterial is null || ActiveMeshGeometry is not { HasPackedNormals: true, HasGeneratedOrbitalNormals: false } ||
            FindTexture(_frameTexture) is not null)
            return false;
        return shadows
            ? TryPreparePbrVariant(shadows, ref _pbrShadowRoot, ref _pbrShadowPipeline, ref _pbrShadowUnavailable)
            : TryPreparePbrVariant(shadows, ref _pbrRoot, ref _pbrPipeline, ref _pbrUnavailable);
    }

    internal ulong TerrainSingleAxisBindingsForTests { get; private set; }

    private bool TryPrepareTerrainAppearance(bool shadows, bool prepareSingleAxis)
    {
        if (ActiveMeshGeometry is not { HasTerrainAppearance: true })
            return false;
        var ready = shadows
            ? TryPreparePbrVariant(shadows, ref _terrainAppearanceRoot, ref _terrainAppearanceShadowPipeline,
                ref _terrainAppearanceShadowUnavailable, terrainAppearance: true)
            : TryPreparePbrVariant(shadows, ref _terrainAppearanceRoot, ref _terrainAppearancePipeline,
                ref _terrainAppearanceUnavailable, terrainAppearance: true);
        if (ready && prepareSingleAxis && !shadows && !TerrainMipTailPreview && TwilightPreviewEnabledForTests &&
            ActiveMeshGeometry is { HasSingleAxisTerrainNormals: true })
            TryPreparePbrVariant(false, ref _terrainAppearanceRoot, ref _terrainSingleAxisPipeline,
                ref _terrainSingleAxisUnavailable, terrainAppearance: true, singleAxis: true);
        return ready;
    }

    private bool TryPreparePbrVariant(bool shadows, ref ID3D12RootSignature* root, ref ID3D12PipelineState* pipeline,
        ref bool unavailable, bool terrainAppearance = false, bool singleAxis = false)
    {
        if (pipeline != null)
            return true;
        if (unavailable)
            return false;

        ID3D12RootSignature* preparedRoot = null;
        try
        {
            if (terrainAppearance)
                EnsureFrameSrv();
            if (root == null)
                preparedRoot = terrainAppearance
                    ? CreateFrameRoot(FrameConstantCount + ShadowConstantCount, terrainAppearance: true, snowGround: true)
                    : CreateFrameRoot(PbrConstantCount, shadow: shadows, snowGround: true);
            if (!terrainAppearance)
                Check(_retirementHooks?.PbrPipelineCreationFailure?.Invoke(shadows) ?? 0, "Prepare terrain PBR pipeline");
            if (singleAxis)
                Check(_retirementHooks?.TerrainSingleAxisPipelineCreationFailure?.Invoke() ?? 0,
                    "Prepare single-axis terrain pipeline");
            pipeline = CreateFramePipeline(preparedRoot == null ? root : preparedRoot, sky: false, normals: true,
                shadow: shadows, terrainPbr: true, terrainAppearance: terrainAppearance, terrainSingleAxis: singleAxis);
            if (preparedRoot != null)
            {
                root = preparedRoot;
                preparedRoot = null;
            }
            return true;
        }
        catch (GpuNativeException error) when ((error.HResult == PipelineOutOfMemory ||
            terrainAppearance && error.HResult == TextureUnsupported) && !IsRemoved)
        {
            // This optional appearance can fall back without consuming a terrain retry. Cache the
            // failed variant for this device owner so later material-only frames do not retry it.
            unavailable = true;
            return false;
        }
        finally
        {
            Release(preparedRoot);
        }
    }

    private void ReleasePbrPipeline()
    {
        Release(_pbrShadowPipeline);
        Release(_pbrPipeline);
        Release(_pbrShadowRoot);
        Release(_pbrRoot);
        _pbrShadowPipeline = _pbrPipeline = null;
        _pbrShadowRoot = _pbrRoot = null;
    }

    private void ReleaseTerrainAppearancePipelines()
    {
        ReleasePropMaterialPipeline();
        Release(_terrainSingleAxisPipeline);
        _terrainSingleAxisPipeline = null;
        Release(_terrainAppearanceShadowPipeline);
        Release(_terrainAppearancePipeline);
        Release(_terrainAppearanceRoot);
        _terrainAppearanceShadowPipeline = _terrainAppearancePipeline = null;
        _terrainAppearanceRoot = null;
    }

    private ID3D12RootSignature* CreateFrameRoot(uint count, bool shadow = false, bool props = false,
        bool texture = false, bool terrainAppearance = false, bool fusedSky = false, bool propMaterials = false, bool snowGround = false,
        bool propWind = false)
    {
        var rootParameter = new D3D12_ROOT_PARAMETER
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_ALL,
        };
        rootParameter.Constants = new D3D12_ROOT_CONSTANTS { Num32BitValues = count };
        var litFusion = fusedSky && terrainAppearance;
        D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[6];
        parameters[0] = rootParameter;
        var range = new D3D12_DESCRIPTOR_RANGE
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV,
            NumDescriptors = 2,
        };
        parameters[1] = new D3D12_ROOT_PARAMETER
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &range },
        };
        var textureRange = new D3D12_DESCRIPTOR_RANGE
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV,
            NumDescriptors = 1,
            BaseShaderRegister = 4,
        };
        if (texture)
            parameters[2] = new D3D12_ROOT_PARAMETER
            {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
                ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
                DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &textureRange },
            };
        D3D12_DESCRIPTOR_RANGE* terrainRanges = stackalloc D3D12_DESCRIPTOR_RANGE[8];
        if (terrainAppearance)
        {
            terrainRanges[0] = range;
            terrainRanges[1] = textureRange with
            {
                NumDescriptors = MaxTextureSlots,
                OffsetInDescriptorsFromTableStart = FirstTextureDescriptor,
            };
            parameters[1].DescriptorTable = new() { NumDescriptorRanges = 2, pDescriptorRanges = terrainRanges };
            parameters[2] = new()
            {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV,
                ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_ALL,
                Descriptor = new() { ShaderRegister = 1 },
            };
        }
        if (props)
        {
            // Props that receive shadows read both maps.
            parameters[PropReceiverTable] = parameters[1];
            for (uint i = 1; i <= 2; i++)
                parameters[i] = new D3D12_ROOT_PARAMETER
                {
                    ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV,
                    ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_VERTEX,
                    Descriptor = new() { ShaderRegister = i + 1 },
                };
        }
        if (propMaterials)
        {
            textureRange.NumDescriptors = MaxTextureSlots;
            parameters[3] = new()
            {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
                ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
                DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &textureRange },
            };
            parameters[4] = new()
            {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV,
                ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
                Descriptor = new() { ShaderRegister = 1 },
            };
        }
        var shadowSampler = new D3D12_STATIC_SAMPLER_DESC
        {
            Filter = D3D12_FILTER.D3D12_FILTER_MIN_MAG_MIP_POINT,
            AddressU = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressV = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressW = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_ALWAYS,
            MaxAnisotropy = 1,
            MaxLOD = float.MaxValue,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        D3D12_STATIC_SAMPLER_DESC* samplers = stackalloc D3D12_STATIC_SAMPLER_DESC[4];
        samplers[0] = shadowSampler;
        samplers[1] = shadowSampler;
        samplers[1].ShaderRegister = 1;
        samplers[1].AddressU = samplers[1].AddressV = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_WRAP;
        samplers[1].MaxLOD = 0;
        if (propMaterials && PropMipTailPreview || terrainAppearance && TerrainMipTailPreview)
        {
            samplers[1].Filter = D3D12_FILTER.D3D12_FILTER_MIN_MAG_MIP_LINEAR;
            samplers[1].MaxLOD = float.MaxValue;
        }
        var atlasRange = range with { NumDescriptors = AtlasResourceCount + 1, RegisterSpace = 1 };
        if (fusedSky)
        {
            var table = litFusion ? 3 : 1;
            parameters[table] = parameters[1];
            parameters[table].DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &atlasRange };
            parameters[table + 1] = new()
            {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV,
                Descriptor = new() { RegisterSpace = 1 },
            };
            var sampler = litFusion ? 2 : 0;
            samplers[sampler] = shadowSampler;
            samplers[sampler].RegisterSpace = 1;
            samplers[sampler].Filter = D3D12_FILTER.D3D12_FILTER_MIN_MAG_MIP_LINEAR;
            if (litFusion)
            {
                // The combined table and material CBV exceed the 64 DWORD limit with inline terrain constants.
                parameters[0] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV };
            }
        }
        uint parameterCount = litFusion || propMaterials ? 5u : props && shadow ? PropReceiverTable + 1 : fusedSky || props || texture || terrainAppearance ? 3u : shadow ? 2u : 1u;
        if (props)
        {
            // Constants and map of the cloud shadow, then ground textures and their constants, then the lamps and the bounced light. They
            // lie next to each other in every block of ground descriptors.
            terrainRanges[0] = new()
            {
                RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_CBV, NumDescriptors = 1, BaseShaderRegister = 3,
            };
            terrainRanges[1] = new()
            {
                RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = 2, RegisterSpace = 2,
                OffsetInDescriptorsFromTableStart = 1,
            };
            terrainRanges[2] = terrainRanges[1] with
            {
                RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_CBV, NumDescriptors = 1,
                OffsetInDescriptorsFromTableStart = 3,
            };
            terrainRanges[3] = LampRange(CloudShadowGroundDescriptor);
            BouncedLightRanges(terrainRanges + 4, BouncedLightGroundDescriptor - CloudShadowGroundDescriptor);
            parameters[parameterCount++] = new()
            {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
                ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
                DescriptorTable = new() { NumDescriptorRanges = 6, pDescriptorRanges = terrainRanges },
            };
        }
        if (propWind)
            parameters[parameterCount++] = PropWindParameter;
        if (snowGround)
        {
            var snowRange = new D3D12_DESCRIPTOR_RANGE
            {
                RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_CBV,
                NumDescriptors = 2, BaseShaderRegister = 2,
                OffsetInDescriptorsFromTableStart = SnowGroundDescriptorOffset,
            };
            // The map of the cloud shadow, then the ground textures.
            var groundLayers = new D3D12_DESCRIPTOR_RANGE
            {
                RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV,
                NumDescriptors = 2, RegisterSpace = 2,
                OffsetInDescriptorsFromTableStart = SnowGroundDescriptorOffset + 2,
            };
            var groundConstants = groundLayers with
            {
                RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_CBV, NumDescriptors = 1,
                OffsetInDescriptorsFromTableStart = SnowGroundDescriptorOffset + 4,
            };
            if (fusedSky && !litFusion)
            {
                terrainRanges[0] = snowRange;
                terrainRanges[1] = groundLayers;
                terrainRanges[2] = groundConstants;
                terrainRanges[3] = LampRange(0);
                BouncedLightRanges(terrainRanges + 4, BouncedLightGroundDescriptor);
                parameters[parameterCount++] = new()
                {
                    ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
                    ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
                    DescriptorTable = new() { NumDescriptorRanges = 6, pDescriptorRanges = terrainRanges },
                };
            }
            else
            {
                terrainRanges[0] = range;
                var ranges = terrainAppearance ? 8u : 7u;
                terrainRanges[ranges - 6] = snowRange;
                terrainRanges[ranges - 5] = groundLayers;
                terrainRanges[ranges - 4] = groundConstants;
                terrainRanges[ranges - 3] = LampRange(0);
                BouncedLightRanges(terrainRanges + ranges - 2, BouncedLightGroundDescriptor);
                parameters[1].DescriptorTable = new() { NumDescriptorRanges = ranges, pDescriptorRanges = terrainRanges };
                parameterCount = Math.Max(parameterCount, 2u);
            }
        }
        var samplerCount = litFusion ? 3u : texture || terrainAppearance || propMaterials ? 2u : fusedSky || shadow ? 1u : 0u;
        if (snowGround || props)
            samplers[samplerCount++] = GroundSampler();
        var rootDescription = new D3D12_ROOT_SIGNATURE_DESC
        {
            NumParameters = parameterCount,
            pParameters = parameters,
            NumStaticSamplers = samplerCount,
            pStaticSamplers = samplerCount > 0 ? samplers : null,
            Flags = D3D12_ROOT_SIGNATURE_FLAGS.D3D12_ROOT_SIGNATURE_FLAG_ALLOW_INPUT_ASSEMBLER_INPUT_LAYOUT,
        };
        ID3DBlob* rootBlob = null;
        ID3DBlob* error = null;
        try
        {
            Check(SerializeRootSignature(&rootDescription, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1,
                &rootBlob, &error), "Serialize root signature");
            ID3D12RootSignature* root = null;
            var created = _device->CreateRootSignature(0, rootBlob->GetBufferPointer(), rootBlob->GetBufferSize(),
                __uuidof<ID3D12RootSignature>(), (void**)&root);
            if (created.Value < 0)
                Release(root);
            Check(created, "Create root signature");
            return root;
        }
        finally
        {
            Release(error);
            Release(rootBlob);
        }

        static D3D12_DESCRIPTOR_RANGE LampRange(uint tableStart) => new()
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = 2,
            BaseShaderRegister = 2, RegisterSpace = 2, OffsetInDescriptorsFromTableStart = LampGroundDescriptor - tableStart,
        };
    }

    // Constants and probes of the bounced light.
    private static void BouncedLightRanges(D3D12_DESCRIPTOR_RANGE* ranges, uint offset)
    {
        ranges[0] = new()
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_CBV, NumDescriptors = 1, RegisterSpace = 3,
            OffsetInDescriptorsFromTableStart = offset,
        };
        ranges[1] = ranges[0] with
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, OffsetInDescriptorsFromTableStart = offset + 1,
        };
    }

    private ID3D12PipelineState* CreateFramePipeline(ID3D12RootSignature* root, bool sky, bool normals = false,
        bool shadow = false, bool depthOnly = false, bool props = false, bool texture = false,
        bool terrainPbr = false, bool terrainAppearance = false, bool skyLookup = false, bool translucent = false, bool skySolarTable = false,
        bool skyAtlasPrefilter = false, bool skyExteriorPrefilter = false, bool skyAdaptiveRate = false,
        bool skyFineTile = false, ID3D12Device2* meshDevice = null, bool skyAdaptiveSingleDraw = false,
        bool fusedSky = false, bool flatFusedSky = false, bool skySunlit = false, bool terrainSingleAxis = false,
        bool propMaterials = false, bool opticalComposite = false, bool volumeOpticalComposite = false, bool volumeCloudOpticalComposite = false, bool volumeForegroundOpticalComposite = false, bool reducedClouds = false, bool layeredClouds = false, bool temporalClouds = false, bool cloudDetail = false, bool propFade = false, bool propWind = false, bool propSurface = false, bool propLeaves = false)
    {
        var preview = TwilightPreviewEnabledForTests;
        var filteredTerrain = terrainAppearance && TerrainMipTailPreview;
        var vertexShader = meshDevice != null ? Array.Empty<byte>() : LoadShader(propSurface && propWind ? "PropsMaterialWind.vs.dxil" : propMaterials || propSurface ? "PropsMaterial.vs.dxil" : flatFusedSky ? "Preview.TerrainFlatSky.vs.dxil" :
            fusedSky ? terrainAppearance ? "Preview.TerrainAtlasAppearanceSky.vs.dxil" : "Preview.TerrainAtlasSky.vs.dxil" :
            terrainAppearance ? "TerrainAppearance.vs.dxil" : propWind ? "PropsWind.vs.dxil" : props ? "Props.vs.dxil" :
            depthOnly ? "ShadowDepth.vs.dxil" : sky ? skyFineTile ? "Preview.SkyFineTile.vs.dxil" :
            skySolarTable ? "Preview.SkySolarTable.vs.dxil" :
            preview ? "Preview.Sky.vs.dxil" : "Sky.vs.dxil" :
            normals ? "TerrainNormals.vs.dxil" : "Cube.vs.dxil");
        // The reviewed profile covers the props that stand still. See docs/architecture/prop-wind.md.
        if ((props || propMaterials) && !propWind) VerifyPropPositionProfile(vertexShader, propMaterials || propSurface);
        var pixelShaderName = props && !propMaterials ? shadow ? "PropsShadowed.ps.dxil" : "PropsColor.ps.dxil" : propMaterials ? (PropMipTailPreview ? "PropsMaterialMipTail.ps.dxil" : "PropsMaterial.ps.dxil") : sky ? skyLookup ? "SkyLookup.ps.dxil" :
            skyAdaptiveSingleDraw ? skyExteriorPrefilter ? "SkyExteriorSingleDraw.ps.dxil" : "SkyAtlasSingleDraw.ps.dxil" :
            skyAdaptiveRate ? skyExteriorPrefilter ? "SkyExteriorAdaptiveRate.ps.dxil" : "SkyAtlasAdaptiveRate.ps.dxil" :
            skyFineTile ? (skyExteriorPrefilter ? "SkySparseExterior.ps.dxil" : "SkySparseInterior.ps.dxil") :
            skyExteriorPrefilter ? "SkyExteriorPrefilter.ps.dxil" :
            skyAtlasPrefilter ? "SkyAtlasPrefilter.ps.dxil" : skySolarTable ? "SkySolarTable.ps.dxil" :
            skySunlit ? "SkySunlit.ps.dxil" : "Sky.ps.dxil" :
            filteredTerrain ?
                shadow ? "TerrainAppearanceFilteredShadow.ps.dxil" : "TerrainAppearanceFiltered.ps.dxil" :
            terrainAppearance ? shadow ? "TerrainAppearanceShadow.ps.dxil" :
                terrainSingleAxis ? "TerrainAppearanceSingleAxis.ps.dxil" : "TerrainAppearance.ps.dxil" :
            terrainPbr ? shadow ? "PbrShadowTerrain.ps.dxil" : "PbrTerrain.ps.dxil" :
            texture ? shadow ? "TextureShadowTerrain.ps.dxil" : "TextureTerrain.ps.dxil" :
            shadow ? "ShadowTerrain.ps.dxil" : "Cube.ps.dxil";
        if (preview && (sky && !skyLookup || (terrainPbr || terrainAppearance) && !filteredTerrain))
            pixelShaderName = "Preview." + pixelShaderName;
        if (flatFusedSky)
            pixelShaderName = "Preview.TerrainFlatSky.ps.dxil";
        else if (fusedSky)
        {
            var chart = skyExteriorPrefilter ? "Exterior" : "Atlas";
            var material = filteredTerrain ? "AppearanceFiltered" : terrainAppearance ? "Appearance" : terrainPbr ? "Pbr" : "";
            var lighting = shadow ? "Shadow" : "";
            pixelShaderName = $"Preview.Terrain{chart}{material}{lighting}Sky.ps.dxil";
        }
        if (propFade) pixelShaderName = propMaterials ? pixelShaderName.Replace(".ps.", "Fade.ps.", StringComparison.Ordinal) : shadow ? "PropsShadowedFade.ps.dxil" : "PropsFade.ps.dxil";
        if (propSurface) pixelShaderName = $"Props{(propLeaves ? "Leaves" : "Surface")}{(shadow ? "Shadowed" : "")}{(propFade ? "Fade" : "")}.ps.dxil";
        if (opticalComposite) pixelShaderName = "Optical.ps.dxil";
        if (volumeOpticalComposite) pixelShaderName = "VolumeOptical.ps.dxil";
        if (volumeCloudOpticalComposite) pixelShaderName = "VolumeCloudOptical.ps.dxil";
        if (volumeForegroundOpticalComposite) pixelShaderName = "VolumeForegroundOptical.ps.dxil";
        if (temporalClouds) pixelShaderName = pixelShaderName.Replace("Optical.", "OpticalTemporal.", StringComparison.Ordinal);
        if (layeredClouds) pixelShaderName = pixelShaderName.Replace("Optical.", "OpticalLayered.", StringComparison.Ordinal);
        if (cloudDetail) pixelShaderName = pixelShaderName.Replace(".ps.", "Detail.ps.", StringComparison.Ordinal);
        if (reducedClouds) pixelShaderName = pixelShaderName.Replace("Optical.", "OpticalReduced.", StringComparison.Ordinal);
        if (UsesSceneColor && sky)
            pixelShaderName = "SceneColor." + pixelShaderName;
        // Premultiplied media keep the pixels that the pass does not cover.
        var blendsMedia = volumeForegroundOpticalComposite || volumeOpticalComposite && UsesSceneColor;
        // Scene color alpha carries the point source mark of the sky. Media must not overwrite it.
        var keepsAlpha = translucent || blendsMedia && UsesSceneColor;
        var pixelShader = depthOnly ? [] : LoadShader(pixelShaderName);
        fixed (byte* vs = vertexShader, ps = pixelShader, position = "POSITION\0"u8, color = "COLOR\0"u8,
            normal = "NORMAL\0"u8, texcoord = "TEXCOORD\0"u8, tangent = "TANGENT\0"u8, wind = "WIND\0"u8)
        {
            D3D12_INPUT_ELEMENT_DESC* elements = stackalloc D3D12_INPUT_ELEMENT_DESC[6]
            {
                new()
                {
                    SemanticName = (sbyte*)position,
                    Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32_FLOAT,
                },
                new()
                {
                    SemanticName = (sbyte*)color,
                    Format = DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM,
                    AlignedByteOffset = 3 * sizeof(float),
                },
                default,
                default,
                default,
                default,
            };
            if (terrainAppearance)
            {
                elements[3] = new()
                {
                    SemanticName = (sbyte*)texcoord,
                    Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32_FLOAT,
                    AlignedByteOffset = NormalVertexStride,
                };
                elements[4] = new()
                {
                    SemanticName = (sbyte*)texcoord,
                    SemanticIndex = 1,
                    Format = DXGI_FORMAT.DXGI_FORMAT_R32_UINT,
                    AlignedByteOffset = NormalVertexStride + 3 * sizeof(float),
                };
            }
            elements[2] = new D3D12_INPUT_ELEMENT_DESC
            {
                SemanticName = (sbyte*)normal,
                Format = DXGI_FORMAT.DXGI_FORMAT_R32_UINT,
                AlignedByteOffset = VertexStride,
            };
            if (propMaterials || propSurface)
            {
                elements[2] = new()
                {
                    SemanticName = (sbyte*)normal, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32_FLOAT,
                    InputSlot = 1,
                };
                elements[3] = new()
                {
                    SemanticName = (sbyte*)texcoord, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32_FLOAT,
                    InputSlot = 1, AlignedByteOffset = 12,
                };
                elements[4] = new()
                {
                    SemanticName = (sbyte*)tangent, Format = DXGI_FORMAT.DXGI_FORMAT_R32G32B32A32_FLOAT,
                    InputSlot = 1, AlignedByteOffset = 20,
                };
            }
            if (propWind)
                elements[propSurface ? 5 : 2] = PropWindElement((sbyte*)wind);
            var description = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = root,
                VS = new D3D12_SHADER_BYTECODE { pShaderBytecode = vs, BytecodeLength = (nuint)vertexShader.Length },
                PS = new D3D12_SHADER_BYTECODE { pShaderBytecode = ps, BytecodeLength = (nuint)pixelShader.Length },
                InputLayout = sky ? default : new D3D12_INPUT_LAYOUT_DESC
                {
                    pInputElementDescs = elements,
                    NumElements = propSurface && propWind ? 6u : terrainAppearance || propMaterials || propSurface ? 5u : depthOnly ? 1u : normals || propWind ? 3u : 2u,
                },
                SampleMask = uint.MaxValue,
                RasterizerState = new D3D12_RASTERIZER_DESC
                {
                    FillMode = D3D12_FILL_MODE.D3D12_FILL_MODE_SOLID,
                    CullMode = D3D12_CULL_MODE.D3D12_CULL_MODE_NONE,
                    DepthClipEnable = true,
                },
                DepthStencilState = new D3D12_DEPTH_STENCIL_DESC
                {
                    DepthEnable = !opticalComposite && !volumeOpticalComposite && (!sky || preview),
                    DepthWriteMask = sky || translucent ? D3D12_DEPTH_WRITE_MASK.D3D12_DEPTH_WRITE_MASK_ZERO : D3D12_DEPTH_WRITE_MASK.D3D12_DEPTH_WRITE_MASK_ALL,
                    DepthFunc = sky && preview ? D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_LESS_EQUAL :
                        D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_LESS,
                },
                PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE.D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE,
                NumRenderTargets = depthOnly ? 0u : 1u,
                DSVFormat = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            };
            if (!depthOnly)
                description.RTVFormats[0] = UsesSceneColor ? SceneColorFormat : DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;
            description.BlendState.RenderTarget[0] = new D3D12_RENDER_TARGET_BLEND_DESC
            {
                BlendEnable = translucent || blendsMedia,
                SrcBlend = translucent ? D3D12_BLEND.D3D12_BLEND_BLEND_FACTOR : D3D12_BLEND.D3D12_BLEND_ONE,
                DestBlend = blendsMedia ? D3D12_BLEND.D3D12_BLEND_INV_SRC_ALPHA : translucent ? D3D12_BLEND.D3D12_BLEND_INV_BLEND_FACTOR : D3D12_BLEND.D3D12_BLEND_ZERO,
                BlendOp = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                SrcBlendAlpha = keepsAlpha ? D3D12_BLEND.D3D12_BLEND_ZERO : D3D12_BLEND.D3D12_BLEND_ONE,
                DestBlendAlpha = keepsAlpha ? D3D12_BLEND.D3D12_BLEND_ONE : blendsMedia ? D3D12_BLEND.D3D12_BLEND_INV_SRC_ALPHA : D3D12_BLEND.D3D12_BLEND_ZERO,
                BlendOpAlpha = D3D12_BLEND_OP.D3D12_BLEND_OP_ADD,
                LogicOp = D3D12_LOGIC_OP.D3D12_LOGIC_OP_NOOP,
                RenderTargetWriteMask = (byte)D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_ALL,
            };
            if (meshDevice != null)
                return CreateSkyMeshPipeline(meshDevice, in description, skyExteriorPrefilter, pixelShaderName);

            ID3D12PipelineState* pipeline = null;
            var created = CreateGraphicsState(&description, &pipeline, depthOnly ? "ShadowDepth" : pixelShaderName);
            if (created.Value < 0)
                Release(pipeline);
            Check(created, "Create graphics pipeline");
            return !sky && !depthOnly && !fusedSky && !flatFusedSky
                ? PrepareOpticalPipelinePeer(pipeline, description, pixelShaderName) : pipeline;
        }
    }

    private void CreateCubeGeometry()
    {
        var description = Buffer(VertexCount * VertexStride);
        _cubeGeometry = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
            description, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
        _resourceDiagnostics?.RecordMeshBufferCreation(description.Width);
        ObserveResource(_cubeGeometry, D3D12ResourceOwner.Terrain);
        var unread = new D3D12_RANGE();
        void* mapped = null;
        _resourceDiagnostics?.RecordMeshMapAttempt();
        Check(_cubeGeometry->Map(0, &unread, &mapped), "Map cube vertices");
        _resourceDiagnostics?.RecordMeshMapSuccess();
        try
        {
            ReadOnlySpan<byte> indices =
            [
                0, 1, 3, 0, 3, 2,
                4, 6, 7, 4, 7, 5,
                0, 4, 5, 0, 5, 1,
                2, 3, 7, 2, 7, 6,
                0, 2, 6, 0, 6, 4,
                1, 5, 7, 1, 7, 3,
            ];
            var vertices = new Span<GpuVertex>(mapped, (int)VertexCount);
            for (int index = 0; index < indices.Length; index++)
            {
                byte corner = indices[index];
                var position = new Vector3(
                    (corner & 1) == 0 ? -0.5f : 0.5f,
                    (corner & 2) == 0 ? -0.5f : 0.5f,
                    (corner & 4) == 0 ? -0.5f : 0.5f);
                vertices[index] = new GpuVertex(position, uint.MaxValue);
            }
        }
        finally
        {
            _cubeGeometry->Unmap(0, null);
        }
    }

    private static byte[] LoadShader(string name)
    {
        using var stream = typeof(GpuDevice).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"Missing embedded shader {name}.");
        var shader = new byte[checked((int)stream.Length)];
        stream.ReadExactly(shader);
        return shader;
    }

    private ID3D12DescriptorHeap* CreateDepthAttachmentHeap()
    {
        if (!TwilightPreviewEnabledForTests)
            return CreateHeap(_device, D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_DSV);

        // Two CPU descriptors reference the same depth resource: normal writes
        // and the read-only background pass. No extra depth target is created.
        var description = new D3D12_DESCRIPTOR_HEAP_DESC
        {
            Type = D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_DSV,
            NumDescriptors = 2,
        };
        ID3D12DescriptorHeap* heap = null;
        Check(_device->CreateDescriptorHeap(&description, __uuidof<ID3D12DescriptorHeap>(), (void**)&heap),
            "Create depth attachment descriptors");
        return heap;
    }

    private void CreateDepthAttachmentViews()
    {
        var view = _depthHeap->GetCPUDescriptorHandleForHeapStart();
        var writable = new D3D12_DEPTH_STENCIL_VIEW_DESC
        { Format = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT, ViewDimension = D3D12_DSV_DIMENSION.D3D12_DSV_DIMENSION_TEXTURE2D };
        _device->CreateDepthStencilView(_depth, &writable, view);
        if (!TwilightPreviewEnabledForTests)
            return;
        view.ptr += _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_DSV);
        var readOnly = new D3D12_DEPTH_STENCIL_VIEW_DESC
        {
            Format = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT,
            ViewDimension = D3D12_DSV_DIMENSION.D3D12_DSV_DIMENSION_TEXTURE2D,
            Flags = D3D12_DSV_FLAGS.D3D12_DSV_FLAG_READ_ONLY_DEPTH,
        };
        _device->CreateDepthStencilView(_depth, &readOnly, view);
    }

    private void Record(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderFrame frame,
        RenderScene? subsequent, Readback? readback, in ShadowWork shadows, ValidatedRenderPlan plan,
        bool terrainPbr, bool terrainAppearance, ref FrameTerrainPreparation terrainPreparation,
        ref FrameSkyPreparation skyPreparation,
        out ShadowTimingLayout timingLayout, ScreenDamage? damage = null)
    {
        timingLayout = default;
        // Every scene pass writes the linear target. Only the output pass and its consumers use the caller's buffer.
        var output = target;
        if (_sceneColorTarget is { } sceneColor)
            target = sceneColor;
        if (_recordingVolumeOptical && frame.Scene is { } opticalScene &&
            terrainPreparation.Get(target, _recordingVolumeForeground ? opticalScene with { Fog = null } : opticalScene)
                .WorldViewProjection != _volumeOpticalAdmission.Rays.ClipUniform)
        {
            _volumeOpticalPreparationFailed = true;
            return;
        }
        DeferredPropDraw? deferredProps = null;
        DeferredPropDraw? preparedForegroundProps = null;
        ID3D12GraphicsCommandList4* fusedOutput = null;
        using var outputScope = new FusedTerrainOutputScope(ref fusedOutput);
        var shadowTiming = _terrainTiming is { MeasuresShadows: true } timing ? timing : null;
        ResetSkyRecordMeasurementForTests();
        SkySplitDrawRecordedForTests = false;
        _recordedFusedTerrainSky = false;
        _recordedFusedOutputPass = false;
        _recordedAtlasDamage = null;
        shadowTiming?.Stamp(commands, ref timingLayout);
        // With the linear target, the volume sky blends in place and needs no separate legacy color.
        var volumeOverSceneColor = UsesSceneColor && _recordingVolumeOptical && !_recordingVolumeForeground;
        var rtv = volumeOverSceneColor ? target.Rtv :
            _recordingVolumeOptical && !_recordingVolumeForeground ? _volumeOpticalRtv->GetCPUDescriptorHandleForHeapStart() :
            _recordingOptical ? _opticalRtv->GetCPUDescriptorHandleForHeapStart() : target.Rtv;
        var dsv = _depthHeap->GetCPUDescriptorHandleForHeapStart();
        var hasTransparentPass = !_recordingOptical && TwilightPreviewEnabledForTests && frame.Sky.HasValue &&
            PropStream is { HasTransparentAssets: true };
        _resourceDiagnostics?.BeginRecording();
        _recordedShadows = shadows.Constants;
        Span<RenderPassId> stages = stackalloc RenderPassId[GpuPassPlan.LastPassId];
        var depthOnlyClear = plan.Passes[0].Id == GpuPassPlan.DepthClear;
        var replacesColorClear = depthOnlyClear && frame.Scene.HasValue;
        var skyInitializesColor = depthOnlyClear && frame.Scene is null;
        var stageCount = plan.Passes.Length;
        if (replacesColorClear)
        {
            stageCount = 0;
            foreach (var logicalPass in plan.Passes.AsSpan())
            {
                if (logicalPass.Id == GpuPassPlan.OpaqueWithSky || logicalPass.Id == GpuPassPlan.OpaquePropsWithSky)
                {
                    stages[stageCount++] = GpuPassPlan.Terrain;
                    if (logicalPass.Id == GpuPassPlan.OpaquePropsWithSky)
                        stages[stageCount++] = GpuPassPlan.Props;
                    stages[stageCount++] = GpuPassPlan.Sky;
                }
                else
                    stages[stageCount++] = logicalPass.Id;
            }
        }

        var hasPropsPass = replacesColorClear && stages[..stageCount].Contains(GpuPassPlan.Props);
        var canFuseTerrain = !_recordingOptical && _enableFusedTerrainSky && replacesColorClear && frame.Sky.HasValue &&
            (terrainAppearance || FindTexture(_frameTexture) is null) &&
            (!_flatFusedSky || !terrainPbr && !terrainAppearance && !shadows.Constants.Enabled && !hasPropsPass) &&
            (!hasPropsPass || CanFuseWithProps(frame.Scene!.Value, target));
        ScreenDamage? emptyDamage = null;
        ScreenDamage? terrainOverBackground = null;
        AtlasRectKey? atlasSeed = null;
        var restoreAtlas = false;
        var preserveAtlasTerrainColor = false;
        (ulong Batches, ulong Vertices) skippedEmptyTerrain = default;
        if (!_recordingOptical && _enableFusedTerrainSky && !_enableSkySplitDraw && (canFuseTerrain || !frame.Sky.HasValue) &&
            (readback is null || readback.AllowFlatTerrainClearForTests) && damage is { } flatDamage &&
            ActiveMeshGeometry is { HasPackedNormals: true } meshes)
        {
            var scene = _recordingOptical && (!_recordingVolumeOptical || _recordingVolumeForeground) ? frame.Scene!.Value with { Fog = null } : frame.Scene!.Value;
            var projection = terrainPreparation.Get(target, scene).WorldViewProjection;
            var hasTerrain = meshes.HasTerrainInDamage(projection, scene, target, flatDamage, out skippedEmptyTerrain);
            if (!_flatFusedSky && frame.Sky is { } atlasSky && CanBindSkyVrs(target))
            {
                var request = new AtlasRectKey(atlasSky, target.Width, target.Height, flatDamage);
                // Damage is relative to a matching physical back buffer.
                // If the old terrain missed this rectangle, its sky pixels
                // already provide the background for the newly visible terrain.
                preserveAtlasTerrainColor = hasTerrain && target.AtlasColor is { } previous &&
                    !previous.Mesh.HasTerrainInDamage(projection, scene, target, flatDamage, out _);
                restoreAtlas = !preserveAtlasTerrainColor && CanRestoreAtlasRect(request);
                if (!restoreAtlas && !hasTerrain)
                    atlasSeed = request;
            }
            if (!hasTerrain && (_flatFusedSky || !frame.Sky.HasValue || restoreAtlas))
                emptyDamage = flatDamage;
            else if (hasTerrain && canFuseTerrain && (_flatFusedSky || restoreAtlas || preserveAtlasTerrainColor))
                terrainOverBackground = flatDamage;
        }
        var atlasCopyGoesStraightToPresent = restoreAtlas && emptyDamage.HasValue && readback is null;
        for (var stage = 0; stage < stageCount; stage++)
        {
            var pass = replacesColorClear ? stages[stage] : plan.Passes[stage].Id;
            if (fusedOutput != null && pass != GpuPassPlan.Props && pass != GpuPassPlan.Sky &&
                pass != GpuPassPlan.TransparentProps)
                FinishFusedTerrainOutputPass(commands, ref fusedOutput);
            _resourceDiagnostics?.BeginPass(pass == GpuPassPlan.DepthClear ? GpuPassPlan.Clear : pass);
            if (stage == 0 && _recordingCloudShadow)
            {
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.CloudShadowStart = shadowTiming.Stamp(commands, ref timingLayout);
                WriteCloudShadow(commands, target, frame.Scene!.Value);
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.CloudShadowEnd = shadowTiming.Stamp(commands, ref timingLayout);
            }
            if (stage == 0 && _recordingBouncedLight)
            {
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.BouncedLightStart = shadowTiming.Stamp(commands, ref timingLayout);
                WriteBouncedLight(commands);
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.BouncedLightEnd = shadowTiming.Stamp(commands, ref timingLayout);
            }
            if (pass == GpuPassPlan.Clear || (pass == GpuPassPlan.DepthClear && emptyDamage.HasValue))
            {
                ObserveUse(target.Buffer);
                if (restoreAtlas && emptyDamage is { } copyRegion)
                {
                    // No terrain or later depth consumer on the present route.
                    // The next draw clears the depth region it needs.
                    RecordAtlasRectRestore(commands, target, copyRegion, renderTargetFollows: !atlasCopyGoesStraightToPresent);
                }
                else
                {
                    if (_recordingVolumeOptical && !_recordingVolumeForeground && !volumeOverSceneColor)
                    {
                        ObserveUse(_volumeOpticalColor);
                        RecordTransition(commands, _volumeOpticalColor, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
                            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
                    }
                    else if (_recordingOptical && !volumeOverSceneColor)
                    {
                        ObserveUse(_opticalColor);
                        RecordTransition(commands, _opticalColor, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
                            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
                    }
                    else
                        RecordTransition(commands, target.Buffer, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PRESENT,
                            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
                    // Optical no-hit pixels use the composed sky, never cleared SceneColor.
                    var clear = _recordingOptical && (!_recordingVolumeOptical || _recordingVolumeForeground) ? Vector4.Zero :
                        emptyDamage.HasValue && frame.Sky.HasValue ? new Vector4(1, 0, 1, 1) :
                        // The sky covers every background pixel. Use the optimized clear value of the scene color target.
                        UsesSceneColor && frame.Sky.HasValue ? Vector4.Zero : frame.ClearColor;
                    ClearFrameColor(commands, rtv, clear, damage);
                    // A color-only handoff mask goes straight to Present. Any
                    // later terrain frame initializes depth on its own.
                    if (frame.Scene.HasValue || frame.Sky.HasValue || readback is not null)
                    {
                        ObserveUse(_depth);
                        ClearFrameDepth(commands, dsv, damage);
                    }
                }
            }
            else if (pass == GpuPassPlan.DepthClear)
            {
                if (!canFuseTerrain)
                {
                    ObserveUse(_depth);
                    ClearFrameDepth(commands, dsv);
                }
            }
            else if (pass == GpuPassPlan.NearShadow || pass == GpuPassPlan.FarShadow)
            {
                var near = pass == GpuPassPlan.NearShadow;
                if (shadowTiming is not null)
                {
                    var start = shadowTiming.Stamp(commands, ref timingLayout);
                    if (near)
                        timingLayout.NearStart = start;
                    else
                        timingLayout.FarStart = start;
                }
                var shadowCpu = BeginShadowCpuScope();
                RecordShadowCascade(commands, shadows, near ? 0U : 1U);
                EndShadowCpuScope(shadowCpu);
                shadowTiming?.Stamp(commands, ref timingLayout);
            }
            else if (pass == GpuPassPlan.LampShadows)
            {
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.LampShadowStart = shadowTiming.Stamp(commands, ref timingLayout);
                RecordLampShadows(commands, frame.Scene!.Value);
                if (shadowTiming is { MeasuresSky: true })
                    shadowTiming.Stamp(commands, ref timingLayout);
            }
            else if (pass == GpuPassPlan.Sky)
            {
                if (_recordedFusedTerrainSky)
                {
                    if (deferredProps is not null && fusedOutput == null)
                    {
                        ObserveUse(_depth);
                        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE,
                            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_READ);
                    }
                    continue;
                }
                if (skyInitializesColor)
                    RecordTransition(commands, target.Buffer, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PRESENT,
                        D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.SkyStart = shadowTiming.Stamp(commands, ref timingLayout);
                ObserveUse(target.Buffer);
                _retirementHooks?.BeforeSkyRecord?.Invoke();
                BeginSkyRecordMeasurementForTests();
                var skyDsv = dsv;
                if (TwilightPreviewEnabledForTests)
                {
                    ObserveUse(_depth);
                    RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE,
                        D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_READ);
                    skyDsv.ptr += _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_DSV);
                }
                BindFrameTargets(commands, target, rtv, skyDsv);
                if (_recordingVolumeOptical)
                    DrawVolumeLegacySky(commands, target, frame.Sky!.Value, ref skyPreparation);
                else
                    DrawSky(commands, target, frame.Sky!.Value, ref skyPreparation, ref timingLayout);
                // The following transparent-prop pass reads the same depth attachment.
                if (TwilightPreviewEnabledForTests && deferredProps is null)
                    RestoreWritableDepth(commands);
                EndSkyRecordMeasurementForTests();
                _retirementHooks?.AfterSkyRecord?.Invoke();
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.SkyEnd = shadowTiming.Stamp(commands, ref timingLayout);
            }
            else if (pass == GpuPassPlan.ForegroundLegacyClear)
            {
                ObserveUse(target.Buffer);
                RecordTransition(commands, target.Buffer, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PRESENT,
                    D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
                // The composite writes no alpha, and no replayed ground sets it here.
                ClearFrameColor(commands, target.Rtv, _compositeOwnsOpaque ? Vector4.UnitW :
                    UsesSceneColor ? Vector4.Zero : frame.ClearColor, null);
                if (!_compositeOwnsOpaque)
                {
                    SetOpticalPipelineMode(false);
                    ObserveUse(_depth);
                    ClearFrameDepth(commands, dsv);
                }
            }
            else if (pass == GpuPassPlan.ForegroundLegacyTerrain)
            {
                // A separate local cache preserves original fog constants; no mapped CBV is overwritten.
                var legacyPreparation = new FrameTerrainPreparation(null, primary: false, _groundLayers != null);
                BindFrameTargets(commands, target, target.Rtv, dsv);
                BindTemporalOffset(commands, target);
                RecordTerrain(commands, target, frame.Scene!.Value, shadows.Constants, terrainPbr, terrainAppearance,
                    null, ref legacyPreparation);
                if (PropStream is not null)
                {
                    preparedForegroundProps = DrawProps(commands, target, frame.Scene.Value, frame.Sequence,
                        deferTransparent: false, prepareForegroundReplay: true);
                    if (!preparedForegroundProps.HasValue && !_volumeOpticalAdmission.OmitsProps) _opticalPreparationFailed = true;
                }
            }
            else if (pass == GpuPassPlan.ForegroundLegacySky)
            {
                SetOpticalPipelineMode(false);
                var skyDsv = dsv;
                if (TwilightPreviewEnabledForTests)
                {
                    RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE,
                        D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_READ);
                    skyDsv.ptr += _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_DSV);
                }
                BindFrameTargets(commands, target, target.Rtv, skyDsv);
                var legacySkyPreparation = new FrameSkyPreparation(this);
                DrawSky(commands, target, frame.Sky!.Value with { Optical = null, Aurora = null, GroundFog = null },
                    ref legacySkyPreparation, ref timingLayout);
                if (TwilightPreviewEnabledForTests) RestoreWritableDepth(commands);
                SetOpticalPipelineMode(true);
            }
            else if (pass == GpuPassPlan.Terrain)
            {
                if (emptyDamage is { } emptyRegion)
                {
                    // Match the two clear-only routes: clears have already
                    // run in Clear, so no draw-target binding or draw follows.
                    _terrainTiming?.BeginTerrain(commands, ref timingLayout);
                    timingLayout.FusedTerrainSky = frame.Sky.HasValue;
                    _terrainTiming?.EndTerrain(commands, ref timingLayout);
                    _recordedAtlasDamage = emptyRegion;
                    _recordedDamageTerrainBatchesSkipped = skippedEmptyTerrain.Batches;
                    _recordedDamageTerrainVerticesSkipped = skippedEmptyTerrain.Vertices;
                    _recordedDamageFlatClearOnly = _flatFusedSky && frame.Sky.HasValue;
                    _recordedDamageEmptyClear = true;
                    _recordedFusedTerrainSky = frame.Sky.HasValue;
                    continue;
                }

                if (replacesColorClear && !restoreAtlas)
                {
                    ObserveUse(target.Buffer);
                    RecordTransition(commands, target.Buffer, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PRESENT,
                        D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
                }
                var scene = _recordingOptical && (!_recordingVolumeOptical || _recordingVolumeForeground) ? frame.Scene!.Value with { Fog = null } : frame.Scene!.Value;
                if (terrainOverBackground is { } terrainRegion)
                {
                    // This diagnostic route has no later depth consumer. Keep
                    // the full LESS range for terrain, including 1 ULP below 1.
                    if (restoreAtlas)
                        RecordAtlasRectRestore(commands, target, terrainRegion, renderTargetFollows: true);
                    else if (!preserveAtlasTerrainColor)
                        ClearFrameColor(commands, rtv, new Vector4(1, 0, 1, 1), terrainRegion);
                    ClearFrameDepth(commands, dsv, terrainRegion);
                    ObserveUse(_depth);
                }
                if (canFuseTerrain && !terrainOverBackground.HasValue)
                    BindFrameRaster(commands, target);
                else if (_recordingOptical || TwilightPreviewEnabledForTests || !frame.Sky.HasValue)
                    BindFrameTargets(commands, target, rtv, dsv);
                // Objects follow with the same viewport.
                BindTemporalOffset(commands, target);
                _terrainTiming?.BeginTerrain(commands, ref timingLayout);
                if (terrainOverBackground is { } flatRegion)
                {
                    var bounds = flatRegion.Rect;
                    commands->RSSetScissorRects(1, &bounds);
                    RecordTerrain(commands, target, scene, shadows.Constants, terrainPbr, terrainAppearance,
                        flatRegion, ref terrainPreparation);
                    _recordedAtlasDamage = flatRegion;
                    _recordedDamageFlatTerrainClear = _flatFusedSky;
                    _recordedAtlasTerrainOverPreservedColor = preserveAtlasTerrainColor;
                    _recordedFusedTerrainSky = true;
                }
                else if (canFuseTerrain)
                    _recordedFusedTerrainSky = TryDrawFusedTerrainSky(commands, target, scene, frame.Sky!.Value, dsv,
                        preserveDepth: readback is not null, damage, shadows.Constants, terrainPbr, terrainAppearance,
                        hasPropsPass, ref terrainPreparation, ref skyPreparation, ref timingLayout, ref fusedOutput);
                if (!_recordedFusedTerrainSky)
                {
                    if (canFuseTerrain)
                    {
                        ObserveUse(_depth);
                        ClearFrameDepth(commands, dsv);
                        commands->OMSetRenderTargets(1, &rtv, false, &dsv);
                    }
                    if (!frame.Sky.HasValue && damage is { } changed)
                    {
                        var bounds = changed.Rect;
                        commands->RSSetScissorRects(1, &bounds);
                        _recordedAtlasDamage = changed;
                    }
                    RecordTerrain(commands, target, scene, shadows.Constants, terrainPbr, terrainAppearance,
                        frame.Sky.HasValue ? null : damage, ref terrainPreparation, allowSingleAxis: frame.Sky is null);
                }
                timingLayout.FusedTerrainSky = _recordedFusedTerrainSky;
                _terrainTiming?.EndTerrain(commands, ref timingLayout, deferResolve: fusedOutput != null);
            }
            else if (pass == GpuPassPlan.Props)
            {
                if (_compositeOwnsOpaque)
                {
                    if (!DrawProps(commands, target, frame.Scene!.Value with { Fog = null }, frame.Sequence,
                            deferTransparent: false, prepareForegroundReplay: true).HasValue && !_volumeOpticalAdmission.OmitsProps)
                        _opticalPreparationFailed = true;
                }
                else if (_recordingForegroundReplay)
                {
                    if (preparedForegroundProps is { } prepared)
                        DrawPreparedForegroundProps(commands, target, prepared);
                    else if (!_volumeOpticalAdmission.OmitsProps) _opticalPreparationFailed = true;
                }
                else
                deferredProps = DrawProps(commands, target, _recordingOptical && (!_recordingVolumeOptical || _recordingVolumeForeground) ? frame.Scene!.Value with { Fog = null } : frame.Scene!.Value, frame.Sequence, hasTransparentPass);
            }
            else if (pass == GpuPassPlan.TransparentProps && deferredProps is { } transparent)
            {
                if (fusedOutput == null)
                {
                    var readOnlyDsv = dsv;
                    readOnlyDsv.ptr += _device->GetDescriptorHandleIncrementSize(
                        D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_DSV);
                    BindFrameTargets(commands, target, rtv, readOnlyDsv);
                    BindTemporalOffset(commands, target);
                }
                // This blend pipeline depth-tests through the same writable
                // attachment with depth writes masked off in a fused output pass.
                DrawDeferredProps(commands, target, transparent);
                if (fusedOutput == null)
                    RestoreWritableDepth(commands);
            }
            else if (pass == GpuPassPlan.FollowOn)
                Draw(commands, target, subsequent!.Value);
            else if (pass == GpuPassPlan.TemporalResolve)
            {
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.TemporalStart = shadowTiming.Stamp(commands, ref timingLayout);
                DrawTemporalResolve(commands, target);
            }
            else if (pass == GpuPassPlan.TemporalCopy)
            {
                CopyTemporalImage(commands, target);
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.TemporalEnd = shadowTiming.Stamp(commands, ref timingLayout);
            }
            else if (pass == GpuPassPlan.AmbientOcclusion)
            {
                // The application follows at once, so both share one pair of time stamps.
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.OcclusionStart = shadowTiming.Stamp(commands, ref timingLayout);
                // Before the replay of the foreground, only the scene color target holds the world.
                if (_recordingNearLight)
                    DrawNearLight(commands, target, frame.Scene!.Value, optical: _recordingVolumeForeground && (!_recordingForegroundReplay || _compositeOwnsOpaque));
                else
                    DrawAmbientOcclusion(commands, target, frame.Scene!.Value);
            }
            else if (pass == GpuPassPlan.AmbientOcclusionApply || pass == GpuPassPlan.ForegroundLegacyAmbientOcclusionApply)
            {
                var legacy = pass == GpuPassPlan.ForegroundLegacyAmbientOcclusionApply;
                var replay = !legacy && timingLayout.OcclusionEnd != 0;
                if (replay)
                    timingLayout.OcclusionReplayStart = shadowTiming!.Stamp(commands, ref timingLayout);
                var optical = !legacy && _recordingVolumeForeground;
                if (_recordingNearLight)
                    ApplyNearLight(commands, target, legacy ? target.Rtv : rtv, frame.Scene!.Value, optical);
                else
                    ApplyAmbientOcclusion(commands, target, legacy ? target.Rtv : rtv, frame.Scene!.Value, optical);
                if (shadowTiming is { MeasuresSky: true })
                {
                    var end = shadowTiming.Stamp(commands, ref timingLayout);
                    if (replay) timingLayout.OcclusionReplayEnd = end;
                    else timingLayout.OcclusionEnd = end;
                }
            }
            else if (pass == GpuPassPlan.ImageExposure || pass == GpuPassPlan.ImageGlow || pass == GpuPassPlan.SceneOutput)
            {
                if (shadowTiming is { MeasuresSky: true } && timingLayout.ImageStart == 0)
                    timingLayout.ImageStart = shadowTiming.Stamp(commands, ref timingLayout);
                if (pass == GpuPassPlan.ImageExposure)
                    RecordImageExposure(commands, target);
                else if (pass == GpuPassPlan.ImageGlow)
                    RecordImageGlow(commands, target);
                else
                {
                    DrawSceneOutput(commands, target, output);
                    if (shadowTiming is { MeasuresSky: true })
                        timingLayout.ImageEnd = shadowTiming.Stamp(commands, ref timingLayout);
                }
            }
            else if (pass == GpuPassPlan.Water)
            {
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.WaterStart = shadowTiming.Stamp(commands, ref timingLayout);
                WriteWaterConstants(target, frame.Scene!.Value);
                DrawWater(commands, target, rtv, simple: frame.Scene!.Value.Water!.Value.Simple, optical: _recordingVolumeForeground);
            }
            else if (pass == GpuPassPlan.WaterDepth || pass == GpuPassPlan.ForegroundWaterCopy)
            {
                if (pass == GpuPassPlan.WaterDepth) DrawWaterDepth(commands, target);
                else CopyForegroundWater(commands, target);
                // The copy moves the end of the same span.
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.WaterEnd = shadowTiming.Stamp(commands, ref timingLayout);
            }
            else if (pass == GpuPassPlan.Underwater)
            {
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.WaterStart = shadowTiming.Stamp(commands, ref timingLayout);
                WriteWaterConstants(target, frame.Scene!.Value);
                DrawUnderwater(commands, target);
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.WaterEnd = shadowTiming.Stamp(commands, ref timingLayout);
            }
            else if (pass == GpuPassPlan.Plumes)
            {
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.PlumesStart = shadowTiming.Stamp(commands, ref timingLayout);
                DrawPlumes(commands, target, frame.Scene!.Value);
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.PlumesEnd = shadowTiming.Stamp(commands, ref timingLayout);
            }
            else if (pass == GpuPassPlan.LightningGround)
            {
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.GroundLightningStart = shadowTiming.Stamp(commands, ref timingLayout);
                LightGround(commands, target, rtv, frame);
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.GroundLightningEnd = shadowTiming.Stamp(commands, ref timingLayout);
            }
            else if (pass == GpuPassPlan.Lightning)
            {
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.LightningStart = shadowTiming.Stamp(commands, ref timingLayout);
                DrawLightning(commands, target, frame.Scene!.Value);
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.LightningEnd = shadowTiming.Stamp(commands, ref timingLayout);
            }
            else if (pass == GpuPassPlan.Smoke)
            {
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.SmokeStart = shadowTiming.Stamp(commands, ref timingLayout);
                DrawSmoke(commands, target, frame.Scene!.Value, shadows.Constants);
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.SmokeEnd = shadowTiming.Stamp(commands, ref timingLayout);
            }
            else if (pass == GpuPassPlan.Particles)
            {
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.ParticlesStart = shadowTiming.Stamp(commands, ref timingLayout);
                DrawParticles(commands, target, frame.Scene!.Value, shadows.Constants);
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.ParticlesEnd = shadowTiming.Stamp(commands, ref timingLayout);
            }
            else if (pass == GpuPassPlan.Spray)
            {
                // Spray counts as rain in the timings. Both are drops in front of the finished scene.
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.RainStart = shadowTiming.Stamp(commands, ref timingLayout);
                DrawSpray(commands, target);
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.RainEnd = shadowTiming.Stamp(commands, ref timingLayout);
            }
            else if (pass == GpuPassPlan.Rain)
            {
                if (shadowTiming is { MeasuresSky: true } && timingLayout.RainStart == 0)
                    timingLayout.RainStart = shadowTiming.Stamp(commands, ref timingLayout);
                DrawRain(commands, target, frame.Scene!.Value);
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.RainEnd = shadowTiming.Stamp(commands, ref timingLayout);
            }
            else if (pass == GpuPassPlan.UserInterface)
            {
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.InterfaceStart = shadowTiming.Stamp(commands, ref timingLayout);
                DrawInterface(commands, output);
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.InterfaceEnd = shadowTiming.Stamp(commands, ref timingLayout);
            }
            else if (pass == GpuPassPlan.OpticalComposite)
            {
                // Reuse the retired diagnostic query pair; the pass identity remains OpticalComposite.
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.SkyStart = shadowTiming.Stamp(commands, ref timingLayout);
                BeginSkyRecordMeasurementForTests();
                if (_recordingVolumeOptical)
                    DrawVolumeOpticalComposite(commands, target, frame, ref skyPreparation, ref timingLayout);
                else
                    DrawOpticalComposite(commands, target, frame, ref skyPreparation);
                EndSkyRecordMeasurementForTests();
                if (shadowTiming is { MeasuresSky: true })
                    timingLayout.SkyEnd = shadowTiming.Stamp(commands, ref timingLayout);
            }
            else if (pass == GpuPassPlan.Copy)
            {
                if (_recordedFusedTerrainSky && atlasSeed is { } readbackSeed)
                    RecordAtlasRectCapture(commands, target, readbackSeed, renderTargetFollows: true);
                // End the frame sample before the color/depth transfer for CPU readback.
                shadowTiming?.EndFrame(commands, ref timingLayout);
                readback!.Record(commands, output.Buffer, _depth);
            }
            else if (pass == GpuPassPlan.Present)
            {
                ObserveUse(output.Buffer);
                if (readback is null)
                {
                    var colorState = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET;
                    if (atlasCopyGoesStraightToPresent)
                        colorState = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST;
                    else if (_recordedFusedTerrainSky && atlasSeed is { } presentSeed &&
                        RecordAtlasRectCapture(commands, target, presentSeed, renderTargetFollows: false))
                        colorState = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE;
                    RecordTransition(commands, output.Buffer, colorState,
                        D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PRESENT);
                }
            }
            else if (pass != GpuPassPlan.Readback && pass != GpuPassPlan.TransparentProps)
                throw new InvalidOperationException("The validated pass has no fixed-route recorder.");
            // DXGI Present is issued by the owner. CPU readback consumes only retired work.
        }
        FinishFusedTerrainOutputPass(commands, ref fusedOutput);
        if (shadowTiming is not null && timingLayout.FrameEnd == 0)
            shadowTiming.EndFrame(commands, ref timingLayout);
    }

    private void FinishFusedTerrainOutputPass(ID3D12GraphicsCommandList* commands, ref ID3D12GraphicsCommandList4* output)
    {
        if (output == null)
            return;
        EndFusedTerrainOutputPass(ref output);
        // The terrain stamp precedes Props. Resolving it must wait until the
        // render pass is closed.
        if (_terrainTiming is { MeasuresShadows: false } terrainTiming)
            terrainTiming.ResolveTerrain(commands);
    }

    private void ClearFrameColor(ID3D12GraphicsCommandList* commands, D3D12_CPU_DESCRIPTOR_HANDLE rtv,
        Vector4 color, ScreenDamage? damage)
    {
        _retirementHooks?.ColorClearRecorded?.Invoke();
        var bounds = damage.GetValueOrDefault().Rect;
        // Only a scene color frame without a sky clears to a color other than the optimized clear value.
        var debugQueue = UsesSceneColor && color != Vector4.Zero ? MuteClearValueAdvice() : null;
        try
        {
            commands->ClearRenderTargetView(rtv, (float*)&color, damage.HasValue ? 1u : 0u, damage.HasValue ? &bounds : null);
        }
        finally
        {
            RestoreClearValueAdvice(debugQueue);
        }
    }

    private static void ClearFrameDepth(ID3D12GraphicsCommandList* commands, D3D12_CPU_DESCRIPTOR_HANDLE dsv,
        ScreenDamage? damage = null, float depth = 1)
    {
        var bounds = damage.GetValueOrDefault().Rect;
        commands->ClearDepthStencilView(dsv, D3D12_CLEAR_FLAGS.D3D12_CLEAR_FLAG_DEPTH, depth, 0,
            damage.HasValue ? 1u : 0u, damage.HasValue ? &bounds : null);
    }

    private void RestoreWritableDepth(ID3D12GraphicsCommandList* commands) =>
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_READ,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);

    private static void BindFrameTargets(ID3D12GraphicsCommandList* commands, GpuTarget target,
        D3D12_CPU_DESCRIPTOR_HANDLE rtv, D3D12_CPU_DESCRIPTOR_HANDLE dsv)
    {
        BindFrameRaster(commands, target);
        commands->OMSetRenderTargets(1, &rtv, false, &dsv);
    }

    private static void BindFrameRaster(ID3D12GraphicsCommandList* commands, GpuTarget target)
    {
        var viewport = new D3D12_VIEWPORT { Width = target.Width, Height = target.Height, MaxDepth = 1 };
        var scissor = new TerraFX.Interop.Windows.RECT { right = target.Width, bottom = target.Height };
        commands->RSSetViewports(1, &viewport);
        commands->RSSetScissorRects(1, &scissor);
        commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    }

    private void RecordTerrain(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderScene scene,
        in ShadowConstants shadows, bool terrainPbr, bool terrainAppearance, ScreenDamage? damage,
        ref FrameTerrainPreparation terrainPreparation, bool allowSingleAxis = false) =>
        Draw(commands, target, scene, ref terrainPreparation, shadows, terrainAppearance ? null : FindTexture(_frameTexture),
            terrainPbr ? scene.TerrainMaterial : null, terrainAppearance, damage, allowSingleAxis);

    private void Draw(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderScene scene)
    {
        var preparation = new FrameTerrainPreparation(_retirementHooks?.AfterTerrainConstantsPrepared, primary: false, _groundLayers != null);
        Draw(commands, target, scene, ref preparation);
    }

    private void Draw(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderScene scene,
        ref FrameTerrainPreparation terrainPreparation,
        ShadowConstants shadows = default, TextureEntry? texture = null, PbrMaterialDescriptor? material = null,
        bool terrainAppearance = false, ScreenDamage? damage = null, bool allowSingleAxis = false)
    {
        var constants = terrainPreparation.Get(target, scene);
        var meshes = ActiveMeshGeometry;
        ID3D12PipelineState* materialPipeline = null;
        if (terrainAppearance)
        {
            materialPipeline = BindTerrainAppearance(commands, scene, constants, shadows, allowSingleAxis);
        }
        else if (material is not null && meshes is { HasPackedNormals: true, HasGeneratedOrbitalNormals: false } && texture is null)
        {
            materialPipeline = BindTerrainPbr(commands, scene, constants, shadows, material);
        }
        else if (texture is { Ready: true })
        {
            commands->SetGraphicsRootSignature(_textureRoot);
            var heap = _shadowSrv;
            commands->SetDescriptorHeaps(1, &heap);
            commands->SetGraphicsRootDescriptorTable(1, heap->GetGPUDescriptorHandleForHeapStart());
            commands->SetGraphicsRootDescriptorTable(2, TextureGpuDescriptor(texture.Identity.Slot));
            commands->SetGraphicsRoot32BitConstants(0, FrameConstantCount, &constants, 0);
            if (shadows.Enabled)
                commands->SetGraphicsRoot32BitConstants(0, ShadowConstantCount, &shadows, FrameConstantCount);
        }
        else if (shadows.Enabled)
        {
            BindShadowTerrain(commands, constants, shadows);
        }
        else
        {
            commands->SetGraphicsRootSignature(_root);
            commands->SetGraphicsRoot32BitConstants(0, FrameConstantCount, &constants, 0);
        }
        BindSnowGround(commands, scene, 1);
        if (meshes is not null)
        {
            if (!meshes.Draw(commands, constants.WorldViewProjection, shadows.Enabled, texture is not null,
                materialPipeline, scene, target, damage))
                return;
        }
        else
        {
            var vertices = new D3D12_VERTEX_BUFFER_VIEW
            {
                BufferLocation = _cubeGeometry->GetGPUVirtualAddress(),
                SizeInBytes = VertexCount * VertexStride,
                StrideInBytes = VertexStride,
            };
            commands->IASetVertexBuffers(0, 1, &vertices);
            commands->SetPipelineState(texture is null ? _pipeline : _texturePipeline);
            commands->DrawInstanced(VertexCount, 1, 0, 0);
        }
        if (_resourceDiagnostics is not null)
        {
            ObserveUse(target.Buffer);
            ObserveUse(_depth);
            ObserveUse(ActiveMeshGeometry is { } mesh ? mesh.Resource : _cubeGeometry);
            if (terrainAppearance)
                ObserveFrameTerrainMaterials();
            else if (texture is not null)
                ObserveUse(texture.Resource);
            if (shadows.Near.W != 0)
                ObserveUse(_nearShadow);
            if (shadows.Far.W != 0)
                ObserveUse(_farShadow);
        }
    }

    private struct FrameTerrainPreparation(Action<bool>? observed, bool primary, bool groundTextures)
    {
        private DrawConstants _constants;
        private bool _prepared;

        // All callers in a scope use the same scene snapshot and immutable target extent.
        [System.Diagnostics.CodeAnalysis.UnscopedRef]
        internal ref readonly DrawConstants Get(GpuTarget target, in RenderScene scene)
        {
            if (!_prepared)
            {
                _constants = PrepareTerrainDrawConstants(target, scene, groundTextures);
                _prepared = true;
                observed?.Invoke(primary);
            }
            return ref _constants;
        }
    }

    private static DrawConstants PrepareTerrainDrawConstants(GpuTarget target, in RenderScene scene, bool groundTextures)
    {
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView,
            (float)target.Width / target.Height, scene.NearPlane, scene.FarPlane);
        var fogColorOpacity = Vector4.Zero;
        var fogDepth = Vector4.Zero;
        if (scene.Fog is { MaxOpacity: > 0 } fog)
        {
            fogColorOpacity = new(fog.Color, fog.MaxOpacity);
            fogDepth = GetFogDepthConstants(fog);
        }
        var tint = scene.Tint;
        var sunDirection = Vector4.Zero;
        var sunDirect = Vector4.Zero;
        var sunAmbient = Vector4.Zero;
        if (scene.Sunlight is { } sun)
        {
            sunDirection = PackLight(scene, sun, 1);
            sunDirect = new(sun.Direct, 0);
            sunAmbient = new(sun.Ambient, 0);
            if (scene is { TerrainGrainOffset: { } grain, TerrainMaterial: null })
            {
                // Unused lanes of the untextured terrain shader. See Shade in Cube.hlsl.
                var textured = groundTextures && scene.GroundTextures;
                var route = textured ? 4 : 2;
                if (scene.TerrainCliffs is { } cliffs)
                    (route, grain, tint.W) = (textured ? 5 : 6, new(cliffs.X, cliffs.Y, cliffs.Z), cliffs.W);
                (sunDirection, fogDepth.W, sunDirect.W, sunAmbient.W) =
                    (PackLight(scene, sun, route + (scene.TerrainRock ? 8 : 0)), grain.X, grain.Y, grain.Z);
            }
        }
        return new DrawConstants(scene.World * scene.View * projection, tint, fogColorOpacity,
            fogDepth, sunDirection, sunDirect, sunAmbient);
    }

    private const int EyeLightLane = 16;

    // Shade in Cube.hlsl reads the route and the range from one lane. With a range the others hold the place of the light.
    private static Vector4 PackLight(in RenderScene scene, in RenderSunlight sun, int route)
    {
        var range = (int)MathF.Round(sun.EyeRangeMeters);
        if (range == 0)
            return new(Vector3.Normalize(sun.Direction), route);
        var view = scene.View;
        return new(LampPlace(view), route + EyeLightLane * range);
    }

    private static Vector3 LampPlace(in Matrix4x4 view) => 2 * HalfEye(view) + RenderSunlight.EyeOffset.X * new Vector3(view.M11, view.M21, view.M31) +
        RenderSunlight.EyeOffset.Y * new Vector3(view.M12, view.M22, view.M32);

    // Materials have no light at the eye. They take it as parallel light along the view.
    private static Vector4 ParallelLight(in DrawConstants lighting, in Matrix4x4 view) =>
        lighting.SunDirection.W < EyeLightLane ? lighting.SunDirection : new(view.M13, view.M23, view.M33, 1);

    private void BindShadowTerrain(ID3D12GraphicsCommandList* commands, DrawConstants constants, ShadowConstants shadows)
    {
        commands->SetGraphicsRootSignature(_shadowColorRoot);
        var heap = _shadowSrv;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetGraphicsRootDescriptorTable(1, heap->GetGPUDescriptorHandleForHeapStart());
        commands->SetGraphicsRoot32BitConstants(0, FrameConstantCount, &constants, 0);
        commands->SetGraphicsRoot32BitConstants(0, ShadowConstantCount, &shadows, FrameConstantCount);
    }

    private ID3D12PipelineState* BindTerrainAppearance(ID3D12GraphicsCommandList* commands, in RenderScene scene,
        in DrawConstants lighting, ShadowConstants shadows, bool allowSingleAxis = false)
    {
        commands->SetGraphicsRootSignature(_terrainAppearanceRoot);
        var heap = _shadowSrv;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetGraphicsRootDescriptorTable(1, heap->GetGPUDescriptorHandleForHeapStart());
        commands->SetGraphicsRootConstantBufferView(2, FrameTerrainMaterialAddress);

        var constants = PrepareAppearanceDrawConstants(lighting, scene);
        commands->SetGraphicsRoot32BitConstants(0, FrameConstantCount, &constants, 0);
        if (shadows.Enabled)
            commands->SetGraphicsRoot32BitConstants(0, ShadowConstantCount, &shadows, FrameConstantCount);
        if (allowSingleAxis && !shadows.Enabled && TwilightPreviewEnabledForTests && _terrainSingleAxisPipeline != null &&
            ActiveMeshGeometry is { HasSingleAxisTerrainNormals: true })
        {
            TerrainSingleAxisBindingsForTests++;
            return _terrainSingleAxisPipeline;
        }
        return shadows.Enabled ? _terrainAppearanceShadowPipeline : _terrainAppearancePipeline;
    }

    private ID3D12PipelineState* BindTerrainPbr(ID3D12GraphicsCommandList* commands, in RenderScene scene,
        in DrawConstants lighting, in ShadowConstants shadows, PbrMaterialDescriptor material)
    {
        commands->SetGraphicsRootSignature(shadows.Enabled ? _pbrShadowRoot : _pbrRoot);
        if (shadows.Enabled)
        {
            var heap = _shadowSrv;
            commands->SetDescriptorHeaps(1, &heap);
            commands->SetGraphicsRootDescriptorTable(1, heap->GetGPUDescriptorHandleForHeapStart());
        }

        var constants = PreparePbrDrawConstants(lighting, scene, material);
        var shadowData = shadows with { LightZ = shadows.LightZ with { W = material.Emissive.Z } };
        var halfEye = HalfEye(scene.View);
        commands->SetGraphicsRoot32BitConstants(0, FrameConstantCount, &constants, 0);
        commands->SetGraphicsRoot32BitConstants(0, ShadowConstantCount, &shadowData, FrameConstantCount);
        commands->SetGraphicsRoot32BitConstants(0, 3, &halfEye, FrameConstantCount + ShadowConstantCount);
        return shadows.Enabled ? _pbrShadowPipeline : _pbrPipeline;
    }

    // This shader reads the frame's half-scaled world eye from the unused tint register.
    private static DrawConstants PrepareAppearanceDrawConstants(in DrawConstants lighting, in RenderScene scene) => lighting with
    {
        Tint = new(HalfEye(scene.View), 0),
        SunDirection = ParallelLight(lighting, scene.View),
        SunDirect = new(MaterialDirect(scene), lighting.SunDirect.W),
    };

    private static Vector3 MaterialDirect(in RenderScene scene) => scene.Sunlight is { } sun ? sun.MaterialDirect : Vector3.Zero;

    // Match the TERRAIN_PBR cbuffer layout, including the reused tint and padding lanes.
    private static DrawConstants PreparePbrDrawConstants(in DrawConstants lighting, in RenderScene scene, PbrMaterialDescriptor material) =>
        lighting with
        {
            Tint = new(material.BaseColor, material.Metallic),
            FogDepth = lighting.FogDepth with { W = material.AmbientOcclusion },
            SunDirection = ParallelLight(lighting, scene.View) with { W = material.Roughness },
            SunDirect = new(MaterialDirect(scene), material.Emissive.X),
            SunAmbient = lighting.SunAmbient with { W = material.Emissive.Y },
        };

    // Rigid row-vector view: eye = -translation * transpose(rotation).
    // Half-scale both endpoints before subtraction in the shader to avoid overflow.
    private static Vector3 HalfEye(in Matrix4x4 view) =>
        Vector3.TransformNormal(-0.5f * view.Translation, Matrix4x4.Transpose(view));

    private ID3D12PipelineState* TerrainPipeline(bool shadows, bool normals, bool textured)
    {
        if (textured)
            return shadows
                ? normals ? _textureShadowNormalPipeline : _textureShadowPipeline
                : normals ? _textureNormalPipeline : _texturePipeline;
        return shadows
            ? normals ? _shadowNormalPipeline : _shadowColorPipeline
            : normals ? _normalPipeline : _pipeline;
    }

    internal static Vector4 GetFogDepthConstants(in RenderFog fog)
    {
        var span = fog.EndDepthMeters - fog.StartDepthMeters;
        // Direct3D flushes subnormal floats to zero. Scale both depths before subtracting.
        var scale = float.IsSubnormal(1f / span) ? 0.25f : 1f;
        return new(fog.StartDepthMeters * scale, 1f / (span * scale), scale, 0);
    }

    internal readonly record struct DrawConstants(Matrix4x4 WorldViewProjection, Vector4 Tint,
        Vector4 FogColorOpacity, Vector4 FogDepth, Vector4 SunDirection, Vector4 SunDirect, Vector4 SunAmbient);
    private readonly record struct GpuVertex(Vector3 Position, uint Color);
}
