using System.Text.Json.Nodes;
using InstantPose.Posing;
using InstantPose.Windows;

namespace InstantPose.Testing;

/// <summary>
/// The pose file tool: reads a .pose and says what it holds, imports one through the pose file panel's own preview (the window and the
/// panel open, so the preview lives as it does for the mouse), changes the options, applies or cancels, and saves the actor's pose.
/// </summary>
internal sealed partial class BridgeTools
{
    /// <summary>Runs on the bridge's worker thread: imports and saves wait for the writer's copies and the preview.</summary>
    private JsonNode FileTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "state";
        switch (action)
        {
            case "parse":
            {
                var path = String(arguments, "path") ?? throw new ArgumentException("Give the file's path.");
                return FileSummary(path, Read(path));
            }
            case "import":
            {
                var path = String(arguments, "path") ?? throw new ArgumentException("Give the file's path.");
                var file = Read(path);
                var preview = arguments["preview"] is not JsonValue value || !value.TryGetValue<bool>(out var wanted) || wanted;
                OnFramework(() =>
                {
                    window.ShowImport();
                    editor.Refresh();
                    // Seen now, so a tick before the panel's first draw doesn't drop the import as unshown.
                    import.Seen();
                    // The tool's options aren't saved: the user's stay as they set them (reset_options drops the tool's).
                    if (arguments["options"] is JsonObject options)
                        import.SetOptions(OptionsOf(options, import.Options), persist: false);
                    import.Take(path, file);
                    return true;
                });
                // The panel draws, watches the body's partials and begins the preview once they are copied.
                var begun = AwaitImport(() => !import.Pending);
                var message = OnFramework(() =>
                {
                    if (!begun)
                        return "The preview hasn't begun; is GPose on and the window drawing?";
                    // Applied on select, refused, or dropped with the panel.
                    if (!import.Previewing)
                        return import.Message ?? "The preview didn't begin; is GPose on and the window drawing?";
                    if (preview)
                        return "Previewing.";
                    import.Apply();
                    return import.Message;
                });
                return OnFramework(() => FileState(message));
            }
            case "options":
            {
                var options = arguments["options"] as JsonObject ?? throw new ArgumentException("Give the options.");
                var message = OnFramework(() =>
                {
                    import.SetOptions(OptionsOf(options, import.Options), persist: false);
                    return import.Previewing ? "Options set; the preview was sent again." : "Options set.";
                });
                return OnFramework(() => FileState(message));
            }
            case "restart":
            {
                var restarted = OnFramework(() =>
                {
                    window.ShowImport();
                    import.Seen();
                    return import.Restart();
                });
                if (!restarted)
                    return OnFramework(() => FileState("Nothing to preview again: no file, or the preview is open."));
                AwaitImport(() => import.Previewing || !import.Pending);
                return OnFramework(() => FileState(import.Previewing ? "Previewing." : "The preview hasn't begun."));
            }
            case "apply":
                return OnFramework(() => FileState(import.Apply() || import.Previewing ? import.Message : "No preview is open."));
            case "reset_options":
                return OnFramework(() =>
                {
                    import.DropUnsaved();
                    return FileState("Back to the saved options.");
                });
            case "cancel":
                return OnFramework(() => FileState(import.Cancel() ? "Cancelled; the pose is back as it was." : "No preview is open."));
            case "export":
            {
                var path = String(arguments, "path") ?? throw new ArgumentException("Give the file's path.");
                var body = OnFramework(() =>
                {
                    window.ShowImport();
                    editor.Refresh();
                    // Seen now, so a tick before the panel's first draw doesn't drop the import as unshown.
                    import.Seen();
                    return editor.Actor != null ? new PartialKey(editor.ActorIndex, SkeletonSlot.Body, 0) : (PartialKey?)null;
                }) ?? throw new ArgumentException("No actor is tracked.");
                // The panel watches the body's partials from its first draw; their copies come the frame after.
                framework.DelayTicks(2).GetAwaiter().GetResult();
                AwaitCapture(body);
                // The tool's saves don't move the dialogs' folder.
                var problem = OnFramework(() => import.Export(path, remember: false));
                if (problem != null)
                    throw new ArgumentException(problem);
                var node = FileSummary(path, Read(path));
                node["message"] = OnFramework(() => import.Message);
                return node;
            }
            case "state":
                return OnFramework(() => FileState(null));
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }

    private static PoseFile Read(string path)
    {
        try
        {
            return PoseFiles.Parse(File.ReadAllBytes(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new ArgumentException(e.Message);
        }
    }

    /// <summary>Waits up to thirty frames for <paramref name="done"/>, checked on the framework thread; false when it never was.</summary>
    private bool AwaitImport(Func<bool> done)
    {
        for (var tries = 0; tries < 30; tries++)
        {
            framework.DelayTicks(1).GetAwaiter().GetResult();
            if (OnFramework(done))
                return true;
        }
        return false;
    }

    /// <summary>The options given over <paramref name="current"/>: each field kept when not given; position "auto" (or null) for the default.</summary>
    private static ImportOptions OptionsOf(JsonObject options, ImportOptions current)
    {
        bool? Flag(string name) => options[name] is JsonValue value && value.TryGetValue<bool>(out var on) ? on : null;
        var next = current with
        {
            Rotation = Flag("rotation") ?? current.Rotation,
            Scale = Flag("scale") ?? current.Scale,
            SelectedBones = Flag("selected_bones") ?? current.SelectedBones,
            Descendants = Flag("descendants") ?? current.Descendants,
            Anchors = Flag("anchors") ?? current.Anchors,
            ExcludeEars = Flag("exclude_ears") ?? current.ExcludeEars,
            FaceGuard = Flag("face_guard") ?? current.FaceGuard,
            ApplyOnSelect = Flag("apply_on_select") ?? current.ApplyOnSelect,
        };
        if (options.ContainsKey("position"))
            next = next with { Position = Flag("position") };
        if (String(options, "mode") is { } mode)
            next = next with
            {
                Mode = Enum.TryParse<ImportMode>(mode, true, out var parsed) && Enum.IsDefined(parsed) ? parsed : throw new ArgumentException($"Unknown mode '{mode}'."),
            };
        if (options["left_out"] is JsonArray leftOut)
            next = next with { LeftOut = [.. leftOut.Select(id => id?.GetValue<string>() ?? string.Empty).Where(id => id.Length > 0)] };
        return next;
    }

    /// <summary>What a file holds, in a few lines.</summary>
    private static JsonObject FileSummary(string path, PoseFile file) => new()
    {
        ["path"] = path,
        ["tool"] = file.Tool,
        ["typeName"] = file.TypeName,
        ["fileVersion"] = file.FileVersion,
        ["bones"] = file.Bones.Count,
        ["sample"] = new JsonArray(file.Bones.Keys.Order(StringComparer.Ordinal).Take(8).Select(name => (JsonNode)JsonValue.Create(name)).ToArray()),
        ["slots"] = new JsonObject
        {
            ["mainHand"] = file.MainHand.Count,
            ["offHand"] = file.OffHand.Count,
            ["prop"] = file.Prop.Count,
            ["ornament"] = file.Ornament.Count,
        },
        ["modelDifference"] = file.ModelDifference is { } difference ? Transform(difference) : null,
        ["modelAbsolute"] = file.ModelAbsoluteValues is { } absolute ? Transform(absolute) : null,
        ["legacy"] = file.Position != null || file.Rotation != null || file.Scale != null,
        ["modelId"] = file.ModelId,
        ["raceSexId"] = file.RaceSexId,
        ["faceId"] = file.FaceId,
        ["gameVersion"] = file.GameVersion,
        ["author"] = file.Author,
        ["tags"] = file.Tags.Length,
        ["image"] = file.Base64Image?.Length,
    };

    /// <summary>The panel's state and the actor's edits, in a few lines.</summary>
    private JsonObject FileState(string? message)
    {
        var options = import.Options;
        var group = session.Gestures.Group;
        return new JsonObject
        {
            ["message"] = message,
            ["panelMessage"] = import.Message,
            ["path"] = import.Path,
            ["bones"] = import.File?.Bones.Count,
            ["loading"] = import.Loading,
            ["error"] = import.Error,
            ["previewing"] = import.Previewing,
            ["pending"] = import.Pending,
            ["group"] = group == null ? null : $"{group.Members.Count} partials, {group.Members.Sum(member => member.Updates)} updates{(group.Yields ? ", a preview" : string.Empty)}",
            ["options"] = new JsonObject
            {
                ["rotation"] = options.Rotation,
                ["position"] = options.Position,
                ["scale"] = options.Scale,
                ["mode"] = options.Mode.ToString(),
                ["selectedBones"] = options.SelectedBones,
                ["descendants"] = options.Descendants,
                ["anchors"] = options.Anchors,
                ["excludeEars"] = options.ExcludeEars,
                ["faceGuard"] = options.FaceGuard,
                ["leftOut"] = new JsonArray(options.LeftOut.Select(id => (JsonNode)JsonValue.Create(id)).ToArray()),
                ["applyOnSelect"] = options.ApplyOnSelect,
            },
            ["positions"] = import.Plan?.Positions,
            ["otherProportions"] = import.Plan?.OtherProportions,
            ["faceGuarded"] = import.Plan?.FaceGuarded,
            ["missing"] = import.Plan?.Missing,
            ["notes"] = new JsonArray((import.Plan?.Notes ?? []).Select(note => (JsonNode)JsonValue.Create(note)).ToArray()),
            ["undo"] = editor.UndoCount,
            ["redo"] = editor.RedoCount,
            ["actorEdits"] = editor.ActorIndex >= 0 ? EditStore.ActorEdits(session.Edits.Snapshot, editor.ActorIndex).Length : 0,
        };
    }
}
