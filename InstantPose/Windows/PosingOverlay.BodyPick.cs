using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using InstantPose.Camera;
using InstantPose.Posing.Contact;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// Place on body's pick on the overlay (<see cref="PoseEditor.BeginPlace"/>): while it lasts the dots and the gizmo give way to it. The mouse's
/// ray goes against the bodies the pick read; the spot it meets shows as a disc on the surface, its region beside the mouse. A click there
/// places the hand (Shift+click keeps the pick); a right-click that doesn't turn the camera cancels it, as Escape does in the Posing window.
/// </summary>
internal sealed partial class PosingOverlay
{
    // The disc's radius on the surface, metres, its corners, and how far it floats off the surface so it isn't hidden in it.
    private const float SpotRadius = 0.03f, SpotLift = 0.002f;
    private const int SpotCorners = 24;

    // Where and when (ImGui's time) the right button went down off every window during the pick: let go soon and near there, it cancels.
    private (Vector2 At, double Time)? pickRight;
    // The left press under way began on a body (the pick took it); when the wheel last turned (ImGui's time).
    private bool pickLeft;
    private double pickWheel = double.NegativeInfinity;
    // Escape was down during the pick: it stays away from the game until it is let go.
    private bool pickEscape;

    /// <summary>Whether the pick draws: under way, with the main and Posing windows open in GPose.</summary>
    public bool BodyPickWanted => editor.Placing && window.MainOpen && window.IsOpen && editor.Session.GPose.IsGPosing;

    /// <summary>
    /// Once a frame (<see cref="BodyPlace.Overlay"/>): the pick ends when its overlay can't draw it, or a light or a field's place takes the
    /// overlay, saying so. While it lasts, and while the Escape that cancelled it stays down, the game never gets Escape (GPose would end),
    /// whichever window draws; the game's chat keeps its own.
    /// </summary>
    private void CheckBodyPick()
    {
        if (editor.Placing || pickEscape)
        {
            if (!ShortcutKeys.GameTyping())
                keys.Withhold(VirtualKey.ESCAPE);
            pickEscape = ShortcutKeys.Down(VirtualKey.ESCAPE);
        }
        if (editor.Placing && BodyPlace.Overlay(BodyPickWanted, LightsWanted, PlacesWanted) is { End: true } ended)
            editor.CancelPlace(ended.Note);
    }

    /// <summary>
    /// The pick this frame, as the class says. The game takes no click on a body (<see cref="BodyPlace.Capture"/>); over a window nothing is
    /// picked.
    /// </summary>
    private void DrawBodyPick((Matrix4x4 View, Matrix4x4 Projection) camera, OverlayViewport viewport)
    {
        var io = ImGui.GetIO();
        var mouse = ImGui.GetMousePos();
        var now = ImGui.GetTime();
        var free = !ImGui.IsWindowHovered(ImGuiHoveredFlags.AnyWindow) && !ImGui.IsAnyItemActive() &&
                   !ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel);
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            pickRight = free ? (mouse, now) : null;
        var rightClick = ImGui.IsMouseReleased(ImGuiMouseButton.Right) && pickRight is { } down &&
                         BodyPlace.RightClickCancels(now - down.Time, Vector2.Distance(down.At, mouse), Scaled(BodyPlace.ClickSlop));
        if (!ImGui.IsMouseDown(ImGuiMouseButton.Right))
            pickRight = null;
        if (io.MouseWheel != 0 || io.MouseWheelH != 0)
            pickWheel = now;

        PlaceSpot? spot = null;
        if (free && MouseRay(camera.View, camera.Projection, mouse, viewport) is var (origin, direction))
            spot = editor.PlaceAim(origin, direction);
        var click = free && ImGui.IsMouseClicked(ImGuiMouseButton.Left);
        if (click)
            pickLeft = spot != null;
        else if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            pickLeft = false;
        // The game must not take a click on a body as well; a camera turn or zoom stays the game's.
        if (BodyPlace.Capture(spot != null, ImGui.IsMouseDown(ImGuiMouseButton.Left), pickLeft,
                ImGui.IsMouseDown(ImGuiMouseButton.Right) || ImGui.IsMouseDown(ImGuiMouseButton.Middle), now - pickWheel))
            ImGui.SetNextFrameWantCaptureMouse(true);
        if (spot is { } at)
        {
            DrawSpot(at, camera.View * viewport.Projection(camera.Projection), viewport);
            ImGui.SetTooltip(BodyPlace.Label(at, editor.PlaceOwner(at)));
        }
        else if (free && editor.PlaceReading)
            ImGui.SetTooltip(BodyPlace.Reading);

        var input = BodyPlace.Input(rightClick, click, keys.Shift, spot != null);
        if (input == PlaceInput.Cancel)
            editor.CancelPlace(BodyPlace.Cancelled);
        else if (input is PlaceInput.Place or PlaceInput.PlaceAndStay)
        {
            editor.PlaceOnBody(spot!.Value, input == PlaceInput.PlaceAndStay);
            // As after a dot's click: the click fell on nothing, so the window takes the keyboard back (Escape stays the pick's, not the game's).
            window.BringBonesToFront();
        }
    }

    /// <summary>The world ray under the mouse on the displayed image. The Bridge's place_on_body casts the same.</summary>
    internal static (Vector3 Origin, Vector3 Direction)? MouseRay(Matrix4x4 view, Matrix4x4 projection, Vector2 mouse, OverlayViewport viewport) =>
        viewport.Contains(mouse) ? BodyPlace.Ray(view, viewport.Projection(projection), mouse, viewport.Pos, viewport.Size) : null;

    /// <summary>The spot as a disc on the surface square to its normal, with a short tick along the normal.</summary>
    private static void DrawSpot(PlaceSpot spot, Matrix4x4 toClip, OverlayViewport viewport)
    {
        var normal = spot.Normal;
        var u = Vector3.Normalize(Vector3.Cross(normal, MathF.Abs(normal.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX));
        var v = Vector3.Cross(normal, u);
        var centre = spot.Point + normal * SpotLift;
        var corners = new Vector2[SpotCorners];
        for (var i = 0; i < SpotCorners; i++)
        {
            var angle = 2 * MathF.PI * i / SpotCorners;
            if (!PoseGizmo.Project(centre + (u * MathF.Cos(angle) + v * MathF.Sin(angle)) * SpotRadius, toClip, viewport.Pos, viewport.Size, out corners[i]))
                return;
        }
        var p = Theme.Current.Palette;
        var drawList = ImGui.GetWindowDrawList();
        foreach (var corner in corners)
            drawList.PathLineTo(corner);
        drawList.PathFillConvex(ImGui.GetColorU32(p.Accent with { W = .35f }));
        foreach (var corner in corners)
            drawList.PathLineTo(corner);
        drawList.PathStroke(ImGui.GetColorU32(p.Accent), ImDrawFlags.Closed, Scaled(2));
        if (PoseGizmo.Project(centre, toClip, viewport.Pos, viewport.Size, out var from) &&
            PoseGizmo.Project(centre + normal * SpotRadius * 1.5f, toClip, viewport.Pos, viewport.Size, out var to))
            drawList.AddLine(from, to, ImGui.GetColorU32(p.Accent), Scaled(2));
    }
}
