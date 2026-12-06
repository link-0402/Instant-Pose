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
/// Instant Pose's settings, opened by Dalamud's settings button (<c>UiBuilder.OpenConfigUi</c>) and the posing window's cog: the hotkeys,
/// the free camera, the camera undo size, the reopen button, the dot offsets, the GPose target, the other plugins and the autosave. It reads
/// the posing core's parts from the posing window, which holds them while the core runs.
/// </summary>
internal sealed class SettingsWindow : ToolWindow
{
    private readonly PosingWindow posing;

    // Whether Copy support info was clicked, for its note.
    private bool supportCopied;
    // The autosave sliders' values while dragged, set when let go.
    private int? heldSeconds;
    private int? heldKeep;
    // The camera undo size while dragged, set when let go.
    private int? heldUndoSize;
    // The dot offset's bone being typed.
    private string offsetBone = string.Empty;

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
            Ui.EmptyState(FontAwesomeIcon.Cog, "Starting", "The posing core starts two frames after the plugin loads.");
            return;
        }
        DrawSettings(editor);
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
    /// it (Brio's movement default) and Brio's flip of the keys past 90 degrees of roll. Its keys are in the hotkey table above.
    /// </summary>
    private static void DrawFreeCamera(FreeCameraKeys freeKeys)
    {
        var speed = freeKeys.Speed;
        Ui.Label("Speed", "A new free camera's speed, metres a second. Shift goes faster, Ctrl slower, the wheel over the game changes it while flying.");
        ImGui.SetNextItemWidth(160 * Theme.Current.Metrics.Scale);
        // Saved once when let go.
        ImGui.SliderFloat("##free-speed", ref speed, FreeCameraMotion.MinSpeed, FreeCameraMotion.MaxSpeed, "%.2f m/s", ImGuiSliderFlags.Logarithmic | ImGuiSliderFlags.AlwaysClamp);
        if (ImGui.IsItemDeactivatedAfterEdit())
            freeKeys.Speed = speed;
        var moves = freeKeys.Moves;
        if (ImGui.Checkbox("A new free camera moves with its keys", ref moves))
            freeKeys.Moves = moves;
        Ui.Tooltip("Off, its keys stay the game's until you turn movement on in the Camera tab; the mouse still turns it.");
        var flip = freeKeys.Flip;
        if (ImGui.Checkbox("Flip the keys past 90 degrees of roll", ref flip))
            freeKeys.Flip = flip;
        Ui.Tooltip("With the picture rolled more than a quarter turn either way, left and right, up and down, and the mouse's turn swap, so they move the picture as it shows (Brio's setting).");
    }

    private void DrawSettings(PoseEditor editor)
    {
        if (posing.SettingsHeld?.Invoke() == true)
            Ui.Banner("settings-held", Severity.Warning, "A Bridge test is running: settings changes aren't saved until it ends, and are then put back.");
        Ui.SectionHeader("Hotkeys", "While the posing window has the keyboard");
        DrawHotkeys(editor);
        ImGui.Spacing();
        if (posing.FreeKeys is { } freeKeys)
        {
            Ui.SectionHeader("Free camera", "Its keys are held while it flies, with the game or this window in front");
            DrawFreeCamera(freeKeys);
            ImGui.Spacing();
        }
        // Brio's undo history size (UI/Windows/SettingsWindow.cs, lines 918 to 921), here the camera's own, apart from the pose's.
        Ui.SectionHeader("Camera undo", "Each camera's own changes, apart from the pose's undo");
        var undoSize = heldUndoSize ?? editor.CameraUndoSize;
        Ui.Label("Steps kept", "The undo steps kept per camera; the oldest go first. 0 keeps none. The keys are Camera: undo and redo above, unbound by default.");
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
        if (posing.Reopen is { } reopen)
        {
            // Ktisis's OpenTrayOnWorkspaceClose (Interface/Windows/ToolbarWindow.cs, lines 229 to 230).
            Ui.SectionHeader("Reopen button", "A small button over the game while this window is closed in GPose");
            var shown = reopen.Enabled;
            if (ImGui.Checkbox("Show the reopen button", ref shown))
                reopen.Enabled = shown;
            Ui.Tooltip("While you're in GPose with this window closed, a small button over the game opens it again. Click it to open the window; drag it to move it, and it stays where you leave it.");
            ImGui.Spacing();
        }
        Ui.SectionHeader("Dot offsets", "Where a bone's dot and gizmo show; the bone doesn't move");
        DrawDotOffsets(editor);
        if (posing.Roster is { } roster)
        {
            ImGui.Spacing();
            Ui.SectionHeader("GPose target", "The game's GPose target and the actor you pose");
            var pickSets = roster.PickSetsTarget;
            if (ImGui.Checkbox("Picking an actor sets the GPose target", ref pickSets))
                roster.PickSetsTarget = pickSets;
            Ui.Tooltip("Picking the actor to pose, in the actor picker or on the Actors tab, makes it the GPose target too. A new actor never becomes the target by itself.");
            var targetPicks = roster.TargetPicks;
            if (ImGui.Checkbox("The GPose target picks the actor", ref targetPicks))
                roster.TargetPicks = targetPicks;
            Ui.Tooltip("Targeting an actor in GPose makes it the actor you pose.");
            var hideNames = roster.HidePlayerNames;
            if (ImGui.Checkbox("Hide player names", ref hideNames))
                roster.HidePlayerNames = hideNames;
            Ui.Tooltip("Player characters show as Actor 1, Actor 2... (your own copy is Actor 1) in every list and actor picker here and in the game's GPose " +
                       "target window; players around you show as Player and their object number. NPCs keep their names. A name given on the Actors tab shows " +
                       "with this on or off.");
        }
        if (posing.Ipc != null || posing.OtherPlugins != null)
        {
            ImGui.Spacing();
            Ui.SectionHeader("Other plugins", "What other plugins may do through Instant Pose, and what Instant Pose may do in them");
            if (posing.Ipc is { } ipc)
            {
                var allowed = ipc.Allowed;
                if (ImGui.Checkbox("Allow other plugins to pose (IPC)", ref allowed))
                    ipc.Allowed = allowed;
                Ui.Tooltip("Other plugins may read, load and reset the pose and the model transform of GPose actors (201 on), each change one undo step. Off, Instant Pose's IPC is unregistered.");
            }
            if (posing.OtherPlugins is { } plugins)
            {
                DrawIntegrations(plugins);
                if (Ui.IconTextButton(FontAwesomeIcon.Clipboard, "Copy support info",
                        "Copies plain text for a bug report: the versions, the hooks, these plugins' status and switches, and the settings. " +
                        "No file paths, names or log lines."))
                {
                    ImGui.SetClipboardText(plugins.SupportText());
                    supportCopied = true;
                }
                if (supportCopied)
                    Ui.Hint("Copied to the clipboard.");
            }
        }
        if (posing.AutoSaver is { } autoSaver)
        {
            ImGui.Spacing();
            Ui.SectionHeader("Autosave", "Each edited actor's pose, saved now and then in GPose");
            DrawAutoSave(autoSaver);
        }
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
            if (ImGui.Checkbox($"Allow {ActorLinks.Name(plugin)}##allow-{plugin}", ref allowed))
                plugins.SetAllowed(plugin, allowed);
            Ui.Tooltip(plugin switch
            {
                LinkPlugin.Penumbra => "Instant Pose may give its spawns a Penumbra collection and put an MCDF file's temporary collection on them. Off, those are refused; " +
                                       "what it set already is still put back when the spawn goes.",
                LinkPlugin.Glamourer => "Instant Pose may copy and apply Glamourer states and designs, and send the plugins route's toggles. Off, those are refused; " +
                                        "what it changed is still put back when the spawn goes or GPose ends.",
                _ => "Instant Pose may put Customize+ profiles on actors as temporary ones. Off, those are refused; what it put on is still removed when the spawn goes or GPose ends.",
            });
            Ui.HintWrapped(plugins.Status(plugin).Text);
        }
    }

    /// <summary>Brio's autosave settings (<c>UI/Windows/SettingsWindow.cs</c>, its autosave part): on or off, how often, how many kept; and a save now.</summary>
    private void DrawAutoSave(PoseAutoSaver autoSaver)
    {
        var enabled = autoSaver.Enabled;
        if (ImGui.Checkbox("Save the poses now and then", ref enabled))
            autoSaver.Enabled = enabled;
        Ui.Tooltip("Only actors whose pose changed since their last autosave are saved.");
        var scale = Theme.Current.Metrics.Scale;
        using (Ui.Disabled(!enabled))
        {
            // Held here while dragged, set (and saved) once when let go: an autosave meanwhile runs and prunes by the saved values.
            var seconds = heldSeconds ?? autoSaver.Seconds;
            Ui.Label("Every", "Seconds between autosaves.");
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
        Ui.Label("Keep", "The newest autosaves kept; older ones are deleted.");
        ImGui.SetNextItemWidth(160 * scale);
        if (ImGui.SliderInt("##autosave-keep", ref keep, PoseAutoSaves.MinKeep, 200))
            heldKeep = keep;
        if (ImGui.IsItemDeactivated())
        {
            if (heldKeep is { } kept)
                autoSaver.SetKeep(kept);
            heldKeep = null;
        }
        if (Ui.IconTextButton(FontAwesomeIcon.Save, "Save now", "Saves every edited actor's pose now, as an autosave, with the whole scene beside them.", enabled: !autoSaver.Busy))
            autoSaver.SaveNow();
        Ui.HintWrapped(autoSaver.Message ?? $"In {autoSaver.Root}, each with the whole scene (none while a scene loads); the pose and scene libraries show them.");
    }

    /// <summary>
    /// Brio's keybind editor (<c>Services/Input/KeybindEditor.cs</c>): per action, Ctrl, Shift and Alt boxes, the key, and back to the
    /// default; here also a button that unbinds it, and a warning for keys two actions share.
    /// </summary>
    private void DrawHotkeys(PoseEditor editor)
    {
        var conflicts = Hotkeys.Conflicts(editor.HotkeyTable);
        if (conflicts.Count > 0)
            Ui.Banner("hotkey-conflicts", Severity.Warning, "Shared keys, only the first runs: " +
                string.Join("; ", conflicts.Select(pair => $"{Hotkeys.Name(pair.First)} and {Hotkeys.Name(pair.Second)}")));
        if (Hotkeys.UsesPlainEscape(editor.HotkeyTable))
            Ui.HintWrapped("Escape also closes popups; with bones selected it clears them and the window stays open.");
        Ui.HintWrapped("The free camera's keys count while held with at least their boxes ticked, while it flies with the game or this window in front; Escape with the game in front leaves it.");
        Ui.HintWrapped("The cutscene's keys work with the game or this window in front, also while the windows are hidden for a cutscene.");
        if (!ImGui.BeginTable("hotkeys", 4, ImGuiTableFlags.RowBg | ImGuiTableFlags.SizingFixedFit))
            return;
        var scale = Theme.Current.Metrics.Scale;
        foreach (var action in Hotkeys.Order)
        {
            ImGui.PushID((int)action);
            ImGui.TableNextRow();
            ImGui.TableNextColumn();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(Hotkeys.Name(action));
            var binding = editor.HotkeyOf(action);
            var next = binding;
            ImGui.TableNextColumn();
            bool ctrl = binding.Ctrl, shift = binding.Shift, alt = binding.Alt;
            if (ImGui.Checkbox("##ctrl", ref ctrl))
                next = next with { Ctrl = ctrl };
            Ui.Tooltip("Ctrl");
            ImGui.SameLine();
            if (ImGui.Checkbox("##shift", ref shift))
                next = next with { Shift = shift };
            Ui.Tooltip("Shift");
            ImGui.SameLine();
            if (ImGui.Checkbox("##alt", ref alt))
                next = next with { Alt = alt };
            Ui.Tooltip("Alt");
            ImGui.TableNextColumn();
            var (bindable, names) = Hotkeys.IsFlight(action) ? (FlightBindableKeys, FlightBindableNames) : (BindableKeys, BindableNames);
            var index = binding.IsBound ? Array.IndexOf(bindable, (VirtualKey)binding.Key) + 1 : 0;
            ImGui.SetNextItemWidth(110 * scale);
            if (Ui.Combo("##key", ref index, names))
                next = index <= 0 ? HotkeyBinding.None : next with { Key = (int)bindable[index - 1] };
            ImGui.TableNextColumn();
            if (Ui.IconButton("default", FontAwesomeIcon.Undo, $"Back to the default ({Hotkeys.Describe(Hotkeys.Defaults.GetValueOrDefault(action) ?? HotkeyBinding.None, PosingWindow.KeyName)})"))
                next = Hotkeys.Defaults.GetValueOrDefault(action) ?? HotkeyBinding.None;
            ImGui.SameLine();
            if (Ui.IconButton("unbind", FontAwesomeIcon.Times, "No key", binding.IsBound))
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
        if (ImGui.Checkbox("Use dot offsets", ref use))
            editor.UseDotOffsets = use;
        string? remove = null;
        using (Ui.Disabled(!use))
        {
            if (editor.DotOffsetTable.Count == 0)
                Ui.Hint("No offsets. Add one below.");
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
                if (Ui.IconButton("remove", FontAwesomeIcon.Trash, $"Remove {bone}'s offset", danger: true))
                    remove = bone;
                ImGui.PopID();
            }
            if (remove != null)
                editor.SetDotOffset(remove, null);
            ImGui.SetNextItemWidth(160 * Theme.Current.Metrics.Scale);
            ImGui.InputTextWithHint("##offset-bone", "Bone name (j_kubi...)", ref offsetBone, 64);
            ImGui.SameLine();
            if (Ui.IconButton("offset-add", FontAwesomeIcon.Plus, "Add an offset for this bone",
                    offsetBone.Trim().Length > 0 && !editor.DotOffsetTable.ContainsKey(offsetBone.Trim())))
            {
                editor.SetDotOffset(offsetBone, Vector3.Zero);
                offsetBone = string.Empty;
            }
            ImGui.SameLine();
            var primary = editor.PrimaryBone;
            if (Ui.IconButton("offset-primary", FontAwesomeIcon.Crosshairs, primary != null ? $"Add an offset for {primary.Name}" : "Select a bone first",
                    primary != null && !editor.DotOffsetTable.ContainsKey(primary.Name)))
                editor.SetDotOffset(primary!.Name, Vector3.Zero);
        }
    }
}
