namespace InstantPose.Game;

/// <summary>
/// The load window's map line (p8-map row 170): the place the scene was saved in and the one you are in, each as the TerritoryType sheet's
/// place name with its id, whether they are the same territory, and why "Where saved" is off when they aren't.
/// </summary>
internal sealed record SceneMapLine(string Saved, string Now, bool Same, string? WhereSavedRefusal);

/// <summary>
/// The pure rules of the load window (p8-map row P8.3b, rows 167 and 170, decisions 2 and 4): the parts as checkboxes, the options remembered
/// in the configuration and read back, "Where saved" offered only in the territory the scene was saved in, the list of exactly what Replace
/// would delete, and the progress line with each stage's cap. No game access: the offline tests compile this file.
/// </summary>
internal static class SceneLoadChoices
{
    /// <summary>Each part, in the window's order.</summary>
    public static readonly SceneParts[] Each =
    [
        SceneParts.Actors, SceneParts.Looks, SceneParts.YourLook, SceneParts.Links, SceneParts.Poses, SceneParts.Props, SceneParts.Lights,
        SceneParts.Cameras, SceneParts.Environment,
    ];

    public static string Name(SceneParts part) => part switch
    {
        SceneParts.Actors => "Actors",
        SceneParts.Looks => "Their looks",
        SceneParts.YourLook => "Your look",
        SceneParts.Links => "Plugin links",
        SceneParts.Poses => "Poses",
        SceneParts.Props => "Props",
        SceneParts.Lights => "Lights",
        SceneParts.Cameras => "Cameras",
        SceneParts.Environment => "Environment",
        _ => part.ToString(),
    };

    public static string Help(SceneParts part) => part switch
    {
        SceneParts.Actors => "The scene's spawns, spawned again as copies of your GPose character and placed, with their companions, names and hidden state.",
        SceneParts.Looks => "The spawns' looks (their .chara), put on with a redraw.",
        SceneParts.YourLook => "Your GPose character's saved look, in memory only; it goes back when GPose ends. Off unless ticked.",
        SceneParts.Links => "The spawns' Penumbra collection, Glamourer state or design, Customize+ profile and MCDF file. Only ever on the new spawns.",
        SceneParts.Poses => "Every actor's pose and model transform, your GPose character's too, as one undo step each.",
        SceneParts.Props => "The props, placed as saved.",
        SceneParts.Lights => "The lights, with their saved labels, on or off as saved.",
        SceneParts.Cameras => "The cameras; the scene's current one becomes current.",
        SceneParts.Environment => "The time, weather, environment sections and water freeze the scene holds.",
        _ => string.Empty,
    };

    /// <summary>The options as the configuration keeps them (<see cref="SceneParts"/> as an int, as <c>CharaImportParts</c> is).</summary>
    public static (int Parts, bool Replace, bool WhereSaved) ToStored(SceneLoadOptions options) => ((int)(options.Parts & SceneParts.All), options.Replace, options.WhereSaved);

    /// <summary>The options read back from the configuration; bits no part has are dropped.</summary>
    public static SceneLoadOptions FromStored(int parts, bool replace, bool whereSaved) => new((SceneParts)parts & SceneParts.All, replace, whereSaved);

    /// <summary>
    /// The options a load starts with: the remembered ones, but "Here" when "Where saved" isn't allowed for this file, the remembered choice
    /// left as it is for the next file.
    /// </summary>
    public static SceneLoadOptions Effective(SceneLoadOptions remembered, bool whereSavedAllowed) =>
        remembered.WhereSaved && !whereSavedAllowed ? remembered with { WhereSaved = false } : remembered;

    /// <summary>The territory as "Place (territory N)", "territory N" when the sheet has no name for it, "no territory" for 0.</summary>
    public static string Place(uint territory, Func<uint, string?> placeName) =>
        territory == 0 ? "no territory" : placeName(territory) is { Length: > 0 } name ? $"{name} (territory {territory})" : $"territory {territory}";

    /// <summary>The map line for the scene loaded in <paramref name="territoryNow"/>; "Where saved" is allowed as <see cref="ScenePlacement.WhereSavedAllowed"/> says.</summary>
    public static SceneMapLine MapLine(SceneRecord scene, uint territoryNow, Func<uint, string?> placeName)
    {
        var saved = Place(scene.Territory, placeName);
        var now = Place(territoryNow, placeName);
        if (ScenePlacement.WhereSavedAllowed(scene, territoryNow))
            return new SceneMapLine(saved, now, true, null);
        var why = territoryNow == 0
            ? "The territory you are in can't be read, so the scene can only be placed by your GPose character."
            : $"\"Where saved\" works only in the territory the scene was saved in ({saved}); you are in {now}. It is placed by your GPose character instead.";
        return new SceneMapLine(saved, now, false, why);
    }

    /// <summary>
    /// Exactly what Replace would delete, a line per kind that has any (each with its count and names): Instant Pose's spawns, props, lights
    /// (not the camera lights, which aren't in the list) and every camera but the default one. Empty when Instant Pose has made nothing.
    /// </summary>
    public static IReadOnlyList<string> ReplaceList(IEnumerable<string> spawns, IEnumerable<string> props, IEnumerable<string> lights, IEnumerable<VirtualCamera> cameras)
    {
        var lines = new List<string>();
        Add(lines, "spawn", spawns);
        Add(lines, "prop", props);
        Add(lines, "light", lights);
        Add(lines, "camera", cameras.Where(camera => camera.Kind != CameraKind.Default).Select(camera => camera.Name));
        return lines;
    }

    private static void Add(List<string> lines, string what, IEnumerable<string> names)
    {
        var list = names.ToList();
        if (list.Count > 0)
            lines.Add($"{list.Count} {what}{(list.Count == 1 ? "" : "s")}: {string.Join(", ", list)}");
    }

    /// <summary>The most frames the stage waits before the load goes on without what isn't there; null for a stage that takes one frame or has ended.</summary>
    public static int? Cap(SceneLoadStage stage) => stage switch
    {
        SceneLoadStage.Replacing => SceneLoader.ReplaceFrames,
        SceneLoadStage.Spawning => SceneLoader.SpawnFrames,
        SceneLoadStage.Linking => SceneLoader.LinkFrames,
        SceneLoadStage.Looking => SceneLoader.LookFrames,
        SceneLoadStage.Posing => SceneLoader.PoseFrames,
        _ => null,
    };

    /// <summary>What the stage does or waits for.</summary>
    public static string Doing(SceneLoadStage stage) => stage switch
    {
        SceneLoadStage.Replacing => "deleting what Instant Pose made, waiting for the spawns to go",
        SceneLoadStage.Spawning => "spawning the actors, waiting for them to be drawn",
        SceneLoadStage.Linking => "the plugin links and MCDF files, waiting for their redraws",
        SceneLoadStage.Looking => "the looks, waiting for their redraws",
        SceneLoadStage.Posing => "the poses, waiting for their copies",
        SceneLoadStage.Placing => "props, lights, cameras and the environment",
        _ => stage.ToString(),
    };

    /// <summary>The progress line while a load runs: the stage, what it does, and its frames against its cap.</summary>
    public static string Progress(SceneLoadStage stage, int frames) =>
        Cap(stage) is { } cap ? $"{stage}: {Doing(stage)} (frame {frames} of at most {cap})" : $"{stage}: {Doing(stage)} (frame {frames})";
}
