using System.Collections.Immutable;
using Groundwork.Rendering.Passes;

namespace Groundwork.Rendering.D3D12;

internal enum ShadowPassKind : byte { Disabled, Draw, Cached }

internal readonly record struct GpuPassShape(
    int Width, int Height, int GeometryBytes, bool Scene, bool Sky, bool Props, bool FollowOn,
    ShadowPassKind Near, ShadowPassKind Far, bool Readback, bool Present, GpuFrameTextureImport Texture = default,
    bool MaterialConstants = false, ImmutableArray<GpuFrameTextureImport> MaterialMaps = default,
    bool TransparentPropsAfterSky = false, bool SkyAfterOpaque = false, bool SkyReplacesColorClear = false,
    bool PreserveColor = false, bool SkyInitializesColor = false, bool PropMaterialConstants = false, bool Optical = false,
    bool VolumeOptical = false, bool ForegroundReplay = false, bool ForegroundWorld = false,
    bool SceneColor = false, bool AmbientOcclusion = false, int OutputWidth = 0, int OutputHeight = 0, bool Rain = false,
    bool Water = false, bool Underwater = false, bool CompositeOwnsOpaque = false,
    bool PropShadows = false, bool PropsReceiveShadows = false, bool TemporalAntialiasing = false,
    bool ImageExposure = false, bool ImageGlow = false, bool UserInterface = false,
    bool PresentedScene = false, bool Lightning = false, bool Smoke = false, bool NearLight = false, bool Spray = false, bool Particles = false, bool Plumes = false, bool Haze = false, bool CompositeLightsGround = false, ShadowPassKind LampShadows = ShadowPassKind.Disabled, bool Mirror = false, bool GroundMirror = false);

/// <summary>Portable declarations for the existing recorder. Native bindings stay with the queue owner.</summary>
internal static class GpuPassPlan
{
    internal static readonly RenderPassId Clear = new(1);
    internal static readonly RenderPassId NearShadow = new(2);
    internal static readonly RenderPassId FarShadow = new(3);
    internal static readonly RenderPassId Sky = new(4);
    internal static readonly RenderPassId Terrain = new(5);
    internal static readonly RenderPassId Props = new(6);
    internal static readonly RenderPassId FollowOn = new(7);
    internal static readonly RenderPassId Copy = new(8);
    internal static readonly RenderPassId Present = new(9);
    internal static readonly RenderPassId Readback = new(10);
    internal const int LastPassId = 42;
    internal static readonly RenderPassId TransparentProps = new(11);
    internal static readonly RenderPassId DepthClear = new(12);
    internal static readonly RenderPassId OpaqueWithSky = new(13);
    internal static readonly RenderPassId OpaquePropsWithSky = new(14);
    internal static readonly RenderPassId OpticalComposite = new(15);
    internal static readonly RenderPassId ForegroundLegacyClear = new(16);
    internal static readonly RenderPassId ForegroundLegacyTerrain = new(17);
    internal static readonly RenderPassId ForegroundLegacySky = new(18);
    internal static readonly RenderPassId SceneOutput = new(19);
    internal static readonly RenderPassId Rain = new(20);
    internal static readonly RenderPassId Water = new(21);
    internal static readonly RenderPassId WaterDepth = new(22);
    internal static readonly RenderPassId Underwater = new(23);
    internal static readonly RenderPassId ForegroundWaterCopy = new(24);
    internal static readonly RenderPassId UserInterface = new(26);
    internal static readonly RenderPassId Smoke = new(30);
    internal static readonly RenderPassId LightningGround = new(39);
    internal static readonly RenderPassId Lightning = new(31);
    internal static readonly RenderPassId Spray = new(25);
    internal static readonly RenderPassId AmbientOcclusion = new(27);
    internal static readonly RenderPassId AmbientOcclusionApply = new(28);
    internal static readonly RenderPassId ForegroundLegacyAmbientOcclusionApply = new(29);
    internal static readonly RenderPassId TemporalResolve = new(32);
    internal static readonly RenderPassId TemporalCopy = new(33);
    internal static readonly RenderPassId ImageExposure = new(34);
    internal static readonly RenderPassId ImageGlow = new(35);
    internal static readonly RenderPassId Particles = new(36);
    internal static readonly RenderPassId Plumes = new(37);
    internal static readonly RenderPassId LampShadows = new(38);
    internal static readonly RenderPassId SkyHaze = new(40);
    internal static readonly RenderPassId Mirror = new(41);
    internal static readonly RenderPassId GroundMirror = new(42);
    private static readonly RenderSubresourceRange Whole = new(0, 1);
    private static readonly RenderResourceId Color = new(1, 1);
    private static readonly RenderResourceId Depth = new(2, 1);
    private static readonly RenderResourceId NearMap = new(3, 1);
    private static readonly RenderResourceId FarMap = new(4, 1);
    private static readonly RenderResourceId Geometry = new(5, 1);
    private static readonly RenderResourceId PackedReadback = new(6, 1);
    private static readonly RenderResourceId MaterialTexture = new(7, 1);
    private const int FirstMaterialMap = 8;
    private static readonly RenderResourceId MaterialConstants = new(FirstMaterialMap + GpuTerrainMaterialSet.Capacity, 1);

    private static readonly RenderResourceId PropMaterialConstants = new(FirstMaterialMap + GpuTerrainMaterialSet.Capacity + 1, 1);
    private static readonly RenderResourceId OpticalColor = new(FirstMaterialMap + GpuTerrainMaterialSet.Capacity + 2, 1);
    private static readonly RenderResourceId VolumeLegacyColor = new(FirstMaterialMap + GpuTerrainMaterialSet.Capacity + 3, 1);
    private static readonly RenderResourceId SceneColor = new(FirstMaterialMap + GpuTerrainMaterialSet.Capacity + 4, 1);
    private static readonly RenderResourceId Occlusion = new(FirstMaterialMap + GpuTerrainMaterialSet.Capacity + 5, 1);
    private static readonly RenderResourceId TemporalHistory = new(FirstMaterialMap + GpuTerrainMaterialSet.Capacity + 6, 1);
    private static readonly RenderResourceId TemporalColor = new(FirstMaterialMap + GpuTerrainMaterialSet.Capacity + 7, 1);
    private static readonly RenderResourceId AdaptedExposure = new(FirstMaterialMap + GpuTerrainMaterialSet.Capacity + 8, 1);
    private static readonly RenderResourceId SpreadLight = new(FirstMaterialMap + GpuTerrainMaterialSet.Capacity + 9, 1);
    private static readonly RenderResourceId LampMaps = new(FirstMaterialMap + GpuTerrainMaterialSet.Capacity + 10, 1);
    private static readonly RenderResourceId MirrorDepth = new(FirstMaterialMap + GpuTerrainMaterialSet.Capacity + 11, 1);
    private static readonly RenderResourceId MirrorColor = new(FirstMaterialMap + GpuTerrainMaterialSet.Capacity + 12, 1);
    private static readonly RenderResourceId MirrorMarks = new(FirstMaterialMap + GpuTerrainMaterialSet.Capacity + 13, 1);

    internal static bool TryCreate(in GpuPassShape shape, out ValidatedRenderPlan? plan)
    {
        plan = null;
        if (shape.Width is < 1 or > RenderPlanLimits.TextureDimension ||
            shape.Height is < 1 or > RenderPlanLimits.TextureDimension ||
            shape.GeometryBytes is < 0 or > RenderPlanLimits.BufferBytes ||
            !Enum.IsDefined(shape.Near) || !Enum.IsDefined(shape.Far) || !Enum.IsDefined(shape.LampShadows) ||
            shape.Texture != default && !IsMaterialTextureFormat(shape.Texture.Format) ||
            (shape.MaterialConstants || shape.PropMaterialConstants) && shape.Texture != default ||
            shape.PropMaterialConstants && !shape.Props ||
            (shape.PropShadows || shape.PropsReceiveShadows) && !shape.Props ||
            !shape.MaterialMaps.IsDefaultOrEmpty && (!(shape.MaterialConstants || shape.PropMaterialConstants) || shape.MaterialMaps.Length > GpuTerrainMaterialSet.Capacity) ||
            !shape.Scene && (shape.Props || shape.FollowOn || shape.GeometryBytes != 0 || shape.Texture != default ||
                shape.MaterialConstants || shape.PropMaterialConstants || shape.Near != ShadowPassKind.Disabled || shape.Far != ShadowPassKind.Disabled ||
                shape.LampShadows != ShadowPassKind.Disabled) ||
            shape.TransparentPropsAfterSky && (!shape.SkyAfterOpaque || !shape.Sky || !shape.Props) ||
            shape.SkyReplacesColorClear && (!shape.Scene || !shape.Sky || !shape.SkyAfterOpaque || shape.FollowOn) ||
            shape.SkyInitializesColor && (shape.Scene || !shape.Sky || !shape.SkyAfterOpaque || shape.Props ||
                shape.FollowOn || shape.PreserveColor || shape.SkyReplacesColorClear) ||
            shape.PreserveColor && (!shape.Present || !shape.Scene || shape.FollowOn || shape.Props ||
                shape.Sky && !shape.SkyReplacesColorClear) ||
            shape.SceneColor && (shape.Optical && !shape.VolumeOptical && !shape.ForegroundWorld || shape.PreserveColor || shape.SkyReplacesColorClear) ||
            (shape.Rain || shape.Water || shape.Underwater || shape.Lightning || shape.Smoke || shape.AmbientOcclusion || shape.TemporalAntialiasing || shape.Particles || shape.Plumes) && (!shape.SceneColor || !shape.Scene) || shape.Water && shape.Underwater ||
            shape.NearLight && !shape.AmbientOcclusion || (shape.Spray || shape.Mirror) && !shape.Water ||
            shape.GroundMirror && (!shape.SceneColor || !shape.Scene || shape.FollowOn || shape.Underwater) ||
            shape.TemporalAntialiasing && shape.FollowOn ||
            (shape.ImageExposure || shape.ImageGlow) && !shape.SceneColor ||
            shape.Haze && (!shape.SceneColor || !shape.Scene || !shape.Sky || shape.FollowOn) ||
            shape.UserInterface && shape.PreserveColor ||
            shape.PresentedScene && (!shape.SceneColor || shape.Scene || shape.Sky || shape.SkyInitializesColor) ||
            shape.VolumeOptical && (!shape.Optical || !shape.Scene) ||
            shape.ForegroundWorld && (!shape.ForegroundReplay || shape.VolumeOptical) ||
            shape.CompositeOwnsOpaque && (!shape.ForegroundWorld || !shape.SceneColor) ||
            shape.ForegroundReplay && (!shape.Optical || shape.VolumeOptical || !shape.Scene ||
                !shape.ForegroundWorld && (shape.Near != ShadowPassKind.Disabled || shape.Far != ShadowPassKind.Disabled)) ||
            shape.Optical && ((long)shape.Width * shape.Height > GpuDevice.OpticalMaximumPixels ||
                !shape.Sky || !shape.SkyAfterOpaque || shape.SkyReplacesColorClear ||
                shape.PreserveColor || shape.SkyInitializesColor || shape.FollowOn || shape.TransparentPropsAfterSky) ||
            !shape.Readback && !shape.Present)
            return false;
        // Zero keeps the extent of the scene. Only the output pass of the linear target can change the size.
        var output = new RenderExtent(RenderExtentClass.FrameTexture,
            shape.OutputWidth == 0 ? shape.Width : shape.OutputWidth, shape.OutputHeight == 0 ? shape.Height : shape.OutputHeight);
        var scaled = output.Width != shape.Width || output.Height != shape.Height;
        var readbackBytes = (long)output.Width * output.Height * sizeof(uint) + (long)shape.Width * shape.Height * sizeof(float);
        if (scaled && !shape.SceneColor || output.Width is < 1 or > RenderPlanLimits.TextureDimension ||
            output.Height is < 1 or > RenderPlanLimits.TextureDimension ||
            shape.Readback && readbackBytes > RenderPlanLimits.BufferBytes)
            return false;

        // The linear target blends the volume sky in place, so that route needs no separate legacy color.
        var volumeOverSceneColor = shape.VolumeOptical && shape.SceneColor;
        var worldColor = shape.SceneColor ? SceneColor : Color;
        var drawColor = volumeOverSceneColor ? SceneColor : shape.VolumeOptical ? VolumeLegacyColor :
            shape.Optical ? OpticalColor : worldColor;
        var resources = ImmutableArray.CreateBuilder<RenderResourceDescriptor>(8);
        var passes = ImmutableArray.CreateBuilder<RenderPassDescriptor>(12);
        RenderPassId previous = default;
        var extent = new RenderExtent(scaled ? RenderExtentClass.FixedTexture : RenderExtentClass.FrameTexture, shape.Width, shape.Height);
        var colorUsage = RenderResourceUsage.ColorAttachment |
            (shape.Present ? RenderResourceUsage.Present : RenderResourceUsage.None) |
            (shape.Readback ? RenderResourceUsage.CopySource : RenderResourceUsage.None);
        resources.Add(Import(Color, RenderResourceFormat.Rgba8Unorm, output, colorUsage,
            shape.Present ? RenderResourceState.Present : RenderResourceState.Common, initialized: shape.PreserveColor));
        if (shape.VolumeOptical && !shape.SceneColor)
            resources.Add(Import(VolumeLegacyColor, RenderResourceFormat.Rgba8Unorm, extent,
                RenderResourceUsage.ColorAttachment | RenderResourceUsage.ShaderRead,
                RenderResourceState.ShaderRead, initialized: false));
        else if (shape.Optical && !shape.VolumeOptical)
            resources.Add(Import(OpticalColor, RenderResourceFormat.Rgba32Float, extent,
                RenderResourceUsage.ColorAttachment | RenderResourceUsage.ShaderRead,
                RenderResourceState.ShaderRead, initialized: false));
        if (shape.SceneColor)
            resources.Add(Import(SceneColor, RenderResourceFormat.Rgba16Float, extent,
                RenderResourceUsage.ColorAttachment | RenderResourceUsage.ShaderRead |
                    (shape.TemporalAntialiasing ? RenderResourceUsage.CopyDestination : RenderResourceUsage.None),
                RenderResourceState.Common, initialized: shape.PresentedScene));
        if (shape.AmbientOcclusion)
            resources.Add(Import(Occlusion, shape.NearLight ? RenderResourceFormat.Rgba16Float : RenderResourceFormat.Rg16Float,
                new(RenderExtentClass.FixedTexture, (shape.Width + 1) / 2, (shape.Height + 1) / 2),
                RenderResourceUsage.ColorAttachment | RenderResourceUsage.ShaderRead,
                RenderResourceState.ShaderRead, initialized: false));
        if (shape.TemporalAntialiasing)
        {
            // The shader does not read the last image in a frame without history.
            resources.Add(Import(TemporalHistory, RenderResourceFormat.Rgba16Float, extent,
                RenderResourceUsage.ShaderRead, RenderResourceState.ShaderRead, initialized: true));
            resources.Add(Import(TemporalColor, RenderResourceFormat.Rgba16Float, extent,
                RenderResourceUsage.ColorAttachment | RenderResourceUsage.ShaderRead | RenderResourceUsage.CopySource,
                RenderResourceState.ShaderRead, initialized: false));
        }
        // The exposure of the last frame is part of the input, so the buffer counts as written.
        if (shape.ImageExposure)
            resources.Add(Import(AdaptedExposure, RenderResourceFormat.Buffer, new(RenderExtentClass.Buffer, GpuDevice.ImageExposureBytes, 1),
                RenderResourceUsage.UnorderedAccess | RenderResourceUsage.ShaderRead, RenderResourceState.Common, initialized: true));
        var (glowWidth, glowHeight, glowLevels) = ImageEffects.GlowExtent(shape.Width, shape.Height);
        if (shape.ImageGlow)
            resources.Add(Import(SpreadLight, RenderResourceFormat.Rgba16Float, new(RenderExtentClass.FixedTexture, glowWidth, glowHeight),
                RenderResourceUsage.ColorAttachment | RenderResourceUsage.ShaderRead, RenderResourceState.ShaderRead, initialized: shape.PresentedScene,
                mipLevels: glowLevels));
        var mirrorLevels = new RenderSubresourceRange(0, SceneReflectionImage.ColorLevels);
        var mirrors = shape.Mirror || shape.GroundMirror;
        if (mirrors)
        {
            var (mirrorWidth, mirrorHeight) = SceneReflectionImage.Extent(shape.Width, shape.Height, 0);
            foreach (var (id, format) in new[] { (MirrorDepth, RenderResourceFormat.R32Float), (MirrorColor, RenderResourceFormat.Rgba16Float) })
                resources.Add(Import(id, format, new(RenderExtentClass.FixedTexture, mirrorWidth, mirrorHeight),
                    RenderResourceUsage.UnorderedAccess | RenderResourceUsage.ShaderRead, RenderResourceState.ShaderRead, initialized: false,
                    mipLevels: SceneReflectionImage.ColorLevels));
            if (shape.GroundMirror)
                resources.Add(Import(MirrorMarks, RenderResourceFormat.R16Float, extent,
                    RenderResourceUsage.UnorderedAccess | RenderResourceUsage.ShaderRead, RenderResourceState.ShaderRead, initialized: false));
        }
        // The image of a presented scene needs no depth. A readback still copies it.
        if (!shape.PresentedScene || shape.Readback)
            resources.Add(Import(Depth, RenderResourceFormat.Depth32Float, extent,
                RenderResourceUsage.DepthAttachment | (shape.Optical || shape.Water || shape.Underwater || shape.Lightning || shape.Smoke || shape.AmbientOcclusion ||
                    shape.TemporalAntialiasing || shape.Particles || shape.Plumes || shape.Haze || mirrors ? RenderResourceUsage.ShaderRead : RenderResourceUsage.None) |
                    (shape.Readback ? RenderResourceUsage.CopySource : RenderResourceUsage.None),
                RenderResourceState.DepthWrite, initialized: shape.PresentedScene));
        if (shape.GeometryBytes > 0)
        {
            // Packed terrain vertex/index views share one native GENERIC_READ allocation.
            resources.Add(Import(Geometry, RenderResourceFormat.Buffer,
                new(RenderExtentClass.Buffer, shape.GeometryBytes, 1), RenderResourceUsage.VertexBuffer,
                RenderResourceState.VertexBuffer, initialized: true));
        }
        var geometry = shape.GeometryBytes == 0
            ? ImmutableArray<RenderPassInput>.Empty : [Input(Geometry, RenderResourceState.VertexBuffer)];
        if (shape.SkyReplacesColorClear || shape.SkyInitializesColor)
            // The recorder's Clear initializes every depth sample in the active scissor.
            Add(DepthClear, [], [Output(Depth, RenderResourceState.DepthWrite, RenderLoadAction.Clear)]);
        else if (shape.PreserveColor)
            Add(Clear, [], [Output(Color, RenderResourceState.ColorAttachment, RenderLoadAction.Load),
                            Output(Depth, RenderResourceState.DepthWrite, RenderLoadAction.Clear)]);
        else if (!shape.ForegroundReplay && !shape.PresentedScene)
            Add(Clear, [], Attachments(RenderLoadAction.Clear, drawColor));
        if (shape.ForegroundReplay)
            Add(ForegroundLegacyClear, [], shape.CompositeOwnsOpaque
                ? [Output(worldColor, RenderResourceState.ColorAttachment, RenderLoadAction.Clear)]
                : Attachments(RenderLoadAction.Clear, worldColor));
        var near = shape.Near;
        var far = shape.Far;
        var nearLight = shape.NearLight;
        // Alpha-masked props read their base color in the shadow passes too. The maps are imported with the scene below.
        var shadowMaps = ImmutableArray<RenderPassInput>.Empty;
        if (shape.PropShadows && shape.PropMaterialConstants && !shape.MaterialMaps.IsDefaultOrEmpty)
            shadowMaps = [.. shape.MaterialMaps.Select(static (map, index) => new RenderPassInput(
                new((uint)(FirstMaterialMap + index), 1), new(0, map.MipLevels), RenderResourceState.ShaderRead))];
        Shadow(NearShadow, NearMap, near);
        Shadow(FarShadow, FarMap, far);
        if (shape.LampShadows != ShadowPassKind.Disabled)
        {
            // The pass replaces single rows of the atlas. Terrain, props and water read no row that was never drawn.
            resources.Add(Import(LampMaps, RenderResourceFormat.Depth32Float,
                new(RenderExtentClass.FixedTexture, GpuDevice.LampShadowWidth, GpuDevice.LampShadowHeight),
                RenderResourceUsage.DepthAttachment | RenderResourceUsage.ShaderRead, RenderResourceState.ShaderRead, initialized: true));
            if (shape.LampShadows == ShadowPassKind.Draw)
                Add(LampShadows, geometry.AddRange(shadowMaps), [Output(LampMaps, RenderResourceState.DepthWrite, RenderLoadAction.Load)]);
        }
        if (shape.Sky && !shape.SkyAfterOpaque && !shape.Optical)
            Add(Sky, [], [Output(drawColor, RenderResourceState.ColorAttachment, RenderLoadAction.Load)]);
        if (shape.Scene)
        {
            var inputs = geometry.ToBuilder();
            if (near != ShadowPassKind.Disabled)
                inputs.Add(Input(NearMap, RenderResourceState.ShaderRead));
            if (far != ShadowPassKind.Disabled)
                inputs.Add(Input(FarMap, RenderResourceState.ShaderRead));
            if (shape.Texture != default)
            {
                resources.Add(Import(MaterialTexture, shape.Texture.Format,
                    new(RenderExtentClass.FixedTexture, shape.Texture.Width, shape.Texture.Height),
                    RenderResourceUsage.ShaderRead, RenderResourceState.ShaderRead, initialized: true)
                    with { Admission = RenderResourceAdmission.OptionalVisual });
                inputs.Add(Input(MaterialTexture, RenderResourceState.ShaderRead));
            }
            if (shape.MaterialConstants)
            {
                resources.Add(Import(MaterialConstants, RenderResourceFormat.Buffer,
                    new(RenderExtentClass.Buffer, GpuTerrainMaterialSet.PayloadBytes, 1),
                    RenderResourceUsage.ShaderRead, RenderResourceState.ShaderRead, initialized: true)
                    with { Admission = RenderResourceAdmission.OptionalVisual });
                inputs.Add(Input(MaterialConstants, RenderResourceState.ShaderRead));
            }
            var propInputs = ImmutableArray.CreateBuilder<RenderPassInput>();
            if (shape.LampShadows != ShadowPassKind.Disabled)
            {
                inputs.Add(Input(LampMaps, RenderResourceState.ShaderRead));
                propInputs.Add(Input(LampMaps, RenderResourceState.ShaderRead));
            }
            if (shape.ForegroundWorld || shape.PropsReceiveShadows)
            {
                if (near != ShadowPassKind.Disabled) propInputs.Add(Input(NearMap, RenderResourceState.ShaderRead));
                if (far != ShadowPassKind.Disabled) propInputs.Add(Input(FarMap, RenderResourceState.ShaderRead));
            }
            if (shape.PropMaterialConstants)
            {
                resources.Add(Import(PropMaterialConstants, RenderResourceFormat.Buffer,
                    new(RenderExtentClass.Buffer, GpuPropMaterialSet.PayloadBytes, 1),
                    RenderResourceUsage.ShaderRead, RenderResourceState.ShaderRead, initialized: true)
                    with { Admission = RenderResourceAdmission.OptionalVisual });
                propInputs.Add(Input(PropMaterialConstants, RenderResourceState.ShaderRead));
            }
            if (!shape.MaterialMaps.IsDefaultOrEmpty)
            {
                for (var mapIndex = 0; mapIndex < shape.MaterialMaps.Length; mapIndex++)
                {
                    var map = shape.MaterialMaps[mapIndex];
                    if (!IsMaterialTextureFormat(map.Format) || map.MipLevels < 1 ||
                        map.MipLevels > System.Numerics.BitOperations.Log2((uint)Math.Max(map.Width, map.Height)) + 1)
                        return false;
                    var id = new RenderResourceId((uint)(FirstMaterialMap + mapIndex), 1);
                    resources.Add(Import(id, map.Format, new(RenderExtentClass.FixedTexture, map.Width, map.Height),
                        RenderResourceUsage.ShaderRead, RenderResourceState.ShaderRead, initialized: true, map.MipLevels)
                        with { Admission = RenderResourceAdmission.OptionalVisual });
                    if (shape.MaterialConstants) inputs.Add(new(id, new(0, map.MipLevels), RenderResourceState.ShaderRead));
                    if (shape.PropMaterialConstants) propInputs.Add(new(id, new(0, map.MipLevels), RenderResourceState.ShaderRead));
                }
            }
            // Prop storage is prepared and validated by its bounded native arena under the stream gate.
            if (shape.SkyReplacesColorClear)
            {
                // Each sample receives an opaque RGBA write with depth < 1, or a sky
                // RGBA write at depth 1. No intermediate stage reads destination color.
                Add(shape.Props ? OpaquePropsWithSky : OpaqueWithSky, inputs.Concat(propInputs).Distinct().ToImmutableArray(),
                    [Output(Color, RenderResourceState.ColorAttachment,
                        shape.PreserveColor ? RenderLoadAction.Load : RenderLoadAction.Discard,
                        shape.PreserveColor ? RenderWriteCoverage.Partial : RenderWriteCoverage.Complete),
                     Output(Depth, RenderResourceState.DepthWrite, RenderLoadAction.Load)]);
            }
            else
            {
                if (shape.CompositeOwnsOpaque)
                    Add(Clear, [], Attachments(RenderLoadAction.Clear, drawColor));
                else if (shape.ForegroundReplay)
                {
                    // One legacy opaque pass declares both terrain and prepared prop reads.
                    var legacyInputs = inputs.ToImmutable().AddRange(propInputs.Where(input => !inputs.Contains(input)));
                    Add(ForegroundLegacyTerrain, legacyInputs, Attachments(RenderLoadAction.Load, worldColor));
                    if (shape.AmbientOcclusion)
                    {
                        AddOcclusion(worldColor);
                        ApplyOcclusion(ForegroundLegacyAmbientOcclusionApply, worldColor);
                    }
                    AddLegacySky();
                    // Clear/rebuild depth with the same LESS draws, rather than replaying EQUAL.
                    Add(Clear, [], Attachments(RenderLoadAction.Clear, drawColor));
                }
                Add(Terrain, inputs.ToImmutable(), Attachments(RenderLoadAction.Load, drawColor));
                if (shape.Props)
                    Add(Props, propInputs.ToImmutable(), Attachments(RenderLoadAction.Load, drawColor));
                if (shape.FollowOn)
                    Add(FollowOn, geometry, Attachments(RenderLoadAction.Load, drawColor));
                if (shape.AmbientOcclusion)
                {
                    // Both opaque passes of the foreground route end at the same depth, so one result serves them.
                    if (!shape.ForegroundReplay || shape.CompositeOwnsOpaque)
                        AddOcclusion(drawColor);
                    ApplyOcclusion(AmbientOcclusionApply, drawColor);
                }
                ImmutableArray<RenderPassInput> behind = [Input(Depth, RenderResourceState.ShaderRead)];
                if (mirrors)
                {
                    ImmutableArray<RenderPassOutput> written = [Levels(MirrorDepth, mirrorLevels), Levels(MirrorColor, mirrorLevels)];
                    ImmutableArray<RenderPassInput> reflected = [.. behind, new(MirrorDepth, mirrorLevels, RenderResourceState.ShaderRead),
                        new(MirrorColor, mirrorLevels, RenderResourceState.ShaderRead)];
                    Add(Mirror, [Input(drawColor, RenderResourceState.ShaderRead), .. behind],
                        shape.GroundMirror ? written.Add(Levels(MirrorMarks, new(0, 1))) : written);
                    // The kept world has the same wet ground at the same depth.
                    if (shape.GroundMirror)
                        Add(GroundMirror, [.. reflected, Input(MirrorMarks, RenderResourceState.ShaderRead)],
                            shape.ForegroundReplay && !shape.CompositeOwnsOpaque
                                ? [Output(drawColor, RenderResourceState.ColorAttachment, RenderLoadAction.Load),
                                   Output(worldColor, RenderResourceState.ColorAttachment, RenderLoadAction.Load)]
                                : [Output(drawColor, RenderResourceState.ColorAttachment, RenderLoadAction.Load)]);
                    if (shape.Mirror) behind = reflected;

                    RenderPassOutput Levels(RenderResourceId id, RenderSubresourceRange range) => new(id, range, RenderResourceState.UnorderedAccess,
                        RenderLoadAction.Discard, RenderStoreAction.Store, RenderWriteCoverage.Complete);
                }
                // The surface counts as opaque from here, so sky, clouds, fog and rain end at it.
                if (shape.Water)
                {
                    ImmutableArray<RenderPassInput> waterInputs = behind;
                    if (shape.LampShadows != ShadowPassKind.Disabled)
                        waterInputs = waterInputs.Add(Input(LampMaps, RenderResourceState.ShaderRead));
                    Add(Water, waterInputs,
                        [Output(drawColor, RenderResourceState.ColorAttachment, RenderLoadAction.Load)]);
                    Add(WaterDepth, [], [Output(Depth, RenderResourceState.DepthWrite, RenderLoadAction.Load)]);
                }
                // Outside of its proof the composite keeps the replayed world. It gets the finished water.
                if (shape.Water && shape.ForegroundReplay && !shape.CompositeOwnsOpaque)
                    Add(ForegroundWaterCopy, [Input(drawColor, RenderResourceState.ShaderRead), Input(Depth, RenderResourceState.ShaderRead)],
                        [Output(worldColor, RenderResourceState.ColorAttachment, RenderLoadAction.Load)]);
                // The only part of the replayed world that can show here. It ends at the finished depth, water included.
                if (shape.CompositeOwnsOpaque)
                    AddLegacySky();
                // Clouds and fog in front of the ground follow. They take light of their own and dim this one. Both opaque
                // passes of the foreground route end at the same depth, so one pass lights both images. The composite of cloud
                // layers lights the ground that it reads by itself, so only the kept image is left, if there is one.
                if (shape.Lightning)
                {
                    ImmutableArray<RenderPassOutput> images = shape.CompositeLightsGround ? [] :
                        [Output(drawColor, RenderResourceState.ColorAttachment, RenderLoadAction.Load)];
                    if (shape.ForegroundReplay && !shape.CompositeOwnsOpaque)
                        images = images.Add(Output(worldColor, RenderResourceState.ColorAttachment, RenderLoadAction.Load));
                    if (!images.IsEmpty)
                        Add(LightningGround, [Input(Depth, RenderResourceState.ShaderRead)], images);
                }
                // The flash lights the surface, and the air in front of it dims both. The composite integrates the air in front of
                // its own opaque color.
                if (shape.Haze && !(shape.ForegroundReplay && shape.CompositeOwnsOpaque))
                    AddHaze();
            }
        }
        // Opaque depth rejects hidden background fragments before atmosphere
        // integration. Sky only reads depth and never changes its coverage.
        if (shape.Sky && shape.SkyAfterOpaque && !shape.SkyReplacesColorClear && (!shape.Optical || shape.VolumeOptical))
            Add(Sky, [Input(Depth, RenderResourceState.DepthRead)],
                [Output(drawColor, RenderResourceState.ColorAttachment,
                    shape.SkyInitializesColor ? RenderLoadAction.Discard : RenderLoadAction.Load,
                    shape.SkyInitializesColor ? RenderWriteCoverage.Complete : RenderWriteCoverage.Partial)]);
        if (shape.TransparentPropsAfterSky)
            Add(TransparentProps, [Input(Depth, RenderResourceState.DepthRead)],
                [Output(drawColor, RenderResourceState.ColorAttachment, RenderLoadAction.Load)]);
        if (shape.Optical)
        {
            var blends = shape.ForegroundReplay || volumeOverSceneColor;
            Add(OpticalComposite, volumeOverSceneColor ? [Input(Depth, RenderResourceState.ShaderRead)] :
                    [Input(drawColor, RenderResourceState.ShaderRead), Input(Depth, RenderResourceState.ShaderRead)],
                [Output(worldColor, RenderResourceState.ColorAttachment,
                    blends ? RenderLoadAction.Load : RenderLoadAction.Discard,
                    blends ? RenderWriteCoverage.Partial : RenderWriteCoverage.Complete)]);
        }
        // The medium around a camera under water lies in front of everything else.
        if (shape.Underwater)
            Add(Underwater, [Input(Depth, RenderResourceState.ShaderRead)],
                [Output(SceneColor, RenderResourceState.ColorAttachment, RenderLoadAction.Load)]);
        if (shape.TemporalAntialiasing)
        {
            Add(TemporalResolve, [Input(SceneColor, RenderResourceState.ShaderRead), Input(Depth, RenderResourceState.ShaderRead),
                    Input(TemporalHistory, RenderResourceState.ShaderRead)],
                [Output(TemporalColor, RenderResourceState.ColorAttachment, RenderLoadAction.Discard, RenderWriteCoverage.Complete)]);
            Add(TemporalCopy, [Input(TemporalColor, RenderResourceState.CopySource)],
                [Output(SceneColor, RenderResourceState.CopyDestination, RenderLoadAction.Discard, RenderWriteCoverage.Complete)]);
        }
        // The march ends at the depth of the scene, and the sun reaches the smoke through the shadow maps.
        if (shape.Smoke)
        {
            var inputs = ImmutableArray.Create(Input(Depth, RenderResourceState.ShaderRead));
            if (near != ShadowPassKind.Disabled) inputs = inputs.Add(Input(NearMap, RenderResourceState.ShaderRead));
            if (far != ShadowPassKind.Disabled) inputs = inputs.Add(Input(FarMap, RenderResourceState.ShaderRead));
            Add(Smoke, inputs, [Output(SceneColor, RenderResourceState.ColorAttachment, RenderLoadAction.Load)]);
        }
        // Bolts shine through the finished scene, and only rain falls in front of them.
        if (shape.Lightning)
            Add(Lightning, [Input(Depth, RenderResourceState.ShaderRead)],
                [Output(SceneColor, RenderResourceState.ColorAttachment, RenderLoadAction.Load)]);
        // Parts end at the depth of the scene, and they bounce off it.
        if (shape.Particles)
            Add(Particles, [Input(Depth, RenderResourceState.ShaderRead)],
                [Output(SceneColor, RenderResourceState.ColorAttachment, RenderLoadAction.Load)]);
        // The jets read how far away the scene behind them is.
        if (shape.Plumes)
            Add(Plumes, [Input(Depth, RenderResourceState.ShaderRead)],
                [Output(SceneColor, RenderResourceState.ColorAttachment, RenderLoadAction.Load)]);
        // Drops over the sea blend over everything behind them, clouds included.
        if (shape.Spray)
            Add(Spray, [Input(Depth, RenderResourceState.DepthRead)],
                [Output(SceneColor, RenderResourceState.ColorAttachment, RenderLoadAction.Load)]);
        if (shape.Rain)
            Add(Rain, [Input(Depth, RenderResourceState.DepthRead)],
                [Output(SceneColor, RenderResourceState.ColorAttachment, RenderLoadAction.Load)]);
        ImmutableArray<RenderPassInput> image = [Input(SceneColor, RenderResourceState.ShaderRead)];
        if (shape.ImageExposure)
        {
            // A presented scene keeps its exposure and its glow. Only the output reads them again.
            if (!shape.PresentedScene)
                Add(ImageExposure, image, [Output(AdaptedExposure, RenderResourceState.UnorderedAccess, RenderLoadAction.Load)]);
            image = image.Add(Input(AdaptedExposure, RenderResourceState.ShaderRead));
        }
        if (shape.ImageGlow)
        {
            var levels = new RenderSubresourceRange(0, glowLevels);
            if (!shape.PresentedScene)
                Add(ImageGlow, image, [new(SpreadLight, levels, RenderResourceState.ColorAttachment, RenderLoadAction.Discard,
                    RenderStoreAction.Store, RenderWriteCoverage.Complete)]);
            image = image.Add(new(SpreadLight, levels, RenderResourceState.ShaderRead));
        }
        if (shape.SceneColor)
            Add(SceneOutput, image,
                [Output(Color, RenderResourceState.ColorAttachment, RenderLoadAction.Discard, RenderWriteCoverage.Complete)]);
        // The finished image in the size of the window. Nothing of the scene follows.
        if (shape.UserInterface)
            Add(UserInterface, [], [Output(Color, RenderResourceState.ColorAttachment, RenderLoadAction.Load)]);
        if (shape.Readback)
        {
            // One logical packed color/depth footprint, excluding the unread native row/plane padding.
            resources.Add(Import(PackedReadback, RenderResourceFormat.Buffer, new(RenderExtentClass.Buffer, (int)readbackBytes, 1),
                RenderResourceUsage.CopyDestination | RenderResourceUsage.Readback,
                RenderResourceState.CopyDestination, initialized: false));
            Add(Copy, [Input(Color, RenderResourceState.CopySource), Input(Depth, RenderResourceState.CopySource)],
                [Output(PackedReadback, RenderResourceState.CopyDestination, RenderLoadAction.Discard,
                    RenderWriteCoverage.Complete)]);
        }
        if (shape.Present)
            Add(Present, [Input(Color, RenderResourceState.Present)], []);
        if (shape.Readback)
            Add(Readback, [Input(PackedReadback, RenderResourceState.Readback)], []);
        return RenderPlanValidator.TryValidate(new(resources.ToImmutable(), passes.ToImmutable()),
            shape.ImageExposure || mirrors ? RenderPlanCapabilities.UnorderedAccess : RenderPlanCapabilities.None, out plan, out _);

        void Add(RenderPassId id, ImmutableArray<RenderPassInput> inputs, ImmutableArray<RenderPassOutput> outputs)
        {
            passes.Add(new(id, previous == default ? [] : [previous], inputs, outputs));
            previous = id;
        }

        // Every opaque surface is drawn and nothing in front of the air is.
        void AddHaze() => Add(SkyHaze, [Input(Depth, RenderResourceState.ShaderRead)],
            [Output(SceneColor, RenderResourceState.ColorAttachment, RenderLoadAction.Load)]);

        void AddLegacySky() => Add(ForegroundLegacySky, [Input(Depth, RenderResourceState.DepthRead)],
            [Output(worldColor, RenderResourceState.ColorAttachment, RenderLoadAction.Load)]);

        // Light between near surfaces takes the same place. It also reads the color and the shadow maps.
        void AddOcclusion(RenderResourceId color)
        {
            var inputs = ImmutableArray.CreateBuilder<RenderPassInput>(4);
            inputs.Add(Input(Depth, RenderResourceState.ShaderRead));
            if (nearLight)
            {
                inputs.Add(Input(color, RenderResourceState.ShaderRead));
                if (near != ShadowPassKind.Disabled) inputs.Add(Input(NearMap, RenderResourceState.ShaderRead));
                if (far != ShadowPassKind.Disabled) inputs.Add(Input(FarMap, RenderResourceState.ShaderRead));
            }
            Add(AmbientOcclusion, inputs.ToImmutable(), [Output(Occlusion, RenderResourceState.ColorAttachment, RenderLoadAction.Discard, RenderWriteCoverage.Complete)]);
        }

        void ApplyOcclusion(RenderPassId id, RenderResourceId color) =>
            Add(id, [Input(Occlusion, RenderResourceState.ShaderRead), Input(Depth, RenderResourceState.ShaderRead)],
                [Output(color, RenderResourceState.ColorAttachment, RenderLoadAction.Load)]);


        void Shadow(RenderPassId id, RenderResourceId resource, ShadowPassKind kind)
        {
            if (kind == ShadowPassKind.Disabled)
                return;
            resources.Add(Import(resource, RenderResourceFormat.Depth32Float, new(RenderExtentClass.FixedTexture, 1024, 1024),
                RenderResourceUsage.DepthAttachment | RenderResourceUsage.ShaderRead,
                RenderResourceState.ShaderRead, initialized: kind == ShadowPassKind.Cached));
            if (kind == ShadowPassKind.Draw)
                Add(id, geometry.AddRange(shadowMaps), [Output(resource, RenderResourceState.DepthWrite, RenderLoadAction.Clear)]);
        }
    }

    private static bool IsMaterialTextureFormat(RenderResourceFormat format) => format is RenderResourceFormat.Rgba8Unorm or
        RenderResourceFormat.Rgba8UnormSrgb or RenderResourceFormat.Bc1Unorm or RenderResourceFormat.Bc1UnormSrgb;

    private static RenderResourceDescriptor Import(RenderResourceId id, RenderResourceFormat format, RenderExtent extent,
        RenderResourceUsage usage, RenderResourceState state, bool initialized, int mipLevels = 1) =>
        new(id, new(id.Slot), RenderResourceOrigin.Imported, format, extent, mipLevels, 1, usage, RenderResourceAdmission.Required,
            [new(new(0, mipLevels), state, initialized)]);

    private static RenderPassInput Input(RenderResourceId id, RenderResourceState state) => new(id, Whole, state);

    private static RenderPassOutput Output(RenderResourceId id, RenderResourceState state, RenderLoadAction load,
        RenderWriteCoverage coverage = RenderWriteCoverage.Partial) =>
        new(id, Whole, state, load, RenderStoreAction.Store, coverage);

    private static ImmutableArray<RenderPassOutput> Attachments(RenderLoadAction load, RenderResourceId color) =>
        [Output(color, RenderResourceState.ColorAttachment, load), Output(Depth, RenderResourceState.DepthWrite, load)];
}
