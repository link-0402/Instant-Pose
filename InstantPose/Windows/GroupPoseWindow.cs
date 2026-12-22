using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.ImGuiFileDialog;
using Dalamud.Interface.Windowing;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The group pose window, opened by the pose library: a group pose clicked there, its people beside the picked actors in the order they were
/// picked, with a swap between neighbours and what to take (<see cref="GroupPoseLoader"/>); or "Save group pose...", the picked actors with a
/// name and a thumbnail, saved in the folder the library showed (<see cref="GroupPoseActions.Save"/>). It stays open while actors are picked in
/// the main window, which it follows. Its open state isn't saved. Framework thread only, but for the file read, which runs on a task.
/// </summary>
internal sealed class GroupPoseWindow : ToolWindow
{
    private readonly PosingWindow posing;
    private readonly EscapeGuard escape;
    private readonly FileDialogManager dialogs = new();

    // The group pose read, waiting for its actors, or the folder a save goes into.
    private Task<GroupPoseRead>? reading;
    private string readingName = string.Empty;
    private (GroupPose Group, string Name, GroupAssignment Actors)? open;
    private string? folder;
    private string? problem;
    private bool move = true;
    private bool expressions = true;
    // The save's name, its thumbnail in base64 with the file's name, and the file waiting for Overwrite.
    private string saveName = string.Empty;
    private string? image;
    private string? imageName;
    private string? confirmReplace;
    // Whether this group pose was loaded or saved from here, so its result shows and not the last one's.
    private bool started;

    public GroupPoseWindow(PosingWindow posing, ShortcutKeys keys)
        : base("Group pose###instantpose-group-pose")
    {
        this.posing = posing;
        escape = new EscapeGuard(keys, () => posing.EscapeRanThisFrame);
        Size = new Vector2(340, 320);
        SizeCondition = ImGuiCond.FirstUseEver;
        SizeConstraints = new WindowSizeConstraints { MinimumSize = new Vector2(300, 200), MaximumSize = new Vector2(float.MaxValue, float.MaxValue) };
    }

    /// <summary>The saves and loads, once the posing core has started.</summary>
    public GroupPoseActions? Groups { get; set; }

    /// <summary>Reads the group pose at <paramref name="path"/> and shows who takes which pose.</summary>
    public void Open(string path)
    {
        Reset();
        readingName = Path.GetFileNameWithoutExtension(path);
        reading = Task.Run(() => GroupPoses.ReadFile(path));
        Show();
    }

    /// <summary>Shows the picked actors to save in <paramref name="into"/>.</summary>
    public void OpenSave(string into)
    {
        Reset();
        folder = into;
        Show();
    }

    private void Reset()
    {
        reading = null;
        open = null;
        folder = null;
        problem = null;
        confirmReplace = null;
        started = false;
        (image, imageName) = (null, null);
    }

    private void Show()
    {
        IsOpen = true;
        BringToFront();
    }

    protected override void DrawContent()
    {
        RespectCloseHotkey = escape.Respect(EscapeGuard.PopupFocused() || posing.EscapeStillToRun());
        posing.ShareKeyboard();
        PollRead();
        if (Groups is not { } groups)
            Ui.EmptyState(FontAwesomeIcon.UserFriends, "Loading…");
        else if (folder != null)
            DrawSave(groups, folder);
        else if (open is { } group)
            DrawLoad(groups, group.Group, group.Name, group.Actors);
        else if (reading != null)
            Ui.Spinner();
        else if (problem == null)
            Ui.EmptyState(FontAwesomeIcon.UserFriends, "No group pose", "Pick one in the pose library.");
        if (problem != null)
            Ui.Banner("group-pose-problem", Severity.Error, problem);
        dialogs.Draw();
    }

    private void PollRead()
    {
        if (reading is not { IsCompleted: true } done)
            return;
        reading = null;
        var read = done.IsCompletedSuccessfully ? done.Result : new GroupPoseRead(null, $"The group pose can't be read: {done.Exception?.InnerException?.Message}");
        problem = read.Problem;
        if (read.Group is { } group)
            open = (group, readingName, new GroupAssignment(group.People.Count));
    }

    // ---- Load ----

    private void DrawLoad(GroupPoseActions groups, GroupPose group, string name, GroupAssignment assignment)
    {
        var picked = groups.Picked();
        var free = picked.Where(actor => !groups.Theirs(actor)).ToList();
        assignment.Follow(free);

        Ui.SectionHeader(name, $"{group.People.Count} people");
        for (var i = 0; i < group.People.Count; i++)
        {
            ImGui.PushID(i);
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted($"{i + 1}");
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            if (assignment.Actors[i] is { } actor)
                ImGui.TextUnformatted(groups.Name(actor));
            else
                Ui.Hint("No actor yet");
            if (i < group.People.Count - 1)
            {
                Ui.AlignRight(ImGui.GetFrameHeight());
                var swaps = assignment.Actors[i] != null && assignment.Actors[i + 1] != null;
                if (Ui.IconButton("swap", FontAwesomeIcon.ExchangeAlt, swaps ? "Swap with the next actor" : "Pick both actors first.", swaps) && swaps)
                    assignment.Swap(i, i + 1);
            }
            // On its own line: a name and the body's don't fit side by side in a narrow window.
            if (GroupPoses.BodyLabel(group.People[i].Pose) is { } body)
            {
                ImGui.Indent();
                Ui.Hint($"Saved on {body}");
                ImGui.Unindent();
            }
            ImGui.PopID();
        }

        var missing = GroupAssignment.MissingText(assignment.Missing);
        if (missing != null)
            Ui.HintWrapped(missing);
        else if (free.Count > group.People.Count)
            Ui.HintWrapped($"Only the first {group.People.Count} picked actors are used.");
        if (free.Count < picked.Count)
            Ui.HintWrapped("Actors other GPose Together members control are skipped.");

        ImGui.Spacing();
        Ui.Checkbox("Move the actors", ref move);
        Ui.Tooltip("Place the others around the first actor, as saved.");
        Ui.Checkbox("Expressions", ref expressions);
        Ui.Tooltip("Change the actors' faces too.");
        ImGui.Spacing();

        var refused = groups.Loader.Running ? "Still loading a group pose." : groups.Saving ? "Still saving the group pose." : missing ?? groups.Refusal;
        using (Ui.Disabled(refused != null))
            if (Ui.PrimaryButton("Load##group-pose-load", enabled: refused == null) && refused == null)
                started = (problem = groups.Loader.Start(group, [.. assignment.Actors.Select(actor => actor!.Value)], move, expressions, name)) == null;
        Ui.Tooltip(refused ?? "Pose these actors.");
        DrawResult(groups.Loader.Running, groups.Loader.Message, groups.Loader.Problem);
    }

    // ---- Save ----

    private void DrawSave(GroupPoseActions groups, string into)
    {
        var picked = groups.Picked();
        Ui.SectionHeader("Save group pose", $"{picked.Count} {(picked.Count == 1 ? "actor" : "actors")}");
        for (var i = 0; i < picked.Count; i++)
            ImGui.TextUnformatted($"{i + 1}  {groups.Name(picked[i])}");
        Ui.HintWrapped("The first actor is the centre. Pick the actors in another order to change it.");

        ImGui.Spacing();
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        ImGui.InputTextWithHint("##group-pose-name", "Name", ref saveName, 128);
        if (ImGui.IsItemEdited())
            confirmReplace = null;
        DrawThumbnail();
        ImGui.Spacing();

        var refused = groups.SaveRefusal(picked);
        var ready = refused == null && saveName.Trim().Length > 0;
        if (confirmReplace != null)
        {
            if (Ui.DangerButton("Overwrite##group-pose-replace", ready) && ready)
                Save(groups, into, picked, true);
            Ui.Tooltip(refused ?? "A group pose of this name is already here.");
            ImGui.SameLine();
            if (ImGui.Button("Cancel##group-pose-keep"))
                confirmReplace = null;
        }
        else
        {
            if (Ui.PrimaryButton("Save##group-pose-save", FontAwesomeIcon.Save, ready) && ready)
                Save(groups, into, picked, false);
            Ui.Tooltip(refused ?? (ready ? $"Save in {PoseLibrary.RootName(into)}." : "Enter a name."));
        }
        DrawResult(groups.Saving, groups.Message, groups.Problem);
    }

    private void DrawThumbnail()
    {
        Ui.Label("Thumbnail", $"A PNG or JPEG up to {PoseFiles.MaximumImageBytes / (1024 * 1024)} MB, shown in the pose library.");
        if (ImGui.Button(image == null ? "Add…##group-pose-thumbnail" : "Replace…##group-pose-thumbnail"))
            dialogs.OpenFileDialog("Choose a thumbnail", "Images{.png,.jpg,.jpeg}", (ok, paths) =>
            {
                if (ok && paths.Count > 0)
                    PickImage(paths[0]);
            }, 1, null, false);
        if (imageName == null)
            return;
        ImGui.SameLine();
        if (ImGui.Button("Remove##group-pose-thumbnail-remove"))
            (image, imageName) = (null, null);
        else
            Ui.HintWrapped(imageName);
    }

    /// <summary>Reads the picked picture; refused when it isn't a PNG or JPEG or is too large.</summary>
    private void PickImage(string path)
    {
        try
        {
            if (new FileInfo(path).Length > PoseFiles.MaximumImageBytes)
            {
                problem = $"The image is larger than {PoseFiles.MaximumImageBytes / (1024 * 1024)} MB.";
                return;
            }
            var bytes = File.ReadAllBytes(path);
            problem = PoseFiles.ImageProblem(bytes);
            if (problem == null)
                (image, imageName) = (Convert.ToBase64String(bytes), Path.GetFileName(path));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            problem = $"Couldn't read the image: {e.Message}";
        }
    }

    private void Save(GroupPoseActions groups, string into, List<ActorId> actors, bool replace)
    {
        var name = saveName.Trim();
        problem = PoseFiles.NameProblem(name);
        if (problem != null)
            return;
        var path = Path.Combine(into, name + GroupPoses.Extension);
        if (!replace && File.Exists(path))
        {
            confirmReplace = path;
            return;
        }
        confirmReplace = null;
        started = (problem = groups.Save(path, actors, image)) == null;
    }

    private void DrawResult(bool busy, string? message, string? failed)
    {
        if (!started)
            return;
        if (busy)
            Ui.Spinner();
        else if (failed != null)
            Ui.Banner("group-pose-failed", Severity.Error, failed);
        else if (message != null)
            Ui.HintWrapped(message);
    }
}
