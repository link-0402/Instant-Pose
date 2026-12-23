using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Bindings.ImGuizmo;
using InstantPose.Camera;

namespace InstantPose.Windows;

/// <summary>
/// The place gizmo (<see cref="PlaceGizmos"/>): while a field's toggle shows its place (the actor, a gaze spot, a prop, the cutscene's offset),
/// a move gizmo, with rings too for a place that turns, stands on it in the world's axes, with its own ImGuizmo id. The bones' dots and gizmo
/// give way meanwhile, as they do to the lights. As the light gizmo: the first frame ImGuizmo uses it begins a drag, each frame it moves writes the
/// place through the target's write (its fields' own call), the dragged matrix fed back while it lasts; letting go ends it. Ctrl snaps the drag to
/// steps (<see cref="GizmoSnap"/>); Shift on a frame that only moves it drops it onto the world surface under the mouse.
/// </summary>
internal sealed partial class PosingOverlay
{
    private const int PlaceGizmoId = 0x1B07;

    private PlaceTarget? placeDrag;
    private Matrix4x4 placeHeld;

    /// <summary>Whether the overlay draws a place gizmo: the posing window open, in GPose, with a place shown that still applies.</summary>
    public bool PlacesWanted => window.MainOpen && editor.Session.GPose.IsGPosing && window.Places.Valid() != null;

    /// <summary>The place gizmo's matrix (world) at the last draw; null when it didn't draw.</summary>
    public Matrix4x4? PlaceMatrix { get; private set; }

    private void DrawPlace()
    {
        PlaceMatrix = null;
        var places = window.Places;
        if (places.Valid() is not { } target || GameCamera.Read() is not { } camera)
        {
            EndPlaceDrag();
            return;
        }
        // Another place shown mid-drag: that drag ends.
        if (placeDrag != null && placeDrag != target)
            EndPlaceDrag();
        var viewport = ImGui.GetMainViewport();
        Matrix4x4 matrix;
        if (placeDrag != null)
            matrix = placeHeld;
        else if (target.Read() is { } place && PoseGizmo.Project(place.Position, camera.View * camera.Projection, viewport.Pos, viewport.Size, out _))
            matrix = PoseGizmo.Bone(place.Position, place.Rotation);
        else
            return;
        PlaceMatrix = matrix;
        var shown = matrix;
        var view = camera.View;
        var projection = camera.Projection;
        // A field being dragged in an editor keeps the gizmo still.
        var free = placeDrag != null || !ImGui.IsAnyItemActive();
        var operation = target.Turns ? ImGuizmoOperation.Translate | ImGuizmoOperation.Rotate : ImGuizmoOperation.Translate;
        var snap = GizmoSnap.Values(target.Turns ? GizmoOperation.Universal : GizmoOperation.Translate, keys.Ctrl, keys.Shift, editor.AllowHoldSnap);

        var moved = Manipulate(PlaceGizmoId, viewport, ref view, ref projection, operation, ImGuizmoMode.World, free, snap, ref matrix, out var dragging, out var over);

        // The game must not turn its camera with the drag.
        if (dragging || over)
            ImGui.SetNextFrameWantCaptureMouse(true);
        if (!dragging || !free)
        {
            if (placeDrag != null)
            {
                EndPlaceDrag(abandon: false);
                // As after a dot's click: the drag's click fell on nothing, so the window takes the keyboard back.
                window.MainWindow?.BringToFront();
            }
            return;
        }
        if (placeDrag == null)
        {
            if (target.Begin?.Invoke() == false)
            {
                Abandon(PlaceGizmoId);
                return;
            }
            placeDrag = target;
            places.Dragging = true;
        }
        // Before it is held, so ImGuizmo goes on from the dropped place; only on a frame that doesn't turn it.
        if (GizmoSnap.Drops(keys.Ctrl, keys.Shift, editor.AllowHoldSnap, editor.AllowRaySnap) &&
            Quaternion.Dot(PoseGizmo.Rotation(matrix), PoseGizmo.Rotation(shown)) is > .99999f or < -.99999f && worldAt(ImGui.GetMousePos()) is { } hit)
            matrix.Translation = hit;
        placeHeld = matrix;
        if (!moved && matrix == shown)
            return;
        places.Problem = target.Write(matrix.Translation, target.Turns ? PoseGizmo.Rotation(matrix) : Quaternion.Identity);
    }

    /// <summary>Ends a place drag the overlay no longer draws (the place hidden or gone, the window closed, GPose ended).</summary>
    private void CheckPlaceGizmo()
    {
        if (!PlacesWanted)
            EndPlaceDrag();
    }

    /// <summary>Ends a place drag: the target's end, and ImGuizmo's drag with it when the gizmo went away under the mouse.</summary>
    private void EndPlaceDrag(bool abandon = true)
    {
        if (placeDrag == null)
            return;
        var ended = placeDrag;
        placeDrag = null;
        window.Places.Dragging = false;
        ended.End?.Invoke();
        if (abandon)
            Abandon(PlaceGizmoId);
    }

    /// <summary>
    /// One ImGuizmo with its own id over the whole view, greyed and still unless <paramref name="free"/>, ImGuizmo's state put back after it.
    /// True when it moved <paramref name="matrix"/>.
    /// </summary>
    private bool Manipulate(int id, ImGuiViewportPtr viewport, ref Matrix4x4 view, ref Matrix4x4 projection, ImGuizmoOperation operation, ImGuizmoMode mode,
        bool free, Vector3? snap, ref Matrix4x4 matrix, out bool dragging, out bool over)
    {
        ImGuizmo.SetID(id);
        ImGuizmo.BeginFrame();
        ImGuizmo.SetDrawlist();
        ImGuizmo.SetRect(viewport.Pos.X, viewport.Pos.Y, viewport.Size.X, viewport.Size.Y);
        ImGuizmo.SetOrthographic(PoseGizmo.IsOrtho(projection));
        ImGuizmo.AllowAxisFlip(editor.AllowAxisFlip);
        ImGuizmo.Enable(free);
        var moved = snap is { } steps
            ? ImGuizmo.Manipulate(ref view, ref projection, operation, mode, ref matrix, ref steps.X)
            : ImGuizmo.Manipulate(ref view, ref projection, operation, mode, ref matrix);
        dragging = ImGuizmo.IsUsing();
        over = ImGuizmo.IsOver();
        ImGuizmo.Enable(true);
        ImGuizmo.AllowAxisFlip(true);
        ImGuizmo.SetID(NoGizmoId);
        return moved;
    }
}
