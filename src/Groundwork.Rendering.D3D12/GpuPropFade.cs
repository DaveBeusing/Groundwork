using System.Diagnostics;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TerraFX.Interop.DirectX;
using static Groundwork.Rendering.D3D12.GpuNative;

namespace Groundwork.Rendering.D3D12;

// Opt-in prop fade (#114). Selected references of one cell are contiguous inside each model/LOD group. A fading
// cell is therefore its own draw with a dissolving pixel shader and its own root constants. Settled cells keep the
// ordinary pipeline, and references, instance data and vertex shaders are the same with and without a fade.
internal sealed unsafe partial class GpuDevice
{
    private const uint PropFadeConstantCount = 8;
    private const int MaximumPropFadeSpans = 2048;
    internal const uint PropMaterialFadeRootDwords = PropMaterialRootDwords + PropFadeConstantCount;
    private ID3D12RootSignature* _propFadeRoot;
    private ID3D12PipelineState* _propFadePipeline;
    private ID3D12RootSignature* _propMaterialFadeRoot;
    private ID3D12PipelineState* _propMaterialFadePipeline;
    private PropMaterialDrawConstants _propFadeMaterialConstants;
    private long[] _propFadeStarts = [];
    private long[] _propFadeFrameStarts = [];
    private float[] _propFadeProgress = [];
    private PropFadeSpan[] _propFadeSpans = [];
    private int _propFadeSpanCount;
    private Vector3 _propFadeEye;
    // The last recorded frame shows a cell that is still fading in, so its color must not be kept.
    private bool _propFadeRunning;
    // False when the last recorded frame showed its fading cells at once.
    private bool _propFadeShown;
    /// <summary>Replaces the fade clock. Timestamps use the frequency of Stopwatch.</summary>
    internal Func<long>? PropFadeClockForTests;

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct PropFadeConstants(Vector3 Eye, float Progress, float Begin, float InverseLength, float Lower, float Upper);

    // A blended instance is one run per mesh and can split the run around it in each of them.
    private static int PropFadeSpanCapacity(PropCellLimits limits, bool blends) =>
        (int)Math.Min(MaximumPropFadeSpans, (long)limits.Groups * limits.Cells +
            (blends ? 4 * Math.Min(PropCellAdmission.MaximumBlendedInstances, limits.ResidentInstances) : 0));

    internal static long PropFadeCpuUpperBoundBytes(PropCellLimits limits, int models, bool blends) =>
        (long)PropFadeSpanCapacity(limits, blends) * Unsafe.SizeOf<PropFadeSpan>() +
        limits.Cells * (2L * sizeof(long) + sizeof(float)) + models * (long)sizeof(double) + 5 * 32;

    private long PropFadeArrayBytes => _propFadeSpans.Length * (long)Unsafe.SizeOf<PropFadeSpan>() +
        (_propFadeStarts.Length + _propFadeFrameStarts.Length) * (long)sizeof(long) + _propFadeProgress.Length * (long)sizeof(float);

    private void InitializePropFade(D3D12PropCells stream)
    {
        if (!stream.Fade.IsEnabled) return;
        ID3D12RootSignature* preparedRoot = null;
        try
        {
            nint root = 0, pipeline = 0;
            if (TryAcquirePeers(D3D12DeviceSession.AtlasPipelineSet.PropFade, new(ref root), new(ref pipeline)))
            {
                _propFadeRoot = (ID3D12RootSignature*)root;
                _propFadePipeline = (ID3D12PipelineState*)pipeline;
            }
            else
            {
                preparedRoot = CreateFrameRoot(FrameConstantCount + PropFadeConstantCount, props: true);
                _propFadePipeline = CreateFramePipeline(preparedRoot, sky: false, props: true, propFade: true);
                _propFadeRoot = preparedRoot;
                preparedRoot = null;
                RetainPeers(D3D12DeviceSession.AtlasPipelineSet.PropFade, [(nint)_propFadeRoot], [(nint)_propFadePipeline]);
            }
        }
        catch (GpuNativeException error) when (error.HResult == PipelineOutOfMemory && !IsRemoved)
        {
            return; // Props appear at once, as without a fade.
        }
        finally
        {
            Release(preparedRoot);
        }
        _propFadeStarts = new long[stream.Limits.Cells];
        _propFadeFrameStarts = new long[stream.Limits.Cells];
        _propFadeProgress = new float[stream.Limits.Cells];
        _propFadeSpans = new PropFadeSpan[PropFadeSpanCapacity(stream.Limits, !stream.MeshBlends.IsEmpty)];
        // Published materials can prepare their ordinary pipeline before the first prop frame.
        if (_propMaterialPipeline != null) PreparePropMaterialFadePipeline();
    }

    // Created as soon as both the fade and the ordinary material pipeline exist, so the first fade does not wait for it.
    private void PreparePropMaterialFadePipeline()
    {
        if (_propFadePipeline == null || _propMaterialFadePipeline != null) return;
        ID3D12RootSignature* preparedRoot = null;
        try
        {
            preparedRoot = CreateFrameRoot(PropMaterialConstantCount + PropFadeConstantCount, props: true, propMaterials: true);
            _propMaterialFadePipeline = CreateFramePipeline(preparedRoot, sky: false, props: true, propMaterials: true, propFade: true);
            _propMaterialFadeRoot = preparedRoot;
            preparedRoot = null;
        }
        catch (GpuNativeException error) when ((error.HResult == PipelineOutOfMemory || error.HResult == TextureUnsupported) && !IsRemoved)
        {
            // Groups with a material appear at once.
        }
        finally
        {
            Release(preparedRoot);
        }
    }

    // Evaluates the clock once per recorded cut. Every later draw of that cut, including a foreground replay, uses the result.
    private void PreparePropFade(D3D12PropCells stream, PropPoint eye, PropPoint origin, int count, bool packed, bool materialized)
    {
        _propFadeSpanCount = 0;
        _propFadeRunning = _propFadeShown = false;
        if (_propFadeSpans.Length == 0) return;

        var now = PropFadeClockForTests?.Invoke() ?? Stopwatch.GetTimestamp();
        var duration = stream.Fade.Duration.TotalSeconds * Stopwatch.Frequency;
        for (var slot = 0; slot < _propFadeProgress.Length; slot++)
        {
            var resident = _propResidentPayloads[slot] is { Length: > 0 };
            var candidate = _propCandidateBySlot[slot];
            // A replacement continues the fade of the instances it replaces. A cell staged without a fade starts at its end.
            _propFadeFrameStarts[slot] = resident ? _propFadeStarts[slot] :
                candidate < 0 || stream.Ready[candidate].FadeIn ? now : now - (long)Math.Ceiling(duration);
            var progress = duration <= 0 || !resident && candidate < 0 ? 1f :
                (float)Math.Clamp((now - _propFadeFrameStarts[slot]) / duration, 0, 1);
            _propFadeProgress[slot] = progress;
            _propFadeRunning |= progress < 1;
        }
        // The diagnostic compact selection keeps no cell runs.
        _propFadeShown = packed || materialized;
        if (count == 0 || !_propFadeShown) return;
        var relative = eye.RelativeTo(origin);
        _propFadeEye = new((float)relative.X, (float)relative.Y, (float)relative.Z);
        var spans = packed
            ? stream.Admission.CollectFadeSpans(eye, stream.Fade.DistanceFraction, _propFadeProgress, _propFadeSpans)
            : stream.Admission.CollectFadeSpans(_visibleProps.AsSpan(0, count), eye, stream.Fade.DistanceFraction, _propFadeProgress, _propFadeSpans);
        _propFadeShown = spans >= 0;
        // A cut that needs more draws than the bound is shown without a fade. Its blended props still need their runs,
        // because both of their meshes are selected.
        if (spans < 0)
            spans = stream.Admission.BlendedModels.IsEmpty ? 0 :
                stream.Admission.CollectFadeSpans(eye, 0, _propFadeProgress, _propFadeSpans, fade: false);
        _propFadeSpanCount = spans;
    }

    // Without the fade pipeline of its material a model changes its mesh at once.
    private PropModelSet FrameMeshBlends(D3D12PropCells stream)
    {
        if (_propFadePipeline == null) return default;
        var blends = stream.MeshBlends;
        if (blends.IsEmpty) return blends;
        for (var asset = 0; asset < stream.Assets.Length; asset++)
            if (blends.Contains(asset) && !FadesWhenDrawn(stream.Assets[asset])) blends = blends.Without(asset);
        return blends;
    }

    private void CommitPropFade(int slot)
    {
        if (_propFadeStarts.Length != 0) _propFadeStarts[slot] = _propFadeFrameStarts[slot];
    }

    // Draws one bound group whose references have fading runs. Settled runs come first with the bound pipeline.
    private bool TryDrawFadingPropGroup(ID3D12GraphicsCommandList* commands, D3D12PropCells stream, int group, int start, int end,
        ulong references, uint indexCount, bool useMaterial, bool useSurface, bool useLeaves, int windAsset, in DrawConstants constants, ref bool previousMaterial, out int draws)
    {
        draws = 0;
        var pipeline = useMaterial ? _propMaterialFadePipeline : useSurface ? PropSurfacePipeline(useLeaves, windAsset >= 0, fade: true) : windAsset >= 0 ? WindPropFadePipeline : OpaquePropFadePipeline;
        if (_propFadeSpanCount == 0 || pipeline == null) return false;
        // Groups are drawn in table order, but a skipped group leaves its spans behind and a replay starts again.
        var all = _propFadeSpans.AsSpan(0, _propFadeSpanCount);
        var first = all.BinarySearch(new PropFadeSpan(start, 0, 0));
        if (first < 0) first = ~first;
        var last = first;
        while (last < all.Length && all[last].Start < end) last++;
        if (first == last) return false;
        var spans = all[first..last];

        var settled = start;
        foreach (ref readonly var span in spans)
        {
            Draw(settled, span.Start - settled, ref draws);
            settled = span.Start + span.Count;
        }
        Draw(settled, end - settled, ref draws);

        commands->SetPipelineState(pipeline);
        var payload = _propData->GetGPUVirtualAddress();
        if (useMaterial)
        {
            commands->SetGraphicsRootSignature(_propMaterialFadeRoot);
            fixed (PropMaterialDrawConstants* data = &_propFadeMaterialConstants)
                commands->SetGraphicsRoot32BitConstants(0, PropMaterialConstantCount, data, 0);
            BindPropMaterialInputs(commands, payload, references);
        }
        else if (windAsset < 0) // The fade pipeline of moving props shares their root.
        {
            if (_propsReceive)
                BindPropReceiver(commands, _propReceiverRoot);
            else
                commands->SetGraphicsRootSignature(_propFadeRoot);
            fixed (DrawConstants* data = &constants)
                commands->SetGraphicsRoot32BitConstants(0, FrameConstantCount, data, 0);
            commands->SetGraphicsRootShaderResourceView(1, payload);
            BindPropCloudShadow(commands, PropCloudTable);
        }
        var (begin, finish) = stream.Admission.FadeDistances(group, stream.Fade.DistanceFraction);
        var limited = _propFadeShown && finish < float.MaxValue;
        foreach (ref readonly var span in spans)
        {
            var fade = new PropFadeConstants(_propFadeEye, span.Progress, limited ? (float)begin : 0,
                limited ? (float)(1 / (finish - begin)) : 0, span.Lower, span.Upper);
            commands->SetGraphicsRoot32BitConstants(0, PropFadeConstantCount, &fade,
                useMaterial ? PropMaterialConstantCount : FrameConstantCount);
            Draw(span.Start, span.Count, ref draws);
        }
        previousMaterial = true; // The next group without a material binds the ordinary pipeline and root again.
        return true;

        void Draw(int from, int instances, ref int drawn)
        {
            if (instances == 0) return;
            commands->SetGraphicsRootShaderResourceView(2, references + (ulong)from * (uint)sizeof(PropReference));
            commands->DrawIndexedInstanced(indexCount, (uint)instances, 0, 0, 0);
            drawn++;
        }
    }

    private void ReleasePropFade()
    {
        ReleasePropMaterialFadePipeline();
        Release(_propFadePipeline);
        Release(_propFadeRoot);
        _propFadePipeline = null;
        _propFadeRoot = null;
        _propFadeStarts = _propFadeFrameStarts = [];
        _propFadeProgress = [];
        _propFadeSpans = [];
        _propFadeSpanCount = 0;
        _propFadeRunning = _propFadeShown = false;
    }

    private void ReleasePropMaterialFadePipeline()
    {
        Release(_propMaterialFadePipeline);
        Release(_propMaterialFadeRoot);
        _propMaterialFadePipeline = null;
        _propMaterialFadeRoot = null;
    }
}
