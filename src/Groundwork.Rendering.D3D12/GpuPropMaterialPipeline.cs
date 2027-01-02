using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    internal const uint PropMaterialConstantCount = FrameConstantCount + 4;
    internal const uint PropMaterialRootDwords = PropMaterialConstantCount + 2 + 2 + 1 + 2 + 1;
    private ID3D12RootSignature* _propMaterialRoot;
    private ID3D12PipelineState* _propMaterialPipeline;
    private bool _propMaterialUnavailable;

    private bool TryPreparePropMaterialPipeline()
    {
        if (_propMaterialPipeline != null)
            return true;
        if (_propMaterialUnavailable)
            return false;
        ID3D12RootSignature* preparedRoot = null;
        try
        {
            EnsureFrameSrv();
            preparedRoot = CreateFrameRoot(PropMaterialConstantCount, props: true, propMaterials: true);
            _propMaterialPipeline = CreateFramePipeline(preparedRoot, sky: false, props: true, propMaterials: true);
            _propMaterialRoot = preparedRoot;
            preparedRoot = null;
            PreparePropMaterialFadePipeline();
            return true;
        }
        catch (GpuNativeException error) when ((error.HResult == PipelineOutOfMemory || error.HResult == TextureUnsupported) && !IsRemoved)
        {
            _propMaterialUnavailable = true;
            return false;
        }
        finally
        {
            Release(preparedRoot);
        }
    }

    private bool PropMaterialBindingMatches(uint material, bool alphaMaskRequired)
    {
        var materials = _frameTerrainMaterials?.PropMaterials;
        if (!alphaMaskRequired)
            return materials is null || !materials.HasAlphaMasks || !materials.HasAlphaMask(material);
        return FramePropMaterialAddress != 0 && materials is not null &&
            materials.TryGetAlphaMaskMap(material, out var map) &&
            map.Identity.RendererEpoch == _frameTerrainMaterials!.View.View.RendererEpoch &&
            FindTexture(map.Identity) is { Ready: true };
    }

    private bool BindPropMaterialGroup(ID3D12GraphicsCommandList* commands, in RenderScene scene,
        in Matrix4x4 projection, uint material, ulong payload, ulong references)
    {
        if (FramePropMaterialAddress == 0 || _frameTerrainMaterials?.PropMaterials is not { } materials ||
            !TryPreparePropMaterialPipeline())
            return false;
        var fogColor = scene.Fog is { } fog ? new Vector4(fog.Color, fog.MaxOpacity) : Vector4.Zero;
        var fogDepth = scene.Fog is { MaxOpacity: > 0 } depth ? GetFogDepthConstants(depth) : Vector4.Zero;
        var direction = Vector4.Zero;
        var direct = Vector4.Zero;
        var ambient = Vector4.One;
        if (scene.Sunlight is { } sunlight)
        {
            direction = new(Vector3.Normalize(sunlight.Direction), 1);
            direct = new(sunlight.MaterialDirect, 0);
            ambient = new(sunlight.Ambient, 0);
        }
        var constants = new PropMaterialDrawConstants(
            new(projection, scene.Tint, fogColor, fogDepth, direction, direct, ambient),
            HalfEye(scene.View), (uint)materials.FindRow(material));
        // A group that fades in part binds the fade pipeline afterwards with the same constants.
        _propFadeMaterialConstants = constants;
        commands->SetPipelineState(_propMaterialPipeline);
        commands->SetGraphicsRootSignature(_propMaterialRoot);
        commands->SetGraphicsRoot32BitConstants(0, PropMaterialConstantCount, &constants, 0);
        BindPropMaterialInputs(commands, payload, references);
        ObserveFramePropMaterials();
        return true;
    }

    private void BindPropMaterialInputs(ID3D12GraphicsCommandList* commands, ulong payload, ulong references)
    {
        commands->SetGraphicsRootShaderResourceView(1, payload);
        commands->SetGraphicsRootShaderResourceView(2, references);
        var heap = _shadowSrv;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetGraphicsRootDescriptorTable(3, TextureGpuDescriptor(0));
        commands->SetGraphicsRootConstantBufferView(4, FramePropMaterialAddress);
        BindPropCloudShadow(commands, 5);
    }

    private void ReleasePropMaterialPipeline()
    {
        ReleasePropMaterialFadePipeline();
        Release(_propMaterialPipeline);
        Release(_propMaterialRoot);
        _propMaterialPipeline = null;
        _propMaterialRoot = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly struct PropMaterialDrawConstants(DrawConstants frame, Vector3 halfEye, uint materialRow)
    {
        internal readonly DrawConstants Frame = frame;
        internal readonly Vector3 HalfEye = halfEye;
        internal readonly uint MaterialRow = materialRow;
    }
}
