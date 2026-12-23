using System.Text.Json;
using System.Text.Json.Nodes;
using InstantPose.Posing;

namespace InstantPose.Game;

/// <summary>
/// Your saved expressions, in their own file (<see cref="FileName"/>, the shape of <see cref="NamedFaceFiles"/>), kept as
/// <see cref="PresetFile{T}"/> says. No game access: the offline tests compile this file.
/// </summary>
/// <param name="folder">The plugin's config folder; null keeps the expressions in memory only.</param>
/// <param name="warn">Gets a file that couldn't be read whole (kept as a backup) or written.</param>
internal sealed class SavedFaceStore(string? folder, Action<string>? warn = null) : PresetFile<NamedFace>(folder, FileName, "expressions", warn)
{
    public const string FileName = "Expressions.json";
    public const string Taken = "Another saved expression has this name.";
    public const string NoFace = "That saved expression doesn't exist.";

    protected override (List<NamedFace> Read, int Skipped) Parse(byte[] file) => NamedFaceFiles.Parse(JsonNode.Parse(file));

    protected override byte[] Bytes(List<NamedFace> faces) => JsonSerializer.SerializeToUtf8Bytes(NamedFaceFiles.Write(faces));

    protected override string CalledInFile => "saved expressions";

    protected override string BackedUpAs => "the file was backed up as";

    /// <summary>The expressions in the order first saved: the saved ones, or the Bridge tool's changes to them until <see cref="DropUnsaved"/>.</summary>
    public IReadOnlyList<NamedFace> Faces => Shown;

    /// <summary>The expression of this name, trimmed, case ignored, or null.</summary>
    public NamedFace? Named(string name) => Faces.FirstOrDefault(face => Same(face.Name, name));

    /// <summary>
    /// Keeps <paramref name="face"/> under its name, trimmed: one of the same name (case ignored) is replaced where it stands, else it goes last.
    /// Saved to the file with <paramref name="persist"/> (the unsaved copy dropped), else to the unsaved copy. Why not, or null.
    /// </summary>
    public string? Save(NamedFace face, bool persist = true)
    {
        if (NamedFaceFiles.Problem(face) is { } refused)
            return refused;
        var list = Target(persist);
        var kept = face with { Name = face.Name.Trim() };
        var at = list.FindIndex(item => Same(item.Name, kept.Name));
        // Another game client renamed the one this was to replace: that one keeps the id.
        if (list.Where((_, index) => index != at).Any(item => item.Id == kept.Id))
            kept = kept with { Id = $"own-{Guid.NewGuid():N}" };
        if (at >= 0)
            list[at] = kept;
        else
            list.Add(kept);
        // Not written, it is lost when the next change reads the file again: said now.
        return persist ? Write() : null;
    }

    /// <summary>Renames an expression, refused for an empty, too long or taken name (another's, case ignored). Why not, or null.</summary>
    public string? Rename(string id, string to, bool persist = true)
    {
        if (NamedFaceFiles.NameProblem(to) is { } why)
            return why;
        var list = Target(persist);
        var at = list.FindIndex(item => item.Id == id);
        if (at < 0)
            return NoFace;
        if (list.Any(item => item.Id != id && Same(item.Name, to)))
            return Taken;
        list[at] = list[at] with { Name = to.Trim() };
        if (persist)
            Write();
        return null;
    }

    /// <summary>Deletes an expression. Why not, or null.</summary>
    public string? Delete(string id, bool persist = true)
    {
        if (Target(persist).RemoveAll(item => item.Id == id) == 0)
            return NoFace;
        if (persist)
            Write();
        return null;
    }

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);
}
