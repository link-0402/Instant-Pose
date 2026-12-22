using System.Collections.Immutable;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface;
using Dalamud.Interface.Utility.Raii;
using InstantPose.Game;
using InstantPose.Posing;
using LinkUi;

namespace InstantPose.Windows;

/// <summary>
/// Playing game animations on some actors (<see cref="AnimationPlayer"/>): Pause, Stop, Restart together and a speed, and the list to play
/// from, read once on a task (<see cref="PoseSession.AnimationList"/>, shared with GPose Together), after Instant Edit's
/// <c>Ui/Timeline/AnimationPicker.cs</c>. The Animation window draws one for its ticked actors, the Slappy window one for the linked ones; each
/// keeps its own search. Framework thread only.
/// </summary>
/// <param name="noTargets">What the list says while there is no actor to play on.</param>
/// <param name="oneSpeed">Whether an animation starts at the speed the slider shows, so the actors stay in step.</param>
internal sealed class AnimationControls(string noTargets, bool oneSpeed = false)
{
    private static readonly AnimationLibraryGroup[] AllGroups = Enum.GetValues<AnimationLibraryGroup>();

    private ImmutableArray<AnimationLibraryItem> library = [];
    private AnimationLibraryGroup[] groups = [];
    private string search = string.Empty;
    private AnimationLibraryGroup group = AnimationLibraryGroup.Emotes;
    private (ImmutableArray<AnimationLibraryItem> Library, AnimationLibraryGroup Group, string Search, AnimationLibraryItem[] Rows)? rows;
    private string? playProblem;
    private float speed = 100;

    /// <summary>What the actor plays and why its last play was refused, a line each; nothing for neither.</summary>
    public static void DrawStatus(AnimationPlayer player, ActorPose actor)
    {
        if (player.Status(actor) is { } status)
            Ui.Muted(status.Waiting ? $"{status.Name}, waiting for the actor to be drawn" : status.Paused ? $"{status.Name}, paused" : status.Name);
        if (player.Refusal(actor) is { } refusal)
            Warning(refusal);
    }

    /// <summary>Pause or Resume, Stop and Restart together for the <paramref name="targets"/> that play, and their speed.</summary>
    public void DrawTransport(AnimationPlayer player, List<ActorPose> targets)
    {
        var playing = targets.Where(actor => player.Status(actor) != null).ToList();
        var any = playing.Count > 0;
        var paused = any && playing.All(actor => player.Status(actor)!.Value.Paused);
        if (Ui.IconTextButton(paused ? FontAwesomeIcon.Play : FontAwesomeIcon.Pause, paused ? "Resume" : "Pause", null, 0, any))
            foreach (var actor in playing)
                player.SetPaused(actor, !paused);
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.Stop, "Stop", "Stop and restore the actors' own animation.", 0, any))
            foreach (var actor in playing)
                player.Stop(actor);
        ImGui.SameLine();
        if (Ui.IconTextButton(FontAwesomeIcon.Redo, "Restart together", "Play the actors' animations again from the start, in step.", 0, any))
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

    /// <summary>
    /// The game's animations: a search over all of them, a group, and the rows; a click plays the row on every one of <paramref name="targets"/>.
    /// The list leaves <paramref name="below"/> pixels of the window for what follows it.
    /// </summary>
    public void DrawPicker(PoseSession session, List<ActorPose> targets, float below)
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
            Ui.Hint(noTargets);

        var shown = Rows(text);
        // The list takes the height the rest leaves, so hints coming and going resize it instead of overflowing the window into a scrollbar.
        var height = MathF.Max(ImGui.GetTextLineHeightWithSpacing() * 4, MathF.Floor(ImGui.GetContentRegionAvail().Y - below));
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

    /// <summary>Plays the item on every target in this tick; what went wrong, or null.</summary>
    private string? Play(PoseSession session, List<ActorPose> targets, AnimationLibraryItem item)
    {
        if (targets.Count == 0)
            return noTargets;
        var refused = 0;
        foreach (var actor in targets)
            if (session.Animations.Play(actor, item) != null)
                refused++;
            else if (oneSpeed)
                session.Animations.SetSpeed(actor, speed / 100);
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

    /// <summary>The text in the warning colour, wrapped.</summary>
    public static void Warning(string text)
    {
        ImGui.PushTextWrapPos(0);
        ImGui.TextColored(Theme.Current.Palette.Warning, text);
        ImGui.PopTextWrapPos();
    }
}
