namespace InstantPose.Game;

/// <summary>
/// One actor's redraw override (p7-map decision 8): the actor (object index and address), the look its values come from, and the parts that are
/// ours (<see cref="Fields"/>, only parts of <see cref="LookOverrides.Kept"/>). The other parts of <see cref="Values"/> mean nothing.
/// </summary>
internal sealed record LookOverride(LookActor Actor, ActorLook Values, LookFields Fields)
{
    /// <summary>The parts the create hook writes into the game's create call (<see cref="LookReplay.Carried"/>).</summary>
    public LookFields Replayed => Fields & LookReplay.Carried;
}

/// <summary>
/// The override table (p7-map row P7.2), one entry per GPose actor (201 to 439, <see cref="GPoseIndices"/>), after Ktisis's override layer
/// (<c>Editor/Characters/CharacterModule.cs</c>, GPL-3.0) but holding only what Instant Pose changed: the parts each set changed, in place or
/// by a redraw (<see cref="Register"/>), and a later set asking for a part held gives it the new value even when unchanged (<see cref="Update"/>),
/// so the table never replays a value older than the one set. An entry is the actor's own: another actor at the index starts its own entry, the old one dropped. Every change hands the
/// detours a new snapshot (<see cref="Snapshot"/>, never changed once made) through the callback, which turns the hooks on while the table
/// holds an entry and off when it empties (<see cref="WantsHooks"/>). No game access: the offline tests compile this file. Framework thread only.
/// </summary>
internal sealed class LookOverrides(Action<LookOverride[]>? changed = null)
{
    /// <summary>The parts an entry may hold: customize, gear (with dyes), weapons and the model id. The weapons are listed, not replayed.</summary>
    public const LookFields Kept = LookFields.Customize | LookFields.Gear | LookFields.Weapons | LookFields.ModelId;

    private readonly Dictionary<int, LookOverride> entries = [];

    public int Count => entries.Count;

    /// <summary>The entries by object index, as the detours read them.</summary>
    public LookOverride[] Snapshot { get; private set; } = [];

    /// <summary>Whether the create and enable draw hooks are wanted: on while the table holds an entry, off when it is empty.</summary>
    public static bool WantsHooks(IReadOnlyCollection<LookOverride> snapshot) => snapshot.Count > 0;

    /// <summary>The entry at the index, or null.</summary>
    public LookOverride? Find(int objectIndex) => entries.GetValueOrDefault(objectIndex);

    /// <summary>
    /// Adds <paramref name="fields"/> (those of <see cref="Kept"/>) to the actor's entry with <paramref name="look"/>'s values for them; a new
    /// entry for an actor without one or for another actor at the index. Nothing outside the GPose range. The actor's entry, or null.
    /// </summary>
    public LookOverride? Register(LookActor actor, ActorLook look, LookFields fields)
    {
        fields &= Kept;
        if (!GPoseIndices.InRange(actor.ObjectIndex))
            return null;
        var held = entries.TryGetValue(actor.ObjectIndex, out var old) && old.Actor == actor ? old : null;
        if (fields == LookFields.None)
            return held;
        entries[actor.ObjectIndex] = held == null
            ? new LookOverride(actor, look, fields)
            : held with { Values = held.Values.Merge(look, fields), Fields = held.Fields | fields };
        Publish();
        return entries[actor.ObjectIndex];
    }

    /// <summary>The actor's entry takes <paramref name="look"/>'s values for the parts of <paramref name="fields"/> it already holds; nothing is added. Whether it changed.</summary>
    public bool Update(LookActor actor, ActorLook look, LookFields fields)
    {
        if (!entries.TryGetValue(actor.ObjectIndex, out var held) || held.Actor != actor || (fields & held.Fields) == LookFields.None)
            return false;
        entries[actor.ObjectIndex] = held with { Values = held.Values.Merge(look, fields & held.Fields) };
        Publish();
        return true;
    }

    /// <summary>The actor at the index went: its entry is dropped.</summary>
    public bool Remove(int objectIndex)
    {
        if (!entries.Remove(objectIndex))
            return false;
        Publish();
        return true;
    }

    /// <summary>Every entry dropped (an exit); how many there were.</summary>
    public int Clear()
    {
        var count = entries.Count;
        if (count == 0)
            return 0;
        entries.Clear();
        Publish();
        return count;
    }

    private void Publish()
    {
        Snapshot = [.. entries.Values.OrderBy(entry => entry.Actor.ObjectIndex)];
        changed?.Invoke(Snapshot);
    }
}

/// <summary>
/// The replay into the game's <c>CharacterBase.Create</c> call (Ktisis's <c>CharacterModule.PreHandleCreate</c>, GPL-3.0): the entry's values
/// for the parts it holds written over the arguments the game passed, every other part left as the game passed it. The create call carries the
/// model id, the 26 customize bytes and the ten gear slots (the offline disassembly of <c>EnableDraw</c>, 2026-12-04: copies of <c>DrawData</c>'s
/// on its stack); the weapons and glasses go elsewhere, so they are not replayed. The head slot yields where the game passed something other
/// than <c>DrawData</c>'s head (<c>EnableDraw</c> swaps it under an unnamed <c>DrawData</c> flag; a hidden hat may do the same), where Ktisis
/// blanks the head itself for a hidden hat. No game access: the offline tests compile this file.
/// </summary>
internal static class LookReplay
{
    /// <summary>The parts the create call carries.</summary>
    public const LookFields Carried = LookFields.Customize | LookFields.Gear | LookFields.ModelId;

    /// <summary>
    /// Writes <paramref name="entry"/>'s replayed parts into the create call's model id, customize bytes and gear; the head left alone when
    /// <paramref name="headYields"/>. Nothing for an entry outside the GPose range. The parts written, and those of them that differed from
    /// what the game passed.
    /// </summary>
    public static (LookFields Written, LookFields Differed) Apply(LookOverride entry, ref uint modelId, Span<byte> customize, Span<LookGear> gear, bool headYields)
    {
        if (!GPoseIndices.InRange(entry.Actor.ObjectIndex))
            return (LookFields.None, LookFields.None);
        var fields = entry.Replayed;
        if (headYields)
            fields &= ~LookBits.GearSlot(0);
        var written = LookFields.None;
        var differed = LookFields.None;
        var values = entry.Values;
        for (var i = 0; i < Math.Min(ActorLook.CustomizeSize, customize.Length); i++)
        {
            var bit = LookBits.CustomizeByte(i);
            if ((fields & bit) == 0)
                continue;
            if (customize[i] != values.Customize[i])
                differed |= bit;
            customize[i] = values.Customize[i];
            written |= bit;
        }
        for (var slot = 0; slot < Math.Min(ActorLook.GearSlots, gear.Length); slot++)
        {
            var bit = LookBits.GearSlot(slot);
            if ((fields & bit) == 0)
                continue;
            if (gear[slot] != values.Gear[slot])
                differed |= bit;
            gear[slot] = values.Gear[slot];
            written |= bit;
        }
        if ((fields & LookFields.ModelId) != 0)
        {
            if (modelId != (uint)values.ModelId)
                differed |= LookFields.ModelId;
            modelId = (uint)values.ModelId;
            written |= LookFields.ModelId;
        }
        return (written, differed);
    }
}

/// <summary>
/// Ktisis's face and hair file checks (<c>Services/Data/CustomizeService.cs</c>, GPL-3.0, after its Xande path resolvers; used by
/// <c>Editor/Characters/CharacterModule.cs</c> lines 142 to 159): a human's face and hair models live at
/// <c>chara/human/c{id}/obj/face/f{face}/model/c{id}f{face}_fac.mdl</c> and <c>.../hair/h{hair}/model/c{id}h{hair}_hir.mdl</c>, the id from
/// the tribe and sex (<see cref="DataId"/>). A face counts as there when its file is, or, below 100, the file 100 above it: the game's own
/// faces for Highlanders are 1 to 4 (the CharaMakeType sheet, read 2026-12-04) with files only at 101 to 104, Ktisis's "highlander patch"
/// and its <c>FindBestFaceTypeFor</c>. Where Ktisis moves a missing face to the next one in its create hook, here a customize whose face or
/// hair has no model is refused before it reaches the game. No game access: the offline tests compile this file.
/// </summary>
internal static class LookFiles
{
    public const int Hairstyle = 6;

    private const byte Lalafell = 3, Roegadyn = 5;

    /// <summary>The customize bytes whose change makes the face check run, and the hair check.</summary>
    public static readonly LookFields FaceAsks = LookBits.CustomizeByte(ActorLook.Race) | LookBits.CustomizeByte(ActorLook.Sex)
        | LookBits.CustomizeByte(ActorLook.Tribe) | LookBits.CustomizeByte(ActorLook.Face);

    public static readonly LookFields HairAsks = LookBits.CustomizeByte(ActorLook.Race) | LookBits.CustomizeByte(ActorLook.Sex)
        | LookBits.CustomizeByte(ActorLook.Tribe) | LookBits.CustomizeByte(Hairstyle);

    /// <summary>The model folder's number for a tribe and sex (Ktisis's <c>CalcDataIdFor</c>): Midlanders 101 and 201, Highlanders 301 and 401, then by race.</summary>
    public static int DataId(byte tribe, byte sex)
    {
        var masculine = tribe switch
        {
            1 => 101,
            2 => 301,
            _ => LookSanitizer.RaceOf(tribe) switch
            {
                LookSanitizer.Elezen => 501,
                LookSanitizer.Miqote => 701,
                Roegadyn => 901,
                Lalafell => 1101,
                // Au Ra 1301, Hrothgar 1501, Viera 1701.
                var race => 1301 + (race - LookSanitizer.AuRa) * 200,
            },
        };
        return sex == LookSanitizer.Masculine ? masculine : masculine + 100;
    }

    public static string FacePath(int dataId, int face) => $"chara/human/c{dataId:D4}/obj/face/f{face:D4}/model/c{dataId:D4}f{face:D4}_fac.mdl";

    public static string HairPath(int dataId, int hair) => $"chara/human/c{dataId:D4}/obj/hair/h{hair:D4}/model/c{dataId:D4}h{hair:D4}_hir.mdl";

    /// <summary>Whether a face counts as there: its model, or below 100 the model 100 above it.</summary>
    public static bool FaceExists(int dataId, int face, Func<string, bool> exists) =>
        exists(FacePath(dataId, face)) || face < 100 && exists(FacePath(dataId, face + 100));

    public static bool HairExists(int dataId, int hair, Func<string, bool> exists) => exists(HairPath(dataId, hair));

    /// <summary>
    /// Why <paramref name="customize"/>'s face or hair has no model file, for a change that asked for <paramref name="asked"/>, or null. Only a
    /// player race's look (model id 0, race 1 to 8, tribe 1 to 16, sex 0 or 1) is checked; the face only when the change asks for race, sex,
    /// tribe or face, the hair only when it asks for race, sex, tribe or hairstyle.
    /// </summary>
    public static string? Problem(byte[] customize, LookFields asked, int modelId, Func<string, bool> exists)
    {
        var face = (asked & FaceAsks) != 0;
        var hair = (asked & HairAsks) != 0;
        if (!face && !hair || modelId != 0)
            return null;
        var (race, sex, tribe) = (customize[ActorLook.Race], customize[ActorLook.Sex], customize[ActorLook.Tribe]);
        if (race is < LookSanitizer.Hyur or > LookSanitizer.Viera || tribe is < 1 or > 16 || sex > LookSanitizer.Feminine)
            return null;
        var id = DataId(tribe, sex);
        var faceId = customize[ActorLook.Face];
        if (face && !FaceExists(id, faceId, exists))
            return $"Face {faceId} has no model for tribe {tribe}, sex {sex} (c{id:D4}): not written.";
        var hairId = customize[Hairstyle];
        if (hair && !HairExists(id, hairId, exists))
            return $"Hairstyle {hairId} has no model for tribe {tribe}, sex {sex} (c{id:D4}): not written.";
        return null;
    }
}
