using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// Serialized snapshot of all native D3D11 Pre-UI post-processing effects held by the user or saved with a scene/preset.
/// Pure C#: compiled into both InstantPose and InstantPose.Tests.
/// </summary>
internal sealed record PostFxRecord(GodRaySettings? GodRays = null, DofSettings? BokehDof = null)
{
    public bool HoldsAnything => GodRays is { Enabled: true } || BokehDof is { Enabled: true };
}

internal static class PostFxRecords
{
    public const int Version = 1;

    private static readonly JsonSerializerOptions TextOptions = new() { WriteIndented = false };

    public static string? Problem(PostFxRecord record)
    {
        if (record.GodRays is { } gr && GodRayProblem(gr) is { } why)
            return $"God rays: {why}";
        if (record.BokehDof is { } dof && DofProblem(dof) is { } dofWhy)
            return $"Bokeh DoF: {dofWhy}";
        return null;
    }

    private static string? DofProblem(DofSettings s)
    {
        if (!Finite(s.WorldPos) || !Finite(s.ScreenPos) || !Finite(s.ManualDistance) ||
            !Finite(s.FocusOffset) || !Finite(s.FocusSmoothing) || !Finite(s.Aperture) ||
            !Finite(s.MaxBlurRadius) || !Finite(s.BladeCurvature) || !Finite(s.AnamorphicRatio) ||
            !Finite(s.HighlightBoost) || !Finite(s.HighlightThreshold) || !Finite(s.NearScale) ||
            !Finite(s.FarScale) || !Finite(s.FocusDeadZone))
            return "contains a non-finite number.";
        if (!Enum.IsDefined(s.FocusMode))
            return $"unknown focus mode '{s.FocusMode}'.";
        if (!Enum.IsDefined(s.Sensor))
            return $"unknown sensor preset '{s.Sensor}'.";
        if (!Enum.IsDefined(s.DebugView))
            return $"unknown debug view '{s.DebugView}'.";
        return null;
    }

    private static string? GodRayProblem(GodRaySettings s)
    {
        if (!Finite(s.AngleDegrees) || !Finite(s.ScreenPos) || !Finite(s.WorldPos) ||
            !Finite(s.SourceRadius) || !Finite(s.Falloff) || !Finite(s.Density) ||
            !Finite(s.Decay) || !Finite(s.Weight) || !Finite(s.Intensity) || !Finite(s.Tint) ||
            !Finite(s.CoreGradient) || !Finite(s.Threshold) || !Finite(s.Softness) ||
            !Finite(s.SkyDepth) || !Finite(s.DepthSoftness) || !Finite(s.ForegroundOcclusion) ||
            !Finite(s.OcclusionRange) || !Finite(s.BilateralSharpness))
            return "contains a non-finite number.";
        if (!Enum.IsDefined(s.SourceMode))
            return $"unknown source mode '{s.SourceMode}'.";
        if (!Enum.IsDefined(s.DebugView))
            return $"unknown debug view '{s.DebugView}'.";
        return null;
    }

    public static JsonObject Write(PostFxRecord record)
    {
        var root = new JsonObject { ["Version"] = Version };
        if (record.GodRays is { Enabled: true } g)
        {
            var clean = g.Sanitize();
            root["GodRays"] = new JsonObject
            {
                ["Enabled"] = clean.Enabled,
                ["SourceMode"] = clean.SourceMode.ToString(),
                ["AngleDegrees"] = clean.AngleDegrees,
                ["ScreenPos"] = new JsonArray(clean.ScreenPos.X, clean.ScreenPos.Y),
                ["WorldPos"] = clean.HasWorldPos ? new JsonArray(clean.WorldPos.X, clean.WorldPos.Y, clean.WorldPos.Z) : null,
                ["HasWorldPos"] = clean.HasWorldPos,
                ["LinkedLightId"] = clean.LinkedLightId,
                ["AutoFadeOffScreen"] = clean.AutoFadeOffScreen,
                ["SourceRadius"] = clean.SourceRadius,
                ["Falloff"] = clean.Falloff,
                ["Samples"] = clean.Samples,
                ["UseJitter"] = clean.UseJitter,
                ["Density"] = clean.Density,
                ["Decay"] = clean.Decay,
                ["Weight"] = clean.Weight,
                ["Intensity"] = clean.Intensity,
                ["Tint"] = new JsonArray(clean.Tint.X, clean.Tint.Y, clean.Tint.Z),
                ["CoreGradient"] = clean.CoreGradient,
                ["Threshold"] = clean.Threshold,
                ["Softness"] = clean.Softness,
                ["ScreenBlend"] = clean.ScreenBlend,
                ["UseDepth"] = clean.UseDepth,
                ["SkyDepth"] = clean.SkyDepth,
                ["DepthSoftness"] = clean.DepthSoftness,
                ["ForegroundOcclusion"] = clean.ForegroundOcclusion,
                ["OcclusionRange"] = clean.OcclusionRange,
                ["BilateralSharpness"] = clean.BilateralSharpness,
                ["DebugView"] = clean.DebugView.ToString(),
            };
        }
        if (record.BokehDof is { Enabled: true } dof)
        {
            var clean = dof.Sanitize();
            root["BokehDof"] = new JsonObject
            {
                ["Enabled"] = clean.Enabled,
                ["FocusMode"] = clean.FocusMode.ToString(),
                ["TargetActorIndex"] = clean.TargetActorIndex,
                ["WorldPos"] = clean.HasWorldPos ? new JsonArray(clean.WorldPos.X, clean.WorldPos.Y, clean.WorldPos.Z) : null,
                ["HasWorldPos"] = clean.HasWorldPos,
                ["ScreenPos"] = new JsonArray(clean.ScreenPos.X, clean.ScreenPos.Y),
                ["ManualDistance"] = clean.ManualDistance,
                ["FocusOffset"] = clean.FocusOffset,
                ["FocusSmoothing"] = clean.FocusSmoothing,
                ["Sensor"] = clean.Sensor.ToString(),
                ["Aperture"] = clean.Aperture,
                ["MaxBlurRadius"] = clean.MaxBlurRadius,
                ["ApertureBlades"] = clean.ApertureBlades,
                ["BladeCurvature"] = clean.BladeCurvature,
                ["AnamorphicRatio"] = clean.AnamorphicRatio,
                ["HighlightBoost"] = clean.HighlightBoost,
                ["HighlightThreshold"] = clean.HighlightThreshold,
                ["NearScale"] = clean.NearScale,
                ["FarScale"] = clean.FarScale,
                ["FocusDeadZone"] = clean.FocusDeadZone,
                ["DebugView"] = clean.DebugView.ToString(),
            };
        }
        return root;
    }

    public static PostFxRecord? Read(JsonNode? node, out string? problem)
    {
        if (node is not JsonObject root)
        {
            problem = "not a JSON object";
            return null;
        }
        if (root["Version"] is not JsonValue verVal || !verVal.TryGetValue<int>(out var ver) || ver != Version)
        {
            problem = "unsupported effects version";
            return null;
        }

        GodRaySettings? godRays = null;
        if (root["GodRays"] is { } grNode)
        {
            if (grNode is not JsonObject g)
            {
                problem = "GodRays must be an object";
                return null;
            }
            godRays = ReadGodRays(g, out var grProblem);
            if (godRays == null)
            {
                problem = $"GodRays: {grProblem}";
                return null;
            }
        }

        DofSettings? bokehDof = null;
        if (root["BokehDof"] is { } dofNode)
        {
            if (dofNode is not JsonObject d)
            {
                problem = "BokehDof must be an object";
                return null;
            }
            bokehDof = ReadDof(d, out var dofProblem);
            if (bokehDof == null)
            {
                problem = $"BokehDof: {dofProblem}";
                return null;
            }
        }

        var record = new PostFxRecord(godRays, bokehDof);
        if (Problem(record) is { } check)
        {
            problem = check;
            return null;
        }

        problem = null;
        return record;
    }

    public static string? ToText(PostFxRecord record, out string? problem)
    {
        if (Problem(record) is { } why)
        {
            problem = why;
            return null;
        }
        problem = null;
        return Write(record).ToJsonString(TextOptions);
    }

    public static PostFxRecord? FromText(string text, out string? problem)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            problem = "The clipboard has no effects record.";
            return null;
        }
        try
        {
            return Read(JsonNode.Parse(text), out problem);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            problem = $"Couldn't read effects from the clipboard: {e.Message}";
            return null;
        }
    }

    private static GodRaySettings? ReadGodRays(JsonObject g, out string? problem)
    {
        var d = GodRaySettings.Default;

        bool ReadBool(string key, bool fallback) =>
            g[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
        int ReadInt(string key, int fallback) =>
            g[key] is JsonValue v && v.TryGetValue<int>(out var iv) ? iv : fallback;
        float? ReadFloat(string key, float fallback)
        {
            if (g[key] is null) return fallback;
            if (g[key] is not JsonValue v || !v.TryGetValue<double>(out var dv) || !double.IsFinite(dv))
                return null;
            return (float)dv;
        }

        var mode = d.SourceMode;
        if (g["SourceMode"] is JsonValue mv && mv.TryGetValue<string>(out var modeStr))
        {
            if (!Enum.TryParse(modeStr, ignoreCase: true, out mode) || !Enum.IsDefined(mode))
            {
                problem = $"unknown source mode '{modeStr}'";
                return null;
            }
        }

        var dbg = d.DebugView;
        if (g["DebugView"] is JsonValue dvNode && dvNode.TryGetValue<string>(out var dbgStr))
        {
            if (!Enum.TryParse(dbgStr, ignoreCase: true, out dbg) || !Enum.IsDefined(dbg))
            {
                problem = $"unknown debug view '{dbgStr}'";
                return null;
            }
        }

        var screenPos = d.ScreenPos;
        if (g["ScreenPos"] is { } spNode)
        {
            if (!ReadVec2(spNode, out screenPos))
            {
                problem = "invalid ScreenPos";
                return null;
            }
        }

        var worldPos = d.WorldPos;
        var hasWorld = ReadBool("HasWorldPos", d.HasWorldPos);
        if (g["WorldPos"] is { } wpNode)
        {
            if (!ReadVec3(wpNode, out worldPos))
            {
                problem = "invalid WorldPos";
                return null;
            }
        }
        else
        {
            hasWorld = false;
        }

        var tint = d.Tint;
        if (g["Tint"] is { } tNode)
        {
            if (!ReadVec3(tNode, out tint))
            {
                problem = "invalid Tint";
                return null;
            }
        }

        if (ReadFloat("AngleDegrees", d.AngleDegrees) is not { } angle ||
            ReadFloat("SourceRadius", d.SourceRadius) is not { } radius ||
            ReadFloat("Falloff", d.Falloff) is not { } falloff ||
            ReadFloat("Density", d.Density) is not { } density ||
            ReadFloat("Decay", d.Decay) is not { } decay ||
            ReadFloat("Weight", d.Weight) is not { } weight ||
            ReadFloat("Intensity", d.Intensity) is not { } intensity ||
            ReadFloat("CoreGradient", d.CoreGradient) is not { } coreGrad ||
            ReadFloat("Threshold", d.Threshold) is not { } threshold ||
            ReadFloat("Softness", d.Softness) is not { } softness ||
            ReadFloat("SkyDepth", d.SkyDepth) is not { } skyDepth ||
            ReadFloat("DepthSoftness", d.DepthSoftness) is not { } depthSoft ||
            ReadFloat("ForegroundOcclusion", d.ForegroundOcclusion) is not { } fgOcc ||
            ReadFloat("OcclusionRange", d.OcclusionRange) is not { } occRange ||
            ReadFloat("BilateralSharpness", d.BilateralSharpness) is not { } sharp)
        {
            problem = "invalid float value";
            return null;
        }

        int? linkedLight = g["LinkedLightId"] is JsonValue lv && lv.TryGetValue<int>(out var lid) ? lid : null;

        problem = null;
        return new GodRaySettings
        {
            Enabled = ReadBool("Enabled", false),
            SourceMode = mode,
            AngleDegrees = angle,
            ScreenPos = screenPos,
            WorldPos = worldPos,
            HasWorldPos = hasWorld,
            LinkedLightId = linkedLight,
            AutoFadeOffScreen = ReadBool("AutoFadeOffScreen", d.AutoFadeOffScreen),
            SourceRadius = radius,
            Falloff = falloff,
            Samples = ReadInt("Samples", d.Samples),
            UseJitter = ReadBool("UseJitter", d.UseJitter),
            Density = density,
            Decay = decay,
            Weight = weight,
            Intensity = intensity,
            Tint = tint,
            CoreGradient = coreGrad,
            Threshold = threshold,
            Softness = softness,
            ScreenBlend = ReadBool("ScreenBlend", d.ScreenBlend),
            UseDepth = ReadBool("UseDepth", d.UseDepth),
            SkyDepth = skyDepth,
            DepthSoftness = depthSoft,
            ForegroundOcclusion = fgOcc,
            OcclusionRange = occRange,
            BilateralSharpness = sharp,
            DebugView = dbg,
        }.Sanitize();
    }

    private static DofSettings? ReadDof(JsonObject d, out string? problem)
    {
        var def = DofSettings.Default;
        bool ReadBool(string key, bool fallback) => d[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;
        int ReadInt(string key, int fallback) => d[key] is JsonValue v && v.TryGetValue<int>(out var iv) ? iv : fallback;
        float? ReadFloat(string key, float fallback)
        {
            if (d[key] is null) return fallback;
            if (d[key] is not JsonValue v || !v.TryGetValue<double>(out var dv) || !double.IsFinite(dv))
                return null;
            return (float)dv;
        }

        var mode = def.FocusMode;
        if (d["FocusMode"] is JsonValue mv && mv.TryGetValue<string>(out var modeStr) &&
            (!Enum.TryParse(modeStr, ignoreCase: true, out mode) || !Enum.IsDefined(mode)))
        {
            problem = $"unknown focus mode '{modeStr}'";
            return null;
        }

        var sensor = def.Sensor;
        if (d["Sensor"] is JsonValue sv && sv.TryGetValue<string>(out var sensorStr) &&
            (!Enum.TryParse(sensorStr, ignoreCase: true, out sensor) || !Enum.IsDefined(sensor)))
        {
            problem = $"unknown sensor '{sensorStr}'";
            return null;
        }

        var dbg = def.DebugView;
        if (d["DebugView"] is JsonValue dvNode && dvNode.TryGetValue<string>(out var dbgStr) &&
            (!Enum.TryParse(dbgStr, ignoreCase: true, out dbg) || !Enum.IsDefined(dbg)))
        {
            problem = $"unknown debug view '{dbgStr}'";
            return null;
        }

        var screenPos = def.ScreenPos;
        if (d["ScreenPos"] is { } spNode && !ReadVec2(spNode, out screenPos))
        {
            problem = "invalid ScreenPos";
            return null;
        }

        var worldPos = def.WorldPos;
        var hasWorld = ReadBool("HasWorldPos", def.HasWorldPos);
        if (d["WorldPos"] is { } wpNode)
        {
            if (!ReadVec3(wpNode, out worldPos))
            {
                problem = "invalid WorldPos";
                return null;
            }
        }
        else
        {
            hasWorld = false;
        }

        if (ReadFloat("ManualDistance", def.ManualDistance) is not { } manual ||
            ReadFloat("FocusOffset", def.FocusOffset) is not { } offset ||
            ReadFloat("FocusSmoothing", def.FocusSmoothing) is not { } smoothing ||
            ReadFloat("Aperture", def.Aperture) is not { } aperture ||
            ReadFloat("MaxBlurRadius", def.MaxBlurRadius) is not { } maxBlur ||
            ReadFloat("BladeCurvature", def.BladeCurvature) is not { } curve ||
            ReadFloat("AnamorphicRatio", def.AnamorphicRatio) is not { } anamorphic ||
            ReadFloat("HighlightBoost", def.HighlightBoost) is not { } hlBoost ||
            ReadFloat("HighlightThreshold", def.HighlightThreshold) is not { } hlThresh ||
            ReadFloat("NearScale", def.NearScale) is not { } nearScale ||
            ReadFloat("FarScale", def.FarScale) is not { } farScale ||
            ReadFloat("FocusDeadZone", def.FocusDeadZone) is not { } deadZone)
        {
            problem = "invalid float value";
            return null;
        }

        int? actorIdx = d["TargetActorIndex"] is JsonValue av && av.TryGetValue<int>(out var idx) ? idx : null;

        problem = null;
        return new DofSettings
        {
            Enabled = ReadBool("Enabled", false),
            FocusMode = mode,
            TargetActorIndex = actorIdx,
            WorldPos = worldPos,
            HasWorldPos = hasWorld,
            ScreenPos = screenPos,
            ManualDistance = manual,
            FocusOffset = offset,
            FocusSmoothing = smoothing,
            Sensor = sensor,
            Aperture = aperture,
            MaxBlurRadius = maxBlur,
            ApertureBlades = ReadInt("ApertureBlades", def.ApertureBlades),
            BladeCurvature = curve,
            AnamorphicRatio = anamorphic,
            HighlightBoost = hlBoost,
            HighlightThreshold = hlThresh,
            NearScale = nearScale,
            FarScale = farScale,
            FocusDeadZone = deadZone,
            DebugView = dbg,
        }.Sanitize();
    }

    private static bool ReadVec2(JsonNode node, out Vector2 v)
    {
        v = default;
        if (node is not JsonArray arr || arr.Count != 2 ||
            arr[0] is not JsonValue x || !x.TryGetValue<double>(out var dx) || !double.IsFinite(dx) ||
            arr[1] is not JsonValue y || !y.TryGetValue<double>(out var dy) || !double.IsFinite(dy))
            return false;
        v = new Vector2((float)dx, (float)dy);
        return true;
    }

    private static bool ReadVec3(JsonNode node, out Vector3 v)
    {
        v = default;
        if (node is not JsonArray arr || arr.Count != 3 ||
            arr[0] is not JsonValue x || !x.TryGetValue<double>(out var dx) || !double.IsFinite(dx) ||
            arr[1] is not JsonValue y || !y.TryGetValue<double>(out var dy) || !double.IsFinite(dy) ||
            arr[2] is not JsonValue z || !z.TryGetValue<double>(out var dz) || !double.IsFinite(dz))
            return false;
        v = new Vector3((float)dx, (float)dy, (float)dz);
        return true;
    }

    private static bool Finite(float f) => float.IsFinite(f);
    private static bool Finite(Vector2 v) => float.IsFinite(v.X) && float.IsFinite(v.Y);
    private static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
}

internal sealed record PostFxPreset(string Name, PostFxRecord Record);

/// <summary>
/// Stores named user post-processing presets in <c>EffectsPresets.json</c> with atomic writes, corruption backup, and Bridge unsaved copy support.
/// </summary>
internal sealed class PostFxPresetStore
{
    public const string FileName = "EffectsPresets.json";
    public const int Version = 1;
    public const int MaxName = 32;
    public const string NoName = "Enter a preset name.";
    public const string Taken = "Another preset has this name.";
    public const string NoPreset = "That preset doesn't exist.";
    public const string Empty = "Turn on at least one effect first.";
    public static readonly string TooLong = $"Preset names can be up to {MaxName} characters.";

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string? path;
    private readonly Action<string>? warn;
    private List<PostFxPreset> saved = [];
    private List<PostFxPreset>? unsaved;
    private bool backupOwed;

    public PostFxPresetStore(string? folder, Action<string>? warn = null)
    {
        this.warn = warn;
        if (folder == null)
            return;
        path = Path.Combine(folder, FileName);
        try
        {
            if (!File.Exists(path))
                return;
            saved = ReadList(JsonNode.Parse(File.ReadAllBytes(path)), out var skipped);
            if (skipped > 0)
                Unread($"Some effects presets couldn't be read and were skipped ({skipped})");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
        {
            saved = [];
            Unread($"The effects presets couldn't be read ({e.Message})");
        }
    }

    public string? Problem { get; private set; }
    public IReadOnlyList<PostFxPreset> Presets => unsaved ?? saved;
    public bool Unsaved => unsaved != null;

    public PostFxPreset? Find(string name) => Presets.FirstOrDefault(p => Same(p.Name, name));

    public static string? NameProblem(string? name)
    {
        var trimmed = (name ?? string.Empty).Trim();
        return trimmed.Length == 0 ? NoName : trimmed.Length > MaxName ? TooLong : null;
    }

    public string? Save(string name, PostFxRecord record, bool persist = true)
    {
        if (NameProblem(name) is { } why)
            return why;
        if (!record.HoldsAnything)
            return Empty;
        if (PostFxRecords.Problem(record) is { } refused)
            return $"Couldn't save effects: {refused}";

        var list = Target(persist);
        var kept = new PostFxPreset(name.Trim(), record);
        var at = list.FindIndex(item => Same(item.Name, kept.Name));
        if (at >= 0)
            list[at] = kept;
        else
            list.Add(kept);

        if (persist)
            Write();
        return null;
    }

    public string? Rename(string from, string to, bool persist = true)
    {
        if (NameProblem(to) is { } why)
            return why;
        var list = Target(persist);
        var at = list.FindIndex(item => Same(item.Name, from));
        if (at < 0)
            return NoPreset;
        var name = to.Trim();
        if (list.Where((_, index) => index != at).Any(item => Same(item.Name, name)))
            return Taken;
        list[at] = list[at] with { Name = name };
        if (persist)
            Write();
        return null;
    }

    public string? Delete(string name, bool persist = true)
    {
        var list = Target(persist);
        if (list.RemoveAll(item => Same(item.Name, name)) == 0)
            return NoPreset;
        if (persist)
            Write();
        return null;
    }

    public void DropUnsaved() => unsaved = null;

    private static List<PostFxPreset> ReadList(JsonNode? node, out int skipped)
    {
        var root = node as JsonObject ?? throw new JsonException("the file isn't a JSON object");
        if (root["Presets"] is not JsonArray presets)
            throw new JsonException("it has no Presets list");
        var list = new List<PostFxPreset>();
        skipped = 0;
        foreach (var item in presets)
        {
            if (item is JsonObject entry &&
                entry["Name"] is JsonValue value && value.TryGetValue<string>(out var name) && NameProblem(name) == null &&
                list.All(p => !Same(p.Name, name)) &&
                PostFxRecords.Read(entry["Effects"], out _) is { HoldsAnything: true } record)
                list.Add(new PostFxPreset(name.Trim(), record));
            else
                skipped++;
        }
        return list;
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private List<PostFxPreset> Target(bool persist)
    {
        if (!persist)
            return unsaved ??= [.. saved];
        unsaved = null;
        return saved;
    }

    private void Unread(string why)
    {
        backupOwed = true;
        Problem = Backup() is not { } copy
            ? $"{why}, and the file couldn't be backed up, so changes won't be saved this session."
            : copy == path ? $"{why}; the file has since been deleted." : $"{why}; it was backed up as {Path.GetFileName(copy)}.";
        warn?.Invoke(Problem);
    }

    private void Write()
    {
        if (path == null)
            return;
        if (backupOwed && Backup() == null)
        {
            Problem = "The effects presets file couldn't be read or backed up, so changes won't be saved this session.";
            warn?.Invoke(Problem);
            return;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var root = new JsonObject
            {
                ["Version"] = Version,
                ["Presets"] = new JsonArray([.. saved.Select(p => (JsonNode)new JsonObject
                {
                    ["Name"] = p.Name,
                    ["Effects"] = PostFxRecords.Write(p.Record),
                })]),
            };
            PoseFiles.Save(path, JsonSerializer.SerializeToUtf8Bytes(root, JsonOptions));
            Problem = null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Problem = $"Couldn't save the effects presets: {e.Message}";
            warn?.Invoke(Problem);
        }
    }

    private string? Backup()
    {
        try
        {
            if (path == null || !File.Exists(path))
            {
                backupOwed = false;
                return path;
            }
            var bytes = File.ReadAllBytes(path);
            for (var number = 0; ; number++)
            {
                var copy = number == 0 ? path + ".bak" : $"{path}.{number}.bak";
                if (File.Exists(copy) && !File.ReadAllBytes(copy).AsSpan().SequenceEqual(bytes))
                    continue;
                if (!File.Exists(copy))
                    File.Copy(path, copy, false);
                backupOwed = false;
                return copy;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            warn?.Invoke($"The saved effects presets couldn't be backed up: {e.Message}");
            return null;
        }
    }
}
