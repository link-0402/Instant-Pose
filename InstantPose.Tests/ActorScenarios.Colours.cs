using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using InstantPose.Game;
using InstantPose.Tests.Support;

namespace InstantPose.Tests;

/// <summary>
/// The colours of Glamourer's advanced customization through look edits on our spawn (<see cref="LookColours"/>): an edit drops the state
/// copied onto the spawn, and hair, skin and eye colours that only that state held came back as the customize bytes' own (seen 2026-12-22).
/// </summary>
internal static partial class ActorScenarios
{
    private const byte Hair = 7, Skin = 17, Eye = 34;

    // What the game draws for a value here: the value in red, its palette in green.
    private static uint? DrawnColour(CustomizePalette palette, byte tribe, byte sex, byte value) =>
        0xFF000000 | (uint)(palette is CustomizePalette.Skin or CustomizePalette.Hair ? tribe : 0) << 16 | (uint)palette << 8 | value;

    private static JsonObject Rgb(double red, double green, double blue) => new() { ["Red"] = red, ["Green"] = green, ["Blue"] = blue, ["Apply"] = true };

    private static JsonObject Own(CustomizePalette palette, byte value, byte tribe = 1)
    {
        var colour = DrawnColour(palette, tribe, 1, value)!.Value;
        return Rgb((colour & 0xFF) / 255.0, (colour >> 8 & 0xFF) / 255.0, (colour >> 16 & 0xFF) / 255.0);
    }

    // The colours of the look below as the game draws them, as Glamourer lists them: all applied.
    private static JsonObject GameColours() => new()
    {
        ["SkinDiffuse"] = Own(CustomizePalette.Skin, Skin),
        ["MuscleTone"] = new JsonObject { ["Percentage"] = 0.5, ["Apply"] = true },
        ["HairDiffuse"] = Own(CustomizePalette.Hair, Hair),
        ["HairHighlight"] = Own(CustomizePalette.Hair, Hair),
        ["LeftEye"] = Own(CustomizePalette.Eyes, Eye),
        ["RightEye"] = Own(CustomizePalette.Eyes, Eye),
        ["LeftLimbalIntensity"] = new JsonObject { ["Percentage"] = 0, ["Apply"] = true },
        ["RightLimbalIntensity"] = new JsonObject { ["Percentage"] = 0, ["Apply"] = true },
        ["FeatureColor"] = Own(CustomizePalette.Feature, 0),
        ["LipDiffuse"] = new JsonObject { ["Red"] = 0, ["Green"] = 0, ["Blue"] = 0, ["Alpha"] = 0, ["Apply"] = true },
        ["DecalColor"] = Own(CustomizePalette.FacePaint, 0),
        ["FacePaintUvMultiplier"] = new JsonObject { ["Value"] = 1, ["Apply"] = true },
        ["FacePaintUvOffset"] = new JsonObject { ["Value"] = 0, ["Apply"] = true },
    };

    // Glamourer's base64 of a state with the game's colours but for those given.
    private static string StateWith(params (string Name, JsonObject Value)[] colours)
    {
        var parameters = GameColours();
        foreach (var (name, value) in colours)
            parameters[name] = value.DeepClone();
        var json = new JsonObject
        {
            ["FileVersion"] = 1,
            ["Equipment"] = new JsonObject
            {
                ["Head"] = new JsonObject { ["ItemId"] = 5, ["Apply"] = true, ["ApplyStain"] = true, ["ApplyCrest"] = true },
                ["Hat"] = new JsonObject { ["Show"] = true, ["Apply"] = true },
            },
            ["Customize"] = new JsonObject { ["HairColor"] = new JsonObject { ["Value"] = Hair, ["Apply"] = true } },
            ["Parameters"] = parameters,
            ["Materials"] = new JsonObject { ["01020304"] = new JsonObject { ["Enabled"] = true } },
        };
        return State(json);
    }

    /// <summary>Glamourer's base64 of a state's JSON.</summary>
    internal static string State(JsonObject json)
    {
        using var stream = new MemoryStream();
        stream.WriteByte(6);
        using (var zipped = new GZipStream(stream, CompressionLevel.Fastest, true))
            zipped.Write(Encoding.UTF8.GetBytes(json.ToJsonString()));
        return Convert.ToBase64String(stream.ToArray());
    }

    private static JsonObject Opened(string state)
    {
        var raw = Convert.FromBase64String(state);
        using var unzipped = new GZipStream(new MemoryStream(raw, 1, raw.Length - 1), CompressionMode.Decompress);
        return JsonNode.Parse(unzipped)!.AsObject();
    }

    /// <summary>The names a state applies, its colours by name and anything else by its path: "HairDiffuse, SkinDiffuse".</summary>
    internal static string Applied(string state)
    {
        var found = new List<string>();
        void Walk(JsonNode? node, string path)
        {
            if (node is not JsonObject json)
                return;
            foreach (var (name, value) in json)
                if (name.StartsWith("Apply", StringComparison.Ordinal) && (bool)value!)
                    found.Add(path.StartsWith("/Parameters/", StringComparison.Ordinal) ? path["/Parameters/".Length..] : path + "/" + name);
                else
                    Walk(value, path + "/" + name);
        }
        Walk(Opened(state), "");
        found.Sort(StringComparer.Ordinal);
        return string.Join(", ", found);
    }

    private static readonly (string Name, JsonObject Value)[] White =
        [("HairDiffuse", Rgb(0.84, 0.77, 0.71)), ("SkinDiffuse", Rgb(0.88, 0.85, 0.86)), ("LeftEye", Rgb(0.9, 0.62, 0.78)), ("RightEye", Rgb(0.9, 0.62, 0.78))];

    private static ActorLook ColouredLook()
    {
        var look = AppearanceScenarios.Look();
        var bytes = (byte[])look.Customize.Clone();
        foreach (var (index, value) in new (int, byte)[]
                 {
                     (CustomizeIndex.SkinColor, Skin), (CustomizeIndex.HairColor, Hair), (CustomizeIndex.EyeColorLeft, Eye), (CustomizeIndex.EyeColorRight, Eye),
                     (CustomizeIndex.TattooColor, 0), (CustomizeIndex.MuscleMass, 50), (CustomizeIndex.Highlights, 0), (CustomizeIndex.Mouth, 1),
                     (CustomizeIndex.FacePaint, 0), (CustomizeIndex.FacePaintColor, 0),
                 })
            bytes[index] = value;
        return look with { Customize = bytes };
    }

    private static ActorLook Byte(ActorLook look, int index, byte value)
    {
        var bytes = (byte[])look.Customize.Clone();
        bytes[index] = value;
        return look with { Customize = bytes };
    }

    /// <summary>Only the user's own colours are taken from a state, and the state made of them applies nothing else.</summary>
    static void ColoursRead()
    {
        var customize = ColouredLook().Customize;
        var colours = LookColours.Read(StateWith(White), customize, DrawnColour);
        Assertions.Check(colours != null && colours.Names.Order(StringComparer.Ordinal).SequenceEqual(["HairDiffuse", "LeftEye", "RightEye", "SkinDiffuse"]),
            "colours read: those the customize bytes don't draw, not the game's own" + Detail(colours?.Names ?? new HashSet<string>()));
        var state = colours!.State();
        Assertions.Check(Applied(state) == "HairDiffuse, LeftEye, RightEye, SkinDiffuse" && !Opened(state).ContainsKey("Materials")
                         && (double)Opened(state)["Parameters"]!["HairDiffuse"]!["Red"]! == 0.84,
            $"colours read: the state made applies them only, no gear, customize or dye ({Applied(state)})");
        Assertions.Check(LookColours.Read(StateWith(), customize, DrawnColour) == null, "colours read: a state with the game's own colours only has none to keep");
        var lit = (byte[])customize.Clone();
        lit[CustomizeIndex.Highlights] = 0x80;
        lit[CustomizeIndex.HighlightsColor] = 12;
        Assertions.Check(LookColours.Read(StateWith(("HairHighlight", Own(CustomizePalette.Highlights, 12))), lit, DrawnColour) == null
                         && LookColours.Read(StateWith(), lit, DrawnColour)?.Names.SetEquals(["HairHighlight"]) == true,
            "colours read: the game's highlight is its own list's while highlights are on, the hair's while off");
        Assertions.Check(LookColours.Read("G201", customize, DrawnColour) == null && LookColours.Read("", customize, DrawnColour) == null
                         && LookColours.Read("not base64!", customize, DrawnColour) == null && LookColours.Read(Convert.ToBase64String([6, 1, 2, 3]), customize, DrawnColour) == null
                         && LookColours.Read(Convert.ToBase64String([5, .. Convert.FromBase64String(StateWith(White))[1..]]), customize, DrawnColour) == null,
            "colours read: a state that isn't Glamourer's, or of another version, has none");
        Assertions.Check(LookColours.Read(StateWith(White), customize, null)?.Names.IsSupersetOf(["HairDiffuse", "SkinDiffuse"]) == true,
            "colours read: without the game's lists every colour counts as the user's");
    }

    /// <summary>
    /// What goes on over a scene's look: the user's colours and the advanced dyes, no gear or customize. A colour the state's own bytes draw is
    /// the game's from before a colour changed here in place, so it stays off.
    /// </summary>
    static void ColoursBeyondLook()
    {
        var look = ColouredLook().Customize;
        var (readable, over) = LookColours.Beyond(StateWith(White), look, DrawnColour);
        Assertions.Check(readable && Applied(over!) == "HairDiffuse, LeftEye, RightEye, SkinDiffuse" && Opened(over!)["Materials"]?["01020304"] != null,
            $"state over a look: the user's colours and the dyes only ({(over == null ? "none" : Applied(over))})");
        var recoloured = Byte(ColouredLook(), CustomizeIndex.HairColor, 3).Customize;
        Assertions.Check(LookColours.Beyond(StateWith(), recoloured, DrawnColour).State is { } stale && Applied(stale) == "",
            "state over a look: the game's old hair colour doesn't go over one changed since");
        var bare = Opened(StateWith());
        bare.Remove("Materials");
        Assertions.Check(LookColours.Beyond(State(bare), look, DrawnColour) == (true, null), "state over a look: with no colours or dyes there is nothing to put on");
        Assertions.Check(LookColours.Beyond("SAVED", look, DrawnColour) == (false, null), "state over a look: one that can't be read says so");
    }

    /// <summary>Which edits change which colour: its own byte, and a switch only when it is flipped.</summary>
    static void ColoursChangedBy()
    {
        var before = ColouredLook();
        var own = Rgb(0.3, 0.6, 0.9);
        var alpha = Rgb(0.3, 0.6, 0.9);
        alpha["Alpha"] = 0.5;
        var all = LookColours.Read(StateWith([.. White, ("HairHighlight", own), ("FeatureColor", own), ("LipDiffuse", alpha), ("DecalColor", own),
            ("MuscleTone", new JsonObject { ["Percentage"] = 0.2, ["Apply"] = true }), ("LeftLimbalIntensity", new JsonObject { ["Percentage"] = 0.4, ["Apply"] = true }),
            ("FacePaintUvOffset", new JsonObject { ["Value"] = 0.3, ["Apply"] = true })]), before.Customize, DrawnColour)!;
        string Lost(ActorLook from, int index, byte value)
        {
            var left = all.Without(new LookEdit(from, Byte(from, index, value), LookBits.CustomizeByte(index)));
            return string.Join(", ", all.Names.Except(left?.Names ?? new HashSet<string>()).Order(StringComparer.Ordinal));
        }
        foreach (var (index, value, lost) in new (int, byte, string)[]
                 {
                     (CustomizeIndex.SkinColor, 3, "SkinDiffuse"), (CustomizeIndex.HairColor, 3, "HairDiffuse, HairHighlight"), (CustomizeIndex.EyeColorLeft, 3, "LeftEye"),
                     (CustomizeIndex.EyeColorRight, 3, "RightEye"), (CustomizeIndex.HighlightsColor, 3, "HairHighlight"), (CustomizeIndex.Highlights, 0x80, "HairHighlight"),
                     (CustomizeIndex.TattooColor, 3, "FeatureColor"), (CustomizeIndex.LipColor, 3, "LipDiffuse"), (CustomizeIndex.Mouth, 0x81, "LipDiffuse"),
                     (CustomizeIndex.Mouth, 2, ""), (CustomizeIndex.FacePaintColor, 3, "DecalColor"), (CustomizeIndex.FacePaint, 2, "DecalColor, FacePaintUvOffset"),
                     (CustomizeIndex.MuscleMass, 3, "MuscleTone"), (CustomizeIndex.Eyebrows, 2, ""), (CustomizeIndex.Hairstyle, 9, ""), (ActorLook.Sex, 0, ""),
                 })
            Assertions.Check(Lost(before, index, value) == lost, $"colours changed by byte {index} to {value}: \"{Lost(before, index, value)}\", expected \"{lost}\"");
        Assertions.Check(Lost(Byte(before, CustomizeIndex.Highlights, 0x80), CustomizeIndex.HairColor, 3) == "HairDiffuse",
            "colours changed by the hair colour with highlights on: the highlights keep theirs");
        Assertions.Check(!all.ChangedBy(new LookEdit(before, before, LookFields.Gear | LookFields.Weapons | LookFields.Toggles)), "colours changed by gear, weapons and toggles: none");
        Assertions.Check(all.Without(new LookEdit(before, before, LookFields.Customize)) == null, "colours changed by a whole look (a .chara file, an NPC): all, none left");
        Assertions.Check(all.Without(new LookEdit(before, before with { ModelId = 5 }, LookFields.ModelId)) == null, "colours of a look turned into a monster's: none left");
    }

    private static (ActorSpawns Spawns, AppearanceScenarios.FakeGame Game, ActorAppearances Setter, List<string> Warnings) ColourRig(string state, PluginSwitches? switches = null)
    {
        var (_, spawner, collections, warnings) = MakeLooked();
        looks.States[201] = state;
        var spawns = new ActorSpawns(spawner, collections, looks, profiles, store, warnings.Add, drawnColour: DrawnColour);
        var (spawned, _) = spawns.Clone(201, true);
        Settle(spawns);
        var game = new AppearanceScenarios.FakeGame();
        game.Add(202, spawned!.Actor.Address, ColouredLook());
        var setter = new ActorAppearances(game, warnings.Add, null, (actor, edit) => spawns.DropLook(actor.ObjectIndex, actor.Address, edit),
            actor => spawns.CarriesLook(actor.ObjectIndex, actor.Address), null,
            (actor, edit) => spawns.ChangesColours(actor.ObjectIndex, actor.Address, edit), actor => spawns.PutColoursBack(actor.ObjectIndex, actor.Address));
        looks.Calls.Clear();
        return (spawns, game, setter, warnings);
    }

    private static LookOutcome? Edit(AppearanceScenarios.FakeGame game, ActorAppearances setter, int index, byte value)
    {
        var (outcome, _) = setter.Set(202, Byte(game.Actors[202].Drawn, index, value), LookBits.CustomizeByte(index));
        for (var i = 0; i < 5; i++)
            setter.Step();
        return outcome;
    }

    // The states put on 202 since the calls were cleared, each as the names it applies.
    private static string[] PutOn() => [.. looks.Calls.Where(call => call.StartsWith("glamourer apply 202 ")).Select(call => Applied(call["glamourer apply 202 ".Length..]))];

    /// <summary>
    /// The setter wired as the session wires it: the first edit drops the copied state and puts the user's colours on again while the actor is
    /// undrawn; an edit of no such colour then goes in place; one of a kept colour redraws once and drops that colour alone.
    /// </summary>
    static void ColoursKept()
    {
        var (spawns, game, setter, warnings) = ColourRig(StateWith(White));
        var undrawn = false;
        looks.Applying = _ => undrawn = game.Count("DisableDraw 202") == 1 && game.Count("EnableDraw 202") == 0;
        var first = Edit(game, setter, CustomizeIndex.Eyebrows, 3);
        Assertions.Check(first?.Path == "redraw (drops the copied Glamourer look)" && looks.Calls.Count == 3 && looks.Calls[0] == "glamourer read 202"
                         && looks.Calls[1] == "glamourer forget Pose One" && PutOn().SequenceEqual(["HairDiffuse, LeftEye, RightEye, SkinDiffuse"]) && undrawn,
            "colours kept: an eyebrow edit drops the copied state and puts its colours on before the actor is drawn again" + Detail(PutOn()));
        Assertions.Check(!spawns.Views[0].Glamourer && !spawns.CarriesLook(202, game.Actors[202].Address), "colours kept: the copied look itself no longer counts as on");
        looks.Calls.Clear();
        var second = Edit(game, setter, CustomizeIndex.Eyebrows, 2);
        Assertions.Check(second?.Path == "in place" && looks.Calls.Count == 0, "colours kept: the next eyebrow edit goes in place, Glamourer not asked" + Detail(looks.Calls));
        var hair = Edit(game, setter, CustomizeIndex.HairColor, 60);
        Assertions.Check(hair?.Path == "redraw (changes a colour set in Glamourer)" && PutOn().SequenceEqual(["LeftEye, RightEye, SkinDiffuse"])
                         && game.Actors[202].Drawn.Customize[CustomizeIndex.HairColor] == 60,
            "colours kept: a hair colour edit redraws and drops the hair's colour alone" + Detail(PutOn()));
        looks.Calls.Clear();
        Assertions.Check(Edit(game, setter, CustomizeIndex.HairColor, 61)?.Path == "in place" && looks.Calls.Count == 0, "colours kept: the next hair colour goes in place");
        Assertions.Check(warnings.Count == 0, "colours kept: nothing warned of" + Detail(warnings));
        spawns.Delete(202);
        Assertions.Check(looks.Calls.SequenceEqual(["glamourer forget Pose One"]), "colours kept: the delete drops the state they are in" + Detail(looks.Calls));

        (spawns, game, setter, _) = ColourRig(StateWith());
        Edit(game, setter, CustomizeIndex.Eyebrows, 3);
        Assertions.Check(looks.Calls.SequenceEqual(["glamourer read 202", "glamourer forget Pose One"]) && Edit(game, setter, CustomizeIndex.HairColor, 60)?.Path == "in place",
            "colours kept: none of the user's own, so none put on, and later colour edits go in place" + Detail(looks.Calls));

        (spawns, game, setter, warnings) = ColourRig(StateWith(White));
        looks.ApplyAnswer = new LinkOutcome(LinkStatus.Failed, 9);
        Edit(game, setter, CustomizeIndex.Eyebrows, 3);
        Assertions.Check(warnings.Count == 1 && warnings[0].Contains("couldn't keep the colours") && game.Actors[202].Drawn.Customize[CustomizeIndex.Eyebrows] == 3
                         && Edit(game, setter, CustomizeIndex.HairColor, 60)?.Path == "in place",
            "colours kept: a refusal is warned of, the edit goes on and no colour counts as kept" + Detail(warnings));
    }

    /// <summary>A revert puts back every colour the edits dropped, by a redraw or in place, once; a new look on the spawn starts over.</summary>
    static void ColoursReverted()
    {
        const string all = "HairDiffuse, LeftEye, RightEye, SkinDiffuse";
        var (spawns, game, setter, warnings) = ColourRig(StateWith(White));
        Edit(game, setter, CustomizeIndex.Eyebrows, 3);
        looks.Calls.Clear();
        Assertions.Check(setter.Revert(202).Problem == null && looks.Calls.Count == 0, "colours reverted: none was dropped, so Glamourer isn't asked" + Detail(looks.Calls));
        Edit(game, setter, CustomizeIndex.HairColor, 60);
        looks.Calls.Clear();
        var (back, _) = setter.Revert(202);
        Assertions.Check(back?.Path == "revert in place" && PutOn().SequenceEqual([all]) && game.Actors[202].Drawn.Customize[CustomizeIndex.HairColor] == Hair,
            "colours reverted: in place, the hair's byte and its colour are back" + Detail(PutOn()));
        looks.Calls.Clear();
        Assertions.Check(Edit(game, setter, CustomizeIndex.HairColor, 61)?.Path == "redraw (changes a colour set in Glamourer)" && PutOn().SequenceEqual(["LeftEye, RightEye, SkinDiffuse"]),
            "colours reverted: the next hair colour edit drops it again" + Detail(PutOn()));

        (_, game, setter, _) = ColourRig(StateWith(White));
        setter.Set(202, Byte(game.Actors[202].Drawn, ActorLook.Face, 3), LookFields.Customize);
        for (var i = 0; i < 5; i++)
            setter.Step();
        Assertions.Check(PutOn().Length == 0, "colours reverted: a whole look (a .chara file) keeps none" + Detail(PutOn()));
        var undrawn = false;
        looks.Applying = _ => undrawn = game.Count("DisableDraw 202") == 2 && game.Count("EnableDraw 202") == 1;
        var (redrawn, _) = setter.Revert(202);
        Assertions.Check(redrawn?.Path == "revert by redraw" && PutOn().SequenceEqual([all]) && undrawn, "colours reverted by a redraw: all back on before the actor is drawn again" + Detail(PutOn()));

        (spawns, game, setter, _) = ColourRig(StateWith(White));
        Edit(game, setter, CustomizeIndex.HairColor, 60);
        spawns.ApplyState(202, StateWith(("SkinDiffuse", Rgb(0.1, 0.2, 0.3))));
        // As Glamourer draws that state.
        game.Actors[202].DrawnCustomize = ColouredLook().Customize;
        looks.Calls.Clear();
        Assertions.Check(spawns.PutColoursBack(202, game.Actors[202].Address) == null && looks.Calls.Count == 0,
            "colours reverted: a state applied since has its own, none of the older ones go on over it" + Detail(looks.Calls));
        bool Over(int index) => spawns.ChangesColours(202, game.Actors[202].Address, new LookEdit(ColouredLook(), ColouredLook(), LookBits.CustomizeByte(index)));
        Assertions.Check(Over(CustomizeIndex.SkinColor) && !Over(CustomizeIndex.HairColor), "colours reverted: and only its own counts as set over the bytes");
        Edit(game, setter, CustomizeIndex.Eyebrows, 3);
        Assertions.Check(PutOn().SequenceEqual(["SkinDiffuse"]), "colours reverted: the next edit keeps that state's" + Detail(PutOn()));

        (_, game, setter, warnings) = ColourRig(StateWith(White));
        Edit(game, setter, CustomizeIndex.HairColor, 60);
        looks.ApplyAnswer = new LinkOutcome(LinkStatus.Failed, 9);
        setter.Revert(202);
        Assertions.Check(warnings.Count == 1 && warnings[0].Contains("couldn't put back the colours"), "colours reverted: a refusal is warned of" + Detail(warnings));
    }

    /// <summary>
    /// A colour an edit dropped before a design went on and came off again: the revert still brings it back, with another edit after the design
    /// or without. A look that replaces the design for good (a saved state) takes the colours from before with it.
    /// </summary>
    static void ColoursThroughDesign()
    {
        const string all = "HairDiffuse, LeftEye, RightEye, SkinDiffuse";
        foreach (var later in new[] { false, true })
        {
            var (spawns, game, setter, _) = ColourRig(StateWith(White));
            spawns.Baselines = setter.Baseline;
            var first = game.Actors[202].Drawn;
            Edit(game, setter, CustomizeIndex.HairColor, 60);
            var edited = game.Actors[202].Drawn;
            Assertions.Require(spawns.SetDesign(202, DesignLink) == null && spawns.SetDesign(202, null) == null, "colours through a design: on and off again");
            game.Actors[202].DrawnCustomize = edited.Customize;
            if (later)
                Edit(game, setter, CustomizeIndex.Eyebrows, 3);
            looks.Calls.Clear();
            setter.Revert(202);
            Assertions.Check(PutOn().LastOrDefault() == all && spawns.PutColoursBack(202, game.Actors[202].Address) == null && PutOn().Count(names => names == all) == 1,
                $"colours through a design: the revert brings the hair's back, once (another edit after it {later})" + Detail(PutOn()));
            for (var i = 0; i < 5; i++)
                setter.Step();
            Assertions.Check(game.Actors[202].Drawn.Equals(first), $"colours through a design: and its byte (another edit after it {later})");
        }

        // The hair colour drawn picked again drops the one set in Glamourer and changes no byte.
        var (picks, same, picker, _) = ColourRig(StateWith(White));
        picks.Baselines = picker.Baseline;
        picker.Set(202, same.Actors[202].Drawn, LookBits.CustomizeByte(CustomizeIndex.HairColor), picked: true);
        for (var i = 0; i < 5; i++)
            picker.Step();
        picks.SetDesign(202, DesignLink);
        picks.SetDesign(202, null);
        looks.Calls.Clear();
        picker.Revert(202);
        Assertions.Check(PutOn().LastOrDefault() == all, "colours through a design: the revert brings back one dropped with no byte changed" + Detail(PutOn()));

        var (replaced, over, edits, _) = ColourRig(StateWith(White));
        replaced.Baselines = edits.Baseline;
        Edit(over, edits, CustomizeIndex.HairColor, 60);
        replaced.SetDesign(202, DesignLink);
        replaced.ApplyState(202, StateWith(("SkinDiffuse", Rgb(0.1, 0.2, 0.3))));
        over.Actors[202].DrawnCustomize = ColouredLook().Customize;
        Edit(over, edits, CustomizeIndex.SkinColor, 3);
        looks.Calls.Clear();
        edits.Revert(202);
        Assertions.Check(PutOn().SequenceEqual(["SkinDiffuse"]), "colours through a design: a saved state put on since has its own, the older ones stay gone" + Detail(PutOn()));
    }

    /// <summary>
    /// The colour drawn now clicked again: a colour set in Glamourer over it goes, by one redraw, from the copied look and from the colours kept
    /// of it; with none over it, or for a file or NPC that asks for the byte without a click, nothing is written.
    /// </summary>
    static void ColoursPickedAgain()
    {
        static LookOutcome? Again(AppearanceScenarios.FakeGame game, ActorAppearances setter, int index, bool picked)
        {
            var (outcome, _) = setter.Set(202, game.Actors[202].Drawn, LookBits.CustomizeByte(index), picked: picked);
            for (var i = 0; i < 5; i++)
                setter.Step();
            return outcome;
        }
        var (spawns, game, setter, _) = ColourRig(StateWith(White));
        Assertions.Check(Again(game, setter, CustomizeIndex.HairColor, false)?.Path == "nothing changed" && looks.Calls.Count == 0,
            "picked again: a byte asked for without a click leaves the copied look and its colours" + Detail(looks.Calls));
        Assertions.Check(Again(game, setter, CustomizeIndex.LipColor, true)?.Path == "nothing changed" && spawns.CarriesLook(202, game.Actors[202].Address) && PutOn().Length == 0,
            "picked again: a colour that is the game's own changes nothing" + Detail(looks.Calls));
        looks.Calls.Clear();
        Assertions.Check(Again(game, setter, CustomizeIndex.HairColor, true)?.Path == "redraw (changes a colour set in Glamourer)" && PutOn().SequenceEqual(["LeftEye, RightEye, SkinDiffuse"])
                         && game.Actors[202].Drawn.Customize[CustomizeIndex.HairColor] == Hair,
            "picked again: the hair's colour of the copied look goes, the others stay" + Detail(PutOn()));
        looks.Calls.Clear();
        Assertions.Check(Again(game, setter, CustomizeIndex.HairColor, true)?.Path == "nothing changed" && looks.Calls.Count == 0, "picked again: once it is gone nothing is left to do" + Detail(looks.Calls));
        Assertions.Check(Again(game, setter, CustomizeIndex.SkinColor, true)?.Path == "redraw (changes a colour set in Glamourer)" && PutOn().SequenceEqual(["LeftEye, RightEye"]),
            "picked again: a colour kept of the look goes too" + Detail(PutOn()));
        looks.Calls.Clear();
        setter.Revert(202);
        Assertions.Check(PutOn().SequenceEqual(["HairDiffuse, LeftEye, RightEye, SkinDiffuse"]), "picked again: the revert brings them back" + Detail(PutOn()));
    }

    /// <summary>Glamourer switched off in Settings since the copy: the state is dropped as before, but nothing is read or put on.</summary>
    static void ColoursSwitchedOff()
    {
        var (_, spawner, collections, warnings) = MakeLooked();
        looks.States[201] = StateWith(White);
        var allowed = true;
        var spawns = new ActorSpawns(spawner, collections, looks, profiles, store, warnings.Add, switches: new PluginSwitches(_ => allowed), drawnColour: DrawnColour);
        var (spawned, _) = spawns.Clone(201, true);
        Settle(spawns);
        looks.Calls.Clear();
        allowed = false;
        var look = ColouredLook();
        Assertions.Check(spawns.DropLook(202, spawned!.Actor.Address, new LookEdit(look, look, LookFields.None)) == null && looks.Calls.SequenceEqual(["glamourer forget Pose One"]),
            "colours with Glamourer switched off: dropped only" + Detail(looks.Calls));
    }
}
