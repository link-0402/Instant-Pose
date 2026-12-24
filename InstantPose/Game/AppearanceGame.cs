using System.Numerics;
using Dalamud.Plugin;
using Dalamud.Plugin.Ipc.Exceptions;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.Game.Character;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.Graphics.Scene;
using FFXIVClientStructs.FFXIV.Shader;
using InstantPose.Posing;
using Penumbra.Api.Enums;
using Penumbra.Api.IpcSubscribers;

namespace InstantPose.Game;

/// <summary>
/// The game calls behind <see cref="ActorAppearances"/>, through ClientStructs' fields and functions (p7-map section 3). Reads: a human's drawn
/// customize and gear from its draw object (<c>Human.Customize</c>, <c>EquipmentModels</c>), the rest from the character (<c>DrawData</c>'s
/// customize, gear, weapons, glasses ids and toggles, <c>ModelContainer.ModelCharaId</c>, <c>Alpha</c>). Writes, after Ktisis
/// (<c>Editor/Characters/Handlers/CustomizeEditor.cs</c> and <c>EquipmentEditor.cs</c>, GPL-3.0): customize in place by
/// <c>Human.UpdateDrawData</c> with equipment skipped, here with the new bytes handed in rather than written into <c>Human.Customize</c> first;
/// gear by <c>SetEquipmentSlotModel</c>; weapons by <c>LoadWeapon</c> with their <c>DrawData</c> id written too (Brio's
/// <c>Game/Actor/ActorAppearanceService.cs</c>, GPL-3.0); glasses by <c>SetGlasses</c>; hat by <c>HideHeadgear</c> (the head slot drawn
/// after it, as Ktisis does when shown); visor by <c>SetVisor</c>; weapons hidden by <c>HideWeapons</c>; Viera ears hidden by <c>HideVieraEars</c> (Brio's
/// toggle); alpha by the field. A redraw by <c>DisableDraw</c>,
/// <c>IsReadyToDraw</c> and <c>EnableDraw</c> (Brio's <c>Game/Actor/ActorRedrawService.cs</c>), or on unload Penumbra's <c>RedrawObject</c>,
/// the only plugin call here. Every call first checks the object index is a GPose actor's (200 to 439) and refuses anything else; an object
/// no longer at its index is left alone. <c>HandleGearsetDrawDataPacket</c> is never called. The face and hair files are looked up in the
/// game's data (<c>IDataManager.FileExists</c>). The held values (P7.5, <see cref="LookHolds"/>): the tints and wetness by ClientStructs'
/// <c>CharacterBase</c> fields on the body and on each weapon's draw object (Brio's <c>Game/Actor/ActorAppearanceService.cs</c> lines 292 to
/// 323), the shader colours through <c>Human.CustomizeParameterCBuffer</c>'s contents pointer (no upload asked for) by
/// <c>CustomizeParameter</c>'s fields, each field writing only its own components. An actor the actor list hid (<see cref="ActorActions"/>) has
/// its weapon slots hidden by us, never its weapon-hidden flag, which stays its own setting here; a weapons setting written to it is handed to
/// the actor list too, so its weapons come back that way on show. Framework thread only.
/// </summary>
internal sealed unsafe class AppearanceGame(ActorTracker tracker, IObjectTable objects, Func<bool> gposing, IDalamudPluginInterface pi, IDataManager data,
    ActorActions actions, IPluginLog log) : IAppearanceGame, IHeldGame
{
    private readonly RedrawObject redrawObject = new(pi);

    public bool InGPose => gposing();

    public LookActor? Tracked(int objectIndex) =>
        tracker.Find(objectIndex) is { } actor && tracker.Validate(actor) != null ? new LookActor(actor.ObjectIndex, actor.Address) : null;

    public bool Exists(LookActor actor) => CharacterAt(actor) != null;

    public LookRead? Read(LookActor actor)
    {
        var character = CharacterAt(actor);
        if (character == null)
            return null;
        var data = DataLook(character);
        var drawObject = character->GameObject.DrawObject;
        var human = HumanOf(character);
        var drawn = human == null ? data : data with { Customize = Bytes(human->Customize), Gear = GearOf(human->EquipmentModels) };
        return new LookRead(drawn, data, human != null, (nint)drawObject, (int)character->GameObject.RenderFlags);
    }

    public bool UpdateCustomize(LookActor actor, byte[] customize)
    {
        var character = Writable(actor);
        var human = character == null ? null : HumanOf(character);
        if (human == null)
            return false;
        var data = new Human.DrawData();
        customize.CopyTo(data.CustomizeData.Data);
        // Skipped by the call, but handed in as drawn now.
        for (var slot = 0; slot < ActorLook.GearSlots; slot++)
            data.Equipments[slot] = human->EquipmentModels[slot];
        data.Glasses[0] = human->Glasses0;
        data.Glasses[1] = human->Glasses1;
        return human->UpdateDrawData(&data, true);
    }

    public bool SetGear(LookActor actor, int slot, LookGear gear)
    {
        var character = Writable(actor);
        var human = character == null ? null : HumanOf(character);
        if (human == null || (uint)slot >= ActorLook.GearSlots)
            return false;
        var model = Model(gear);
        if (slot != GearSlot.Head || gear.Id != 0)
            return human->SetEquipmentSlotModel((uint)slot, &model);
        // Glamourer takes an empty head over a hat in DrawData for the game hiding it, and draws the hat again: none is there for the call.
        var stored = character->DrawData.EquipmentModelIds[slot];
        character->DrawData.EquipmentModelIds[slot] = default;
        var answer = human->SetEquipmentSlotModel((uint)slot, &model);
        character->DrawData.EquipmentModelIds[slot] = stored;
        return answer;
    }

    public void SetWeapon(LookActor actor, int slot, LookWeapon weapon)
    {
        var character = Writable(actor);
        if (character == null || (uint)slot >= ActorLook.WeaponSlots)
            return;
        var model = Model(weapon);
        var weaponSlot = (DrawDataContainer.WeaponSlot)slot;
        character->DrawData.LoadWeapon(weaponSlot, model, 0, 0, 0, 0, false);
        character->DrawData.Weapon(weaponSlot).ModelId = model;
    }

    public void SetGlasses(LookActor actor, int slot, ushort id)
    {
        var character = Writable(actor);
        if (character != null && (uint)slot < ActorLook.GlassesSlots)
            character->DrawData.SetGlasses(slot, id);
    }

    public void SetHatHidden(LookActor actor, bool hidden, LookGear head)
    {
        var character = Writable(actor);
        if (character == null)
            return;
        character->DrawData.HideHeadgear(0, hidden);
        // Shown, the call draws DrawData's hat, not the look's; and it does nothing when the flag is so already, whatever is drawn.
        var human = HumanOf(character);
        if (human != null)
        {
            var model = hidden ? default : Model(head);
            human->SetEquipmentSlotModel((uint)DrawDataContainer.EquipmentSlot.Head, &model);
        }
    }

    public void SetVisor(LookActor actor, bool toggled)
    {
        var character = Writable(actor);
        if (character != null)
            character->DrawData.SetVisor(toggled);
    }

    public void SetWeaponHidden(LookActor actor, bool hidden)
    {
        var character = Writable(actor);
        if (character == null)
            return;
        character->DrawData.HideWeapons(hidden);
        // On an actor the actor list hid, the setting that took (Glamourer may veto the call on an actor with its state) is put back on show
        // and its weapons are hidden again.
        actions.FollowWeaponSetting(actor.ObjectIndex, actor.Address, character->DrawData.IsWeaponHidden);
    }

    public void SetVieraEarsHidden(LookActor actor, bool hidden)
    {
        var character = Writable(actor);
        if (character != null)
            character->DrawData.HideVieraEars(hidden);
    }

    public void SetAlpha(LookActor actor, float alpha)
    {
        var character = Writable(actor);
        if (character != null)
            character->Alpha = alpha;
    }

    public void WriteData(LookActor actor, ActorLook data)
    {
        var character = Writable(actor);
        if (character == null || data.Problem != null)
            return;
        data.Customize.CopyTo(character->DrawData.CustomizeData.Data);
        for (var slot = 0; slot < ActorLook.GearSlots; slot++)
            character->DrawData.EquipmentModelIds[slot] = Model(data.Gear[slot]);
        for (var slot = 0; slot < ActorLook.WeaponSlots; slot++)
            character->DrawData.Weapon((DrawDataContainer.WeaponSlot)slot).ModelId = Model(data.Weapons[slot]);
        for (var slot = 0; slot < ActorLook.GlassesSlots; slot++)
            character->DrawData.GlassesIds[slot] = data.Glasses[slot];
        character->ModelContainer.ModelCharaId = data.ModelId;
    }

    public void DisableDraw(LookActor actor)
    {
        var character = Writable(actor);
        if (character != null)
            character->GameObject.DisableDraw();
    }

    public bool IsReadyToDraw(LookActor actor)
    {
        var character = CharacterAt(actor);
        return character != null && character->GameObject.IsReadyToDraw();
    }

    public void EnableDraw(LookActor actor)
    {
        var character = Writable(actor);
        if (character != null)
            character->GameObject.EnableDraw();
    }

    public bool HasDrawObject(LookActor actor)
    {
        var character = CharacterAt(actor);
        return character != null && character->GameObject.DrawObject != null;
    }

    public bool PenumbraRedraw(LookActor actor)
    {
        if (Writable(actor) == null)
            return false;
        try
        {
            redrawObject.Invoke(actor.ObjectIndex, RedrawType.Redraw);
            return true;
        }
        catch (IpcNotReadyError)
        {
            return false;
        }
        catch (Exception e)
        {
            log.Warning(e, $"Penumbra's redraw of object {actor.ObjectIndex} failed.");
            return false;
        }
    }

    public bool FileExists(string path) => data.FileExists(path);

    public HeldRead? ReadHeld(LookActor actor)
    {
        var character = CharacterAt(actor);
        if (character == null)
            return null;
        var values = new Vector4[HeldLayout.Count];
        var readable = HeldFields.None;
        var body = ActorPose.ResolveSlot(character, SkeletonSlot.Body);
        var mainHand = ActorPose.ResolveSlot(character, SkeletonSlot.MainHand);
        var offHand = ActorPose.ResolveSlot(character, SkeletonSlot.OffHand);
        if (body != null)
        {
            values[(int)HeldField.CharacterTint] = body->Tint;
            values[(int)HeldField.WeatherWetness] = new Vector4(body->WeatherWetness, 0, 0, 0);
            values[(int)HeldField.SwimmingWetness] = new Vector4(body->SwimmingWetness, 0, 0, 0);
            values[(int)HeldField.WetnessDepth] = new Vector4(body->WetnessDepth, 0, 0, 0);
            values[(int)HeldField.ForcedWetness] = new Vector4(body->ForcedWetness, 0, 0, 0);
            readable |= HeldFields.CharacterTint | HeldFields.Wetness;
        }
        if (mainHand != null)
        {
            values[(int)HeldField.MainHandTint] = mainHand->Tint;
            readable |= HeldFields.MainHandTint;
        }
        if (offHand != null)
        {
            values[(int)HeldField.OffHandTint] = offHand->Tint;
            readable |= HeldFields.OffHandTint;
        }
        var shader = Parameters(character, out var shaderProblem);
        if (shader != null)
        {
            Vector4 skin = shader->SkinColor;
            values[(int)HeldField.SkinColor] = skin;
            values[(int)HeldField.MuscleTone] = new Vector4(skin.W, 0, 0, 0);
            values[(int)HeldField.LipColor] = shader->LipColor;
            values[(int)HeldField.HairColor] = new Vector4(shader->MainColor, 0);
            values[(int)HeldField.HighlightsColor] = new Vector4(shader->MeshColor, 0);
            values[(int)HeldField.LeftEyeColor] = shader->LeftColor;
            values[(int)HeldField.RightEyeColor] = shader->RightColor;
            values[(int)HeldField.FeatureColor] = new Vector4(shader->OptionColor, 0);
            readable |= HeldFields.Shader;
        }
        return new HeldRead(values, readable, (nint)body, (nint)mainHand, (nint)offHand, shaderProblem);
    }

    public void WriteHeld(LookActor actor, HeldField field, Vector4 value)
    {
        var character = Writable(actor);
        if (character == null)
            return;
        var slot = HeldLayout.Object(field) switch
        {
            HeldObject.MainHand => SkeletonSlot.MainHand,
            HeldObject.OffHand => SkeletonSlot.OffHand,
            _ => SkeletonSlot.Body,
        };
        if ((HeldLayout.Bit(field) & HeldFields.Shader) == 0)
        {
            var target = ActorPose.ResolveSlot(character, slot);
            if (target == null)
                return;
            switch (field)
            {
                case HeldField.WeatherWetness:
                    target->WeatherWetness = value.X;
                    break;
                case HeldField.SwimmingWetness:
                    target->SwimmingWetness = value.X;
                    break;
                case HeldField.WetnessDepth:
                    target->WetnessDepth = value.X;
                    break;
                case HeldField.ForcedWetness:
                    target->ForcedWetness = value.X;
                    break;
                default:
                    target->Tint = value;
                    break;
            }
            return;
        }
        var shader = Parameters(character, out _);
        if (shader == null)
            return;
        // Each field its own components: the skin's W is the muscle tone, the eyes' W is left as found.
        switch (field)
        {
            case HeldField.SkinColor:
                shader->SkinColor = new Vector4(value.X, value.Y, value.Z, ((Vector4)shader->SkinColor).W);
                break;
            case HeldField.MuscleTone:
                Vector4 skin = shader->SkinColor;
                shader->SkinColor = skin with { W = value.X };
                break;
            case HeldField.LipColor:
                shader->LipColor = value;
                break;
            case HeldField.HairColor:
                shader->MainColor = new Vector3(value.X, value.Y, value.Z);
                break;
            case HeldField.HighlightsColor:
                shader->MeshColor = new Vector3(value.X, value.Y, value.Z);
                break;
            case HeldField.LeftEyeColor:
                shader->LeftColor = new Vector4(value.X, value.Y, value.Z, ((Vector4)shader->LeftColor).W);
                break;
            case HeldField.RightEyeColor:
                shader->RightColor = new Vector4(value.X, value.Y, value.Z, ((Vector4)shader->RightColor).W);
                break;
            case HeldField.FeatureColor:
                shader->OptionColor = new Vector3(value.X, value.Y, value.Z);
                break;
        }
    }

    /// <summary>
    /// The human's <c>CustomizeParameter</c> constant buffer contents, through the buffer's own source pointer on the rule of ClientStructs'
    /// <c>ConstantBuffer.TryGetSourcePointer</c> (<see cref="ShaderBuffer.Problem"/>), or null with why. Not CS's typed
    /// <c>Human.CustomizeParameterTypedCBuffer.TryGetBuffer()</c>: in CS 7.58.1.9524 its null check is inverted (IL read 2026-12-05: it
    /// returns an empty span whenever the buffer is there), which made every colour unreadable in the 2026-12-05 round.
    /// </summary>
    private static CustomizeParameter* Parameters(Character* character, out string? problem)
    {
        var body = ActorPose.ResolveSlot(character, SkeletonSlot.Body);
        var human = HumanOf(character);
        var buffer = human == null ? null : human->CustomizeParameterCBuffer;
        problem = ShaderBuffer.Problem(body != null, human != null, buffer != null, buffer == null ? 0 : buffer->Flags, buffer == null ? 0 : buffer->ByteSize,
            buffer != null && buffer->UnsafeSourcePointer != null, sizeof(CustomizeParameter));
        return problem == null ? (CustomizeParameter*)buffer->UnsafeSourcePointer : null;
    }

    /// <summary>The character at the actor's index while it still sits there at its address, else null; never follows the address otherwise.</summary>
    private Character* CharacterAt(LookActor actor)
    {
        if (actor.ObjectIndex < 0 || actor.ObjectIndex >= objects.Length)
            return null;
        var gameObject = (GameObject*)objects.GetObjectAddress(actor.ObjectIndex);
        return gameObject != null && (nint)gameObject == actor.Address && gameObject->IsCharacter() ? (Character*)gameObject : null;
    }

    /// <summary>The guard every write passes: an index outside the GPose actors throws; an object no longer at its index gives null.</summary>
    private Character* Writable(LookActor actor)
    {
        if (ActorAppearances.OutOfRange(actor.ObjectIndex) is { } refused)
            throw new InvalidOperationException(refused);
        return CharacterAt(actor);
    }

    /// <summary>The character's draw object when it is a human, else null.</summary>
    private static Human* HumanOf(Character* character)
    {
        var body = ActorPose.ResolveSlot(character, SkeletonSlot.Body);
        return body != null && body->GetModelType() == CharacterBase.ModelType.Human ? (Human*)body : null;
    }

    private static ActorLook DataLook(Character* character)
    {
        ref var data = ref character->DrawData;
        var weapons = new LookWeapon[ActorLook.WeaponSlots];
        for (var slot = 0; slot < ActorLook.WeaponSlots; slot++)
        {
            var model = data.Weapon((DrawDataContainer.WeaponSlot)slot).ModelId;
            weapons[slot] = new LookWeapon(model.Id, model.Type, model.Variant, model.Stain0, model.Stain1);
        }
        var glasses = new ushort[ActorLook.GlassesSlots];
        for (var slot = 0; slot < ActorLook.GlassesSlots; slot++)
            glasses[slot] = data.GlassesIds[slot];
        return new ActorLook
        {
            Customize = Bytes(data.CustomizeData),
            Gear = GearOf(data.EquipmentModelIds),
            Weapons = weapons,
            Glasses = glasses,
            HatHidden = data.IsHatHidden,
            VisorToggled = data.IsVisorToggled,
            WeaponHidden = data.IsWeaponHidden,
            VieraEarsHidden = data.VieraEarsHidden,
            ModelId = character->ModelContainer.ModelCharaId,
            Alpha = character->Alpha,
        };
    }

    private static byte[] Bytes(CustomizeData customize) => customize.Data[..ActorLook.CustomizeSize].ToArray();

    private static LookGear[] GearOf(Span<EquipmentModelId> models)
    {
        var gear = new LookGear[ActorLook.GearSlots];
        for (var slot = 0; slot < ActorLook.GearSlots; slot++)
            gear[slot] = new LookGear(models[slot].Id, models[slot].Variant, models[slot].Stain0, models[slot].Stain1);
        return gear;
    }

    private static EquipmentModelId Model(LookGear gear) => new() { Id = gear.Id, Variant = gear.Variant, Stain0 = gear.Stain0, Stain1 = gear.Stain1 };

    private static WeaponModelId Model(LookWeapon weapon) =>
        new() { Id = weapon.Id, Type = weapon.Type, Variant = weapon.Variant, Stain0 = weapon.Stain0, Stain1 = weapon.Stain1 };
}
