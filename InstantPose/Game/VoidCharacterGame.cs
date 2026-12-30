using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;

namespace InstantPose.Game;

/// <summary>
/// The game calls behind <see cref="VoidCharacters"/>: the object table walked every index (<c>IObjectTable.GetObjectAddress</c>), each
/// character but an ornament read with its draw object and whether the tracker holds it at that index and address; hidden and shown with
/// <see cref="ActorActions"/>' own helpers (the draw object's visible flag, the weapon slots' hide bits, the ornament). An address is written
/// only right after the walk gave it, on the draw object it gave. Framework thread only.
/// </summary>
internal sealed unsafe class VoidCharacterGame(IObjectTable objects, ActorTracker tracker) : IVoidCharacterGame
{
    public IReadOnlyList<VoidCharacter> ReadCharacters()
    {
        var list = new List<VoidCharacter>();
        for (var index = 0; index < objects.Length; index++)
        {
            var gameObject = (GameObject*)objects.GetObjectAddress(index);
            if (gameObject == null || !gameObject->IsCharacter() || gameObject->ObjectKind == ObjectKind.Ornament)
                continue;
            var drawn = gameObject->DrawObject;
            var tracked = tracker.Find(index) is { } actor && actor.Address == (nint)gameObject;
            var prop = tracker.IsProp?.Invoke(index, (nint)gameObject) == true;
            list.Add(new VoidCharacter(index, (nint)gameObject, (nint)drawn, drawn != null && drawn->IsVisible, tracked, prop));
        }
        return list;
    }

    public byte WeaponSlots(nint character) => ActorActions.WeaponSlotsHidden((Character*)character);

    public nint Hide(nint character, nint drawn, nint ornamentBefore)
    {
        var body = (DrawObject*)drawn;
        if (body->IsVisible)
            body->IsVisible = false;
        ActorActions.HideWeaponSlots((Character*)character);
        return ActorActions.HideOrnament((Character*)character, ornamentBefore);
    }

    public void Show(nint character, nint drawn, byte weapons, nint ornament)
    {
        if (drawn != 0)
            ((DrawObject*)drawn)->IsVisible = true;
        ActorActions.ShowWeaponSlots((Character*)character, weapons);
        ActorActions.ShowOrnament((Character*)character, ornament);
    }
}
