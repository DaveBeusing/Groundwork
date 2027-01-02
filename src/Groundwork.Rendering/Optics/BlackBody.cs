using System.Numerics;

namespace Groundwork.Rendering;

/// <summary>Color and brightness of matter that glows because it is hot. Materials, engine plumes and volumes use the same table.</summary>
/// <remarks>The radiation of a black body is weighted with the color functions of the eye. Soot, lava and hot metal come close to
/// it. A glow below about 1900 K is redder than the color space of the display. It keeps its brightness and gets the nearest color.</remarks>
public static class BlackBody
{
    public const float MinimumKelvin = 500, MaximumKelvin = 12_000;
    /// <summary>The temperature of a soot flame. <see cref="Glow"/> has the chosen brightness there.</summary>
    public const float ReferenceKelvin = 2000;
    internal const int Entries = 128;
    private const float Coldest = 1 / MinimumKelvin, Hottest = 1 / MaximumKelvin;

    // Linear color with a luminance of one, then the logarithm of the luminance in cd/m2. Evenly spaced in one over the temperature,
    // where the logarithm is almost a straight line.
    private static readonly Vector4[] s_table = CreateTable();
    private static readonly float s_reference = Read(ReferenceKelvin).W;

    internal static ReadOnlySpan<Vector4> Table => s_table;
    /// <summary>Logarithm of the luminance at <see cref="ReferenceKelvin"/>.</summary>
    internal static float Reference => s_reference;

    /// <summary>Linear color of the glow with a luminance of one.</summary>
    /// <param name="kelvin">Limited to <see cref="MinimumKelvin"/> and <see cref="MaximumKelvin"/>.</param>
    public static Vector3 Color(float kelvin)
    {
        var entry = Read(kelvin);
        return new(entry.X, entry.Y, entry.Z);
    }

    /// <summary>Luminance in candela per square metre. It grows by about ten powers of ten from dark red to white.</summary>
    public static float Luminance(float kelvin) => MathF.Exp(Read(kelvin).W);

    /// <summary>Linear radiance for a scene, such as the emissive color of a hot material.</summary>
    /// <param name="brightness">Luminance at <see cref="ReferenceKelvin"/> in units of the scene. The real steps are large:
    /// 1000 K gives a 170,000th of it and 3000 K 65 times as much.</param>
    public static Vector3 Glow(float kelvin, float brightness)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(brightness);
        if (!float.IsFinite(brightness))
            throw new ArgumentOutOfRangeException(nameof(brightness));
        return Glow(kelvin) * brightness;
    }

    internal static Vector3 Glow(float kelvin)
    {
        var entry = Read(kelvin);
        return new Vector3(entry.X, entry.Y, entry.Z) * MathF.Exp(entry.W - s_reference);
    }

    internal static Vector4 Read(float kelvin)
    {
        if (float.IsNaN(kelvin))
            throw new ArgumentOutOfRangeException(nameof(kelvin));
        var place = (1 / Math.Clamp(kelvin, MinimumKelvin, MaximumKelvin) - Hottest) * ((Entries - 1) / (Coldest - Hottest));
        var index = Math.Clamp((int)place, 0, Entries - 2);
        return Vector4.Lerp(s_table[index], s_table[index + 1], place - index);
    }

    private static Vector4[] CreateTable()
    {
        var table = new Vector4[Entries];
        for (var index = 0; index < Entries; index++)
            table[index] = Integrate(1 / (Hottest + (double)(Coldest - Hottest) * index / (Entries - 1)));
        return table;
    }

    internal static Vector4 Integrate(double kelvin)
    {
        const double first = 1.191042972e-16, second = 1.438776877e-2, lumensPerWatt = 683, step = 1e-8;
        double x = 0, y = 0, z = 0;
        for (var index = 0; index < Eye.Length / 3; index++)
        {
            var wavelength = 380e-9 + index * step;
            var radiance = first / Math.Pow(wavelength, 5) / (Math.Exp(second / (wavelength * kelvin)) - 1) * step;
            x += radiance * Eye[3 * index];
            y += radiance * Eye[3 * index + 1];
            z += radiance * Eye[3 * index + 2];
        }
        var red = Math.Max(0, (3.2404542 * x - 1.5371385 * y - 0.4985314 * z) / y);
        var green = Math.Max(0, (-0.9692660 * x + 1.8760108 * y + 0.0415560 * z) / y);
        var blue = Math.Max(0, (0.0556434 * x - 0.2040259 * y + 1.0572252 * z) / y);
        var luminance = 0.2126729 * red + 0.7151522 * green + 0.0721750 * blue;
        return new((float)(red / luminance), (float)(green / luminance), (float)(blue / luminance), (float)Math.Log(lumensPerWatt * y));
    }

    // CIE 1931 color functions of the eye, every 10 nm from 380 to 830 nm.
    private static ReadOnlySpan<float> Eye =>
    [
        .001368f, 3.9e-05f, .00645f, .004243f, .00012f, .02005f, .01431f, .000396f, .06785f,
        .04351f, .00121f, .2074f, .13438f, .004f, .6456f, .2839f, .0116f, 1.3856f,
        .34828f, .023f, 1.74706f, .3362f, .038f, 1.77211f, .2908f, .06f, 1.6692f,
        .19536f, .09098f, 1.28764f, .09564f, .13902f, .81295f, .03201f, .20802f, .46518f,
        .0049f, .323f, .272f, .0093f, .503f, .1582f, .06327f, .71f, .07825f,
        .1655f, .862f, .04216f, .2904f, .954f, .0203f, .43345f, .99495f, .00875f,
        .5945f, .995f, .0039f, .7621f, .952f, .0021f, .9163f, .87f, .00165f,
        1.0263f, .757f, .0011f, 1.0622f, .631f, .0008f, 1.0026f, .503f, .00034f,
        .85445f, .381f, .00019f, .6424f, .265f, 5e-05f, .4479f, .175f, 2e-05f,
        .2835f, .107f, 0, .1649f, .061f, 0, .0874f, .032f, 0,
        .04677f, .017f, 0, .0227f, .00821f, 0, .0113592f, .004102f, 0,
        .00579035f, .002091f, 0, .00289933f, .001047f, 0, .00143997f, .00052f, 0,
        .000690079f, .0002492f, 0, .000332301f, .00012f, 0, .000166151f, 6e-05f, 0,
        8.30753e-05f, 3e-05f, 0, 4.15099e-05f, 1.499e-05f, 0, 2.06738e-05f, 7.4657e-06f, 0,
        1.0254e-05f, 3.7029e-06f, 0, 5.08587e-06f, 1.8366e-06f, 0, 2.52253e-06f, 9.1093e-07f, 0,
        1.25114e-06f, 4.5181e-07f, 0,
    ];
}
