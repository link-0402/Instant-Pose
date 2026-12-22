using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Keys;
using Dalamud.Interface;
using InstantPose.Camera;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// Instant Pose's settings, opened by Dalamud's settings button (<c>UiBuilder.OpenConfigUi</c>) and the main window's cog, in five tabs:
/// General (the GPose target, the reopen button, the autosave, pose files' apply on open, the free camera, the camera undo size and pose
/// from picture's model files), Gizmo
/// and overlay (the gizmo's switches and the dot offsets), Hotkeys, Plugins (the IPC and the other plugins' switches, Copy support info) and
/// Debug (the P0 debug view). It reads the posing core's parts from the posing window, which holds them while the core runs.
/// </summary>
internal sealed class SettingsWindow : ToolWindow
{
    // The tabs, by position: the strip's ids are the positions, so the names may change.
    private static readonly string[] Tabs = ["General", "Gizmo & overlay", "Hotkeys", "Plugins", "Debug"];
    private const int GeneralTab = 0, OverlayTab = 1, HotkeysTab = 2, PluginsTab = 3;

    private readonly PosingWindow posing;
    private readonly DebugView debug = new();

    // The tab shown; the window opens on General.
    private int tab = GeneralTab;

    // Whether Copy support info was clicked, for its note.
    private bool supportCopied;
    // The autosave sliders' values while dragged, set when let go.
    private int? heldSeconds;
    private int? heldKeep;
    // The camera undo size while dragged, set when let go.
    private int? heldUndoSize;
    // The dot offset's bone being typed.
    private string offsetBone = string.Empty;
    // Pose from picture's folder pick.
    private readonly Dalamud.Interface.ImGuiFileDialog.FileDialogManager imagePoseDialogs = new();

    /// <summary>Opens the first-time setup (General tab's button); set by the plugin.</summary>
    public Action? OpenSetup { get; set; }

    public SettingsWindow(PosingWindow posing)
        : base("Instant Pose settings###instantpose-settings")
    {
        this.posing = posing;
        Size = new Vector2(520, 620);
        SizeCondition = ImGuiCond.FirstUseEver;
    }

    protected override void DrawContent()
    {
        if (posing.StartError != null)
        {
            Ui.Banner("start-error", Severity.Error, posing.StartError);
            return;
        }
        if (posing.Editor is not { } editor)
        {
            Ui.EmptyState(FontAwesomeIcon.Cog, "Loading…");
            return;
        }
        if (posing.SettingsHeld?.Invoke() == true)
            Ui.Banner("settings-held", Severity.Warning, "A Bridge test is running. Changes here aren't saved, and reset when it ends.");
        Ui.TabStrip("settings-tabs", Tabs, ref tab);
        ImGui.Spacing();
        if (ImGui.BeginChild("settings-tab", Vector2.Zero))
        {
            switch (tab)
            {
                case GeneralTab:
                    DrawGeneral(editor);
                    break;
                case OverlayTab:
                    DrawGizmo(editor);
                    ImGui.Spacing();
                    Ui.SectionHeader("Dot offsets", "Move a bone's dot and gizmo, not the bone");
                    DrawDotOffsets(editor);
                    break;
                case HotkeysTab:
                    DrawHotkeys(editor);
                    break;
                case PluginsTab:
                    DrawPlugins();
                    break;
                default:
                    debug.Draw(editor.Session);
                    break;
            }
        }
        ImGui.EndChild();
    }

    /// <summary>Each time the window opens, it shows General.</summary>
    public override void OnOpen() => tab = GeneralTab;

    /// <summary>The gizmo's switches: axis flip, Ctrl snaps and Shift drops; then the overlay's hint rings; each saved when changed.</summary>
    private static void DrawGizmo(PoseEditor editor)
    {
        Ui.SectionHeader("Gizmo");
        var flip = editor.AllowAxisFlip;
        if (Ui.Checkbox("Flip gizmo axes##axis-flip", ref flip))
            editor.AllowAxisFlip = flip;
        Ui.Tooltip("Point the gizmo's arrows toward the camera.");
        var holdSnap = editor.AllowHoldSnap;
        if (Ui.Checkbox("Ctrl snaps##hold-snap", ref holdSnap))
            editor.AllowHoldSnap = holdSnap;
        Ui.Tooltip("Hold Ctrl while dragging to rotate in 5° steps and move or scale in 0.1 steps, or Ctrl+Shift for 0.5° and 0.01. " +
                   "Move + rotate and lights snap position only.");
        var raySnap = editor.AllowRaySnap;
        if (Ui.Checkbox("Shift drops##ray-snap", ref raySnap))
            editor.AllowRaySnap = raySnap;
        Ui.Tooltip("Hold Shift while moving to drop the bone or light onto the surface under the mouse. Bones drop with the Move gizmo only.");
        ImGui.Spacing();
        Ui.SectionHeader("Overlay");
        var rings = editor.ShowHintRings;
        if (Ui.Checkbox("Hint rings##hint-rings", ref rings))
            editor.ShowHintRings = rings;
        Ui.Tooltip("Ring the dots of bones the Hints button lists, in amber or red.");
    }

    private static readonly VirtualKey[] BindableKeys = [.. Enum.GetValues<VirtualKey>().Distinct().Where(key => key is not (VirtualKey.NO_KEY or VirtualKey.LBUTTON
        or VirtualKey.RBUTTON or VirtualKey.CANCEL or VirtualKey.MBUTTON or VirtualKey.XBUTTON1 or VirtualKey.XBUTTON2 or VirtualKey.SHIFT or VirtualKey.CONTROL
        or VirtualKey.MENU or VirtualKey.LWIN or VirtualKey.RWIN or VirtualKey.LSHIFT or VirtualKey.RSHIFT or VirtualKey.LCONTROL or VirtualKey.RCONTROL
        or VirtualKey.LMENU or VirtualKey.RMENU) && Dalamud.Interface.Utility.ImGuiHelpers.VirtualKeyToImGuiKey(key) != ImGuiKey.None)];

    private static readonly string[] BindableNames = ["None", .. BindableKeys.Select(key => key.GetFancyName())];

    /// <summary>The free camera's keys may also be Shift, Ctrl or Alt alone (its faster and slower keys), being held rather than pressed.</summary>
    private static readonly VirtualKey[] FlightBindableKeys = [.. BindableKeys, VirtualKey.SHIFT, VirtualKey.CONTROL, VirtualKey.MENU];

    private static readonly string[] FlightBindableNames = ["None", .. FlightBindableKeys.Select(key => key.GetFancyName())];

    /// <summary>
    /// The free camera's settings (p5-map section 9a): a new free camera's speed in metres a second (Brio's default speed), whether its keys move
    /// it (Brio's movement default) and Brio's flip of the keys past 90 degrees of roll. Its keys are on the Hotkeys tab.
    /// </summary>
    private static void DrawFreeCamera(FreeCameraKeys freeKeys)
    {
        var speed = freeKeys.Speed;
        Ui.Label("Speed", "A new free camera's speed. The faster and slower keys and the mouse wheel change it while flying.");
        ImGui.SetNextItemWidth(160 * Theme.Current.Metrics.Scale);
        // Saved once when let go.
        ImGui.SliderFloat("##free-speed", ref speed, FreeCameraMotion.MinSpeed, FreeCameraMotion.MaxSpeed, "%.2f m/s", ImGuiSliderFlags.Logarithmic | ImGuiSliderFlags.AlwaysClamp);
        if (ImGui.IsItemDeactivatedAfterEdit())
            freeKeys.Speed = speed;
        var moves = freeKeys.Moves;
        if (Ui.Checkbox("Keys move the camera##free-moves", ref moves))
            freeKeys.Moves = moves;
        Ui.Tooltip("When off, a new free camera only rotates with the mouse, and the keys stay the game's.");
        var flip = freeKeys.Flip;
        if (Ui.Checkbox("Flip keys past 90° roll##free-flip", ref flip))
            freeKeys.Flip = flip;
        Ui.Tooltip("Past 90° of roll, the movement keys and mouse rotation flip to match the screen.");
    }

    /// <summary>The General tab: the GPose target, the reopen button, the autosave, pose files' apply on open, the free camera and the camera undo size.</summary>
    private void DrawGeneral(PoseEditor editor)
    {
        if (posing.Roster is { } roster)
        {
            Ui.SectionHeader("GPose target");
            var pickSets = roster.PickSetsTarget;
            if (Ui.Checkbox("Picking sets the target##pick-sets-target", ref pickSets))
                roster.PickSetsTarget = pickSets;
            Ui.Tooltip("Picking an actor to pose also makes it the GPose target. New actors never become the target.");
            var targetPicks = roster.TargetPicks;
            if (Ui.Checkbox("Targeting picks the actor##target-picks", ref targetPicks))
                roster.TargetPicks = targetPicks;
            Ui.Tooltip("Targeting an actor in GPose makes it the actor you pose.");
            var hideNames = roster.HidePlayerNames;
            if (Ui.Checkbox("Hide player names", ref hideNames))
                roster.HidePlayerNames = hideNames;
            Ui.Tooltip("Show players as Actor 1, Actor 2… everywhere. NPCs and renamed actors keep their names.");
            ImGui.Spacing();
        }
        if (posing.Reopen is { } reopen)
        {
            // Ktisis's OpenTrayOnWorkspaceClose (Interface/Windows/ToolbarWindow.cs, lines 229 to 230).
            Ui.SectionHeader("Reopen button");
            var shown = reopen.Enabled;
            if (Ui.Checkbox("Show reopen button##reopen", ref shown))
                reopen.Enabled = shown;
            Ui.Tooltip("In GPose, a small button over the game reopens the main window when it's closed. Drag it to move it.");
            ImGui.Spacing();
        }
        if (posing.AutoSaver is { } autoSaver)
        {
            Ui.SectionHeader("Autosave");
            DrawAutoSave(autoSaver);
            ImGui.Spacing();
        }
        if (posing.Import is { } import)
        {
            // Ktisis's ImportPoseApplyOnSelect; presets keep it (ImportPresets.Applied).
            Ui.SectionHeader("Pose files");
            var onOpen = import.Options.ApplyOnSelect;
            if (Ui.Checkbox("Apply pose files on open##apply-on-open", ref onOpen))
                import.SetApplyOnOpen(onOpen);
            Ui.Tooltip("Apply files as soon as they're opened, without a preview.");
            ImGui.Spacing();
        }
        if (posing.FreeKeys is { } freeKeys)
        {
            Ui.SectionHeader("Free camera");
            DrawFreeCamera(freeKeys);
            ImGui.Spacing();
        }
        // Brio's undo history size (UI/Windows/SettingsWindow.cs, lines 918 to 921), here the camera's own, apart from the pose's.
        Ui.SectionHeader("Camera undo");
        var undoSize = heldUndoSize ?? editor.CameraUndoSize;
        Ui.Label("Steps kept", "Changes each camera can undo, separate from the pose. Bind its keys in Hotkeys.");
        ImGui.SetNextItemWidth(160 * Theme.Current.Metrics.Scale);
        if (ImGui.SliderInt("##camera-undo-size", ref undoSize, 0, CameraHistory.MaxLimit))
            heldUndoSize = undoSize;
        if (ImGui.IsItemDeactivated())
        {
            if (heldUndoSize is { } let)
                editor.CameraUndoSize = let;
            heldUndoSize = null;
        }
        ImGui.Spacing();
        posing.Still.DrawSettings();
        if (posing.ImagePose is { } imagePose)
        {
            ImGui.Spacing();
            ImagePoseUi.DrawSettings(imagePose, imagePoseDialogs, picture => imagePose.ShowConsent?.Invoke(picture), posing.CloseOnEscape);
        }
        if (OpenSetup is { } openSetup)
        {
            ImGui.Spacing();
            Ui.SectionHeader("Setup");
            if (Ui.IconTextButton(FontAwesomeIcon.Magic, "Run setup again", "The first-time setup, with the window size and the ReShade add-on."))
                openSetup();
        }
    }

    /// <summary>The Plugins tab: the IPC switch, the other plugins' switches and status, and Copy support info.</summary>
    private void DrawPlugins()
    {
        Ui.SectionHeader("Other plugins");
        if (posing.Ipc is { } ipc)
        {
            var allowed = ipc.Allowed;
            if (Ui.Checkbox("Let other plugins pose##allow-ipc", ref allowed))
                ipc.Allowed = allowed;
            Ui.Tooltip("Other plugins may read, load and reset the pose and transform of GPose actors.");
        }
        if (posing.OtherPlugins is not { } plugins)
            return;
        DrawIntegrations(plugins);
        ImGui.Spacing();
        Ui.SectionHeader("Support");
        if (Ui.IconTextButton(FontAwesomeIcon.Clipboard, "Copy support info",
                "Copy versions, plugin status and settings for a bug report, without names, paths or logs."))
        {
            ImGui.SetClipboardText(plugins.SupportText());
            supportCopied = true;
        }
        if (supportCopied)
            Ui.Hint("Copied to the clipboard.");
    }

    /// <summary>
    /// The Allow switches for Penumbra, Glamourer and Customize+ (Brio's <c>Allow*Integration</c>, on by default), each with its status line:
    /// loaded and its version, whether its IPC answers, allowed, and the last refusal.
    /// </summary>
    private static void DrawIntegrations(OtherPlugins plugins)
    {
        foreach (var plugin in OtherPlugins.Integrations)
        {
            var allowed = plugins.Allowed(plugin);
            if (Ui.Checkbox($"Allow {ActorLinks.Name(plugin)}##allow-{plugin}", ref allowed))
                plugins.SetAllowed(plugin, allowed);
            // Off refuses new changes only: what was already set is still restored when the spawn goes or GPose ends.
            Ui.Tooltip(plugin switch
            {
                LinkPlugin.Penumbra => "Give spawned actors a Penumbra collection, such as an MCDF file's temporary one.",
                LinkPlugin.Glamourer => "Copy and apply Glamourer states and designs.",
                _ => "Put Customize+ profiles on actors as temporary profiles.",
            });
            Ui.HintWrapped(plugins.Status(plugin).Text);
        }
    }

    /// <summary>Brio's autosave settings (<c>UI/Windows/SettingsWindow.cs</c>, its autosave part): on or off, how often, how many kept; and a save now.</summary>
    private void DrawAutoSave(PoseAutoSaver autoSaver)
    {
        var enabled = autoSaver.Enabled;
        if (Ui.Checkbox("Autosave poses##autosave", ref enabled))
            autoSaver.Enabled = enabled;
        Ui.Tooltip("In GPose, saves each actor whose pose changed since its last autosave.");
        var scale = Theme.Current.Metrics.Scale;
        using (Ui.Disabled(!enabled))
        {
            // Held here while dragged, set (and saved) once when let go: an autosave meanwhile runs and prunes by the saved values.
            var seconds = heldSeconds ?? autoSaver.Seconds;
            Ui.Label("Every");
            ImGui.SetNextItemWidth(160 * scale);
            if (ImGui.SliderInt("##autosave-seconds", ref seconds, PoseAutoSaves.MinSeconds, 600, "%d s"))
                heldSeconds = seconds;
            if (ImGui.IsItemDeactivated())
            {
                if (heldSeconds is { } let)
                    autoSaver.SetSeconds(let);
                heldSeconds = null;
            }
        }
        var keep = heldKeep ?? autoSaver.Keep;
        Ui.Label("Keep", "How many autosaves to keep. Older ones go to the Recycle Bin.");
        ImGui.SetNextItemWidth(160 * scale);
        if (ImGui.SliderInt("##autosave-keep", ref keep, PoseAutoSaves.MinKeep, 200))
            heldKeep = keep;
        if (ImGui.IsItemDeactivated())
        {
            if (heldKeep is { } kept)
                autoSaver.SetKeep(kept);
            heldKeep = null;
        }
        if (Ui.IconTextButton(FontAwesomeIcon.Save, "Save now", "Autosave every edited actor's pose and the scene now.", enabled: !autoSaver.Busy))
            autoSaver.SaveNow();
        Ui.HintWrapped(autoSaver.Message ?? $"Saved with the scene to {autoSaver.Root}, and listed in the libraries.");
    }

    /// <summary>The hotkey table's groups, in <see cref="Hotkeys.Order"/>'s order, each with its help for the row that names it.</summary>
    private static readonly (string Name, string? Help)[] HotkeyGroups =
    [
        ("Posing", null),
        ("Camera", "Free camera keys work while held with their ticked modifiers. Escape in the game stops the free camera."),
        ("Cutscene", "Cutscene keys work with the game or this window in front, even while the windows are hidden."),
        ("Guides", "Works in GPose with the game or this window in front, even with the windows closed."),
        ("Photo", "Works in GPose with any window in front, except while you type or a cutscene plays."),
    ];

    /// <summary>The action's group in <see cref="HotkeyGroups"/>: the cutscene's keys, the camera's (the free camera's among them), else posing.</summary>
    private static int HotkeyGroup(HotkeyAction action) =>
        Hotkeys.IsPhoto(action) ? 4
        : Hotkeys.IsGuides(action) ? 3
        : Hotkeys.IsCutscene(action) ? 2
        : Hotkeys.IsFlight(action) || action is HotkeyAction.CameraNext or HotkeyAction.CameraPrevious or HotkeyAction.CameraUndo or HotkeyAction.CameraRedo ? 1
        : 0;

    /// <summary>
    /// Brio's keybind editor (<c>Services/Input/KeybindEditor.cs</c>): per action, Ctrl, Shift and Alt boxes, the key, and back to the
    /// default; here also a button that unbinds it, and a warning for keys two actions share. The rows sit under their group's row.
    /// </summary>
    private void DrawHotkeys(PoseEditor editor)
    {
        var conflicts = Hotkeys.Conflicts(editor.HotkeyTable);
        if (conflicts.Count > 0)
            Ui.Banner("hotkey-conflicts", Severity.Warning, "These share a key, so only the first runs: " +
                string.Join("; ", conflicts.Select(pair => $"{Hotkeys.Name(pair.First)} and {Hotkeys.Name(pair.Second)}")));
        Ui.HintWrapped("Keys work with the Posing window in front, or with the game in front while an actor is picked (in GPose). The free camera's, the cutscene's, the guides' and the photo's work with the windows closed too.");
        Ui.HintWrapped("Undo and redo also work with the main window in front, whatever is picked. Over the camera panel, they act on the camera. With a light, a prop, the world or the effects picked, they act on the scene, unless the Posing window is in front.");
        if (Hotkeys.UsesPlainEscape(editor.HotkeyTable))
            Ui.HintWrapped("Escape also closes popups. With bones selected, it clears the selection and the window stays open.");
        if (!ImGui.BeginTable("hotkeys", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
            return;
        ImGui.TableSetupColumn("Action", ImGuiTableColumnFlags.WidthStretch);
        ImGui.TableSetupColumn("Ctrl");
        ImGui.TableSetupColumn("Shift");
        ImGui.TableSetupColumn("Alt");
        ImGui.TableSetupColumn("Key");
        ImGui.TableSetupColumn("Reset");
        ImGui.TableHeadersRow();
        var scale = Theme.Current.Metrics.Scale;
        var group = -1;
        foreach (var action in Hotkeys.Order)
        {
            if (HotkeyGroup(action) != group)
            {
                group = HotkeyGroup(action);
                ImGui.TableNextRow();
                ImGui.TableNextColumn();
                ImGui.AlignTextToFramePadding();
                using (Style.Override().Colour(ImGuiCol.Text, Theme.Current.Palette.Title))
                    ImGui.TextUnformatted(HotkeyGroups[group].Name);
                if (HotkeyGroups[group].Help is { } help)
                    Ui.HelpTip(help);
            }
            ImGui.PushID((int)action);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(Hotkeys.Name(action));
            var binding = editor.HotkeyOf(action);
            var next = binding;
            bool ctrl = binding.Ctrl, shift = binding.Shift, alt = binding.Alt;
            ImGui.TableNextColumn();
            if (Ui.Checkbox("##ctrl", ref ctrl))
                next = next with { Ctrl = ctrl };
            ImGui.TableNextColumn();
            if (Ui.Checkbox("##shift", ref shift))
                next = next with { Shift = shift };
            ImGui.TableNextColumn();
            if (Ui.Checkbox("##alt", ref alt))
                next = next with { Alt = alt };
            ImGui.TableNextColumn();
            var (bindable, names) = Hotkeys.IsFlight(action) ? (FlightBindableKeys, FlightBindableNames) : (BindableKeys, BindableNames);
            var index = binding.IsBound ? Array.IndexOf(bindable, (VirtualKey)binding.Key) + 1 : 0;
            ImGui.SetNextItemWidth(100 * scale);
            if (Ui.Combo("##key", ref index, names))
                next = index <= 0 ? HotkeyBinding.None : next with { Key = (int)bindable[index - 1] };
            ImGui.TableNextColumn();
            if (Ui.IconButton("default", FontAwesomeIcon.UndoAlt, $"Reset to default ({Hotkeys.Describe(Hotkeys.Defaults.GetValueOrDefault(action) ?? HotkeyBinding.None, PosingWindow.KeyName)})"))
                next = Hotkeys.Defaults.GetValueOrDefault(action) ?? HotkeyBinding.None;
            ImGui.SameLine();
            if (Ui.IconButton("unbind", FontAwesomeIcon.Times, "Clear key", binding.IsBound))
                next = HotkeyBinding.None;
            if (next != binding)
            {
                editor.SetHotkey(action, next);
                posing.HotkeysChanged();
            }
            ImGui.PopID();
        }
        ImGui.EndTable();
    }

    /// <summary>
    /// Brio's dot offsets editor (<c>UI/Windows/SettingsWindow.cs</c>, <c>DrawBoneOverlayOffsets</c>): the switch, a row per bone with its
    /// nudge in the bone's own axes and a delete button, and a row to add a bone by name or the primary bone.
    /// </summary>
    private void DrawDotOffsets(PoseEditor editor)
    {
        var use = editor.UseDotOffsets;
        if (Ui.Checkbox("Use dot offsets", ref use))
            editor.UseDotOffsets = use;
        string? remove = null;
        using (Ui.Disabled(!use))
        {
            if (editor.DotOffsetTable.Count == 0)
                Ui.Hint("No offsets yet. Add a bone below.");
            foreach (var (bone, offset) in editor.DotOffsetTable.OrderBy(pair => pair.Key, StringComparer.Ordinal).ToArray())
            {
                ImGui.PushID(bone);
                ImGui.SetNextItemWidth(MathF.Max(120, ImGui.GetContentRegionAvail().X - 220 * Theme.Current.Metrics.Scale));
                var value = offset;
                // Shown as it is dragged, saved once when let go.
                if (ImGui.DragFloat3("##offset", ref value, .0001f, -10f, 10f, "%.4f"))
                    editor.SetDotOffset(bone, value, persist: false);
                if (ImGui.IsItemDeactivatedAfterEdit())
                    editor.SetDotOffset(bone, value);
                ImGui.SameLine();
                ImGui.TextUnformatted(BoneNames.Readable(bone));
                Ui.Tooltip(bone);
                ImGui.SameLine();
                if (Ui.IconButton("remove", FontAwesomeIcon.Trash, "Remove offset", danger: true))
                    remove = bone;
                ImGui.PopID();
            }
            if (remove != null)
                editor.SetDotOffset(remove, null);
            ImGui.SetNextItemWidth(160 * Theme.Current.Metrics.Scale);
            ImGui.InputTextWithHint("##offset-bone", "Bone name, e.g. j_kubi", ref offsetBone, 64);
            ImGui.SameLine();
            if (Ui.IconButton("offset-add", FontAwesomeIcon.Plus, "Add offset for this bone",
                    offsetBone.Trim().Length > 0 && !editor.DotOffsetTable.ContainsKey(offsetBone.Trim())))
            {
                editor.SetDotOffset(offsetBone, Vector3.Zero);
                offsetBone = string.Empty;
            }
            ImGui.SameLine();
            var primary = editor.PrimaryBone;
            if (Ui.IconButton("offset-primary", FontAwesomeIcon.Crosshairs, primary != null ? $"Add offset for the active bone ({BoneNames.Readable(primary.Name)})" : "Select a bone first.",
                    primary != null && !editor.DotOffsetTable.ContainsKey(primary.Name)))
                editor.SetDotOffset(primary!.Name, Vector3.Zero);
        }
    }
}
