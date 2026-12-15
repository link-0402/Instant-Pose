using System.Numerics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;

namespace InstantPose.Game;

/// <summary>
/// The actor list's game calls on any tracked GPose actor, lifted from Instant Edit's <c>Services/Actors/ActorSpawner.cs</c> (revision
/// <c>99b5344a</c>): hide and show (<c>SetVisible</c>, <c>ShowAll</c>: the body by its draw object's visible flag, which the game leaves alone
/// until a redraw; the weapons by the <c>DrawData</c> weapon-hidden bit (ClientStructs' <c>IsWeaponHidden</c>, <c>Flags2</c> at +0x23F bit 0),
/// from which the game writes each weapon draw object's visible flag again every frame (measured 2026-12-15), put back to the actor's own
/// setting on show. The bit is written directly, never through <c>DrawDataContainer.HideWeapons</c>: Glamourer hooks that call and puts its
/// state's value over ours, or records our hide as the actor's own in its state (the player's, for a GPose copy of you), measured 2026-12-15
/// on every spawn carrying a Glamourer state. The ornament, a fashion accessory such as a
/// parasol, which is its own game object drawn on when its owner's body is hidden, by its draw object's visible flag), and Move to you
/// (<c>MoveToYou</c> with <c>PartnerPlacement.Grounded</c>: your drawn spot without your draw offset's height, the defaults written so GPose
/// doesn't put the actor back, and no draw offset of its own, which a redraw would add again). Each call finds the actor through the tracker
/// and touches it only while it still sits at its index; what was hidden is kept with the character and draw object it was hidden on. While an
/// actor is hidden here its weapons flag reads our hide, so its look reads and writes its own setting here instead
/// (<see cref="OwnWeaponHidden"/>, <see cref="KeepWeaponHidden"/>): a look or scene saved never takes our hide for the actor's own. A redraw
/// shows the actor again (a new draw object), and <see cref="Step"/> then puts its weapons back to its own setting. Framework thread only.
/// </summary>
internal sealed unsafe class ActorActions(ActorTracker tracker, IPluginLog log)
{
    // What SetVisible hid, by object index: the character and draw object it hid, which another actor at the index or a redraw (a new,
    // shown draw object) no longer matches, the character's own weapons-hidden setting and the ornament draw object hidden here, or 0.
    private readonly Dictionary<int, HiddenActor> hidden = [];

    private readonly record struct HiddenActor(nint Character, nint Drawn, bool WeaponsHidden, nint Ornament);

    public int HiddenCount => hidden.Count;

    /// <summary>Whether the actor is drawn visible now, or null when it has no draw object.</summary>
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

    /// <summary>Hides or shows the actor with its weapons and ornament; why not, or null.</summary>
    public string? SetVisible(int objectIndex, bool visible)
    {
        var character = CharacterAt(objectIndex);
        if (character == null)
            return "The actor is gone.";
        if (character->GameObject.DrawObject == null)
            return "The actor is still loading.";
        Settle(objectIndex, character);
        character->GameObject.DrawObject->IsVisible = visible;
        if (!visible)
        {
            // The actor's own setting from the first hide (kept over a weapon drawn, which may clear the flag): put back on show.
            var kept = hidden.TryGetValue(objectIndex, out var was);
            var weaponsHidden = kept ? was.WeaponsHidden : character->DrawData.IsWeaponHidden;
            character->DrawData.IsWeaponHidden = true;
            hidden[objectIndex] = new HiddenActor((nint)character, (nint)character->GameObject.DrawObject, weaponsHidden,
                HideOrnament(character, kept ? was.Ornament : 0));
        }
        else if (hidden.Remove(objectIndex, out var shown))
            ShowRest(character, shown);
        return null;
    }

    /// <summary>
    /// Called every framework tick: an actor hidden here that a redraw showed again (a new draw object) gets its weapons back to its own setting
    /// and its ornament shown, and is forgotten; one still hidden gets its weapons hidden again where the flag was cleared (a weapon drawn, a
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
            character->DrawData.IsWeaponHidden = true;
            hidden[objectIndex] = was with { Ornament = HideOrnament(character, was.Ornament) };
        }
    }

    /// <summary>The actor's own weapons-hidden setting while it is hidden here (its <c>DrawData</c> flag then reads our hide), or null.</summary>
    public bool? OwnWeaponHidden(int objectIndex, nint address)
    {
        if (!hidden.ContainsKey(objectIndex))
            return null;
        var character = CharacterAt(objectIndex);
        return character != null && (nint)character == address && Settle(objectIndex, character) ? hidden[objectIndex].WeaponsHidden : null;
    }

    /// <summary>
    /// A weapons-hidden setting written to an actor hidden here (a look set on it): kept as its own setting, put back on show, while its weapons
    /// stay hidden. False when the actor isn't hidden here, and the caller writes it.
    /// </summary>
    public bool KeepWeaponHidden(int objectIndex, nint address, bool weaponsHidden)
    {
        if (OwnWeaponHidden(objectIndex, address) == null)
            return false;
        hidden[objectIndex] = hidden[objectIndex] with { WeaponsHidden = weaponsHidden };
        return true;
    }

    /// <summary>
    /// Shows again every actor hidden here that still sits at its index, and forgets them all: the plugin unloads. The body only on the draw
    /// object hidden here (a redraw's new one the game shows itself); the weapons back to the actor's own setting and the ornament shown either way.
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
                if (character->GameObject.DrawObject != null && (nint)character->GameObject.DrawObject == was.Drawn)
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
        var you = CharacterAt(GPoseIndices.First);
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

    // The weapons back to the character's own setting and the ornament hidden here shown again.
    private static void ShowRest(Character* character, HiddenActor was)
    {
        character->DrawData.IsWeaponHidden = was.WeaponsHidden;
        ShowOrnament(character, was.Ornament);
    }

    private static DrawObject* OrnamentOf(Character* character) =>
        character->OrnamentData.OrnamentObject == null ? null : character->OrnamentData.OrnamentObject->DrawObject;

    private Character* CharacterAt(int objectIndex) => tracker.Find(objectIndex) is { } actor ? tracker.Validate(actor) : null;
}
