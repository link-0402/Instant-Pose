using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface;
using InstantPose.Camera;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The posing window, laid out after Instant Edit's Bones window (<c>Ui/BonesWindow.cs</c>, <c>Ui/Timeline/BonesPanel.cs</c>
/// and <c>Ui/Timeline/BoneEditor.cs</c>): the GPose actor, undo, redo and the resets on top; the bone list with its search on
/// the left; the primary bone's rotation ball and value fields on the right. The P0 debug view is its Debug tab. Every
/// edit goes through <see cref="PoseEditor"/>, as the overlay's and the Bridge tool's do.
/// </summary>
internal sealed class PosingWindow : ToolWindow
{
    private static readonly string[] Tabs = ["Pose", "Debug"];
    private static readonly string[] OperationNames = ["Move", "Turn", "Scale", "Move + turn"];
    private static readonly string[] AxesNames = ["Bone axes", "Character axes"];
    private static readonly string[] OverlayNames = ["Off", "Selected", "All"];

    private readonly ShortcutKeys keys;
    private readonly DebugView debug = new();
    private int tab;
    private string search = string.Empty;
    private bool ballHovered;

    // The actor picker's entries, made again when the tracked actors change.
    private int[] actorIndices = [];
    private string[] actorLabels = [];

    // The shown tree, made again when the body's partials change.
    private Skeleton? treeModel;
    private PartialSkeleton?[] treeParts = [];
    private List<Bone> roots = [];
    private readonly Dictionary<Bone, List<Bone>> children = [];
    private readonly Dictionary<Bone, string> labels = [];
    private readonly List<Bone> hits = [];
    private string hitsFor = string.Empty;

    // The fields' values: the bone's while no field is taken, held while one is.
    private Vector3 fieldPosition;
    private Vector3 fieldEuler;
    private Vector3 fieldScale = Vector3.One;
    private readonly FieldRelease fieldRelease = new();
    private string selectionText = string.Empty;
    private int selectionShown = -1;

    public PosingWindow(ShortcutKeys keys)
        : base("Instant Pose###instantpose-main", ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
    {
        this.keys = keys;
        Size = new Vector2(640, 660);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    /// <summary>The posing core's editor, once it has started.</summary>
    public PoseEditor? Editor { get; set; }

    /// <summary>Why the posing core didn't start, if it didn't.</summary>
    public string? StartError { get; set; }

    public override void OnClose()
    {
        Editor?.FieldEnd();
        Editor?.BallEnd();
        // A gizmo drag the window's closing stops drawing ends too, as Instant Edit's EndGizmo ends one.
        Editor?.GizmoEnd();
        Editor?.Release();
    }

    protected override void DrawContent()
    {
        DrawWindow();
        // A field let go with none taken since (a Tab takes the next box, this frame or the next) ends its gesture, whatever drew.
        if (fieldRelease.Ends(ImGui.GetFrameCount()))
            Editor?.FieldEnd();
    }

    private void DrawWindow()
    {
        if (StartError != null)
        {
            Ui.Banner("start-error", Severity.Error, StartError);
            return;
        }
        var editor = Editor;
        if (editor == null)
        {
            Ui.EmptyState(FontAwesomeIcon.Child, "Starting", "The posing core starts two frames after the plugin loads.");
            return;
        }
        Ui.TabStrip("tabs", Tabs, ref tab);
        ImGui.Spacing();
        if (tab == 1)
        {
            if (ImGui.BeginChild("debug", Vector2.Zero))
                debug.Draw(editor.Session);
            ImGui.EndChild();
            return;
        }
        DrawPose(editor);
    }

    private void DrawPose(PoseEditor editor)
    {
        editor.Refresh();
        HandleKeys(editor);
        if (!editor.Session.GPose.IsGPosing)
        {
            Ui.EmptyState(FontAwesomeIcon.Camera, "Not in GPose", "Enter GPose to pose a character.");
            return;
        }
        if (editor.Actor is not { } actor)
        {
            Ui.EmptyState(FontAwesomeIcon.User, "No actors", "No GPose actor is tracked yet.");
            return;
        }
        DrawTop(editor, actor);
        DrawTools(editor);
        ImGui.Spacing();

        var scale = Theme.Current.Metrics.Scale;
        var available = ImGui.GetContentRegionAvail();
        var listWidth = MathF.Max(180 * scale, available.X * .45f);
        if (ImGui.BeginChild("bones", new Vector2(listWidth, 0), true))
            DrawList(editor, actor);
        ImGui.EndChild();
        ImGui.SameLine();
        // The wheel turns the ball; it mustn't scroll the panel too.
        if (ImGui.BeginChild("editor", Vector2.Zero, false, ballHovered || RotationBall.Dragging ? ImGuiWindowFlags.NoScrollWithMouse : ImGuiWindowFlags.None))
            DrawEditor(editor);
        ImGui.EndChild();
    }

    // ---- Top rows ----

    private void DrawTop(PoseEditor editor, ActorPose actor)
    {
        var actors = editor.Session.Tracker.Actors;
        if (!SameActors(actors))
        {
            actorIndices = actors.Select(a => a.ObjectIndex).ToArray();
            actorLabels = actors.Select(a => $"{a.Name} ({a.IndexText})").ToArray();
        }
        var index = Array.IndexOf(actorIndices, actor.ObjectIndex);
        ImGui.SetNextItemWidth(220 * Theme.Current.Metrics.Scale);
        using (Ui.Disabled(editor.Editing))
            if (Ui.Combo("##actor", ref index, actorLabels) && (uint)index < (uint)actorIndices.Length)
                editor.SelectActor(actorIndices[index]);
        Ui.Tooltip("The GPose actor to pose.");

        ImGui.SameLine();
        if (Ui.IconButton("undo", FontAwesomeIcon.Undo, "Undo (Ctrl+Z)", editor.CanChange && editor.UndoCount > 0))
            editor.Undo();
        ImGui.SameLine();
        if (Ui.IconButton("redo", FontAwesomeIcon.Redo, "Redo (Ctrl+Shift+Z or Ctrl+Y)", editor.CanChange && editor.RedoCount > 0))
            editor.Redo();
        ImGui.SameLine();
        if (Ui.IconButton("reset", FontAwesomeIcon.Eraser, "Reset", editor.CanChange))
            ImGui.OpenPopup("reset-menu");
        if (ImGui.BeginPopup("reset-menu"))
        {
            var selected = editor.Selection.Count > 0;
            if (ImGui.MenuItem("Selected bones", false, selected))
                editor.ResetBones();
            if (ImGui.MenuItem("Selected bones to reference pose", false, selected && editor.CanResetToReference))
                editor.ResetToReference();
            if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
                ImGui.SetTooltip("Puts the selected bones in the primary bone's part at the skeleton's reference pose, as one undo step.");
            ImGui.Separator();
            if (ImGui.MenuItem("Face"))
                editor.ResetFace();
            if (ImGui.MenuItem("Body"))
                editor.ResetBody();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("The body's bones; the face and hair keep their edits.");
            if (ImGui.MenuItem("Everything"))
                editor.ResetAll();
            ImGui.EndPopup();
        }
        if (editor.LastGesture is { } last)
        {
            ImGui.SameLine();
            Ui.Hint(last);
        }
    }

    private void DrawTools(PoseEditor editor)
    {
        var overlay = (int)editor.OverlayMode;
        Ui.Hint("Bones on the character");
        ImGui.SameLine();
        if (Ui.TabStrip("overlay", OverlayNames, ref overlay))
            editor.OverlayMode = (BoneOverlayMode)overlay;
        ImGui.SameLine();
        var flip = editor.AllowAxisFlip;
        if (ImGui.Checkbox("Flip gizmo axes", ref flip))
            editor.AllowAxisFlip = flip;
        Ui.Tooltip("Lets the gizmo turn an axis toward the camera, as Brio does.");

        if (ImGui.Button("Select"))
            ImGui.OpenPopup("select-menu");
        if (ImGui.BeginPopup("select-menu"))
        {
            var add = keys.Ctrl;
            var primary = editor.PrimaryBone;
            if (ImGui.MenuItem(add ? "Add siblings" : "Siblings", false, primary != null))
                editor.SelectSiblings(primary!, add);
            if (ImGui.MenuItem(add ? "Add descendants" : "Descendants", false, primary != null))
                editor.SelectDescendants(primary!, add);
            ImGui.Separator();
            if (ImGui.MenuItem("Clear selection", false, editor.Selection.Count > 0))
                editor.ClearSelection();
            Ui.Hint("Of the primary bone; Ctrl adds them.");
            ImGui.EndPopup();
        }
        ImGui.SameLine();
        if (editor.Selection.Count != selectionShown)
        {
            selectionShown = editor.Selection.Count;
            selectionText = selectionShown switch
            {
                0 => "No bone selected",
                1 => "1 bone selected",
                _ => $"{selectionShown} bones selected",
            };
        }
        Ui.Hint(selectionText);
        Ui.HelpTip("Click a bone to pick it, Ctrl+click to add or remove it, Shift+click to pick it with every bone below it.");
    }

    // ---- Bone list ----

    private void DrawList(PoseEditor editor, ActorPose actor)
    {
        var model = actor.Body.Model;
        BuildTree(model);
        Ui.SearchBox("##search", ref search, "Search bones");
        if (!ImGui.BeginChild("tree", Vector2.Zero))
        {
            ImGui.EndChild();
            return;
        }
        if (roots.Count == 0)
            Ui.Hint("The skeleton is still being read.");
        else if (search.Length > 0)
        {
            if (!string.Equals(search, hitsFor, StringComparison.Ordinal))
                FindHits(model);
            foreach (var bone in hits)
            {
                Row(editor, bone, ImGui.Selectable(Label(bone), editor.Selection.Contains(bone.Name)));
            }
            if (hits.Count == 0)
                Ui.Hint("No bone matches.");
        }
        else
        {
            foreach (var root in roots)
                DrawBone(editor, root, 0);
        }
        ImGui.EndChild();
    }

    private void DrawBone(PoseEditor editor, Bone bone, int depth)
    {
        var below = Children(bone);
        var flags = ImGuiTreeNodeFlags.OpenOnArrow | ImGuiTreeNodeFlags.OpenOnDoubleClick | ImGuiTreeNodeFlags.SpanAvailWidth;
        if (below.Count == 0)
            flags |= ImGuiTreeNodeFlags.Leaf | ImGuiTreeNodeFlags.NoTreePushOnOpen;
        if (depth < 3)
            flags |= ImGuiTreeNodeFlags.DefaultOpen;
        if (editor.Selection.Contains(bone.Name))
            flags |= ImGuiTreeNodeFlags.Selected;
        bool open;
        // A bone with an edit shows in the info colour.
        using (Style.Override().Colour(ImGuiCol.Text, editor.IsEdited(bone) ? Theme.Current.Palette.Info : Theme.Current.Palette.Text))
            open = ImGui.TreeNodeEx(Label(bone), flags);
        Row(editor, bone, ImGui.IsItemClicked() && !ImGui.IsItemToggledOpen());
        if (!open || below.Count == 0)
            return;
        foreach (var child in below)
            DrawBone(editor, child, depth + 1);
        ImGui.TreePop();
    }

    /// <summary>A row's click, tooltip and menu.</summary>
    private void Row(PoseEditor editor, Bone bone, bool clicked)
    {
        if (clicked)
            editor.Click(bone, keys.Ctrl, keys.Shift);
        Ui.Tooltip(bone.Name);
        // The row's label is unique to the bone, so it names the bone's menu too.
        if (!ImGui.BeginPopupContextItem(Label(bone)))
            return;
        if (ImGui.MenuItem("Select siblings"))
            editor.SelectSiblings(bone, false);
        if (ImGui.MenuItem("Add siblings"))
            editor.SelectSiblings(bone, true);
        if (ImGui.MenuItem("Select descendants"))
            editor.SelectDescendants(bone, false);
        if (ImGui.MenuItem("Add descendants"))
            editor.SelectDescendants(bone, true);
        ImGui.EndPopup();
    }

    private void BuildTree(Skeleton model)
    {
        var same = model == treeModel && treeParts.Length == model.Partials.Count;
        for (var p = 0; same && p < treeParts.Length; p++)
            same = treeParts[p] == model.Partials[p];
        if (same)
            return;
        treeModel = model;
        treeParts = [.. model.Partials];
        roots = BoneTree.VisibleRoots(model);
        children.Clear();
        labels.Clear();
        hitsFor = string.Empty;
        hits.Clear();
    }

    private List<Bone> Children(Bone bone)
    {
        if (!children.TryGetValue(bone, out var list))
        {
            list = [];
            BoneTree.VisibleChildren(bone, list);
            children[bone] = list;
        }
        return list;
    }

    private string Label(Bone bone)
    {
        if (!labels.TryGetValue(bone, out var label))
            labels[bone] = label = $"{BoneNames.Readable(bone.Name)}##{bone.PartialIndex}:{bone.Name}";
        return label;
    }

    private void FindHits(Skeleton model)
    {
        hitsFor = search;
        hits.Clear();
        foreach (var partial in model.Partials)
        {
            if (partial == null)
                continue;
            foreach (var bone in partial.Bones)
                if (!bone.IsHidden && (bone.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                                       BoneNames.Readable(bone.Name).Contains(search, StringComparison.OrdinalIgnoreCase)))
                    hits.Add(bone);
        }
    }

    private bool SameActors(IReadOnlyList<ActorPose> actors)
    {
        if (actors.Count != actorIndices.Length)
            return false;
        for (var i = 0; i < actors.Count; i++)
            if (actors[i].ObjectIndex != actorIndices[i])
                return false;
        return true;
    }

    // ---- Bone editor ----

    private void DrawEditor(PoseEditor editor)
    {
        if (editor.PrimaryBone is not { } bone)
        {
            Ui.HintWrapped("Pick a bone in the list or on the character.");
            return;
        }
        Ui.SectionHeader(BoneNames.Readable(bone.Name), bone.Name);
        if (editor.FaceCameraTurnsHead)
            Ui.Banner("face-camera", Severity.Warning, "GPose's Face Camera is on: the game turns the head and neck after Instant Pose, so their edits don't show.");
        if (editor.SpansPartials)
            Ui.HintWrapped("The selection spans the body and the face or hair: an edit changes only the selected bones in the primary bone's part.");
        if (editor.PrimaryTransform() is not { } transform)
        {
            Ui.Hint("The bone can't be read this frame.");
            return;
        }

        var axes = (int)editor.Axes;
        if (Ui.TabStrip("axes", AxesNames, ref axes))
            editor.Axes = (GizmoAxes)axes;
        Ui.Tooltip("Whose axes the ball's rings and the gizmo use: the bone's own, or the character's.");
        DrawBall(editor, transform);

        var operation = (int)editor.Operation;
        Ui.Label("Gizmo");
        if (Ui.TabStrip("operation", OperationNames, ref operation))
            editor.Operation = (GizmoOperation)operation;
        DrawIk(editor);
        ImGui.Spacing();
        DrawFields(editor, transform);
    }

    /// <summary>
    /// The IK row, after Instant Edit's gizmo row (<c>Ui/Timeline/BoneEditor.cs</c>, <c>DrawGizmoChoice</c>): the IK box with its tip, the
    /// Hold boxes while a drag moves the hips, the head or a back bone, and the Bend slider while it drags a hand or a foot.
    /// </summary>
    private void DrawIk(PoseEditor editor)
    {
        var choice = editor.Choice;
        using (Ui.Disabled(!choice.IkEnabled))
        {
            var ik = choice.Ik;
            if (ImGui.Checkbox("IK##gizmo-ik", ref ik))
                editor.Ik = ik;
        }
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(choice.Tip);
        if (choice.Ik && !editor.MotionFrozen)
            Ui.HintWrapped("The game's motion is running: IK solves and held hands and feet hold against the pose at the drag's start. " +
                           "Freeze motion in GPose for a still pose.");
        if (editor.PrimarySkeleton is not { } skeleton || editor.PrimaryBone is not { } bone)
            return;
        if (choice.Holds != DragHold.None)
            DrawHolds(editor, skeleton, choice.Holds == DragHold.Head, choice.Holds == DragHold.Head ? bone.Name : PinChains.Head);
        if (!choice.Bends)
            return;
        Ui.Label("Bend");
        var bend = editor.DragBend;
        ImGui.SetNextItemWidth(MathF.Max(120 * Theme.Current.Metrics.Scale, ImGui.GetContentRegionAvail().X));
        if (ImGui.SliderFloat("##drag-bend", ref bend, -180, 180, "%.0f°", ImGuiSliderFlags.AlwaysClamp))
            editor.DragBend = Math.Clamp(bend, -180, 180);
        Ui.Tooltip("Turns the knee or elbow around the line to the aim as you drag. Ctrl+click to type.");
    }

    /// <summary>
    /// The Hold boxes while a drag moves the hips or the <paramref name="head"/> or a bone of its back (<paramref name="end"/>): a box for
    /// each bone that can hold where it is (<see cref="DragHolds"/>), wrapping under the first. Instant Edit's <c>BoneEditor.DrawHolds</c>.
    /// </summary>
    private static void DrawHolds(PoseEditor editor, SkeletonDescription skeleton, bool head, string end)
    {
        var holds = editor.Holds;
        var bones = holds.Bones(skeleton, head, editor.Selection.Bones, end);
        var any = false;
        if (bones.Length > 0)
        {
            Ui.Label("Hold", !head
                ? "Ticked bones stay put while you drag the hips. Select a bone, then Ctrl+click the hips to add it."
                : end == PinChains.Head
                    ? "Ticked bones stay put while you drag the head. Select a bone, then Ctrl+click the head to add it."
                    : "Ticked bones stay put while you drag the back. Select a bone, then Ctrl+click the back bone to add it.");
            var start = ImGui.GetCursorPosX();
            for (var i = 0; i < bones.Length; i++)
            {
                var bone = bones[i];
                var label = DragHolds.Label(bone);
                if (i > 0)
                {
                    ImGui.SameLine();
                    if (ImGui.GetContentRegionAvail().X < ImGui.GetFrameHeight() + ImGui.GetStyle().ItemInnerSpacing.X + ImGui.CalcTextSize(label).X)
                    {
                        ImGui.NewLine();
                        ImGui.SetCursorPosX(start);
                    }
                }
                var held = holds.Holds(head, bone);
                if (ImGui.Checkbox($"{label}##hold-{bone}", ref held))
                    holds.Hold(head, bone, held);
                any |= held;
                Ui.Tooltip(BoneNames.Readable(bone));
            }
        }
        if (!any)
            Ui.HintWrapped(!head ? "Nothing holds; the hips move alone." : end == PinChains.Head ? "Nothing holds; the whole body follows the head." : "Nothing holds; the whole body follows the back.");
    }

    private void DrawBall(PoseEditor editor, MotionTransform transform)
    {
        ballHovered = false;
        if (editor.Live() is not { } live || GameCamera.Read() is not { } camera || GameCamera.ViewRotation(camera.View) is not { } view)
            return;
        var size = MathF.Min(ImGui.GetContentRegionAvail().X, 220 * Theme.Current.Metrics.Scale);
        // The rings stand in the world as the bone (or the character) does.
        var frame = Quaternion.Normalize(live.Rotation * editor.BallFrame(transform));
        var result = RotationBall.Draw("##ball", size, frame, view);
        // The ball's button is the last item: next frame the panel leaves the wheel to it.
        ballHovered = ImGui.IsItemHovered();
        if (result.Started)
            editor.BallBegin();
        if (result.Turn is { } step)
        {
            if (editor.BallDragging)
                editor.BallStep(step);
            else if (!RotationBall.Dragging)
                editor.BallWheel(step);
        }
        if (result.Ended)
            editor.BallEnd();
        Ui.Tooltip("Drag a ring or turn the wheel over it to turn the bone; Shift turns finer, a right click locks the ring.");
    }

    /// <summary>
    /// The primary bone's place, angles and scale in model space as the game shows them, Brio's transform editor: a field
    /// taken begins a gesture, each change sends the whole change since, and letting go ends it as one undo step.
    /// </summary>
    private void DrawFields(PoseEditor editor, MotionTransform transform)
    {
        if (!editor.FieldEditing)
        {
            fieldPosition = transform.Position;
            fieldEuler = BoneOffset.ToEuler(transform.Rotation);
            fieldScale = transform.Scale;
        }
        Ui.Label("Position");
        Field(editor, ImGui.DragFloat3("##position", ref fieldPosition, .001f, 0, 0, "%.4f"));
        Ui.Label("Rotation", "Degrees about X, Y and Z in the character's model space.");
        Field(editor, ImGui.DragFloat3("##rotation", ref fieldEuler, .1f, 0, 0, "%.2f°"));
        Ui.Label("Scale");
        Field(editor, ImGui.DragFloat3("##scale", ref fieldScale, .001f, 0, 0, "%.4f"));
    }

    /// <summary>One field's frame. Letting go ends the gesture only after a frame with no box taken (<see cref="FieldRelease"/>), so a Tab goes on with it.</summary>
    private void Field(PoseEditor editor, bool changed)
    {
        if (ImGui.IsItemDeactivated())
        {
            // A click elsewhere ends it now, so the gizmo or the ball that click takes can begin its own.
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
                editor.FieldEnd();
            else
                fieldRelease.LetGo(ImGui.GetFrameCount());
        }
        if (ImGui.IsItemActive())
        {
            fieldRelease.Taken();
            if (ImGui.IsItemActivated() && !editor.FieldEditing)
                editor.FieldBegin();
        }
        if (changed && editor.FieldEditing)
            editor.FieldSet(fieldPosition, fieldEuler, fieldScale);
    }

    // ---- Keys ----

    /// <summary>Ctrl+Z undoes, Ctrl+Shift+Z and Ctrl+Y redo, while the window has focus and no field takes text.</summary>
    private void HandleKeys(PoseEditor editor)
    {
        if (!ImGui.IsWindowFocused(ImGuiFocusedFlags.RootAndChildWindows) || ImGui.GetIO().WantTextInput)
            return;
        keys.Claim();
        if (ImGui.IsAnyItemActive() || ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel))
            return;
        // As Instant Edit's Bones panel: a plain Z or Y stays the game's.
        if (keys.Ctrl && keys.Pressed(ImGuiKey.Z, VirtualKey.Z, ctrl: true))
        {
            if (keys.Shift)
                editor.Redo();
            else
                editor.Undo();
        }
        else if (keys.Ctrl && keys.Pressed(ImGuiKey.Y, VirtualKey.Y, ctrl: true))
            editor.Redo();
    }
}
