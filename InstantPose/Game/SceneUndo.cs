using System.Numerics;
using System.Runtime.InteropServices;
using InstantPose.Posing;

namespace InstantPose.Game;

// The scene's parts as SceneHistory reads them and puts them back, one class per area: the stage, studio set and void; the environment, house and
// festivals; the effects; the lights, props and their folders. No game access: the offline tests compile this file. Framework thread only.

/// <summary>
/// A light made here. Two states of a light on a bone are the same wherever it stands: the bone moves it, and the link holds its place.
/// <paramref name="Original"/> is the world light it was copied from, while that is kept hidden.
/// </summary>
internal sealed record SceneLightState(string Label, LightValues Values, bool Hidden, string? Gobo, string? Fixture, WorldLightSpot? Original, BoneLink? Link)
{
    public bool Equals(SceneLightState? other) =>
        other != null && Label == other.Label && Hidden == other.Hidden && Gobo == other.Gobo && Fixture == other.Fixture && Equals(Original, other.Original) &&
        Equals(Link, other.Link) && (Link == null ? Values : Values.With(other.Values, SceneObjectParts.LightPlace)) == other.Values;

    public override int GetHashCode() => Label.GetHashCode();
}

/// <summary>A prop placed here; as for a light, where the bone it is on puts it is no difference, but its scale is its own.</summary>
internal sealed record ScenePropState(string Label, PropModel Model, byte Stain0, byte Stain1, ActorTransform Transform, bool Hidden, BoneLink? Link, MinionChoice? Minion = null)
{
    public bool Equals(ScenePropState? other) =>
        other != null && Label == other.Label && Model == other.Model && Stain0 == other.Stain0 && Stain1 == other.Stain1 && Hidden == other.Hidden &&
        Minion == other.Minion && Equals(Link, other.Link) && (Link == null ? Transform : other.Transform with { Scale = Transform.Scale }) == other.Transform;

    public override int GetHashCode() => Label.GetHashCode();
}

/// <summary>A camera light's changed fields: the light the slot held, which fields, and their values (the rest 0).</summary>
internal sealed record SceneCameraLightState(nint Address, LightFields Touched, LightValues Values);

/// <summary>A lights or props folder, its children compared one by one.</summary>
internal sealed class SceneFolderComparer : IEqualityComparer<SceneTreeFolder>
{
    public bool Equals(SceneTreeFolder? a, SceneTreeFolder? b) =>
        a == null || b == null ? ReferenceEquals(a, b) : a with { Children = b.Children } == b && a.Children.SequenceEqual(b.Children);

    public int GetHashCode(SceneTreeFolder folder) => folder.Id.GetHashCode();
}

/// <summary>
/// The lights and props made here, the camera lights' changed fields, the world lights turned off, and the lights' and props' folders with their
/// centres. A studio set's and a stage's lights are theirs, so they are left out. A light or prop brought back gets its own id again, so the
/// folders, links and earlier steps that name it still do.
/// </summary>
/// <param name="heldBy">Why the light or prop is another GPose Together member's to edit now, or null.</param>
internal sealed class SceneObjectParts(LightList lights, PropSpawns props, SceneTree tree, LightSetupGroups groups, BoneLinkList links,
    Func<BoneLinkTarget, string?> heldBy) : ISceneParts
{
    /// <summary>The fields a bone link moves.</summary>
    public const LightFields LightPlace = LightFields.Position | LightFields.Rotation;

    /// <summary>How near, in metres, a world light must stand to where it was turned off to be the same one.</summary>
    private const float SamePlace = 0.01f;

    /// <summary>No actor: one that went, so its index and address never name the next actor there.</summary>
    private static readonly ActorId Gone = new(-1, 0);

    private static readonly HashSet<SceneGroup> Groups = [SceneGroup.Lights, SceneGroup.Props];

    public bool Settled => true;

    /// <summary>For <see cref="SceneHistory.Rewrite"/> when an actor goes: the value with a link to it pointing at no actor.</summary>
    public static object ForgetActor(object value, int objectIndex) => value switch
    {
        SceneLightState { Link: { } link } light when link.Actor.ObjectIndex == objectIndex => light with { Link = link with { Actor = Gone } },
        ScenePropState { Link: { } link } prop when link.Actor.ObjectIndex == objectIndex => prop with { Link = link with { Actor = Gone } },
        _ => value,
    };

    /// <summary>A member's link going on once its actor is here, maybe while you change the light or prop: only the link is theirs.</summary>
    public object? Absorbed(object mine, SceneChange change) => (mine, change.From, change.To) switch
    {
        (SceneLightState light, SceneLightState was, SceneLightState { Link: { } link } to) when was with { Link = link } == to => light with { Link = link },
        (ScenePropState prop, ScenePropState was, ScenePropState { Link: { } link } to) when was with { Link = link } == to => prop with { Link = link },
        _ => null,
    };

    public void Read(Dictionary<SceneKey, object> state)
    {
        var linked = links.Links;
        foreach (var light in lights.Views)
            if (!light.Unsaved && lights.Read(light.Id) is { } read)
                state[new SceneKey(ScenePart.Light, light.Id)] = new SceneLightState(light.Label, read.Values, light.Hidden, light.Gobo, light.Fixture,
                    light.Import is { } import ? new WorldLightSpot(import.Position, import.LightShape) : null, linked.GetValueOrDefault(BoneLinkTarget.Light(light.Id)));
        foreach (var prop in props.Views)
            state[new SceneKey(ScenePart.Prop, prop.Id)] = new ScenePropState(prop.Label, prop.Model, prop.Stain0, prop.Stain1, prop.Transform, prop.Hidden,
                linked.GetValueOrDefault(BoneLinkTarget.Prop(prop.Id)), prop.Minion);
        foreach (var camera in lights.CameraViews)
            if (camera.Touched != LightFields.None && camera.Address == camera.BaselineAddress && lights.ReadCamera(camera.Index) is { } read)
                state[new SceneKey(ScenePart.CameraLight, camera.Index)] =
                    new SceneCameraLightState(camera.Address, camera.Touched, default(LightValues).With(read.Values, camera.Touched));
        if (lights.WorldOff.Count > 0)
            state[new SceneKey(ScenePart.WorldLightsOff)] =
                new ValueList<(nint Address, Vector3 Position)>(lights.WorldOff.Select(off => (off.Key, off.Value.Position)).OrderBy(off => off.Key));
        // A light just deleted leaves its folder on the next tick: never kept as in it.
        var folders = tree.Folders.Where(folder => Groups.Contains(folder.Kind))
            .Select(folder => folder with { Children = [.. folder.Children.Where(child => child.IsFolder || Live(child.Item))] }).ToArray();
        if (folders.Length > 0)
            state[new SceneKey(ScenePart.Folders)] = new ValueList<SceneTreeFolder>(folders, new SceneFolderComparer());
        if (groups.All.Where(group => tree.Find(group.Key) != null).OrderBy(group => group.Key).ToArray() is { Length: > 0 } centres)
            state[new SceneKey(ScenePart.Centres)] = new ValueList<KeyValuePair<Guid, LightSetupGroup>>(centres);
    }

    /// <summary>
    /// The game's own changes: a link dropped because its actor went leaves the light or prop where it is; a world light let go is no longer the
    /// copy's, nor one turned off here; a camera light turned off, or replaced by the game, takes its changes with it.
    /// </summary>
    public void Rebase(Dictionary<SceneKey, object> kept, IReadOnlyDictionary<SceneKey, object> now)
    {
        foreach (var (key, value) in kept.ToArray())
        {
            var next = now.GetValueOrDefault(key);
            switch (value, next)
            {
                case (SceneLightState was, SceneLightState light):
                    if (was.Link is { } lost && light.Link == null && !links.Tracked(lost.Actor))
                        was = was with { Link = null, Values = was.Values.With(light.Values, LightPlace) };
                    if (was.Original != null && light.Original == null)
                        was = was with { Original = null };
                    kept[key] = was;
                    break;
                case (ScenePropState { Link: { } link } was, ScenePropState { Link: null } prop) when !links.Tracked(link.Actor):
                    kept[key] = was with { Link = null, Transform = prop.Transform with { Scale = was.Transform.Scale } };
                    break;
                case (ValueList<(nint Address, Vector3 Position)> was, _):
                    var held = was.Items.Where(off => lights.WorldOff.ContainsKey(off.Address) || !lights.WorldLetGo.Contains(off.Address)).ToArray();
                    if (held.Length == 0)
                        kept.Remove(key);
                    else
                        kept[key] = new ValueList<(nint Address, Vector3 Position)>(held);
                    break;
                case (SceneCameraLightState was, _) when lights.CameraViews[key.Id].Address != was.Address:
                    if (next == null)
                        kept.Remove(key);
                    else
                        kept[key] = next;
                    break;
            }
        }
    }

    public string? Refusal(SceneKey key) => key.Part switch
    {
        ScenePart.Light => heldBy(BoneLinkTarget.Light(key.Id)),
        ScenePart.Prop => heldBy(BoneLinkTarget.Prop(key.Id)),
        _ => null,
    };

    public string? Put(SceneChange change)
    {
        switch (change.Key.Part)
        {
            case ScenePart.Light:
                return PutLight(change.Key.Id, (SceneLightState?)change.From, (SceneLightState?)change.To);
            case ScenePart.Prop:
                return PutProp(change.Key.Id, (ScenePropState?)change.From, (ScenePropState?)change.To);
            case ScenePart.CameraLight:
                return PutCameraLight(change.Key.Id, (SceneCameraLightState?)change.To);
            case ScenePart.WorldLightsOff:
                return PutWorldLights(((ValueList<(nint Address, Vector3 Position)>?)change.To)?.Items ?? []);
            case ScenePart.Folders:
                tree.PutBack(((ValueList<SceneTreeFolder>?)change.To)?.Items ?? [], Groups, Live);
                return null;
            case ScenePart.Centres:
                groups.PutBack(((ValueList<KeyValuePair<Guid, LightSetupGroup>>?)change.To)?.Items ?? []);
                return null;
            default:
                return null;
        }
    }

    private string? PutLight(int id, SceneLightState? from, SceneLightState? to)
    {
        if (to == null)
            return lights.Has(id) ? lights.Delete(id) : null;
        var notes = new List<string?>();
        if (!lights.Has(id))
        {
            // Deleted since by something that made no step (another member).
            if (from != null)
                return $"{to.Label} is gone, so it was skipped.";
            var (made, problem) = lights.PutBack(id, to.Values, !to.Hidden, to.Label, to.Gobo, to.Fixture);
            if (made == null)
                return $"{to.Label} couldn't be put back: {problem}";
            notes.Add(problem);
            if (to.Original is { } original && lights.Adopt([(id, original)]).TryGetValue(id, out var why))
                notes.Add($"The world light {to.Label} was copied from is still on: {why}.");
        }
        else
        {
            var fields = from == null ? LightFields.All : from.Values.Differs(to.Values);
            // On a bone, the link places it; just off one, it goes back where it was.
            if (to.Link != null)
                fields &= ~LightPlace;
            else if (from?.Link != null)
                fields |= LightPlace;
            if (fields != LightFields.None)
                notes.Add(lights.Set(id, to.Values, fields));
            if (from?.Gobo != to.Gobo && lights.Find(id)?.Gobo != to.Gobo)
                notes.Add(to.Gobo is { } path ? lights.SetGobo(id, path) : lights.ClearGobo(id));
            if (from?.Fixture != to.Fixture)
                lights.NameFixture(id, to.Fixture);
            if (from?.Hidden != to.Hidden)
                notes.Add(lights.SetVisible(id, !to.Hidden));
        }
        notes.Add(PutLink(BoneLinkTarget.Light(id), to.Label, from?.Link, to.Link));
        return Joined(notes);
    }

    private string? PutProp(int id, ScenePropState? from, ScenePropState? to)
    {
        if (to == null)
            return props.Find(id) == null ? null : props.Delete(id);
        var notes = new List<string?>();
        if (props.Find(id) is not { } now)
        {
            if (from != null)
                return $"{to.Label} is gone, so it was skipped.";
            var (made, problem) = props.PutBack(id, to.Label, to.Model, to.Stain0, to.Stain1, to.Transform, to.Hidden, to.Minion);
            if (made == null)
                return $"{to.Label} couldn't be put back: {problem}";
            notes.Add(problem);
        }
        else
        {
            if (to.Minion != null && from?.Minion != to.Minion)
                notes.Add(props.SetOptions(id, to.Minion));
            else if (to.Minion == null && (from == null || from.Stain0 != to.Stain0 || from.Stain1 != to.Stain1))
                notes.Add(props.Restain(id, to.Stain0, to.Stain1));
            var place = to.Link == null ? to.Transform : now.Transform with { Scale = to.Transform.Scale };
            if (from == null || from.Link != null || from.Transform != to.Transform)
                notes.Add(props.SetTransform(id, place));
            if (from?.Hidden != to.Hidden)
                notes.Add(props.SetHidden(id, to.Hidden));
        }
        notes.Add(PutLink(BoneLinkTarget.Prop(id), to.Label, from?.Link, to.Link));
        return Joined(notes);
    }

    private string? PutLink(BoneLinkTarget target, string label, BoneLink? from, BoneLink? to)
    {
        if (Equals(from, to))
            return null;
        if (to == null)
        {
            links.Detach(target);
            return null;
        }
        return links.Restore(target, to.Actor, to.Bone, to.Offset, to.Turn) is { } why ? $"{label} couldn't be attached to {to.Bone} again: {why}" : null;
    }

    private string? PutCameraLight(int index, SceneCameraLightState? to)
    {
        var now = lights.CameraViews[index];
        if (to != null && now.Address != to.Address)
            return $"{now.Label} is now a different light, so it was skipped.";
        var release = now.Touched & ~(to?.Touched ?? LightFields.None);
        var note = release == LightFields.None ? null : lights.RestoreCamera(index, release);
        return to == null ? note : Joined([note, lights.SetCamera(index, to.Values, to.Touched)]);
    }

    /// <summary>Exactly these world lights turned off, each only while it still stands where it was turned off.</summary>
    private string? PutWorldLights(IReadOnlyList<(nint Address, Vector3 Position)> to)
    {
        var wanted = to.Select(off => off.Address).ToHashSet();
        string? on = null, off = null;
        if (lights.WorldOff.Keys.Where(address => !wanted.Contains(address)).ToArray() is { Length: > 0 } back)
            on = lights.SetWorldOnMany(back, true).Problem;
        if (to.Where(light => !lights.WorldOff.ContainsKey(light.Address)).ToArray() is { Length: > 0 } again)
        {
            var there = lights.WalkWorld().Lights.ToDictionary(light => light.Address, light => light.Values.Position);
            var same = again.Where(light => there.TryGetValue(light.Address, out var at) && Vector3.Distance(at, light.Position) <= SamePlace)
                .Select(light => light.Address).ToArray();
            off = same.Length == 0 ? "The world lights turned off before are gone." : lights.SetWorldOnMany(same, false).Problem;
        }
        return Joined([on, off]);
    }

    private bool Live(SceneItem item) => item.Kind switch
    {
        SceneItemKind.Light => lights.Has(item.Id),
        SceneItemKind.Prop => props.Find(item.Id) != null,
        _ => true,
    };

    private static string? Joined(IEnumerable<string?> notes) => string.Join(" ", notes.Where(note => note != null)) is { Length: > 0 } text ? text : null;
}

/// <summary>
/// The stage's state: the stage shown or waiting to be (<paramref name="Offset"/> null until it stands), its options, its duty sky's weather
/// (0 while none shows) and a generated stage's layers that are on.
/// </summary>
internal sealed record SceneStageState(string? Id, Vector3? Offset, float Radius, bool DutySky, bool DutyLights, bool Ground, bool IceFloor, byte SkyWeather,
    ValueList<int>? Layers)
{
    public bool Waiting => Id != null && Offset == null;
}

/// <summary>The studio set placed (null for none) and where, the variant choices and the matching lights.</summary>
internal sealed record SceneStudioState(string? Layout, Vector3 Position, float Yaw, ValueList<(string Group, string Option)> Choices, bool MatchingLights);

/// <summary>
/// The stage, the studio set and the void, put back through the calls the World editor makes. A stage whose files are read again shows some
/// ticks after its undo: the void and time it then changes are that undo's, no new step (<see cref="Rebase"/>).
/// </summary>
/// <param name="heldBy">Why another GPose Together member's control keeps you from changing the scene, or null.</param>
internal sealed class SceneSetParts(WorldStage stage, StudioSets studio, WorldVoid scenery, Func<string?> heldBy) : ISceneParts
{
    private const string Reason = "undo or redo";

    private static readonly SceneKey StageKey = new(ScenePart.Stage), StudioKey = new(ScenePart.Studio), VoidKey = new(ScenePart.Void), TimeKey = new(ScenePart.Time);

    public bool Settled => stage.PendingShow == null && stage.Sky.State is not (StageSkyState.Waiting or StageSkyState.Loading);

    public void Read(Dictionary<SceneKey, object> state)
    {
        state[StageKey] = new SceneStageState(stage.Scene?.Id ?? stage.PendingShow, stage.Scene == null ? null : stage.Offset, stage.Radius, stage.DutySky,
            stage.DutyLights, stage.Ground, stage.IceFloor, stage.Sky.State == StageSkyState.Shown ? stage.Sky.Weather : (byte)0,
            stage.Scene?.Layers is { } layers ? new ValueList<int>(On(layers)) : null);
        state[StudioKey] = new SceneStudioState(studio.Layout?.Name, studio.Origin?.Position ?? default, studio.Origin?.Yaw ?? 0,
            new ValueList<(string, string)>(studio.Catalog.Groups.Where(group => studio.Choice(group.Name) != null).Select(group => (group.Name, studio.Choice(group.Name)!))),
            studio.MatchingLights);
        if (scenery.On)
            state[VoidKey] = true;
    }

    public void Rebase(Dictionary<SceneKey, object> kept, IReadOnlyDictionary<SceneKey, object> now)
    {
        if (kept.GetValueOrDefault(StageKey) is not SceneStageState was || now.GetValueOrDefault(StageKey) is not SceneStageState stage)
            return;
        // It stands now, or couldn't be shown after all.
        if (was.Waiting && !stage.Waiting && (stage.Id == was.Id || stage.Id == null))
        {
            foreach (var key in new[] { StageKey, VoidKey, TimeKey })
            {
                if (now.TryGetValue(key, out var value))
                    kept[key] = value;
                else
                    kept.Remove(key);
            }
        }
        // The duty sky's file loaded and picked its weather, or it failed.
        else if (was.Id == stage.Id && was.DutySky && stage.DutySky && (was.SkyWeather == 0 || stage.SkyWeather == 0))
            kept[StageKey] = was with { SkyWeather = stage.SkyWeather };
    }

    public string? Refusal(SceneKey key) => key.Part is ScenePart.Stage or ScenePart.Studio or ScenePart.Void ? heldBy() : null;

    public string? Put(SceneChange change)
    {
        switch (change.Key.Part)
        {
            case ScenePart.Stage when change.To is SceneStageState to:
                return PutStage(to);
            case ScenePart.Studio when change.To is SceneStudioState to:
                return PutStudio(to);
            case ScenePart.Void when change.To == null:
                if (scenery.On)
                    scenery.Restore(Reason);
                return null;
            // A stage about to stand turns it on itself, and so off again with it.
            case ScenePart.Void:
                return scenery.On || stage.PendingShow != null ? null : scenery.Enable();
            default:
                return null;
        }
    }

    private string? PutStage(SceneStageState to)
    {
        if (stage.Scene?.Id != to.Id)
        {
            stage.CancelPending();
            if (stage.On)
                stage.Hide();
        }
        // The switches answer what a stage lacks ("This stage has no ground."), which is no failure here.
        if (stage.Radius != to.Radius)
            stage.SetRadius(to.Radius);
        if (stage.DutySky != to.DutySky)
            stage.SetDutySky(to.DutySky);
        if (stage.DutyLights != to.DutyLights)
            stage.SetDutyLights(to.DutyLights);
        if (stage.Ground != to.Ground)
            stage.SetGround(to.Ground);
        if (stage.IceFloor != to.IceFloor)
            stage.SetIceFloor(to.IceFloor);
        if (to.Id == null)
            return null;
        string? problem = null;
        if (to.Layers is { } wanted && StageIds.Territory(to.Id) is { } zone &&
            (stage.Scene?.Id == to.Id ? stage.Scene!.Layers : stage.LayersOf(zone, out _)) is { } layers && !On(layers).SequenceEqual(wanted.Items))
        {
            var defaults = layers.Select((layer, index) => layer.DefaultOn == wanted.Items.Contains(index)).All(same => same);
            problem = stage.SetLayers(zone, defaults ? null : wanted.Items.ToHashSet());
        }
        if (stage.Scene?.Id != to.Id)
            problem = stage.Request(to.Id, to.Offset, to.SkyWeather) is var shown && shown != WorldStage.Scanning ? shown ?? problem : problem;
        else
        {
            if (to.Offset is { } at)
                problem = stage.MoveTo(at) ?? problem;
            if (to.SkyWeather != 0 && stage.DutySky && stage.Scene?.Env != null && stage.Sky.Weather != to.SkyWeather)
                problem = stage.SetSkyWeather(to.SkyWeather) ?? problem;
        }
        return problem == null ? null : $"The stage couldn't be put back: {problem}";
    }

    private string? PutStudio(SceneStudioState to)
    {
        string? problem = null;
        if (to.Layout == null)
        {
            if (studio.Layout != null)
                studio.Clear(Reason);
        }
        else if (studio.Layout?.Name != to.Layout || studio.Origin != (to.Position, to.Yaw))
        {
            (var placed, problem) = studio.Place(to.Layout, (to.Position, to.Yaw));
            if (!placed)
                return $"The studio set couldn't be put back: {problem}";
        }
        var choices = to.Choices.Items.ToDictionary(choice => choice.Group, choice => choice.Option);
        foreach (var group in studio.Catalog.Groups)
            if (choices.GetValueOrDefault(group.Name) is var option && studio.Choice(group.Name) != option)
                problem = studio.SetChoice(group.Name, option) ?? problem;
        return studio.SetMatchingLights(to.MatchingLights) ?? problem;
    }

    private static IEnumerable<int> On(IReadOnlyList<StageLayer> layers) => layers.Select((layer, index) => (layer, index)).Where(each => each.layer.On).Select(each => each.index);
}

/// <summary>The environment sections that are on and what they hold; the others' values don't count.</summary>
internal sealed class SceneSectionsState : IEquatable<SceneSectionsState>
{
    private readonly EnvLayout values;

    public SceneSectionsState(WorldParts on, in EnvLayout values)
    {
        On = on;
        EnvSections.Copy(ref this.values, values, on);
    }

    public WorldParts On { get; }

    public ref readonly EnvLayout Values => ref values;

    public bool Equals(SceneSectionsState? other) => other != null && On == other.On && Bytes(values).SequenceEqual(Bytes(other.values));

    public override bool Equals(object? other) => Equals(other as SceneSectionsState);

    public override int GetHashCode() => (int)On;

    private static ReadOnlySpan<byte> Bytes(in EnvLayout values) => MemoryMarshal.AsBytes(new ReadOnlySpan<EnvLayout>(in values));
}

/// <summary>The house's brightness and SSAO as set, each null while it is the house's own.</summary>
internal sealed record SceneHousingState(float? Brightness, bool? Ssao);

/// <summary>The time and weather locks, the environment sections, the water, the house, Darken surroundings and the festivals.</summary>
/// <param name="heldBy">Why another GPose Together member's control keeps you from changing the scene, or null; the house and the festivals aren't shared.</param>
internal sealed class SceneWorldParts(WorldLocks locks, WorldSectionEdits sections, WorldWaterHousing water, DarkenSurroundings darken,
    WorldFestivalEdits festivals, Func<string?> heldBy) : ISceneParts
{
    private const string Reason = "undo or redo";

    public bool Settled => true;

    public void Read(Dictionary<SceneKey, object> state)
    {
        void Add(ScenePart part, object? value)
        {
            if (value != null)
                state[new SceneKey(part)] = value;
        }
        Add(ScenePart.Time, locks.HeldTime);
        Add(ScenePart.Weather, locks.HeldWeather);
        Add(ScenePart.Sections, sections.On is var on and not WorldParts.None ? new SceneSectionsState(on, sections.Values) : null);
        Add(ScenePart.Water, water.WaterFrozen ? true : null);
        if (water.HousingTouched is var touched and not WorldParts.None)
            Add(ScenePart.Housing, new SceneHousingState((touched & WorldParts.Brightness) != 0 ? water.BrightnessTarget : null, (touched & WorldParts.Ssao) != 0 ? water.Ssao : null));
        Add(ScenePart.Darken, darken.Save());
        Add(ScenePart.Festivals, festivals.Changed && festivals.Slots is { } slots ? new ValueList<WorldFestival>(slots) : null);
    }

    public void Rebase(Dictionary<SceneKey, object> kept, IReadOnlyDictionary<SceneKey, object> now)
    {
    }

    public string? Refusal(SceneKey key) =>
        key.Part is ScenePart.Time or ScenePart.Weather or ScenePart.Sections or ScenePart.Water or ScenePart.Darken ? heldBy() : null;

    public string? Put(SceneChange change)
    {
        switch (change.Key.Part)
        {
            case ScenePart.Time when change.To is long time:
                return locks.SetTime(time);
            case ScenePart.Time:
                if (locks.TimeLocked)
                    locks.ReleaseTime(Reason);
                return null;
            case ScenePart.Weather when change.To is byte weather:
                return locks.SetWeather(weather);
            case ScenePart.Weather:
                if (locks.WeatherLocked)
                    locks.ReleaseWeather(Reason);
                return null;
            case ScenePart.Sections:
                return change.To is SceneSectionsState to ? sections.Put(to.On, to.Values, Reason) : sections.Put(WorldParts.None, default, Reason);
            case ScenePart.Water when change.To != null:
                return water.Freeze();
            case ScenePart.Water:
                water.Unfreeze(Reason);
                return null;
            case ScenePart.Housing:
                return PutHousing(change.To as SceneHousingState ?? new SceneHousingState(null, null));
            case ScenePart.Darken:
                darken.Put(change.To as DarkenState);
                return null;
            case ScenePart.Festivals when change.To is ValueList<WorldFestival> slots:
                return festivals.Set([.. slots.Items.Where(slot => slot.Id != 0)]);
            case ScenePart.Festivals:
                festivals.Release(Reason);
                return null;
            default:
                return null;
        }
    }

    private string? PutHousing(SceneHousingState to)
    {
        var release = (to.Brightness == null ? WorldParts.Brightness : WorldParts.None) | (to.Ssao == null ? WorldParts.Ssao : WorldParts.None);
        if ((water.HousingTouched & release) is var back and not WorldParts.None)
            water.ReleaseHousing(Reason, back);
        var problem = to.Brightness is { } brightness && (water.BrightnessTarget != brightness || (water.HousingTouched & WorldParts.Brightness) == 0)
            ? water.SetBrightness(brightness)
            : null;
        return to.Ssao is { } ssao && (water.Ssao != ssao || (water.HousingTouched & WorldParts.Ssao) == 0) ? water.SetSsao(ssao) ?? problem : problem;
    }
}

/// <summary>The shader lights' settings, their lights compared one by one.</summary>
internal sealed class SceneShaderLightsState(ShaderLightsSettings settings) : IEquatable<SceneShaderLightsState>
{
    public ShaderLightsSettings Settings { get; } = settings;

    public bool Equals(SceneShaderLightsState? other) =>
        other != null && Settings with { Lights = other.Settings.Lights } == other.Settings && Settings.Lights.SequenceEqual(other.Settings.Lights);

    public override bool Equals(object? other) => Equals(other as SceneShaderLightsState);

    public override int GetHashCode() => Settings.Lights.Length;
}

/// <summary>The effects' settings, each effect its own key; the bypass is a viewing aid and makes no step.</summary>
/// <param name="heldBy">Why another GPose Together member's control keeps you from changing the scene, or null: for the fog and the shader lights, which are shared.</param>
internal sealed class SceneEffectParts(PostFxController effects, Func<string?> heldBy) : ISceneParts
{
    private readonly (Func<object> Read, Func<object, string?> Put, bool Shared)[] settings =
    [
        (() => effects.DepthLighting, value => effects.SetDepthLighting((DepthLightingSettings)value), false),
        (() => effects.Backdrop, value => effects.SetBackdrop((BackdropSettings)value), false),
        (() => effects.HeightFog, value => effects.SetHeightFog((HeightFogSettings)value), true),
        (() => effects.Particles, value => effects.SetParticles((ParticleSettings)value), false),
        (() => effects.GodRays, value => effects.SetGodRays((GodRaySettings)value), false),
        (() => effects.BloomFlare, value => effects.SetBloomFlare((BloomFlareSettings)value), false),
        (() => effects.BokehDof, value => effects.SetDof((DofSettings)value), false),
        (() => effects.ColorGrade, value => effects.SetColorGrade((ColorGradeSettings)value), false),
        (() => effects.EngineHooks, value => effects.SetEngineHooks((EngineHooksSettings)value), false),
        (() => new SceneShaderLightsState(effects.ShaderLights), value => effects.SetShaderLights(((SceneShaderLightsState)value).Settings), true),
        (() => effects.Ssgi, value => effects.SetSsgi((SsgiSettings)value), false),
        (() => effects.DropShadow, value => effects.SetDropShadow((DropShadowSettings)value), false),
    ];

    public bool Settled => true;

    public void Read(Dictionary<SceneKey, object> state)
    {
        for (var i = 0; i < settings.Length; i++)
            state[new SceneKey(ScenePart.Effect, i)] = settings[i].Read();
    }

    public void Rebase(Dictionary<SceneKey, object> kept, IReadOnlyDictionary<SceneKey, object> now)
    {
    }

    public string? Refusal(SceneKey key) => key.Part == ScenePart.Effect && settings[key.Id].Shared ? heldBy() : null;

    public string? Put(SceneChange change)
    {
        // Anything but the GPose refusal is the hooks' draw problem, which the Effects page shows: the settings are set all the same.
        if (change.Key.Part == ScenePart.Effect && change.To is { } to && settings[change.Key.Id].Put(to) == PostFxController.NotInGPose)
            return PostFxController.NotInGPose;
        return null;
    }
}
