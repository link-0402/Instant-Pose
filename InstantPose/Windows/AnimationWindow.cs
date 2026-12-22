using System.Collections.Immutable;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using Dalamud.Plugin.Services;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// The Animation window: game animations played on the ticked GPose actors (<see cref="AnimationPlayer"/>), with Pause, Stop, Restart
/// together and a speed, and the Slappy &amp; Grabby pair form (<see cref="SlappyPairs"/>). The list is the game's, read once on a task
/// (<see cref="PoseSession.AnimationList"/>, shared with GPose Together), after Instant Edit's <c>Ui/Timeline/AnimationPicker.cs</c>. The ticks
/// start from the main window's picked actors each time the window opens. A GPose Together member's actor (a stand-in, their spawn) can't be
/// ticked: its member plays it. Its open state is saved. Framework thread only.
/// </summary>
internal sealed unsafe class AnimationWindow : ToolWindow
{
    private const string NoTicks = "Tick an actor first.";

    private static readonly AnimationLibraryGroup[] AllGroups = Enum.GetValues<AnimationLibraryGroup>();

    private readonly PosingWindow posing;
    private readonly Configuration config;
    private readonly Action save;
    private readonly EscapeGuard escape;
    private readonly List<ActorId> ticked = [];
    private bool seed = true;
    private ImmutableArray<AnimationLibraryItem> library = [];
    private AnimationLibraryGroup[] groups = [];
    private string search = string.Empty;
    private AnimationLibraryGroup group = AnimationLibraryGroup.Emotes;
    private (ImmutableArray<AnimationLibraryItem> Library, AnimationLibraryGroup Group, string Search, AnimationLibraryItem[] Rows)? rows;
    private string? playProblem;
    private float speed = 100;
    private SlappyPairs? slappy;
    private PoseSession? slappySession;
    private IReadOnlyList<SlappyActor> offered = [];

    /// <summary>Last frame's height of what follows the animation list, which the list leaves room for.</summary>
    private float belowListHeight;

    public AnimationWindow(PosingWindow posing, Configuration config, Action save, IDataManager data, ShortcutKeys keys)
        : base("Animation###instantpose-animation")
    {
        this.posing = posing;
        this.config = config;
        this.save = save;
        escape = new EscapeGuard(keys, () => posing.EscapeRanThisFrame);
        Size = new Vector2(340, 640);
        SizeCondition = ImGuiCond.FirstUseEver;
        IsOpen = config.ShowAnimationWindow;
    }

    /// <summary>Drawn only while the main window is open, as the Posing window; what plays goes on either way.</summary>
    public override bool DrawConditions() => posing.MainOpen;

    public override void OnOpen()
    {
        seed = true;
        Remember(true);
    }

    public override void OnClose() => Remember(false);

    private void Remember(bool open)
    {
        if (config.ShowAnimationWindow == open)
            return;
        config.ShowAnimationWindow = open;
        save();
    }

    protected override void DrawContent()
    {
        RespectCloseHotkey = escape.Respect(EscapeGuard.PopupFocused() || posing.EscapeStillToRun());
        posing.ShareKeyboard();
        if (posing.Editor is not { } editor)
        {
            Ui.EmptyState(FontAwesomeIcon.Film, "Loading…");
            return;
        }
        var session = editor.Session;
        var actors = session.Tracker.Actors;
        // A member's actor is theirs to play: never ticked.
        ticked.RemoveAll(id => session.Tracker.Find(id.ObjectIndex)?.Address != id.Address || editor.Theirs(id.ObjectIndex));
        if (seed && actors.Count > 0)
        {
            seed = false;
            ticked.Clear();
            ticked.AddRange(session.Picks.Picked.Where(id => session.Tracker.Find(id.ObjectIndex)?.Address == id.Address && !editor.Theirs(id.ObjectIndex)));
        }
        var targets = actors.Where(actor => ticked.Contains(new ActorId(actor.ObjectIndex, actor.Address))).ToList();
        DrawActors(session, editor, actors);
        ImGui.Spacing();
        DrawTransport(session.Animations, targets);
        ImGui.Spacing();
        DrawPicker(session, targets);
        var belowList = ImGui.GetCursorPosY();
        ImGui.Spacing();
        DrawSlappy(session, actors);
        belowListHeight = ImGui.GetCursorPosY() - belowList;
    }

    /// <summary>The checklist of tracked actors, each with what it plays and why its last play was refused; a member's actor greyed, with who plays it.</summary>
    private void DrawActors(PoseSession session, PoseEditor editor, IReadOnlyList<ActorPose> actors)
    {
        Ui.SectionHeader("Actors");
        if (!session.GPose.IsGPosing)
        {
            Ui.HintWrapped(AnimationRules.NotInGPose);
            return;
        }
        if (actors.Count == 0)
        {
            Ui.HintWrapped("No actors in the scene.");
            return;
        }
        List<ActorRow>? rows = null;
        foreach (var actor in actors)
        {
            var id = new ActorId(actor.ObjectIndex, actor.Address);
            ImGui.PushID(actor.ObjectIndex);
            var theirs = editor.Theirs(actor.ObjectIndex);
            var on = ticked.Contains(id);
            using (Ui.Disabled(theirs))
                if (Ui.Checkbox($"{session.ShownName(actor)}##tick", ref on) && !theirs)
                {
                    if (on)
                        ticked.Add(id);
                    else
                        ticked.Remove(id);
                }
            ImGui.Indent();
            if (theirs)
            {
                rows ??= posing.Roster?.Rows();
                var row = rows?.FirstOrDefault(each => each.Index == actor.ObjectIndex);
                Ui.Muted(AnimationRules.PlayedBy(row?.Member != null ? row.Shown : row?.Creator));
            }
            if (session.Animations.Status(actor) is { } status)
                Ui.Muted(status.Waiting ? $"{status.Name}, waiting for the actor to be drawn" : status.Paused ? $"{status.Name}, paused" : status.Name);
            if (session.Animations.Refusal(actor) is { } refusal)
                Warning(refusal);
            ImGui.Unindent();
            ImGui.PopID();
        }
    }

    /// <summary>Pause or Resume, Stop and Restart together for the ticked actors that play, and their speed.</summary>
    private void DrawTransport(AnimationPlayer player, List<ActorPose> targets)
    {
        var playing = targets.Where(actor => player.Status(actor) != null).ToList();
        var any = playing.Count > 0;
        var paused = any && playing.All(actor => player.Status(actor)!.Value.Paused);
        if (Ui.IconTextButton(paused ? FontAwesomeIcon.Play : FontAwesomeIcon.Pause, paused ? "Resume" : "Pause", null, 0, any))
            foreach (var actor in playing)
                player.SetPaused(actor, !paused);
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.Stop, "Stop", "Stop and restore the ticked actors' own animation.", 0, any))
            foreach (var actor in playing)
                player.Stop(actor);
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.Redo, "Restart together", "Play the ticked actors' animations again from the start, in step.", 0, any))
            player.Restart(playing);
        // Stop above may have ended the play this frame, so the status can be gone.
        if (any && player.Status(playing[0]) is { } first)
            speed = first.Speed * 100;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Speed");
        ImGui.SameLine();
        ImGui.SetNextItemWidth(-1);
        if (Ui.Slider("##animation-speed", ref speed, AnimationRules.MinSpeed * 100, AnimationRules.MaxSpeed * 100, "0' %'", any))
            foreach (var actor in playing)
                player.SetSpeed(actor, speed / 100);
    }

    /// <summary>The game's animations: a search over all of them, a group, and the rows; a click plays the row on every ticked actor.</summary>
    private void DrawPicker(PoseSession session, List<ActorPose> targets)
    {
        Ui.SectionHeader("Animations");
        var read = session.AnimationList;
        var loading = read.Loading();
        if (read.Items != library)
        {
            library = read.Items;
            groups = [.. AllGroups.Where(each => library.Any(item => item.Group == each))];
            if (groups.Length > 0 && !groups.Contains(group))
                group = groups[0];
        }
        if (loading)
        {
            Ui.Spinner();
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            Ui.Muted("Loading game animations…");
            return;
        }
        if (read.Error is { } error)
        {
            Ui.HintWrapped("Couldn't read the game's animations: " + error);
            return;
        }

        Ui.SearchBox("##animation-search", ref search, "Search all animations");
        var text = search.Trim();
        using (Ui.Disabled(text.Length > 0))
        {
            var names = groups.Select(AnimationLibrary.GroupName).ToArray();
            var index = Array.IndexOf(groups, group);
            ImGui.SetNextItemWidth(-1);
            if (Ui.Combo("##animation-group", ref index, names) && index >= 0 && index < groups.Length)
                group = groups[index];
        }
        if (playProblem != null)
            Warning(playProblem);
        else if (targets.Count == 0)
            Ui.Hint(NoTicks);

        var shown = Rows(text);
        // The list takes the height the rest leaves, so hints coming and going resize it instead of overflowing the window into a scrollbar.
        var height = MathF.Max(ImGui.GetTextLineHeightWithSpacing() * 4, MathF.Floor(ImGui.GetContentRegionAvail().Y - belowListHeight));
        using var list = ImRaii.Child("##animation-list", new Vector2(0, height), true);
        if (!list.Success)
            return;
        if (shown.Length == 0)
        {
            Ui.Muted(text.Length > 0 ? "No matching animations." : "No animations.");
            return;
        }
        var clipper = ImGui.ImGuiListClipper();
        try
        {
            clipper.Begin(shown.Length, -1);
            while (clipper.Step())
                for (var i = clipper.DisplayStart; i < clipper.DisplayEnd; i++)
                {
                    var item = shown[i];
                    ImGui.PushID(i);
                    if (ImGui.Selectable(item.Name))
                        playProblem = Play(session, targets, item);
                    if (ImGui.IsItemHovered())
                        ImGui.SetTooltip($"{AnimationLibrary.GroupName(item.Group)} · {item.Detail} · {(item.Loop ? "loops" : "plays once")}");
                    ImGui.PopID();
                }
            clipper.End();
        }
        finally
        {
            clipper.Destroy();
        }
    }

    /// <summary>Plays the item on every ticked actor in this tick; what went wrong, or null.</summary>
    private static string? Play(PoseSession session, List<ActorPose> targets, AnimationLibraryItem item)
    {
        if (targets.Count == 0)
            return NoTicks;
        var refused = 0;
        foreach (var actor in targets)
            if (session.Animations.Play(actor, item) != null)
                refused++;
        // One actor's refusal shows under it.
        return refused == 0 || targets.Count == 1 ? null : $"{refused} of {targets.Count} actors didn't play it. See why under each.";
    }

    private AnimationLibraryItem[] Rows(string text)
    {
        if (rows is { } cached && cached.Library == library && cached.Group == group && cached.Search == text)
            return cached.Rows;
        AnimationLibraryItem[] found = text.Length > 0
            ? [.. library.Where(item => AnimationLibrary.Matches(item, text))]
            : [.. library.Where(item => item.Group == group)];
        rows = (library, group, text, found);
        return found;
    }

    /// <summary>The Slappy &amp; Grabby section: nothing without it, a note while it can't pair, else the form.</summary>
    private void DrawSlappy(PoseSession session, IReadOnlyList<ActorPose> actors)
    {
        if (slappy == null || slappySession != session)
        {
            slappySession = session;
            slappy = new SlappyPairs(session.Slappy, () => session.GPose.IsGPosing, () => offered,
                index => session.Tracker.Find(index) is { } actor ? session.ShownName(actor) : null);
        }
        offered = Offered(session, actors);
        slappy.Prefill(ticked, offered);
        var view = slappy.View();
        if (view.Stage == SlappyStage.Hidden)
            return;
        Ui.SectionHeader("Slappy & Grabby");
        switch (view.Stage)
        {
            case SlappyStage.Greyed:
                Ui.HintWrapped(view.Greyed ?? SlappyPairs.NoIpc);
                return;
            case SlappyStage.OutsideGPose:
                Ui.HintWrapped("Enter GPose to pair actors.");
                return;
            case SlappyStage.Off:
                Ui.HintWrapped("Slappy & Grabby is switched off. Turn it on in its own window.");
                return;
        }
        if (view.DpsOff)
        {
            Warning("Its GPose DPS is off, so pairs do nothing yet.");
            if (Ui.PrimaryButton("Turn on"))
                slappy.TurnOn();
        }
        if (session.SlappyGuard.Removed)
            Warning("A pair was removed: only adults can be paired.");
        if (view.Actors.Count == 0)
        {
            Ui.HintWrapped("No actor here can pair. Only adults of a playable race other than Lalafell can.");
            return;
        }
        var names = view.Actors.Select(actor => actor.Name).ToArray();
        var giver = view.Giver is { } from ? IndexOf(view.Actors, from.Id) : -1;
        if (Ui.LabeledCombo("Giver", "##slappy-giver", ref giver, names) && giver >= 0)
            slappy.PickGiver(view.Actors[giver].Id);
        var receiver = view.Receiver is { } to ? IndexOf(view.Actors, to.Id) : -1;
        if (Ui.LabeledCombo("Receiver", "##slappy-receiver", ref receiver, names) && receiver >= 0)
            slappy.PickReceiver(view.Actors[receiver].Id);
        var spot = view.Spot;
        if (Ui.LabeledCombo("Spot", "##slappy-spot", ref spot, SlappyPairs.Spots))
            slappy.PickSpot(spot);
        if (Ui.PrimaryButton("Add pair", enabled: view.AddBlocked == null))
        {
            session.SlappyGuard.Forget();
            slappy.Add(view);
        }
        if (view.AddBlocked is { } blocked && blocked != SlappyPairs.PickBoth)
            Ui.HintWrapped(blocked);
        if (view.Refused is { } refused)
            Warning(refused);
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
                slappy.Remove(row.Pair);
            ImGui.SameLine();
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted($"{row.Giver} → {row.Target}");
            ImGui.PopID();
        }
        if (Ui.DangerButton("Clear all"))
            slappy.Clear();
    }

    /// <summary>The tracked actors Slappy &amp; Grabby pairs, by the names the lists show.</summary>
    private static List<SlappyActor> Offered(PoseSession session, IReadOnlyList<ActorPose> actors)
    {
        var found = new List<SlappyActor>();
        if (!session.GPose.IsGPosing)
            return found;
        foreach (var actor in actors)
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

    private static void Warning(string text)
    {
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.Current.Palette.Warning, text);
        ImGui.PopTextWrapPos();
    }
}
