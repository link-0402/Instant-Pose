using System.Text.Json.Nodes;

namespace InstantPose.Game;

/// <summary>A clip an actor played as a scene was saved: its timeline and how far into it, in seconds.</summary>
internal sealed record SceneClip(ushort Timeline, float Time);

/// <summary>What an actor played: the body clip, then the clip over it (either may be missing), the speed and whether it was paused.</summary>
internal sealed record SceneAnimation(IReadOnlyList<SceneClip> Clips, float Speed, bool Paused);

/// <summary>One of Slappy &amp; Grabby's links between two of a scene's actors, by their scene ids; the action and kind by name ("" for no kind) and the options as Slappy's JSON.</summary>
internal sealed record SceneSlappyLink(Guid Doer, Guid Other, string Action, string Kind, string Options);

/// <summary>What a scene keeps of an actor for Slappy &amp; Grabby: its settings as Slappy's JSON, its crouch, and the animation it played, null for none.</summary>
internal sealed record SceneSlappyActor(Guid Actor, string Settings, float Crouch, SceneAnimation? Animation);

/// <summary>A scene's Slappy &amp; Grabby setup; only in scenes saved with some.</summary>
internal sealed record SceneSlappy(IReadOnlyList<SceneSlappyLink> Links, IReadOnlyList<SceneSlappyActor> Actors);

/// <summary>A link as a capture finds it, its actors by identity.</summary>
internal sealed record SlappyLiveLink(ActorId Doer, ActorId Other, string Action, string Kind, string Options);

internal sealed record SlappyLiveActor(ActorId Actor, string Settings, float Crouch, SceneAnimation? Animation);

/// <summary>Slappy &amp; Grabby's setup as a capture finds it (<see cref="SlappySetup.Capture"/>).</summary>
internal sealed record SlappyLive(IReadOnlyList<SlappyLiveLink> Links, IReadOnlyList<SlappyLiveActor> Actors);

/// <summary>
/// The Slappy part of a scene file (<see cref="SceneRecords"/>): an optional <c>Slappy</c> object with Links and Actors, whose actors are named by
/// the scene's ids. Never a reason to refuse a file: an entry that can't be read or kept is left out with a note. No game access: the offline tests
/// compile this file.
/// </summary>
internal static class SceneSlappies
{
    /// <summary>The most links kept, and the most characters of one JSON text of Slappy's.</summary>
    public const int MaxLinks = 256, MaxJson = 256 * 1024;

    /// <summary>The live setup by the scene's ids (<paramref name="ids"/>); a link with an actor the scene leaves out is listed. Null when nothing is left.</summary>
    public static SceneSlappy? Capture(SlappyLive? live, IReadOnlyDictionary<ActorId, Guid> ids, List<string> left)
    {
        if (live == null)
            return null;
        var links = new List<SceneSlappyLink>();
        var away = 0;
        foreach (var link in live.Links)
        {
            if (!ids.TryGetValue(link.Doer, out var doer) || !ids.TryGetValue(link.Other, out var other))
                away++;
            else if (new SceneSlappyLink(doer, other, link.Action, link.Kind, link.Options) is var kept && Problem(kept) is { } why)
                left.Add($"Skipped a Slappy & Grabby link: {why}.");
            else if (links.Count < MaxLinks)
                links.Add(kept);
        }
        if (away > 0)
            left.Add(away == 1 ? "1 Slappy & Grabby link is with an actor the scene doesn't include, so it isn't saved."
                : $"{away} Slappy & Grabby links are with actors the scene doesn't include, so they aren't saved.");
        var actors = new List<SceneSlappyActor>();
        foreach (var actor in live.Actors)
        {
            if (!ids.TryGetValue(actor.Actor, out var id))
                continue;
            var kept = new SceneSlappyActor(id, actor.Settings, actor.Crouch, actor.Animation);
            if (Problem(kept) is { } why)
                left.Add($"Skipped an actor's Slappy & Grabby settings: {why}.");
            else
                actors.Add(kept);
        }
        return links.Count == 0 && actors.Count == 0 ? null : new SceneSlappy(links, actors);
    }

    public static JsonObject Write(SceneSlappy slappy) => new()
    {
        ["Links"] = new JsonArray([.. slappy.Links.Select(link => (JsonNode)new JsonObject
        {
            ["Doer"] = link.Doer.ToString("D"), ["Other"] = link.Other.ToString("D"), ["Action"] = link.Action, ["Kind"] = link.Kind, ["Options"] = link.Options,
        })]),
        ["Actors"] = new JsonArray([.. slappy.Actors.Select(actor => (JsonNode)new JsonObject
        {
            ["Actor"] = actor.Actor.ToString("D"), ["Settings"] = actor.Settings, ["Crouch"] = actor.Crouch,
            ["Animation"] = actor.Animation is { } animation ? new JsonObject
            {
                ["Clips"] = new JsonArray([.. animation.Clips.Select(clip => (JsonNode)new JsonObject { ["Timeline"] = clip.Timeline, ["Time"] = clip.Time })]),
                ["Speed"] = animation.Speed, ["Paused"] = animation.Paused,
            } : null,
        })]),
    };

    /// <summary>
    /// The file's Slappy part, null for none (older files have none). What can't be read, and what names an actor not in <paramref name="actors"/>
    /// (one left out of the scene), is left out with a note.
    /// </summary>
    public static SceneSlappy? Read(JsonNode? node, IReadOnlySet<Guid> actors, List<string> left)
    {
        if (node == null)
            return null;
        if (node is not JsonObject root)
        {
            left.Add("Skipped the Slappy & Grabby links: they aren't an object.");
            return null;
        }
        var links = Items(root, "Links", "link", left, item => new SceneSlappyLink(IdOf(item, "Doer", actors), IdOf(item, "Other", actors), Text(item, "Action"), Text(item, "Kind"), Text(item, "Options")), Problem);
        var set = Items(root, "Actors", "actor's settings", left, item => new SceneSlappyActor(IdOf(item, "Actor", actors), Text(item, "Settings"), CameraRecords.Number(item, "Crouch"), AnimationOf(item["Animation"])), Problem);
        if (links.Count > MaxLinks)
        {
            left.Add($"Skipped {links.Count - MaxLinks} Slappy & Grabby links: a scene holds up to {MaxLinks}.");
            links.RemoveRange(MaxLinks, links.Count - MaxLinks);
        }
        return links.Count == 0 && set.Count == 0 ? null : new SceneSlappy(links, set);
    }

    private static List<T> Items<T>(JsonObject root, string key, string what, List<string> left, Func<JsonObject, T> read, Func<T, string?> problem)
    {
        var items = new List<T>();
        foreach (var node in root[key] as JsonArray ?? [])
        {
            try
            {
                var item = read(node as JsonObject ?? throw new InvalidDataException("it isn't an object"));
                items.Add(problem(item) is { } why ? throw new InvalidDataException(why) : item);
            }
            catch (Exception e) when (SceneRecords.Readable(e))
            {
                left.Add($"Skipped a Slappy & Grabby {what}: {e.Message.TrimEnd('.')}.");
            }
        }
        return items;
    }

    private static string? Problem(SceneSlappyLink link) =>
        string.IsNullOrWhiteSpace(link.Action) || link.Action.Length > SceneRecords.MaxText || link.Kind.Length > SceneRecords.MaxText ? "its action has no usable name"
        : JsonProblem(link.Options);

    private static string? Problem(SceneSlappyActor actor) =>
        JsonProblem(actor.Settings) ??
        (actor.Crouch is >= 0 and <= 10 ? null : "its crouch is invalid") ??
        (actor.Animation is not { } animation || animation.Clips.Count is 1 or 2 && animation.Clips.All(clip => clip.Timeline != 0 && clip.Time is >= 0 and < float.PositiveInfinity) &&
            animation.Speed is >= 0 and <= 4 ? null : "its animation is invalid");

    /// <summary>Why a JSON text of Slappy's can't be kept: longer than <see cref="MaxJson"/>, or neither empty nor an object.</summary>
    private static string? JsonProblem(string json) =>
        json.Length > MaxJson ? "its settings are too long" : json.Length > 0 && !SlappyFields.IsObject(json) ? "its settings can't be read" : null;

    private static SceneAnimation? AnimationOf(JsonNode? node) => node switch
    {
        null => null,
        JsonObject animation when animation["Clips"] is JsonArray clips => new SceneAnimation(
            [.. clips.Select(clip => new SceneClip((ushort)SceneRecords.Whole(clip ?? throw new InvalidDataException("Clips holds a null"), "Timeline", 1, ushort.MaxValue),
                CameraRecords.Number(clip, "Time")))],
            CameraRecords.Number(animation, "Speed"), CameraRecords.Required(animation, "Paused").GetValue<bool>()),
        _ => throw new InvalidDataException("Animation isn't an object with clips"),
    };

    private static string Text(JsonObject item, string name) => CameraRecords.Required(item, name).GetValue<string>();

    private static Guid IdOf(JsonObject item, string name, IReadOnlySet<Guid> actors) =>
        Guid.TryParseExact(Text(item, name), "D", out var id) && actors.Contains(id) ? id : throw new InvalidDataException("it names an actor that isn't in the scene");
}

/// <summary>
/// A loaded scene's Slappy setup put back through the IPC, a step a tick: each actor's settings and crouch, then the links with their options, each
/// once its actors are ready and tried again while Slappy has just not seen the actors yet, for <see cref="MaxTicks"/> at most. An actor without an
/// adult body is never ready, so nothing is asked for it. No game access: the offline tests compile this file.
/// </summary>
internal sealed class SlappyRestore
{
    /// <summary>The ticks an actor or a link is tried for: a look's redraw may still run, and Slappy sees a new actor a moment after it is drawn.</summary>
    public const int MaxTicks = 300;

    private sealed class Link(SceneSlappyLink scene, ActorId doer, ActorId other)
    {
        public readonly SceneSlappyLink Scene = scene;
        public readonly ActorId Doer = doer, Other = other;
        public SlappyLink? Added;
    }

    private sealed class Actor(SceneSlappyActor scene, ActorId id)
    {
        public readonly SceneSlappyActor Scene = scene;
        public readonly ActorId Id = id;
        // What Slappy took already, or there is none of.
        public bool Settings = scene.Settings.Length == 0, Crouch = scene.Crouch <= 0;
    }

    private readonly ISlappy slappy;
    private readonly Func<ActorId, bool> ready;
    private readonly List<Link> links = [];
    private readonly List<Actor> actors = [];
    private readonly List<SlappyLink> added = [];
    private int ticks, lost;

    public SlappyRestore(ISlappy slappy, SceneSlappy scene, IReadOnlyDictionary<Guid, ActorId> live, Func<ActorId, bool> ready)
    {
        this.slappy = slappy;
        this.ready = ready;
        foreach (var link in scene.Links)
            if (live.TryGetValue(link.Doer, out var doer) && live.TryGetValue(link.Other, out var other))
                links.Add(new Link(link, doer, other));
            else
                lost++;
        foreach (var actor in scene.Actors)
            if (live.TryGetValue(actor.Actor, out var id))
                actors.Add(new Actor(actor, id));
    }

    /// <summary>The links put on so far.</summary>
    public IReadOnlyList<SlappyLink> Added => added;

    /// <summary>What couldn't be put back; null when everything was.</summary>
    public string? Note => lost == 0 ? null : $"{lost} of the scene's Slappy & Grabby links and settings couldn't be put back.";

    /// <summary>Tries what is left; whether nothing is, or the time is up.</summary>
    public bool Step()
    {
        actors.RemoveAll(actor => ready(actor.Id) && Set(actor));
        links.RemoveAll(link => ready(link.Doer) && ready(link.Other) && Add(link));
        if (links.Count == 0 && actors.Count == 0)
            return true;
        if (++ticks < MaxTicks)
            return false;
        lost += links.Count + actors.Count;
        return true;
    }

    /// <summary>Asks for what Slappy hasn't taken yet, so one it won't take neither keeps the other off nor has it set again; whether both are on.</summary>
    private bool Set(Actor actor)
    {
        if (!actor.Settings)
            actor.Settings = slappy.SetActorSettings(actor.Id.ObjectIndex, actor.Scene.Settings);
        if (!actor.Crouch)
            actor.Crouch = slappy.SetCrouch(actor.Id.ObjectIndex, actor.Scene.Crouch);
        return actor.Settings && actor.Crouch;
    }

    /// <summary>Whether the link is done with: on with its options, or refused for good.</summary>
    private bool Add(Link link)
    {
        if (link.Added is not { } on)
        {
            var action = IndexOf(slappy.Actions(), link.Scene.Action);
            on = new SlappyLink(link.Doer.ObjectIndex, link.Other.ObjectIndex, action, Math.Max(0, IndexOf(slappy.Kinds(action), link.Scene.Kind)));
            // An action this Slappy doesn't have is refused for good.
            var answer = action < 0 ? SlappyAdded.InvalidArgument : slappy.AddLink(on);
            if (answer is SlappyAdded.NotInGPose or SlappyAdded.ActorRefused or SlappyAdded.Failed)
                return false;
            if (answer != SlappyAdded.Ok)
            {
                lost++;
                return true;
            }
            link.Added = on;
            added.Add(on);
        }
        // Scenes saved before may hold the options every link shares.
        var options = SlappyFields.OwnOptions(link.Scene.Options);
        return options.Length == 0 || slappy.SetLinkOptions(on, options);
    }

    private static int IndexOf(IReadOnlyList<string> names, string name)
    {
        for (var i = 0; i < names.Count; i++)
            if (names[i] == name)
                return i;
        return -1;
    }
}
