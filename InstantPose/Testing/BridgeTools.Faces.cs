using System.Text.Json.Nodes;
using InstantPose.Posing;

namespace InstantPose.Testing;

/// <summary>
/// The named expressions tool: the lists, what the chosen actor wears, and picking, strength, combine and saving through the same
/// <see cref="Windows.PoseEditor"/> calls the picker makes. Saves and deletes go to the store's unsaved copy (release_settings drops it), so a test
/// never writes <c>Expressions.json</c>.
/// </summary>
internal sealed partial class BridgeTools
{
    /// <summary>Runs on the bridge's worker thread: a change waits for the writer to copy the face partial before and after.</summary>
    private JsonNode FacesTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "get";
        if (action is not ("get" or "list" or "wear" or "strength" or "combine" or "save" or "delete"))
            throw new ArgumentException($"Unknown action '{action}': get, list, wear, strength, combine, save or delete.");
        if (action == "list")
            return OnFramework(() => new JsonObject
            {
                ["problem"] = session.SavedFaces.Problem ?? session.BuiltInFaces.Problem,
                ["yours"] = FaceNames(session.SavedFaces.Faces),
                ["builtIn"] = FaceNames(session.BuiltInFaces.Faces),
                ["favourites"] = FaceNames(session.BuiltInFaces.Faces.Where(face => editor.IsFavouriteFace(face.Id))),
            });
        var key = OnFramework(() =>
        {
            if (Int(arguments, "index") is { } index && index != editor.ActorIndex)
            {
                if (editor.Editing)
                    throw new ArgumentException("A gesture is under way; end it first.");
                if (!editor.PickActor(ActorIndex(arguments)))
                    throw new ArgumentException($"Object {index} can't be picked.");
            }
            // The editor watches the face partial while it has an actor.
            editor.Refresh();
            return editor.Actor is { } actor && editor.FaceRefusal == null
                ? new PartialKey(editor.ActorIndex, SkeletonSlot.Body, ExpressionSliders.FacePartial(actor.Body.Model)!.Value)
                : (PartialKey?)null;
        });
        if (action != "get" && key is { } face)
            AwaitCapture(face);
        return OnFramework(() =>
        {
            string? message = null;
            switch (action)
            {
                case "wear":
                    message = editor.FacePick(FaceArgument(arguments), Bool(arguments, "mouth")) ? "Worn." : editor.LastGesture;
                    break;
                case "strength":
                    if (!editor.FaceBegin())
                        throw new ArgumentException("No expression is worn, or another edit is under way.");
                    message = editor.FaceMove(Float(arguments, "value")) ? "Set." : "The strength was refused.";
                    editor.FaceEnd();
                    break;
                case "combine":
                    editor.FaceSetCombine(Bool(arguments, "on"));
                    break;
                case "save":
                    message = editor.FaceSave(String(arguments, "name") ?? string.Empty, persist: false) ?? "Saved, unsaved copy only.";
                    break;
                case "delete":
                    message = session.SavedFaces.Delete(FaceArgument(arguments)?.Id ?? string.Empty, persist: false) ?? "Deleted, unsaved copy only.";
                    break;
            }
            var worn = editor.FaceWorn;
            return new JsonObject
            {
                ["message"] = message,
                ["settingsHeld"] = settings.Held,
                ["actor"] = editor.Actor?.ObjectIndex,
                ["refused"] = editor.FaceRefusal,
                ["eyes"] = worn?.Eyes?.Name,
                ["mouth"] = worn?.Mouth?.Name,
                ["combine"] = editor.FaceCombine,
                ["strength"] = worn?.Strength,
                ["bones"] = worn?.Bones.Count ?? 0,
                ["sliders"] = editor.ExpressionsHeld,
                ["lastGesture"] = editor.LastGesture,
                ["undo"] = editor.UndoCount,
                ["redo"] = editor.RedoCount,
            };
        });
    }

    /// <summary>The expression named by id or name, yours before the built-in ones; null for none.</summary>
    private NamedFace? FaceArgument(JsonObject arguments)
    {
        var name = String(arguments, "name") ?? throw new ArgumentException("Give the expression's name or id, or none.");
        return name.Equals("none", StringComparison.OrdinalIgnoreCase) ? null
            : session.SavedFaces.Faces.Concat(session.BuiltInFaces.Faces).FirstOrDefault(face => face.Id == name || face.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
              ?? throw new ArgumentException($"No expression '{name}'; list names them.");
    }

    private static JsonArray FaceNames(IEnumerable<NamedFace> faces) =>
        new([.. faces.Select(face => (JsonNode)new JsonObject { ["id"] = face.Id, ["name"] = face.Name, ["bones"] = face.Bones.Count })]);
}
