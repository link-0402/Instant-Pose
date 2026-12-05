using System.Numerics;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;

namespace InstantPose.Game;

/// <summary>
/// The actor list's game calls on any tracked GPose actor, lifted from Instant Edit's <c>Services/Actors/ActorSpawner.cs</c> (revision
/// <c>99b5344a</c>): hide and show (<c>SetVisible</c>, <c>ShowAll</c>: the draw object's visible flag, which the game leaves alone until a
/// redraw, and only the weapons that were shown, so one the game hid stays hidden), and Move to you (<c>MoveToYou</c> with
/// <c>PartnerPlacement.Grounded</c>: your drawn spot without your draw offset's height, the defaults written so GPose doesn't put the actor
/// back, and no draw offset of its own, which a redraw would add again). Each call finds the actor through the tracker and touches it only
/// while it still sits at its index; what was hidden is kept with the character and draw object it was hidden on. Framework thread only.
/// </summary>
internal sealed unsafe class ActorActions(ActorTracker tracker, IPluginLog log)
{
    private static readonly DrawDataContainer.WeaponSlot[] WeaponSlots =
        [DrawDataContainer.WeaponSlot.MainHand, DrawDataContainer.WeaponSlot.OffHand, DrawDataContainer.WeaponSlot.System];

    // What SetVisible hid, by object index: the character and draw object it hid, which another actor at the index or a redraw (a new,
    // shown draw object) no longer matches, and the weapons it hid.
    private readonly Dictionary<int, (nint Character, nint Drawn, List<nint> Weapons)> hidden = [];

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

    /// <summary>Hides or shows the actor and the weapons hiding turned off; why not, or null.</summary>
    public string? SetVisible(int objectIndex, bool visible)
    {
        var character = CharacterAt(objectIndex);
        if (character == null)
            return $"Object {objectIndex} isn't a tracked actor.";
        if (character->GameObject.DrawObject == null)
            return "The actor isn't drawn yet.";
        if (hidden.TryGetValue(objectIndex, out var was) && !Hid(character, was))
            hidden.Remove(objectIndex);
        character->GameObject.DrawObject->IsVisible = visible;
        if (!visible)
        {
            var weapons = hidden.TryGetValue(objectIndex, out var kept) ? kept.Weapons : [];
            foreach (var slot in WeaponSlots)
            {
                var weapon = character->DrawData.Weapon(slot).DrawData.DrawObject;
                if (weapon != null && weapon->IsVisible)
                {
                    weapon->IsVisible = false;
                    weapons.Add((nint)weapon);
                }
            }
            hidden[objectIndex] = ((nint)character, (nint)character->GameObject.DrawObject, weapons);
        }
        else if (hidden.Remove(objectIndex, out var shown))
            ShowWeapons(character, shown.Weapons);
        return null;
    }

    /// <summary>Shows again every actor hidden here that still sits at its index on the draw object it was hidden on, and forgets them all: the plugin unloads.</summary>
    public void ShowAll()
    {
        foreach (var (objectIndex, was) in hidden)
        {
            try
            {
                var character = CharacterAt(objectIndex);
                if (character == null || !Hid(character, was))
                    continue;
                character->GameObject.DrawObject->IsVisible = true;
                ShowWeapons(character, was.Weapons);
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
            problem = character == null ? $"Object {objectIndex} isn't a tracked actor." : "The actor isn't drawn yet.";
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
            return $"Object {objectIndex} isn't a GPose actor.";
        var character = CharacterAt(objectIndex);
        if (character == null || character->GameObject.DrawObject == null)
            return character == null ? $"Object {objectIndex} isn't a tracked actor." : "The actor isn't drawn yet.";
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

    /// <summary>The addresses of the companion, mount and child object the actor has out, for telling a spawn's companion in the list.</summary>
    public IEnumerable<nint> Companions(int objectIndex)
    {
        var character = CharacterAt(objectIndex);
        if (character == null)
            return [];
        var found = new List<nint>(3);
        if (character->ChildObject != null)
            found.Add((nint)character->ChildObject);
        if (character->CompanionData.CompanionObject != null)
            found.Add((nint)character->CompanionData.CompanionObject);
        if (character->Mount.MountObject != null)
            found.Add((nint)character->Mount.MountObject);
        return found;
    }

    // Whether `character` is still the one `was` hid, on the same draw object.
    private static bool Hid(Character* character, (nint Character, nint Drawn, List<nint> Weapons) was) =>
        (nint)character == was.Character && character->GameObject.DrawObject != null && (nint)character->GameObject.DrawObject == was.Drawn;

    // Turns back on the character's weapons among `weapons`.
    private static void ShowWeapons(Character* character, List<nint> weapons)
    {
        foreach (var slot in WeaponSlots)
        {
            var weapon = character->DrawData.Weapon(slot).DrawData.DrawObject;
            if (weapon != null && weapons.Contains((nint)weapon))
                weapon->IsVisible = true;
        }
    }

    private Character* CharacterAt(int objectIndex) => tracker.Find(objectIndex) is { } actor ? tracker.Validate(actor) : null;
}
