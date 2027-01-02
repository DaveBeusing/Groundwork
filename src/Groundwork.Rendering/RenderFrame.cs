using System.Collections.Immutable;
using System.Numerics;
using Groundwork.Rendering.Materials;

namespace Groundwork.Rendering;

/// <summary>Optional terrain fog in linear RGB and positive camera-forward depth in metres.</summary>
public readonly record struct RenderFog(Vector3 Color, float StartDepthMeters, float EndDepthMeters, float MaxOpacity)
{
    private const float MinimumDepthSpan = 1.17549435E-38f;

    internal bool IsValid => RenderFrame.IsColor(new Vector4(Color, MaxOpacity)) &&
        StartDepthMeters >= 0 && float.IsFinite(EndDepthMeters) &&
        EndDepthMeters - StartDepthMeters >= MinimumDepthSpan;
}

/// <summary>One optional unit cube in a right-handed, row-vector scene.</summary>
public readonly record struct RenderScene(
    Matrix4x4 World,
    Vector4 Tint,
    Matrix4x4 View,
    float VerticalFieldOfView,
    float NearPlane,
    float FarPlane)
{
    /// <summary>Null preserves the original vertex color and tint path.</summary>
    public RenderFog? Fog { get; init; }

    /// <summary>Optional world-space sunlight for terrain with packed normals.</summary>
    public RenderSunlight? Sunlight { get; init; }

    /// <summary>Opt-in opaque material for identity-world terrain with packed normals.
    /// The untextured path uses the descriptor's scalar and color inputs.
    /// </summary>
    public PbrMaterialDescriptor? TerrainMaterial { get; init; }

    /// <summary>Canonical origin for near-terrain shadows. Null selects unshadowed lighting.</summary>
    public RenderShadowOrigin? ShadowOrigin { get; init; }

    /// <summary>Lights the sides of untextured props by their direction to the sun. Needs <see cref="Sunlight"/>.</summary>
    public bool PropSunlight { get; init; }

    /// <summary>Optional share of the light that the ground gives back, as linear RGB from 0 to 1. Untextured props then get light
    /// from the sky above and the ground below. Needs <see cref="PropSunlight"/>. The opacity of the vertex color of an opaque
    /// prop marks leaves: 255 is wood or stone, 0 a leaf that lets sunlight through.</summary>
    public Vector3? PropGroundReflectance { get; init; }

    /// <summary>Adds the props that cast shadows to the terrain shadow maps. Needs <see cref="ShadowOrigin"/>.</summary>
    public bool PropShadows { get; init; }

    /// <summary>Lets opaque props without a material receive the shadows of the terrain shadow maps, from terrain and from
    /// props that cast. Needs <see cref="PropSunlight"/> and <see cref="ShadowOrigin"/>.</summary>
    public bool PropReceiveShadows { get; init; }

    /// <summary>Shows the textures that props name. Needs <see cref="PropSunlight"/> and a device with ground textures.</summary>
    internal bool PropSurfaces { get; init; }

    /// <summary>Adds procedural fine structure to sunlit terrain without a material. Holds the canonical position of the
    /// local origin modulo <see cref="TerrainGrainPeriod"/>, so the pattern stays in place when the origin moves.</summary>
    internal Vector3? TerrainGrainOffset { get; init; }

    /// <summary>Adds beds, cracks and veins to the grain.</summary>
    internal bool TerrainRock { get; init; }

    /// <summary>Reads the opacity of the vertex colors as kinds of ground and shows their textures instead of the grain.
    /// Needs <see cref="TerrainGrainOffset"/> and a device with ground textures.</summary>
    internal bool GroundTextures { get; init; }

    /// <summary>Adds ribs, ledges and broken faces to steep ground with grain or textures. Holds the whole canonical position of the local
    /// origin and the radius of the ground in metres.</summary>
    internal Vector4? TerrainCliffs { get; init; }

    /// <summary>The grain repeats after this distance in metres along each canonical axis.</summary>
    internal const int TerrainGrainPeriod = 256;

    /// <summary>Disables orbital horizon rejection for this frame when current-world proof is unavailable.
    /// This can only retain more geometry; it cannot enable a region's horizon capability.</summary>
    public bool SuppressOrbitalHorizon { get; init; }

    /// <summary>Optional rain around the camera. Only the scene color output draws it.</summary>
    public RenderRain? Rain { get; init; }

    /// <summary>Optional flashes of a storm. Only the scene color output draws them.</summary>
    public RenderLightning? Lightning { get; init; }

    /// <summary>Optional dust, sparks and chips. Only the scene color output draws them.</summary>
    public RenderParticles? Particles { get; init; }

    /// <summary>Optional jets behind engines. Only the scene color output draws them.</summary>
    public RenderPlumes? Plumes { get; init; }

    /// <summary>Optional sea around the planet. Only the scene color output draws it.</summary>
    public RenderWater? Water { get; init; }

    /// <summary>Optional darkening of corners, gaps and contact lines. Only the scene color output draws it.</summary>
    public RenderAmbientOcclusion? AmbientOcclusion { get; init; }

    /// <summary>Optional light between near surfaces. It takes the place of <see cref="AmbientOcclusion"/>. Only the scene color
    /// output draws it.</summary>
    public RenderNearLight? NearLight { get; init; }

    /// <summary>Optional clouds of smoke. Only the scene color output draws them.</summary>
    public RenderSmokes? Smokes { get; init; }

    /// <summary>Optional shade of the cloud layers of the sky on terrain and props.</summary>
    public RenderCloudShadows? CloudShadows { get; init; }

    /// <summary>Optional wind in the props that have weights for it.</summary>
    public RenderWind? PropWind { get; init; }

    /// <summary>The image shows at most this many lamps. Of more, the weakest for the camera stay dark.</summary>
    public const int MaximumVisibleLamps = RenderLampGrid.MaximumLamps;

    /// <summary>At most this many lamps cast a shadow in one image.</summary>
    public const int MaximumLampShadows = RenderLampShadow.Lamps;

    /// <summary>A scene holds at most this many lamps, seen or not.</summary>
    public const int MaximumLamps = RenderLampGrid.MaximumInputs;

    /// <summary>Lights in an identity-world scene. They are values of this frame: a host that changes one passes a new array.
    /// Empty keeps the picture without lamps.</summary>
    public ImmutableArray<RenderLamp> Lamps { get; init; }

    /// <summary>Optional light of a planet on props with a material, and on others with <see cref="PropSunlight"/>.</summary>
    public RenderPlanetLight? PlanetLight { get; init; }

    internal PropPoint? PropOrigin { get; init; }
    internal PropPoint PropEye { get; init; }

    internal bool IsValid => (TerrainMaterial is null || World.IsIdentity) &&
        (ShadowOrigin is null || (ShadowOrigin.Value.IsValid && Sunlight.HasValue && World.IsIdentity &&
        Sunlight.Value.EyeRangeMeters == 0 && VerticalFieldOfView is >= 0.01f and <= 3.13f)) && (World.IsIdentity || Sunlight is not { EyeRangeMeters: > 0 }) && (Sunlight is null || Sunlight.Value.IsValid) && (Fog is null || Fog.Value.IsValid) && (Rain is null || Rain.Value.IsValid) && (CloudShadows is null || CloudShadows.Value.IsValid) && (Water is null || Water.Value.IsValid) && (PropGroundReflectance is not { } reflectance || RenderFrame.IsColor(new(reflectance, 1))) && (PropWind is null || PropWind.Value.IsValid) && HasValidLamps() && (PlanetLight is null || PlanetLight.Value.IsValid) && IsAffine(World) && IsRigid(View) && RenderFrame.IsColor(Tint) &&
        VerticalFieldOfView > 0 && VerticalFieldOfView < MathF.PI &&
        NearPlane > 0 && FarPlane > NearPlane && float.IsFinite(FarPlane) && HasFiniteProjection() &&
        (AmbientOcclusion is null || AmbientOcclusion.Value.IsValid) && (NearLight is null || NearLight.Value.IsValid);

    private bool HasValidLamps()
    {
        if (Lamps.IsDefaultOrEmpty)
            return true;
        if (!World.IsIdentity || Lamps.Length > MaximumLamps)
            return false;
        foreach (ref readonly var lamp in Lamps.AsSpan())
            if (!lamp.IsValid)
                return false;
        return true;
    }

    private bool HasFiniteProjection()
    {
        // Check the intrinsic coefficients independently of the output's aspect ratio.
        var projection = Matrix4x4.CreatePerspectiveFieldOfView(VerticalFieldOfView, 1, NearPlane, FarPlane);
        return float.IsFinite(projection.M11) && float.IsFinite(projection.M22) &&
            float.IsFinite(projection.M33) && float.IsFinite(projection.M43);
    }

    private static bool IsAffine(in Matrix4x4 value) =>
        value.M14 == 0 && value.M24 == 0 && value.M34 == 0 && value.M44 == 1 &&
        IsFinite(value.M11, value.M12, value.M13) && IsFinite(value.M21, value.M22, value.M23) &&
        IsFinite(value.M31, value.M32, value.M33) && IsFinite(value.M41, value.M42, value.M43);

    private static bool IsFinite(float x, float y, float z) =>
        float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z);

    private static bool IsRigid(in Matrix4x4 value)
    {
        if (!IsAffine(value))
        {
            return false;
        }

        var x = new Vector3(value.M11, value.M12, value.M13);
        var y = new Vector3(value.M21, value.M22, value.M23);
        var z = new Vector3(value.M31, value.M32, value.M33);
        return Near(x.LengthSquared(), 1) && Near(y.LengthSquared(), 1) && Near(z.LengthSquared(), 1) &&
            Near(Vector3.Dot(x, y), 0) && Near(Vector3.Dot(y, z), 0) && Near(Vector3.Dot(z, x), 0) &&
            Near(Vector3.Dot(Vector3.Cross(x, y), z), 1);
    }

    // Allow ordinary floating-point error from System.Numerics camera construction.
    private static bool Near(float value, float expected) => MathF.Abs(value - expected) <= 0.0001f;
}

/// <summary>Fixed-size frame data. Its optional material descriptor is immutable.</summary>
public readonly record struct RenderFrame(ulong Sequence, Vector4 ClearColor, RenderScene? Scene = null)
{
    /// <summary>Optional sky, including for frames that hold terrain publication.</summary>
    public RenderSky? Sky { get; init; }

    /// <summary>Optional last steps before the display. Only the scene color output runs them.</summary>
    public RenderImage? Image { get; init; }

    /// <summary>Optional 64-hex digest of the host capture sidecar. Diagnostic correlation only;
    /// this is not proof authority and does not change validation or rendering.</summary>
    public string? OrbitalCaptureBinding { get; init; }

    /// <summary>Checks frame values independently of admission and sequence history.</summary>
    public bool IsValid => Sequence != 0 && IsColor(ClearColor) && (Sky is null || Sky.Value.IsValid) && (Image is null || Image.Value.IsValid) && (Scene is null || Scene.Value.IsValid);

    internal static bool IsColor(Vector4 value) =>
        value.X is >= 0 and <= 1 && value.Y is >= 0 and <= 1 &&
        value.Z is >= 0 and <= 1 && value.W is >= 0 and <= 1;
}
