using System.Numerics;
using InstantPose.Game;
using InstantPose.Tests.Support;
using static InstantPose.Tests.Support.Assertions;

namespace InstantPose.Tests;

/// <summary>
/// The held values (P7.5) on a fake game: Brio's colour transform (its round trip, known values, the sign kept); the layout (the eyes by
/// ClientStructs' <c>LeftColor</c> at +0x40 and <c>RightColor</c> at +0x50, the groups, each field's components and draw object); the 201 guard
/// (0, 200, 440, untracked, out of GPose: refused with no game call); the held table (a set written at once, a tick writing again only what the
/// game changed, refusals checked before any write, the first-found value per field, a release putting it back once on the same draw object, a
/// new draw object's own value taken as the first found, a missing weapon skipped and still held, another actor at the index); and the exits
/// (GPose's end, zone change and logout forgetting, an unload putting back with our spawns left, an actor going).
/// </summary>
internal static class HeldScenarios
{
    public static void Run()
    {
        Scenarios.Run(ColourRoundTrip);
        Scenarios.Run(ColourKnownValues);
        Scenarios.Run(EyeOrder);
        Scenarios.Run(LayoutGroups);
        Scenarios.Run(SetWritesAtOnce);
        Scenarios.Run(StepRewritesOnlyChanged);
        Scenarios.Run(SetRefusals);
        Scenarios.Run(GuardRefuses);
        Scenarios.Run(FirstFoundPerField);
        Scenarios.Run(ReleasePutsBackOnce);
        Scenarios.Run(NewDrawObject);
        Scenarios.Run(MissingWeaponKept);
        Scenarios.Run(ActorGoing);
        Scenarios.Run(AnotherActorAtIndex);
        Scenarios.Run(ExitsForget);
        Scenarios.Run(UnloadPutsBack);
        Scenarios.Run(UnloadLeavesChangedActor);
        Scenarios.Run(StepOutsideGPose);
        Scenarios.Run(ShaderBufferStages);
    }

    /// <summary>
    /// The 2026-12-05 round's check 5: every colour read unreadable with no reason given. Each stage of the colour buffer read is named on its own
    /// (ClientStructs' rule: no contents pointer while a flag of 0x4003 is set), and a refused set carries the stage that failed.
    /// </summary>
    private static void ShaderBufferStages()
    {
        const int needed = 0x70;
        Check(ShaderBuffer.Problem(true, true, true, 0, needed, true, needed) == null, "a human's buffer, no unreadable flag, room and contents: readable");
        Check(ShaderBuffer.Problem(true, true, true, 0x10, needed + 16, true, needed) == null, "another flag and a larger buffer: readable");
        Check(ShaderBuffer.Problem(false, false, false, 0, 0, false, needed) == "it has no draw object", "no draw object");
        Check(ShaderBuffer.Problem(true, false, false, 0, 0, false, needed) == "its draw object isn't a human", "not a human");
        Check(ShaderBuffer.Problem(true, true, false, 0, 0, false, needed) == "its draw object has no colour buffer", "no colour buffer");
        foreach (var flag in new[] { 0x1, 0x2, 0x4000 })
            Check(ShaderBuffer.Problem(true, true, true, flag | 0x10, needed, true, needed) is { } why && why.Contains($"flags 0x{flag | 0x10:X}") && why.Contains($"0x{flag:X} of them"),
                $"flag 0x{flag:X}: unreadable, the flags named");
        Check(ShaderBuffer.Problem(true, true, true, 0, needed - 1, true, needed)?.Contains($"{needed - 1} bytes") == true, "a buffer too small: named with its size");
        Check(ShaderBuffer.Problem(true, true, true, 0, needed, false, needed) == "its colour buffer has no contents", "no contents pointer");
        var (game, holds) = Make();
        game.Actors[You].ShaderProblem = "its colour buffer has no contents";
        Check(holds.Set(You, One(HeldField.LeftEyeColor, White)) == $"{HeldLayout.Label(HeldField.LeftEyeColor)} can't be set: its colour buffer has no contents."
            && game.Calls.Count == 0, "a refused colour names the stage that failed, nothing written");
        Check(holds.Set(You, One(HeldField.CharacterTint, White)) == null, "the tint, on the same draw object, still sets");
        game.Actors[You].ShaderProblem = null;
        game.Actors[You].Human = false;
        Check(holds.Set(You, One(HeldField.LeftEyeColor, White))?.Contains("isn't a human with its colours readable") == true, "no stage given: the general reason");
    }

    private const int You = 201, Other = 202;
    private const nint YourAddress = 0x10000, OtherAddress = 0x20000;

    private static readonly Vector4 White = Vector4.One;

    /// <summary>One actor of the fake: its held fields as the game has them, its draw objects (0: none) and whether it is a human.</summary>
    private sealed class FakeActor(nint address)
    {
        public nint Address = address;
        public Vector4[] Values = Defaults();
        // No off hand drawn unless a scenario gives one.
        public nint Body = address + 0x100, MainHand = address + 0x200, OffHand = 0;
        public bool Human = true;
        // Why the game layer found the colour buffer unreadable; set, the colours aren't readable.
        public string? ShaderProblem;

        public static Vector4[] Defaults()
        {
            var values = new Vector4[HeldLayout.Count];
            values[(int)HeldField.CharacterTint] = White;
            values[(int)HeldField.MainHandTint] = White;
            values[(int)HeldField.OffHandTint] = White;
            values[(int)HeldField.SkinColor] = new Vector4(.25f, .16f, .09f, 0);
            values[(int)HeldField.MuscleTone] = new Vector4(.8f, 0, 0, 0);
            values[(int)HeldField.LeftEyeColor] = new Vector4(.1f, .2f, .3f, 0);
            values[(int)HeldField.RightEyeColor] = new Vector4(.4f, .5f, .6f, 0);
            return values;
        }

        /// <summary>A redraw: a new body draw object with the game's own values.</summary>
        public void Redraw(float tintRed)
        {
            Body += 0x1000;
            Values[(int)HeldField.CharacterTint] = new Vector4(tintRed, 1, 1, 1);
            Values[(int)HeldField.SwimmingWetness] = Vector4.Zero;
        }
    }

    /// <summary>A game with actors by object index, the tracked ones, GPose, and every write made.</summary>
    private sealed class FakeGame : IHeldGame
    {
        public readonly Dictionary<int, FakeActor> Actors = [];
        public readonly HashSet<int> Untracked = [];
        public readonly List<string> Calls = [];
        public bool InGPose { get; set; } = true;

        public FakeActor Add(int index, nint address) => Actors[index] = new FakeActor(address);

        public LookActor? Tracked(int objectIndex) =>
            !Untracked.Contains(objectIndex) && Actors.TryGetValue(objectIndex, out var actor) ? new LookActor(objectIndex, actor.Address) : null;

        public bool Exists(LookActor actor) => Actors.TryGetValue(actor.ObjectIndex, out var held) && held.Address == actor.Address;

        public HeldRead? ReadHeld(LookActor actor)
        {
            if (!Exists(actor))
                return null;
            var held = Actors[actor.ObjectIndex];
            var readable = HeldFields.None;
            if (held.Body != 0)
                readable |= HeldFields.CharacterTint | HeldFields.Wetness | (held.Human && held.ShaderProblem == null ? HeldFields.Shader : HeldFields.None);
            if (held.MainHand != 0)
                readable |= HeldFields.MainHandTint;
            if (held.OffHand != 0)
                readable |= HeldFields.OffHandTint;
            // As the game layer reads them: a field that can't be read is zero.
            var values = (Vector4[])held.Values.Clone();
            foreach (var field in HeldLayout.All)
                if ((readable & HeldLayout.Bit(field)) == 0)
                    values[(int)field] = Vector4.Zero;
            return new HeldRead(values, readable, held.Body, held.MainHand, held.OffHand, held.ShaderProblem);
        }

        public void WriteHeld(LookActor actor, HeldField field, Vector4 value)
        {
            if (!GPoseIndices.InRange(actor.ObjectIndex))
                throw new InvalidOperationException($"write on object {actor.ObjectIndex}");
            if (!Exists(actor))
                throw new InvalidOperationException($"write on a stale actor {actor.ObjectIndex}");
            Calls.Add($"Write {actor.ObjectIndex} {field}");
            // Only the field's own components, as the game layer writes them.
            ref var held = ref Actors[actor.ObjectIndex].Values[(int)field];
            for (var i = 0; i < HeldLayout.Components(field); i++)
                held[i] = value[i];
        }

        public int Count(string call) => Calls.Count(made => made == call);

        public Vector4 Value(int index, HeldField field) => Actors[index].Values[(int)field];
    }

    private static (FakeGame Game, LookHolds Holds) Make()
    {
        var game = new FakeGame();
        game.Add(You, YourAddress);
        return (game, new LookHolds(game));
    }

    private static Dictionary<HeldField, Vector4> One(HeldField field, Vector4 value) => new() { [field] = value };

    private static bool Near(Vector4 a, Vector4 b) => Vector4.Distance(a, b) < 1e-5f;

    // ---- The colour transform ----

    private static void ColourRoundTrip()
    {
        float[] samples = [0, 1e-6f, .01f, .25f, .5f, .75f, 1, 1.5f, 4, -.25f, -1, -3];
        var stored = samples.All(x => MathF.Abs(ShaderColour.Square(ShaderColour.Root(x)) - x) <= 1e-5f * MathF.Max(1, MathF.Abs(x)));
        Check(stored, "Colour transform: stored → shown → stored gives the value back, negatives and values above 1 too");
        var shown = samples.All(x => MathF.Abs(ShaderColour.Root(ShaderColour.Square(x)) - x) <= 1e-5f * MathF.Max(1, MathF.Abs(x)));
        Check(shown, "Colour transform: shown → stored → shown gives the value back");
        var colour = new Vector4(.04f, .36f, 1.21f, -.09f);
        Check(Near(ShaderColour.ToStored(ShaderColour.ToDisplay(colour)), colour), "Colour transform: a whole colour round trips, each component on its own");
        Check(Near(ShaderColour.ToDisplay(colour), new Vector4(.2f, .6f, 1.1f, -.3f)), "Colour transform: shown as the square root of each component");
    }

    private static void ColourKnownValues()
    {
        Check(ShaderColour.Root(.25f) == .5f && ShaderColour.Square(.5f) == .25f, "Colour transform: .25 stored shows as .5, .5 shown stores as .25 (Brio's)");
        Check(ShaderColour.Square(-.5f) == -.25f, "Colour transform: the square keeps the sign (Brio's)");
        Check(ShaderColour.Root(-.25f) == -.5f, "Colour transform: the root keeps the sign too (Brio's drops it), so the two undo each other");
        Check(ShaderColour.Root(0) == 0 && ShaderColour.Square(0) == 0 && ShaderColour.Root(1) == 1 && ShaderColour.Square(1) == 1,
            "Colour transform: 0 and 1 stay as they are");
    }

    // ---- The layout ----

    private static void EyeOrder()
    {
        Check(HeldLayout.Source(HeldField.LeftEyeColor).StartsWith("CustomizeParameter.LeftColor", StringComparison.Ordinal)
            && HeldLayout.ShaderOffset(HeldField.LeftEyeColor) == 0x40 && HeldLayout.Label(HeldField.LeftEyeColor) == "Left eye",
            "Eye order: the left eye is ClientStructs' LeftColor at +0x40 (Brio's right)");
        Check(HeldLayout.Source(HeldField.RightEyeColor).StartsWith("CustomizeParameter.RightColor", StringComparison.Ordinal)
            && HeldLayout.ShaderOffset(HeldField.RightEyeColor) == 0x50 && HeldLayout.Label(HeldField.RightEyeColor) == "Right eye",
            "Eye order: the right eye is ClientStructs' RightColor at +0x50 (Brio's left)");
        Check(HeldLayout.ShaderOffset(HeldField.SkinColor) == 0 && HeldLayout.ShaderOffset(HeldField.MuscleTone) == 0 && HeldLayout.ShaderOffset(HeldField.LipColor) == 0x10
            && HeldLayout.ShaderOffset(HeldField.HairColor) == 0x20 && HeldLayout.ShaderOffset(HeldField.HighlightsColor) == 0x30
            && HeldLayout.ShaderOffset(HeldField.FeatureColor) == 0x60 && HeldLayout.ShaderOffset(HeldField.CharacterTint) == -1,
            "Layout: the shader colours at p7-map's offsets (skin and muscle tone +0x0, lips +0x10, hair +0x20, highlights +0x30, feature +0x60); a tint none");
        Check(HeldLayout.Source(HeldField.HairColor) == "CustomizeParameter.MainColor" && HeldLayout.Source(HeldField.HighlightsColor) == "CustomizeParameter.MeshColor"
            && HeldLayout.Source(HeldField.FeatureColor) == "CustomizeParameter.OptionColor" && HeldLayout.Source(HeldField.MuscleTone) == "CustomizeParameter.SkinColor (W)",
            "Layout: hair, highlights, feature and muscle tone by ClientStructs' names");
        Check(HeldLayout.Find("lefteyecolor") == HeldField.LeftEyeColor && HeldLayout.Find("SwimmingWetness") == HeldField.SwimmingWetness
            && HeldLayout.Find("Wetness") == null && HeldLayout.Find("99") == null, "Layout: fields found by name, case ignored; unknown names and numbers outside the list not");
    }

    private static void LayoutGroups()
    {
        Check((HeldFields.Extended & HeldFields.Shader) == HeldFields.None && (HeldFields.Extended | HeldFields.Shader) == HeldFields.All,
            "Layout: the extended and shader groups split every field between them");
        Check(HeldLayout.All.Length == HeldLayout.Count && HeldLayout.All.Aggregate(HeldFields.None, (all, field) => all | HeldLayout.Bit(field)) == HeldFields.All,
            "Layout: one bit per field, all of them in All");
        Check(HeldLayout.Components(HeldField.CharacterTint) == 4 && HeldLayout.Components(HeldField.LipColor) == 4 && HeldLayout.Components(HeldField.WetnessDepth) == 1
            && HeldLayout.Components(HeldField.MuscleTone) == 1 && HeldLayout.Components(HeldField.SkinColor) == 3 && HeldLayout.Components(HeldField.LeftEyeColor) == 3,
            "Layout: tints and lips four components, wetness and muscle tone one, the other colours three");
        Check(HeldLayout.Object(HeldField.MainHandTint) == HeldObject.MainHand && HeldLayout.Object(HeldField.OffHandTint) == HeldObject.OffHand
            && HeldLayout.Object(HeldField.CharacterTint) == HeldObject.Body && HeldLayout.Object(HeldField.HairColor) == HeldObject.Body,
            "Layout: the weapon tints on their weapons' draw objects, the rest on the body's");
        Check(HeldLayout.Coloured(HeldField.SkinColor) && HeldLayout.Coloured(HeldField.LipColor) && !HeldLayout.Coloured(HeldField.MuscleTone)
            && !HeldLayout.Coloured(HeldField.CharacterTint) && !HeldLayout.Coloured(HeldField.WetnessDepth),
            "Layout: only the shader colours go through the colour transform, not the muscle tone or the tints");
        Check(HeldLayout.Same(HeldField.SkinColor, new Vector4(1, 2, 3, 9), new Vector4(1, 2, 3, 7)) && !HeldLayout.Same(HeldField.SkinColor, new Vector4(1, 2, 3, 0), new Vector4(1, 2, 4, 0))
            && HeldLayout.Same(HeldField.MuscleTone, new Vector4(5, 0, 0, 0), new Vector4(5, 1, 1, 1)) && !HeldLayout.Same(HeldField.CharacterTint, White, new Vector4(1, 1, 1, .5f)),
            "Layout: two values are the same when the field's own components are");
        Check(HeldLayout.Finite(HeldField.WetnessDepth, new Vector4(1, float.NaN, 0, 0)) && !HeldLayout.Finite(HeldField.SkinColor, new Vector4(1, float.NaN, 0, 0))
            && !HeldLayout.Finite(HeldField.CharacterTint, new Vector4(1, 1, 1, float.PositiveInfinity)), "Layout: only the field's own components need to be finite");
    }

    // ---- The held table ----

    private static void SetWritesAtOnce()
    {
        var (game, holds) = Make();
        var red = new Vector4(1, 0, 0, .5f);
        Check(holds.Set(You, One(HeldField.CharacterTint, red)) == null, "Set: a tint is set");
        Check(game.Count($"Write {You} CharacterTint") == 1 && game.Value(You, HeldField.CharacterTint) == red, "Set: written at once");
        var held = holds.Find(You)?.Fields[HeldField.CharacterTint];
        Check(held != null && held.Value == red && held.First == White && held.FirstObject == YourAddress + 0x100,
            "Set: our value held, with the value and draw object found first");
        Check(holds.HeldOn(You, YourAddress) == HeldFields.CharacterTint && holds.HeldOn(You, OtherAddress) == HeldFields.None,
            "Set: the held fields are the actor's own (index and address)");
    }

    private static void StepRewritesOnlyChanged()
    {
        var (game, holds) = Make();
        var wet = new Vector4(.7f, 0, 0, 0);
        holds.Set(You, One(HeldField.SwimmingWetness, wet));
        game.Calls.Clear();
        holds.Step();
        Check(game.Calls.Count == 0, "Step: nothing written while the game keeps our value");
        game.Actors[You].Values[(int)HeldField.SwimmingWetness] = Vector4.Zero;
        holds.Step();
        Check(game.Count($"Write {You} SwimmingWetness") == 1 && game.Value(You, HeldField.SwimmingWetness) == wet, "Step: the game's change is written over with ours");
        Check(holds.Find(You)!.Fields[HeldField.SwimmingWetness].Rewrites == 1 && holds.Rewrites == 1, "Step: the rewrite is counted, per field and in all");
        holds.Step();
        Check(game.Calls.Count == 1, "Step: then nothing again");
        Check(holds.Find(You)!.Fields[HeldField.SwimmingWetness].First == Vector4.Zero, "Step: the first found stays the value before our set");
    }

    private static void SetRefusals()
    {
        var (game, holds) = Make();
        Check(holds.Set(You, new Dictionary<HeldField, Vector4>()) != null, "Refused: a set with no value");
        Check(holds.Set(You, One(HeldField.SkinColor, new Vector4(float.NaN, 0, 0, 0))) != null, "Refused: a colour that isn't a finite number");
        Check(holds.Set(You, One(HeldField.OffHandTint, White)) is { } noWeapon && noWeapon.Contains("off hand", StringComparison.Ordinal),
            "Refused: an off hand tint with no off hand drawn, saying so");
        var both = new Dictionary<HeldField, Vector4> { [HeldField.CharacterTint] = new Vector4(0, 1, 0, 1), [HeldField.OffHandTint] = White };
        Check(holds.Set(You, both) != null && game.Calls.Count == 0 && holds.Count == 0, "Refused: one bad value and nothing is written or held");
        game.Actors[You].Human = false;
        Check(holds.Set(You, One(HeldField.HairColor, White)) != null && game.Calls.Count == 0, "Refused: a shader colour on an actor that isn't a human");
        Check(holds.Set(You, One(HeldField.WetnessDepth, new Vector4(2, float.NaN, 0, 0))) == null, "Set: a wetness with junk past its one component is fine");
    }

    private static void GuardRefuses()
    {
        var (game, holds) = Make();
        game.Add(0, 0x1000);
        game.Add(199, 0x2000);
        game.Add(440, 0x3000);
        foreach (var index in new[] { 0, 199, 440 })
            Check(holds.Set(index, One(HeldField.CharacterTint, White)) is { } why && why.Contains("Only GPose actors", StringComparison.Ordinal),
                $"range guard: object {index} refused");
        Check(holds.Release(199, HeldFields.All) != null, "range guard: a release on object 199 refused");
        Check(holds.Set(200, One(HeldField.CharacterTint, White)) != null, "Guard: an untracked 200 (the usual EventNpc) refused");
        game.Untracked.Add(You);
        Check(holds.Set(You, One(HeldField.CharacterTint, White)) != null, "Guard: an untracked actor refused");
        game.Untracked.Clear();
        game.InGPose = false;
        Check(holds.Set(You, One(HeldField.CharacterTint, White)) == ActorAppearances.NotGPosing, "Guard: out of GPose refused");
        Check(game.Calls.Count == 0 && holds.Count == 0, "Guard: no game call and nothing held");
    }

    private static void FirstFoundPerField()
    {
        var (game, holds) = Make();
        holds.Set(You, One(HeldField.CharacterTint, new Vector4(1, 0, 0, 1)));
        holds.Set(You, One(HeldField.CharacterTint, new Vector4(0, 0, 1, 1)));
        Check(holds.Find(You)!.Fields[HeldField.CharacterTint].First == White, "Baseline: a second set keeps the first found");
        game.Actors[You].Values[(int)HeldField.WeatherWetness] = new Vector4(.3f, 0, 0, 0);
        holds.Set(You, One(HeldField.WeatherWetness, new Vector4(.9f, 0, 0, 0)));
        Check(holds.Find(You)!.Fields[HeldField.WeatherWetness].First == new Vector4(.3f, 0, 0, 0), "Baseline: another field's first found is taken at its own first set");
        game.Calls.Clear();
        holds.Release(You, HeldFields.CharacterTint);
        Check(game.Calls.SequenceEqual([$"Write {You} CharacterTint"]) && game.Value(You, HeldField.CharacterTint) == White,
            "Baseline: a release puts back that field's first found only");
        Check(holds.HeldOn(You, YourAddress) == HeldFields.WeatherWetness, "Baseline: the other field is still held");
    }

    private static void ReleasePutsBackOnce()
    {
        var (game, holds) = Make();
        holds.Set(You, new Dictionary<HeldField, Vector4> { [HeldField.LeftEyeColor] = new Vector4(.9f, .9f, .9f, 0), [HeldField.MuscleTone] = new Vector4(1.5f, 0, 0, 0) });
        game.Calls.Clear();
        Check(holds.Release(You, HeldFields.Shader) == null && game.Calls.Count == 2, "Release: each held field put back once");
        Check(game.Value(You, HeldField.LeftEyeColor) == new Vector4(.1f, .2f, .3f, 0) && game.Value(You, HeldField.MuscleTone).X == .8f, "Release: as first found");
        Check(holds.Count == 0, "Release: an actor with nothing held left goes from the table");
        holds.Step();
        Check(game.Calls.Count == 2, "Release: no longer written by the tick");
        holds.Set(You, One(HeldField.CharacterTint, White));
        game.Calls.Clear();
        holds.Release(You, HeldFields.All);
        Check(game.Calls.Count == 0, "Release: a field whose value is the first found isn't written");
        Check(holds.Release(You, HeldFields.All) == null && game.Calls.Count == 0, "Release: nothing held, nothing written");
    }

    private static void NewDrawObject()
    {
        var (game, holds) = Make();
        var red = new Vector4(1, 0, 0, 1);
        holds.Set(You, One(HeldField.CharacterTint, red));
        game.Actors[You].Redraw(.5f);
        game.Calls.Clear();
        holds.Step();
        var held = holds.Find(You)!.Fields[HeldField.CharacterTint];
        Check(held.FirstObject == game.Actors[You].Body && held.First == new Vector4(.5f, 1, 1, 1), "New draw object: its own value taken as the first found");
        Check(game.Count($"Write {You} CharacterTint") == 1 && game.Value(You, HeldField.CharacterTint) == red, "New draw object: ours written on it");
        game.Calls.Clear();
        holds.Release(You, HeldFields.CharacterTint);
        Check(game.Value(You, HeldField.CharacterTint) == new Vector4(.5f, 1, 1, 1), "New draw object: a release puts back its value, not the old object's");
        holds.Set(You, One(HeldField.CharacterTint, red));
        game.Actors[You].Redraw(.25f);
        game.Calls.Clear();
        holds.Release(You, HeldFields.CharacterTint);
        Check(game.Calls.Count == 0 && game.Value(You, HeldField.CharacterTint) == new Vector4(.25f, 1, 1, 1),
            "New draw object: a release before the tick saw it writes nothing on it");
    }

    private static void MissingWeaponKept()
    {
        var (game, holds) = Make();
        var blue = new Vector4(0, 0, 1, 1);
        holds.Set(You, One(HeldField.MainHandTint, blue));
        game.Actors[You].MainHand = 0;
        game.Calls.Clear();
        holds.Step();
        Check(game.Calls.Count == 0 && holds.HeldOn(You, YourAddress) == HeldFields.MainHandTint, "Missing weapon: skipped by the tick, still held");
        game.Actors[You].MainHand = YourAddress + 0x5000;
        game.Actors[You].Values[(int)HeldField.MainHandTint] = White;
        holds.Step();
        Check(game.Value(You, HeldField.MainHandTint) == blue && holds.Find(You)!.Fields[HeldField.MainHandTint].FirstObject == YourAddress + 0x5000,
            "Missing weapon: once drawn again, its own value first found and ours written");
    }

    private static void ActorGoing()
    {
        var (game, holds) = Make();
        holds.Set(You, One(HeldField.CharacterTint, new Vector4(0, 1, 0, 1)));
        game.Calls.Clear();
        Check(holds.ActorGone(You) && holds.Count == 0 && game.Calls.Count == 0, "Actor gone: forgotten with no game call");
        holds.Set(You, One(HeldField.CharacterTint, new Vector4(0, 1, 0, 1)));
        game.Actors[You].Address = OtherAddress;
        game.Calls.Clear();
        holds.Step();
        Check(holds.Count == 0 && game.Calls.Count == 0, "Actor gone: the tick drops an actor no longer at its address, unwritten");
        game.Actors[You].Address = YourAddress;
        holds.Set(You, One(HeldField.CharacterTint, new Vector4(0, 1, 0, 1)));
        game.Untracked.Add(You);
        game.Calls.Clear();
        holds.Step();
        Check(holds.Count == 0 && game.Calls.Count == 0, "Actor gone: the tick drops an actor no longer tracked, unwritten");
    }

    private static void AnotherActorAtIndex()
    {
        var (game, holds) = Make();
        holds.Set(You, One(HeldField.CharacterTint, new Vector4(0, 1, 0, 1)));
        game.Add(You, OtherAddress);
        game.Calls.Clear();
        Check(holds.Release(You, HeldFields.All) == null && holds.Count == 0 && game.Calls.Count == 0,
            "Another actor at the index: a release forgets the old entry unwritten");
        holds.Set(You, One(HeldField.SkinColor, new Vector4(.5f, .5f, .5f, 0)));
        game.Add(You, YourAddress);
        holds.Set(You, One(HeldField.WeatherWetness, new Vector4(.5f, 0, 0, 0)));
        Check(holds.Find(You)!.Actor.Address == YourAddress && holds.HeldOn(You, YourAddress) == HeldFields.WeatherWetness,
            "Another actor at the index: a set starts its own entry, the old one's fields gone");
    }

    private static void ExitsForget()
    {
        foreach (var exit in new[] { LookExit.GPoseEnded, LookExit.ZoneChanged, LookExit.Logout })
        {
            var (game, holds) = Make();
            holds.Set(You, One(HeldField.CharacterTint, new Vector4(0, 1, 0, 1)));
            game.Calls.Clear();
            Check(holds.Exit(exit).Count == 0 && holds.Count == 0 && game.Calls.Count == 0, $"Exit {exit}: forgotten with no game call");
        }
    }

    private static void UnloadPutsBack()
    {
        foreach (var exit in new[] { LookExit.Unload, LookExit.UnloadWithoutPenumbra })
        {
            var (game, holds) = Make();
            game.Add(Other, OtherAddress);
            holds.Set(You, new Dictionary<HeldField, Vector4> { [HeldField.CharacterTint] = new Vector4(0, 1, 0, 1), [HeldField.HairColor] = new Vector4(.9f, 0, 0, 0) });
            holds.Set(Other, One(HeldField.CharacterTint, new Vector4(0, 0, 1, 1)));
            game.Calls.Clear();
            var results = holds.Exit(exit, index => index == Other);
            Check(results.Count == 2 && results[0].Actor.ObjectIndex == You && results[0].Written == (HeldFields.CharacterTint | HeldFields.HairColor),
                $"Exit {exit}: every held field put back on the actor");
            Check(game.Value(You, HeldField.CharacterTint) == White && game.Value(You, HeldField.HairColor) == Vector4.Zero, $"Exit {exit}: as first found");
            Check(results[1].Written == HeldFields.None && game.Value(Other, HeldField.CharacterTint) == new Vector4(0, 0, 1, 1) && game.Calls.Count == 2,
                $"Exit {exit}: our spawn, deleted next, left unwritten");
            Check(holds.Count == 0, $"Exit {exit}: the table empty");
        }
    }

    private static void UnloadLeavesChangedActor()
    {
        var (game, holds) = Make();
        holds.Set(You, One(HeldField.CharacterTint, new Vector4(0, 1, 0, 1)));
        game.Add(You, OtherAddress);
        game.Calls.Clear();
        var results = holds.Exit(LookExit.Unload);
        Check(results.Count == 1 && results[0].Written == HeldFields.None && game.Calls.Count == 0, "Unload: an actor no longer at its address is left");
        var (game2, holds2) = Make();
        holds2.Set(You, One(HeldField.CharacterTint, new Vector4(0, 1, 0, 1)));
        game2.Actors[You].Redraw(.5f);
        game2.Calls.Clear();
        Check(holds2.Exit(LookExit.Unload)[0].Written == HeldFields.None && game2.Calls.Count == 0, "Unload: a field on a draw object made since isn't written");
    }

    private static void StepOutsideGPose()
    {
        var (game, holds) = Make();
        holds.Set(You, One(HeldField.CharacterTint, new Vector4(0, 1, 0, 1)));
        game.InGPose = false;
        game.Calls.Clear();
        holds.Step();
        Check(holds.Count == 0 && game.Calls.Count == 0, "Step: out of GPose everything is forgotten with no game call");
    }
}
