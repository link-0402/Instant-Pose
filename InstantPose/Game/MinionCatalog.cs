using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;
using Penumbra.Api.IpcSubscribers;

namespace InstantPose.Game;

/// <summary>
/// Only Penumbra's installed directories are candidates. A scene resolves just the named mod, even if nobody has opened
/// the browser. Scanning the catalogue and checking selected files run off the framework thread. No asset is copied.
/// </summary>
internal sealed class MinionCatalog(IDalamudPluginInterface pi, IDataManager data, PenumbraCollections collections, PluginSwitches switches,
    IPluginLog log) : IDisposable
{
    private sealed record Target(uint Id, string Name, int ModelId, ushort Monster, ushort Body);
    private sealed record Library(ILookup<string, string> Folders, Target[] Targets);
    private sealed record Catalog(MinionEntry[] Entries, string? Problem);

    private readonly GetModDirectory root = new(pi);
    private readonly GetModList mods = new(pi);
    private readonly MinionIndex index = new(pi.GetPluginConfigDirectory(), message => log.Warning("{Message}", message));
    private Library? library;
    private SheetRead<Catalog>? scan;
    private volatile bool restarted;
    private IDisposable? initialized;

    public string? Refusal => !switches.Allowed(LinkPlugin.Penumbra) ? PluginSwitches.Off(LinkPlugin.Penumbra)
        : !collections.Available ? "Load Penumbra to use minion props." : null;

    public bool TakeRestart()
    {
        if (!restarted)
            return false;
        restarted = false;
        Refresh();
        return true;
    }

    public void Refresh()
    {
        scan?.Dispose();
        scan = null;
        library = null;
    }

    public void Dispose()
    {
        initialized?.Dispose();
        Refresh();
        index.Dispose();
    }

    private Library Snapshot()
    {
        if (library != null)
            return library;
        initialized ??= Initialized.Subscriber(pi, () => restarted = true);
        var directory = root.Invoke();
        if (string.IsNullOrWhiteSpace(directory) || !Path.IsPathFullyQualified(directory))
            throw new InvalidDataException("Set up Penumbra's mod directory first.");
        var folders = mods.Invoke().Where(pair => pair.Key.Length > 0 && pair.Key is not ("." or "..") &&
                Path.GetFileName(pair.Key) == pair.Key && !pair.Key.Contains(':'))
            .ToLookup(pair => pair.Value.Trim(), pair => Path.Combine(directory, pair.Key), StringComparer.Ordinal);
        var targets = new List<Target>();
        foreach (var row in data.GetExcelSheet<Companion>())
        {
            if (row.RowId == 0 || row.Model.ValueNullable is not { Type: 3, Model: > 0 } model)
                continue;
            var name = NpcCatalog.FormatName(row.Singular.ExtractText(), row.Article);
            if (!string.IsNullOrWhiteSpace(name))
                targets.Add(new Target(row.RowId, name, (int)row.Model.RowId, model.Model, model.Base));
        }
        return library = new Library(folders, [.. targets]);
    }

    public IReadOnlyList<MinionEntry>? Saved => index.Saved;

    public IReadOnlyList<MinionEntry>? BrowseAll(out string? problem)
    {
        problem = Refusal;
        if (problem != null)
            return [];
        try
        {
            if (scan == null)
            {
                var snapshot = Snapshot();
                scan = new SheetRead<Catalog>(stop => Read(snapshot, stop), error => new Catalog([], error.Message));
            }
            var result = scan.Ask();
            problem = result?.Problem;
            return result?.Entries;
        }
        catch (Exception error)
        {
            problem = error.Message;
            return [];
        }
    }

    private Catalog Read(Library snapshot, CancellationToken stop)
    {
        var entries = new List<MinionEntry>();
        var byBody = snapshot.Targets.ToLookup(target => (target.Monster, target.Body));
        foreach (var folder in snapshot.Folders.SelectMany(group => group))
        {
            if (stop.IsCancellationRequested)
                break;
            try
            {
                if (MinionMod.Read(folder) is not { } mod)
                    continue;
                foreach (var body in mod.Targets)
                    foreach (var target in byBody[body])
                    {
                        var choice = new MinionChoice(Source(mod, target), mod.Defaults(target.Monster, target.Body));
                        if (choice.Valid())
                            entries.Add(new MinionEntry(choice, target.Name));
                    }
            }
            catch (Exception error)
            {
                log.Debug(error, "Skipping unreadable minion mod metadata.");
            }
        }
        var sorted = entries.DistinctBy(entry => entry.Choice.Source).OrderBy(entry => entry.Label, StringComparer.OrdinalIgnoreCase).ToArray();
        index.Publish(sorted, stop);
        return new Catalog(sorted, null);
    }

    private static MinionSource Source(MinionMod mod, Target target) => new(mod.Name, mod.Author, mod.Version, mod.Schema, target.Id);

    public Task<MinionLoad> Load(MinionChoice choice, CancellationToken stop)
    {
        if (Refusal is { } refusal)
            throw new InvalidOperationException(refusal);
        var snapshot = Snapshot();
        return Task.Run(() =>
        {
            try { return Resolve(snapshot, choice, stop); }
            catch (Exception error) { return new MinionLoad(0, new Dictionary<string, string>(), error.Message); }
        }, stop);
    }

    private static MinionLoad Resolve(Library snapshot, MinionChoice choice, CancellationToken stop)
    {
        var source = choice.Source;
        var target = snapshot.Targets.FirstOrDefault(row => row.Id == source.Companion);
        if (target == null)
            throw new InvalidDataException("The selected minion is unavailable.");
        MinionMod? found = null;
        foreach (var folder in snapshot.Folders[source.Name])
        {
            stop.ThrowIfCancellationRequested();
            if (MinionMod.Read(folder) is not { } mod || Source(mod, target) != source || !mod.Targets.Contains((target.Monster, target.Body)))
                continue;
            if (found != null)
                throw new InvalidDataException($"More than one installed copy of {source.Name} matches. Keep one copy and refresh.");
            found = mod;
        }
        if (found == null)
            throw new InvalidDataException($"Install the matching {source.Name} by {source.Author} ({source.Version}) in Penumbra, then refresh.");
        try
        {
            // Older caches, saves and lobby members can supply the model alone.
            var options = found.WithAppearance(target.Monster, target.Body, choice.Options);
            return new MinionLoad(target.ModelId, found.Resolve(target.Monster, target.Body, options, stop), null, found,
                target.Monster, target.Body, target.Name, options);
        }
        catch (Exception error)
        {
            // Keep the option controls available, e.g. after picking the author's "No Install".
            return new MinionLoad(target.ModelId, new Dictionary<string, string>(), error.Message, found, target.Monster, target.Body, target.Name);
        }
    }
}
