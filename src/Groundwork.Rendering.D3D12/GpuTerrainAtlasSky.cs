using System.Numerics;
using Groundwork.Rendering.Materials;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    private const int FusedSkyConstantStride = 256;
    private const uint FlatBackgroundConstantCount = 5;
    private readonly bool _enableFusedTerrainSky;
    private readonly bool _flatFusedSky;
    private readonly bool _enableSkyFallbackAtlas;
    private bool _recordedFusedTerrainSky;
    private bool _recordedFusedOutputPass;
    private bool _recordedFusedMaterialPrefix;
    private bool? _supportsFusedOutputPass;
    private ID3D12RootSignature* _fusedTerrainSkyRoot;
    private ID3D12PipelineState* _fusedTerrainSkyInterior;
    private ID3D12PipelineState* _fusedTerrainSkyExterior;
    private bool _fusedColorInteriorPrewarmAttempted;
    private bool _fusedColorExteriorPrewarmAttempted;
    private ID3D12RootSignature* _fusedLitTerrainSkyRoot;
    private FusedLitPipelines[]? _fusedLitTerrainSkyPipelines;
    private bool _fusedLitTerrainSkyUnavailable;
    private bool _fusedLitAtlasDescriptorsReady;
    private ID3D12Resource* _fusedTerrainSkyConstants;
    private byte* _mappedFusedTerrainSky;
    private ulong _fusedTerrainSkyBytes;
    private bool _fusedTerrainSkyUnavailable;

    internal ulong SkyFusedTerrainDrawsForTests { get; private set; }
    internal ulong SkyFusedOutputPassesForTests { get; private set; }
    internal ulong SkyFusedMaterialPrefixesForTests { get; private set; }

    private bool CanReuseFusedDamage(GpuTarget target, in RenderScene scene, in RenderSky sky,
        ref FrameTerrainPreparation terrainPreparation, ref FrameSkyPreparation skyPreparation)
    {
        if ((sky.Celestial.HasValue || sky.Optical.HasValue) || _enableSkySplitDraw || _fusedTerrainSkyUnavailable ||
            ActiveMeshGeometry is not { HasPackedNormals: true } meshes ||
            meshes.FindFusionBatch(terrainPreparation.Get(target, scene).WorldViewProjection, scene, target,
                damage: null, out _, out _) < 0)
            return false;
        if (!CanFuseOrbitalLighting(meshes, scene))
            return false;
        if (_flatFusedSky)
            return TryPrepareFusedTerrainSkyPipeline(exterior: false);
        if (!_enableSkyAtlasPrefilter || _skyPrefilterUnavailable || !CanBindSkyVrs(target) || _skyAtlasResources[0] == 0 ||
            (_ownsSkyAtlasUpload && _skyAtlasNextUpload < AtlasResourceCount))
            return false;

        ref readonly var atmosphere = ref skyPreparation.Get(target, sky);
        var eye = new Vector3(atmosphere.EyeOuter.X, atmosphere.EyeOuter.Y, atmosphere.EyeOuter.Z);
        var distance = eye.LengthSquared();
        var inner = atmosphere.EyeOuter.W - .0001f;
        var outer = atmosphere.EyeOuter.W + .0001f;
        var exterior = distance > outer * outer;
        return (exterior || distance < inner * inner) && IsSolarTableProfile(atmosphere) &&
            TryPrepareFusedTerrainSkyPipeline(exterior);
    }

    private bool TryDrawFusedTerrainSky(ID3D12GraphicsCommandList* commands, GpuTarget target,
        in RenderScene scene, in RenderSky sky, D3D12_CPU_DESCRIPTOR_HANDLE dsv, bool preserveDepth, ScreenDamage? damage,
        in ShadowConstants shadows, bool terrainPbr, bool terrainAppearance, bool propsFollow,
        ref FrameTerrainPreparation terrainPreparation, ref FrameSkyPreparation skyPreparation,
        ref ShadowTimingLayout timingLayout,
        ref ID3D12GraphicsCommandList4* output)
    {
        if ((sky.Celestial.HasValue || sky.Optical.HasValue) || _fusedTerrainSkyUnavailable || _enableSkySplitDraw ||
            ActiveMeshGeometry is not { HasPackedNormals: true } meshes)
            return false;
        if (!CanFuseOrbitalLighting(meshes, scene))
            return false;
        if (!_flatFusedSky && !CanBindSkyVrs(target))
            return false;

        ref readonly var terrain = ref terrainPreparation.Get(target, scene);
        var style = terrainAppearance ? shadows.Enabled ? FusedTerrainStyle.AppearanceShadow : FusedTerrainStyle.Appearance :
            terrainPbr ? shadows.Enabled ? FusedTerrainStyle.PbrShadow : FusedTerrainStyle.Pbr :
            shadows.Enabled ? FusedTerrainStyle.Shadow : FusedTerrainStyle.Color;
        Span<MeshClipPlane> planes = stackalloc MeshClipPlane[6];
        Span<MeshClipPlane> damagePlanes = stackalloc MeshClipPlane[6];
        var visibility = meshes.PrepareVisibility(terrain.WorldViewProjection, scene, target, damage, planes, damagePlanes);
        var batch = meshes.FindFusionBatch(in visibility, out var firstSkyVertex, out var skipped);
        if (batch < 0)
            return false;

        if (_flatFusedSky)
        {
            if (damage is { } emptyDamage && firstSkyVertex == 0)
            {
                // No terrain survived the scissor cull. Fixed-function clears
                // reproduce the opaque background and its depth without a draw.
                ClearFrameColor(commands, target.Rtv, new Vector4(1, 0, 1, 1), emptyDamage);
                ClearFrameDepth(commands, dsv, emptyDamage, MathF.BitDecrement(1));
                ObserveUse(target.Buffer);
                ObserveUse(_depth);
                _recordedAtlasDamage = emptyDamage;
                _recordedDamageTerrainBatchesSkipped = skipped.Batches;
                _recordedDamageTerrainVerticesSkipped = skipped.Vertices;
                _recordedDamageFlatClearOnly = true;
                return true;
            }
            if (!TryPrepareFusedTerrainSkyPipeline(exterior: false))
                return false;
            var clip = damage is { } rect
                ? new Vector4(2f * rect.Left / target.Width - 1, 1 - 2f * rect.Bottom / target.Height,
                    2f * (rect.Right - rect.Left) / target.Width, 2f * (rect.Bottom - rect.Top) / target.Height)
                : new Vector4(-1, -1, 2, 2);
            var flat = new FlatTerrainBackground(clip, firstSkyVertex);
            RecordFusedTerrainDraw(commands, target, dsv, preserveDepth, damage, meshes, in visibility, ref output,
                new(batch, firstSkyVertex, terrain, 0, flat), scene);
            return true;
        }

        ref readonly var atmosphere = ref skyPreparation.Get(target, sky);
        var eye = new Vector3(atmosphere.EyeOuter.X, atmosphere.EyeOuter.Y, atmosphere.EyeOuter.Z);
        var outer = atmosphere.EyeOuter.W + .0001f;
        var exterior = eye.LengthSquared() > outer * outer;
        // A replacement renderer can borrow an already retired session Atlas
        // on its first terrain frame. A cold upload stays on the standalone route.
        if (!IsSolarTableProfile(atmosphere) || !TryPrepareSkySolarTable(commands, readyOnly: true) ||
            !TryPrepareFusedTerrainSkyPipeline(exterior, style))
            return false;

        var fallbackAtlas = _enableSkyFallbackAtlas && !exterior && style == FusedTerrainStyle.Appearance;
        var rates = BindSkyAtlasPrefilter(commands, target, atmosphere, ref timingLayout,
            fused: true, fallbackAtlas: fallbackAtlas);
        if (rates == null)
            return false;

        try
        {
            // The queue owner only records into the next retired context's slice.
            var offset = _nextFrame * 2 * FusedSkyConstantStride;
            var slot = _mappedFusedTerrainSky + offset;
            *(SkyConstants*)slot = AdaptiveSkyGraphicsInputs(atmosphere, target) with
            {
                FallbackMask = fallbackAtlas ? 1u : 0u,
            };
            var materialPrefix = !damage.HasValue && (terrainAppearance || terrainPbr)
                ? meshes.AtlasMaterialPrefixVertices(batch, firstSkyVertex) : 0;
            *(uint*)(slot + sizeof(SkyConstants)) = firstSkyVertex - materialPrefix;
            var background = new FusedTerrainSkyDraw(batch, firstSkyVertex, terrain,
                _fusedTerrainSkyConstants->GetGPUVirtualAddress() + (uint)offset, Style: style, RasterRates: (nint)rates,
                MaterialPrefixVertices: materialPrefix);
            var material = terrainPbr ? scene.TerrainMaterial : null;
            if (style != FusedTerrainStyle.Color)
            {
                EnsureFusedLitAtlasDescriptors();
                WriteFusedLitTerrainConstants(slot + FusedSkyConstantStride, terrain, scene.View, shadows,
                    terrainAppearance, material);
            }

            // The draw edges exclude Atlas/VRS preparation in the enclosing
            // terrain interval. This path has no independent sky interval.
            var timing = _terrainTiming is { MeasuresPassEdges: true } edges ? edges : null;
            if (timing is not null)
                timingLayout.SkyDrawStart = timing.Stamp(commands, ref timingLayout);
            RecordFusedTerrainDraw(commands, target, dsv, preserveDepth, damage, meshes, in visibility, ref output, background,
                scene, shadows, terrainAppearance, material, propsFollow);
            if (timing is not null)
                timingLayout.SkyDrawEnd = timing.Stamp(commands, ref timingLayout);
            ObserveUse(_fusedTerrainSkyConstants);
        }
        finally
        {
            rates->RSSetShadingRateImage(null);
            rates->RSSetShadingRate(D3D12_SHADING_RATE.D3D12_SHADING_RATE_1X1, null);
            rates->Release();
        }
        return true;
    }

    // Generated normals are only a layout requirement for the unlit orbital path.
    // Keep the authored lighting and material eligibility of the original mesh.
    private static bool CanFuseOrbitalLighting(MeshGeometry mesh, in RenderScene scene) =>
        !mesh.HasGeneratedOrbitalNormals || scene is { Sunlight: null, TerrainMaterial: null };

    private void RecordFusedTerrainDraw(ID3D12GraphicsCommandList* commands, GpuTarget target,
        D3D12_CPU_DESCRIPTOR_HANDLE dsv, bool preserveDepth, ScreenDamage? damage, MeshGeometry meshes,
        in MeshVisibilityContext visibility, ref ID3D12GraphicsCommandList4* output, in FusedTerrainSkyDraw background,
        in RenderScene scene, ShadowConstants shadows = default,
        bool terrainAppearance = false, PbrMaterialDescriptor? material = null, bool propsFollow = false)
    {
        var terrain = background.Terrain;
        ID3D12PipelineState* materialPipeline = null;
        if (terrainAppearance)
            materialPipeline = BindTerrainAppearance(commands, scene.View, terrain, shadows);
        else if (material is not null)
            materialPipeline = BindTerrainPbr(commands, scene.View, terrain, shadows, material);
        else if (shadows.Enabled)
            BindShadowTerrain(commands, terrain, shadows);
        else
        {
            commands->SetGraphicsRootSignature(_root);
            commands->SetGraphicsRoot32BitConstants(0, FrameConstantCount, &terrain, 0);
        }
        BindSnowGround(commands, scene, 1);
        var rtv = target.Rtv;
        output = BeginFusedTerrainOutputPass(commands, rtv, dsv, preserveDepth, damage);
        if (output == null)
            commands->OMSetRenderTargets(1, &rtv, false, &dsv);
        if (damage is { } changed)
        {
            var bounds = changed.Rect;
            commands->RSSetScissorRects(1, &bounds);
            _recordedAtlasDamage = changed;
        }
        meshes.Draw(commands, shadows.Enabled, textured: false,
            materialPipeline, in visibility, damage, background);
        // Props use the same attachments before the depth store can be discarded.
        if (!propsFollow)
            EndFusedTerrainOutputPass(ref output);
        ObserveUse(target.Buffer);
        ObserveUse(_depth);
        ObserveUse(meshes.Resource);
        if (_resourceDiagnostics is not null)
        {
            if (terrainAppearance)
                ObserveFrameTerrainMaterials();
            if (shadows.Near.W != 0)
                ObserveUse(_nearShadow);
            if (shadows.Far.W != 0)
                ObserveUse(_farShadow);
        }
    }

    private static void EndFusedTerrainOutputPass(ref ID3D12GraphicsCommandList4* output)
    {
        if (output == null)
            return;
        output->EndRenderPass();
        output->Release();
        output = null;
    }

    private readonly ref struct FusedTerrainOutputScope(ref ID3D12GraphicsCommandList4* output)
    {
        private readonly ref ID3D12GraphicsCommandList4* _output = ref output;

        public void Dispose() => EndFusedTerrainOutputPass(ref _output);
    }

    private ID3D12GraphicsCommandList4* BeginFusedTerrainOutputPass(ID3D12GraphicsCommandList* commands,
        D3D12_CPU_DESCRIPTOR_HANDLE rtv, D3D12_CPU_DESCRIPTOR_HANDLE dsv, bool preserveDepth, ScreenDamage? damage)
    {
        ID3D12GraphicsCommandList4* output = null;
        // This partial flat draw already uses the explicitly bound targets.
        // An attachment load/store pass adds work without changing either buffer.
        if ((_flatFusedSky && damage.HasValue) || !SupportsFusedOutputPass() ||
            commands->QueryInterface(__uuidof<ID3D12GraphicsCommandList4>(), (void**)&output).Value < 0)
        {
            ClearFrameDepth(commands, dsv, damage);
            return null;
        }

        // A render-pass clear covers the entire attachment. Clear the dirty
        // depth region before opening the pass and load it for the scissored draw.
        if (damage.HasValue)
            ClearFrameDepth(commands, dsv, damage);

        // The terrain and the fullscreen background cover the active scissor.
        // Nothing consumes depth after a present-only fused pass. Readback still
        // needs preserved depth on test targets.
        var color = new D3D12_RENDER_PASS_RENDER_TARGET_DESC
        {
            cpuDescriptor = rtv,
            BeginningAccess = new() { Type = damage.HasValue ?
                D3D12_RENDER_PASS_BEGINNING_ACCESS_TYPE.D3D12_RENDER_PASS_BEGINNING_ACCESS_TYPE_PRESERVE :
                D3D12_RENDER_PASS_BEGINNING_ACCESS_TYPE.D3D12_RENDER_PASS_BEGINNING_ACCESS_TYPE_DISCARD },
            EndingAccess = new() { Type = D3D12_RENDER_PASS_ENDING_ACCESS_TYPE.D3D12_RENDER_PASS_ENDING_ACCESS_TYPE_PRESERVE },
        };
        var depth = new D3D12_RENDER_PASS_DEPTH_STENCIL_DESC
        {
            cpuDescriptor = dsv,
            DepthBeginningAccess = new() { Type = damage.HasValue ?
                D3D12_RENDER_PASS_BEGINNING_ACCESS_TYPE.D3D12_RENDER_PASS_BEGINNING_ACCESS_TYPE_PRESERVE :
                D3D12_RENDER_PASS_BEGINNING_ACCESS_TYPE.D3D12_RENDER_PASS_BEGINNING_ACCESS_TYPE_CLEAR },
            DepthEndingAccess = new() { Type = preserveDepth ?
                D3D12_RENDER_PASS_ENDING_ACCESS_TYPE.D3D12_RENDER_PASS_ENDING_ACCESS_TYPE_PRESERVE :
                D3D12_RENDER_PASS_ENDING_ACCESS_TYPE.D3D12_RENDER_PASS_ENDING_ACCESS_TYPE_DISCARD },
            StencilBeginningAccess = new() { Type = D3D12_RENDER_PASS_BEGINNING_ACCESS_TYPE.D3D12_RENDER_PASS_BEGINNING_ACCESS_TYPE_NO_ACCESS },
            StencilEndingAccess = new() { Type = D3D12_RENDER_PASS_ENDING_ACCESS_TYPE.D3D12_RENDER_PASS_ENDING_ACCESS_TYPE_NO_ACCESS },
        };
        if (!damage.HasValue)
        {
            depth.DepthBeginningAccess.Clear.ClearValue.Format = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT;
            depth.DepthBeginningAccess.Clear.ClearValue.DepthStencil.Depth = 1;
        }
        output->BeginRenderPass(1, &color, &depth, D3D12_RENDER_PASS_FLAGS.D3D12_RENDER_PASS_FLAG_NONE);
        _recordedFusedOutputPass = true;
        return output;
    }

    internal bool SupportsFusedOutputPass()
    {
        if (_supportsFusedOutputPass is { } supported)
            return supported;
        D3D12_FEATURE_DATA_D3D12_OPTIONS18 options = default;
        supported = _device->CheckFeatureSupport(D3D12_FEATURE.D3D12_FEATURE_D3D12_OPTIONS18, &options,
            (uint)sizeof(D3D12_FEATURE_DATA_D3D12_OPTIONS18)).Value >= 0 && options.RenderPassesValid;
        _supportsFusedOutputPass = supported;
        return supported;
    }

    private void BindFusedTerrainSky(ID3D12GraphicsCommandList* commands, in FusedTerrainSkyDraw background)
    {
        // Earlier opaque batches use the ordinary terrain raster state. Only
        // the batch carrying the sky triangle needs the rate image.
        if (background.RasterRates != 0)
            BindSkyRasterRates((ID3D12GraphicsCommandList5*)background.RasterRates, fused: true);
        if (background.Style != FusedTerrainStyle.Color)
        {
            var pipeline = _fusedLitTerrainSkyPipelines![(int)background.Style - 1];
            commands->SetPipelineState((ID3D12PipelineState*)(_recordedSkyExteriorPrefilter ? pipeline.Exterior : pipeline.Interior));
            var heap = _shadowSrv;
            commands->SetDescriptorHeaps(1, &heap);
            commands->SetGraphicsRootSignature(_fusedLitTerrainSkyRoot);
            var terrainDescriptors = heap->GetGPUDescriptorHandleForHeapStart();
            var atlasDescriptors = terrainDescriptors;
            atlasDescriptors.ptr += (FirstTextureDescriptor + MaxTextureSlots) * _device->GetDescriptorHandleIncrementSize(
                D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
            var frame = background.Atmosphere + FusedSkyConstantStride;
            commands->SetGraphicsRootConstantBufferView(0, frame);
            commands->SetGraphicsRootDescriptorTable(1, terrainDescriptors);
            commands->SetGraphicsRootConstantBufferView(2, IsFusedAppearance(background.Style) ? FrameTerrainMaterialAddress : frame);
            commands->SetGraphicsRootDescriptorTable(3, atlasDescriptors);
            commands->SetGraphicsRootConstantBufferView(4, background.Atmosphere);
            BindSnowGroundTable(commands, 1);
            return;
        }
        commands->SetPipelineState(!_flatFusedSky && _recordedSkyExteriorPrefilter
            ? _fusedTerrainSkyExterior : _fusedTerrainSkyInterior);
        commands->SetGraphicsRootSignature(_fusedTerrainSkyRoot);
        var terrain = background.Terrain;
        commands->SetGraphicsRoot32BitConstants(0, FrameConstantCount, &terrain, 0);
        BindSnowGroundTable(commands, _flatFusedSky ? 1u : 3u);
        if (_flatFusedSky)
        {
            var flat = background.Flat;
            commands->SetGraphicsRoot32BitConstants(0, FlatBackgroundConstantCount, &flat, FrameConstantCount);
            return;
        }
        var atlas = _skyPrefilterDescriptors->GetGPUDescriptorHandleForHeapStart();
        atlas.ptr += _device->GetDescriptorHandleIncrementSize(
            D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        commands->SetGraphicsRootDescriptorTable(1, atlas);
        commands->SetGraphicsRootConstantBufferView(2, background.Atmosphere);
    }

    private static bool IsFusedAppearance(FusedTerrainStyle style) =>
        style is FusedTerrainStyle.Appearance or FusedTerrainStyle.AppearanceShadow;

    private void PrepareFusedLitPipeline(bool exterior, FusedTerrainStyle style)
    {
        // Session pipelines carry the default sampler and shaders. The filtered preview keeps its own
        // set, so renderers with different options can share one session.
        var session = TerrainMipTailPreview ? null : _session;
        if (_fusedLitTerrainSkyRoot == null)
        {
            Span<nint> root = stackalloc nint[1];
            if (session?.TryAcquireAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.FusedLitRoot, root) == true)
                _fusedLitTerrainSkyRoot = (ID3D12RootSignature*)root[0];
            else
            {
                _fusedLitTerrainSkyRoot = CreateFrameRoot(0, terrainAppearance: true, fusedSky: true, snowGround: true);
                FusedPipelineCreationsForTests++;
                session?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.FusedLitRoot,
                    [(nint)_fusedLitTerrainSkyRoot]);
            }
        }
        _fusedLitTerrainSkyPipelines ??= new FusedLitPipelines[(int)FusedTerrainStyle.PbrShadow];
        ref var pair = ref _fusedLitTerrainSkyPipelines[(int)style - 1];
        if (pair.Interior != 0 && pair.Exterior != 0)
            return;
        var set = style switch
        {
            FusedTerrainStyle.Shadow => D3D12DeviceSession.AtlasPipelineSet.FusedShadow,
            FusedTerrainStyle.Appearance => D3D12DeviceSession.AtlasPipelineSet.FusedAppearance,
            FusedTerrainStyle.AppearanceShadow => D3D12DeviceSession.AtlasPipelineSet.FusedAppearanceShadow,
            FusedTerrainStyle.Pbr => D3D12DeviceSession.AtlasPipelineSet.FusedPbr,
            FusedTerrainStyle.PbrShadow => D3D12DeviceSession.AtlasPipelineSet.FusedPbrShadow,
            _ => throw new ArgumentOutOfRangeException(nameof(style)),
        };
        Span<nint> objects = stackalloc nint[2];
        if (pair.Interior == 0 && pair.Exterior == 0 &&
            session?.TryAcquireAtlasPipelines(_device, set, objects) == true)
        {
            pair.Interior = objects[0];
            pair.Exterior = objects[1];
            return;
        }
        ref var required = ref (exterior ? ref pair.Exterior : ref pair.Interior);
        if (required == 0)
            required = (nint)CreateFusedLitVariant(exterior, style);
        // Prewarm only this used style. Optional opposite-mode failure must
        // preserve the supported variant and must not publish a partial pair.
        try
        {
            ref var opposite = ref (exterior ? ref pair.Interior : ref pair.Exterior);
            ref var attempted = ref (exterior ? ref pair.InteriorPrewarmAttempted : ref pair.ExteriorPrewarmAttempted);
            if (session is not null && opposite == 0 && !attempted)
            {
                attempted = true;
                opposite = (nint)CreateFusedLitVariant(!exterior, style);
            }
        }
        catch (GpuNativeException error) when (error.HResult is (TextureOutOfMemory or TextureUnsupported or SkyVrsInvalidArgument) && !IsRemoved) { }
        if (pair.Interior != 0 && pair.Exterior != 0)
            session?.RetainAtlasPipelines(_device, set, [pair.Interior, pair.Exterior]);
    }

    private ID3D12PipelineState* CreateFusedLitVariant(bool exterior, FusedTerrainStyle style)
    {
        var pipeline = CreateFramePipeline(_fusedLitTerrainSkyRoot, sky: false, normals: true,
            shadow: style is FusedTerrainStyle.Shadow or FusedTerrainStyle.AppearanceShadow or FusedTerrainStyle.PbrShadow,
            terrainPbr: style is FusedTerrainStyle.Pbr or FusedTerrainStyle.PbrShadow, terrainAppearance: IsFusedAppearance(style),
            skyExteriorPrefilter: exterior, fusedSky: true);
        FusedPipelineCreationsForTests++;
        return pipeline;
    }

    private static void WriteFusedLitTerrainConstants(byte* slot, in DrawConstants terrain, in Matrix4x4 view,
        ShadowConstants shadows, bool appearance, PbrMaterialDescriptor? material)
    {
        var constants = appearance ? terrain with { Tint = new(HalfEye(view), 0), SunDirection = ParallelLight(terrain, view) } : terrain;
        if (material is not null)
        {
            constants = PreparePbrDrawConstants(terrain, view, material);
            shadows = shadows with { LightZ = shadows.LightZ with { W = material.Emissive.Z } };
            *(Vector3*)(slot + (FrameConstantCount + ShadowConstantCount) * sizeof(float)) = HalfEye(view);
        }
        *(DrawConstants*)slot = constants;
        *(ShadowConstants*)(slot + FrameConstantCount * sizeof(float)) = shadows;
    }

    private void EnsureFusedLitAtlasDescriptors()
    {
        if (_fusedLitAtlasDescriptorsReady)
            return;
        var handle = _shadowSrv->GetCPUDescriptorHandleForHeapStart();
        var increment = _device->GetDescriptorHandleIncrementSize(
            D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        handle.ptr += (FirstTextureDescriptor + MaxTextureSlots) * increment;
        for (var index = 0; index < AtlasResourceCount; index++)
        {
            var resource = (ID3D12Resource*)_skyAtlasResources[index];
            var view = CreateAtlasView(index, resource->GetDesc().Format);
            _device->CreateShaderResourceView(resource, &view, handle);
            handle.ptr += increment;
        }
        var chart = new D3D12_SHADER_RESOURCE_VIEW_DESC
        {
            Format = _skyPrefilterFields->GetDesc().Format,
            ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE2D,
            Shader4ComponentMapping = 5768,
            Texture2D = new() { MipLevels = 1 },
        };
        _device->CreateShaderResourceView(_skyPrefilterFields, &chart, handle);
        _fusedLitAtlasDescriptorsReady = true;
    }

    internal ulong FusedPipelineCreationsForTests { get; private set; }

    internal (nint Root, nint Interior, nint Exterior) FusedLitPipelineHandlesForTests(FusedTerrainStyle style)
    {
        var pair = _fusedLitTerrainSkyPipelines?[(int)style - 1] ?? default;
        return ((nint)_fusedLitTerrainSkyRoot, pair.Interior, pair.Exterior);
    }

    internal (nint Root, nint Interior, nint Exterior) FusedColorPipelineHandlesForTests =>
        ((nint)_fusedTerrainSkyRoot, (nint)_fusedTerrainSkyInterior, (nint)_fusedTerrainSkyExterior);

    internal bool TryPrepareFusedTerrainSkyPipeline(bool exterior, FusedTerrainStyle style = FusedTerrainStyle.Color)
    {
        var lit = style != FusedTerrainStyle.Color;
        if (lit && _fusedLitTerrainSkyUnavailable)
            return false;
        try
        {
            if (lit)
            {
                // Reserve the shared heap before recording any Atlas work. An optional
                // resource failure can then leave the ordinary terrain and sky path intact.
                EnsureFrameSrv();
                PrepareFusedLitPipeline(exterior, style);
            }
            else
            {
                if (!_flatFusedSky)
                    PrepareFusedColorPipelines(exterior);
                if (_fusedTerrainSkyRoot == null)
                    _fusedTerrainSkyRoot = _flatFusedSky ? CreateFrameRoot(FrameConstantCount + FlatBackgroundConstantCount, snowGround: true) :
                        CreateFrameRoot(FrameConstantCount, fusedSky: true, snowGround: true);
                ref var pipeline = ref (exterior ? ref _fusedTerrainSkyExterior : ref _fusedTerrainSkyInterior);
                if (pipeline == null)
                    pipeline = CreateFramePipeline(_fusedTerrainSkyRoot, sky: false, normals: true,
                        skyExteriorPrefilter: exterior, fusedSky: !_flatFusedSky, flatFusedSky: _flatFusedSky);
            }
            if (_flatFusedSky || _fusedTerrainSkyConstants != null)
                return true;

            var description = Buffer((ulong)(_frames.Length * 2 * FusedSkyConstantStride));
            var bytes = _device->GetResourceAllocationInfo(1, 1, &description).SizeInBytes;
            if (bytes is 0 or ulong.MaxValue || !D3D12SharedSkyTable.TryReserveTransient(bytes))
                return false;

            ID3D12Resource* resource = null;
            try
            {
                resource = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                    description, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
                D3D12_RANGE unread = default;
                void* mapped = null;
                Check(resource->Map(0, &unread, &mapped), "Map fused terrain sky constants");
                ObserveResource(resource, D3D12ResourceOwner.Texture, bytes);
                _fusedTerrainSkyConstants = resource;
                _mappedFusedTerrainSky = (byte*)mapped;
                _fusedTerrainSkyBytes = bytes;
                return true;
            }
            finally
            {
                if (_fusedTerrainSkyConstants == null)
                {
                    Release(resource);
                    D3D12SharedSkyTable.ReleaseTransient(bytes);
                }
            }
        }
        catch (GpuNativeException error) when (error.HResult is (TextureOutOfMemory or TextureUnsupported) && !IsRemoved)
        {
            if (lit)
                _fusedLitTerrainSkyUnavailable = true;
            else
                _fusedTerrainSkyUnavailable = true;
            return false;
        }
    }

    private void PublishFusedTerrainSky()
    {
        if (_recordedFusedMaterialPrefix && SkyFusedMaterialPrefixesForTests++ == 0)
        {
            try { Console.WriteLine("SKY FUSED MATERIAL active with ordinary terrain prefix and shared sky tail"); }
            catch (IOException) { }
        }
        if (_recordedFusedOutputPass && SkyFusedOutputPassesForTests++ == 0)
        {
            try { Console.WriteLine("SKY FUSED OUTPUT active with native attachment load/store actions"); }
            catch (IOException) { }
        }
        if (!_recordedFusedTerrainSky || _recordedDamageFlatClearOnly || _recordedDamageFlatTerrainClear ||
            _recordedAtlasRectRestore || _recordedAtlasTerrainOverPreservedColor ||
            SkyFusedTerrainDrawsForTests++ != 0)
            return;
        try
        {
            Console.WriteLine("SKY FUSED TERRAIN active with zero standalone sky draws");
            if (_flatFusedSky)
                Console.WriteLine("SKY FUSED FLAT background active");
        }
        catch (IOException) { }
    }

    private void PrewarmFusedColorPipelines()
    {
        if (_session is null || !TwilightPreviewEnabledForTests || !_enableSkyAtlasPrefilter ||
            !_enableFusedTerrainSky || _flatFusedSky || _enableSkySplitDraw || !SkySolarTableEnabledForTests ||
            !SupportsAdaptiveSkyRates() || !SupportsFusedOutputPass())
            return;
        try { PrepareFusedColorPipelines(exterior: false); }
        catch (GpuNativeException error) when (error.HResult is (TextureOutOfMemory or TextureUnsupported or SkyVrsInvalidArgument) && !IsRemoved)
        {
            // Startup warming is optional. A later required mode retains the
            // normal preparation/fallback behavior, including exterior-only use.
        }
    }

    private void PrepareFusedColorPipelines(bool exterior)
    {
        if (_fusedTerrainSkyInterior != null && _fusedTerrainSkyExterior != null)
            return;

        Span<nint> objects = stackalloc nint[3];
        if (_fusedTerrainSkyRoot == null &&
            _session?.TryAcquireAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.FusedColor, objects) == true)
        {
            _fusedTerrainSkyRoot = (ID3D12RootSignature*)objects[0];
            _fusedTerrainSkyInterior = (ID3D12PipelineState*)objects[1];
            _fusedTerrainSkyExterior = (ID3D12PipelineState*)objects[2];
            return;
        }
        if (_fusedTerrainSkyRoot == null)
        {
            _fusedTerrainSkyRoot = CreateFrameRoot(FrameConstantCount, fusedSky: true, snowGround: true);
            FusedPipelineCreationsForTests++;
        }
        ref var required = ref (exterior ? ref _fusedTerrainSkyExterior : ref _fusedTerrainSkyInterior);
        if (required == null)
            required = CreateFusedColorVariant(exterior);
        try
        {
            ref var opposite = ref (exterior ? ref _fusedTerrainSkyInterior : ref _fusedTerrainSkyExterior);
            ref var attempted = ref (exterior ? ref _fusedColorInteriorPrewarmAttempted : ref _fusedColorExteriorPrewarmAttempted);
            if (_session is not null && opposite == null && !attempted)
            {
                attempted = true;
                opposite = CreateFusedColorVariant(!exterior);
            }
        }
        catch (GpuNativeException error) when (error.HResult is (TextureOutOfMemory or TextureUnsupported or SkyVrsInvalidArgument) && !IsRemoved) { }
        if (_fusedTerrainSkyInterior != null && _fusedTerrainSkyExterior != null)
            _session?.RetainAtlasPipelines(_device, D3D12DeviceSession.AtlasPipelineSet.FusedColor,
                [(nint)_fusedTerrainSkyRoot, (nint)_fusedTerrainSkyInterior, (nint)_fusedTerrainSkyExterior]);
    }

    private ID3D12PipelineState* CreateFusedColorVariant(bool exterior)
    {
        var pipeline = CreateFramePipeline(_fusedTerrainSkyRoot, sky: false, normals: true,
            skyExteriorPrefilter: exterior, fusedSky: true);
        FusedPipelineCreationsForTests++;
        return pipeline;
    }

    private void ReleaseFusedTerrainSky()
    {
        if (_mappedFusedTerrainSky != null)
            _fusedTerrainSkyConstants->Unmap(0, null);
        ReleaseObservedResource(_fusedTerrainSkyConstants);
        if (_fusedTerrainSkyBytes != 0)
            D3D12SharedSkyTable.ReleaseTransient(_fusedTerrainSkyBytes);
        Release(_fusedTerrainSkyExterior);
        Release(_fusedTerrainSkyInterior);
        Release(_fusedTerrainSkyRoot);
        if (_fusedLitTerrainSkyPipelines is { } pipelines)
            foreach (var pipeline in pipelines)
            {
                Release((ID3D12PipelineState*)pipeline.Interior);
                Release((ID3D12PipelineState*)pipeline.Exterior);
            }
        _fusedLitTerrainSkyPipelines = null;
        Release(_fusedLitTerrainSkyRoot);
        _fusedLitTerrainSkyRoot = null;
        _mappedFusedTerrainSky = null;
        _fusedTerrainSkyConstants = null;
        _fusedTerrainSkyBytes = 0;
        _fusedTerrainSkyExterior = _fusedTerrainSkyInterior = null;
        _fusedTerrainSkyRoot = null;
        _fusedColorInteriorPrewarmAttempted = _fusedColorExteriorPrewarmAttempted = false;
    }

    private struct FusedLitPipelines
    {
        internal nint Interior;
        internal nint Exterior;
        internal bool InteriorPrewarmAttempted;
        internal bool ExteriorPrewarmAttempted;
    }

    internal enum FusedTerrainStyle { Color, Shadow, Appearance, AppearanceShadow, Pbr, PbrShadow }

    internal readonly record struct FlatTerrainBackground(Vector4 Clip, uint FirstSkyVertex);
    internal readonly record struct FusedTerrainSkyDraw(int Batch, uint TerrainVertexCount, DrawConstants Terrain, ulong Atmosphere,
        FlatTerrainBackground Flat = default, FusedTerrainStyle Style = FusedTerrainStyle.Color, nint RasterRates = 0, uint MaterialPrefixVertices = 0);
}
