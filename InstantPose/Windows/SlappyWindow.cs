using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Slappy window: Slappy &amp; Grabby's GPose setup through its IPC (<see cref="SlappySetup"/>), in four tabs. Links: an add form and the
/// links, each with its options, Align and Nudge (<see cref="ISlappyAligner"/>). Actors: each adult actor's state, crouch, settings and one-off
/// actions. Playback: game animations on the linked actors, in step at one speed; Slappy leaves every link's timing to it meanwhile. Presets: Slappy's. The
/// options and settings are drawn from Slappy's own schemas. With a Slappy of IPC v1 only the pair form (<see cref="SlappyPairs"/>) shows, after
/// Instant Edit's; without Slappy, or outside GPose, a note. Only adults are offered (<see cref="AnimationPlayer.SlappyPairs"/>). Drawn only
/// while the main window is open; its open state is saved. Framework thread only.
/// </summary>
internal sealed unsafe class SlappyWindow : ToolWindow
{
    /// <summary>Whether the plugin has this window at all; off hides its buttons and <c>/ipose slappy</c>, and the code stays.</summary>
    public static readonly bool Available = false;

    private const string NobodyOffered = "No actor here can be linked. Only adults of a playable race other than Lalafell can.";

    private static readonly string[] Tabs = ["Links", "Actors", "Playback", "Presets"];

    // What a nudge moves and turns by.
    private static readonly string[] StepNames = ["1 cm, 1°", "5 cm, 5°", "10 cm, 15°"];
    private static readonly (float Metres, float Degrees)[] Steps = [(.01f, 1), (.05f, 5), (.1f, 15)];

    private readonly PosingWindow posing;
    private readonly Configuration config;
    private readonly Action save;
    private readonly EscapeGuard escape;
    private readonly AnimationControls animations = new("Link an actor first.", oneSpeed: true);
    private readonly Func<bool> stillOpen;
    private SlappyPairs? pairs;
    private PoseSession? pairsSession;
    private IReadOnlyList<SlappyActor> offered = [];
    private int tab;

    // The link whose options are open, which of its actors a nudge moves and by how much.
    private SlappyLink? open;
    private bool nudgeOther;
    private int step = 1;

    // The linked actor Playback plays on; null for all.
    private ActorId? target;
    private string presetName = string.Empty;
    private string? presetDeleting;

    public SlappyWindow(PosingWindow posing, Configuration config, Action save, ShortcutKeys keys)
        : base("Slappy###instantpose-slappy")
    {
        this.posing = posing;
        this.config = config;
        this.save = save;
        escape = new EscapeGuard(keys, () => posing.EscapeRanThisFrame);
        stillOpen = () => IsOpen && posing.MainOpen;
        Size = new Vector2(360, 640);
        SizeCondition = ImGuiCond.FirstUseEver;
        IsOpen = config.ShowSlappyWindow;
    }

    /// <summary>Drawn only while the main window is open, as the Animation window; the links stay either way.</summary>
    public override bool DrawConditions() => posing.MainOpen;

    public override void OnOpen() => Remember(true);

    public override void OnClose()
    {
        Remember(false);
        posing.Editor?.Session.SlappySetup.Close();
    }

    private void Remember(bool isOpen)
    {
        if (config.ShowSlappyWindow == isOpen)
            return;
        config.ShowSlappyWindow = isOpen;
        save();
    }

    protected override void DrawContent()
    {
        RespectCloseHotkey = escape.Respect(EscapeGuard.PopupFocused() || posing.EscapeStillToRun());
        posing.ShareKeyboard();
        if (posing.Editor is not { } editor)
        {
            Ui.EmptyState(FontAwesomeIcon.Link, "Loading…");
            return;
        }
        var session = editor.Session;
        switch (SlappyPairs.Stage(session.Slappy, session.GPose.IsGPosing))
        {
            case SlappyStage.Hidden:
                Ui.EmptyState(FontAwesomeIcon.Link, "Slappy & Grabby isn't installed", "Install and turn on Slappy & Grabby to link actors.");
                return;
            case SlappyStage.Greyed:
                Ui.HintWrapped(SlappyPairs.NoIpc);
                return;
            case SlappyStage.OutsideGPose:
                Ui.EmptyState(FontAwesomeIcon.Link, "Not in GPose", "Enter GPose to link actors.");
                return;
            case SlappyStage.Off:
                Ui.HintWrapped("Slappy & Grabby is switched off. Turn it on in its own window.");
                return;
        }
        offered = Offered(session);
        if (session.Slappy.Availability != SlappyAvailability.Setup)
        {
            DrawPairs(session);
            return;
        }
        var setup = session.SlappySetup;
        setup.Shown(stillOpen);
        Ui.TabStrip("slappy-tabs", Tabs, ref tab);
        ImGui.Spacing();
        if (session.SlappyGuard.Removed)
            AnimationControls.Warning("A link was removed: only adults can be linked.");
        if (setup.Problem is { } problem)
            AnimationControls.Warning(problem);
        if (setup.SceneNote is { } note)
            AnimationControls.Warning(note);
        else if (setup.Restoring)
            Ui.Muted("Restoring the scene's links");
        switch (tab)
        {
            case 0:
                DrawLinks(session, setup);
                break;
            case 1:
                DrawActors(setup);
                break;
            case 2:
                DrawPlayback(session, editor, setup);
                break;
            default:
                DrawPresets(setup);
                break;
        }
    }

    // ---- Links ----

    private void DrawLinks(PoseSession session, SlappySetup setup)
    {
        if (!session.Slappy.DpsOn)
        {
            AnimationControls.Warning("Its GPose DPS is off, so some links do nothing yet.");
            if (Ui.PrimaryButton("Turn on"))
                session.Slappy.TurnOn();
        }
        if (offered.Count == 0)
            Ui.HintWrapped(NobodyOffered);
        else
            DrawAdd(session, setup);
        ImGui.Spacing();
        var rows = setup.Rows(offered);
        Ui.SectionHeader("Links", rows.Count > 0 ? $"{rows.Count}" : null);
        if (rows.Count == 0)
        {
            Ui.Hint("No links yet.");
            return;
        }
        for (var i = 0; i < rows.Count; i++)
        {
            ImGui.PushID(i);
            DrawLink(session, setup, rows[i]);
            ImGui.PopID();
        }
        if (Ui.DangerButton("Clear all"))
            setup.Clear();
    }

    private void DrawAdd(PoseSession session, SlappySetup setup)
    {
        setup.Prefill(session.Picks.Picked, offered);
        var form = setup.Form(offered);
        var names = offered.Select(actor => actor.Name).ToArray();
        var doer = form.Doer is { } from ? IndexOf(offered, from.Id) : -1;
        if (Ui.LabeledCombo("Doer", "##slappy-doer", ref doer, names) && doer >= 0)
            setup.PickDoer(offered[doer].Id);
        var other = form.Other is { } to ? IndexOf(offered, to.Id) : -1;
        if (Ui.LabeledCombo("Partner", "##slappy-other", ref other, names) && other >= 0)
            setup.PickOther(offered[other].Id);
        var action = form.Action;
        if (Ui.LabeledCombo("Action", "##slappy-action", ref action, form.Actions) && action >= 0)
            setup.PickAction(action);
        if (form.Kinds.Length > 0)
        {
            var kind = form.Kind;
            if (Ui.LabeledCombo("Kind", "##slappy-kind", ref kind, form.Kinds) && kind >= 0)
                setup.PickKind(kind);
        }
        if (Ui.PrimaryButton("Add link", enabled: form.AddBlocked == null))
        {
            session.SlappyGuard.Forget();
            setup.Add(form);
        }
    }

    /// <summary>A link's row: remove, the actors (a click opens its options), the action; open, its align, nudge and options.</summary>
    private void DrawLink(PoseSession session, SlappySetup setup, SlappyLinkRow row)
    {
        if (Ui.IconButton("remove", FontAwesomeIcon.Times, "Remove this link"))
        {
            setup.Remove(row.Link);
            return;
        }
        ImGui.SameLine();
        var isOpen = open is { } at && at.Same(row.Link);
        ImGui.AlignTextToFramePadding();
        if (ImGui.Selectable($"{row.Actors}##open", isOpen))
            open = isOpen ? null : row.Link;
        ImGui.Indent();
        Ui.Muted(row.Action);
        if (isOpen)
        {
            // An align under way keeps its Cancel, whatever Slappy can read this frame.
            var alignable = setup.Alignable(row.Link) || session.SlappyAligner.Busy;
            if (alignable)
                DrawAlign(setup, session.SlappyAligner, row.Link);
            var fields = setup.OptionFields(row.Link);
            var values = setup.Options(row.Link);
            if (fields.Count > 0 && values.Count > 0)
                DrawGroups(fields, values, json => setup.SetOptions(row.Link, json));
            else if (!alignable)
                Ui.Hint("This link has no options.");
        }
        ImGui.Unindent();
    }

    private void DrawAlign(SlappySetup setup, ISlappyAligner aligner, SlappyLink link)
    {
        if (aligner.Busy)
        {
            if (Ui.IconTextButton(FontAwesomeIcon.Times, "Cancel", "Stop lining the actors up."))
                aligner.Cancel();
        }
        else if (Ui.IconTextButton(FontAwesomeIcon.Magnet, "Align", "Move the doer so the link's ends meet, or the partner if the doer can't move."))
            setup.Align(aligner, link);
        if (setup.AlignStatus(aligner, link) is { } status)
            Ui.HintWrapped(status);

        var who = nudgeOther ? 1 : 0;
        if (Ui.LabeledCombo("Nudge", "##nudge-who", ref who, ["Doer", "Partner"]))
            nudgeOther = who == 1;
        Ui.LabeledCombo("Step", "##nudge-step", ref step, StepNames);
        var (metres, degrees) = Steps[Math.Clamp(step, 0, Steps.Length - 1)];
        void Button(string id, FontAwesomeIcon icon, string tip, Vector3 move, float turn = 0)
        {
            if (Ui.IconButton(id, icon, tip))
                setup.Nudge(aligner, link, nudgeOther, move * metres, turn * degrees * MathF.PI / 180);
        }
        // In the actor's own frame: x to its left, z the way it faces.
        Button("nudge-left", FontAwesomeIcon.ArrowLeft, "To its left", Vector3.UnitX);
        ImGui.SameLine();
        Button("nudge-right", FontAwesomeIcon.ArrowRight, "To its right", -Vector3.UnitX);
        ImGui.SameLine();
        Button("nudge-forward", FontAwesomeIcon.ArrowUp, "Forward", Vector3.UnitZ);
        ImGui.SameLine();
        Button("nudge-back", FontAwesomeIcon.ArrowDown, "Back", -Vector3.UnitZ);
        ImGui.SameLine();
        Button("nudge-up", FontAwesomeIcon.AngleDoubleUp, "Up", Vector3.UnitY);
        ImGui.SameLine();
        Button("nudge-down", FontAwesomeIcon.AngleDoubleDown, "Down", -Vector3.UnitY);
        ImGui.SameLine();
        Button("nudge-turn-left", FontAwesomeIcon.Undo, "Turn left", Vector3.Zero, 1);
        ImGui.SameLine();
        Button("nudge-turn-right", FontAwesomeIcon.Redo, "Turn right", Vector3.Zero, -1);
    }

    /// <summary>The settings a schema describes, under a closed heading each when they are in several groups.</summary>
    private static void DrawGroups(IReadOnlyList<SlappyField> fields, IReadOnlyDictionary<string, JsonElement> values, Action<string> set)
    {
        var groups = fields.GroupBy(field => field.Group).ToList();
        foreach (var group in groups)
        {
            if (groups.Count > 1 && group.Key.Length > 0 && !ImGui.CollapsingHeader($"{group.Key}##group"))
                continue;
            DrawFields(group, values, set);
        }
    }

    /// <summary>The settings, each changed alone: its label on its own line, as Slappy's are longer than the label column, over a control as wide as the window.</summary>
    private static void DrawFields(IEnumerable<SlappyField> fields, IReadOnlyDictionary<string, JsonElement> values, Action<string> set)
    {
        foreach (var field in fields)
        {
            var value = SlappyFields.Value(field, values);
            ImGui.PushID(field.Key);
            switch (field.Type)
            {
                case SlappyFieldType.Bool:
                    var on = value != 0;
                    if (DrawCheckbox(field.Label, ref on))
                        set(SlappyFields.Change(field, on ? 1 : 0, values));
                    break;
                case SlappyFieldType.Choice:
                    var place = SlappyFields.Place(field, value);
                    Wrapped(field.Label);
                    ImGui.SetNextItemWidth(-1);
                    if (Ui.Combo("##value", ref place, field.Choices) && place >= 0)
                        set(SlappyFields.Change(field, place, values));
                    break;
                default:
                    Wrapped(field.Label);
                    ImGui.SetNextItemWidth(-1);
                    if (Ui.Slider("##value", ref value, field.Min, field.Max, field.Format))
                        set(SlappyFields.Change(field, SlappyFields.Snap(field, value), values));
                    break;
            }
            ImGui.PopID();
        }
    }

    /// <summary>A checkbox whose label wraps beside it, a click on it counting too.</summary>
    private static bool DrawCheckbox(string label, ref bool on)
    {
        var changed = Ui.Checkbox("##value", ref on);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        Wrapped(label);
        if (!ImGui.IsItemClicked())
            return changed;
        on = !on;
        return true;
    }

    private static void Wrapped(string text)
    {
        ImGui.PushTextWrapPos(0);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
    }

    // ---- Actors ----

    private void DrawActors(SlappySetup setup)
    {
        if (offered.Count == 0)
        {
            Ui.HintWrapped(NobodyOffered);
            return;
        }
        if (Ui.IconTextButton(FontAwesomeIcon.Users, "Group climax", "Every linked actor climaxes together."))
            setup.GroupClimax();
        ImGui.Spacing();
        foreach (var actor in offered)
        {
            if (!ImGui.CollapsingHeader($"{actor.Name}###slappy-actor-{actor.Index}"))
                continue;
            ImGui.PushID(actor.Index);
            DrawActor(setup, actor.Index);
            ImGui.PopID();
            ImGui.Spacing();
        }
    }

    private static void DrawActor(SlappySetup setup, int index)
    {
        var state = setup.State(index);
        if (!state.Offered)
        {
            Ui.HintWrapped("Slappy & Grabby can't use this actor yet.");
            return;
        }
        Ui.HintWrapped(state.Summary);
        if (state.CanCrouch)
        {
            var crouch = state.Crouch;
            Ui.Label("Crouch", "0 stands, 1 squats and 2 sits right down.");
            ImGui.SetNextItemWidth(-1);
            if (Ui.Slider("##crouch", ref crouch, 0, SlappyActorState.MostCrouch))
                setup.SetCrouch(index, crouch);
        }
        if (ImGui.Button("Climax"))
            setup.Climax(index);
        ImGui.SameLine();
        if (ImGui.Button("Push out"))
            setup.PushOut(index);
        ImGui.SameLine();
        if (ImGui.Button("Clean up"))
            setup.CleanUp(index);
        var values = setup.ActorSettings(index);
        if (values.Count > 0)
            DrawGroups(setup.ActorFields, values, json => setup.SetActorSettings(index, json));
    }

    // ---- Playback ----

    /// <summary>The linked actors, all or one, and what they play; a GPose Together member's actor is left to its member.</summary>
    private void DrawPlayback(PoseSession session, PoseEditor editor, SlappySetup setup)
    {
        var linked = new List<ActorPose>();
        foreach (var index in setup.Linked)
            if (session.Tracker.Find(index) is { } actor && !editor.Theirs(index))
                linked.Add(actor);
        if (linked.Count == 0)
        {
            Ui.HintWrapped("Link actors first, then play an animation on them here.");
            return;
        }
        var place = linked.FindIndex(actor => new ActorId(actor.ObjectIndex, actor.Address) == target) + 1;
        if (place == 0)
            target = null;
        if (Ui.LabeledCombo("Play on", "##slappy-play-on", ref place, ["All linked actors", .. linked.Select(session.ShownName)]))
            target = place <= 0 ? null : new ActorId(linked[place - 1].ObjectIndex, linked[place - 1].Address);
        foreach (var actor in linked)
        {
            if (session.Animations.Status(actor) == null && session.Animations.Refusal(actor) == null)
                continue;
            ImGui.TextUnformatted(session.ShownName(actor));
            ImGui.Indent();
            AnimationControls.DrawStatus(session.Animations, actor);
            ImGui.Unindent();
        }
        ImGui.Spacing();
        // Always all of them, whoever the next animation is for: one speed, restarted together.
        animations.DrawTransport(session.Animations, linked);
        ImGui.Spacing();
        animations.DrawPicker(session, place <= 0 ? linked : [linked[place - 1]], 0);
    }

    // ---- Presets ----

    private void DrawPresets(SlappySetup setup)
    {
        Ui.HintWrapped("Slappy & Grabby's own presets. Loading one finds the actors by name. " +
                       "They keep the DPS links only, not carries, hand holds, leashes or balloons.");
        var enter = ImGui.InputTextWithHint("##slappy-preset-name", "Preset name", ref presetName, 64, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine();
        if ((Ui.PrimaryButton("Save", enabled: presetName.Trim().Length > 0) || enter && presetName.Trim().Length > 0) && setup.SavePreset(presetName))
            presetName = string.Empty;
        ImGui.Spacing();
        var presets = setup.Presets;
        if (presets.Count == 0)
        {
            Ui.Hint("No presets yet.");
            return;
        }
        var delete = false;
        for (var i = 0; i < presets.Count; i++)
        {
            ImGui.PushID(i);
            if (Ui.IconButton("load", FontAwesomeIcon.FolderOpen, "Load this preset"))
                setup.LoadPreset(presets[i]);
            ImGui.SameLine();
            if (Ui.IconButton("delete", FontAwesomeIcon.Trash, "Delete this preset", danger: true))
                (presetDeleting, delete) = (presets[i], true);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(presets[i]);
            ImGui.PopID();
        }
        // Outside the rows' ids, as the popup is drawn.
        if (delete)
            ImGui.OpenPopup("delete-slappy-preset");
        if (presetDeleting is { } doomed && UiHelpers.ConfirmPopup("delete-slappy-preset", $"Delete the preset {doomed}?", "Delete", posing.CloseOnEscape))
        {
            setup.DeletePreset(doomed);
            presetDeleting = null;
        }
    }

    // ---- IPC v1 ----

    /// <summary>The pair form for a Slappy with the pair calls alone.</summary>
    private void DrawPairs(PoseSession session)
    {
        if (pairs == null || pairsSession != session)
        {
            pairsSession = session;
            pairs = new SlappyPairs(session.Slappy, () => session.GPose.IsGPosing, () => offered,
                index => session.Tracker.Find(index) is { } actor ? session.ShownName(actor) : null);
        }
        pairs.Prefill(session.Picks.Picked, offered);
        var view = pairs.View();
        if (view.Stage != SlappyStage.Form)
            return;
        Ui.HintWrapped("Update Slappy & Grabby for every action, options and per-actor settings.");
        if (view.DpsOff)
        {
            AnimationControls.Warning("Its GPose DPS is off, so pairs do nothing yet.");
            if (Ui.PrimaryButton("Turn on"))
                pairs.TurnOn();
        }
        if (session.SlappyGuard.Removed)
            AnimationControls.Warning("A pair was removed: only adults can be paired.");
        if (view.Actors.Count == 0)
        {
            Ui.HintWrapped("No actor here can pair. Only adults of a playable race other than Lalafell can.");
            return;
        }
        var names = view.Actors.Select(actor => actor.Name).ToArray();
        var giver = view.Giver is { } from ? IndexOf(view.Actors, from.Id) : -1;
        if (Ui.LabeledCombo("Giver", "##slappy-giver", ref giver, names) && giver >= 0)
            pairs.PickGiver(view.Actors[giver].Id);
        var receiver = view.Receiver is { } to ? IndexOf(view.Actors, to.Id) : -1;
        if (Ui.LabeledCombo("Receiver", "##slappy-receiver", ref receiver, names) && receiver >= 0)
            pairs.PickReceiver(view.Actors[receiver].Id);
        var spot = view.Spot;
        if (Ui.LabeledCombo("Spot", "##slappy-spot", ref spot, SlappyPairs.Spots))
            pairs.PickSpot(spot);
        if (Ui.PrimaryButton("Add pair", enabled: view.AddBlocked == null))
        {
            session.SlappyGuard.Forget();
            pairs.Add(view);
        }
        if (view.AddBlocked is { } blocked && blocked != SlappyPairs.PickBoth)
            Ui.HintWrapped(blocked);
        if (view.Refused is { } refused)
            AnimationControls.Warning(refused);
        if (view.Rows.Count == 0)
        {
            Ui.Hint("No pairs yet.");
            return;
        }
        for (var i = 0; i < view.Rows.Count; i++)
        {
            var row = view.Rows[i];
            ImGui.PushID(i);
            if (Ui.IconButton("remove", FontAwesomeIcon.Times, "Remove this pair"))
                pairs.Remove(row.Pair);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted($"{row.Giver} → {row.Target}");
            ImGui.PopID();
        }
        if (Ui.DangerButton("Clear all"))
            pairs.Clear();
    }

    // ---- Helpers ----

    /// <summary>The tracked actors Slappy &amp; Grabby links, by the names the lists show.</summary>
    private static List<SlappyActor> Offered(PoseSession session)
    {
        var found = new List<SlappyActor>();
        foreach (var actor in session.Tracker.Actors)
            if (actor.ObjectIndex >= AnimationRules.FirstGPoseIndex && AnimationPlayer.SlappyPairs(session.Tracker.Validate(actor)))
                found.Add(new SlappyActor(new ActorId(actor.ObjectIndex, actor.Address), session.ShownName(actor)));
        return found;
    }

    private static int IndexOf(IReadOnlyList<SlappyActor> actors, ActorId id)
    {
        for (var i = 0; i < actors.Count; i++)
            if (actors[i].Id == id)
                return i;
        return -1;
    }
}
