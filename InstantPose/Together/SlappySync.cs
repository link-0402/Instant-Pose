using System.Text.Json;
using InstantPose.Game;

namespace InstantPose.Together;

/// <summary>Ask the current scene controller to send movement to this member, or stop sending it.</summary>
internal sealed record SlappyFollowPayload(bool On) : TogetherPayload
{
    public override string Kind => "slappyFollow";
}

internal sealed record SlappyMotion(Guid Actor, float Crouch, string Settings);

/// <summary>All active links, by lobby ID and Slappy's action names. An empty list withdraws the previous setup.</summary>
internal sealed record SlappyPayload(SceneSlappyLink[] Links, SlappyMotion[] Actors) : TogetherPayload
{
    public override string Kind => "slappy";
    public static readonly SlappyPayload Empty = new([], []);

    public static SlappyPayload? Read(JsonElement root)
    {
        if (!root.TryGetProperty("links", out var links) || links.ValueKind != JsonValueKind.Array || links.GetArrayLength() > 64 ||
            !root.TryGetProperty("actors", out var actors) || actors.ValueKind != JsonValueKind.Array || actors.GetArrayLength() > 128)
            return null;
        var motion = actors.Deserialize<SlappyMotion[]>()!;
        var ids = new HashSet<Guid>();
        foreach (var actor in motion)
            if (actor == null || actor.Actor == Guid.Empty || !ids.Add(actor.Actor) || actor.Crouch is not (>= 0 and <= 2.26f) ||
                actor.Settings is not { Length: <= 4096 } || !SlappyFields.IsObject(actor.Settings))
                return null;
        var pairs = links.Deserialize<SceneSlappyLink[]>()!;
        foreach (var link in pairs)
            if (link == null || !ids.Contains(link.Doer) || !ids.Contains(link.Other) || link.Action is not { Length: > 0 and <= 128 } ||
                link.Kind is not { Length: <= 128 } || link.Options is not { Length: <= 1024 } ||
                link.Options.Length != 0 && !SlappyFields.IsObject(link.Options))
                return null;
        return new(pairs, motion);
    }
}

/// <summary>
/// The scene controller tells opted-in members what to run. Slappy solves the motion against each client's bodies.
/// No profiles, presets, global settings or one-off actions are shared. Framework thread only.
/// </summary>
internal sealed class SlappySync(ISlappy slappy, SlappySetup setup, SyncIds ids, Func<int, bool> owned,
    Func<int, bool, ActorId?> tracked, Func<bool> posing)
{
    private readonly Dictionary<int, SlappyPayload?> followers = [];
    private SlappyPayload shared = SlappyPayload.Empty, received = SlappyPayload.Empty;
    private bool following;
    private long next, refresh;
    private int changes;

    public bool Enabled
    {
        get;
        set
        {
            field = value;
            next = refresh = 0;
        }
    }
    public bool Available => slappy.Availability == SlappyAvailability.Setup;
    public string? Note { get; private set; }

    public void Follow(int member, bool on)
    {
        if (on)
        {
            followers[member] = null;
            refresh = 0;
        }
        else
            followers.Remove(member);
    }

    public void Receive(SlappyPayload incoming)
    {
        if (Enabled && following)
        {
            received = incoming;
            next = 0;
        }
    }

    /// <summary>A new controller or connection. The checkbox lasts for this lobby alone.</summary>
    public void Reset()
    {
        Clear();
        followers.Clear();
        shared = received = SlappyPayload.Empty;
        following = false;
        next = refresh = 0;
        Note = null;
    }

    public void Tick(TogetherSession lobby, long now, bool canSend)
    {
        if (!Enabled && !following && followers.Count == 0 && added.Count == 0)
            return;
        if (now < next)
            return;
        next = now + 150;
        var ready = Enabled && posing() && Available && slappy.Enabled;
        if (!ready)
            Note = Enabled ? "Enter GPose with Slappy & Grabby enabled to sync movement." : null;
        if (lobby.IsController)
        {
            if (followers.Count != 0 && canSend)
                Share(lobby, now, ready);
            return;
        }
        if (!ready)
        {
            Clear();
            received = SlappyPayload.Empty;
        }
        if (following != ready && canSend && lobby.Member(lobby.Controller)?.Hello != null)
        {
            following = ready;
            lobby.Send(new SlappyFollowPayload(ready), lobby.Controller, seq =>
            {
                if (seq <= 0 && following == ready)
                    following = !ready;
            });
        }
        if (ready)
        {
            Note = null;
            if (!setup.Restoring && (received.Links.Length > 0 || added.Count > 0))
                Apply();
        }
    }

    private void Share(TogetherSession lobby, long now, bool ready)
    {
        if (!ready)
        {
            shared = SlappyPayload.Empty;
            refresh = 0;
        }
        else if (!setup.Restoring && (now >= refresh || changes != slappy.Changes))
        {
            // Changes tells about sliders. A newly resolved actor or a changed stand-in doesn't move a slider.
            refresh = now + 1000;
            changes = slappy.Changes;
            Note = null;
            var current = Capture();
            if (!current.Links.SequenceEqual(shared.Links) || !current.Actors.SequenceEqual(shared.Actors))
            {
                // Leave room for sealing and the relay envelope. Withdraw instead of leaving a stale link on.
                if (current.Links.Length > 64 || TogetherCodec.Encode(current).Length > 46_000)
                {
                    Note = "There are too many Slappy links to share in one update.";
                    current = SlappyPayload.Empty;
                }
                shared = current;
            }
        }
        foreach (var (member, last) in followers.ToArray())
        {
            if (ReferenceEquals(last, shared))
                continue;
            var sent = followers[member] = shared;
            lobby.Send(sent, member, seq =>
            {
                if (seq <= 0 && ReferenceEquals(followers.GetValueOrDefault(member), sent))
                    followers[member] = null;
            });
        }
    }

    private SlappyPayload Capture()
    {
        var links = new List<SceneSlappyLink>();
        var actors = new Dictionary<Guid, SlappyMotion>();
        var dps = slappy.DpsOn;
        foreach (var link in setup.Links)
        {
            // In IPC v2 actions 0 through 10 are the ones controlled by the DPS switch.
            if (!dps && link.Action <= 10)
                continue;
            if (tracked(link.Doer, true) == null || tracked(link.Other, true) == null ||
                ids.LinkId(link.Doer, owned(link.Doer)) is not { } a || ids.LinkId(link.Other, owned(link.Other)) is not { } b ||
                ids.Conflicted(a) || ids.Conflicted(b) || setup.Actions.ElementAtOrDefault(link.Action) is not { } action)
                continue;
            var kinds = setup.Kinds(link.Action);
            var kind = kinds.ElementAtOrDefault(link.Kind) ?? "";
            if (kinds.Count > 0 && kind == "" || !Read(a, link.Doer) || !Read(b, link.Other))
                continue;
            links.Add(new(a, b, action, kind, SlappyFields.OwnOptions(slappy.LinkOptions(link))));
        }
        return links.Count == 0 ? SlappyPayload.Empty : new([.. links],
            [.. links.SelectMany(link => new[] { link.Doer, link.Other }).Distinct().Select(id => actors[id])]);

        bool Read(Guid id, int index)
        {
            if (actors.ContainsKey(id))
                return true;
            if (SlappyActorState.Parse(slappy.ActorState(index)) is not { Offered: true } state)
                return false;
            actors.Add(id, new(id, Math.Clamp(state.Crouch, 0, 2.26f), Motion(slappy.ActorSettings(index))));
            return true;
        }
    }

    // Filter in both directions. The remainder includes sounds, body measurements and personal preferences.
    private static string Motion(string settings, IReadOnlyDictionary<string, JsonElement>? known = null)
    {
        var values = SlappyFields.Values(settings);
        return JsonSerializer.Serialize(values.Where(field => (known == null || known.ContainsKey(field.Key)) && Movement(field.Key) && field.Value.ValueKind is
            JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number).ToDictionary());
    }

    private static bool Movement(string key) =>
        key is "oralBob" or "oralBobSpeed" or "oralBobFrom" or "oralBobTo" or "oralLick" or "oralLickSpeed" or "oralLickLength" or
            "titsMove" or "titsMirror" or "titsBob" or "titsDepth" or "handTiming" ||
        key.StartsWith("leftHand", StringComparison.Ordinal) || key.StartsWith("rightHand", StringComparison.Ordinal);

    private readonly record struct Pair(ActorId Doer, ActorId Other, SlappyLink Link);
    private readonly Dictionary<Pair, string> added = [];
    private readonly Dictionary<ActorId, Saved> saved = [];

    private sealed class Saved(string settings, float crouch)
    {
        public readonly string Before = settings;
        public readonly float Stood = crouch;
        public string Applied = settings;
        public float Level = crouch;
        public string? Requested;
    }

    private ActorId? Find(Guid id) =>
        !ids.Conflicted(id) && ids.LinkActor(id) is { } index && ids.LinkId(index, owned(index)) == id ? tracked(index, true) : null;

    private void Apply()
    {
        var wanted = new Dictionary<Pair, string>();
        var actors = new Dictionary<ActorId, SlappyMotion>();
        foreach (var motion in received.Actors)
            if (Find(motion.Actor) is { } actor)
                actors[actor] = motion;
        foreach (var item in received.Links)
        {
            if (Find(item.Doer) is not { } a || Find(item.Other) is not { } b)
            {
                Note = "Waiting for both linked actors to be drawn with adult bodies.";
                continue;
            }
            var action = Index(setup.Actions, item.Action);
            var kind = action < 0 ? -1 : item.Kind.Length == 0 ? 0 : Index(setup.Kinds(action), item.Kind);
            if (kind < 0)
            {
                Note = "This version of Slappy & Grabby doesn't have one of the shared actions.";
                continue;
            }
            wanted[new(a, b, new(a.ObjectIndex, b.ObjectIndex, action, kind))] = SlappyFields.OwnOptions(item.Options);
        }

        // Slappy can replace other links on Add. A link made locally has first claim on both actors.
        var live = slappy.Links().ToHashSet();
        foreach (var pair in added.Keys.ToArray())
        {
            if (!live.Contains(pair.Link) || !SameActors(pair))
                added.Remove(pair);
            else if (!wanted.ContainsKey(pair) && Remove(pair))
                live.Remove(pair.Link);
        }
        live.ExceptWith(added.Keys.Select(pair => pair.Link));
        var busy = live.SelectMany(link => new[] { link.Doer, link.Other }).ToHashSet();
        foreach (var (pair, options) in wanted)
        {
            if (busy.Contains(pair.Link.Doer) || busy.Contains(pair.Link.Other))
            {
                if (added.ContainsKey(pair))
                    Remove(pair);
                Note = "Kept your local Slappy links. Remove a conflicting link to follow the controller.";
                continue;
            }
            if (!added.TryGetValue(pair, out var previous))
            {
                if (SlappySetup.Refusal(setup.AddTimed(pair.Link)) is { } why)
                {
                    Note = why;
                    continue;
                }
                added[pair] = previous = "";
            }
            if (options != previous && (options.Length == 0 || slappy.SetLinkOptions(pair.Link, options)))
                added[pair] = options;
        }

        var linked = added.Keys.SelectMany(pair => new[] { pair.Doer, pair.Other }).ToHashSet();
        foreach (var actor in saved.Keys.ToArray())
            if (!linked.Contains(actor))
                Restore(actor);
        foreach (var actor in linked)
            if (actors.TryGetValue(actor, out var motion))
                Move(actor, motion);
    }

    private static int Index(IReadOnlyList<string> names, string name)
    {
        for (var i = 0; i < names.Count; i++)
            if (names[i] == name)
                return i;
        return -1;
    }

    private void Move(ActorId actor, SlappyMotion motion)
    {
        var index = actor.ObjectIndex;
        if (!saved.TryGetValue(actor, out var state))
        {
            if (SlappyActorState.Parse(slappy.ActorState(index)) is not { Offered: true } before ||
                slappy.ActorSettings(index) is not { Length: > 0 } settings)
                return;
            saved[actor] = state = new(Motion(settings), before.Crouch);
        }
        if (state.Requested != motion.Settings)
        {
            var target = Motion(motion.Settings, SlappyFields.Values(state.Before));
            if (target == state.Applied || target == "{}")
                state.Requested = motion.Settings;
            else if (slappy.SetActorSettings(index, target))
            {
                state.Applied = target;
                state.Requested = motion.Settings;
            }
        }
        if (state.Level != motion.Crouch && slappy.SetCrouch(index, motion.Crouch))
            state.Level = motion.Crouch;
    }

    private void Restore(ActorId actor)
    {
        var index = actor.ObjectIndex;
        if (!saved.Remove(actor, out var state) || !posing() || !Available || tracked(index, false) != actor)
            return;
        if (state.Applied != state.Before)
        {
            // Keep any local slider changes made since the last update.
            var now = SlappyFields.Values(slappy.ActorSettings(index));
            var applied = SlappyFields.Values(state.Applied);
            var restore = SlappyFields.Values(state.Before).Where(pair => applied.TryGetValue(pair.Key, out var value) &&
                now.TryGetValue(pair.Key, out var current) && JsonElement.DeepEquals(current, value) && !JsonElement.DeepEquals(pair.Value, value));
            var patch = restore.ToDictionary();
            if (patch.Count > 0)
                slappy.SetActorSettings(index, JsonSerializer.Serialize(patch));
        }
        if (state.Level != state.Stood && SlappyActorState.Parse(slappy.ActorState(index))?.Crouch == state.Level)
            slappy.SetCrouch(index, state.Stood);
    }

    private bool SameActors(Pair pair) => tracked(pair.Link.Doer, false) == pair.Doer && tracked(pair.Link.Other, false) == pair.Other;

    private bool Remove(Pair pair)
    {
        if (posing() && Available && SameActors(pair) && !slappy.RemoveLink(pair.Link))
            return false;
        return added.Remove(pair);
    }

    /// <summary>A stand-in is about to be handed back to the game.</summary>
    public void Release(int index)
    {
        foreach (var pair in added.Keys.Where(pair => pair.Link.Doer == index || pair.Link.Other == index).ToArray())
            Remove(pair);
        foreach (var actor in saved.Keys.ToArray())
            if (!added.Keys.Any(pair => pair.Doer == actor || pair.Other == actor))
                Restore(actor);
    }

    private void Clear()
    {
        foreach (var pair in added.Keys.ToArray())
            if (posing() && Available && SameActors(pair) && slappy.Links().Contains(pair.Link))
                slappy.RemoveLink(pair.Link);
        added.Clear();
        foreach (var actor in saved.Keys.ToArray())
            Restore(actor);
    }
}
