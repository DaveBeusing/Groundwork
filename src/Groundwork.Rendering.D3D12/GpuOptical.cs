using System.Numerics;
using Groundwork.Rendering.Optics;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

/// <summary>Actual selected output branch. No visibility, content, or fence authority.</summary>
public enum D3D12OpticalStatus { Disabled, Ready, LegacyFallback, InvalidView }

internal sealed unsafe partial class GpuDevice
{
    internal const int OpticalMaximumPixels = 1920 * 1080;
    private const ulong OpticalMaximumAlignedColorBytes = 32 * 1024 * 1024;
    private readonly bool _opticalEnabled;
    private ID3D12Resource* _opticalColor;
    private ID3D12Resource* _opticalConstants;
    private byte* _opticalMapped;
    private ID3D12DescriptorHeap* _opticalRtv;
    private ID3D12RootSignature* _opticalRoot;
    private ID3D12PipelineState* _opticalPipeline;
    private int _opticalWidth, _opticalHeight;
    private D3D12OpticalStatus _lastOpticalStatus;
    private bool _opticalPreparationFailed;
    internal D3D12OpticalStatus OpticalStatusForTests => _lastOpticalStatus;
    private uint OpticalFirstDescriptor => FirstTextureDescriptor + MaxTextureSlots +
        (_enableFusedTerrainSky ? AtlasResourceCount + 1u : 0u);

    private bool TryPrepareOpticalTarget(int width, int height)
    {
        if ((long)width * height > OpticalMaximumPixels) return false;
        if (_opticalColor != null && _opticalWidth == width && _opticalHeight == height) return true;
        if (!IsIdle) return false;
        ReleaseOpticalTarget();
        try
        {
            var description = Texture(width, height, DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT,
                D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_RENDER_TARGET);
            var allocation = _device->GetResourceAllocationInfo(1, 1, &description).SizeInBytes;
            if (allocation == 0 || allocation > OpticalMaximumAlignedColorBytes) return false;
            var clear = new D3D12_CLEAR_VALUE { Format = DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT };
            _opticalColor = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, description,
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE, &clear);
            ObserveResource(_opticalColor, D3D12ResourceOwner.Optical, allocation);
            _opticalRtv = CreateHeap(_device, D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_RTV);
            _device->CreateRenderTargetView(_opticalColor, null, _opticalRtv->GetCPUDescriptorHandleForHeapStart());
            EnsureFrameSrv();
            WriteTextureSrv(_opticalColor, DXGI_FORMAT.DXGI_FORMAT_R16G16B16A16_FLOAT, OpticalFirstDescriptor);
            WriteTextureSrv(_depth, DXGI_FORMAT.DXGI_FORMAT_R32_FLOAT, OpticalFirstDescriptor + 1);
            if (_opticalConstants == null)
            {
                _opticalConstants = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                    Buffer((ulong)(_frames.Length * 256)), D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
                ObserveResource(_opticalConstants, D3D12ResourceOwner.Optical);
                void* mapped = null;
                var unread = new D3D12_RANGE();
                Check(_opticalConstants->Map(0, &unread, &mapped), "Map optical frame constants");
                _opticalMapped = (byte*)mapped;
            }
            if (_opticalRoot == null)
            {
                _opticalRoot = CreateOpticalRoot();
                _opticalPipeline = CreateFramePipeline(_opticalRoot, sky: true, opticalComposite: true);
            }
            _opticalWidth = width;
            _opticalHeight = height;
            return true;
        }
        catch (GpuNativeException error) when (error.HResult is TextureOutOfMemory or TextureUnsupported && !IsRemoved)
        {
            ReleaseOpticalTarget();
            if (_opticalConstants != null && _opticalMapped == null)
            {
                ReleaseObservedResource(_opticalConstants);
                _opticalConstants = null;
            }
            if (_opticalRoot != null && _opticalPipeline == null)
            {
                Release(_opticalRoot);
                _opticalRoot = null;
            }
            return false;
        }
    }

    private ID3D12RootSignature* CreateOpticalRoot()
    {
        D3D12_DESCRIPTOR_RANGE range = new()
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = 2,
        };
        D3D12_ROOT_PARAMETER* parameters = stackalloc D3D12_ROOT_PARAMETER[2];
        parameters[0] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV };
        parameters[1] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &range },
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        D3D12_ROOT_SIGNATURE_DESC description = new() { NumParameters = 2, pParameters = parameters };
        ID3DBlob* blob = null;
        ID3DBlob* error = null;
        try
        {
            Check(SerializeRootSignature(&description, D3D_ROOT_SIGNATURE_VERSION.D3D_ROOT_SIGNATURE_VERSION_1,
                &blob, &error), "Serialize optical root");
            ID3D12RootSignature* root = null;
            var result = _device->CreateRootSignature(0, blob->GetBufferPointer(), blob->GetBufferSize(),
                __uuidof<ID3D12RootSignature>(), (void**)&root);
            if (result.Value < 0) Release(root);
            Check(result, "Create optical root");
            return root;
        }
        finally { Release(error); Release(blob); }
    }

    private bool ValidOpticalView(in RenderFrame frame, RenderScene? subsequent)
    {
        if (subsequent.HasValue || frame.Sky is not { Optical: { } profile } sky || !profile.IsValid ||
            sky.EyeMeters.LengthSquared() < sky.PlanetRadiusMeters * (double)sky.PlanetRadiusMeters ||
            PropStream is { HasTransparentAssets: true }) return false;
        if (frame.Scene is not { } scene) return true;
        var forward = -new Vector3(scene.View.M13, scene.View.M23, scene.View.M33);
        var up = new Vector3(scene.View.M12, scene.View.M22, scene.View.M32);
        if (!Matrix4x4.Invert(scene.View, out var inverse) ||
            MathF.Abs(scene.VerticalFieldOfView - sky.VerticalFieldOfView) > 0.0001f ||
            Vector3.DistanceSquared(forward, sky.Forward) > 0.000001f ||
            Vector3.DistanceSquared(up, sky.Up) > 0.000001f) return false;
        var origin = scene.PropOrigin ?? profile.SceneOrigin;
        if (origin is not { IsValid: true }) return false;
        var local = inverse.Translation;
        var eye = scene.PropOrigin.HasValue ? scene.PropEye :
            new PropPoint(origin.Value.X + local.X, origin.Value.Y + local.Y, origin.Value.Z + local.Z);
        if (!eye.IsValid) return false;
        var expectedLocal = new Vector3((float)(eye.X - origin.Value.X), (float)(eye.Y - origin.Value.Y),
            (float)(eye.Z - origin.Value.Z));
        // Four float epsilons of the represented scale, with a 1mm floor. Origins are canonical doubles.
        var localTolerance = MathF.Max(.001f, expectedLocal.Length() * 4 * 1.1920929e-7f);
        var eyeTolerance = MathF.Max(.001f, sky.PlanetRadiusMeters * 4 * 1.1920929e-7f);
        return Vector3.DistanceSquared(expectedLocal, local) <= localTolerance * localTolerance &&
            Vector3.DistanceSquared(new((float)eye.X, (float)eye.Y, (float)eye.Z), sky.EyeMeters) <= eyeTolerance * eyeTolerance;
    }

    private bool PrepareOpticalDrawPipelines(bool props)
    {
        if (props && PropStream is { } stream)
        {
            lock (stream.Gate)
                if (!TryInitializeProps(stream)) return false;
            if (FramePropMaterialAddress != 0 && !TryPreparePropMaterialPipeline()) return false;
        }
        return _opticalPipelinesAvailable;
    }

    private void DrawOpticalComposite(ID3D12GraphicsCommandList* commands, GpuTarget target,
        in RenderFrame frame, ref FrameSkyPreparation preparation)
    {
        ref readonly var sky = ref preparation.Get(target, frame.Sky!.Value);
        var profile = frame.Sky.Value.Optical!.Value;
        var lens = frame.Scene is { } scene
            ? Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView, (float)target.Width / target.Height,
                scene.NearPlane, scene.FarPlane) : default;
        var preparedSky = TwilightPreviewEnabledForTests ? sky with
        { RayleighScale = sky.RayleighScale with { W = 1 / sky.RayleighScale.W },
          AerosolScale = sky.AerosolScale with { W = 1 / sky.AerosolScale.W } } : sky;
        var constants = new OpticalConstants(preparedSky, new(lens.M33, lens.M43 / frame.Sky.Value.PlanetRadiusMeters, profile.Exposure,
            profile.Quality == RenderOpticalQuality.FullResolution64 ? 64 : 128));
        var offset = _nextFrame * 256;
        *(OpticalConstants*)(_opticalMapped + offset) = constants;
        ObserveUse(_opticalConstants);
        ObserveUse(_opticalColor);
        ObserveUse(_depth);
        ObserveUse(target.Buffer);
        commands->OMSetRenderTargets(0, null, false, null);
        RecordTransition(commands, _opticalColor, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        RecordTransition(commands, target.Buffer, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PRESENT,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_RENDER_TARGET);
        var rtv = target.Rtv;
        BindFrameRaster(commands, target);
        commands->OMSetRenderTargets(1, &rtv, false, null);
        commands->SetPipelineState(_opticalPipeline);
        commands->SetGraphicsRootSignature(_opticalRoot);
        var heap = _shadowSrv;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetGraphicsRootConstantBufferView(0, _opticalConstants->GetGPUVirtualAddress() + (uint)offset);
        var descriptor = heap->GetGPUDescriptorHandleForHeapStart();
        descriptor.ptr += OpticalFirstDescriptor * _device->GetDescriptorHandleIncrementSize(
            D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        commands->SetGraphicsRootDescriptorTable(1, descriptor);
        commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        commands->DrawInstanced(3, 1, 0, 0);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);
    }

    private void ReleaseOpticalTarget()
    {
        ReleaseObservedResource(_opticalColor);
        Release(_opticalRtv);
        _opticalColor = null;
        _opticalRtv = null;
        _opticalWidth = _opticalHeight = 0;
    }

    private void ReleaseOpticalResources()
    {
        ReleaseOpticalTarget();
        if (_opticalMapped != null) _opticalConstants->Unmap(0, null);
        _opticalMapped = null;
        ReleaseObservedResource(_opticalConstants);
        _opticalConstants = null;
        Release(_opticalPipeline);
        Release(_opticalRoot);
        _opticalPipeline = null;
        _opticalRoot = null;
        ReleaseOpticalPipelinePeers();
    }

    private readonly record struct OpticalConstants(SkyConstants Sky, Vector4 DepthExposureSamples);
}
