using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>A portable reference. The Companion row and mod layout are checked against local data before creating anything.</summary>
internal sealed record MinionSource(string Name, string Author, string Version, string Schema, uint Companion)
{
    // Keep a room and accessories in the same pack independent, and keep the category through mod updates.
    // Source text cannot contain control characters. The category belongs to this library only.
    public string CategoryKey() => $"{Companion}\n{Author}\n{Name}";
}

/// <summary>Single indices and Multi masks in the mod's group order. An edit replaces the array, so history and clones keep their choices.</summary>
internal sealed record MinionChoice(MinionSource Source, uint[] Options)
{
    public const int MaxGroups = 128;

    public bool Valid() => Source is { Name.Length: > 0 and <= 256, Author.Length: <= 256, Version.Length: <= 128,
        Schema.Length: 64, Companion: > 0 and <= ushort.MaxValue } && Source.Schema.All(char.IsAsciiHexDigit) &&
        !string.IsNullOrWhiteSpace(Source.Name) && !Source.Name.Any(char.IsControl) && !Source.Author.Any(char.IsControl) &&
        !Source.Version.Any(char.IsControl) && Options is { Length: <= MaxGroups };

    public bool Equals(MinionChoice? other) => other != null && Source == other.Source && Options.AsSpan().SequenceEqual(other.Options);

    public override int GetHashCode() => Source.GetHashCode();
}

/// <summary>Local only. ModelId is from Companion.Model. No file path or model id is accepted from a scene.</summary>
internal sealed record MinionLoad(int ModelId, IReadOnlyDictionary<string, string> Paths, string? Problem = null, MinionMod? Mod = null,
    ushort Monster = 0, ushort Body = 0, string? Name = null, uint[]? AppliedOptions = null);

internal interface IMinionGame
{
    Task<MinionLoad> Load(MinionChoice choice, CancellationToken stop);
    ISpawnTemporaryCollections Collections { get; }
    (SpawnedActor? Actor, string? Problem) Spawn(int modelId, ActorTransform transform);
    bool Exists(SpawnedActor actor);
    bool Assign(SpawnedActor actor, Guid collection);
    bool Ready(SpawnedActor actor, Guid collection);
    void Draw(SpawnedActor actor);
    bool Place(SpawnedActor actor, ActorTransform transform);
    void Delete(SpawnedActor actor);
}

/// <summary>
/// A prop always exists in the scene, even on a member missing the mod. Only its local drawing needs an actor and a collection.
/// Hiding or changing options releases both (an effect can outlive a hidden draw object). File tasks never make game calls.
/// </summary>
internal sealed class MinionInstance(IMinionGame? game, MinionChoice choice, Action<string>? warn)
{
    public MinionChoice Choice { get; private set; } = choice;
    public string? Problem { get; private set; }
    public MinionLoad? Loaded { get; private set; }
    public bool Loading => !visible && Problem == null;

    private Task<MinionLoad>? pending;
    private CancellationTokenSource? loading;
    private SpawnedActor? actor;
    private Guid? collection;
    private int frames;
    private bool drawing, visible;

    public void Change(MinionChoice next)
    {
        if (Choice == next)
            return;
        Choice = next;
        Release();
        Problem = null;
    }

    public void Retry()
    {
        Release();
        Loaded = null;
        Problem = null;
    }

    public void Step(ActorTransform transform)
    {
        if (Problem != null)
            return;
        try
        {
            if (game == null)
                throw new InvalidOperationException("Minion props are unavailable.");
            if (actor is not { } current)
            {
                if (pending == null)
                {
                    loading = new CancellationTokenSource();
                    pending = game.Load(Choice, loading.Token);
                }
                if (!pending.IsCompleted)
                    return;
                Loaded = pending.GetAwaiter().GetResult();
                pending = null;
                loading?.Dispose();
                loading = null;
                if (Loaded.Problem != null)
                    throw new InvalidOperationException(Loaded.Problem);
                var spawn = game.Spawn(Loaded.ModelId, transform);
                if (spawn.Actor is not { } made)
                    throw new InvalidOperationException(spawn.Problem ?? "Couldn't create the minion.");
                actor = made;
                var penumbra = game.Collections;
                var created = penumbra.CreateTemporary($"Instant Pose prop {made.ObjectIndex}");
                if (created.Collection is not { } id || id == Guid.Empty)
                    throw new InvalidOperationException("Penumbra couldn't create a temporary collection.");
                collection = id;
                if (penumbra.AddTemporaryMod(id, "InstantPose prop", Loaded.Paths, string.Empty, 0).Status != AssignStatus.Applied ||
                    !game.Assign(made, id))
                    throw new InvalidOperationException("Penumbra couldn't apply the prop's files to its minion.");
                return;
            }

            if (!game.Exists(current))
                throw new InvalidOperationException("The minion is gone.");
            if (!drawing)
            {
                if (++frames > ActorSpawns.CollectionFrames && game.Ready(current, collection!.Value))
                {
                    game.Draw(current);
                    drawing = true;
                    frames = 0;
                }
                else if (frames > ActorSpawns.DrawFrames)
                    throw new InvalidOperationException("The minion or its Penumbra collection didn't become ready.");
                return;
            }
            visible = game.Place(current, transform);
            if (visible)
                frames = 0;
            else if (++frames > ActorSpawns.DrawFrames)
                throw new InvalidOperationException("The minion didn't draw.");
        }
        catch (Exception error)
        {
            Problem = error.Message;
            Release();
        }
    }

    public void Place(ActorTransform transform)
    {
        if (visible && actor is { } current)
            game!.Place(current, transform);
    }

    public void Release()
    {
        loading?.Cancel();
        loading?.Dispose();
        loading = null;
        pending = null;
        visible = drawing = false;
        frames = 0;
        try
        {
            if (actor is { } made)
            {
                actor = null;
                game!.Delete(made);
            }
        }
        finally
        {
            if (collection is { } id)
            {
                collection = null;
                if (game!.Collections.DeleteTemporary(id) is { Status: AssignStatus.Failed } failed)
                    warn?.Invoke($"Penumbra couldn't delete the temporary prop collection for {Choice.Source.Name} ({failed.Code}).");
            }
        }
    }
}
