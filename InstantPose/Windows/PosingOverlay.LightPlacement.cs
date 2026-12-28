using System.Numerics;
using Dalamud.Bindings.ImGui;
using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Posing.Contact;
using LinkUi;

namespace InstantPose.Windows;

internal sealed partial class PosingOverlay
{
    private (Vector2 At, double Time)? placementRight;
    private double placementWheel = double.NegativeInfinity;

    // Runs even when the overlay won't draw. Only a pick begun from the panel needs the Transform tab and the same selection.
    private void CheckLightPlacement()
    {
        var panel = window.Lights;
        if (panel.Placement is not { Active: true } tool)
        {
            placementRight = null;
            return;
        }
        if (tool.Bridge)
            tool.Check();
        else if (!LightsWanted || !panel.PlacementShown || panel.Picked?.Id != tool.LightId)
            panel.PlacementProblem(tool.Cancel());
        else
            window.CancelLightOnEscape();
    }

    private void DrawLightPlacement(LightPlacementTool tool, (Matrix4x4 View, Matrix4x4 Projection) camera, OverlayViewport viewport)
    {
        var mouse = ImGui.GetMousePos();
        var now = ImGui.GetTime();
        // While dragging, this full-screen window takes inputs to hold the camera still. Only other windows cover the target.
        var free = (!ImGui.IsWindowHovered(ImGuiHoveredFlags.AnyWindow) || ImGui.IsWindowHovered()) &&
                   !ImGui.IsAnyItemActive() && !ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel);
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            placementRight = free ? (mouse, now) : null;
        if (ImGui.IsMouseReleased(ImGuiMouseButton.Right) && placementRight is { } down &&
            BodyPlace.RightClickCancels(now - down.Time, Vector2.Distance(down.At, mouse), Scaled(BodyPlace.ClickSlop)))
        {
            window.Lights.PlacementProblem(tool.Cancel());
            return;
        }

        var wasDragging = tool.Dragging;
        var io = ImGui.GetIO();
        if (io.MouseWheel != 0 || io.MouseWheelH != 0)
            placementWheel = now;
        var turning = ImGui.IsMouseDown(ImGuiMouseButton.Right) || ImGui.IsMouseDown(ImGuiMouseButton.Middle);
        var input = wasDragging
            ? ImGui.IsMouseDown(ImGuiMouseButton.Left) ? LightPlacementInput.Move : LightPlacementInput.Release
            : free && !turning && ImGui.IsMouseClicked(ImGuiMouseButton.Left) ? LightPlacementInput.Press : LightPlacementInput.Hover;
        var ray = free ? MouseRay(camera.View, camera.Projection, mouse, viewport) : null;
        var why = tool.Input(input, ray, wasDragging ? io.MouseWheel : 0);
        if (wasDragging || tool.Dragging || BodyPlace.Capture(tool.Hit != null, ImGui.IsMouseDown(ImGuiMouseButton.Left), false, turning, now - placementWheel))
            ImGui.SetNextFrameWantCaptureMouse(true);
        if (!tool.Active)
        {
            window.Lights.PlacementProblem(why);
            if (wasDragging)
                window.MainWindow?.BringToFront();
            return;
        }
        if (!free)
            return;
        var name = editor.Session.Tracker.Find(tool.ActorIndex) is { } actor ? editor.Session.ShownName(actor) : "Actor";
        if (tool.Hit is not { } hit)
        {
            ImGui.SetTooltip($"{name} · {tool.Mode}\n{why}" + (tool.Dragging ? " Release to cancel." : ""));
            return;
        }
        ImGui.SetTooltip($"{name} · {tool.Mode} · {hit.Distance:F2} m");
        var draw = ImGui.GetWindowDrawList();
        var colour = ImGui.GetColorU32(Theme.Current.Palette.Accent);
        draw.AddCircle(mouse, Scaled(6), 0xFF000000, 20, Scaled(4));
        draw.AddCircle(mouse, Scaled(6), colour, 20, Scaled(2));
        var matrix = camera.View * viewport.Projection(camera.Projection);
        if (PoseGizmo.Project(hit.Point + .05f * hit.Direction, matrix, viewport.Pos, viewport.Size, out var end) &&
            Vector2.DistanceSquared(mouse, end) > 1)
        {
            var tip = mouse + Vector2.Normalize(end - mouse) * Scaled(25);
            draw.AddLine(mouse, tip, 0xFF000000, Scaled(4));
            draw.AddLine(mouse, tip, colour, Scaled(2));
        }
    }
}
