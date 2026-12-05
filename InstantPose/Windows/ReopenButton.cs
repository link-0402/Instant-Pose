using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Windowing;
using InstantPose.Game;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// A small button over the game that opens the posing window again, shown in GPose while that window is closed and the setting is on
/// (<see cref="ReopenRule.Shows"/>): a click opens the window, a drag moves the button, its spot saved when let go. Ktisis's tray icon
/// (<c>Interface/Windows/TrayIcon.cs</c>, GPL-3.0, see THIRD-PARTY-NOTICES.md), its behaviour only: here a FontAwesome glyph rather than
/// its art, a drag told by distance rather than by a quarter-second hold, and no right-click menu. It never reads the posing editor, so
/// nothing is watched while the window is closed. Registered beside the overlay, so a cutscene's hide skips it too.
/// </summary>
internal sealed class ReopenButton : Window
{
    private const ImGuiWindowFlags Still = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoBackground | ImGuiWindowFlags.NoDocking |
        ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoNav |
        ImGuiWindowFlags.AlwaysAutoResize;

    /// <summary>The button's side, in pixels at 100 %.</summary>
    private const float Side = 40;

    private readonly PosingWindow window;
    private readonly GPoseService gpose;
    private readonly Configuration config;
    private readonly Action save;

    // A press on the button: where the mouse went down, where it holds the window, and once it has gone past the threshold, the drag's spot.
    private Vector2 pressed;
    private Vector2 grab;
    private Vector2? dragged;

    public ReopenButton(PosingWindow window, GPoseService gpose, Configuration config, Action save)
        : base("##InstantPoseReopen", Still, true)
    {
        this.window = window;
        this.gpose = gpose;
        this.config = config;
        this.save = save;
        // Always open; whether it draws is the rule's call, so no key or click can close it for good.
        IsOpen = true;
        RespectCloseHotkey = false;
        AllowPinning = false;
        AllowClickthrough = false;
        AllowBackgroundBlur = false;
        DisableWindowSounds = true;
        DisableFadeInFadeOut = true;
    }

    /// <summary>The setting: whether the button shows in GPose while the posing window is closed (on by default).</summary>
    public bool Enabled
    {
        get => config.ShowReopenButton;
        set
        {
            if (config.ShowReopenButton == value)
                return;
            config.ShowReopenButton = value;
            save();
        }
    }

    /// <summary>Whether the button draws now (<see cref="ReopenRule.Shows"/>).</summary>
    public bool Wanted => ReopenRule.Shows(gpose.IsGPosing, window.IsOpen, config.ShowReopenButton);

    /// <summary>The ImGui frame of the last draw, -1 before the first.</summary>
    public int DrawnFrame { get; private set; } = -1;

    /// <summary>Where the button stood at the last draw, from the game window's top left.</summary>
    public Vector2? DrawnSpot { get; private set; }

    public override bool DrawConditions()
    {
        // A drag the button stopped drawing under is dropped, its spot unsaved.
        if (!Wanted)
            dragged = null;
        return Wanted;
    }

    public override void PreDraw()
    {
        var viewport = ImGui.GetMainViewport();
        var scale = Theme.Current.Metrics.Scale;
        // Placed every frame from the saved spot, so a Bridge test's settings release puts it back too.
        var spot = ReopenRule.Place(dragged ?? config.ReopenButtonPosition, ReopenRule.DefaultSpot * scale, viewport.Size, new Vector2(Side * scale));
        ImGui.SetNextWindowPos(viewport.Pos + spot);
        DrawnSpot = spot;
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
    }

    public override void PostDraw() => ImGui.PopStyleVar(2);

    public override void Draw()
    {
        DrawnFrame = ImGui.GetFrameCount();
        var scale = Theme.Current.Metrics.Scale;
        var size = new Vector2(Side * scale);
        // A dark backing, so the glyph reads over any scene.
        var corner = ImGui.GetCursorScreenPos();
        ImGui.GetWindowDrawList().AddRectFilled(corner, corner + size, ImGui.GetColorU32(Theme.Current.Palette.Panel with { W = .8f }), Theme.Current.Metrics.FrameRounding);
        var clicked = Ui.GhostIconButton("##reopen", FontAwesomeIcon.Child, size: size);
        var mouse = ImGui.GetMousePos();
        var viewport = ImGui.GetMainViewport();
        if (ImGui.IsItemActivated())
        {
            pressed = mouse;
            grab = mouse - ImGui.GetWindowPos();
            dragged = null;
        }
        if (ImGui.IsItemActive() && (dragged != null || ReopenRule.Dragged(mouse - pressed, ReopenRule.DragThreshold * scale)))
            dragged = mouse - grab - viewport.Pos;
        if (clicked && dragged == null)
            window.Toggle();
        if (ImGui.IsItemDeactivated() && dragged is { } spot)
        {
            // Saved once, when let go, where the next frames place it.
            config.ReopenButtonPosition = ReopenRule.Place(spot, spot, viewport.Size, size);
            save();
            dragged = null;
        }
        if (dragged == null)
            Ui.Tooltip("Instant Pose: click to open the posing window, drag to move this button.");
    }
}
