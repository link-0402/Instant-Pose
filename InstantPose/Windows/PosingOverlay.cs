using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Bindings.ImGuizmo;
using Dalamud.Interface.Windowing;
using InstantPose.Camera;
using InstantPose.Posing;
using InstantPose.Resize;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The bones on the posed character: a window over the whole game screen, kept behind every other window, where the
/// chosen actor's bones show as dots joined to their parents and the gizmo sits on the primary bone while the posing window
/// is open. It takes no input itself, so it never covers the game or other windows; the dots and the gizmo read the mouse
/// on their own, and only a gizmo drag makes it take the mouse. Copied from Instant Edit's <c>Ui/BonesOverlay.cs</c>,
/// with the dots and the gizmo after its <c>Ui/Timeline/TimelineWorkspace.Overlay.cs</c> (from Brio's posing overlay,
/// GPL-3.0, see THIRD-PARTY-NOTICES.md). Dots and gizmo stand where the game shows the bones this frame, after
/// Customize+; a drag sends only its change since it began (<see cref="PoseEditor.GizmoStep"/>). It shows the chosen slot's bones (a
/// weapon's when one is picked). A bone's dot offset (<see cref="DotOffsets"/>, Brio's) moves where its dot and its gizmo show; the
/// gizmo's drag takes the same nudge off again before the editor sees it. With a light picked it draws the lights instead, and no bone
/// (PosingOverlay.Lights.cs). Both gizmos take Ktisis's hold snap (Ctrl, <see cref="GizmoSnap"/>) and ray snap (Shift during a move drops the
/// gizmo onto the world surface under the mouse, <c>Interface/Overlay/OverlayWindow.cs</c>, <c>HandleShiftRaycast</c>, GPL-3.0).
/// </summary>
internal sealed partial class PosingOverlay : Window
{
    private const ImGuiWindowFlags Still = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoSavedSettings |
        ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.NoInputs;

    // Instant Pose's own ImGuizmo id, so its gizmo state never mixes with another plugin's.
    private const int GizmoId = 0x1B05;
    private const int NoGizmoId = -1;

    private readonly PosingWindow window;
    private readonly PoseEditor editor;
    private readonly ShortcutKeys keys;
    private readonly WindowSizer? windowSizer;
    // The world surface under a point of the screen (Dalamud's ScreenToWorld), null where the ray hits nothing.
    private readonly Func<Vector2, Vector3?> worldAt;

    // The dots, one per shown bone of the chosen slot, made again when its partials change.
    private Skeleton? dotModel;
    private PartialSkeleton?[] dotParts = [];
    private Bone[] dotBones = [];
    private int[] dotParent = [];
    private Vector2[] dotAt = [];
    private bool[] dotShown = [];
    private bool[] dotHelper = [];
    private OverlayAreas[] dotArea = [];
    private bool gizmoOver;

    // Where the gizmo was when it was taken again with the last drag's hand still on its way, until the new drag begins.
    private Matrix4x4? regrabbed;

    public PosingOverlay(PosingWindow window, PoseEditor editor, ShortcutKeys keys, WindowSizer? windowSizer, Func<Vector2, Vector3?> worldAt)
        : base("##InstantPoseOverlay", Still, true)
    {
        this.window = window;
        this.editor = editor;
        this.keys = keys;
        this.windowSizer = windowSizer;
        this.worldAt = worldAt;
        // Always open; whether it draws is the posing window's call.
        IsOpen = true;
        RespectCloseHotkey = false;
        AllowPinning = false;
        AllowClickthrough = false;
        AllowBackgroundBlur = false;
        DisableWindowSounds = true;
        DisableFadeInFadeOut = true;
        InhibitAtkCollision = false;
    }

    /// <summary>Whether the overlay draws: the posing window open, in GPose, with bones to show.</summary>
    public bool Wanted => window.MainOpen && editor.Session.GPose.IsGPosing && editor.OverlayMode != BoneOverlayMode.Off;

    /// <summary>How many dots the last draw showed.</summary>
    public int DotsShown { get; private set; }

    /// <summary>The ImGui frame of the last draw, -1 before the first.</summary>
    public int DrawnFrame { get; private set; } = -1;

    /// <summary>The gizmo's matrix (model space) and its centre on the screen at the last draw; null when it didn't draw.</summary>
    public Matrix4x4? GizmoMatrix { get; private set; }

    public Vector2? GizmoScreen { get; private set; }

    public override bool DrawConditions()
    {
        // A drag the overlay no longer draws ends here, even while the posing window doesn't draw.
        CheckGizmo();
        CheckLightGizmo();
        CheckPlaceGizmo();
        CheckBodyPick();
        return Wanted || LightsWanted || PlacesWanted || GuidesWanted || BodyPickWanted;
    }

    public override void PreDraw()
    {
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.Pos);
        ImGui.SetNextWindowSize(viewport.Size);
        // While a gizmo (a bone's or a light's) is dragged the window takes the mouse, so the game's camera stays put.
        Flags = editor is { Drag: DragSource.Mouse, Settling: false } || LightDragging || placeDrag != null ? Still & ~ImGuiWindowFlags.NoInputs : Still;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
    }

    public override void PostDraw() => ImGui.PopStyleVar(2);

    internal OverlayViewport Viewport
    {
        get
        {
            var main = ImGui.GetMainViewport();
            return new(main.Pos, main.Size, windowSizer?.Preview);
        }
    }

    private Vector3? MouseHit(OverlayViewport viewport) =>
        viewport.GamePoint(ImGui.GetMousePos()) is { } point ? worldAt(point) : null;

    public override void Draw()
    {
        // Behind every other window, the posing window included.
        ImGuiP.BringWindowToDisplayBack(ImGuiP.GetCurrentWindow());
        DrawnFrame = ImGui.GetFrameCount();
        DotsShown = 0;
        GizmoMatrix = null;
        GizmoScreen = null;
        LightsDrawn = 0;
        MarkersDrawn = 0;
        LightHovered = null;
        // The guides first, behind everything; with only them wanted (the posing window closed), nothing else draws.
        DrawGuides();
        if (!Wanted && !LightsWanted && !PlacesWanted && !BodyPickWanted)
            return;
        var viewport = Viewport;
        var draw = ImGui.GetWindowDrawList();
        draw.PushClipRect(viewport.Pos, viewport.Pos + viewport.Size, true);
        try
        {
            DrawTools(viewport);
        }
        finally
        {
            draw.PopClipRect();
        }
    }

    private void DrawTools(OverlayViewport viewport)
    {
        editor.Refresh();
        PlaceMatrix = null;
        if (BodyPickWanted)
        {
            // Place on body's pick: only its spot draws, so no dot or gizmo takes its click (with the overlay switched off too).
            EndMouseDrag();
            gizmoOver = false;
            if (GameCamera.Read() is { } pickCamera)
                DrawBodyPick(pickCamera, viewport);
            return;
        }
        if (LightsWanted)
        {
            // A light picked: only the lights draw, so the bone gizmo and the dots never share the screen or a click with them.
            EndMouseDrag();
            EndPlaceDrag();
            gizmoOver = false;
            DrawLights(viewport);
            return;
        }
        if (PlacesWanted)
        {
            // A field's place shown: only its gizmo draws, for the same reason.
            EndMouseDrag();
            gizmoOver = false;
            DrawPlace(viewport);
            return;
        }
        if (editor.Actor == null || editor.Live() is not { } live || GameCamera.Read() is not { } camera)
        {
            EndMouseDrag();
            return;
        }
        var world = PoseGizmo.World(live.Position, live.Rotation, live.Scale);
        var modelView = world * camera.View;
        var projection = viewport.Projection(camera.Projection);
        var toClip = modelView * projection;
        BuildDots(live.Model!);

        var mode = editor.OverlayMode;
        // The areas, like the category filter, only sort the body's bones: a weapon's or a prop's all show.
        var areas = SlotChoice.Filtered(editor.Slot) ? editor.OverlayAreas : OverlayAreas.All;
        for (var i = 0; i < dotBones.Length; i++)
        {
            var bone = dotBones[i];
            // The category filter and the areas decide which bones get a dot (Brio's overlay filter); the writer still applies every edit.
            dotShown[i] = BoneOverlayModes.Dot(mode, editor.Selection.Contains(bone.Name), dotArea[i], areas) && editor.Shows(bone) && live.TryGet(bone, out var transform) &&
                          PoseGizmo.Project(DotOffsets.Dot(transform, editor.DotOffset(bone.Name)), toClip, viewport.Pos, viewport.Size, out dotAt[i]);
            if (dotShown[i])
                DotsShown++;
        }

        // A dot takes the mouse when no window, field, popup, drag or the gizmo (as of last frame) has it.
        var hover = -1;
        if ((editor.Drag == null || editor.Settling) && !gizmoOver && viewport.Contains(ImGui.GetMousePos()) &&
            !ImGui.IsWindowHovered(ImGuiHoveredFlags.AnyWindow) && !ImGui.IsAnyItemActive() &&
            !ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel) &&
            (!ImGui.IsAnyMouseDown() || ImGui.IsMouseClicked(ImGuiMouseButton.Left)))
            hover = BoneOverlayModes.Nearest(dotAt, dotShown, ImGui.GetMousePos(), Scaled(10), dotHelper);
        // The dots first, so the gizmo draws over them.
        DrawDots(hover);
        DrawGizmo(world, modelView, projection, toClip, viewport);

        // The mouse reached the gizmo this frame: it takes the click.
        if (hover < 0 || gizmoOver)
            return;
        // The game must not take the click as well.
        ImGui.SetNextFrameWantCaptureMouse(true);
        var hovered = dotBones[hover];
        ImGui.SetTooltip($"{BoneNames.Readable(hovered.Name)}\n{hovered.Name}" + (editor.IsLocked(hovered) ? "\nLocked" : string.Empty));
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
        {
            editor.Click(hovered, keys.Ctrl, keys.Shift);
            // The overlay takes no input, so to ImGui the click fell on nothing and the Posing window (else the main one) lost the keyboard:
            // it gets it back, so Escape and the hotkeys stay the window's rather than reaching the game. The pick stays as it is.
            window.BringBonesToFront();
        }
    }

    /// <summary>The shown bones of every partial, each with the nearest shown bone above it (a face's under the body's head) and its area.</summary>
    private void BuildDots(Skeleton model)
    {
        var same = model == dotModel && dotParts.Length == model.Partials.Count;
        for (var p = 0; same && p < dotParts.Length; p++)
            same = dotParts[p] == model.Partials[p];
        if (same)
            return;
        dotModel = model;
        dotParts = [.. model.Partials];
        var bones = new List<Bone>();
        foreach (var partial in model.Partials)
            if (partial != null)
                bones.AddRange(partial.Bones.Where(bone => !bone.IsHidden));
        dotBones = [.. bones];
        var at = new Dictionary<Bone, int>(dotBones.Length);
        for (var i = 0; i < dotBones.Length; i++)
            at[dotBones[i]] = i;
        dotParent = Array.ConvertAll(dotBones, bone => BoneTree.VisibleParent(bone) is { } parent && at.TryGetValue(parent, out var index) ? index : -1);
        dotAt = new Vector2[dotBones.Length];
        dotShown = new bool[dotBones.Length];
        dotHelper = Array.ConvertAll(dotBones, bone => BoneOverlayModes.IsHelper(bone.Name));
        dotArea = Array.ConvertAll(dotBones, bone => BoneOverlayModes.Area(model, bone));
    }

    /// <summary>
    /// The dots and the lines joining each to the nearest dot above it: lit below the primary bone, selected dots filled, edited ones
    /// ringed, locked ones greyed, and those past their range ringed in the hint's colour.
    /// </summary>
    private void DrawDots(int hover)
    {
        var p = Theme.Current.Palette;
        var drawList = ImGui.GetWindowDrawList();
        var radius = Scaled(5);
        var shadow = ImGui.GetColorU32(new Vector4(0, 0, 0, .5f));
        var lineColour = ImGui.GetColorU32(p.Muted with { W = .7f });
        var litColour = ImGui.GetColorU32(p.Accent with { W = .9f });
        var primary = editor.PrimaryBone;
        for (var i = 0; i < dotBones.Length; i++)
        {
            if (!dotShown[i])
                continue;
            var above = dotParent[i];
            while (above >= 0 && !dotShown[above])
                above = dotParent[above];
            if (above < 0)
                continue;
            var along = dotAt[above] - dotAt[i];
            if (along.LengthSquared() <= radius * radius * 4)
                continue;
            var step = Vector2.Normalize(along) * radius;
            // A lit line: the bone moves with the primary bone.
            var lit = BoneTree.IsBelow(dotBones[i], primary);
            drawList.AddLine(dotAt[i] + step, dotAt[above] - step, shadow, Scaled(lit ? 4 : 3));
            drawList.AddLine(dotAt[i] + step, dotAt[above] - step, lit ? litColour : lineColour, Scaled(lit ? 2 : 1.5f));
        }
        for (var i = 0; i < dotBones.Length; i++)
        {
            if (!dotShown[i])
                continue;
            var bone = dotBones[i];
            var at = dotAt[i];
            var edited = editor.IsEdited(bone);
            var locked = editor.IsLocked(bone);
            var fill = ImGui.GetColorU32(editor.Selection.Contains(bone.Name) ? p.Accent with { W = locked ? .45f : .9f } : p.Panel with { W = .75f });
            drawList.AddCircleFilled(at, radius + Scaled(1.5f), shadow);
            drawList.AddCircleFilled(at, radius, fill);
            drawList.AddCircle(at, radius, ImGui.GetColorU32(locked ? p.Disabled : edited ? p.Info : p.Text with { W = .8f }), 0, Scaled(edited ? 2.5f : 1.5f));
            if (bone == primary)
                drawList.AddCircle(at, radius + Scaled(3), ImGui.GetColorU32(p.Accent), 0, Scaled(1.5f));
            // A joint past its range (the pose hints): a ring outside the others in the hint's colour.
            if (editor.HintRing(bone) is { } severity)
                drawList.AddCircle(at, radius + Scaled(5.5f), ImGui.GetColorU32(PosingWindow.HintColour(severity)), 0, Scaled(2));
            if (i == hover)
                drawList.AddCircle(at, radius + Scaled(1), ImGui.GetColorU32(p.Text), 0, Scaled(1.5f));
        }
    }

    /// <summary>
    /// The move gizmo on the primary bone, in the character's model space: its own axes are the bone's, its world axes the
    /// character's (the gizmo's own axes setting, apart from the ball's). It only moves: with IK a hand, a foot, the hips or the head drag their
    /// chain, otherwise the bone moves alone; turns are the rotation ball's in the window. A drag begins a gesture on the first frame ImGuizmo uses it and sends the change from where it began
    /// each frame it moves (Brio feeds the moved matrix back in, as <see cref="PoseEditor.GizmoMatrix"/> does); letting go
    /// ends it as one undo step. While the mouse is over its handles it takes the click, and the dots under it don't. Ctrl snaps the drag to
    /// steps; Shift during a move (not Ctrl+Shift with the hold snap on, the finer steps) drops it onto the world
    /// surface under the mouse (<see cref="GizmoSnap.Drops"/>), <paramref name="world"/> taking the
    /// hit back into model space, so with IK a hand reaches for it. Where the ray hits nothing the gizmo stays as dragged. Alt held switches a
    /// hand's Hand contact box for the drag (<see cref="PoseEditor.ContactHeld"/>).
    /// </summary>
    private void DrawGizmo(Matrix4x4 world, Matrix4x4 modelView, Matrix4x4 projection, Matrix4x4 toClip, OverlayViewport viewport)
    {
        gizmoOver = false;
        if (editor.GizmoMatrix() is not { } matrix)
        {
            EndMouseDrag();
            return;
        }
        // ImGuizmo measures from where it was grabbed.
        if (editor.Drag == null && regrabbed is { } grabbed)
            matrix = grabbed;
        var before = matrix;
        // Brio's gizmo offset: shown moved by the primary bone's dot offset, taken off again after the drag.
        var shift = editor.PrimaryBone is { } primaryBone ? DotOffsets.GizmoShift(matrix, editor.DotOffset(primaryBone.Name)) : Vector3.Zero;
        matrix = DotOffsets.Shown(matrix, shift);
        var shown = matrix;
        var view = modelView;
        // The on-actor gizmo only moves (IK where the bone allows it); the rotation ball in the window turns.
        const GizmoOperation chosen = GizmoOperation.Translate;
        const ImGuizmoOperation operation = ImGuizmoOperation.Translate;
        var mode = editor.Axes == GizmoAxes.Bone ? ImGuizmoMode.Local : ImGuizmoMode.World;
        // Another edit under way (the ball, a field, a Bridge drag) keeps the gizmo still, and a locked bone's gizmo shows greyed.
        // A field being typed in doesn't: the gizmo's drag ends it first.
        var free = !editor.PrimaryLocked && (editor.Drag == DragSource.Mouse || editor.Session.Gestures.Active == null || editor.FieldEditing);
        var snap = GizmoSnap.Values(chosen, keys.Ctrl, keys.Shift, editor.AllowHoldSnap);

        var moved = Manipulate(GizmoId, viewport, ref view, ref projection, operation, mode, free, snap, ref matrix, out var dragging, out var over);
        gizmoOver = over;
        GizmoMatrix = before;
        if (PoseGizmo.Project(shown.Translation, toClip, viewport.Pos, viewport.Size, out var centre))
            GizmoScreen = centre;

        // The game must not turn its camera with the drag.
        if (dragging || over)
            ImGui.SetNextFrameWantCaptureMouse(true);
        // Taken again while the last drag's elbow or knee is still on its way: that drag ends first, and the new one begins when the pose it left is
        // drawn. Begun now, it would take the rest of that way for how the game draws the limb.
        if (dragging && editor.Settling)
        {
            editor.GizmoEnd();
            regrabbed = before;
        }
        if (!dragging || editor.Drag != null)
            regrabbed = null;
        if (dragging && editor.Drag == null && !editor.Session.Gestures.Shown)
            return;
        // Alt switches the Hand contact box for the drag while it is held; the release keeps the last frame's.
        if (dragging && free && (editor.Drag == null || editor.Drag == DragSource.Mouse))
            editor.ContactHeld = keys.Alt;
        if (dragging && free && editor.Drag == null && !editor.GizmoBegin(before, DragSource.Mouse))
        {
            // No gesture could begin (the pose isn't copied yet): ImGuizmo lets go too, so the drag doesn't go on unseen.
            Abandon();
            return;
        }
        if (editor.Drag != DragSource.Mouse)
            return;
        editor.FrameSeconds = ImGui.GetIO().DeltaTime;
        if (!dragging)
        {
            var released = !editor.Settling;
            editor.GizmoRelease();
            // As after a dot's click: the drag's click fell on nothing, so the window takes the keyboard back.
            if (released)
                window.BringBonesToFront();
            return;
        }
        // The ray snap puts the gizmo as it shows on the hit; the dot offset comes off below as after any drag.
        if (GizmoSnap.Drops(keys.Ctrl, keys.Shift, editor.AllowHoldSnap, editor.AllowRaySnap) && MouseHit(viewport) is { } hit &&
            PoseGizmo.ToModel(hit, world) is { } dropped)
            matrix.Translation = dropped;
        if (moved || matrix != shown)
            editor.GizmoStep(DotOffsets.Unshown(matrix, shift));
        else
            // Alt pressed or let go, or the bodies came in, with the mouse still: the hand follows anyway.
            editor.ContactCheck();
    }

    /// <summary>Ends a mouse drag whose gizmo went away under the mouse, and ImGuizmo's with it so it can't go on later.</summary>
    private void EndMouseDrag()
    {
        if (editor.Drag != DragSource.Mouse)
            return;
        editor.GizmoEnd();
        Abandon();
    }

    /// <summary>
    /// Ends a drag whose overlay stopped drawing (GPose ended, the window closed or the overlay was switched off), the mouse's or
    /// the Bridge tool's, as Instant Edit's <c>EndGizmo</c> does: one undo step for what it did, and the partial no longer watched.
    /// </summary>
    private void CheckGizmo()
    {
        if (Wanted || editor.Drag is not { } source)
            return;
        editor.GizmoEnd();
        if (source == DragSource.Mouse)
            Abandon();
    }

    private static void Abandon(int id = GizmoId)
    {
        ImGuizmo.SetID(id);
        ImGuizmo.Enable(false);
        ImGuizmo.Enable(true);
        ImGuizmo.SetID(NoGizmoId);
    }

    private static float Scaled(float value) => value * Theme.Current.Metrics.Scale;
}
