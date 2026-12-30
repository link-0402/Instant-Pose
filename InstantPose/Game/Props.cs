using System.Numerics;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// A weapon or tool model, as the game's <c>WeaponModelId</c> holds it: the model set (<c>Id</c>, bits 0 to 15), the secondary id (the weapon's
/// body, <c>Type</c>, bits 16 to 31) and the variant (bits 32 to 47); the stains (bits 48 to 63) are kept apart.
/// </summary>
internal readonly record struct PropModel(ushort Set, ushort Secondary, ushort Variant)
{
    /// <summary>The ids packed as the game packs them, without stains: an Item sheet's <c>ModelMain</c> or <c>ModelSub</c> for a weapon.</summary>
    public ulong Value => Set | (ulong)Secondary << 16 | (ulong)Variant << 32;

    /// <summary>A packed weapon model id, its stains (the top 16 bits) left out.</summary>
    public static PropModel FromValue(ulong value) => new((ushort)value, (ushort)(value >> 16), (ushort)(value >> 32));

    /// <summary>Model set 0 is no model.</summary>
    public bool IsEmpty => Set == 0;

    public override string ToString() => $"{Set}, {Secondary}, {Variant}";
}

/// <summary>What the game holds for a prop now: its model and stains, its transparency (0 shown, Brio's hide is 1) and its place, turn and scale.</summary>
internal readonly record struct PropRead(PropModel Model, byte Stain0, byte Stain1, float Transparency, ActorTransform Transform)
{
    public bool Visible => !(Transparency > 0f);
}

/// <summary>
/// The game calls a prop makes (<c>PropGame</c>). Every call but <see cref="Create"/> first checks the address is a prop this game made and
/// still holds (<see cref="Alive"/>), and does nothing, returning false or null, when it isn't. Framework thread only.
/// </summary>
internal interface IPropGame
{
    bool InGPose { get; }

    /// <summary>The game is shutting down (Dalamud's <c>IsFrameworkUnloading</c>): its scene goes with it, so no prop is touched.</summary>
    bool Unloading { get; }

    /// <summary>Where your GPose character (object 201) is drawn, or null when it isn't there.</summary>
    Vector3? YourSpot { get; }

    /// <summary>Where the GPose camera is, or null when it can't be read.</summary>
    Vector3? CameraSpot { get; }

    /// <summary>Makes a weapon model in the world at the transform, drawn; its address, or 0 with why not. A failure part way leaves nothing.</summary>
    (nint Address, string? Problem) Create(PropModel model, byte stain0, byte stain1, ActorTransform transform);

    /// <summary>Whether the address is a prop this game made that the world still holds.</summary>
    bool Alive(nint address);

    bool SetTransform(nint address, ActorTransform transform);

    /// <summary>Builds the prop again with the model and stains (the game takes stains only at a build), then puts its transform and its hidden state back.</summary>
    bool Reload(nint address, PropModel model, byte stain0, byte stain1, ActorTransform transform, bool hidden);

    bool SetHidden(nint address, bool hidden);

    /// <summary>Takes the prop out of the world and frees it; nothing when it isn't alive.</summary>
    void Destroy(nint address);

    /// <summary>The prop as the game holds it now, or null when it isn't alive.</summary>
    PropRead? Read(nint address);
}

/// <summary>
/// A prop as the list shows it: its id (never another prop's in the session; an undo that brings the prop back gives it its own again), its label, model, stains, transform and hidden state as Instant Pose
/// set them, its game address (an identity key only), and whether a restain waits for the next frame step.
/// </summary>
internal sealed record PropView(int Id, string Label, PropModel Model, byte Stain0, byte Stain1, ActorTransform Transform, bool Hidden, nint Address, bool Reloading,
    MinionChoice? Minion = null, string? Problem = null);

/// <summary>
/// The props Instant Pose placed in the GPose scene: weapon and tool models with no game object, Brio's prop objects
/// (<c>Game/WorldObjects/Objects/BrioPropObject.cs</c> and <c>Game/WorldObjects/WorldObjectService.cs</c>, GPL-3.0). Each is made at your GPose
/// character's spot with no turn and scale 1, moved, restained (the game builds it again on the next frame step, as Brio's dirty reload does),
/// hidden, duplicated (the same model, stains and transform, as Brio's Clone, so it sits on its source until moved), and destroyed. Only props in
/// this list are ever touched, each only while the game still holds it (<see cref="IPropGame.Alive"/>); one gone by itself is forgotten with no
/// call. All are destroyed when GPose ends, on the first frame step outside GPose, and on unload, but for a game shutting down, whose scene goes
/// with it (Brio skips its destroy then too). Transform changes aren't pose edits: their undo steps are the scene's (<see cref="SceneHistory"/>). No game access: the offline tests
/// compile this file. Framework thread only.
/// </summary>
internal sealed class PropSpawns(IPropGame game, Action<string>? warn = null, IMinionGame? minions = null)
{
    /// <summary>The most props at once: each is a whole weapon model with its skeleton.</summary>
    public const int MaxProps = 50;

    public const string NotInGPose = "Enter GPose to place a prop.";
    public const string NoModel = "Pick a model.";
    public const string Full = "You've reached the prop limit. Delete a prop first.";

    private readonly List<Prop> props = [];
    private int nextId = 1;

    private sealed class Prop(int id, string label, PropModel model, byte stain0, byte stain1, ActorTransform transform, nint address)
    {
        public readonly int Id = id;
        public readonly string Label = label;
        public readonly PropModel Model = model;
        public readonly nint Address = address;
        public MinionInstance? Minion;
        public byte Stain0 = stain0;
        public byte Stain1 = stain1;
        public ActorTransform Transform = transform;
        public bool Hidden;
        // Restained since the last frame step: the step builds it again.
        public bool Dirty;
    }

    public int Count => props.Count;

    public IReadOnlyList<PropView> Views => [.. props.Select(View)];

    public PropView? Find(int id) => Get(id) is { } prop ? View(prop) : null;

    /// <summary>The prop as the game holds it now, or null when it is gone or unknown.</summary>
    public PropRead? Read(int id) => Get(id) is { Minion: null } prop ? game.Read(prop.Address) : null;

    public MinionLoad? Loaded(int id) => Get(id)?.Minion?.Loaded;

    public void Retry(int id) => Get(id)?.Minion?.Retry();

    /// <summary>
    /// Places the model at your GPose character's drawn spot, with no turn and scale 1 (Brio's <c>SpawnPropInternal</c>), with the stains and
    /// <paramref name="label"/> (the model's ids when none). The prop, or null with why not.
    /// </summary>
    public (PropView? Prop, string? Problem) Add(PropModel model, byte stain0 = 0, byte stain1 = 0, string? label = null, MinionChoice? minion = null)
    {
        if (!game.InGPose)
            return (null, NotInGPose);
        if (model.IsEmpty && minion == null)
            return (null, NoModel);
        if (game.YourSpot is not { } spot)
            return (null, "Your character isn't loaded, so the prop can't be placed.");
        return Make(model, stain0, stain1, new ActorTransform(spot, Quaternion.Identity, Vector3.One), label, minion);
    }

    /// <summary>Local placement or clone. Keep separate copies distinguishable. Scene and lobby restores keep the label they received.</summary>
    public (PropView? Prop, string? Problem) PlaceMinion(MinionChoice choice, string label, ActorTransform transform)
    {
        if (!game.InGPose)
            return (null, NotInGPose);
        if (!transform.IsValid || !choice.Valid())
            return (null, "Invalid minion prop.");
        if (label.Length > PropRecords.MaxLabel)
            label = choice.Source.Name;
        var name = label;
        for (var copy = 2; props.Any(prop => prop.Label == name); copy++)
        {
            var suffix = $" ({copy})";
            name = label[..Math.Min(label.Length, PropRecords.MaxLabel - suffix.Length)] + suffix;
        }
        return Make(default, 0, 0, transform.Normalized(), name, choice);
    }

    /// <summary>A new prop with the same model, appearance and transform as the prop (Brio's <c>Clone</c>), shown. The new prop, or null with why not.</summary>
    public (PropView? Prop, string? Problem) Duplicate(int id)
    {
        if (!game.InGPose)
            return (null, NotInGPose);
        if (Live(id, out var problem) is not { } source)
            return (null, problem);
        return source.Minion is { } minion ? PlaceMinion(minion.Choice, source.Label, source.Transform)
            : Make(source.Model, source.Stain0, source.Stain1, source.Transform, source.Label, null);
    }

    /// <summary>
    /// A prop deleted before made again under its own <paramref name="id"/> (undo and redo) at the transform, hidden or shown, at its old place in
    /// the list. The prop, or null with why not; one made that couldn't be hidden comes with that problem.
    /// </summary>
    public (PropView? Prop, string? Problem) PutBack(int id, string label, PropModel model, byte stain0, byte stain1, ActorTransform transform, bool hidden,
        MinionChoice? minion = null)
    {
        if (!game.InGPose)
            return (null, NotInGPose);
        if (Get(id) != null)
            return (null, $"Prop {id} is still there.");
        var (made, problem) = Make(model, stain0, stain1, transform, label, minion, id);
        if (made != null && hidden)
            problem = SetHidden(id, true);
        return (made == null ? null : Find(id), problem);
    }

    private (PropView? Prop, string? Problem) Make(PropModel model, byte stain0, byte stain1, ActorTransform transform, string? label, MinionChoice? minion, int? back = null)
    {
        if (props.Count >= MaxProps)
            return (null, Full);
        nint address = 0;
        if (minion != null)
        {
            if (model != default || stain0 != 0 || stain1 != 0 || !minion.Valid())
                return (null, "Invalid minion prop.");
            label ??= minion.Source.Name;
        }
        else
        {
            try
            {
                string? problem;
                (address, problem) = game.Create(model, stain0, stain1, transform);
                if (address == 0)
                    return (null, problem ?? $"Couldn't create model {model}.");
            }
            catch (Exception e)
            {
                return (null, $"Couldn't create the prop: {e.Message}");
            }
        }
        var prop = new Prop(back ?? nextId++, string.IsNullOrWhiteSpace(label) ? $"Model {model}" : label.Trim(), model, stain0, stain1, transform, address);
        if (minion != null)
            prop.Minion = new MinionInstance(minions, minion, warn);
        var next = props.FindIndex(other => other.Id > prop.Id);
        props.Insert(next < 0 ? props.Count : next, prop);
        return (View(prop), null);
    }

    public string? SetOptions(int id, MinionChoice choice)
    {
        if (!game.InGPose)
            return NotInGPose;
        if (Get(id)?.Minion is not { } minion || choice.Source != minion.Choice.Source || !choice.Valid())
            return "These options don't match this minion prop.";
        minion.Change(choice);
        return null;
    }

    public void Late()
    {
        foreach (var prop in props)
            prop.Minion?.Place(prop.Transform);
    }

    /// <summary>Gives the prop other stains; the next frame step builds it again with them. Why not, or null.</summary>
    public string? Restain(int id, byte stain0, byte stain1)
    {
        if (!game.InGPose)
            return NotInGPose;
        if (Live(id, out var problem) is not { } prop)
            return problem;
        if (prop.Minion != null)
            return "Use the minion mod's options to change its appearance.";
        if (prop.Stain0 == stain0 && prop.Stain1 == stain1)
            return null;
        prop.Stain0 = stain0;
        prop.Stain1 = stain1;
        prop.Dirty = true;
        return null;
    }

    /// <summary>Puts the prop at the transform at once. Why not, or null.</summary>
    public string? SetTransform(int id, ActorTransform transform)
    {
        if (!game.InGPose)
            return NotInGPose;
        if (!transform.IsValid)
            return "Invalid transform: a value isn't a number, or the rotation or scale is zero.";
        if (Live(id, out var problem) is not { } prop)
            return problem;
        transform = transform.Normalized();
        if (prop.Minion != null)
            prop.Minion.Place(transform);
        else if (!Call(prop, () => game.SetTransform(prop.Address, transform), "move it", out problem))
            return problem;
        prop.Transform = transform;
        return null;
    }

    /// <summary>Hides the prop (Brio's transparency 1) or shows it. Why not, or null.</summary>
    public string? SetHidden(int id, bool hidden)
    {
        if (!game.InGPose)
            return NotInGPose;
        if (Live(id, out var problem) is not { } prop)
            return problem;
        if (prop.Minion != null)
        {
            if (hidden)
                prop.Minion.Release();
        }
        else if (!Call(prop, () => game.SetHidden(prop.Address, hidden), hidden ? "hide it" : "show it", out problem))
            return problem;
        prop.Hidden = hidden;
        return null;
    }

    /// <summary>Puts the prop where your GPose character is drawn, its turn and scale kept. Why not, or null.</summary>
    public string? MoveToYou(int id)
    {
        if (Get(id) is not { } prop)
            return Unknown(id);
        if (game.YourSpot is not { } spot)
            return "Your character isn't loaded.";
        return SetTransform(id, prop.Transform with { Position = spot });
    }

    /// <summary>Puts the prop under the GPose camera at its own height (<see cref="ActorRules.UnderCamera"/>, as an actor's Move to camera), its turn and scale kept. Why not, or null.</summary>
    public string? MoveToCamera(int id)
    {
        if (Get(id) is not { } prop)
            return Unknown(id);
        if (game.CameraSpot is not { } eye)
            return "Couldn't read the camera.";
        return SetTransform(id, prop.Transform with { Position = ActorRules.UnderCamera(prop.Transform.Position, eye) });
    }

    /// <summary>Destroys the prop. Why not, or null.</summary>
    public string? Delete(int id)
    {
        if (Get(id) is not { } prop)
            return Unknown(id);
        Destroy(prop);
        return null;
    }

    /// <summary>
    /// Destroys every prop, newest first: GPose ended, the plugin unloads, or delete all. While the game shuts down they are only forgotten (its
    /// scene goes with it). How many.
    /// </summary>
    public int DeleteAll()
    {
        var count = props.Count;
        if (count > 0 && game.Unloading)
        {
            props.Clear();
            warn?.Invoke($"The game is shutting down: {count} {(count == 1 ? "prop was" : "props were")} left to it.");
            return count;
        }
        while (props.Count > 0)
            Destroy(props[^1]);
        return count;
    }

    /// <summary>
    /// Each frame, after the actors' step. Out of GPose, destroys every prop left (the GPose-end destroy may not have run). In GPose, forgets props
    /// gone by themselves and builds a restained one again (Brio's per-frame dirty reload); one whose build fails is destroyed.
    /// </summary>
    public void Step()
    {
        if (!game.InGPose)
        {
            if (props.Count > 0)
                DeleteAll();
            return;
        }
        for (var i = props.Count - 1; i >= 0; i--)
        {
            var prop = props[i];
            if (prop.Minion != null)
            {
                if (!prop.Hidden)
                    prop.Minion.Step(prop.Transform);
                continue;
            }
            if (!game.Alive(prop.Address))
            {
                Lose(prop, "the game no longer holds it");
                continue;
            }
            if (!prop.Dirty)
                continue;
            prop.Dirty = false;
            if (!Call(prop, () => game.Reload(prop.Address, prop.Model, prop.Stain0, prop.Stain1, prop.Transform, prop.Hidden), "change its dye", out var problem))
            {
                warn?.Invoke($"Prop {prop.Id} ({prop.Label}): {problem}; it was destroyed.");
                if (props.Contains(prop))
                    Destroy(prop);
            }
        }
    }

    /// <summary>The prop while the game still holds it; one gone is forgotten. Null with why.</summary>
    private Prop? Live(int id, out string? problem)
    {
        problem = null;
        if (Get(id) is not { } prop)
        {
            problem = Unknown(id);
            return null;
        }
        if (prop.Minion != null || game.Alive(prop.Address))
            return prop;
        Lose(prop, "the game no longer holds it");
        problem = $"{prop.Label} is gone.";
        return null;
    }

    /// <summary>Runs a game call on the prop: false, with why, when the game no longer holds it (it is forgotten) or the call throws.</summary>
    private bool Call(Prop prop, Func<bool> call, string what, out string? problem)
    {
        problem = null;
        try
        {
            if (call())
                return true;
        }
        catch (Exception e)
        {
            problem = $"Couldn't {what}: {e.Message}";
            warn?.Invoke($"Prop {prop.Id} ({prop.Label}): {problem}");
            return false;
        }
        Lose(prop, $"the game no longer held it (tried to {what})");
        problem = $"{prop.Label} is gone.";
        return false;
    }

    /// <summary>Stops keeping the prop first, then destroys it; a throw is reported and the rest goes on.</summary>
    private void Destroy(Prop prop)
    {
        props.Remove(prop);
        try
        {
            if (prop.Minion != null)
                prop.Minion.Release();
            else
                game.Destroy(prop.Address);
        }
        catch (Exception e)
        {
            warn?.Invoke($"Prop {prop.Id} ({prop.Label}): the destroy failed: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>A prop gone by itself: forgotten with no game call, as its address may hold something else now.</summary>
    private void Lose(Prop prop, string why)
    {
        props.Remove(prop);
        warn?.Invoke($"Prop {prop.Id} ({prop.Label}) went by itself ({why}).");
    }

    private Prop? Get(int id) => props.FirstOrDefault(prop => prop.Id == id);

    private static string Unknown(int id) => $"Prop {id} doesn't exist.";

    private static PropView View(Prop prop) =>
        new(prop.Id, prop.Label, prop.Model, prop.Stain0, prop.Stain1, prop.Transform, prop.Hidden, prop.Address,
            prop.Dirty || !prop.Hidden && prop.Minion is { Loading: true }, prop.Minion?.Choice, prop.Minion?.Problem);
}
