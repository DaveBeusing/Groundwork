using System.Numerics;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;
using static TerraFX.Interop.Windows.Windows;

namespace Groundwork.Rendering.D3D12;

/// <summary>Dust, sparks and chips. One buffer of 6.3 MiB keeps the parts and the order of the last frame.</summary>
internal sealed unsafe partial class GpuDevice
{
    private const int ParticleCountEntries = ParticleMotion.Groups * RenderParticlePool.Blocks + ParticleMotion.Groups + 1;
    private const int DrawnParticleBytes = 64;
    private const ulong ParticleKeys = RenderParticlePool.Capacity * 32;
    private const ulong ParticleCounts = ParticleKeys + RenderParticlePool.Capacity * sizeof(uint);
    private const ulong ParticleDrawn = ParticleCounts + ((ParticleCountEntries * sizeof(uint) + 255) & ~255);
    private const ulong ParticleBytes = ParticleDrawn + RenderParticlePool.Capacity * DrawnParticleBytes;
    // A camera this far from the anchor still sees steps of a hundredth of a millimetre.
    private const double ParticleAnchorReach = 64;
    private static readonly int s_particleBlockOffset = (sizeof(ParticleFrameConstants) + 255) & ~255;
    private static readonly int s_particleBurstOffset = s_particleBlockOffset + RenderParticlePool.Blocks * sizeof(ParticleBlock);
    private static readonly int s_particleStride = (s_particleBurstOffset + RenderParticlePool.MaximumBursts * sizeof(ParticleBurstConstants) + 255) & ~255;
    // The constants end with this many zeros, which clear the parts before the first frame.
    private const int ParticleZeroBytes = 65536;
    private ID3D12RootSignature* _particleComputeRoot;
    private ID3D12RootSignature* _particleRoot;
    private ID3D12PipelineState* _particleStep;
    private ID3D12PipelineState* _particleSum;
    private ID3D12PipelineState* _particlePlace;
    private ID3D12PipelineState* _particlePipeline;
    private ID3D12Resource* _particles;
    private ID3D12Resource* _particleConstants;
    private byte* _particleMapped;
    private bool _particlesUnavailable;
    // What the buffer holds after the last submitted frame, and after the frame that is recorded now.
    private (PropPoint Anchor, long Step)? _particleTime, _recordedParticleTime;
    private ID3D12Resource* _particleReadback, _particleGarbage;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct ParticleFrameConstants(Matrix4x4 ToClip, Vector3 Eye, float Ahead, Vector3 Shift, uint StepCount,
        Vector3 Forward, uint BlockCount, Vector3 Right, float PixelTangent, Vector3 Up, float LampRange, Vector4 DepthScale,
        Vector4 ImageSize, Vector4 SunDirection, Vector4 SunDirect, Vector4 SunAmbient, Vector4 Water, Vector4 EyeLocal,
        ShadowConstants Shadows, Vector4 FogColorOpacity, Vector4 FogDepth);

    // The first frame with a part creates everything. Other frames never reach this.
    private bool PrepareParticles(in RenderFrame frame)
    {
        _recordedParticleTime = null;
        if (_particlesUnavailable || !UsesSceneColor || frame.Scene is not { Particles: not null })
            return false;
        if (_particleMapped != null)
            return true;
        try
        {
            EnsureFrameSrv();
            _particleComputeRoot = CreateParticleRoot(compute: true);
            _particleRoot = CreateParticleRoot(compute: false);
            _particleStep = CreateCloudNoisePipeline("ParticleStep.cs.dxil", _particleComputeRoot);
            _particleSum = CreateCloudNoisePipeline("ParticleSum.cs.dxil", _particleComputeRoot);
            _particlePlace = CreateCloudNoisePipeline("ParticlePlace.cs.dxil", _particleComputeRoot);
            _particlePipeline = CreateParticlePipeline();
            _particles = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_DEFAULT,
                Buffer(ParticleBytes) with { Flags = D3D12_RESOURCE_FLAGS.D3D12_RESOURCE_FLAG_ALLOW_UNORDERED_ACCESS },
                D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON);
            ObserveResource(_particles, D3D12ResourceOwner.SceneColor);
            _particleConstants = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD,
                Buffer((ulong)(_frames.Length * s_particleStride + ParticleZeroBytes)), D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
            ObserveResource(_particleConstants, D3D12ResourceOwner.SceneColor);
            void* mapped = null;
            var unread = new D3D12_RANGE();
            Check(_particleConstants->Map(0, &unread, &mapped), "Map particle constants");
            _particleMapped = (byte*)mapped;
            new Span<byte>(_particleMapped + _frames.Length * s_particleStride, ParticleZeroBytes).Clear();
            return true;
        }
        catch (GpuNativeException) when (!IsRemoved)
        {
            // The frame stays without parts, and later frames do not try again.
            _particlesUnavailable = true;
            ReleaseParticles();
            return false;
        }
    }

    private void DrawParticles(ID3D12GraphicsCommandList* commands, GpuTarget target, in RenderScene scene, in ShadowConstants shadows)
    {
        var particles = scene.Particles!;
        var live = particles.Live;
        var offset = _nextFrame * s_particleStride;
        var (anchor, last) = _particleTime ?? (Anchor(particles.Eye), particles.Step - ParticleMotion.MostSteps);
        var shift = Vector3.Zero;
        if (particles.Eye.RelativeTo(anchor).LengthSquared > ParticleAnchorReach * ParticleAnchorReach)
        {
            // Whole metres keep the parts in place to the last bit. After a longer way the parts are out of sight anyway.
            var moved = anchor.RelativeTo(Anchor(particles.Eye));
            (anchor, shift) = (Anchor(particles.Eye), new((float)moved.X, (float)moved.Y, (float)moved.Z));
        }
        // Another pool can have another time. Then the last steps count, as in the first frame.
        var steps = particles.Step - last is >= 0 and < ParticleMotion.MostSteps and var passed ? (int)passed : ParticleMotion.MostSteps;
        _recordedParticleTime = (anchor, particles.Step);
        WriteParticleConstants(offset, target, scene, shadows, anchor, shift, steps);

        ObserveUse(target.Buffer);
        ObserveUse(_depth);
        ObserveUse(_particles);
        ObserveUse(_particleConstants);
        const D3D12_RESOURCE_STATES write = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_UNORDERED_ACCESS;
        const D3D12_RESOURCE_STATES compute = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_NON_PIXEL_SHADER_RESOURCE;
        const D3D12_RESOURCE_STATES pixel = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_PIXEL_SHADER_RESOURCE;
        // A buffer returns to the common state after every command list.
        if (_particleTime is null)
            ClearParticles(commands);
        RecordTransition(commands, _particles, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON, write);
        RecordTransition(commands, _depth, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE, compute | pixel);
        if (shadows.Enabled)
        {
            RecordTransition(commands, _nearShadow, pixel, compute);
            RecordTransition(commands, _farShadow, pixel, compute);
        }
        var buffer = _particles->GetGPUVirtualAddress();
        var constants = _particleConstants->GetGPUVirtualAddress() + (ulong)offset;
        // Water reads the same view of the depth.
        var depth = _sceneColorSrv->GetGPUDescriptorHandleForHeapStart();
        depth.ptr += _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        var heap = _sceneColorSrv;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetComputeRootSignature(_particleComputeRoot);
        commands->SetComputeRootConstantBufferView(0, constants);
        commands->SetComputeRootShaderResourceView(1, constants + (ulong)s_particleBlockOffset);
        commands->SetComputeRootShaderResourceView(2, constants + (ulong)s_particleBurstOffset);
        commands->SetComputeRootDescriptorTable(3, depth);
        commands->SetComputeRootDescriptorTable(4, depth);
        commands->SetComputeRootUnorderedAccessView(5, buffer);
        commands->SetComputeRootUnorderedAccessView(6, buffer + ParticleKeys);
        commands->SetComputeRootUnorderedAccessView(7, buffer + ParticleCounts);
        commands->SetComputeRootUnorderedAccessView(8, buffer + ParticleDrawn);
        commands->SetPipelineState(_particleStep);
        commands->Dispatch((uint)live.Blocks.Length, 1, 1);
        WaitForWrites(commands, _particles);
        commands->SetPipelineState(_particleSum);
        commands->Dispatch(1, 1, 1);
        WaitForWrites(commands, _particles);
        // The shadow maps lie in the heap of the terrain. Without shadows the shader reads neither.
        heap = _shadowSrv;
        commands->SetDescriptorHeaps(1, &heap);
        var maps = heap->GetGPUDescriptorHandleForHeapStart();
        commands->SetComputeRootDescriptorTable(3, maps);
        maps.ptr += _device->GetDescriptorHandleIncrementSize(D3D12_DESCRIPTOR_HEAP_TYPE.D3D12_DESCRIPTOR_HEAP_TYPE_CBV_SRV_UAV);
        commands->SetComputeRootDescriptorTable(4, maps);
        commands->SetPipelineState(_particlePlace);
        commands->Dispatch((uint)live.Blocks.Length, 1, 1);
        if (shadows.Enabled)
        {
            RecordTransition(commands, _nearShadow, compute, pixel);
            RecordTransition(commands, _farShadow, compute, pixel);
        }
        RecordTransition(commands, _particles, write, compute);

        BindFrameRaster(commands, target);
        var rtv = target.Rtv;
        commands->OMSetRenderTargets(1, &rtv, false, null);
        heap = _sceneColorSrv;
        commands->SetDescriptorHeaps(1, &heap);
        commands->SetPipelineState(_particlePipeline);
        commands->SetGraphicsRootSignature(_particleRoot);
        commands->SetGraphicsRootConstantBufferView(0, constants);
        commands->SetGraphicsRootShaderResourceView(1, buffer + ParticleDrawn);
        commands->SetGraphicsRootShaderResourceView(2, buffer + ParticleCounts);
        commands->SetGraphicsRootDescriptorTable(3, depth);
        commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
        commands->DrawInstanced(4, (uint)(live.Blocks.Length * RenderParticlePool.BlockParts), 0, 0);
        commands->IASetPrimitiveTopology(D3D_PRIMITIVE_TOPOLOGY.D3D_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
        if (_particleReadback != null)
        {
            RecordTransition(commands, _particles, compute, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_SOURCE);
            commands->CopyResource(_particleReadback, _particles);
        }
        RecordTransition(commands, _depth, compute | pixel, D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_DEPTH_WRITE);

        static PropPoint Anchor(PropPoint eye) => new(Math.Round(eye.X), Math.Round(eye.Y), Math.Round(eye.Z));
    }

    // No burst has the number zero, so cleared parts belong to none. New memory can hold anything.
    private void ClearParticles(ID3D12GraphicsCommandList* commands)
    {
        const D3D12_RESOURCE_STATES common = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COMMON;
        const D3D12_RESOURCE_STATES copy = D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST;
        if (_particleGarbage != null) Fill(_particleGarbage, 0);
        Fill(_particleConstants, (ulong)(_frames.Length * s_particleStride));

        void Fill(ID3D12Resource* source, ulong offset)
        {
            RecordTransition(commands, _particles, common, copy);
            for (ulong at = 0; at < ParticleKeys; at += ParticleZeroBytes)
                commands->CopyBufferRegion(_particles, at, source, offset, Math.Min(ParticleZeroBytes, ParticleKeys - at));
            RecordTransition(commands, _particles, copy, common);
        }
    }

    private void WriteParticleConstants(int offset, GpuTarget target, in RenderScene scene, in ShadowConstants shadows, PropPoint anchor, Vector3 shift, int steps)
    {
        var particles = scene.Particles!;
        var view = scene.View;
        // A rigid view: the rows of its inverse are the columns of its turn.
        Vector3 right = new(view.M11, view.M21, view.M31), up = new(view.M12, view.M22, view.M32), back = new(view.M13, view.M23, view.M33);
        var local = -(right * view.M41 + up * view.M42 + back * view.M43);
        view.Translation = Vector3.Zero;
        var aspect = (float)target.Width / target.Height;
        var tangent = MathF.Tan(scene.VerticalFieldOfView / 2);
        var eye = particles.Eye.RelativeTo(anchor);
        var sun = scene.Sunlight ?? new(Vector3.UnitY, Vector3.Zero, Vector3.One);
        var water = ParticleMotion.OpenWater(scene.Water);
        var mapped = new Span<byte>(_particleMapped + offset, s_particleStride);
        var frame = new ParticleFrameConstants(view * Matrix4x4.CreatePerspectiveFieldOfView(scene.VerticalFieldOfView, aspect, scene.NearPlane, scene.FarPlane),
            new((float)eye.X, (float)eye.Y, (float)eye.Z), particles.AheadSeconds, shift, (uint)steps, -back, (uint)particles.Live.Blocks.Length,
            right * (tangent * aspect), 2 * tangent / target.Height, up * tangent, sun.EyeRangeMeters,
            new(scene.NearPlane * scene.FarPlane, scene.FarPlane, scene.FarPlane - scene.NearPlane, 0), new(target.Width, target.Height, water.InverseDiameter, 0),
            new(sun.Direction, 0), new(sun.Direct, 0), new(sun.Ambient, 0), new(water.Up, water.Altitude), new(local, 0), shadows,
            scene.Fog is { MaxOpacity: > 0 } fog ? new(fog.Color, fog.MaxOpacity) : default, scene.Fog is { MaxOpacity: > 0 } range ? GetFogDepthConstants(range) : default);
        MemoryMarshal.Write(mapped, in frame);
        MemoryMarshal.AsBytes(particles.Live.Blocks.AsSpan()).CopyTo(mapped[s_particleBlockOffset..]);
        var bursts = MemoryMarshal.Cast<byte, ParticleBurstConstants>(mapped[s_particleBurstOffset..]);
        for (var index = 0; index < particles.Live.Bursts.Length; index++)
            bursts[index] = ParticleMotion.Prepare(particles.Live.Bursts[index], particles.Step, anchor);
    }

    /// <summary>A frame that is recorded but never runs leaves the parts where they were.</summary>
    private void PublishParticles() => _particleTime = _recordedParticleTime ?? _particleTime;

    /// <summary>Copies the parts of every later frame for <see cref="ReadParticlesForTests"/>. Before the first one the memory holds garbage.</summary>
    internal void PrepareParticlesForTests()
    {
        if (_particleReadback != null) return;
        _particleGarbage = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_UPLOAD, Buffer(ParticleZeroBytes), D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_GENERIC_READ);
        void* mapped = null;
        var unread = new D3D12_RANGE();
        Check(_particleGarbage->Map(0, &unread, &mapped), "Map particle garbage");
        new Span<byte>(mapped, ParticleZeroBytes).Fill(0xa5);
        _particleGarbage->Unmap(0, null);
        _particleReadback = CreateResource(_device, D3D12_HEAP_TYPE.D3D12_HEAP_TYPE_READBACK, Buffer(ParticleBytes), D3D12_RESOURCE_STATES.D3D12_RESOURCE_STATE_COPY_DEST);
    }

    /// <summary>The parts in the order of the pool, the places of the image in their order from the camera, and the anchor. Needs an idle queue.</summary>
    internal (ParticleState[] Parts, Vector3[] Drawn, PropPoint Anchor) ReadParticlesForTests()
    {
        void* mapped = null;
        Check(_particleReadback->Map(0, null, &mapped), "Map particles");
        var bytes = (byte*)mapped;
        var parts = new Span<ParticleState>(bytes, RenderParticlePool.Capacity).ToArray();
        var count = ((uint*)(bytes + ParticleCounts))[ParticleCountEntries - 1];
        var drawn = new Vector3[count];
        for (var index = 0; index < drawn.Length; index++)
            drawn[index] = *(Vector3*)(bytes + ParticleDrawn + index * DrawnParticleBytes);
        _particleReadback->Unmap(0, null);
        return (parts, drawn, _particleTime!.Value.Anchor);
    }

    private ID3D12PipelineState* CreateParticlePipeline()
    {
        var vertexShader = LoadShader("Particle.vs.dxil");
        var pixelShader = LoadShader("Particle.ps.dxil");
        fixed (byte* vs = vertexShader, ps = pixelShader)
        {
            var description = new D3D12_GRAPHICS_PIPELINE_STATE_DESC
            {
                pRootSignature = _particleRoot,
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
                NumRenderTargets = 1,
                SampleDesc = new DXGI_SAMPLE_DESC { Count = 1 },
            };
            description.RTVFormats[0] = SceneColorFormat;
            // Light plus what shines through: dust and chips cover, sparks only add.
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
                RenderTargetWriteMask = (byte)(D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_RED |
                    D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_GREEN | D3D12_COLOR_WRITE_ENABLE.D3D12_COLOR_WRITE_ENABLE_BLUE),
            };
            ID3D12PipelineState* pipeline = null;
            var created = CreateGraphicsState(&description, &pipeline, "Particle.ps.dxil");
            if (created.Value < 0)
                Release(pipeline);
            Check(created, "Create particle pipeline");
            return pipeline;
        }
    }

    private ID3D12RootSignature* CreateParticleRoot(bool compute)
    {
        var parameters = stackalloc D3D12_ROOT_PARAMETER[9];
        var ranges = stackalloc D3D12_DESCRIPTOR_RANGE[2];
        for (uint index = 0; index < 2; index++)
        {
            ranges[index] = new()
            {
                RangeType = D3D12_DESCRIPTOR_RANGE_TYPE.D3D12_DESCRIPTOR_RANGE_TYPE_SRV, NumDescriptors = 1, BaseShaderRegister = 2 + index,
            };
            parameters[3 + index] = new()
            {
                ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_DESCRIPTOR_TABLE,
                DescriptorTable = new() { NumDescriptorRanges = 1, pDescriptorRanges = ranges + index },
            };
        }
        parameters[0] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_CBV };
        for (uint index = 0; index < 2; index++)
            parameters[1 + index] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_SRV, Descriptor = new() { ShaderRegister = index } };
        for (uint index = 0; index < 4; index++)
            parameters[5 + index] = new() { ParameterType = D3D12_ROOT_PARAMETER_TYPE.D3D12_ROOT_PARAMETER_TYPE_UAV, Descriptor = new() { ShaderRegister = index } };
        return CreateOpticalRoot(new D3D12_ROOT_SIGNATURE_DESC { NumParameters = compute ? 9u : 4u, pParameters = parameters });
    }

    private void ReleaseParticles()
    {
        if (_particleMapped != null) _particleConstants->Unmap(0, null);
        ReleaseObservedResource(_particleConstants);
        ReleaseObservedResource(_particles);
        Release(_particleReadback);
        Release(_particleGarbage);
        Release(_particlePipeline);
        Release(_particlePlace);
        Release(_particleSum);
        Release(_particleStep);
        Release(_particleRoot);
        Release(_particleComputeRoot);
        _particleConstants = _particles = _particleReadback = _particleGarbage = null;
        _particleMapped = null;
        _particlePipeline = _particlePlace = _particleSum = _particleStep = null;
        _particleRoot = _particleComputeRoot = null;
        _particleTime = _recordedParticleTime = null;
    }
}
