using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Bindings.ImGuizmo;
using InstantPose.Camera;
using InstantPose.Game;

namespace InstantPose.Windows;

/// <summary>
/// The light overlay (P6.6b), while a light or the world lights are picked in GPose: each light Instant Pose made as its small shape (<see cref="LightShapes"/>,
/// Brio's <c>DrawLightOverlays</c>, <c>UI/Windows/Specialized/PosingOverlayWindow.cs</c>, GPL-3.0, from Stagehand by universalconquistador),
/// the picked light (one made; GPose's camera lights draw nothing) with its reach and a translate and rotate gizmo of its own ImGuizmo id, and the world
/// lights of the last walk within range as Ktisis's markers (<c>Interface/Overlay/SceneDraw.cs</c>, <c>DrawWorldLights</c>, GPL-3.0). A click
/// on a light's shape picks it in the light editor (Brio's <c>AutoSelectLightWhenClickingOnALight</c>, always on); a click on a marker imports that
/// light and picks the copy. The colours are fixed: Brio's light colours (<c>Config/PosingConfiguration.cs</c>, lines 17 to 19) and Ktisis's
/// marker colour (<c>Data/Config/Sections/OverlayConfig.cs</c>, line 32). A drag writes the light's place and turn through the editor's write
/// (<see cref="LightList.Set"/> or <see cref="LightList.SetCamera"/>), each frame it moves, only the fields it changed, the dragged matrix fed
/// back to ImGuizmo while it lasts as the bone gizmo's is. The bones' dots and gizmo don't draw meanwhile.
/// </summary>
internal sealed partial class PosingOverlay
{
    // The light gizmo's own ImGuizmo id, apart from the bone gizmo's.
    private const int LightGizmoId = 0x1B06;

    // ImGui's packed colours (alpha, blue, green, red): Brio's LightCircleNormalColor, LightCircleHoveredColor and LightCircleSelectedColor,
    // and Ktisis's LightNodeColor.
    private const uint LightNormal = 0xFF00D9FC;
    private const uint LightHover = 0xFF2CE2FF;
    private const uint LightSelected = 0xFF00D9FC;
    private const uint MarkerColour = 0xFF00DEFF;

    /// <summary>A light the overlay draws: which one (as the editor picks it), its label and its values this frame.</summary>
    private readonly record struct LightTarget(LightPanel.Pick Pick, string Label, LightValues Values);

    // A light gizmo drag: the light, and the matrix fed back to ImGuizmo while it lasts (Brio's _trackingTransform).
    private LightPanel.Pick? lightDrag;
    private Matrix4x4 lightHeld;
    private bool lightGizmoOver;

    /// <summary>Whether the overlay draws the lights: the posing window showing a light or the world lights, in GPose (whatever the bones' overlay switch says).</summary>
    public bool LightsWanted => window.MainOpen && window.LightsShown && editor.Session.GPose.IsGPosing;

    /// <summary>How many lights' shapes the last draw showed.</summary>
    public int LightsDrawn { get; private set; }

    /// <summary>How many world light markers the last draw showed.</summary>
    public int MarkersDrawn { get; private set; }

    /// <summary>What the mouse was on at the last draw: a light's label, or "marker 0x…" for a world light's marker; null for nothing.</summary>
    public string? LightHovered { get; private set; }

    /// <summary>Whether the light gizmo is being dragged.</summary>
    public bool LightDragging => lightDrag != null;

    private void DrawLights()
    {
        var lights = editor.Session.Lights;
        var panel = window.Lights;
        if (GameCamera.Read() is not { } camera)
        {
            EndLightDrag();
            return;
        }
        var viewport = ImGui.GetMainViewport();
        var toClip = camera.View * camera.Projection;
        var picked = panel.Picked;

        // Every light made. GPose's camera lights get no shape or gizmo, picked or not: the game holds them relative to the camera, so their
        // place as a world point is nowhere near where they light from, and they are edited from the panel's fields alone.
        var targets = new List<LightTarget>();
        foreach (var view in lights.Views)
            if (lights.Read(view.Id) is { } read)
                targets.Add(new LightTarget(new LightPanel.Pick(view.Id, null), view.Label, read.Values));

        if (strokes.Count > targets.Count)
            strokes.Clear();
        // Each light's strokes on the screen; its small shape's runs are what a click hits.
        var drawn = new List<(LightStrokeKind Kind, List<Vector2[]> Runs)>[targets.Count];
        var hits = new List<Vector2[]>[targets.Count];
        for (var i = 0; i < targets.Count; i++)
        {
            drawn[i] = [];
            hits[i] = [];
            foreach (var stroke in Strokes(targets[i], targets[i].Pick == picked))
            {
                var runs = LightShapes.Project(stroke.Points, toClip, viewport.Pos, viewport.Size);
                drawn[i].Add((stroke.Kind, runs));
                if (stroke.Kind == LightStrokeKind.Shape)
                    hits[i].AddRange(runs);
            }
            if (hits[i].Count > 0)
                LightsDrawn++;
        }

        // The markers: the last walk's world lights in range of the camera now, not kept hidden by an import.
        var markers = GameCamera.Position(camera.View) is { } eye
            ? LightShapes.Markers(lights.WorldLights, address => lights.ImportedBy(address) != null, eye, LightShapes.MarkerRange)
            : [];
        var markerAt = new Vector2[markers.Count];
        var markerShown = new bool[markers.Count];
        for (var i = 0; i < markers.Count; i++)
        {
            markerShown[i] = PoseGizmo.Project(markers[i].Light.Values.Position, toClip, viewport.Pos, viewport.Size, out markerAt[i]);
            if (markerShown[i])
                MarkersDrawn++;
        }

        // As the dots: a shape or a marker takes the mouse when no window, field, popup, drag or the gizmo (as of last frame) has it; a light
        // before a marker.
        var hover = -1;
        var markerHover = -1;
        if (lightDrag == null && !lightGizmoOver && !ImGui.IsWindowHovered(ImGuiHoveredFlags.AnyWindow) && !ImGui.IsAnyItemActive() &&
            !ImGui.IsPopupOpen("", ImGuiPopupFlags.AnyPopupId | ImGuiPopupFlags.AnyPopupLevel) &&
            (!ImGui.IsAnyMouseDown() || ImGui.IsMouseClicked(ImGuiMouseButton.Left)))
        {
            hover = LightShapes.Hit(hits, ImGui.GetMousePos(), Scaled(8));
            if (hover < 0)
                markerHover = BoneOverlayModes.Nearest(markerAt, markerShown, ImGui.GetMousePos(), Scaled(10));
        }

        var drawList = ImGui.GetWindowDrawList();
        for (var i = 0; i < targets.Count; i++)
        {
            var selected = targets[i].Pick == picked;
            var colour = i == hover ? LightHover : selected ? LightSelected : (LightNormal & 0x00FFFFFF) | 0x99000000;
            foreach (var (kind, runs) in drawn[i])
            {
                var (strokeColour, thickness) = kind switch
                {
                    LightStrokeKind.Falloff => ((colour & 0x00FFFFFF) | 0x66000000, 1f),
                    LightStrokeKind.Reach => (colour, 2f),
                    _ => (colour, selected || i == hover ? 2f : 1f),
                };
                foreach (var run in runs)
                {
                    foreach (var point in run)
                        drawList.PathLineTo(point);
                    drawList.PathStroke(strokeColour, ImDrawFlags.None, Scaled(thickness));
                }
            }
        }
        DrawMarkers(drawList, markers, markerAt, markerShown, markerHover);
        var chosen = targets.FindIndex(target => target.Pick == picked);
        DrawLightGizmo(lights, panel, chosen >= 0 ? targets[chosen] : null, camera.View, camera.Projection, toClip, viewport);

        // The mouse reached the gizmo this frame: it takes the click.
        if (lightGizmoOver)
            return;
        if (hover >= 0)
        {
            var target = targets[hover];
            LightHovered = target.Label;
            // The game must not take the click as well.
            ImGui.SetNextFrameWantCaptureMouse(true);
            ImGui.SetTooltip(target.Pick == picked ? target.Label : $"{target.Label}\nClick to edit.");
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                panel.Picked = target.Pick;
                // The main window shows the light's editor (not the import list) and the Scene window highlights its row.
                window.Pick = ScenePick.Light;
                // As after a dot's click: the click fell on nothing to ImGui, so the posing window takes the keyboard back.
                window.MainWindow?.BringToFront();
            }
        }
        else if (markerHover >= 0)
        {
            var marker = markers[markerHover];
            LightHovered = $"marker 0x{marker.Light.Address:X}";
            ImGui.SetNextFrameWantCaptureMouse(true);
            ImGui.SetTooltip($"World light: {LightPanel.ShapeName(marker.Light.Values.LightShape)}, {marker.Distance:0.0} m\nClick to import.");
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                panel.Made(lights.Import(marker.Light.Address));
                window.MainWindow?.BringToFront();
            }
        }
    }

    // Each light's strokes in the world, kept while the light stands still.
    private readonly Dictionary<LightPanel.Pick, (LightValues Values, bool Selected, IReadOnlyList<LightStroke> Strokes)> strokes = [];

    private IReadOnlyList<LightStroke> Strokes(LightTarget target, bool selected)
    {
        if (strokes.TryGetValue(target.Pick, out var kept) && kept.Selected == selected && kept.Values == target.Values)
            return kept.Strokes;
        var made = LightShapes.Strokes(target.Values, selected);
        strokes[target.Pick] = (target.Values, selected, made);
        return made;
    }

    /// <summary>Ktisis's markers: a filled triangle with a dark outline, smaller with distance; ringed while the mouse is on it.</summary>
    private static void DrawMarkers(ImDrawListPtr drawList, IReadOnlyList<LightMarker> markers, Vector2[] at, bool[] shown, int hover)
    {
        for (var i = 0; i < markers.Count; i++)
        {
            if (!shown[i])
                continue;
            var radius = Scaled(7) * LightShapes.MarkerScale(markers[i].Distance, LightShapes.MarkerRange);
            drawList.AddNgonFilled(at[i], radius, MarkerColour, 3);
            drawList.AddNgon(at[i], radius + Scaled(.5f), 0xFF000000, 3, Scaled(1));
            if (i == hover)
                drawList.AddCircle(at[i], radius + Scaled(3), 0xFFFFFFFF, 0, Scaled(1.5f));
        }
    }

    /// <summary>
    /// The translate and rotate gizmo on the picked light (translate alone while it is kept pointed at an actor), in the world's axes. The first frame ImGuizmo uses it begins a drag; each frame it
    /// moves writes the fields it changed; letting go ends it. No gizmo while the light's centre is behind the camera (a new light sits at it).
    /// Ctrl snaps the move to steps (<see cref="GizmoSnap"/>); Shift (not Ctrl+Shift with the hold snap on, <see cref="GizmoSnap.Drops"/>) on a
    /// frame whose change is a move alone drops the light onto the world surface
    /// under the mouse, so a turn, or a frame the mouse stood still, never jumps it there. Where the ray hits nothing the light stays as dragged.
    /// No gizmo either on a light another GPose Together member is editing.
    /// </summary>
    private void DrawLightGizmo(LightList lights, LightPanel panel, LightTarget? target, Matrix4x4 view, Matrix4x4 projection, Matrix4x4 toClip, ImGuiViewportPtr viewport)
    {
        lightGizmoOver = false;
        // No gizmo on a light another GPose Together member is editing (its editor says who); a drag going on ends.
        if (target is not { } light || !PoseGizmo.Project(light.Values.Position, toClip, viewport.Pos, viewport.Size, out _) ||
            light.Pick.Id is { } shared && editor.Session.HeldBy(Together.SceneKind.Light, shared) != null)
        {
            EndLightDrag();
            return;
        }
        // Another light picked mid-drag: that drag ends.
        if (lightDrag is { } dragged && dragged != light.Pick)
            EndLightDrag();
        var matrix = lightDrag != null ? lightHeld : LightShapes.Gizmo(light.Values);
        var shown = matrix;
        // A field being dragged in the editor keeps the gizmo still.
        var free = lightDrag != null || !ImGui.IsAnyItemActive();
        var snap = GizmoSnap.Values(GizmoOperation.Universal, keys.Ctrl, keys.Shift, editor.AllowHoldSnap);
        // A light kept pointed at an actor takes its turn from where it is, so the gizmo has no rings.
        var operation = panel.KeepsPointed(light.Pick) ? ImGuizmoOperation.Translate : ImGuizmoOperation.Translate | ImGuizmoOperation.Rotate;

        ImGuizmo.SetID(LightGizmoId);
        ImGuizmo.BeginFrame();
        ImGuizmo.SetDrawlist();
        ImGuizmo.SetRect(viewport.Pos.X, viewport.Pos.Y, viewport.Size.X, viewport.Size.Y);
        ImGuizmo.SetOrthographic(PoseGizmo.IsOrtho(projection));
        ImGuizmo.AllowAxisFlip(editor.AllowAxisFlip);
        ImGuizmo.Enable(free);
        var moved = snap is { } steps
            ? ImGuizmo.Manipulate(ref view, ref projection, operation, ImGuizmoMode.World, ref matrix, ref steps.X)
            : ImGuizmo.Manipulate(ref view, ref projection, operation, ImGuizmoMode.World, ref matrix);
        var dragging = ImGuizmo.IsUsing();
        var over = ImGuizmo.IsOver();
        ImGuizmo.Enable(true);
        ImGuizmo.AllowAxisFlip(true);
        ImGuizmo.SetID(NoGizmoId);
        lightGizmoOver = over;

        // The game must not turn its camera with the drag.
        if (dragging || over)
            ImGui.SetNextFrameWantCaptureMouse(true);
        if (!dragging || !free)
        {
            if (lightDrag != null)
            {
                lightDrag = null;
                // As after a dot's click: the drag's click fell on nothing, so the window takes the keyboard back.
                window.MainWindow?.BringToFront();
            }
            return;
        }
        lightDrag = light.Pick;
        // Before it is held, so ImGuizmo goes on from the dropped place.
        if (GizmoSnap.Drops(keys.Ctrl, keys.Shift, editor.AllowHoldSnap, editor.AllowRaySnap) && LightShapes.Moved(light.Values, shown, matrix).Fields == LightFields.Position &&
            worldAt(ImGui.GetMousePos()) is { } hit)
            matrix.Translation = hit;
        lightHeld = matrix;
        if (!moved && matrix == shown)
            return;
        var (values, fields) = LightShapes.Moved(light.Values, shown, matrix);
        if (fields != LightFields.None)
            panel.WritePlace(lights, light.Pick, values, fields);
    }

    /// <summary>Ends a light drag the overlay no longer draws (another pick, the window closed, GPose ended).</summary>
    private void CheckLightGizmo()
    {
        if (!LightsWanted)
            EndLightDrag();
    }

    /// <summary>Ends a light drag whose gizmo went away, and ImGuizmo's with it so it can't go on later.</summary>
    private void EndLightDrag()
    {
        lightGizmoOver = false;
        if (lightDrag == null)
            return;
        lightDrag = null;
        Abandon(LightGizmoId);
    }
}
