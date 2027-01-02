using System.Numerics;
using TerraFX.Interop.DirectX;
using TerraFX.Interop.Windows;

namespace Groundwork.Rendering.D3D12;

internal sealed unsafe partial class GpuDevice
{
    private readonly bool _reuseAtlasBackground = Environment.GetEnvironmentVariable("GROUNDWORK_SKY_REUSE_BACKGROUND") == "1";

    internal bool ReuseAtlasBackground => _enableFusedTerrainSky && _reuseAtlasBackground;
    internal ulong SkyReusedAtlasFramesForTests { get; private set; }
    internal ulong SkyReusedClearFramesForTests { get; private set; }
    internal ulong SkyDamagedAtlasFramesForTests { get; private set; }
    internal ulong SkyDamagedClearFramesForTests { get; private set; }
    internal ulong SkyDamagePixelsForTests { get; private set; }
    internal ulong DamageTerrainBatchesSkippedForTests { get; private set; }
    internal ulong DamageTerrainVerticesSkippedForTests { get; private set; }
    internal ulong DamageSkyTailOnlyForTests { get; private set; }
    internal ulong DamageFlatClearOnlyForTests { get; private set; }
    internal ulong DamageFlatTerrainClearForTests { get; private set; }
    internal ulong DamageEmptyClearForTests { get; private set; }
    private ScreenDamage? _recordedAtlasDamage;
    private ulong _recordedDamageTerrainBatchesSkipped;
    private ulong _recordedDamageTerrainVerticesSkipped;
    private bool _recordedDamageSkyTailOnly;
    private bool _recordedDamageFlatClearOnly;
    private bool _recordedDamageFlatTerrainClear;
    private bool _recordedDamageEmptyClear;

    // Extent, owner lifetime and buffer identity are implicit in the GpuTarget.
    // Sequence is a submission identity and does not change a pixel.
    internal readonly record struct AtlasColorKey(MeshGeometry Mesh, RenderFrame Frame, GpuTerrainMaterialSet? Materials, PropColorKey? Props);

    private AtlasColorKey? ReusableAtlasColor(GpuTarget target, in RenderFrame frame, in GpuPassShape shape, bool damageReadbackForTests)
    {
        if (!target.PreservesColorOnPresent || !shape.Present || shape.Readback && !damageReadbackForTests ||
            shape.FollowOn ||
            ActiveMeshGeometry is not { } mesh || frame.Scene is not { TerrainMaterial: null } ||
            _frameTexture != default || !shape.MaterialConstants && _frameTerrainMaterials is not null)
            return null;
        var props = shape.Props ? ReadReusablePropColor() : null;
        if (shape.Props && !props.HasValue)
            return null;
        return new(mesh, frame with { Sequence = 0, OrbitalCaptureBinding = null }, _frameTerrainMaterials, props);
    }

    private static ScreenDamage? FindAtlasDamage(GpuTarget target, AtlasColorKey? candidate,
        ref FrameTerrainPreparation terrainPreparation)
    {
        if (candidate is not { } next || target.AtlasColor is not { } previous ||
            next.Materials is not null || previous.Materials is not null || next.Props.HasValue || previous.Props.HasValue ||
            previous.Frame.Sky != next.Frame.Sky || previous.Frame.ClearColor != next.Frame.ClearColor ||
            previous.Frame.Scene is not { ShadowOrigin: null } oldScene ||
            next.Frame.Scene is not { ShadowOrigin: null } newScene ||
            oldScene.SuppressOrbitalHorizon != newScene.SuppressOrbitalHorizon ||
            oldScene.World != newScene.World || oldScene.View != newScene.View || !oldScene.Lamps.IsDefaultOrEmpty || !newScene.Lamps.IsDefaultOrEmpty ||
            oldScene.VerticalFieldOfView != newScene.VerticalFieldOfView || oldScene.NearPlane != newScene.NearPlane ||
            oldScene.FarPlane != newScene.FarPlane)
            return null;

        var matrix = terrainPreparation.Get(target, newScene).WorldViewProjection;
        if (!next.Mesh.TryGetDamage(previous.Mesh, matrix, target.Width, target.Height, oldScene != newScene, out var damage))
            return null;
        return damage.PixelCount == (long)target.Width * target.Height ? null : damage;
    }

    internal readonly record struct ScreenDamage(int Left, int Top, int Right, int Bottom)
    {
        internal long PixelCount => (long)(Right - Left) * (Bottom - Top);
        internal RECT Rect => new() { left = Left, top = Top, right = Right, bottom = Bottom };

        internal ScreenDamage Include(ScreenDamage other) => PixelCount == 0 ? other :
            new(Math.Min(Left, other.Left), Math.Min(Top, other.Top),
                Math.Max(Right, other.Right), Math.Max(Bottom, other.Bottom));
    }

    private static bool AddMeshDamage(in PackedMesh mesh, in Matrix4x4 matrix, ReadOnlySpan<MeshClipPlane> planes,
        int width, int height, ref ScreenDamage damage)
    {
        if (mesh.DrawCount == 0 || IsOutsideMeshFrustum(mesh, planes))
            return true;
        double left = width, top = height, right = 0, bottom = 0;
        for (var corner = 0; corner < 8; corner++)
        {
            double x = (corner & 1) == 0 ? mesh.Minimum.X : mesh.Maximum.X;
            double y = (corner & 2) == 0 ? mesh.Minimum.Y : mesh.Maximum.Y;
            double z = (corner & 4) == 0 ? mesh.Minimum.Z : mesh.Maximum.Z;
            var w = x * matrix.M14 + y * matrix.M24 + z * matrix.M34 + matrix.M44;
            var clipZ = x * matrix.M13 + y * matrix.M23 + z * matrix.M33 + matrix.M43;
            var wx = Math.Abs(x * matrix.M14) + Math.Abs(y * matrix.M24) + Math.Abs(z * matrix.M34) + Math.Abs(matrix.M44);
            var wz = Math.Abs(x * matrix.M13) + Math.Abs(y * matrix.M23) + Math.Abs(z * matrix.M33) + Math.Abs(matrix.M43);
            const double error = 32.0 / 16_777_216;
            const double maxDotMagnitude = (1 - error) * float.MaxValue;
            var dw = wx * error;
            if (!double.IsFinite(w) || !double.IsFinite(clipZ) || wx >= maxDotMagnitude || wz >= maxDotMagnitude ||
                w <= dw || clipZ <= wz * error)
                return false;

            var clipX = x * matrix.M11 + y * matrix.M21 + z * matrix.M31 + matrix.M41;
            var clipY = x * matrix.M12 + y * matrix.M22 + z * matrix.M32 + matrix.M42;
            var dx = error * (Math.Abs(x * matrix.M11) + Math.Abs(y * matrix.M21) + Math.Abs(z * matrix.M31) + Math.Abs(matrix.M41));
            var dy = error * (Math.Abs(x * matrix.M12) + Math.Abs(y * matrix.M22) + Math.Abs(z * matrix.M32) + Math.Abs(matrix.M42));
            var sx = clipX / w;
            var sy = clipY / w;
            var ex = (dx + Math.Abs(sx) * dw) / (w - dw);
            var ey = (dy + Math.Abs(sy) * dw) / (w - dw);
            if (!double.IsFinite(sx) || !double.IsFinite(sy) ||
                !(dx < error * maxDotMagnitude && dy < error * maxDotMagnitude) ||
                !double.IsFinite(ex) || !double.IsFinite(ey))
                return false;
            left = Math.Min(left, (1 + sx - ex) * width * .5);
            right = Math.Max(right, (1 + sx + ex) * width * .5);
            top = Math.Min(top, (1 - sy - ey) * height * .5);
            bottom = Math.Max(bottom, (1 - sy + ey) * height * .5);
        }

        // Keep all original VRS blocks and their derivative quads intact.
        var rect = new ScreenDamage(Align(left - 2, width, false), Align(top - 2, height, false),
            Align(right + 2, width, true), Align(bottom + 2, height, true));
        if (rect.PixelCount != 0)
            damage = damage.Include(rect);
        return true;

        static int Align(double pixel, int extent, bool high)
        {
            var tiles = Math.Clamp(pixel, 0, extent) / SkyVrsTileSize;
            return Math.Clamp((int)(high ? Math.Ceiling(tiles) : Math.Floor(tiles)) * SkyVrsTileSize, 0, extent);
        }
    }

    private void RecordPreservedAtlasColor(ID3D12GraphicsCommandList* commands, GpuTarget target, bool sky,
        out ShadowTimingLayout timingLayout)
    {
        timingLayout = default;
        ResetSkyRecordMeasurementForTests();
        SkySplitDrawRecordedForTests = false;
        _recordedFusedTerrainSky = false;
        _recordedFusedOutputPass = false;
        _recordedAtlasDamage = null;
        _resourceDiagnostics?.BeginRecording();
        _resourceDiagnostics?.BeginPass(GpuPassPlan.Present);
        ObserveUse(target.Buffer);

        // Present still takes place on the same queue. The commands below only
        // delimit a retired GPU sample; the back buffer stays in PRESENT.
        if (_terrainTiming is { MeasuresShadows: true } timer)
        {
            timingLayout.FusedTerrainSky = sky;
            timer.Stamp(commands, ref timingLayout);
            timer.EndFrame(commands, ref timingLayout);
        }
        else
        {
            _terrainTiming?.BeginTerrain(commands, ref timingLayout);
            _terrainTiming?.EndTerrain(commands, ref timingLayout);
        }
    }

    private void PublishAtlasDamage(bool sky, ScreenDamage damage)
    {
        SkyDamagePixelsForTests += (ulong)damage.PixelCount;
        DamageTerrainBatchesSkippedForTests += _recordedDamageTerrainBatchesSkipped;
        DamageTerrainVerticesSkippedForTests += _recordedDamageTerrainVerticesSkipped;
        if (_recordedDamageSkyTailOnly)
            DamageSkyTailOnlyForTests++;
        if (_recordedDamageFlatClearOnly)
            DamageFlatClearOnlyForTests++;
        if (_recordedDamageFlatTerrainClear)
            DamageFlatTerrainClearForTests++;
        if (_recordedDamageEmptyClear)
            DamageEmptyClearForTests++;
        if (!sky)
        {
            SkyDamagedClearFramesForTests++;
            return;
        }
        if (SkyDamagedAtlasFramesForTests++ == 0)
        {
            try { Console.WriteLine("SKY ATLAS TERRAIN DAMAGE active on a preserved swapchain buffer"); }
            catch (IOException) { }
        }
    }

    private void PublishPreservedAtlasColor(bool sky)
    {
        if (!sky)
        {
            SkyReusedClearFramesForTests++;
            return;
        }
        if (SkyReusedAtlasFramesForTests++ == 0)
        {
            try { Console.WriteLine("SKY ATLAS BACKGROUND reuse active on a preserved swapchain buffer"); }
            catch (IOException) { }
        }
    }
}
