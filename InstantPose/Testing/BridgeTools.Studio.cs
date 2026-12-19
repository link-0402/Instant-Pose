using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Posing;

namespace InstantPose.Testing;

/// <summary>
/// The studio set tool: the catalog, the set placed with what the game holds for each piece (alive, the model's load state, the draw state),
/// and a set placed, a variant group's choice, the matching lights and a removal, through the same <see cref="StudioSets"/> the World editor
/// uses. Only names are taken (layout, group, option), never a path: the only files a piece is made from are the catalog's. reload reads the
/// catalog again from the plugin's own <c>Resources/Studio</c> folder (a scratch catalog dropped there by hand), removing a set placed. Every
/// change is refused while another GPose Together member has control of the scene, with the World editor's words (<see cref="PoseSession.SceneHeldBy"/>).
/// </summary>
internal sealed partial class BridgeTools
{
    /// <summary>Runs on the bridge's worker thread: a change waits two frames, so the reply shows what the game holds then.</summary>
    private JsonNode StudioTool(JsonObject arguments)
    {
        var action = String(arguments, "action") ?? "state";
        var studio = session.StudioSets;
        switch (action)
        {
            case "state":
                return OnFramework(() => StudioNode(null));
            case "list":
                return OnFramework(StudioCatalogNode);
            case "place":
            {
                var name = String(arguments, "layout") ?? throw new ArgumentException("Give the layout's name, as list gives it.");
                // A set placed with pieces or lights that failed says so in the message.
                return StudioChange(() =>
                {
                    var (placed, why) = studio.Place(name);
                    if (!placed)
                        throw new ArgumentException(why ?? "Not placed.");
                    return $"Placed {name}." + (why == null ? string.Empty : $" {why}");
                });
            }
            case "set_variant":
            {
                var group = String(arguments, "group") ?? throw new ArgumentException("Give the group's name, as list gives it.");
                var option = String(arguments, "option");
                return StudioChange(() => studio.SetChoice(group, option) is { } why ? throw new ArgumentException(why) : $"{group}: {option ?? "as in the set"}.");
            }
            case "lights":
            {
                var on = Bool(arguments, "enabled");
                return StudioChange(() => studio.SetMatchingLights(on) is { } why ? $"Matching lights {(on ? "on" : "off")}: {why}" : $"Matching lights {(on ? "on" : "off")}.");
            }
            case "clear":
                return StudioChange(() => $"Removed {studio.Clear("the Bridge's clear")} pieces.");
            case "reload":
            {
                var folder = Path.Combine(pi.AssemblyLocation.DirectoryName ?? throw new ArgumentException("The plugin's folder isn't known."), "Resources", "Studio");
                return StudioChange(() =>
                {
                    studio.Use(StudioCatalogs.Load(folder));
                    return $"Read the catalog in {folder}: {studio.Catalog.Layouts.Count} layouts.";
                });
            }
            default:
                throw new ArgumentException($"Unknown action '{action}'.");
        }
    }

    /// <summary>Runs a change on the framework thread (refused while another member has control of the scene), waits two frames, then replies with the state.</summary>
    private JsonNode StudioChange(Func<string> change)
    {
        var message = OnFramework(() =>
        {
            SceneRefused();
            return change();
        });
        framework.DelayTicks(2).GetAwaiter().GetResult();
        return OnFramework(() => StudioNode(message));
    }

    /// <summary>
    /// The set placed: its layout, the collection holding the files' temporary mod, the choices, the matching lights' ids, why a place is refused
    /// now, the counts (pieces, alive, loaded: model state 7, drawn: draw state 3, failed: draw state 4) and each piece with what the game holds.
    /// Framework thread.
    /// </summary>
    private JsonObject StudioNode(string? message)
    {
        var studio = session.StudioSets;
        var game = session.StudioGame;
        var pieces = studio.Pieces.Select(piece => (Piece: piece, Read: game.Read(piece.Address))).ToList();
        return new JsonObject
        {
            ["message"] = message,
            ["gposing"] = session.GPose.IsGPosing,
            ["refusal"] = studio.Refusal(),
            ["layout"] = studio.Layout?.Name,
            ["modCollection"] = studio.ModCollection?.ToString(),
            ["baseCollection"] = game.DefaultCollection()?.ToString(),
            ["matchingLights"] = studio.MatchingLights,
            ["lights"] = new JsonArray([.. studio.Lights.Select(id => (JsonNode)new JsonObject { ["id"] = id, ["exists"] = session.Lights.Find(id) != null, ["marked"] = session.Lights.Find(id)?.Studio })]),
            ["choices"] = new JsonObject(studio.Catalog.Groups.Select(group => KeyValuePair.Create(group.Name, (JsonNode?)studio.Choice(group.Name)))),
            ["count"] = pieces.Count,
            ["alive"] = pieces.Count(entry => entry.Read.Alive),
            ["loaded"] = pieces.Count(entry => entry.Read.ModelLoadState == 7),
            ["drawn"] = pieces.Count(entry => entry.Read.DrawState == 3),
            ["failed"] = pieces.Count(entry => entry.Read.DrawState == 4),
            ["pieces"] = new JsonArray([.. pieces.Select(entry => (JsonNode)new JsonObject
            {
                ["item"] = entry.Piece.Item,
                ["piece"] = entry.Piece.Piece,
                ["variant"] = entry.Piece.Variant,
                ["path"] = entry.Piece.Path,
                ["position"] = Vector(entry.Piece.Placement.Position),
                ["rotationDegrees"] = Vector(BoneOffset.ToEuler(entry.Piece.Placement.Rotation)),
                ["scale"] = Round(entry.Piece.Placement.Scale.X),
                ["game"] = new JsonObject
                {
                    ["address"] = $"0x{entry.Piece.Address:X}",
                    ["made"] = game.Made(entry.Piece.Address),
                    ["inWorld"] = game.InWorld(entry.Piece.Address),
                    ["alive"] = entry.Read.Alive,
                    ["modelLoadState"] = entry.Read.Alive ? entry.Read.ModelLoadState : null,
                    ["drawState"] = entry.Read.Alive ? entry.Read.DrawState : null,
                    ["position"] = entry.Read.Alive ? Vector(entry.Read.Position) : null,
                },
            })]),
        };
    }

    /// <summary>The catalog: its folder, problems, missing files, pieces (variants, anchor), groups and layouts (each item in game space). Framework thread.</summary>
    private JsonObject StudioCatalogNode()
    {
        var catalog = session.StudioSets.Catalog;
        return new JsonObject
        {
            ["folder"] = catalog.FilesFolder,
            ["problems"] = new JsonArray([.. catalog.Problems.Select(problem => (JsonNode)problem)]),
            ["files"] = catalog.Files.Count,
            ["missing"] = new JsonArray([.. (catalog.Missing ?? []).Select(path => (JsonNode)path)]),
            ["pieces"] = new JsonArray([.. catalog.Pieces.Values.Select(piece => (JsonNode)new JsonObject
            {
                ["name"] = piece.Name,
                ["default"] = piece.DefaultVariant,
                ["variants"] = new JsonObject(piece.Variants.Select(pair => KeyValuePair.Create(pair.Key, (JsonNode?)pair.Value))),
                ["anchor"] = piece.Anchor is { } anchor
                    ? new JsonObject { ["position"] = Vector(anchor.Position), ["direction"] = Vector(anchor.Direction), ["beamDegrees"] = Round(anchor.BeamDegrees) }
                    : null,
            })]),
            ["groups"] = new JsonArray([.. catalog.Groups.Select(group => (JsonNode)new JsonObject
            {
                ["name"] = group.Name,
                ["pieces"] = new JsonArray([.. group.Pieces.Select(piece => (JsonNode)piece)]),
                ["options"] = new JsonArray([.. group.Options.Select(option => (JsonNode)option)]),
            })]),
            ["layouts"] = new JsonArray([.. catalog.Layouts.Select(layout => (JsonNode)new JsonObject
            {
                ["name"] = layout.Name,
                ["description"] = layout.Description,
                ["items"] = new JsonArray([.. layout.Items.Select(item => (JsonNode)new JsonObject
                {
                    ["piece"] = item.Piece,
                    ["variant"] = item.Variant,
                    ["position"] = Vector(item.Position),
                    ["yawDegrees"] = Round(item.YawDegrees),
                    ["scale"] = Round(item.Scale),
                    ["kelvin"] = item.Light is { } light ? Round(light.Kelvin) : null,
                    ["intensity"] = item.Light is { } lit ? Round(lit.Intensity) : null,
                })]),
            })]),
        };
    }
}
