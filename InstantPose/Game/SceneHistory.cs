namespace InstantPose.Game;

/// <summary>The parts of the scene the scene history keeps, in the order an undo puts them back: what a later part stands on comes first.</summary>
internal enum ScenePart
{
    /// <summary>First: showing or removing a stage also changes the void and the time.</summary>
    Stage,
    Studio,
    Void,
    Time,
    Weather,
    Sections,
    Water,
    Housing,
    /// <summary>After the sections and the house, whose values its state has to match.</summary>
    Darken,
    Festivals,
    Effect,
    Light,
    Prop,
    CameraLight,
    WorldLightsOff,
    /// <summary>After the lights and props, which folders hold.</summary>
    Folders,
    Centres,
}

/// <summary>One thing the scene history keeps: a part, and which one of it (a light's or prop's id, a camera light's slot, an effect's place in the list).</summary>
internal readonly record struct SceneKey(ScenePart Part, int Id = 0);

/// <summary>One thing a step changed, from one value to another; null where it wasn't there (no such light, the time not locked).</summary>
internal readonly record struct SceneChange(SceneKey Key, object? From, object? To)
{
    public SceneChange Reversed => new(Key, To, From);
}

/// <summary>A list compared by its items, for the values the scene history keeps.</summary>
internal sealed class ValueList<T>(IEnumerable<T> items, IEqualityComparer<T>? comparer = null) : IEquatable<ValueList<T>>
{
    public IReadOnlyList<T> Items { get; } = [.. items];

    public bool Equals(ValueList<T>? other) => other != null && Items.SequenceEqual(other.Items, comparer);

    public override bool Equals(object? other) => Equals(other as ValueList<T>);

    public override int GetHashCode() => Items.Count;
}

/// <summary>
/// Some of the scene's parts as the history reads them and puts them back (<c>SceneUndo.cs</c>). A value never changes once read and is compared
/// by <see cref="object.Equals(object)"/>. Framework thread only.
/// </summary>
internal interface ISceneParts
{
    /// <summary>False while a change is still under way (a stage's files being read), so no step is made of half of it.</summary>
    bool Settled { get; }

    /// <summary>Adds each part's value now to <paramref name="state"/>; a part with nothing to keep has no key.</summary>
    void Read(Dictionary<SceneKey, object> state);

    /// <summary>
    /// Takes over into <paramref name="kept"/>, the values the last step left, what the game changed by itself up to <paramref name="now"/>: only
    /// the rest of the difference is the user's and makes a step.
    /// </summary>
    void Rebase(Dictionary<SceneKey, object> kept, IReadOnlyDictionary<SceneKey, object> now);

    /// <summary>
    /// What <paramref name="mine"/>, a kept value, becomes with another member's <paramref name="change"/> where only part of it is theirs, so a
    /// change of yours to the same thing still makes its step; null when all of it is.
    /// </summary>
    object? Absorbed(object mine, SceneChange change) => null;

    /// <summary>Why the thing can't be changed now (another GPose Together member holds it), or null. A step refused stays.</summary>
    string? Refusal(SceneKey key);

    /// <summary>Puts one thing from one value to another; nothing for another's part. What didn't work, or null.</summary>
    string? Put(SceneChange change);
}

/// <summary>
/// Undo and redo for the scene (lights, props, their folders, the world and the effects), apart from the pose's (<c>PoseHistory</c>) and the
/// cameras' (<see cref="CameraHistory"/>). There are dozens of places that change the scene (the panels, the game view's handles, folders,
/// presets, the Bridge), so none of them pushes a step: the history reads the scene and compares it with what the last step left.
/// <list type="bullet">
/// <item>A step is made once the mouse is up, no control is held and the scene has stood still for <see cref="SettleTime"/>
/// (<see cref="Tick"/>), or right before an undo or redo (<see cref="Commit"/>): one drag, preset or button is one step. It holds only the
/// things that changed, each with its value before and after, so putting it back leaves everything else alone.</item>
/// <item>Not a step: what the game changed by itself (<see cref="ISceneParts.Rebase"/>) and what another GPose Together member changed
/// (<see cref="Absorb"/>).</item>
/// <item>An undo is refused as a whole, the step kept, while one of its things is held by another member. Anything that can't be put back for
/// good (its actor is gone, the game refused) is said and skipped, and the step moves on, so the history never blocks.</item>
/// <item>Putting one thing back can change another (a stage sets the time and hides the zone): what the step didn't name goes back to what
/// it was.</item>
/// </list>
/// Session only: cleared when GPose ends, on a zone change and logout, and by a scene load (<see cref="Clear"/>). No game access: the offline
/// tests compile this file. Framework thread only.
/// </summary>
/// <param name="clock">Milliseconds; <see cref="Environment.TickCount64"/> without it.</param>
internal sealed class SceneHistory(IReadOnlyList<ISceneParts> parts, Func<bool> gposing, Action<string>? warn = null, Func<long>? clock = null)
{
    /// <summary>The most steps kept.</summary>
    public const int Limit = 50;

    /// <summary>How long, in milliseconds, the scene must stand still before its change becomes a step.</summary>
    public const long SettleTime = 300;

    /// <summary>How often, in milliseconds, <see cref="Tick"/> reads the scene.</summary>
    private const long ReadEvery = 100;

    public const string NotInGPose = "Enter GPose to undo scene changes.";
    public const string NothingToUndo = "Nothing to undo.";
    public const string NothingToRedo = "Nothing to redo.";

    private readonly Func<long> clock = clock ?? (() => Environment.TickCount64);
    private readonly List<SceneChange[]> undo = [];
    private readonly List<SceneChange[]> redo = [];
    // What the last step (or the first read) left; null until the first read.
    private Dictionary<SceneKey, object>? kept;
    // The changed scene last read, waiting to stand still, and since when.
    private Dictionary<SceneKey, object>? seen;
    private long seenAt;
    private long readAt = long.MinValue / 2;
    private bool pending;
    private int moves;
    // Within Absorb, and the scene as it was before the member's first change there; null until then.
    private bool absorbing;
    private Dictionary<SceneKey, object>? before;

    public int UndoCount => undo.Count;

    public int RedoCount => redo.Count;

    /// <summary>Whether there is a step to undo, a change not made a step yet included.</summary>
    public bool CanUndo => undo.Count > 0 || pending;

    public bool CanRedo => redo.Count > 0 && !pending;

    /// <summary>Another number after every change, undo and redo here, one not made a step yet included: whether the scene changed since something else did.</summary>
    public int Edits => moves + (pending ? 1 : 0);

    /// <summary><see cref="Edits"/> without a change not made a step yet.</summary>
    public int Steps => moves;

    /// <summary>Why the last undo or redo was refused, or what it couldn't put back, for the main window; null when all went well and after the next change.</summary>
    public string? Problem { get; private set; }

    /// <summary>
    /// Once a frame after the windows drew; <paramref name="busy"/> while a mouse button is down or a control is held. Reads the scene now and
    /// then and makes a step of a change that has stood still.
    /// </summary>
    public void Tick(bool busy)
    {
        if (!gposing())
        {
            Clear();
            return;
        }
        if (kept == null)
        {
            kept = Read();
            return;
        }
        if (busy || !parts.All(part => part.Settled))
        {
            seen = null;
            return;
        }
        var now = clock();
        if (now - readAt < ReadEvery)
            return;
        readAt = now;
        var state = ReadRebased();
        pending = !Same(kept, state);
        if (!pending)
        {
            kept = state;
            seen = null;
        }
        else if (seen == null || !Same(seen, state))
            (seen, seenAt) = (state, now);
        else if (now - seenAt >= SettleTime)
            Push(state);
    }

    /// <summary>Makes a step of what changed since the last one, now.</summary>
    public void Commit()
    {
        if (!gposing())
            return;
        if (kept == null)
        {
            kept = Read();
            return;
        }
        var state = ReadRebased();
        if (Same(kept, state))
            Keep(state);
        else
            Push(state);
    }

    /// <summary>Undoes the last change. Whether it did, and why not or what couldn't be put back.</summary>
    public (bool Done, string? Problem) Undo() => Told(Move(undo, redo, true));

    /// <summary>Redoes the last change undone. Whether it did, and why not or what couldn't be put back.</summary>
    public (bool Done, string? Problem) Redo() => Told(Move(redo, undo, false));

    /// <summary>
    /// Runs <paramref name="change"/>, another GPose Together member's: what it changes from <see cref="Changing"/> on makes no step here, while a
    /// change of yours under way still does. It runs every frame in a lobby and nearly always changes nothing, so the scene is read only then.
    /// </summary>
    public void Absorb(Action change)
    {
        absorbing = kept != null && gposing();
        try
        {
            change();
        }
        finally
        {
            // Also what was changed before it threw. A change of yours waiting to stand still goes on waiting from when it was seen.
            if (before != null && kept != null && gposing())
            {
                foreach (var each in Changes(before, Read()))
                {
                    Take(kept, Absorbed(kept, each));
                    if (seen != null)
                        Take(seen, Absorbed(seen, each));
                }
            }
            absorbing = false;
            before = null;
        }
    }

    /// <summary>Said within <see cref="Absorb"/> right before each change to the scene; nothing outside it.</summary>
    public void Changing()
    {
        if (absorbing)
            before ??= Read();
    }

    private SceneChange Absorbed(Dictionary<SceneKey, object> state, SceneChange change) =>
        state.TryGetValue(change.Key, out var mine) && parts.Select(part => part.Absorbed(mine, change)).FirstOrDefault(value => value != null) is { } value
            ? change with { To = value }
            : change;

    private static void Take(Dictionary<SceneKey, object> state, SceneChange change)
    {
        if (change.To is { } value)
            state[change.Key] = value;
        else
            state.Remove(change.Key);
    }

    /// <summary>Replaces every value kept, the steps' too, by <paramref name="map"/>'s: an actor that went mustn't be taken for the next one at its index.</summary>
    public void Rewrite(Func<object, object> map)
    {
        if (kept != null)
            foreach (var (key, value) in kept.ToArray())
                kept[key] = map(value);
        seen = null;
        foreach (var step in undo.Concat(redo))
            for (var i = 0; i < step.Length; i++)
                step[i] = step[i] with { From = step[i].From is { } from ? map(from) : null, To = step[i].To is { } to ? map(to) : null };
    }

    /// <summary>GPose ended, a zone change, logout, or a scene load: every step goes, and the next read starts afresh.</summary>
    public void Clear()
    {
        undo.Clear();
        redo.Clear();
        kept = seen = null;
        pending = false;
        Problem = null;
    }

    private (bool Done, string? Problem) Told((bool Done, string? Problem) result)
    {
        Problem = result.Problem is NothingToUndo or NothingToRedo ? null : result.Problem;
        return result;
    }

    private (bool Done, string? Problem) Move(List<SceneChange[]> from, List<SceneChange[]> to, bool back)
    {
        if (!gposing())
            return (false, NotInGPose);
        Commit();
        if (from.Count == 0)
            return (false, back ? NothingToUndo : NothingToRedo);
        var step = from[^1];
        SceneChange[] changes = back ? [.. step.Select(change => change.Reversed)] : step;
        foreach (var change in changes)
            if (Refusal(change.Key) is { } why)
                return (false, why);
        from.RemoveAt(from.Count - 1);
        to.Add(step);

        var wanted = new Dictionary<SceneKey, object>(kept!);
        var notes = new List<string>();
        foreach (var change in changes)
        {
            Take(wanted, change);
            Put(change, notes);
        }
        // What putting these back changed besides them.
        var named = changes.Select(change => change.Key).ToHashSet();
        foreach (var side in Changes(Read(), wanted))
            if (!named.Contains(side.Key) && Refusal(side.Key) == null)
                Put(side, notes);
        Keep(Read());
        moves++;
        return (true, notes.Count > 0 ? string.Join(" ", notes.Distinct()) : null);
    }

    private void Put(SceneChange change, List<string> notes)
    {
        foreach (var part in parts)
        {
            try
            {
                if (part.Put(change) is { } note)
                    notes.Add(note);
            }
            catch (Exception e)
            {
                warn?.Invoke($"Undo or redo of {change.Key} failed: {e.GetType().Name}: {e.Message}");
                notes.Add($"Part of it couldn't be put back: {e.Message}");
            }
        }
    }

    private string? Refusal(SceneKey key) => parts.Select(part => part.Refusal(key)).FirstOrDefault(why => why != null);

    private void Push(Dictionary<SceneKey, object> state)
    {
        undo.Add(Changes(kept!, state));
        if (undo.Count > Limit)
            undo.RemoveAt(0);
        redo.Clear();
        Problem = null;
        moves++;
        Keep(state);
    }

    private void Keep(Dictionary<SceneKey, object> state)
    {
        kept = state;
        seen = null;
        pending = false;
    }

    private Dictionary<SceneKey, object> Read()
    {
        var state = new Dictionary<SceneKey, object>();
        foreach (var part in parts)
            part.Read(state);
        return state;
    }

    private Dictionary<SceneKey, object> ReadRebased()
    {
        var state = Read();
        foreach (var part in parts)
            part.Rebase(kept!, state);
        return state;
    }

    private static bool Same(Dictionary<SceneKey, object> a, Dictionary<SceneKey, object> b) =>
        a.Count == b.Count && a.All(pair => b.TryGetValue(pair.Key, out var other) && pair.Value.Equals(other));

    /// <summary>What differs between two states, in the order it is put back.</summary>
    private static SceneChange[] Changes(Dictionary<SceneKey, object> from, Dictionary<SceneKey, object> to) =>
    [
        .. from.Keys.Union(to.Keys).Select(key => new SceneChange(key, from.GetValueOrDefault(key), to.GetValueOrDefault(key)))
            .Where(change => !Equals(change.From, change.To)).OrderBy(change => change.Key.Part).ThenBy(change => change.Key.Id),
    ];
}
