using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

// Opt-in volumes in place of the far meshes of props (#618). They draw the same references with the same payloads and
// fades. Shadow maps keep the far mesh. A stream without volumes creates none of these objects, and a model whose
// volume is missing, not yet on the device or over the budget keeps its far mesh.
internal sealed unsafe partial class GpuDevice
{
    internal const uint PropVolumeModels = 16;
    /// <summary>Includes the alignment of the device and the staging buffer.</summary>
    internal const ulong MaximumPropVolumeBytes = 16 * 1024 * 1024;
    private const uint PropVolumeTextures = 3;
    private const uint PropVolumeConstantCount = FrameConstantCount + PropFadeConstantCount + 1;
    private const uint PropVolumeVertices = 18;
    private const int PropVolumeConstantStride = 512;
    private ID3D12RootSignature* _propVolumeRoot;
    private ID3D12PipelineState* _propVolumePipeline;
    private ID3D12PipelineState* _propVolumeShadowedPipeline;
    private bool _propVolumeShadowsUnavailable;
    private ID3D12Resource* _propVolumeConstants;
    private ID3D12Resource* _propVolumeStaging;
    private byte* _propVolumeMapped;
    private ulong _propVolumeBytes;
    private PropVolume[] _propVolumes = [];
    // The texture whose copy is in the current recording. It counts once that recording is on the queue.
    private (int Model, int Texture) _propVolumeCopy = (-1, 0);
    private bool _propVolumeUnavailable;
    private Vector3 _propVolumeEye;
    private float _propVolumePixel;
    internal Func<int?>? PropVolumeCreationFailureForTests;

    private sealed class PropVolume(int asset, RenderPropVolume source)
    {
        internal readonly int Asset = asset;
        internal readonly RenderPropVolume Source = source;
        internal readonly nint[] Textures = new nint[PropVolumeTextures];
        internal int Copied;
        internal bool Refused;
        internal bool IsReady => Copied == PropVolumeTextures;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct PropVolumeConstants
    {
        internal Vector3 Minimum;
        internal float CellSize;
        internal Vector4 Maximum, Origin, Cells;
        internal fixed float Fits[4 * RenderPropVolume.LevelCount * RenderPropVolume.ViewCount];
        internal fixed float Lights[4 * RenderPropVolume.LevelCount];
    }

    private uint PropVolumeFirstDescriptor => SnowGroundFirstDescriptor +
        (uint)_frames.Length * SnowGroundSceneSlots * SnowGroundDescriptorCount;

    private int ReadyPropVolumes
    {
        get
        {
            var ready = 0;
            foreach (var volume in _propVolumes)
                if (volume.IsReady) ready++;
            return ready;
        }
    }

    // A kept color must not hide that a volume is waiting for a frame that copies it.
    private bool HasWaitingPropVolumes(D3D12PropCells stream)
    {
        if (_propVolumeUnavailable) return false;
        for (var asset = 0; asset < stream.FarVolumes.Length; asset++)
            if (stream.FarVolumes[asset] is not null && FindPropVolume(asset) is null or { IsReady: false, Refused: false })
                return true;
        return false;
    }

    private PropVolume? FindPropVolume(int asset)
    {
        foreach (var volume in _propVolumes)
            if (volume.Asset == asset) return volume;
        return null;
    }

    /// <summary>Records the copy of at most one texture, before the first pass of a frame.</summary>
    private void PreparePropVolumes(ID3D12GraphicsCommandList* commands)
    {
        if (_propVolumeUnavailable || _propVolumeCopy.Model >= 0 || PropStream is not { HasFarVolumes: true } stream ||
            _propUnavailable || !AllowPropUploads || !IsIdle)
            return;
        lock (stream.Gate)
        {
            if (stream.Closed || !HasWaitingPropVolumes(stream))
            {
                ReleaseObservedResource(_propVolumeStaging);
                _propVolumeStaging = null;
                return;
            }
            try
            {
                if (_propVolumePipeline == null) CreatePropVolumePipeline();
                var index = Array.FindIndex(_propVolumes, static volume => volume is { IsReady: false, Refused: false });
                if (index < 0) index = AddPropVolume(stream);
                if (index >= 0) RecordPropVolumeCopy(commands, index);
            }
            catch (GpuNativeException) when (!IsRemoved)
            {
                // The recording does not use the new objects yet, and the far meshes stay.
                ReleasePropVolumes();
                _propVolumeUnavailable = true;
            }
        }
    }

    // All textures of a model are created together, so the budget never ends in the middle of one.
    private int AddPropVolume(D3D12PropCells stream)
    {
        var asset = 0;
        while (stream.FarVolumes[asset] is null || FindPropVolume(asset) is not null) asset++;
        var index = _propVolumes.Length;
        var volume = new PropVolume(asset, stream.FarVolumes[asset]!);
        var descriptions = stackalloc D3D12_RESOURCE_DESC[(int)PropVolumeTextures];
        for (var texture = 0; texture < PropVolumeTextures; texture++) descriptions[texture] = DescribePropVolume(volume.Source, texture);
        var bytes = 0UL;
        for (var texture = 0; texture < PropVolumeTextures; texture++)
            bytes += _device->GetResourceAllocationInfo(1, 1, descriptions + texture).SizeInBytes;
        volume.Refused = index >= PropVolumeModels || bytes > MaximumPropVolumeBytes - _propVolumeBytes;
        _propVolumes = [.. _propVolumes, volume];
        if (volume.Refused) return -1;
        try
        {
            CreatePropVolumeTextures(volume, index, descriptions);
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            volume.Refused = true;
            foreach (var texture in volume.Textures)
                if (texture != 0) ReleaseObservedResource((ID3D12Resource*)texture);
            Array.Clear(volume.Textures);
            return -1;
        }
        ChargePropVolumes(_propVolumeBytes + bytes);
        WritePropVolumeConstants(volume.Source, (PropVolumeConstants*)(_propVolumeMapped + index * PropVolumeConstantStride));
        return index;
    }

    private void CreatePropVolumeTextures(PropVolume volume, int index, D3D12_RESOURCE_DESC* descriptions)
    {
        for (var texture = 0; texture < PropVolumeTextures; texture++)
        {
            if (PropVolumeCreationFailureForTests?.Invoke() is { } failure) Check(failure, "Create prop volume");
            var resource = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT, descriptions[texture],
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
            volume.Textures[texture] = (nint)resource;
            ObserveResource(resource, D3D12ResourceOwner.Props);
            var view = new D3D12_SHADER_RESOURCE_VIEW_DESC
            {
                Format = descriptions[texture].Format, ViewDimension = D3D12_SRV_DIMENSION.D3D12_SRV_DIMENSION_TEXTURE3D,
                Shader4ComponentMapping = 5768, // Identity component mapping.
            };
            view.Texture3D.MipLevels = RenderPropVolume.LevelCount;
            var handle = _shadowSrv->GetCPUDescriptorHandleForHeapStart();
            handle.ptr += (PropVolumeFirstDescriptor + (uint)index * PropVolumeTextures + (uint)texture) *
                _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
            _device->CreateShaderResourceView(resource, &view, handle);
        }
    }

    private static D3D12_RESOURCE_DESC DescribePropVolume(RenderPropVolume volume, int texture)
    {
        var level = volume.Levels[0];
        var description = Texture(level.Width, level.Height, texture == 2 ?
            volume.HasLeaves ? DXGI_FORMAT.DXGI_FORMAT_R8G8_UNORM : DXGI_FORMAT.DXGI_FORMAT_R8_UNORM :
            DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM, D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_NONE);
        description.Dimension = D3D12_RESOURCE_DIMENSION.D3D12_RESOURCE_DIMENSION_TEXTURE3D;
        description.DepthOrArraySize = (ushort)level.Depth;
        description.MipLevels = RenderPropVolume.LevelCount;
        return description;
    }

    private static void WritePropVolumeConstants(RenderPropVolume volume, PropVolumeConstants* target)
    {
        var level = volume.Levels[0];
        var constants = new PropVolumeConstants
        {
            Minimum = volume.Minimum,
            CellSize = volume.CellSize,
            Maximum = new(volume.Maximum, 0),
            Origin = new(volume.Origin, 0),
            Cells = new(level.Width, level.Height, level.Depth, 0),
        };
        for (var index = 0; index < RenderPropVolume.LevelCount; index++)
            for (var view = 0; view < RenderPropVolume.ViewCount; view++)
            {
                var fit = volume.Levels[index].Fits[view];
                ((Vector4*)constants.Fits)[index * RenderPropVolume.ViewCount + view] = new(fit.Color, fit.Density);
                constants.Lights[4 * index + view] = fit.Light;
            }
        *target = constants;
    }

    private void RecordPropVolumeCopy(ID3D12GraphicsCommandList* commands, int index)
    {
        var volume = _propVolumes[index];
        var texture = volume.Copied;
        var description = DescribePropVolume(volume.Source, texture);
        var layouts = stackalloc D3D12_PLACED_SUBRESOURCE_FOOTPRINT[RenderPropVolume.LevelCount];
        ulong bytes;
        _device->GetCopyableFootprints(&description, 0, RenderPropVolume.LevelCount, 0, layouts, null, null, &bytes);
        if (_propVolumeStaging != null && _propVolumeStaging->GetDesc().Width < bytes)
        {
            ReleaseObservedResource(_propVolumeStaging);
            _propVolumeStaging = null;
        }
        if (_propVolumeStaging == null)
        {
            _propVolumeStaging = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD, Buffer(bytes),
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            ObserveResource(_propVolumeStaging, D3D12ResourceOwner.Props);
        }
        var mapped = MapProp(_propVolumeStaging);
        var destination = (ID3D12Resource*)volume.Textures[texture];
        ObserveUse(_propVolumeStaging);
        ObserveUse(destination);
        for (var number = 0; number < RenderPropVolume.LevelCount; number++)
        {
            var level = volume.Source.Levels[number];
            var cells = texture switch { 0 => level.Cover, 1 => level.Color, _ => level.Lean };
            var row = cells.Length / (level.Height * level.Depth);
            var pitch = (int)layouts[number].Footprint.RowPitch;
            for (var line = 0; line < level.Height * level.Depth; line++)
            {
                var target = mapped + layouts[number].Offset + line * pitch;
                if (texture != 2 || !volume.Source.HasLeaves)
                {
                    cells.AsSpan(line * row, row).CopyTo(new(target, row));
                    continue;
                }
                for (var cell = 0; cell < row; cell++)
                    (target[2 * cell], target[2 * cell + 1]) = (cells[line * row + cell], level.Leaf[line * row + cell]);
            }
            var source = new D3D12_TEXTURE_COPY_LOCATION
            {
                pResource = _propVolumeStaging, Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_PLACED_FOOTPRINT,
            };
            source.PlacedFootprint = layouts[number];
            var place = new D3D12_TEXTURE_COPY_LOCATION
            {
                pResource = destination, Type = D3D12_TEXTURE_COPY_TYPE.D3D12_TEXTURE_COPY_TYPE_SUBRESOURCE_INDEX,
            };
            place.SubresourceIndex = (uint)number;
            commands->CopyTextureRegion(&place, 0, 0, 0, &source, null);
        }
        _propVolumeStaging->Unmap(0, null);
        RecordTransition(commands, destination, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST,
            D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE);
        _propVolumeCopy = (index, texture);
    }

    private void PublishPropVolumeCopy()
    {
        if (_propVolumeCopy.Model >= 0) _propVolumes[_propVolumeCopy.Model].Copied = _propVolumeCopy.Texture + 1;
        _propVolumeCopy = (-1, 0);
    }

    // A dropped recording leaves the texture as it was, so the next frame copies it again.
    private void AbortPropVolumeCopy() => _propVolumeCopy = (-1, 0);

    private void PreparePropVolumeView(in RenderScene scene, PropPoint origin, int height)
    {
        var eye = scene.PropEye.RelativeTo(origin);
        _propVolumeEye = new((float)eye.X, (float)eye.Y, (float)eye.Z);
        _propVolumePixel = 2 * MathF.Tan(scene.VerticalFieldOfView / 2) / height;
    }

    // An eye inside the bounds sees no side of them, and the plant would vanish. The distance of the change does not grow
    // with the scale of a plant, but its bounds do.
    private static bool StaysOutside(D3D12PropCells stream, int asset, RenderPropVolume volume)
    {
        var model = stream.Assets[asset].Model;
        return volume.Reach * 1.01 * stream.Admission.LargestScaledRadius(asset) < (double)model.NearEnter * model.Radius;
    }

    // Volumes take their shadows from the same maps as the other props. Without this pipeline the far meshes show them.
    private void PreparePropVolumeShadows()
    {
        if (_propVolumePipeline == null || _propVolumeShadowedPipeline != null || _propVolumeShadowsUnavailable) return;
        try
        {
            _propVolumeShadowedPipeline = CreatePropVolumePipeline("PropVolumeShadowed.ps.dxil");
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            _propVolumeShadowsUnavailable = true;
        }
    }

    // The root has no room for more constants. Every scene of every frame in flight has its own slot behind the models.
    private void BindPropVolumeShadows(ID3D12GraphicsCommandList* commands)
    {
        var offset = (PropVolumeModels + (uint)_nextFrame * SnowGroundSceneSlots + _snowGroundSlot) * PropVolumeConstantStride;
        *(PropReceiverConstants*)(_propVolumeMapped + offset) = _propReceiver;
        commands->SetGraphicsRootDescriptorTable(6, _shadowSrv->GetGPUDescriptorHandleForHeapStart());
        commands->SetGraphicsRootConstantBufferView(7, _propVolumeConstants->GetGPUVirtualAddress() + offset);
    }

    // Draws the references of one far group. The caller binds the ordinary pipeline again.
    private bool TryDrawPropVolumes(ID3D12GraphicsCommandList* commands, D3D12PropCells stream, int asset, int group, int start, int end,
        ulong references, in DrawConstants constants, out int draws)
    {
        draws = 0;
        var index = _propVolumes.Length == 0 ? -1 : Array.FindIndex(_propVolumes, volume => volume.Asset == asset);
        if (index < 0 || !_propVolumes[index].IsReady || _propsReceive && _propVolumeShadowedPipeline == null ||
            !StaysOutside(stream, asset, _propVolumes[index].Source)) return false;
        foreach (var texture in _propVolumes[index].Textures) ObserveUse((ID3D12Resource*)texture);
        ObserveUse(_propVolumeConstants);
        commands->SetPipelineState(_propsReceive ? _propVolumeShadowedPipeline : _propVolumePipeline);
        commands->SetGraphicsRootSignature(_propVolumeRoot);
        fixed (DrawConstants* data = &constants)
            commands->SetGraphicsRoot32BitConstants(0, FrameConstantCount, data, 0);
        commands->SetGraphicsRoot32BitConstant(0, BitConverter.SingleToUInt32Bits(_propVolumePixel), PropVolumeConstantCount - 1);
        commands->SetGraphicsRootShaderResourceView(1, _propData->GetGPUVirtualAddress());
        BindPropCloudShadow(commands, 3);
        var table = _shadowSrv->GetGPUDescriptorHandleForHeapStart();
        table.ptr += (PropVolumeFirstDescriptor + (uint)index * PropVolumeTextures) *
            _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        commands->SetGraphicsRootDescriptorTable(4, table);
        commands->SetGraphicsRootConstantBufferView(5, _propVolumeConstants->GetGPUVirtualAddress() + (ulong)(index * PropVolumeConstantStride));
        if (_propsReceive) BindPropVolumeShadows(commands);

        var spans = PropFadeSpansOf(start, end);
        var settled = new PropFadeConstants(_propVolumeEye, 1, 0, 0, 0, 1);
        var (begin, finish) = spans.IsEmpty ? default : stream.Admission.FadeDistances(group, stream.Fade.DistanceFraction);
        var limited = _propFadeShown && finish < float.MaxValue;
        var from = start;
        foreach (ref readonly var span in spans)
        {
            Draw(from, span.Start - from, settled, ref draws);
            Draw(span.Start, span.Count, new(_propVolumeEye, span.Progress, limited ? (float)begin : 0,
                limited ? (float)(1 / (finish - begin)) : 0, span.Lower, span.Upper), ref draws);
            from = span.Start + span.Count;
        }
        Draw(from, end - from, settled, ref draws);
        return true;

        void Draw(int first, int instances, PropFadeConstants fade, ref int drawn)
        {
            if (instances == 0) return;
            commands->SetGraphicsRoot32BitConstants(0, PropFadeConstantCount, &fade, FrameConstantCount);
            commands->SetGraphicsRootShaderResourceView(2, references + (ulong)first * (uint)sizeof(PropReference));
            commands->DrawInstanced(PropVolumeVertices, (uint)instances, 0, 0);
            drawn++;
        }
    }

    private void ChargePropVolumes(ulong bytes)
    {
        _propNativeBytes += (long)bytes - (long)_propVolumeBytes;
        _propVolumeBytes = bytes;
    }

    private void CreatePropVolumePipeline()
    {
        EnsureFrameSrv();
        if (_propVolumeRoot == null) _propVolumeRoot = CreatePropVolumeRoot();
        if (_propVolumeConstants == null)
        {
            _propVolumeConstants = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                Buffer((PropVolumeModels + (ulong)_frames.Length * SnowGroundSceneSlots) * PropVolumeConstantStride), D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            ObserveResource(_propVolumeConstants, D3D12ResourceOwner.Props);
            _propVolumeMapped = MapProp(_propVolumeConstants);
            // One texture of four bytes per cell with its levels and aligned rows needs less than this.
            ChargePropVolumes(64 * 1024 + 1024 * 1024);
        }
        _propVolumePipeline = CreatePropVolumePipeline("PropVolume.ps.dxil");
    }

    private ID3D12PipelineState* CreatePropVolumePipeline(string pixelName)
    {
        var vertexShader = LoadShader("PropVolume.vs.dxil");
        var pixelShader = LoadShader(pixelName);
        fixed (byte* vs = vertexShader, ps = pixelShader)
        {
            var description = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = _propVolumeRoot,
                VS = new D3D12_SHADER_BYTECODE { pShaderBytecode = vs, BytecodeLength = (nuint)vertexShader.Length },
                PS = new D3D12_SHADER_BYTECODE { pShaderBytecode = ps, BytecodeLength = (nuint)pixelShader.Length },
                SampleMask = uint.MaxValue,
                RasterizerState = new D3D12_RASTERIZER_DESC
                {
                    FillMode = D3D12_FILL_MODE.D3D12_FILL_MODE_SOLID,
                    CullMode = D3D12_CULL_MODE.D3D12_CULL_MODE_NONE,
                    DepthClipEnable = true,
                },
                DepthStencilState = new D3D12_DEPTH_STENCIL_DESC
                {
                    DepthEnable = true,
                    DepthWriteMask = D3D12_DEPTH_WRITE_MASK.D3D12_DEPTH_WRITE_MASK_ALL,
                    DepthFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_LESS,
                },
                PrimitiveTopologyType = D3D12_PRIMITIVE_TOPOLOGY_TYPE.D3D12_PRIMITIVE_TOPOLOGY_TYPE_TRIANGLE,
                NumRenderTargets = 1,
                DSVFormat = DXGI_FORMAT.DXGI_FORMAT_D32_FLOAT,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            };
            description.RTVFormats[0] = UsesSceneColor ? SceneColorFormat : DXGI_FORMAT.DXGI_FORMAT_R8G8B8A8_UNORM;
            description.BlendState.RenderTarget[0].RenderTargetWriteMask = (byte)D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_ALL;
            ID3D12PipelineState* pipeline = null;
            var created = CreateGraphicsState(&description, &pipeline, pixelName);
            if (created.Value < 0) Release(pipeline);
            Check(created, "Create prop volume pipeline");
            return PrepareOpticalPipelinePeer(pipeline, description, pixelName);
        }
    }

    private ID3D12RootSignature* CreatePropVolumeRoot()
    {
        // Constants and map of the cloud shadow lie next to each other in every block of ground descriptors.
        var clouds = stackalloc D3D12_DESCRIPTOR_RANGE[2];
        clouds[0] = new()
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_CBV, NumDescriptors = 1, BaseShaderRegister = 3,
        };
        clouds[1] = new()
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = 1, RegisterSpace = 2,
            OffsetInDescriptorsFromTableStart = 1,
        };
        var cells = new D3D12_DESCRIPTOR_RANGE
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = PropVolumeTextures, BaseShaderRegister = 4,
        };
        // The two shadow maps lie at the start of the heap.
        var shadows = new D3D12_DESCRIPTOR_RANGE
        {
            RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = 2,
        };
        var parameters = stackalloc D3D12_ROOT_PARAMETER[8];
        parameters[0] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_32BIT_CONSTANTS,
            Constants = new() { Num32BitValues = PropVolumeConstantCount },
        };
        for (var index = 1u; index < 3; index++)
            parameters[index] = new()
            {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV,
                ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_VERTEX,
                Descriptor = new() { ShaderRegister = index + 1 },
            };
        parameters[3] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
            DescriptorTable = new() { NumDescriptorRanges = 2, pDescriptorRanges = clouds },
        };
        parameters[4] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &cells },
        };
        parameters[5] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV, Descriptor = new() { ShaderRegister = 1 },
        };
        // Only the pipeline with shadows reads the last two.
        parameters[6] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
            DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = &shadows },
        };
        parameters[7] = new()
        {
            ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL, Descriptor = new() { ShaderRegister = 2 },
        };
        // Levels do not blend: a plant keeps one until it changes.
        var sampler = new D3D12_STATIC_SAMPLER_DESC
        {
            Filter = D3D12_FILTER.D3D12_FILTER_MIN_MAG_LINEAR_MIP_POINT,
            AddressU = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressV = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            AddressW = D3D12_TEXTURE_ADDRESS_MODE.D3D12_TEXTURE_ADDRESS_MODE_CLAMP,
            ComparisonFunc = D3D12_COMPARISON_FUNC.D3D12_COMPARISON_FUNC_ALWAYS,
            MaxAnisotropy = 1,
            MaxLOD = float.MaxValue,
            ShaderVisibility = D3D12_SHADER_VISIBILITY.D3D12_SHADER_VISIBILITY_PIXEL,
        };
        return CreateOpticalRoot(new D3D12_ROOT_SIGNATURE_DESC
        {
            NumParameters = 8, pParameters = parameters, NumStaticSamplers = 1, pStaticSamplers = &sampler,
        });
    }

    private void ReleasePropVolumes()
    {
        foreach (var volume in _propVolumes)
            foreach (var texture in volume.Textures)
                if (texture != 0) ReleaseObservedResource((ID3D12Resource*)texture);
        if (_propVolumeMapped != null) _propVolumeConstants->Unmap(0, null);
        ReleaseObservedResource(_propVolumeConstants);
        ReleaseObservedResource(_propVolumeStaging);
        Release(_propVolumeShadowedPipeline);
        Release(_propVolumePipeline);
        Release(_propVolumeRoot);
        _propVolumes = [];
        _propVolumeCopy = (-1, 0);
        _propVolumeMapped = null;
        _propVolumeConstants = _propVolumeStaging = null;
        _propVolumePipeline = _propVolumeShadowedPipeline = null;
        _propVolumeRoot = null;
        ChargePropVolumes(0);
    }
}
