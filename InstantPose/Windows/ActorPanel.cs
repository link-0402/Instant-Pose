using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The posed actor's details in the main window (R1a, moved out of the Posing window): folded sections for its own position, rotation and
/// scale, its gaze (<see cref="ActorGazes"/>), face expression (<see cref="ExpressionPanel"/>), status effects (<see cref="ActorStatuses"/>)
/// and, for a spawned actor, its spawn and companion. The place gizmos it shows (<see cref="PosingWindow.Places"/>) live only while the actor is
/// picked. Owned by the <see cref="PosingWindow"/>, which ends its gestures once a frame (<see cref="EndUntaken"/>). Framework thread only.
/// </summary>
internal sealed class ActorPanel
{
    private static readonly string[] GazeModeNames = ["Off", "Camera", "Position", "Actor"];
    private static readonly string[] GazeModeTips = ["No gaze: the game's pose.", "Follow the camera.", "Look at a point in the world.", "Look at another actor."];

    private readonly PosingWindow posing;
    private readonly ExpressionPanel expressions = new();

    // The actor's model fields: where the game has it while none is taken, held while one is.
    private Vector3 actorPosition;
    private Vector3 actorEuler;
    private Vector3 actorScale = Vector3.One;
    // An actor field was taken this frame.
    private bool actorFieldTaken;

    // The Gaze section: the actor it was last drawn for and why its last change was refused.
    private ActorId gazeFor;
    private string? gazeProblem;

    // The Status effects section: the actor it was last drawn for, why its last change was refused, and the picker's search, its filter and
    // the rows they find, found again when either changes.
    private ActorId statusFor;
    private string? statusProblem;
    private string statusSearch = string.Empty;
    private bool statusVfxOnly = true;
    private (string Search, bool VfxOnly, int Rows)? statusFoundFor;
    private StatusEntry[] statusFound = [];

    // The Spawn section: the last companion change's problem, and the companion picker's search and the entries it finds, found again when it changes.
    private string? spawnProblem;
    private string companionSearch = string.Empty;
    private string? companionFoundFor;
    private CompanionEntry[] companionFound = [];

    public ActorPanel(PosingWindow posing) => this.posing = posing;

    private PlaceGizmos Places => posing.Places;

    /// <summary>The sections, or a hint while there is no actor to pose.</summary>
    public void Draw(PoseEditor editor)
    {
        if (editor.Actor == null)
        {
            Ui.Hint("No GPose actors found yet.");
            return;
        }
        DrawActorSection(editor);
        DrawGazeSection(editor);
        expressions.Draw(editor);
        DrawStatusSection(editor);
        DrawSpawnSection(editor);
    }

    /// <summary>
    /// After every window drew: a model change whose field stopped drawing while taken (the Actor header folded, another pick, the window
    /// closed) ends, as does a face slider's drag; the place gizmo's drag ends its own.
    /// </summary>
    public void EndUntaken(PoseEditor? editor)
    {
        if (!actorFieldTaken && !Places.Dragging && editor?.ModelEditing == true)
            editor.ModelEnd();
        actorFieldTaken = false;
        expressions.EndUntaken(editor);
    }

    // ---- Actor ----

    /// <summary>
    /// The actor's model transform (Brio's <c>ModelPosingCapability</c>): its place, turn (degrees) and scale in the world, a field taken
    /// begins a change and letting go ends it as one undo step; Reset puts it back where the game had it.
    /// </summary>
    private void DrawActorSection(PoseEditor editor)
    {
        if (!ImGui.CollapsingHeader("Actor transform##actor-section"))
            return;
        // The fields follow the place gizmo's drag too.
        if (!editor.ModelEditing || Places.Dragging)
        {
            if (editor.ModelNow() is not { } now)
            {
                Ui.Hint("Can't read the actor's position right now.");
                return;
            }
            actorPosition = now.Position;
            actorEuler = BoneOffset.ToEuler(now.Rotation);
            actorScale = now.Scale;
        }
        Ui.Label("Position", "The whole actor's position in the world.");
        ModelField(editor, ImGui.DragFloat3("##actor-position", ref actorPosition, .01f, 0, 0, "%.3f"));
        Ui.Label("Rotation", "Degrees around X, Y and Z, in world axes.");
        ModelField(editor, ImGui.DragFloat3("##actor-rotation", ref actorEuler, .5f, 0, 0, "%.1f°"));
        Ui.Label("Scale");
        ModelField(editor, ImGui.DragFloat3("##actor-scale", ref actorScale, .005f, ActorTransform.MinScale, 100, "%.3f"));
        if (Ui.IconButton("actor-reset", FontAwesomeIcon.UndoAlt, "Reset to where the game placed the actor.", editor.CanChange && editor.ModelSet))
            editor.ModelReset();
        ImGui.SameLine();
        Places.Toggle($"actor:{editor.ActorIndex}", () => ActorPlace(editor), turns: true, editor.CanChange);
        var moved = editor.ModelSet ? "Moved" : "Not moved";
        UiHelpers.SameLineIfFits(ImGui.CalcTextSize(moved).X);
        ImGui.AlignTextToFramePadding();
        Ui.Hint(moved);
        if (Places.Shows($"actor:{editor.ActorIndex}") && Places.Problem is { } placeProblem)
            Ui.HintWrapped(placeProblem);
        ImGui.Separator();
    }

    /// <summary>
    /// The actor's place for the place gizmo: its model transform in the world, moved and turned through the same change its fields make (one
    /// undo step a drag), its scale kept. It goes when another actor is picked or the actor's pose stops showing.
    /// </summary>
    private PlaceTarget ActorPlace(PoseEditor editor)
    {
        var index = editor.ActorIndex;
        var address = editor.Actor?.Address ?? 0;
        return new PlaceTarget
        {
            Id = $"actor:{index}",
            Turns = true,
            Read = () => editor.ModelNow() is { } now ? (now.Position, now.Rotation) : null,
            Begin = editor.ModelBegin,
            Write = (position, rotation) => editor.ModelNow() is { } now && editor.ModelChange(now with { Position = position, Rotation = rotation })
                ? null
                : "The actor can't move right now.",
            End = editor.ModelEnd,
            Live = () => posing.Pick == ScenePick.Actor && editor.ActorIndex == index && editor.Actor?.Address == address,
        };
    }

    /// <summary>One actor field's frame: a box let go ends its change (one undo step per box), a box held begins one, even the frame a Tab moves on.</summary>
    private void ModelField(PoseEditor editor, bool changed)
    {
        if (ImGui.IsItemDeactivated())
            editor.ModelEnd();
        if (ImGui.IsItemActive())
        {
            actorFieldTaken = true;
            if (!editor.ModelEditing)
                editor.ModelBegin();
        }
        if (changed && editor.ModelEditing)
            editor.ModelChange(new ActorTransform(actorPosition, BoneOffset.FromEuler(actorEuler), actorScale));
    }

    // ---- Gaze ----

    /// <summary>
    /// The posed actor's gaze, Brio's Face Control (<c>UI/Widgets/Actor/ActorDynamicPoseWidget.cs</c>, GPL-3.0): which of the eyes, head and
    /// body follow it, and what at: nothing (the game's pose), the camera, a spot in the world (typed, or taken from the camera or ahead of the
    /// actor), or another tracked actor, Ktisis's pick (<c>Interface/Editor/Popup/ActorGazeTargetPopup.cs</c>, GPL-3.0). Instant Pose's writer
    /// turns the bones each frame (<see cref="GazeRig"/>); Clear stops it. Off, with why, outside GPose or on an actor whose skeleton lacks
    /// the bones. Not an edit: no undo step.
    /// </summary>
    private void DrawGazeSection(PoseEditor editor)
    {
        if (!ImGui.CollapsingHeader("Gaze##gaze-section"))
            return;
        if (editor.Actor is not { } actor)
            return;
        var session = editor.Session;
        var gazes = session.Gazes;
        var id = new ActorId(actor.ObjectIndex, actor.Address);
        if (gazeFor != id)
        {
            gazeFor = id;
            gazeProblem = null;
        }
        if (gazes.Refusal(id) is { } refused)
        {
            Ui.HintWrapped(refused);
            ImGui.Separator();
            return;
        }
        var gaze = gazes.Get(id) ?? new ActorGaze(GazeParts.None, GazeMode.None);

        Ui.Label("Follow", "The parts that turn toward the target.");
        // The boxes wrap under each other at the label's gutter when the pane is too narrow for the row.
        var gutter = ImGui.GetCursorPosX();
        GazePart(gazes, id, gaze, GazeParts.Eyes, "Eyes", "Turn up to 30° from where the head faces.");
        GazeNextBox(gutter, "Head");
        GazePart(gazes, id, gaze, GazeParts.Head, "Head", "Turn the neck and head, within a natural range.");
        GazeNextBox(gutter, "Body");
        GazePart(gazes, id, gaze, GazeParts.Body, "Body", "Turn the upper back a little sideways. The shoulders and arms follow.");

        var mode = (int)gaze.Mode;
        var modeStart = ImGui.GetCursorScreenPos();
        if (Ui.TabStrip("gaze-mode", GazeModeNames, ref mode))
        {
            SetGaze(gazes, id, WithMode(session, id, gaze, (GazeMode)mode));
            // Picking Position shows the spot's gizmo at once.
            if ((GazeMode)mode == GazeMode.Position && gazeProblem == null)
                Places.Show(GazePlace(editor, gazes, id));
        }
        UiHelpers.SegmentTips(modeStart, GazeModeNames, GazeModeTips);

        switch (gaze.Mode)
        {
            case GazeMode.Camera:
                Ui.HintWrapped("Follows the camera as it moves.");
                break;
            case GazeMode.Position:
            {
                var position = gaze.Position;
                ImGui.SetNextItemWidth(MathF.Max(120 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X));
                if (ImGui.DragFloat3("##gaze-position", ref position, .01f, 0, 0, "%.2f"))
                    SetGaze(gazes, id, gaze with { Position = position });
                Ui.Tooltip("The world position to look at.");
                if (Ui.IconButton("gaze-at-camera", FontAwesomeIcon.Video, "Look at where the camera is now.", session.Gaze.CameraPosition != null))
                    SetGaze(gazes, id, gaze with { Position = session.Gaze.CameraPosition ?? gaze.Position });
                ImGui.SameLine();
                if (Ui.IconButton("gaze-ahead", FontAwesomeIcon.LocationArrow, "Look at a point 1 m ahead of the actor."))
                {
                    if (session.Gaze.Ahead(id) is { } ahead)
                        SetGaze(gazes, id, gaze with { Position = ahead });
                    else
                        gazeProblem = "Can't read the actor's eyes right now.";
                }
                ImGui.SameLine();
                Places.Toggle($"gaze:{id.ObjectIndex}", () => GazePlace(editor, gazes, id), turns: false);
                if (Places.Shows($"gaze:{id.ObjectIndex}") && Places.Problem is { } placeProblem)
                    gazeProblem = placeProblem;
                break;
            }
            case GazeMode.Actor:
                DrawGazeTarget(session, gazes, id, gaze);
                break;
        }

        if (gaze.Active && gazes.AimOf(id) == null)
            Ui.HintWrapped(gaze.Mode switch
            {
                GazeMode.Camera => "Can't read the camera right now, so the gaze waits.",
                GazeMode.Actor => "Can't read the target actor right now, so the gaze waits.",
                _ => "Waiting…",
            });
        if (gaze.Active && GazeRules.Overlap(gaze.Parts, session.Edits.Snapshot, actor.ObjectIndex) is { Length: > 0 } overlap)
            Ui.HintWrapped($"The gaze also turns these edited bones: {string.Join(", ", overlap.Select(BoneNames.Readable))}. Your edits add on top.");

        if (Ui.IconButton("gaze-clear", FontAwesomeIcon.Eraser, "Stop the gaze. The eyes, head and body return to their pose.", gazes.Get(id) != null))
        {
            gazes.Clear(id);
            gazeProblem = null;
        }
        var following = gaze.Active ? $"Following: {GazeRules.Describe(gaze.Parts)}" : "No gaze";
        UiHelpers.SameLineIfFits(ImGui.CalcTextSize(following).X);
        ImGui.AlignTextToFramePadding();
        Ui.Hint(following);
        if (gazeProblem != null)
            Ui.Banner("gaze-problem", Severity.Warning, gazeProblem);
        ImGui.Separator();
    }

    /// <summary>The next part box on the same row when it fits in the pane, else on the next row at <paramref name="gutter"/>.</summary>
    private static void GazeNextBox(float gutter, string label)
    {
        var style = ImGui.GetStyle();
        var width = ImGui.GetFrameHeight() + style.ItemInnerSpacing.X + ImGui.CalcTextSize(label).X;
        var right = ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + style.ItemSpacing.X + width;
        if (right <= ImGui.GetContentRegionMax().X)
            ImGui.SameLine();
        else
            ImGui.SetCursorPosX(gutter);
    }

    /// <summary>One part's box: ticking it adds the part to the gaze, unticking takes it off.</summary>
    private void GazePart(ActorGazes gazes, ActorId id, ActorGaze gaze, GazeParts part, string label, string tip)
    {
        var on = (gaze.Parts & part) != 0;
        if (Ui.Checkbox($"{label}##gaze-{label}", ref on))
            SetGaze(gazes, id, gaze with { Parts = on ? gaze.Parts | part : gaze.Parts & ~part });
        Ui.Tooltip(tip);
    }

    /// <summary>
    /// The gaze in another mode: with no part ticked yet, the eyes and head (a body turn moves the arms too, so it is left to a tick); a spot
    /// starts ahead of the actor, then at the camera; an actor starts as your character, else the first other one.
    /// </summary>
    private static ActorGaze WithMode(PoseSession session, ActorId id, ActorGaze gaze, GazeMode mode)
    {
        var parts = gaze.Parts == GazeParts.None && mode != GazeMode.None ? GazeParts.Eyes | GazeParts.Head : gaze.Parts;
        var position = mode == GazeMode.Position && gaze.Mode != GazeMode.Position
            ? session.Gaze.Ahead(id) ?? session.Gaze.CameraPosition ?? gaze.Position
            : gaze.Position;
        var target = gaze.Target;
        if (mode == GazeMode.Actor && target == null)
        {
            var others = session.Tracker.Actors.Where(other => other.ObjectIndex != id.ObjectIndex).ToList();
            var first = others.FirstOrDefault(other => other.ObjectIndex == GPoseIndices.First) ?? others.FirstOrDefault();
            target = first != null ? new ActorId(first.ObjectIndex, first.Address) : null;
        }
        return gaze with { Parts = parts, Mode = mode, Position = position, Target = target };
    }

    /// <summary>The actor looked at: a pick from every other tracked actor, by the name the list shows.</summary>
    private void DrawGazeTarget(PoseSession session, ActorGazes gazes, ActorId id, ActorGaze gaze)
    {
        var others = session.Tracker.Actors.Where(other => other.ObjectIndex != id.ObjectIndex).ToList();
        var labels = others.Select(session.PickerLabel).ToArray();
        var index = gaze.Target is { } target ? others.FindIndex(other => other.ObjectIndex == target.ObjectIndex && other.Address == target.Address) : -1;
        ImGui.SetNextItemWidth(MathF.Max(120 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X));
        using (Ui.Disabled(others.Count == 0))
            if (Ui.Combo("##gaze-target", ref index, labels) && (uint)index < (uint)others.Count)
                SetGaze(gazes, id, gaze with { Target = new ActorId(others[index].ObjectIndex, others[index].Address) });
        Ui.Tooltip(others.Count == 0 ? "No other actors." : "The actor to look at, between its eyes.");
    }

    private void SetGaze(ActorGazes gazes, ActorId id, ActorGaze gaze) => gazeProblem = gazes.Set(id, gaze);

    /// <summary>The gaze's spot for the place gizmo: moved as the field moves it. It goes when the gaze leaves Position or another actor is picked.</summary>
    private PlaceTarget GazePlace(PoseEditor editor, ActorGazes gazes, ActorId id) => new()
    {
        Id = $"gaze:{id.ObjectIndex}",
        Read = () => gazes.Get(id) is { Mode: GazeMode.Position } gaze ? (gaze.Position, Quaternion.Identity) : null,
        Write = (position, _) => gazes.Get(id) is { } gaze ? gazes.Set(id, gaze with { Position = position }) : "The gaze is off.",
        Live = () => posing.Pick == ScenePick.Actor && editor.Actor is { } actor && actor.ObjectIndex == id.ObjectIndex && actor.Address == id.Address &&
                     gazes.Get(id)?.Mode == GazeMode.Position,
    };

    // ---- Status effects ----

    /// <summary>
    /// The posed actor's status effects, Brio's Status Effects widget (<c>UI/Widgets/Actor/StatusEffectsWidget.cs</c>, GPL-3.0): the statuses
    /// it has now, the ones Instant Pose added marked, each with a remove button (any status, as Brio's; one of the game's isn't put back). Add
    /// opens the Status sheet picker; Clear takes off the ones added here, which also come off when GPose ends and on unload. Off, with why,
    /// outside GPose or on an actor that isn't a player character or battle NPC (Brio's rule). Local only, and not an edit: no undo step.
    /// </summary>
    private void DrawStatusSection(PoseEditor editor)
    {
        if (!ImGui.CollapsingHeader("Status effects##status-section"))
            return;
        if (editor.Actor is not { } actor)
            return;
        var session = editor.Session;
        var statuses = session.Statuses;
        var id = new ActorId(actor.ObjectIndex, actor.Address);
        if (statusFor != id)
        {
            statusFor = id;
            statusProblem = null;
        }
        if (statuses.Refusal(id) is { } refused)
        {
            if (session.StatusGame.Problem != null)
                Ui.Banner("status-off", Severity.Warning, refused);
            else
                Ui.HintWrapped(refused);
            ImGui.Separator();
            return;
        }

        var list = statuses.List(id);
        if (list == null)
            Ui.Hint("Can't read the actor's status effects right now.");
        else if (list.Count == 0)
            Ui.Hint("No status effects.");
        else
            foreach (var (status, added) in list)
            {
                var name = statuses.Name(status.Id);
                if (Ui.IconButton($"status-remove-{status.Slot}", FontAwesomeIcon.Times,
                        added ? $"Remove {name}." : $"Remove {name}. It wasn't added here, so it won't be restored."))
                    statusProblem = statuses.Remove(id, status.Id, status.Slot);
                ImGui.SameLine();
                ImGui.AlignTextToFramePadding();
                ImGui.TextUnformatted($"{name} ({status.Id})");
                Ui.Tooltip(added ? "Added here. Removed when you clear it, leave GPose or unload the plugin."
                    : "From the game or another tool. Never removed automatically.");
                if (added)
                {
                    UiHelpers.SameLineIfFits(ImGui.CalcTextSize("added").X);
                    ImGui.AlignTextToFramePadding();
                    Ui.Hint("added");
                }
            }

        if (Ui.IconTextButton(FontAwesomeIcon.Plus, "Add##status-add", "Only you see added status effects."))
        {
            statusSearch = string.Empty;
            statusFoundFor = null;
            ImGui.OpenPopup("status-picker");
        }
        ImGui.SameLine();
        var ours = statuses.Ours(id).Count;
        if (Ui.IconButton("status-clear", FontAwesomeIcon.Eraser, "Remove the status effects added here.", ours > 0))
        {
            statuses.RemoveOurs(id);
            statusProblem = null;
        }
        var addedText = ours > 0 ? $"{ours} added here" : "None added here";
        UiHelpers.SameLineIfFits(ImGui.CalcTextSize(addedText).X);
        ImGui.AlignTextToFramePadding();
        Ui.Hint(addedText);
        DrawStatusPicker(session, id);
        if (statusProblem != null)
            Ui.Banner("status-problem", Severity.Warning, statusProblem);
        ImGui.Separator();
    }

    /// <summary>
    /// The status picker (Brio's <c>UI/Controls/Selectors/StatusEffectSelector.cs</c>, GPL-3.0): the Status sheet's rows with a status category,
    /// by name and id, searched by either, with Brio's "a visual effect only" filter on at first. The sheet is read on first use.
    /// </summary>
    private void DrawStatusPicker(PoseSession session, ActorId id)
    {
        if (!ImGui.BeginPopup("status-picker"))
            return;
        posing.CloseOnEscape();
        var scale = Theme.Current.Metrics.Scale;
        if (session.StatusSheet.Load() is not { } rows)
        {
            Ui.Hint("Loading…");
            ImGui.EndPopup();
            return;
        }
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(260 * scale);
        Ui.SearchBox("##status-search", ref statusSearch, "Search by name or ID");
        Ui.Checkbox("Visible effects only##status-vfx", ref statusVfxOnly);
        Ui.Tooltip("Only effects that show something on the actor.");
        if (statusFoundFor != (statusSearch, statusVfxOnly, rows.Count))
        {
            statusFoundFor = (statusSearch, statusVfxOnly, rows.Count);
            statusFound = [.. StatusCatalog.Search(rows, statusSearch, statusVfxOnly)];
        }
        if (session.StatusSheet.Problem is { } problem)
            Ui.HintWrapped($"Couldn't read the status list: {problem}");
        if (ImGui.BeginChild("##status-list", new Vector2(260 * scale, 300 * scale)))
        {
            // The sheet has thousands of rows: only the ones in view are drawn.
            var clipper = ImGui.ImGuiListClipper();
            try
            {
                clipper.Begin(statusFound.Length, -1);
                while (clipper.Step())
                    for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                    {
                        var entry = statusFound[i];
                        if (ImGui.Selectable($"{entry.Name} ({entry.Id})##status-{entry.Id}"))
                        {
                            statusProblem = session.Statuses.Add(id, entry.Id);
                            ImGui.CloseCurrentPopup();
                        }
                    }
                clipper.End();
            }
            finally
            {
                clipper.Destroy();
            }
        }
        ImGui.EndChild();
        ImGui.EndPopup();
    }

    // ---- Spawn ----

    /// <summary>
    /// The posed actor's spawn, when Instant Pose spawned it: where it came from (a preset, a copy from the world, its collection, its notes),
    /// and its minion, mount or ornament (Brio's <c>CompanionWidget</c> and <c>CompanionSelector</c>, GPL-3.0): a button saying what it has out,
    /// opening a picker with a search, None and every minion, mount and ornament by name; disabled, with why, where the rules don't allow it.
    /// </summary>
    private void DrawSpawnSection(PoseEditor editor)
    {
        if (posing.Roster is not { } roster || roster.Row(editor.ActorIndex) is not { Spawn: { } spawn } row)
            return;
        if (!ImGui.CollapsingHeader("Spawned actor##spawn-section"))
            return;
        var session = editor.Session;
        if (spawn.Preset != null)
            Ui.Hint(session.Presets.Find(spawn.Preset.Value) is { } preset ? $"From the preset {preset.Name}" : "From a deleted preset");
        if (spawn.World is { } world)
            Ui.HintWrapped($"Copied from {ShownNames.World(world.Name, world.Kind, world.ObjectIndex, roster.HidePlayerNames)} ({WorldSources.Label(world.Kind)})");
        if (spawn.Collection != null)
            Ui.HintWrapped($"Penumbra collection: {spawn.Collection}");
        foreach (var note in spawn.Notes)
            Ui.HintWrapped(note);

        var refused = roster.Refusal(row, ActorAction.Companion);
        Ui.Label("Companion", "A minion, mount or ornament. Needs Reserve companion on when the actor is spawned.");
        var shown = spawn.CompanionPending is { } pending ? $"Setting up {roster.Companions.Describe(pending)}" : roster.Companions.Describe(spawn.Companions);
        using (Ui.Disabled(refused != null))
            if (ImGui.Button($"{shown}##companion-open"))
            {
                companionSearch = string.Empty;
                companionFoundFor = null;
                ImGui.OpenPopup("companion");
            }
        if (refused != null)
            Ui.Tooltip(refused);
        if (spawnProblem != null)
            Ui.Banner("spawn-problem", Severity.Warning, spawnProblem);
        DrawCompanionPicker(roster, row);
        ImGui.Separator();
    }

    private void DrawCompanionPicker(ActorRoster roster, ActorRow row)
    {
        if (!ImGui.BeginPopup("companion"))
            return;
        posing.CloseOnEscape();
        if (ImGui.IsWindowAppearing())
            ImGui.SetKeyboardFocusHere();
        var scale = Theme.Current.Metrics.Scale;
        ImGui.SetNextItemWidth(260 * scale);
        Ui.SearchBox("##companion-search", ref companionSearch, "Search minions, mounts and ornaments");
        if (companionFoundFor != companionSearch)
        {
            companionFoundFor = companionSearch;
            var search = companionSearch.Trim();
            companionFound = [.. roster.Companions.Entries.Where(entry => search.Length == 0 ||
                entry.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                CompanionCatalog.KindName(entry.Kind).Contains(search, StringComparison.OrdinalIgnoreCase))];
        }
        var now = row.Spawn?.Companions ?? default;
        if (ImGui.BeginChild("##companion-list", new Vector2(260 * scale, 300 * scale)))
        {
            if (ImGui.Selectable("None##companion-none", !now.Any))
            {
                spawnProblem = roster.SetCompanion(row.Index, CompanionKind.None, 0);
                ImGui.CloseCurrentPopup();
            }
            foreach (var entry in companionFound)
            {
                if (ImGui.Selectable($"{entry.Name} ({CompanionCatalog.KindName(entry.Kind)})##{entry.Kind}{entry.Id}", now.Id(entry.Kind) == entry.Id))
                {
                    spawnProblem = roster.SetCompanion(row.Index, entry.Kind, entry.Id);
                    ImGui.CloseCurrentPopup();
                }
            }
        }
        ImGui.EndChild();
        ImGui.EndPopup();
    }
}
