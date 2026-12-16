using System.Numerics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;

namespace InstantPose.Game;

/// <summary>
/// The actor list's game calls on any tracked GPose actor, lifted from Instant Edit's <c>Services/Actors/ActorSpawner.cs</c> (revision
/// <c>99b5344a</c>): hide and show (<c>SetVisible</c>, <c>ShowAll</c>: the body by its draw object's visible flag, which the game leaves alone
/// on a hidden actor until a redraw, though it clears it itself on an actor it doesn't draw (off screen, out of draw range); the weapons by
/// each weapon slot's hide bit (<see cref="HideWeaponSlots"/>), set again every tick and put back to the actor's own slots on show. Never through <c>DrawDataContainer.HideWeapons</c> (Glamourer hooks it and vetoes it on an actor with its state) and never
/// the <c>DrawData</c> weapon-hidden flag (<c>IsWeaponHidden</c>, which alone moves no weapon, measured 2026-12-16): that flag stays the actor's
/// own setting, which its look reads and writes as ever. The ornament, a fashion accessory such as a
/// parasol, which is its own game object drawn on when its owner's body is hidden, by its draw object's visible flag), and Move to you
/// (<c>MoveToYou</c> with <c>PartnerPlacement.Grounded</c>: your drawn spot without your draw offset's height, the defaults written so GPose
/// doesn't put the actor back, and no draw offset of its own, which a redraw would add again). Each call finds the actor through the tracker
/// and touches it only while it still sits at its index; what was hidden is kept with the character and draw object it was hidden on. A
/// weapons setting the actor's look takes while it is hidden here becomes the slots put back on show (<see cref="FollowWeaponSetting"/>), and a
/// clone of it takes its own slots (<see cref="OwnWeaponSlots"/>). A redraw shows the actor again (a new draw object), and <see cref="Step"/>
/// then puts its weapon slots back. Framework thread only.
/// </summary>
internal sealed unsafe class ActorActions(ActorTracker tracker, Func<int> yourCopy, IPluginLog log)
{
    // What SetVisible hid, by object index: the character and draw object it hid, which another actor at the index or a redraw (a new,
    // shown draw object) no longer matches, the character's own weapon slots hidden (WeaponSlotsHidden), the ornament draw object hidden
    // here, or 0, and the draw object's visible flag before the first hide (the game clears it on an actor it doesn't draw: off screen, out
    // of draw range, the crowd limit), put back on show.
    private readonly Dictionary<int, HiddenActor> hidden = [];

    private readonly record struct HiddenActor(nint Character, nint Drawn, byte Weapons, nint Ornament, bool WasVisible);

    // The weapon slots: ClientStructs' WeaponData (main hand, off hand, system) and UnkWeaponData, the four HideWeapons walks.
    private const int WeaponSlotCount = 4;

    /// <summary>Every weapon slot hidden (<see cref="WeaponSlotsHidden"/>), as <c>HideWeapons(true)</c> leaves them.</summary>
    public const byte AllWeaponSlots = (1 << WeaponSlotCount) - 1;

    public int HiddenCount => hidden.Count;

    /// <summary>Whether the actor is drawn visible now (off when hidden here or when the game isn't drawing it), or null when it has no draw object.</summary>
    public bool? Visible(int objectIndex)
    {
        var character = CharacterAt(objectIndex);
        return character == null || character->GameObject.DrawObject == null ? null : character->GameObject.DrawObject->IsVisible;
    }

    /// <summary>Where the game draws the actor (its draw object's position, its draw offset and the game object's yaw), or null when it has no draw object. Reads only.</summary>
    public ActorPlace? Place(int objectIndex)
    {
        var character = CharacterAt(objectIndex);
        if (character == null || character->GameObject.DrawObject == null)
            return null;
        return new ActorPlace(character->GameObject.DrawObject->Object.Position, character->GameObject.DrawOffset, character->GameObject.Rotation);
    }

    /// <summary>
    /// Whether the actor is hidden here (<see cref="SetVisible"/>) and still is: the same character at the index, its draw object the one
    /// hidden with its visible flag still off, or none mid-redraw. Not the game's own not drawing (off screen, out of draw range), which
    /// <see cref="Visible"/> reads the same. Reads only.
    /// </summary>
    public bool Hidden(int objectIndex)
    {
        if (!hidden.TryGetValue(objectIndex, out var was))
            return false;
        var character = CharacterAt(objectIndex);
        if (character == null || (nint)character != was.Character)
            return false;
        var drawn = character->GameObject.DrawObject;
        return drawn == null || (nint)drawn == was.Drawn && !drawn->IsVisible;
    }

    /// <summary>
    /// Hides or shows the actor with its weapons and ornament; why not, or null. A show of an actor hidden here puts its visible flag back as it
    /// was before the hide, so one the game wasn't drawing isn't forced drawn; any other actor's flag is set.
    /// </summary>
    public string? SetVisible(int objectIndex, bool visible)
    {
        var character = CharacterAt(objectIndex);
        if (character == null)
            return "The actor is gone.";
        var drawn = character->GameObject.DrawObject;
        if (drawn == null)
            return "The actor is still loading.";
        Settle(objectIndex, character);
        if (!visible)
        {
            // The actor's own weapon slots and visible flag from the first hide (kept over a weapon drawn, which may rewrite them): put back on show.
            var kept = hidden.TryGetValue(objectIndex, out var was);
            var weapons = kept ? was.Weapons : WeaponSlotsHidden(character);
            var wasVisible = kept ? was.WasVisible : drawn->IsVisible;
            drawn->IsVisible = false;
            HideWeaponSlots(character);
            hidden[objectIndex] = new HiddenActor((nint)character, (nint)drawn, weapons, HideOrnament(character, kept ? was.Ornament : 0), wasVisible);
        }
        else if (hidden.Remove(objectIndex, out var shown))
        {
            drawn->IsVisible = shown.WasVisible;
            ShowRest(character, shown);
        }
        else
            drawn->IsVisible = true;
        return null;
    }

    /// <summary>
    /// Called every framework tick: an actor hidden here that a redraw showed again (a new draw object) gets its weapon slots back as they were
    /// and its ornament shown, and is forgotten; one still hidden gets its weapon slots hidden again where a bit was cleared (a weapon drawn, a
    /// plugin's write) and its ornament hidden again, a new one too (whether the game shows an ornament again by itself is unmeasured).
    /// </summary>
    public void Step()
    {
        if (hidden.Count == 0)
            return;
        foreach (var objectIndex in hidden.Keys.ToArray())
        {
            var character = CharacterAt(objectIndex);
            // Mid-redraw (no draw object) nothing is written; an actor gone is the tracker's to forget.
            if (character == null || !Settle(objectIndex, character) || character->GameObject.DrawObject == null)
                continue;
            var was = hidden[objectIndex];
            HideWeaponSlots(character);
            hidden[objectIndex] = was with { Ornament = HideOrnament(character, was.Ornament) };
        }
    }

    /// <summary>The actor's own weapon slots hidden (<see cref="WeaponSlotsHidden"/>) while it is hidden here (its slots then read our hide), or null.</summary>
    public byte? OwnWeaponSlots(int objectIndex, nint address)
    {
        if (!hidden.ContainsKey(objectIndex))
            return null;
        var character = CharacterAt(objectIndex);
        return character != null && (nint)character == address && Settle(objectIndex, character) ? hidden[objectIndex].Weapons : null;
    }

    /// <summary>
    /// A weapons-hidden setting the actor's look just took (the game's <c>HideWeapons</c> or Glamourer's, which set or clear every slot): on an
    /// actor hidden here its slots put back on show become that setting's, and its weapons are hidden again at once. Nothing on another actor.
    /// </summary>
    public void FollowWeaponSetting(int objectIndex, nint address, bool weaponsHidden)
    {
        if (!hidden.ContainsKey(objectIndex))
            return;
        var character = CharacterAt(objectIndex);
        if (character == null || (nint)character != address)
            return;
        // Kept before Settle, so an actor a redraw showed again since the last tick gets the new setting's slots back, not the old ones.
        hidden[objectIndex] = hidden[objectIndex] with { Weapons = weaponsHidden ? AllWeaponSlots : (byte)0 };
        // Mid-redraw nothing is written, as in Step.
        if (Settle(objectIndex, character) && character->GameObject.DrawObject != null)
            HideWeaponSlots(character);
    }

    /// <summary>
    /// Shows again every actor hidden here that still sits at its index, and forgets them all: the plugin unloads. The body only on the draw
    /// object hidden here (a redraw's new one the game shows itself), its visible flag back as it was before the hide; the weapon slots back to
    /// the actor's own and the ornament shown either way.
    /// </summary>
    public void ShowAll()
    {
        foreach (var (objectIndex, was) in hidden)
        {
            try
            {
                var character = CharacterAt(objectIndex);
                if (character == null || (nint)character != was.Character)
                    continue;
                // Never written off here: a flag the game turned on since the hide stays on.
                if (was.WasVisible && character->GameObject.DrawObject != null && (nint)character->GameObject.DrawObject == was.Drawn)
                    character->GameObject.DrawObject->IsVisible = true;
                ShowRest(character, was);
            }
            catch (Exception error)
            {
                log.Warning(error, $"Could not show actor {objectIndex} again.");
            }
        }
        hidden.Clear();
    }

    /// <summary>The tracker dropped the actor at the index: what was hidden there is forgotten, nothing is written.</summary>
    public void Forget(int objectIndex) => hidden.Remove(objectIndex);

    /// <summary>
    /// Which weapon slots are hidden, one bit per slot (bit 0 the main hand): each slot's hide bit, ClientStructs' <c>DrawObjectData.IsHidden</c>
    /// (bit 1 of its <c>State</c> byte, <c>DrawData</c> + 0x70 + slot * 0x70). The game's <c>HideWeapons</c> sets or clears that bit on all four
    /// slots (with the weapon-hidden flag and a native call per loaded slot), and the game draws each weapon by it: the bit alone hides the weapon
    /// one frame later and holds, with or without a Glamourer state, and cleared it shows the weapon again (measured 2026-12-15/16). The game's
    /// visibility check skips the bit in character modes 5 and 6 (crafting, gathering), so it may not hide a weapon there.
    /// </summary>
    public static byte WeaponSlotsHidden(Character* character)
    {
        byte slots = 0;
        for (var slot = 0; slot < WeaponSlotCount; slot++)
            if (WeaponSlot(character, slot).IsHidden)
                slots |= (byte)(1 << slot);
        return slots;
    }

    /// <summary>
    /// Hides every weapon slot of the character by its hide bit (<see cref="WeaponSlotsHidden"/>), only that bit written. Set again every tick by
    /// the callers: a redraw of an actor with a Glamourer state puts Glamourer's weapons shown back, clearing it.
    /// </summary>
    public static void HideWeaponSlots(Character* character)
    {
        for (var slot = 0; slot < WeaponSlotCount; slot++)
        {
            ref var weapon = ref WeaponSlot(character, slot);
            if (!weapon.IsHidden)
                weapon.IsHidden = true;
        }
    }

    /// <summary>Puts each weapon slot's hide bit back as <paramref name="slots"/> has it (<see cref="WeaponSlotsHidden"/>), only that bit written.</summary>
    public static void ShowWeaponSlots(Character* character, byte slots)
    {
        for (var slot = 0; slot < WeaponSlotCount; slot++)
        {
            ref var weapon = ref WeaponSlot(character, slot);
            var hide = (slots & (1 << slot)) != 0;
            if (weapon.IsHidden != hide)
                weapon.IsHidden = hide;
        }
    }

    /// <summary>
    /// Hides the character's ornament (a fashion accessory such as a parasol: its own game object, drawn on when its owner's body is hidden) by
    /// its draw object's visible flag. The draw object hidden here: this one when it was shown, <paramref name="hiddenBefore"/> again when it is
    /// that one, else 0 (no ornament, or one not shown that was never hidden here).
    /// </summary>
    public static nint HideOrnament(Character* character, nint hiddenBefore)
    {
        var drawn = OrnamentOf(character);
        if (drawn == null)
            return 0;
        if (drawn->IsVisible)
        {
            drawn->IsVisible = false;
            return (nint)drawn;
        }
        return (nint)drawn == hiddenBefore ? hiddenBefore : 0;
    }

    /// <summary>Shows the character's ornament again when its draw object is the one <see cref="HideOrnament"/> hid (<paramref name="hidden"/>).</summary>
    public static void ShowOrnament(Character* character, nint hidden)
    {
        var drawn = OrnamentOf(character);
        if (drawn != null && hidden != 0 && (nint)drawn == hidden)
            drawn->IsVisible = true;
    }

    /// <summary>
    /// Puts the actor at your drawn spot, facing your way: its game object and its defaults (GPose soon puts an actor back on them) and its draw
    /// object, with no draw offset. The spot is your drawn one without your draw offset's height, so your heels don't lift the actor off the
    /// floor; Instant Edit's <c>MoveToYou</c>. The place and turn written, or why not.
    /// </summary>
    public (Vector3 Spot, Quaternion Turn)? MoveToYou(int objectIndex, out string? problem)
    {
        problem = null;
        var you = CharacterAt(yourCopy());
        if (you == null || you->GameObject.DrawObject == null)
        {
            problem = "Your GPose character isn't loaded yet.";
            return null;
        }
        var character = CharacterAt(objectIndex);
        if (character == null || character->GameObject.DrawObject == null)
        {
            problem = character == null ? "The actor is gone." : "The actor is still loading.";
            return null;
        }
        var drawnYou = you->GameObject.DrawObject;
        var spot = drawnYou->Object.Position with { Y = drawnYou->Object.Position.Y - you->GameObject.DrawOffset.Y };
        var facing = you->GameObject.Rotation;
        var turn = drawnYou->Object.Rotation;
        var drawn = character->GameObject.DrawObject;
        character->GameObject.DrawOffset = default;
        character->GameObject.Position = spot;
        character->GameObject.DefaultPosition = spot;
        character->GameObject.Rotation = facing;
        character->GameObject.DefaultRotation = facing;
        drawn->Object.Position = spot;
        drawn->Object.Rotation = turn;
        return (spot, turn);
    }

    /// <summary>
    /// Puts the actor at a grounded spot facing <paramref name="yaw"/> (a scene load, P8.3a), as <see cref="MoveToYou"/> puts it at yours: its
    /// game object and its defaults, its draw object, and no draw offset. The caller gives only Instant Pose's own spawns. Why not, or null.
    /// </summary>
    public string? PlaceAt(int objectIndex, Vector3 spot, float yaw)
    {
        if (!GPoseIndices.InRange(objectIndex))
            return "That isn't a GPose actor.";
        var character = CharacterAt(objectIndex);
        if (character == null || character->GameObject.DrawObject == null)
            return character == null ? "The actor is gone." : "The actor is still loading.";
        var drawn = character->GameObject.DrawObject;
        character->GameObject.DrawOffset = default;
        character->GameObject.Position = spot;
        character->GameObject.DefaultPosition = spot;
        character->GameObject.Rotation = yaw;
        character->GameObject.DefaultRotation = yaw;
        drawn->Object.Position = spot;
        drawn->Object.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw);
        return null;
    }

    // Whether the actor at the index is still hidden here. An entry for another character at the index is dropped with nothing written; one
    // whose body is shown again (a redraw's new draw object, which the game shows, or ours shown by something else) gets its weapons and
    // ornament back, then is dropped. Kept while the draw object is gone mid-redraw.
    private bool Settle(int objectIndex, Character* character)
    {
        if (!hidden.TryGetValue(objectIndex, out var was))
            return false;
        if ((nint)character != was.Character)
        {
            hidden.Remove(objectIndex);
            return false;
        }
        var drawn = character->GameObject.DrawObject;
        if (drawn == null || (nint)drawn == was.Drawn && !drawn->IsVisible)
            return true;
        hidden.Remove(objectIndex);
        ShowRest(character, was);
        return false;
    }

    // The weapon slots back to the character's own and the ornament hidden here shown again.
    private static void ShowRest(Character* character, HiddenActor was)
    {
        ShowWeaponSlots(character, was.Weapons);
        ShowOrnament(character, was.Ornament);
    }

    // WeaponData's three slots, then UnkWeaponData's one (0x70 apart from DrawData + 0x10).
    private static ref DrawObjectData WeaponSlot(Character* character, int slot) =>
        ref slot < 3 ? ref character->DrawData.WeaponData[slot] : ref character->DrawData.UnkWeaponData[slot - 3];

    private static DrawObject* OrnamentOf(Character* character) =>
        character->OrnamentData.OrnamentObject == null ? null : character->OrnamentData.OrnamentObject->DrawObject;

    private Character* CharacterAt(int objectIndex) => tracker.Find(objectIndex) is { } actor ? tracker.Validate(actor) : null;
}
