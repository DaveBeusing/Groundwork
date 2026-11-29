using System.Numerics;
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
    private bool _recordedFusedTerrainSky;
    private bool _recordedFusedOutputPass;
    private bool? _supportsFusedOutputPass;
    private ID3D12RootSignature* _fusedTerrainSkyRoot;
    private ID3D12PipelineState* _fusedTerrainSkyInterior;
    private ID3D12PipelineState* _fusedTerrainSkyExterior;
    private ID3D12Resource* _fusedTerrainSkyConstants;
    private byte* _mappedFusedTerrainSky;
    private ulong _fusedTerrainSkyBytes;
    private bool _fusedTerrainSkyUnavailable;

    internal ulong SkyFusedTerrainDrawsForTests { get; private set; }
    internal ulong SkyFusedOutputPassesForTests { get; private set; }

    private bool CanReuseFusedDamage(GpuTarget target, in RenderScene scene, in RenderSky sky)
    {
        if (_enableSkySplitDraw || _fusedTerrainSkyUnavailable ||
            ActiveMeshGeometry is not { HasPackedNormals: true } meshes ||
            meshes.FindFusionBatch(PrepareTerrainDrawConstants(target, scene).WorldViewProjection, target,
                damage: null, out _, out _) < 0)
            return false;
        if (!CanFuseOrbitalLighting(meshes, scene))
            return false;
        if (_flatFusedSky)
            return TryPrepareFusedTerrainSkyPipeline(exterior: false);
        if (!_enableSkyAtlasPrefilter || _skyPrefilterUnavailable || !CanBindSkyVrs(target) || _skyAtlasResources[0] == 0 ||
            (_ownsSkyAtlasUpload && _skyAtlasNextUpload < AtlasResourceCount))
            return false;

        var atmosphere = PrepareSkyConstants(target, sky);
        var eye = new Vector3(atmosphere.EyeOuter.X, atmosphere.EyeOuter.Y, atmosphere.EyeOuter.Z);
        var distance = eye.LengthSquared();
        var inner = atmosphere.EyeOuter.W - .0001f;
        var outer = atmosphere.EyeOuter.W + .0001f;
        var exterior = distance > outer * outer;
        return (exterior || distance < inner * inner) && IsSolarTableProfile(atmosphere) &&
            TryPrepareFusedTerrainSkyPipeline(exterior);
    }

    private bool TryDrawFusedTerrainSky(ID3D12GraphicsCommandList* commands, GpuTarget target,
        in RenderScene scene, in RenderSky sky, D3D12_CPU_DESCRIPTOR_HANDLE dsv, bool preserveDepth, ScreenDamage? damage)
    {
        if (_fusedTerrainSkyUnavailable || _enableSkySplitDraw ||
            ActiveMeshGeometry is not { HasPackedNormals: true } meshes)
            return false;
        if (!CanFuseOrbitalLighting(meshes, scene))
            return false;
        if (!_flatFusedSky && (!CanBindSkyVrs(target) || _skyAtlasResources[0] == 0 ||
            (_ownsSkyAtlasUpload && _skyAtlasNextUpload < AtlasResourceCount)))
            return false;

        var terrain = PrepareTerrainDrawConstants(target, scene);
        var batch = meshes.FindFusionBatch(terrain.WorldViewProjection, target, damage, out var firstSkyVertex, out var skipped);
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
            RecordFusedTerrainDraw(commands, target, dsv, preserveDepth, damage, meshes,
                new(batch, firstSkyVertex, terrain, 0, flat));
            return true;
        }

        var atmosphere = PrepareSkyConstants(target, sky);
        var eye = new Vector3(atmosphere.EyeOuter.X, atmosphere.EyeOuter.Y, atmosphere.EyeOuter.Z);
        var outer = atmosphere.EyeOuter.W + .0001f;
        var exterior = eye.LengthSquared() > outer * outer;
        if (!IsSolarTableProfile(atmosphere) || !TryPrepareFusedTerrainSkyPipeline(exterior) ||
            !TryBindSkySolarTable(commands))
            return false;

        var rates = BindSkyAtlasPrefilter(commands, target, atmosphere, fused: true);
        if (rates == null)
            return false;

        try
        {
            // The queue owner only records into the next retired context's slice.
            var offset = _nextFrame * FusedSkyConstantStride;
            var slot = _mappedFusedTerrainSky + offset;
            *(SkyConstants*)slot = AdaptiveSkyGraphicsInputs(atmosphere, target);
            *(uint*)(slot + sizeof(SkyConstants)) = firstSkyVertex;
            var background = new FusedTerrainSkyDraw(batch, firstSkyVertex, terrain,
                _fusedTerrainSkyConstants->GetGPUVirtualAddress() + (uint)offset);

            RecordFusedTerrainDraw(commands, target, dsv, preserveDepth, damage, meshes, background);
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
        in FusedTerrainSkyDraw background)
    {
        var terrain = background.Terrain;
        commands->SetGraphicsRootSignature(_root);
        commands->SetGraphicsRoot32BitConstants(0, FrameConstantCount, &terrain, 0);
        var output = BeginFusedTerrainOutputPass(commands, target.Rtv, dsv, preserveDepth, damage);
        try
        {
            if (damage is { } changed)
            {
                var bounds = changed.Rect;
                commands->RSSetScissorRects(1, &bounds);
                _recordedAtlasDamage = changed;
            }
            meshes.Draw(commands, terrain.WorldViewProjection, shadows: false, textured: false,
                materialPipeline: null, target, damage, background);
        }
        finally
        {
            if (output != null)
            {
                output->EndRenderPass();
                output->Release();
            }
        }
        ObserveUse(target.Buffer);
        ObserveUse(_depth);
        ObserveUse(meshes.Resource);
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
        commands->SetPipelineState(!_flatFusedSky && _recordedSkyExteriorPrefilter
            ? _fusedTerrainSkyExterior : _fusedTerrainSkyInterior);
        commands->SetGraphicsRootSignature(_fusedTerrainSkyRoot);
        var terrain = background.Terrain;
        commands->SetGraphicsRoot32BitConstants(0, FrameConstantCount, &terrain, 0);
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

    private bool TryPrepareFusedTerrainSkyPipeline(bool exterior)
    {
        try
        {
            if (_fusedTerrainSkyRoot == null)
                _fusedTerrainSkyRoot = _flatFusedSky ? CreateFrameRoot(FrameConstantCount + FlatBackgroundConstantCount) :
                    CreateFrameRoot(FrameConstantCount, fusedSky: true);
            ref var pipeline = ref (exterior ? ref _fusedTerrainSkyExterior : ref _fusedTerrainSkyInterior);
            if (pipeline == null)
                pipeline = CreateFramePipeline(_fusedTerrainSkyRoot, sky: false, normals: true,
                    skyExteriorPrefilter: exterior, fusedSky: !_flatFusedSky, flatFusedSky: _flatFusedSky);
            if (_flatFusedSky || _fusedTerrainSkyConstants != null)
                return true;

            var description = Buffer((ulong)(_frames.Length * FusedSkyConstantStride));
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
            _fusedTerrainSkyUnavailable = true;
            return false;
        }
    }

    private void PublishFusedTerrainSky()
    {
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
        _mappedFusedTerrainSky = null;
        _fusedTerrainSkyConstants = null;
        _fusedTerrainSkyBytes = 0;
        _fusedTerrainSkyExterior = _fusedTerrainSkyInterior = null;
        _fusedTerrainSkyRoot = null;
    }

    internal readonly record struct FlatTerrainBackground(Vector4 Clip, uint FirstSkyVertex);
    internal readonly record struct FusedTerrainSkyDraw(int Batch, uint TerrainVertexCount, DrawConstants Terrain, ulong Atmosphere,
        FlatTerrainBackground Flat = default);
}
