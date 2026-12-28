using System.Text.Json.Nodes;
using InstantPose.Posing;
using InstantPose.Windows;

namespace InstantPose.Testing;

/// <summary>
/// The pose file tool: reads a .pose, .cmp or .livepose and says what it holds, imports one, the clipboard's text, Brio's A-pose or
/// T-pose, another actor's pose or the last import again through the pose file panel's own preview (the window and the panel open, so the
/// preview lives as it does for the mouse), changes the options and the importer presets, applies or cancels, stashes the actor's edits
/// and gives them back, and saves the actor's pose to a file (with Brio's metadata) or as clipboard text. Nothing it changes is saved to the
/// user's configuration, and it never touches the real clipboard.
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
                return FileSummary(path, ReadSource(path));
            }
            case "import":
            {
                var path = String(arguments, "path") ?? throw new ArgumentException("Give the file's path.");
                var source = ReadSource(path);
                return Preview(arguments, () => import.Take(source, path));
            }
            case "clipboard_import":
            {
                var text = String(arguments, "text") ?? throw new ArgumentException("Give the clipboard's text.");
                return Preview(arguments, () => import.Paste(text));
            }
            case "builtin":
            {
                var name = String(arguments, "pose")?.ToLowerInvariant() switch
                {
                    "a" or "apose" or "a-pose" => BuiltInPoses.APose,
                    "t" or "tpose" or "t-pose" => BuiltInPoses.TPose,
                    _ => throw new ArgumentException("Give pose a or t."),
                };
                return Preview(arguments, () => import.LoadBuiltIn(name));
            }
            case "character":
            {
                var index = Int(arguments, "object_index") ?? throw new ArgumentException("Give the actor's object_index.");
                return Preview(arguments, () =>
                {
                    if (!import.LoadActor(index))
                        throw new ArgumentException($"Actor {index} isn't tracked.");
                });
            }
            case "reapply":
                return Preview(arguments, () =>
                {
                    if (!import.Reapply())
                        throw new ArgumentException("The actor has no import to reapply.");
                });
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
                    return OnFramework(() => FileState("Nothing to preview again: no source, or the preview is open."));
                AwaitImport(() => import.Previewing || !import.Pending);
                return OnFramework(() => FileState(import.Previewing ? "Previewing." : "The preview hasn't begun."));
            }
            case "apply":
                return OnFramework(() => FileState(import.Apply() || import.Previewing ? import.Message : "No preview is open."));
            case "reset_options":
                return OnFramework(() =>
                {
                    // The settings first: the options worked out again are the user's.
                    var released = ReleaseSettings();
                    import.DropUnsaved();
                    browser.Library.DropUnsaved();
                    return FileState("Back to the saved options, presets, library folders and favourites" + (released ? "; the settings hold released." : "."));
                });
            case "cancel":
                return OnFramework(() => FileState(import.Cancel() ? "Cancelled; the pose is back as it was." : "No preview is open."));
            case "stash":
                return OnFramework(() =>
                {
                    editor.Refresh();
                    if (editor.Actor == null)
                        return FileState("No actor to stash.");
                    import.StashEdits();
                    return FileState(import.Message);
                });
            case "unstash":
                return OnFramework(() =>
                {
                    editor.Refresh();
                    if (!import.HasStash)
                        return FileState("The actor has no stash.");
                    import.LoadStash();
                    return FileState(import.Message);
                });
            case "presets":
                return OnFramework(() => FileState(null));
            case "preset_apply":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("Give the preset's name.");
                return OnFramework(() => import.ApplyPreset(name, persist: false)
                    ? FileState(import.Message)
                    : throw new ArgumentException($"There is no preset '{name}'."));
            }
            case "preset_save":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("Give the preset's name.");
                return OnFramework(() => FileState($"Saved preset '{import.SavePreset(name, persist: false)}'."));
            }
            case "preset_rename":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("Give the preset's name.");
                var to = String(arguments, "new_name") ?? throw new ArgumentException("Give the new name.");
                return OnFramework(() => import.RenamePreset(name, to, persist: false) is { } problem
                    ? throw new ArgumentException(problem)
                    : FileState($"Renamed preset '{name}'."));
            }
            case "preset_delete":
            {
                var name = String(arguments, "name") ?? throw new ArgumentException("Give the preset's name.");
                return OnFramework(() => import.DeletePreset(name, persist: false)
                    ? FileState($"Deleted preset '{name}'.")
                    : throw new ArgumentException($"There is no saved preset '{name}'."));
            }
            case "export":
            {
                var path = String(arguments, "path") ?? throw new ArgumentException("Give the file's path.");
                var metadata = arguments["metadata"] is JsonObject details ? MetadataOf(details) : null;
                AwaitBody();
                // The tool's saves don't move the dialogs' folder.
                var problem = OnFramework(() => import.Export(path, metadata, remember: false));
                if (problem != null)
                    throw new ArgumentException(problem);
                var node = FileSummary(path, ReadSource(path));
                node["message"] = OnFramework(() => import.Message);
                return node;
            }
            case "clipboard_export":
            {
                AwaitBody();
                string? problem = null;
                var text = OnFramework(() => import.ClipboardText(out problem));
                if (text == null)
                    throw new ArgumentException(problem ?? "The pose wasn't copied.");
                var node = FileSummary("Clipboard", ImportSource.Of(PoseClipboard.Decode(text), "Clipboard"));
                node["text"] = text;
                node["message"] = OnFramework(() => import.Message);
                return node;
            }
            case "state":
                return OnFramework(() => FileState(null));
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }

    /// <summary>
    /// Opens the panel, sets the given options, starts a source with <paramref name="start"/>, and waits until it is read and its preview
    /// begun; preview false applies it at once.
    /// </summary>
    private JsonNode Preview(JsonObject arguments, Action start)
    {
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
            start();
            return true;
        });
        // The source is read (on a task, or another actor's pose over a few frames), then the panel draws, watches the body's partials and
        // begins the preview once they are copied.
        var begun = AwaitImport(() => !import.Loading && !import.Pending, 90);
        var message = OnFramework(() =>
        {
            if (!begun)
                return "The preview hasn't begun; is GPose on and the window drawing?";
            if (import.Error != null)
                return $"The source couldn't be read: {import.Error}";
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

    /// <summary>
    /// Opens the panel so it watches the actor's body, weapons and props (<see cref="ImportPreview.PoseKeys"/>), and waits for the writer's
    /// copies (exports need the final pose).
    /// </summary>
    private void AwaitBody()
    {
        var keys = OnFramework(() =>
        {
            window.ShowImport();
            editor.Refresh();
            // Seen now, so a tick before the panel's first draw doesn't drop the import as unshown.
            import.Seen();
            return editor.Actor is { } actor ? ImportPreview.PoseKeys(actor).ToArray() : null;
        }) ?? throw new ArgumentException("No actor is tracked.");
        // The panel watches the partials from its first draw; their copies come the frame after.
        framework.DelayTicks(2).GetAwaiter().GetResult();
        foreach (var key in keys)
            AwaitCapture(key);
    }

    /// <summary>A .pose, .cmp or .livepose as the panel reads it, by its extension.</summary>
    private static ImportSource ReadSource(string path)
    {
        try
        {
            if (new FileInfo(path).Length > PoseFiles.MaximumBytes)
                throw new InvalidDataException("The file is too large for a pose.");
            return ImportPreview.Parse(Path.GetFileName(path), File.ReadAllBytes(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            throw new ArgumentException(e.Message);
        }
    }

    /// <summary>Brio's metadata from the tool's object: author, version, tags (an array or comma separated), description, image (a PNG or JPEG's path).</summary>
    private static PoseMetadata MetadataOf(JsonObject details)
    {
        var tags = details["tags"] is JsonArray array
            ? [.. array.Select(tag => tag?.GetValue<string>()?.Trim() ?? string.Empty).Where(tag => tag.Length > 0)]
            : PoseFiles.SplitTags(String(details, "tags") ?? string.Empty);
        string? image = null;
        if (String(details, "image") is { } imagePath)
        {
            byte[] bytes;
            try
            {
                if (new FileInfo(imagePath).Length > PoseFiles.MaximumImageBytes)
                    throw new ArgumentException($"The picture is larger than {PoseFiles.MaximumImageBytes / (1024 * 1024)} MB.");
                bytes = File.ReadAllBytes(imagePath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                throw new ArgumentException(e.Message);
            }
            if (PoseFiles.ImageProblem(bytes) is { } problem)
                throw new ArgumentException(problem);
            image = Convert.ToBase64String(bytes);
        }
        return new PoseMetadata(String(details, "author"), String(details, "version"), String(details, "description"), tags, image);
    }

    /// <summary>Waits up to <paramref name="frames"/> frames for <paramref name="done"/>, checked on the framework thread; false when it never was.</summary>
    private bool AwaitImport(Func<bool> done, int frames = 30)
    {
        for (var tries = 0; tries < frames; tries++)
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
            FitToBody = Flag("fit_to_body") ?? current.FitToBody,
            SelectedBones = Flag("selected_bones") ?? current.SelectedBones,
            Descendants = Flag("descendants") ?? current.Descendants,
            Anchors = Flag("anchors") ?? current.Anchors,
            ExcludeEars = Flag("exclude_ears") ?? current.ExcludeEars,
            FaceGuard = Flag("face_guard") ?? current.FaceGuard,
            ApplyOnSelect = Flag("apply_on_select") ?? current.ApplyOnSelect,
            Weapons = Flag("weapons") ?? current.Weapons,
            Prop = Flag("prop") ?? current.Prop,
            Ornament = Flag("ornament") ?? current.Ornament,
            ModelTransform = Flag("actor_transform") ?? current.ModelTransform,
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

    private static JsonArray SlotNames(IEnumerable<SkeletonSlot> slots) => new(slots.Select(slot => (JsonNode)JsonValue.Create(slot.ToString())).ToArray());

    /// <summary>What a source holds, in a few lines.</summary>
    private static JsonObject FileSummary(string path, ImportSource source)
    {
        var file = source.File;
        return new JsonObject
        {
            ["path"] = path,
            ["kind"] = source.Kind.ToString(),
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
            ["writtenSlots"] = SlotNames(ImportChoice.OtherSlots.Where(slot => file.SlotBones(slot).Count > 0)),
            ["modelDifference"] = file.ModelDifference is { } difference ? Transform(difference) : null,
            ["modelAbsolute"] = file.ModelAbsoluteValues is { } absolute ? Transform(absolute) : null,
            ["legacy"] = file.Position != null || file.Rotation != null || file.Scale != null,
            ["modelId"] = file.ModelId,
            ["raceSexId"] = file.RaceSexId,
            ["faceId"] = file.FaceId,
            ["gameVersion"] = file.GameVersion,
            ["author"] = file.Author,
            ["version"] = file.Version,
            ["description"] = file.Description,
            ["tags"] = new JsonArray(file.Tags.Select(tag => (JsonNode)JsonValue.Create(tag)).ToArray()),
            ["image"] = file.Base64Image?.Length,
            ["liveBones"] = source.Live?.Length,
            ["sourceNotes"] = new JsonArray(source.Notes.Select(note => (JsonNode)JsonValue.Create(note)).ToArray()),
        };
    }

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
            ["source"] = import.Source?.Kind.ToString(),
            ["label"] = import.Label,
            ["forced"] = import.Source?.Forced,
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
                ["fitToBody"] = options.FitToBody,
                ["mode"] = options.Mode.ToString(),
                ["selectedBones"] = options.SelectedBones,
                ["descendants"] = options.Descendants,
                ["anchors"] = options.Anchors,
                ["excludeEars"] = options.ExcludeEars,
                ["faceGuard"] = options.FaceGuard,
                ["leftOut"] = new JsonArray(options.LeftOut.Select(id => (JsonNode)JsonValue.Create(id)).ToArray()),
                ["applyOnSelect"] = options.ApplyOnSelect,
                ["weapons"] = options.Weapons,
                ["prop"] = options.Prop,
                ["ornament"] = options.Ornament,
                ["actorTransform"] = options.ModelTransform,
            },
            // The slots the file poses, the actor's out now, the ones the import takes, and the open group's partials by slot.
            ["fileSlots"] = import.File is { } file ? SlotNames(ImportChoice.OtherSlots.Where(slot => file.SlotBones(slot).Count > 0)) : null,
            ["liveSlots"] = editor.Actor is { } actor ? SlotNames(ImportChoice.OtherSlots.Where(slot => actor.Slots[(int)slot].DrawObject != 0)) : null,
            ["slotsTaken"] = import.Plan is { } taken ? SlotNames(taken.Slots) : null,
            ["groupSlots"] = group == null ? null : SlotNames(group.Members.Select(member => member.Key.Slot).Where(slot => slot != SkeletonSlot.Body).Distinct()),
            ["modelDifference"] = import.Plan?.ModelDifference is { } difference ? Transform(difference) : null,
            ["modelProblem"] = import.ModelProblem,
            ["leftOut"] = import.LeftOut,
            ["actorModel"] = editor.ActorIndex >= 0 && session.Transforms.Get(editor.ActorIndex) is { } model
                ? new JsonObject { ["original"] = Transform(model.Original.AsMotion()), ["value"] = Transform(model.Value.AsMotion()) }
                : null,
            ["presets"] = new JsonArray(ImportPresets.Names(import.Presets).Select(name => (JsonNode)JsonValue.Create(name)).ToArray()),
            ["canReapply"] = import.CanReapply,
            ["reapplied"] = import.Reapplied,
            ["stash"] = import.HasStash,
            ["positions"] = import.Plan?.Positions,
            ["otherProportions"] = import.Plan?.OtherProportions,
            ["fittedBody"] = import.Plan?.FitBody,
            ["faceGuarded"] = import.Plan?.FaceGuarded,
            ["missing"] = import.Plan?.Missing,
            ["notes"] = new JsonArray((import.Plan?.Notes ?? []).Select(note => (JsonNode)JsonValue.Create(note)).ToArray()),
            ["undo"] = editor.UndoCount,
            ["redo"] = editor.RedoCount,
            ["actorEdits"] = editor.ActorIndex >= 0 ? EditStore.ActorEdits(session.Edits.Snapshot, editor.ActorIndex).Length : 0,
        };
    }
}
