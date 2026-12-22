using System.Numerics;

namespace InstantPose.Game;

/// <summary>
/// A named light fixture (contact-reach-hints-fixtures-map L1, §4 and §7): field values over a light of the shape, made at the camera as a shape
/// is. <paramref name="Kelvin"/> is the colour's temperature (null: the shape's neutral white), <paramref name="Range"/> its range in metres (0:
/// the shape's; a flat light's beam depth), <paramref name="Skew"/> and <paramref name="Scale"/> a flat light's. The falloff factor is the shape's. <paramref name="Intensity"/> is the starting intensity for a
/// subject about <see cref="LightFixtures.SpawnDistance"/> from the camera: a quarter of the white 20 at 2 m that saturates (vault, Environment
/// Time Weather and Lights), by the falloff type's curve; a light made at the camera starts at it for the subject's real distance
/// (<see cref="StartAt"/>). The short-range <paramref name="Practical"/>s are set for a subject beside them instead, wherever they are made. Every
/// value is a starting point, tuned in game later.
/// </summary>
internal sealed record LightFixture(string Name, string Help, uint Shape, uint Flags, float? Kelvin, float Intensity, uint FalloffType, float SpotAngle,
    float AngularFalloff, float Range, Vector2 Skew, Vector2 Scale, bool Practical = false)
{
    /// <summary>
    /// The starting intensity for a subject <paramref name="distance"/> from the light: <see cref="Intensity"/> moved along the falloff type's
    /// curve from <see cref="LightFixtures.SpawnDistance"/> (d^(n+1), the distance held to <see cref="LightFixtures.Held"/>), so the subject
    /// reads as bright as at the spawn distance. A practical's intensity as it is.
    /// </summary>
    public float StartAt(float distance) => Practical || FalloffType > LightFixtures.Cubic
        ? Intensity
        : Intensity * MathF.Pow(LightFixtures.Held(distance) / LightFixtures.SpawnDistance, FalloffType + 1f);

    /// <summary>The values a new light of the fixture gets at the origin, unturned: the shape's new values (<see cref="LightDefaults"/>) with the fixture's.</summary>
    public LightValues Values()
    {
        var made = LightDefaults.For(Shape) ?? throw new InvalidOperationException($"The fixture {Name} has shape {Shape}, which isn't made.");
        return made with
        {
            LightFlags = Flags,
            Color = Kelvin is { } kelvin ? LightKelvin.Color(kelvin, LightKelvin.Luminance(made.Color)) : made.Color,
            Intensity = Intensity,
            FalloffType = FalloffType,
            SpotLightAngleDegrees = SpotAngle,
            AngularFalloffDegrees = AngularFalloff,
            Range = Range > 0 ? Range : made.Range,
            FlatLightSkewAngleDegrees = Skew,
            Scale = Scale,
        };
    }

    /// <summary>
    /// Whether the light is still this fixture: its shape, switches and falloff type, and of the fields its shape shows the spot angle, the
    /// angular falloff, the skew and the scale, each as the fixture has it. The colour, intensity and range are left out: they are tuned by
    /// hand and the fixture only starts them. So an edit of one of those fields shows the light as Custom; the others don't.
    /// </summary>
    public bool Matches(LightValues light)
    {
        if (light.LightShape != Shape || light.LightFlags != Flags || light.FalloffType != FalloffType)
            return false;
        var shown = LightDefaults.Shown(Shape);
        var fixture = Values();
        return (!Has(shown, LightFields.SpotLightAngleDegrees) || Near(light.SpotLightAngleDegrees, fixture.SpotLightAngleDegrees))
            && (!Has(shown, LightFields.AngularFalloffDegrees) || Near(light.AngularFalloffDegrees, fixture.AngularFalloffDegrees))
            && (!Has(shown, LightFields.FlatLightSkewAngleDegrees) || Near(light.FlatLightSkewAngleDegrees.X, fixture.FlatLightSkewAngleDegrees.X)
                && Near(light.FlatLightSkewAngleDegrees.Y, fixture.FlatLightSkewAngleDegrees.Y))
            && (!Has(shown, LightFields.Scale) || Near(light.Scale.X, fixture.Scale.X) && Near(light.Scale.Y, fixture.Scale.Y));
    }

    private static bool Has(LightFields fields, LightFields field) => (fields & field) != 0;

    private static bool Near(float a, float b) => MathF.Abs(a - b) <= 1e-4f;
}

/// <summary>
/// The fixture catalog: the studio fixtures (softbox, strip softbox, tube, beauty dish, hard spot, ring light, window) and the practicals (lamp,
/// bare bulb, candle), in the Add light menu's order, and the maths of the Light tab's Fixture, Colour temperature and Falloff rows. No game
/// access: the offline tests compile this file.
/// </summary>
internal static class LightFixtures
{
    /// <summary>The fixture's name a light shows once one of its fixture fields was changed by hand (or when it has none).</summary>
    public const string Custom = "Custom";

    /// <summary>How far from the camera the starting intensities expect the subject, in metres.</summary>
    public const float SpawnDistance = 2f;

    /// <summary>The subject distances a starting intensity is set for, in metres: a camera inside the face, or one across the zone, is held to these.</summary>
    public const float NearestSubject = 0.3f, FarthestSubject = 10f;

    /// <summary>The distance held to <see cref="NearestSubject"/> to <see cref="FarthestSubject"/>; <see cref="SpawnDistance"/> for one that isn't finite.</summary>
    public static float Held(float distance) => float.IsFinite(distance) ? Math.Clamp(distance, NearestSubject, FarthestSubject) : SpawnDistance;

    /// <summary><c>Render.LightFlags</c> as the lighting setups use them: reflections only, or reflections with dynamic and character shadows.</summary>
    public const uint NoShadows = LightDefaults.SpecularHighlights, Shadows = LightDefaults.SpecularHighlights | 2 | 4;

    public const uint Linear = 0, Quadratic = 1, Cubic = 2;

    private const uint Flat = (uint)LightShapeId.FlatLight, Spot = (uint)LightShapeId.SpotLight, Point = (uint)LightShapeId.PointLight;

    // A normal key at the spawn distance on the quadratic curve (vault: a quarter of colour 20, intensity 1 at 2 m).
    private const float Key = 0.25f;

    /// <summary>The starting intensity for a light on the falloff type's curve that reads as <paramref name="level"/> of a normal key at <paramref name="distance"/>.</summary>
    public static float KeyAt(uint falloffType, float distance, float level = 1f) =>
        Key * level * MathF.Pow(distance / SpawnDistance, 2) * MathF.Pow(distance, (float)falloffType - 1);

    public static readonly IReadOnlyList<LightFixture> All =
    [
        new("Softbox", "A large, soft square of light that casts gentle shadows.", Flat, Shadows, null, KeyAt(Quadratic, SpawnDistance), Quadratic, 45f, 30f, 0f,
            Vector2.Zero, new Vector2(1.2f, 1.2f)),
        new("Strip softbox", "A tall, narrow soft light, often used as a rim.", Flat, NoShadows, null, KeyAt(Quadratic, SpawnDistance), Quadratic, 45f, 20f, 0f,
            Vector2.Zero, new Vector2(0.3f, 1.6f)),
        new("Tube light", "A thin daylight tube with a crisp edge.", Flat, NoShadows, 5600f, KeyAt(Quadratic, SpawnDistance), Quadratic, 45f, 10f, 0f,
            Vector2.Zero, new Vector2(0.15f, 1.2f)),
        new("Beauty dish", "A round light, crisper than a softbox, for faces.", Spot, Shadows, null, KeyAt(Quadratic, SpawnDistance), Quadratic, 50f, 18f, 0f,
            Vector2.Zero, Vector2.One),
        new("Hard spot", "A narrow beam with a sharp edge and hard shadows.", Spot, Shadows, null, KeyAt(Quadratic, SpawnDistance), Quadratic, 25f, 2f, 0f,
            Vector2.Zero, Vector2.One),
        new("Ring light", "A wide, soft light from the camera that fills in shadows.", Spot, NoShadows, null, KeyAt(Quadratic, SpawnDistance), Quadratic, 90f, 30f, 0f,
            Vector2.Zero, Vector2.One),
        // Range is a flat light's beam depth (S0 probe 4): an explicit 5 m, past the subject at the spawn distance.
        new("Window", "Daylight through a window, slanting down like the sun.", Flat, Shadows, null, KeyAt(Linear, SpawnDistance), Linear, 45f, 5f, 5f,
            new Vector2(0.35f, 0f), new Vector2(1f, 1.4f)),
        new("Practical lamp", "A warm table lamp that lights only what's close to it.", Point, NoShadows, 2700f, KeyAt(Cubic, 0.7f, 0.5f), Cubic, 45f, 0.5f, 1f,
            Vector2.Zero, Vector2.One, Practical: true),
        new("Bare bulb", "An unshaded bulb that lights all around.", Point, NoShadows, null, KeyAt(Quadratic, SpawnDistance), Quadratic, 45f, 0.5f, 0f,
            Vector2.Zero, Vector2.One),
        new("Candle", "A small, very warm flame that fades quickly.", Point, NoShadows, 1900f, KeyAt(Cubic, 0.4f, 0.25f), Cubic, 45f, 0.5f, 0.6f,
            Vector2.Zero, Vector2.One, Practical: true),
    ];

    /// <summary>The fixture of the name (case ignored), or null.</summary>
    public static LightFixture? Find(string? name) =>
        name == null ? null : All.FirstOrDefault(fixture => string.Equals(fixture.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>The name a light shows: its fixture's while the light still matches it (<see cref="LightFixture.Matches"/>), else <see cref="Custom"/>.</summary>
    public static string Shown(string? fixture, LightValues light) => Find(fixture) is { } found && found.Matches(light) ? found.Name : Custom;

    /// <summary>The fixture's name to keep in a record: the light's fixture while it still matches, else null.</summary>
    public static string? Kept(string? fixture, LightValues light) => Find(fixture) is { } found && found.Matches(light) ? found.Name : null;

    /// <summary>
    /// The intensity that keeps a subject <paramref name="distance"/> from the light as bright when its falloff type goes from
    /// <paramref name="from"/> to <paramref name="to"/>: brightness goes as d^-(n+1) for type n, equal at 1 m (S0 probe 3), so it is multiplied by
    /// d^(to - from). Unchanged for a distance that isn't finite and above 0, or a type past cubic.
    /// </summary>
    public static float KeepLevel(float intensity, uint from, uint to, float distance) =>
        from > Cubic || to > Cubic || !(distance > 0) || !float.IsFinite(distance) ? intensity : intensity * MathF.Pow(distance, (float)to - from);
}

/// <summary>
/// Colour temperature for the light editor: Tanner Helland's fit of the black-body colour (2012, "How to Convert Temperature (K) to RGB"),
/// its sRGB output decoded to linear, as the light's HDR colour is. A temperature sets the colour's hue and keeps its luminance (Rec. 709
/// weights), so the light stays as bright; the temperature a colour shows is found back from its blue-to-red ratio, which rises steadily with the
/// temperature over the slider's range. No game access: the offline tests compile this file.
/// </summary>
internal static class LightKelvin
{
    public const float Min = 1900f, Max = 10000f;

    /// <summary>The colour at the temperature (held to <see cref="Min"/> to <see cref="Max"/>) with the luminance given.</summary>
    public static Vector3 Color(float kelvin, float luminance)
    {
        var rgb = Linear(kelvin);
        return rgb * (luminance / Luminance(rgb));
    }

    /// <summary>The colour turned to the temperature, its luminance kept.</summary>
    public static Vector3 Retint(Vector3 color, float kelvin) => Color(kelvin, Luminance(color));

    /// <summary>The Rec. 709 luminance of a linear colour.</summary>
    public static float Luminance(Vector3 color) => 0.2126f * color.X + 0.7152f * color.Y + 0.0722f * color.Z;

    /// <summary>The temperature whose hue is nearest the colour's, held to the slider's range; null for a colour with no red or blue, or one that isn't finite.</summary>
    public static float? Of(Vector3 color)
    {
        if (!float.IsFinite(color.X) || !float.IsFinite(color.Z) || color.X <= 0 && color.Z <= 0)
            return null;
        if (color.X <= 0)
            return Max;
        var ratio = MathF.Max(0, color.Z) / color.X;
        if (ratio <= Ratio(Min))
            return Min;
        if (ratio >= Ratio(Max))
            return Max;
        float low = Min, high = Max;
        for (var step = 0; step < 40; step++)
        {
            var middle = (low + high) / 2;
            if (Ratio(middle) < ratio)
                low = middle;
            else
                high = middle;
        }
        return (low + high) / 2;
    }

    private static float Ratio(float kelvin)
    {
        var rgb = Linear(kelvin);
        return rgb.Z / rgb.X;
    }

    /// <summary>The fit's colour at the temperature, linear, each channel 0 to 1.</summary>
    private static Vector3 Linear(float kelvin)
    {
        var t = Math.Clamp(kelvin, Min, Max) / 100f;
        var r = t <= 66 ? 255f : 329.698727446f * MathF.Pow(t - 60, -0.1332047592f);
        var g = t <= 66 ? 99.4708025861f * MathF.Log(t) - 161.1195681661f : 288.1221695283f * MathF.Pow(t - 60, -0.0755148492f);
        var b = t >= 66 ? 255f : t <= 19 ? 0f : 138.5177312231f * MathF.Log(t - 10) - 305.0447927307f;
        return new Vector3(Decode(r), Decode(g), Decode(b));
    }

    /// <summary>An sRGB channel (0 to 255, held) as linear.</summary>
    private static float Decode(float channel)
    {
        var c = Math.Clamp(channel, 0, 255) / 255f;
        return c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    }
}
