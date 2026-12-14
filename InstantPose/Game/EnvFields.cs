using System.Numerics;

namespace InstantPose.Game;

/// <summary>How an environment field is edited: a slider, an angle (stored in radians, its range and slider in degrees), an RGB or RGBA colour, or a texture by id.</summary>
internal enum EnvFieldKind
{
    Float,
    Angle,
    Color3,
    Color4,
    Texture,
}

/// <summary>The game textures an environment field picks by id (p6-map row 135).</summary>
internal enum EnvTexture
{
    Sky,
    Cloud,
    CloudSide,
    Dust,
}

internal delegate ref float EnvFloatRef(ref EnvLayout state);

internal delegate ref Vector3 EnvColor3Ref(ref EnvLayout state);

internal delegate ref Vector4 EnvColor4Ref(ref EnvLayout state);

internal delegate ref uint EnvTextureRef(ref EnvLayout state);

/// <summary>
/// One named field of an environment section: its section, name (the struct's, as the Bridge gives it), label and help, kind, the slider's
/// range (a typed or Bridge value may go past it) and, for a texture, which textures it picks. Read and written by reference into an
/// <see cref="EnvLayout"/>, as numbers: one, or three or four for a colour.
/// </summary>
internal sealed class EnvField
{
    private readonly EnvFloatRef? number;
    private readonly EnvColor3Ref? color3;
    private readonly EnvColor4Ref? color4;
    private readonly EnvTextureRef? texture;

    private EnvField(WorldParts section, string name, string label, string? help, EnvFieldKind kind, float min, float max, EnvTexture? textures,
        EnvFloatRef? number = null, EnvColor3Ref? color3 = null, EnvColor4Ref? color4 = null, EnvTextureRef? texture = null)
    {
        Section = section;
        Name = name;
        Label = label;
        Help = help;
        Kind = kind;
        Min = min;
        Max = max;
        Textures = textures;
        this.number = number;
        this.color3 = color3;
        this.color4 = color4;
        this.texture = texture;
    }

    public WorldParts Section { get; }

    public string Name { get; }

    public string Label { get; }

    public string? Help { get; }

    public EnvFieldKind Kind { get; }

    public float Min { get; }

    public float Max { get; }

    public EnvTexture? Textures { get; }

    /// <summary>How many numbers the field takes: four for RGBA, three for RGB, else one.</summary>
    public int Width => Kind switch { EnvFieldKind.Color4 => 4, EnvFieldKind.Color3 => 3, _ => 1 };

    public static EnvField Float(WorldParts section, string name, string label, string? help, float min, float max, EnvFloatRef field) =>
        new(section, name, label, help, EnvFieldKind.Float, min, max, null, number: field);

    public static EnvField Angle(WorldParts section, string name, string label, string? help, float min, float max, EnvFloatRef field) =>
        new(section, name, label, help, EnvFieldKind.Angle, min, max, null, number: field);

    public static EnvField Color3(WorldParts section, string name, string label, string? help, EnvColor3Ref field) =>
        new(section, name, label, help, EnvFieldKind.Color3, 0, 1, null, color3: field);

    public static EnvField Color4(WorldParts section, string name, string label, string? help, EnvColor4Ref field) =>
        new(section, name, label, help, EnvFieldKind.Color4, 0, 1, null, color4: field);

    public static EnvField Texture(WorldParts section, string name, string label, string? help, EnvTexture textures, EnvTextureRef field) =>
        new(section, name, label, help, EnvFieldKind.Texture, 0, EnvTextures.MaxId(textures), textures, texture: field);

    /// <summary>The field's numbers in <paramref name="state"/>.</summary>
    public float[] Read(in EnvLayout state)
    {
        var copy = state;
        switch (Kind)
        {
            case EnvFieldKind.Color3:
                var rgb = color3!(ref copy);
                return [rgb.X, rgb.Y, rgb.Z];
            case EnvFieldKind.Color4:
                var rgba = color4!(ref copy);
                return [rgba.X, rgba.Y, rgba.Z, rgba.W];
            case EnvFieldKind.Texture:
                return [texture!(ref copy)];
            default:
                return [number!(ref copy)];
        }
    }

    /// <summary>Why <paramref name="value"/> can't go into the field, or null: the count, a number that isn't finite, a texture id that isn't a whole number from 0 to 999.</summary>
    public string? Refusal(ReadOnlySpan<float> value)
    {
        if (value.Length != Width)
            return Width == 1 ? $"{Name} takes one number." : $"{Name} takes {Width} numbers ({(Width == 4 ? "red, green, blue and alpha" : "red, green and blue")}).";
        foreach (var component in value)
            if (!float.IsFinite(component))
                return $"{Name} takes only finite numbers.";
        if (Kind == EnvFieldKind.Texture && (value[0] < 0 || value[0] > EnvTextures.MaxTypedId || value[0] != MathF.Floor(value[0])))
            return $"{Name} takes a texture id, a whole number from 0 to {EnvTextures.MaxTypedId}.";
        return null;
    }

    /// <summary>Writes <paramref name="value"/> into the field of <paramref name="state"/>, and nothing else; the caller checked it (<see cref="Refusal"/>).</summary>
    public void Write(ref EnvLayout state, ReadOnlySpan<float> value)
    {
        switch (Kind)
        {
            case EnvFieldKind.Color3:
                color3!(ref state) = new Vector3(value[0], value[1], value[2]);
                break;
            case EnvFieldKind.Color4:
                color4!(ref state) = new Vector4(value[0], value[1], value[2], value[3]);
                break;
            case EnvFieldKind.Texture:
                texture!(ref state) = (uint)value[0];
                break;
            default:
                number!(ref state) = value[0];
                break;
        }
    }
}

/// <summary>
/// The environment sections' named fields, in one table the World editor's editors, the Bridge's set and get and the offline tests share. The
/// fields and their order are Ktisis's editors' (<c>Interface/Components/Environment/Editors/*.cs</c>, GPL-3.0), named as its structs (and
/// <see cref="EnvLayout"/>) name them; the slider ranges are Brio's (<c>UI/Widgets/World/SkyEditorWidget.cs</c> and
/// <c>EnvironmentEditorWidget.cs</c>, GPL-3.0) where the two differ, mapped by offset (Brio's fog names differ), except the wind's: its
/// direction and angle are radians (measured in game 2026-12-05: the game's own direction is -pi, and 0, pi/2, pi turn the drift; Brio and Ktisis store degrees), shown in degrees, and its speed Ktisis's 0 to 1.5 until p6-map open check 5 settles Brio's -30 to 100. The
/// sky id alone is the sky section (Brio's sky also holds the fog's sun visibility, here the fog's). The unnamed fields Ktisis shows as
/// "Unknown" stay out (p6-map decision 3): they keep the values the section was switched on with. No game access: the offline tests compile
/// this file.
/// </summary>
internal static class EnvFields
{
    /// <summary>The sections in the World editor's order, Ktisis's editor list.</summary>
    public static readonly WorldParts[] Sections =
        [WorldParts.Sky, WorldParts.Clouds, WorldParts.Lighting, WorldParts.Fog, WorldParts.Rain, WorldParts.Dust, WorldParts.Stars, WorldParts.Wind];

    public static readonly IReadOnlyList<EnvField> All =
    [
        EnvField.Texture(WorldParts.Sky, "skyId", "Sky", "The sky texture, by ID.", EnvTexture.Sky, (ref EnvLayout s) => ref s.SkyId),

        EnvField.Texture(WorldParts.Clouds, "cloudTexture", "Top", "The top cloud texture, by ID.", EnvTexture.Cloud, (ref EnvLayout s) => ref s.Clouds.CloudTexture),
        EnvField.Texture(WorldParts.Clouds, "cloudSideTexture", "Side", "The side cloud texture, by ID.", EnvTexture.CloudSide, (ref EnvLayout s) => ref s.Clouds.CloudSideTexture),
        EnvField.Color3(WorldParts.Clouds, "cloudColor", "Colour", null, (ref EnvLayout s) => ref s.Clouds.CloudColor),
        EnvField.Color3(WorldParts.Clouds, "color2", "Shadow colour", "The colour of the clouds' shaded side.", (ref EnvLayout s) => ref s.Clouds.Color2),
        EnvField.Float(WorldParts.Clouds, "gradient", "Shadows", "How far the shadow reaches across the clouds.", 0, 2, (ref EnvLayout s) => ref s.Clouds.Gradient),
        EnvField.Float(WorldParts.Clouds, "sideHeight", "Side height", null, 0, 2, (ref EnvLayout s) => ref s.Clouds.SideHeight),

        EnvField.Color3(WorldParts.Lighting, "sunLightColor", "Sunlight", null, (ref EnvLayout s) => ref s.Lighting.SunLightColor),
        EnvField.Color3(WorldParts.Lighting, "moonLightColor", "Moonlight", null, (ref EnvLayout s) => ref s.Lighting.MoonLightColor),
        EnvField.Color3(WorldParts.Lighting, "ambient", "Ambient", "The colour of the ambient light.", (ref EnvLayout s) => ref s.Lighting.Ambient),
        EnvField.Float(WorldParts.Lighting, "ambientSaturation", "Saturation", "The ambient light's saturation.", 0, 5, (ref EnvLayout s) => ref s.Lighting.AmbientSaturation),
        EnvField.Float(WorldParts.Lighting, "temperature", "Temperature", "The ambient light's colour temperature. Lower is warmer.", -2.5f, 2.5f, (ref EnvLayout s) => ref s.Lighting.Temperature),

        EnvField.Color4(WorldParts.Fog, "color", "Colour", null, (ref EnvLayout s) => ref s.Fog.Color),
        EnvField.Float(WorldParts.Fog, "distance", "Distance", "Where the fog begins.", 0, 1000, (ref EnvLayout s) => ref s.Fog.Distance),
        EnvField.Float(WorldParts.Fog, "thickness", "Thickness", null, 0, 50, (ref EnvLayout s) => ref s.Fog.Thickness),
        EnvField.Float(WorldParts.Fog, "opacity", "Opacity", null, 0, 10, (ref EnvLayout s) => ref s.Fog.Opacity),
        EnvField.Float(WorldParts.Fog, "skyVisibility", "Sky visibility", "How much of the sky and the sun shows through the fog.", 0, 1, (ref EnvLayout s) => ref s.Fog.SkyVisibility),

        EnvField.Float(WorldParts.Rain, "intensity", "Intensity", "How much rain falls.", 0, 1, (ref EnvLayout s) => ref s.Rainfall.Intensity),
        EnvField.Float(WorldParts.Rain, "size", "Thickness", "How thick the rain's lines are.", 0, 1, (ref EnvLayout s) => ref s.Rainfall.Size),
        EnvField.Color4(WorldParts.Rain, "color", "Colour", null, (ref EnvLayout s) => ref s.Rainfall.Color),
        EnvField.Float(WorldParts.Rain, "weight", "Weight", "How heavily the rain falls.", 0, 10, (ref EnvLayout s) => ref s.Rainfall.Weight),
        EnvField.Float(WorldParts.Rain, "scatter", "Scattering", null, 0, 10, (ref EnvLayout s) => ref s.Rainfall.Scatter),
        EnvField.Float(WorldParts.Rain, "raindrops", "Raindrops", "Splashes on the ground.", 0, 1, (ref EnvLayout s) => ref s.Rainfall.Raindrops),

        EnvField.Float(WorldParts.Dust, "intensity", "Intensity", "How many particles (dust, snow, leaves) there are.", 0, 1, (ref EnvLayout s) => ref s.Dust.Intensity),
        EnvField.Float(WorldParts.Dust, "size", "Size", "How big the particles (dust, snow, leaves) are.", 0, 20, (ref EnvLayout s) => ref s.Dust.Size),
        EnvField.Float(WorldParts.Dust, "glow", "Glow", null, 0, 10, (ref EnvLayout s) => ref s.Dust.Glow),
        EnvField.Color4(WorldParts.Dust, "color", "Colour", null, (ref EnvLayout s) => ref s.Dust.Color),
        EnvField.Float(WorldParts.Dust, "weight", "Weight", "How heavily the particles fall.", 0, 10, (ref EnvLayout s) => ref s.Dust.Weight),
        EnvField.Float(WorldParts.Dust, "spread", "Spread", null, 0, 10, (ref EnvLayout s) => ref s.Dust.Spread),
        EnvField.Float(WorldParts.Dust, "speed", "Speed", null, 0, 1, (ref EnvLayout s) => ref s.Dust.Speed),
        EnvField.Float(WorldParts.Dust, "spin", "Spin", null, 0.05f, 5, (ref EnvLayout s) => ref s.Dust.Spin),
        EnvField.Texture(WorldParts.Dust, "textureId", "Texture", "The particle texture, by ID. 1 is snow.", EnvTexture.Dust, (ref EnvLayout s) => ref s.Dust.TextureId),

        EnvField.Float(WorldParts.Stars, "stars", "Stars", "How many stars there are.", 0, 20, (ref EnvLayout s) => ref s.Stars.Stars),
        EnvField.Float(WorldParts.Stars, "starIntensity", "Star intensity", null, 0, 2.5f, (ref EnvLayout s) => ref s.Stars.StarIntensity),
        EnvField.Float(WorldParts.Stars, "constellations", "Constellations", "How many constellations there are.", 0, 10, (ref EnvLayout s) => ref s.Stars.Constellations),
        EnvField.Float(WorldParts.Stars, "constellationIntensity", "Constellation intensity", null, 0, 2.5f, (ref EnvLayout s) => ref s.Stars.ConstellationIntensity),
        EnvField.Float(WorldParts.Stars, "galaxyIntensity", "Galaxy intensity", null, 0, 10, (ref EnvLayout s) => ref s.Stars.GalaxyIntensity),
        EnvField.Color4(WorldParts.Stars, "moonColor", "Moon colour", null, (ref EnvLayout s) => ref s.Stars.MoonColor),
        EnvField.Float(WorldParts.Stars, "moonBrightness", "Moon brightness", null, 0, 1, (ref EnvLayout s) => ref s.Stars.MoonBrightness),

        EnvField.Angle(WorldParts.Wind, "direction", "Direction", "Where the wind blows to.", -180, 180, (ref EnvLayout s) => ref s.Wind.Direction),
        EnvField.Angle(WorldParts.Wind, "angle", "Angle", "The wind's tilt, from level (0°) to straight down (90°).", 0, 180, (ref EnvLayout s) => ref s.Wind.Angle),
        EnvField.Float(WorldParts.Wind, "speed", "Speed", "How fast the wind blows.", 0, 1.5f, (ref EnvLayout s) => ref s.Wind.Speed),
    ];

    /// <summary>The section's fields in the editor's order.</summary>
    public static IEnumerable<EnvField> Of(WorldParts section) => All.Where(field => field.Section == section);

    /// <summary>The section's field by its name (case ignored), or null.</summary>
    public static EnvField? Find(WorldParts section, string name) =>
        All.FirstOrDefault(field => field.Section == section && string.Equals(field.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The section's name as the Bridge takes and gives it: sky, lighting, stars, fog, clouds, rain, dust, wind.</summary>
    public static string Name(WorldParts section) => section.ToString().ToLowerInvariant();

    /// <summary>The section's title in the World editor: Brio's "Particles" for the dust (dust, snow and leaves).</summary>
    public static string Title(WorldParts section) => section == WorldParts.Dust ? "Particles" : section.ToString();

    /// <summary>
    /// Each part as the World editor names it, in the enum's order, joined by commas: the sections by their titles, the house's two by their
    /// labels ("Brightness", "Ambient occlusion"). Empty for none.
    /// </summary>
    public static string Titles(WorldParts parts) => string.Join(", ", Enum.GetValues<WorldParts>()
        .Where(part => part != 0 && (part & (part - 1)) == 0 && (parts & part) != 0)
        .Select(part => part switch
        {
            WorldParts.Ssao => "Ambient occlusion",
            _ => Title(part),
        }));

    /// <summary>The one section a name gives (case ignored), or null.</summary>
    public static WorldParts? Parse(string name) => Sections.Cast<WorldParts?>().FirstOrDefault(section => string.Equals(Name(section!.Value), name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The game textures the sky, cloud and dust fields pick by id (p6-map row 135): the paths Brio's <c>UI/Controls/Selectors/TextureSelector.cs</c>
/// and Ktisis's <c>Interface/Components/Environment/Editors/SkyEditor.cs</c> and <c>ParticlesEditor.cs</c> (GPL-3.0) agree on, with Ktisis's
/// snow for dust id 1 and Brio's dust id taken as signed (Ktisis's <c>Math.Max(0, id - 2)</c> on a uint wraps at 0); the highest id the
/// picker lists per kind (Brio's); the picker's staggered reveal, Ktisis's (<c>SetTextureSelect.cs</c>, five at a time) as a budget per
/// frame; and the sky's whole-day picture (<see cref="SkyDay"/>). No game access: the offline tests compile this file.
/// </summary>
internal static class EnvTextures
{
    /// <summary>How many more textures the picker shows each frame it is open.</summary>
    public const int PerFrame = 5;

    /// <summary>The highest id a field takes typed or from the Bridge (Ktisis's picker runs to 999).</summary>
    public const int MaxTypedId = 999;

    public static string Path(EnvTexture kind, uint id) => kind switch
    {
        EnvTexture.Sky => $"bgcommon/nature/sky/texture/sky_{id:D3}.tex",
        EnvTexture.Cloud => $"bgcommon/nature/cloud/texture/cloud_{id:D3}.tex",
        EnvTexture.CloudSide => $"bgcommon/nature/cloud/texture/cloudside_{id:D3}.tex",
        EnvTexture.Dust when id == 1 => "bgcommon/nature/snow/texture/snow.tex",
        EnvTexture.Dust => $"bgcommon/nature/dust/texture/dust_{Math.Max(0, (long)id - 2):D3}.tex",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>The highest id the picker lists (Brio's selectors: 450 skies, 75 clouds of each kind, 20 particles).</summary>
    public static int MaxId(EnvTexture kind) => kind switch
    {
        EnvTexture.Sky => 450,
        EnvTexture.Cloud or EnvTexture.CloudSide => 75,
        _ => 20,
    };

    /// <summary>
    /// Ids whose file exists but holds a placeholder, measured from the game's files 2026-12-14: skies of alternating grey/white stripes (two
    /// shared files) or one flat near-black colour, clouds of flat grey with a checkerboard or empty alpha, a checkerboard cloud side. The flat
    /// black, white and grey skies 110, 111 and 114 stay: the studio presets use them. Still taken typed or from the Bridge.
    /// </summary>
    private static readonly HashSet<uint> SkyPlaceholders =
        [81, 116, 204, 210, 234, 253, 267, 278, 302, 343, 380, 382, 383, 387, 400, .. Enumerable.Range(410, 41).Select(id => (uint)id)];

    private static readonly HashSet<uint> CloudPlaceholders = [10, 14, 15, .. Enumerable.Range(17, 14).Select(id => (uint)id)];

    /// <summary>Whether the id's texture is a placeholder the picker leaves out (<see cref="SkyPlaceholders"/>).</summary>
    public static bool IsPlaceholder(EnvTexture kind, uint id) => kind switch
    {
        EnvTexture.Sky => SkyPlaceholders.Contains(id),
        EnvTexture.Cloud => CloudPlaceholders.Contains(id),
        EnvTexture.CloudSide => id == 70,
        _ => false,
    };

    /// <summary>The ids from 0 to <see cref="MaxId"/> whose texture exists and isn't a placeholder (<see cref="IsPlaceholder"/>), in order.</summary>
    public static uint[] Existing(EnvTexture kind, Func<string, bool> exists) =>
        [.. Enumerable.Range(0, MaxId(kind) + 1).Select(id => (uint)id).Where(id => !IsPlaceholder(kind, id) && exists(Path(kind, id)))];

    /// <summary>How many of <paramref name="count"/> textures the picker shows on its <paramref name="frame"/>th frame open (0 the first): five more each frame.</summary>
    public static int Revealed(int count, int frame) => Math.Clamp((Math.Max(0, frame) + 1) * PerFrame, 0, Math.Max(0, count));

    /// <summary>
    /// A sky texture's whole day as one RGBA32 picture, <paramref name="depth"/> wide and <paramref name="height"/> high: pixel (x, y) is the
    /// middle column's texel at row y of slice x, alpha 255. Sky textures, measured from the game's files 2026-12-14, are A8R8G8B8 lookups 8 wide
    /// by 32 high by up to 32 slices: the columns nearly the same, the rows the sky's gradient from the top, the slices the time of day from
    /// about midnight, so the texture's own preview (slice 0) looks dark. <paramref name="bgra"/> is mip 0, slices one after another, in the
    /// format's byte order (B, G, R, A). Null when a size isn't positive or the bytes are too few.
    /// </summary>
    public static byte[]? SkyDay(ReadOnlySpan<byte> bgra, int width, int height, int depth)
    {
        if (width <= 0 || height <= 0 || depth <= 0 || bgra.Length < (long)width * height * depth * 4)
            return null;
        var image = new byte[depth * height * 4];
        for (var slice = 0; slice < depth; slice++)
        {
            for (var row = 0; row < height; row++)
            {
                var from = ((slice * height + row) * width + width / 2) * 4;
                var to = (row * depth + slice) * 4;
                image[to] = bgra[from + 2];
                image[to + 1] = bgra[from + 1];
                image[to + 2] = bgra[from];
                image[to + 3] = 255;
            }
        }
        return image;
    }
}
