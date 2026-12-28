using System.Numerics;
using System.Text.Json;

namespace InstantPose.Game;

/// <summary>One of Slappy's links as the Slappy window lists it: "Partner One → Your character" and its action, with its kind when it has some.</summary>
internal readonly record struct SlappyLinkRow(SlappyLink Link, string Actors, string Action);

/// <summary>The Slappy window's add form this frame: the picks (null while unpicked or no longer offered), the names of the actions and of the picked action's kinds, and why Add is off.</summary>
internal sealed record SlappyForm(SlappyActor? Doer, SlappyActor? Other, string[] Actions, int Action, string[] Kinds, int Kind, string? AddBlocked);

/// <summary>
/// The Slappy window's model over Slappy &amp; Grabby's IPC v2: the add form and its picks (kept by actor identity, as <see cref="SlappyPairs"/>
/// keeps them), the links, options, per-actor settings and presets, a scene's links put back (<see cref="SlappyRestore"/>), and who has the
/// animations' timing. Each read is asked once a frame and again after a change from any side (<see cref="ISlappy.Changes"/>); the action names,
/// kinds and schemas are kept while Slappy stays loaded. While <see cref="ISlappy.ExternalTiming"/> is on, Slappy leaves the timing of every GPose
/// link to Instant Pose, whoever made it. It is on while a link made here (added, from a preset or put back from a scene) is still there, the
/// window open or not, and while the window is open with any link; off once neither holds, at GPose's end and as the plugin unloads. No game
/// access: the offline tests compile this file. Framework thread only.
/// </summary>
/// <param name="frame">A number that changes each frame.</param>
/// <param name="objectName">The name the lists show for the actor at an index, for a link with an actor not on offer; null when there is none.</param>
internal sealed class SlappySetup(ISlappy slappy, Func<bool> inGPose, Func<long> frame, Func<int, string?> objectName)
{
    // The reads of this frame, and those that only change with Slappy itself.
    private readonly Dictionary<(string What, int A, int B, int C), object> reads = [], kept = [];
    private long readFrame = -1;
    private int readChanges;

    private ActorId? doer, other;
    private int action, kind;

    // The links made here that are still on; whether the window shows and what says it is still open, whether links are going on now, and whether
    // Slappy was told the timing is Instant Pose's.
    private readonly HashSet<(int Doer, int Other, int Action)> ours = [];
    private bool shown, adding, told;
    private Func<bool>? open;
    private SlappyRestore? restore;

    // The link last lined up or nudged: the aligner's status is its alone.
    private SlappyLink? aligned;

    /// <summary>Why the last add, preset or button did nothing; null when it worked.</summary>
    public string? Problem { get; private set; }

    /// <summary>What a scene's load couldn't put back, until the next change made here.</summary>
    public string? SceneNote { get; private set; }

    /// <summary>Whether a scene's links are still going on.</summary>
    public bool Restoring => restore != null;

    /// <summary>Whether the last scene's restore ended with something not put back, until another scene loads.</summary>
    public bool RestoreLost { get; private set; }

    // ---- Timing ----

    /// <summary>
    /// The window is drawn with Slappy's setup: in GPose the timing is Instant Pose's while there is any link, until <paramref name="isOpen"/>
    /// says the window was closed. One only not drawn (collapsed, or the UI hidden for a screenshot) keeps it: Slappy would step in right before the shot.
    /// </summary>
    public void Shown(Func<bool> isOpen)
    {
        shown = inGPose();
        open = isOpen;
        Tell();
    }

    /// <summary>The window closed: from here on only a link made here keeps the timing with Instant Pose.</summary>
    public void Close()
    {
        shown = false;
        Tell();
    }

    /// <summary>The plugin unloads: Slappy times every link itself again.</summary>
    public void Unload()
    {
        Forget();
        Tell();
    }

    private void Forget()
    {
        shown = false;
        RestoreLost |= restore != null;
        restore = null;
        aligned = null;
        ours.Clear();
    }

    /// <summary>Each tick, the window open or not: links gone are forgotten, a scene's go on, and the timing is given back with the last one or GPose.</summary>
    public void Step()
    {
        // Slappy's links go with it.
        if (slappy.Availability != SlappyAvailability.Setup)
        {
            kept.Clear();
            ours.Clear();
        }
        if (!inGPose())
        {
            Forget();
            Problem = SceneNote = null;
        }
        // The main window's close hides it without its own close being heard.
        if (shown && open?.Invoke() != true)
            shown = false;
        if (ours.Count > 0)
            ours.IntersectWith(Links.Select(Key));
        if (aligned is { } link && !Links.Any(link.Same))
            aligned = null;
        Tell();
        if (restore == null)
            return;
        var done = restore.Step();
        ours.UnionWith(restore.Added.Select(Key));
        reads.Clear();
        if (!done)
            return;
        SceneNote = restore.Note;
        RestoreLost = SceneNote != null;
        restore = null;
        Tell();
    }

    private void Tell()
    {
        // Gone with Slappy, which starts with it off.
        if (slappy.Availability != SlappyAvailability.Setup)
        {
            told = false;
            return;
        }
        var takes = inGPose() && (adding || restore != null || ours.Count > 0 || shown && Links.Count > 0);
        if (takes != told && slappy.ExternalTiming(takes))
            told = takes;
    }

    private static (int, int, int) Key(SlappyLink link) => (link.Doer, link.Other, link.Action);

    /// <summary>Runs what puts links on with the timing taken before it, so Slappy doesn't line them up or restart them as they go on.</summary>
    private T Adding<T>(Func<T> add)
    {
        adding = true;
        Tell();
        var value = add();
        adding = false;
        return value;
    }

    // ---- Links ----

    public IReadOnlyList<string> Actions => Kept(("actions", 0, 0, 0), slappy.Actions);

    public IReadOnlyList<string> Kinds(int action) => Kept(("kinds", action, 0, 0), () => slappy.Kinds(action));

    public IReadOnlyList<SlappyLink> Links => Read(("links", 0, 0, 0), slappy.Links);

    /// <summary>The add form with the picks still on offer; a pick no longer offered goes back to none, so a later actor in its slot isn't picked unseen.</summary>
    public SlappyForm Form(IReadOnlyList<SlappyActor> offered)
    {
        var from = SlappyPairs.Find(offered, doer);
        var to = SlappyPairs.Find(offered, other);
        if (from == null)
            doer = null;
        if (to == null)
            other = null;
        var actions = Actions;
        action = Math.Clamp(action, 0, Math.Max(0, actions.Count - 1));
        var kinds = actions.Count > 0 ? Kinds(action) : [];
        kind = Math.Clamp(kind, 0, Math.Max(0, kinds.Count - 1));
        var blocked = from == null || to == null ? "Pick a doer and a partner." : actions.Count == 0 ? "Couldn't read Slappy & Grabby's actions." : null;
        return new SlappyForm(from, to, [.. actions], action, [.. kinds], kind, blocked);
    }

    /// <summary>With neither picked, the doer and the partner become the first two of <paramref name="picked"/> (the main window's picked actors) on offer.</summary>
    public void Prefill(IReadOnlyList<ActorId> picked, IReadOnlyList<SlappyActor> offered)
    {
        if (doer != null || other != null)
            return;
        var picks = picked.Where(id => SlappyPairs.Find(offered, id) != null).Take(2).ToArray();
        if (picks.Length > 0)
            doer = picks[0];
        if (picks.Length > 1)
            other = picks[1];
    }

    public void PickDoer(ActorId actor) => (doer, Problem) = (actor, null);

    public void PickOther(ActorId actor) => (other, Problem) = (actor, null);

    public void PickAction(int picked) => (action, kind, Problem) = (picked, 0, null);

    public void PickKind(int picked) => (kind, Problem) = (picked, null);

    /// <summary>Adds the form's link when it allows it, replacing what Slappy replaces; a refusal is in <see cref="Problem"/>.</summary>
    public void Add(SlappyForm form)
    {
        if (form.AddBlocked != null || form.Doer is not { } from || form.Other is not { } to)
            return;
        var link = new SlappyLink(from.Index, to.Index, form.Action, form.Kind);
        Changed(Refusal(AddTimed(link, requireTiming: false)));
    }

    /// <summary>Links made here or for Together leave playback to Instant Pose until they go away.</summary>
    public SlappyAdded AddTimed(SlappyLink link, bool requireTiming = true)
    {
        var added = Adding(() => told || !requireTiming ? slappy.AddLink(link) : SlappyAdded.Failed);
        if (added == SlappyAdded.Ok)
            ours.Add(Key(link));
        reads.Clear();
        Tell();
        return added;
    }

    /// <summary>Why Slappy refused a link; null for one it took.</summary>
    internal static string? Refusal(SlappyAdded added) => added switch
    {
        SlappyAdded.Ok => null,
        SlappyAdded.Disabled => "Slappy & Grabby or its GPose DPS is switched off.",
        SlappyAdded.NotInGPose => "Slappy & Grabby isn't in GPose yet. Try again.",
        SlappyAdded.ActorRefused => "Slappy & Grabby can't use one of these actors.",
        SlappyAdded.RuleRefused => "These actors can't be linked this way.",
        SlappyAdded.Full => "Slappy & Grabby has no room for more links.",
        _ => "Slappy & Grabby didn't take that link.",
    };

    public void Remove(SlappyLink link)
    {
        if (slappy.RemoveLink(link))
            ours.Remove(Key(link));
        Changed(null);
    }

    public void Clear()
    {
        slappy.ClearLinks();
        ours.Clear();
        Changed(null);
    }

    /// <summary>The links as rows, names from the offered actors, else the lists' name for the index, else <see cref="SlappyPairs.Unnamed"/>.</summary>
    public IReadOnlyList<SlappyLinkRow> Rows(IReadOnlyList<SlappyActor> offered) => [.. Links.Select(link =>
    {
        var name = Name(Actions, link.Action) ?? "Other action";
        return new SlappyLinkRow(link, $"{SlappyPairs.Name(link.Doer, offered, objectName)} → {SlappyPairs.Name(link.Other, offered, objectName)}",
            Name(Kinds(link.Action), link.Kind) is { } sort ? $"{name}, {sort}" : name);
    })];

    /// <summary>The object indices of the actors in a link, each once, in the links' order.</summary>
    public IReadOnlyList<int> Linked => [.. Links.SelectMany(link => new[] { link.Doer, link.Other }).Distinct()];

    public IReadOnlyList<SlappyField> OptionFields(SlappyLink link) => Kept(("option fields", link.Action, 0, 0), () => SlappyFields.Parse(slappy.LinkSchema(link.Action)));

    public IReadOnlyDictionary<string, JsonElement> Options(SlappyLink link) =>
        Read(("options", link.Doer, link.Other, link.Action), () => SlappyFields.Values(slappy.LinkOptions(link)));

    public void SetOptions(SlappyLink link, string json) => Done(slappy.SetLinkOptions(link, json));

    /// <summary>Whether the link can be lined up: Slappy knows both its ends.</summary>
    public bool Alignable(SlappyLink link) => Read<bool?>(("align", link.Doer, link.Other, link.Action), () => slappy.AlignPoints(link.Doer, link.Other, link.Action) != null) == true;

    /// <summary>Starts lining the link up, unless one is under way.</summary>
    public void Align(ISlappyAligner aligner, SlappyLink link)
    {
        if (aligner.Busy)
            return;
        aligned = link;
        aligner.Align(link.Doer, link.Other, link.Action);
    }

    /// <summary>Nudges the link's doer or, with <paramref name="other"/>, its partner (<see cref="ISlappyAligner.Nudge"/>).</summary>
    public void Nudge(ISlappyAligner aligner, SlappyLink link, bool other, Vector3 move, float yaw)
    {
        if (aligner.Busy)
            return;
        aligned = link;
        aligner.Nudge(other ? link.Other : link.Doer, move, yaw);
    }

    /// <summary>What the aligner says of this link; null when it was another it last moved.</summary>
    public string? AlignStatus(ISlappyAligner aligner, SlappyLink link) => aligned is { } last && last.Same(link) ? aligner.Status : null;

    // ---- Actors ----

    public IReadOnlyList<SlappyField> ActorFields => Kept(("actor fields", 0, 0, 0), () => SlappyFields.Parse(slappy.ActorSchema()));

    public IReadOnlyDictionary<string, JsonElement> ActorSettings(int actor) => Read(("settings", actor, 0, 0), () => SlappyFields.Values(slappy.ActorSettings(actor)));

    public void SetActorSettings(int actor, string json) => Done(slappy.SetActorSettings(actor, json));

    /// <summary>What Slappy says of the actor; one it doesn't offer when it can't be read.</summary>
    public SlappyActorState State(int actor) =>
        Read(("state", actor, 0, 0), () => SlappyActorState.Parse(slappy.ActorState(actor)) ?? new SlappyActorState(false, false, [], 0, false));

    public void SetCrouch(int actor, float level) => Done(slappy.SetCrouch(actor, level));

    public void Climax(int actor) => Done(slappy.Climax(actor));

    public void PushOut(int actor) => Done(slappy.PushOut(actor));

    public void CleanUp(int actor) => Done(slappy.CleanUp(actor));

    public void GroupClimax() => Done(slappy.GroupClimax());

    // ---- Presets ----

    public IReadOnlyList<string> Presets => Read(("presets", 0, 0, 0), slappy.Presets);

    public void LoadPreset(string name)
    {
        var before = slappy.Links().Select(Key).ToHashSet();
        var loaded = Adding(() => slappy.LoadPreset(name));
        // Slappy doesn't say which links a preset made: those that weren't on before.
        if (loaded)
            ours.UnionWith(slappy.Links().Select(Key).Where(key => !before.Contains(key)));
        Changed(loaded ? null : $"Slappy & Grabby couldn't load {name}. It finds the actors by name.");
    }

    /// <summary>Saves what is linked now as a preset, over one of the same name; whether it was saved.</summary>
    public bool SavePreset(string name)
    {
        var saved = slappy.SavePreset(name.Trim());
        Changed(saved ? null : $"Slappy & Grabby couldn't save {name.Trim()}.");
        return saved;
    }

    public void DeletePreset(string name) => Changed(slappy.DeletePreset(name) ? null : $"Slappy & Grabby couldn't delete {name}.");

    // ---- Scenes ----

    /// <summary>
    /// What a scene keeps of Slappy (<see cref="SceneSlappies.Capture"/>): every link with its own options, and each of <paramref name="actors"/> in
    /// one or crouching with its settings, its crouch and what it plays. Null without IPC v2, outside GPose or with nothing set up.
    /// </summary>
    public SlappyLive? Capture(IReadOnlyList<ActorId> actors, Func<ActorId, SceneAnimation?> animation)
    {
        if (slappy.Availability != SlappyAvailability.Setup || !inGPose())
            return null;
        // One not tracked is no actor of the scene: listed by the capture.
        ActorId At(int index) => actors.FirstOrDefault(actor => actor.ObjectIndex == index, new ActorId(index, 0));
        var links = slappy.Links();
        var live = links.Where(link => Name(Actions, link.Action) != null).Select(link => new SlappyLiveLink(At(link.Doer), At(link.Other), Actions[link.Action],
            Name(Kinds(link.Action), link.Kind) ?? string.Empty, SlappyFields.OwnOptions(slappy.LinkOptions(link)))).ToList();
        var set = new List<SlappyLiveActor>();
        foreach (var actor in actors)
        {
            var crouch = SlappyActorState.Parse(slappy.ActorState(actor.ObjectIndex))?.Crouch ?? 0;
            if (crouch > 0 || links.Any(link => link.Doer == actor.ObjectIndex || link.Other == actor.ObjectIndex))
                set.Add(new SlappyLiveActor(actor, slappy.ActorSettings(actor.ObjectIndex), crouch, animation(actor)));
        }
        return live.Count == 0 && set.Count == 0 ? null : new SlappyLive(live, set);
    }

    /// <summary>
    /// Puts a loaded scene's links and settings back over the next ticks, on the actors loaded for its own (<paramref name="live"/>, by the scene's
    /// ids), each once <paramref name="ready"/>: still there and drawn with an adult body. Why it can't (no IPC v2, or no GPose), or null.
    /// </summary>
    public string? Restore(SceneSlappy scene, IReadOnlyDictionary<Guid, ActorId> live, Func<ActorId, bool> ready)
    {
        SceneNote = null;
        RestoreLost = false;
        if (!inGPose())
            return "GPose ended";
        if (slappy.Availability != SlappyAvailability.Setup)
            return slappy.Availability == SlappyAvailability.NotInstalled ? "it isn't installed or turned on" : "it needs an update";
        restore = new SlappyRestore(slappy, scene, live, ready);
        Tell();
        return null;
    }

    /// <summary>Another scene starts loading: what the last one still had to put back is dropped; the links already on stay.</summary>
    public void StopRestore()
    {
        restore = null;
        SceneNote = null;
        RestoreLost = false;
        Tell();
    }

    // ---- Reads ----

    private void Done(bool done) => Changed(done ? null : "Slappy & Grabby didn't do that.");

    private void Changed(string? problem)
    {
        Problem = problem;
        SceneNote = null;
        reads.Clear();
        Tell();
    }

    private static string? Name(IReadOnlyList<string> names, int index) => index >= 0 && index < names.Count ? names[index] : null;

    private T Read<T>((string, int, int, int) key, Func<T> read)
    {
        var changes = slappy.Changes;
        if (frame() != readFrame || changes != readChanges)
        {
            reads.Clear();
            (readFrame, readChanges) = (frame(), changes);
        }
        if (reads.TryGetValue(key, out var have))
            return (T)have;
        var value = read();
        reads[key] = value!;
        return value;
    }

    /// <summary>A read that only changes with Slappy itself: kept once it gave something, asked once a frame until then.</summary>
    private IReadOnlyList<T> Kept<T>((string, int, int, int) key, Func<IReadOnlyList<T>> read)
    {
        if (kept.TryGetValue(key, out var have))
            return (IReadOnlyList<T>)have;
        var value = Read(key, read);
        if (value.Count > 0)
            kept[key] = value;
        return value;
    }
}
