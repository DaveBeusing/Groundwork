using System.Diagnostics;
using System.Numerics;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    internal long OrbitalCaptureSwapChainLifetime { get; set; }
    private readonly GpuOrbitalCaptureTrace? _orbitalCapture;
    private readonly long _orbitalCaptureOwner;
    private readonly OrbitalCaptureRecording? _orbitalRecording;

    private void BeginOrbitalCapture(GpuTarget target, in RenderFrame frame, bool preserved, bool partial, bool subsequent) =>
        _orbitalRecording?.Begin(target, frame, ActiveMeshGeometry, preserved, partial, subsequent, _orbitalCaptureOwner);

    private void PublishOrbitalCapture(GpuTarget target, ulong fence)
    {
        if (_orbitalRecording is not { Requested: true } recording)
        {
            target.CaptureRenderOwner = 0; target.CaptureRenderSequence = 0; target.CaptureRenderFence = 0;
            target.CaptureColorOwner = 0; target.CaptureColorSequence = 0; target.CaptureColorFence = 0;
            return;
        }
        var record = recording.Finish(fence) with { SwapChainLifetime = OrbitalCaptureSwapChainLifetime };
        _orbitalCapture!.Record(_orbitalCaptureOwner, record);
        target.CaptureRenderOwner = _orbitalCaptureOwner;
        target.CaptureRenderSequence = record.Sequence;
        target.CaptureRenderFence = fence;
        if (target.AtlasColor.HasValue && record.GeometrySha256 is not null)
        {
            target.CaptureColorOwner = _orbitalCaptureOwner;
            target.CaptureColorSequence = record.Sequence;
            target.CaptureColorFence = fence;
        }
        else
        {
            target.CaptureColorOwner = 0;
            target.CaptureColorSequence = 0;
            target.CaptureColorFence = 0;
        }
    }

    private sealed class OrbitalCaptureRecording
    {
        internal const byte Frustum = 1, Horizon = 2, Damage = 3, Visible = 4, Submitted = 5, Empty = 6, BackFacing = 7;
        private readonly byte[] _decisions = new byte[OrbitalCaptureIdentity.MaximumGroups];
        private MeshGeometry? _mesh;
        private D3D12OrbitalFrameRecord _record;
        private bool _unsupported;
        private int _drawPasses;
        internal bool Requested { get; private set; }

        internal void Begin(GpuTarget target, in RenderFrame frame, MeshGeometry? mesh, bool preserved, bool partial,
            bool subsequent, long owner)
        {
            Requested = frame.OrbitalCaptureBinding is not null;
            if (!Requested) { _mesh = null; _record = default; return; }
            _decisions.AsSpan().Clear();
            _mesh = frame.Scene.HasValue ? mesh : null;
            _unsupported = subsequent || !frame.IsValid;
            _drawPasses = 0;
            var lineage = target.CaptureColorOwner == owner && target.CaptureColorSequence != 0 && target.CaptureColorFence != 0;
            var bindingValid = IsDigest(frame.OrbitalCaptureBinding);
            _record = new()
            {
                OwnerLifetime = owner, ProcessId = Environment.ProcessId,
                NativeThreadId = TerraFX.Interop.Windows.Windows.GetCurrentThreadId(),
                Sequence = frame.Sequence, RecordingStartedQpc = Stopwatch.GetTimestamp(),
                Width = target.Width, Height = target.Height,
                Frame = bindingValid ? frame : frame with { OrbitalCaptureBinding = null },
                GeometrySha256 = _mesh?.CaptureGeometrySha256, PositionsSha256 = _mesh?.CapturePositionsSha256,
                TrianglePositionsSha256 = _mesh?.CaptureTrianglePositionsSha256, GroupCount = _mesh?.CaptureGroupCount ?? 0,
                MarkerIndex = _mesh?.CaptureMarkerIndex ?? -1,
                FrustumEnabled = _mesh?.CaptureFrustumEnabled ?? false,
                NormalConeEnabled = _mesh?.CaptureNormalConeEnabled ?? false,
                HorizonAvailable = _mesh?.CaptureHorizonAvailable ?? false,
                HorizonInnerRadius = _mesh?.CaptureInnerRadius, HorizonOuterRadius = _mesh?.CaptureOuterRadius,
                BindingValid = bindingValid, PreservedColor = preserved, PartialDamage = partial,
                ColorLineageAvailable = (preserved || partial) && lineage,
                ColorSourceSequence = (preserved || partial) && lineage ? target.CaptureColorSequence : 0,
                ColorSourceFence = (preserved || partial) && lineage ? target.CaptureColorFence : 0,
            };
        }

        internal void Policy(MeshGeometry mesh, in Matrix4x4 matrix, bool horizon)
        {
            if (!ReferenceEquals(mesh, _mesh))
                return;
            if (_record.MatrixAvailable && _record.WorldViewProjection != matrix)
                _unsupported = true;
            _record = _record with { WorldViewProjection = matrix, MatrixAvailable = true,
                HorizonEvaluated = true, HorizonAdmitted = horizon };
        }

        internal void DrawPass(MeshGeometry mesh, bool shadows, bool textured, bool material)
        {
            if (!ReferenceEquals(mesh, _mesh))
                return;
            if (++_drawPasses != 1)
                _unsupported = true;
            _record = _record with { ShadowedDrawPath = shadows, TexturedDrawPath = textured, MaterialPipelineBound = material };
        }

        internal void Classify(MeshGeometry mesh, int index, byte decision)
        {
            if (!ReferenceEquals(mesh, _mesh))
                return;
            if ((uint)index >= (uint)_decisions.Length)
            {
                _unsupported = true;
                return;
            }
            // Preparatory reverse scans never overwrite an actual terrain draw.
            if (_decisions[index] != Submitted)
                _decisions[index] = decision;
        }

        internal void Drawn(MeshGeometry mesh, int index, uint terrainVertices, uint calls, uint skyTriangles, int? fusedStyle = null)
        {
            if (!ReferenceEquals(mesh, _mesh))
                return;
            if (terrainVertices != 0)
                Classify(mesh, index, Submitted);
            _record = _record with
            {
                TerrainColorDrawCalls = _record.TerrainColorDrawCalls + (terrainVertices == 0 ? 0 : calls),
                FusedSkyOnlyDrawCalls = _record.FusedSkyOnlyDrawCalls + (terrainVertices == 0 ? calls : 0),
                SubmittedTerrainTriangles = _record.SubmittedTerrainTriangles + terrainVertices / 3,
                FusedSkyTriangles = _record.FusedSkyTriangles + skyTriangles,
                FusedTerrainStyle = fusedStyle ?? _record.FusedTerrainStyle,
            };
        }

        internal void MarkUnsupportedComposition()
        {
            if (Requested) _unsupported = true;
        }

        internal void Abort()
        {
            _mesh = null;
            _record = default;
        }

        internal D3D12OrbitalFrameRecord Finish(ulong fence)
        {
            ulong frustumLow = 0, frustumHigh = 0, horizonLow = 0, horizonHigh = 0, backLow = 0, backHigh = 0,
                damageLow = 0, damageHigh = 0, submittedLow = 0, submittedHigh = 0, unknownLow = 0, unknownHigh = 0;
            var count = _record.GroupCount;
            if (count is < 1 or > OrbitalCaptureIdentity.MaximumGroups)
                _unsupported = true;
            for (var index = 0; index < Math.Min(count, _decisions.Length); index++)
            {
                var bit = 1UL << (index & 63);
                var high = index >= 64;
                switch (_decisions[index])
                {
                    case Frustum: if (high) frustumHigh |= bit; else frustumLow |= bit; break;
                    case Horizon: if (high) horizonHigh |= bit; else horizonLow |= bit; break;
                    case BackFacing: if (high) backHigh |= bit; else backLow |= bit; break;
                    case Damage: if (high) damageHigh |= bit; else damageLow |= bit; break;
                    case Submitted: if (high) submittedHigh |= bit; else submittedLow |= bit; break;
                    case Empty: break;
                    default: if (high) unknownHigh |= bit; else unknownLow |= bit; break;
                }
            }
            var result = _record with
            {
                QueueFence = fence, SubmittedQpc = Stopwatch.GetTimestamp(),
                FrustumRejected = new(frustumLow, frustumHigh), HorizonRejected = new(horizonLow, horizonHigh),
                BackFacingRejected = new(backLow, backHigh),
                DamageRejected = new(damageLow, damageHigh), TerrainSubmitted = new(submittedLow, submittedHigh),
                Unknown = new(unknownLow, unknownHigh),
                Complete = !_unsupported && !_record.PreservedColor && _record.BindingValid &&
                    _record.GeometrySha256 is not null && _record.MatrixAvailable && (unknownLow | unknownHigh) == 0,
            };
            Abort();
            return result;
        }

        private static bool IsDigest(string? text)
        {
            if (text?.Length != 64)
                return false;
            foreach (var character in text)
                if (character is not (>= '0' and <= '9' or >= 'a' and <= 'f' or >= 'A' and <= 'F'))
                    return false;
            return true;
        }
    }
}
