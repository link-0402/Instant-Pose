# Third-party notices

Instant Pose is licensed under GPL-3.0; see [LICENSE](LICENSE). It adapts code from the projects below (Brio,
Ktisis, Instant Edit and Lumia Studio are GPL-3.0, Anamnesis MIT), and the Havok load of the Animation window's skeleton check follows VFXEditor (GPL-3.0) through
Instant Edit; see [VFXEditor](#vfxeditor). No source or binary of theirs is bundled or loaded; the adapted parts live in Instant Pose's own files.
It also ships the binaries of the LuminaSupplemental.Excel, K4os.Compression.LZ4.Legacy and Microsoft.ML.OnnxRuntime packages and those of their
dependencies, unmodified; see [Packages](#packages) at the end. Pose from image ports InstantHMR's preprocessing (Apache-2.0); see [InstantHMR](#instanthmr). Window size comes from WindowResize+; see [WindowResize+](#windowresize). The MCDF character file format is Mare's (MIT); see [MCDF](#mcdf).

# Brio

[Brio](https://github.com/Etheirys/Brio) by Etheirys and contributors (GPL-3.0), revision
`700705a`. Paths are relative to its `Brio/` folder.

- `Game/GPose/GPoseService.cs`: the `UIModule` EnterGPose and ExitGPose hooks and the per-tick check for an exit
  the hooks miss, in `InstantPose/Game/GPoseService.cs`.
- `Brio.cs`: starting the services that hook the game two ticks after load, in `InstantPose/Plugin.cs`.
- `Game/Posing/SkeletonService.cs`: the `UpdateBonePhysics` and `FinalizeSkeletons` signatures and their detours'
  order (the game's function first), in `InstantPose/Game/SkeletonHooks.cs`.
- `Game/Core/ObjectMonitorService.cs`: running character init and destroy through hooks, in
  `InstantPose/Game/ActorTracker.cs` (the hooks themselves follow Ktisis, below).
- `Entities/EntityActorManager.cs`, `Game/Actor/ActorTableHelpers.cs` and `Game/Actor/Extensions/GameObjectExtensions.cs` (`IsGPose`): which actors are tracked (characters,
  not ornaments, object indices 201 to 439) and the one-tick wait after a character is created, in
  `InstantPose/Game/GPoseIndices.cs` and `InstantPose/Game/ActorTracker.cs`.
- `Game/Posing/Skeletons/Skeleton.cs`, `PartialSkeleton.cs` and `Bone.cs`: the skeleton model (partials, bones,
  roots, partial roots linked to the body by the game's connected bone indices or by name, the first visible bone),
  in `InstantPose/Posing/Skeleton.cs`, `PartialSkeleton.cs` and `Bone.cs`.
- `Game/Posing/SkeletonService.cs` (`BeginSkeletonUpdate`, `ApplySnapshot`, `ReparentPartials`): the per-frame writer
  that applies bone offsets after the game's bone physics update, move and turn carried to the children, partial
  roots set to the body bone they hang from, in `InstantPose/Posing/PoseWriter.cs`.
- `Core/Transform.cs` and `Game/Posing/PoseInfo.cs`: the model-space delta algebra (move added, turn multiplied on the
  right, scale added) and edits keyed by bone name, partial and slot, in `InstantPose/Posing/BoneOffset.cs` and
  `InstantPose/Posing/EditStore.cs`.
- `Game/Posing/PhysicsService.cs`: the physics freeze (four bytes at the match and three bytes nine before it made
  NOPs, turned off when GPose ends), in `InstantPose/Game/PhysicsFreeze.cs`, `InstantPose/Game/PhysicsCode.cs` and
  `InstantPose/Posing/PhysicsSite.cs`.
  Its byte writer credits [SimpleTweaks](https://github.com/Caraxi/SimpleTweaksPlugin) by Caraxi (`Tweaks/HighResScreenshots.cs`).
- `Capabilities/Posing/SkeletonPosingCapability.cs` and `Game/Actor/Extensions/CharacterExtensions.cs`: an actor's
  skeleton slots (body, main hand, off hand, prop, ornament), where each comes from, and the tail, IVCS and
  Dawntrail face marker bones, in `InstantPose/Posing/ActorPose.cs` and `InstantPose/Posing/SkeletonFlags.cs`.
- `Game/Posing/Skeletons/Bone.cs` (`IsFaceBone`): the face as `j_kao` and every bone below it, in
  `InstantPose/Posing/PoseTargets.cs`.
- `UI/Windows/Specialized/PosingOverlayWindow.cs` (`DrawGizmo`, lines 543 to 715): feeding the dragged matrix back to
  ImGuizmo while a drag lasts, a drag's change measured from where it began, and the same change made to every
  selected bone in its own frame, in `InstantPose/Windows/PosingOverlay.cs`, `InstantPose/Windows/PoseEditor.cs` and
  `InstantPose/Posing/PoseChange.cs`. `Game/Posing/PosingService.cs`: the gizmo's operations (translate, rotate,
  scale, universal) and its local and world modes, in `InstantPose/Windows/BoneOverlayModes.cs`.
- `UI/Controls/Editors/PosingTransformEditor.cs`: value fields that edit the bone through the same path as the gizmo,
  one undo step when the field is let go, in `InstantPose/Windows/PosingWindow.cs`.
- `Config/PosingConfiguration.cs`: the gizmo axis flip setting (on by default) and rotate as the first operation, in
  `InstantPose/Configuration.cs`.
- `Game/Posing/BoneCategories.cs` and `Game/Posing/BoneFilter.cs`: the bone categories (filters of name prefixes and groups of
  filters), a bone shown when a prefix of an enabled filter starts its name or, matching none, while "other" is enabled, and
  `n_throw` never shown, in `InstantPose/Posing/BoneCategories.cs` and `InstantPose/Posing/BoneFilter.cs`.
  `Resources/Embedded/Data/BoneCategories.json` ships unmodified as `InstantPose/Resources/Data/BoneCategories.json`; the
  categories' names come from `Resources/Embedded/Language/en.json` (`bone_categories`).
- `Entities/Actor/ActorEntity.cs` (`OnAttached`, lines 106 to 113): the overlay filter's start, with Dawntrail other, weapons,
  clothes, legacy and other off, in `InstantPose/Posing/BoneCategories.cs`.
- `UI/Controls/Editors/PosingEditorCommon.cs` (`DrawBoneFilterEditor`, lines 93 to 215): the filter editor (all, none, a
  tri-state box per group over its filters, a right click showing only one), in `InstantPose/Windows/PosingWindow.cs`.
- `Game/Posing/Skeletons/Bone.cs` (`IsHidden`, lines 49 to 66): `j_ago` hidden in a human's body partial, in
  `InstantPose/Posing/Bone.cs` and `InstantPose/Posing/PartialSkeleton.cs`.
- `Game/Posing/PoseInfo.cs` (`BonePoseInfo.MirrorMode` and `Apply`, lines 72 to 130) and `UI/Controls/Editors/PosingEditorCommon.cs`
  (`DrawMirrorModeSelect`, lines 216 to 268): a mirror mode on each bone (None, Copy, Mirror) that one button and a key cycle, the twin
  found by its `_l` or `_r` name, an edit to the bone made to the twin too, in `InstantPose/Posing/PoseMirror.cs`,
  `InstantPose/Windows/PoseEditor.cs` and `InstantPose/Windows/PosingWindow.cs`. The Mirror mode reflects the change with Instant
  Edit's maths (below), not Brio's inverted delta.
- `Core/TransformHelper.cs` (`RotateAroundPivot`, lines 19 to 72): several transforms turned about one pivot, their places orbiting it,
  here about the primary bone rather than the centroid, in `InstantPose/Posing/PoseChange.cs` (`AboutPivot`).
- `Game/Posing/ModelTransformService.cs` and `Capabilities/Posing/ModelPosingCapability.cs`: an actor's model transform (the draw
  object's position, rotation and scale), the `GameObject.SetPosition` hook that puts an override back in GPose instead of the game's
  move, the original kept from the first change and written back on reset, in `InstantPose/Game/ModelTransformService.cs` and
  `InstantPose/Posing/ActorTransforms.cs`.
- `Game/Posing/SkeletonService.cs` (`ReparentAttachments`, lines 165 to 204) and `Game/Actor/Interop/BrioCharacterBase.cs` (the
  `Attach` layout at `CharacterBase + 0xD8` with its `Task` at the start): running the attachment's `Task.Execute(null)` after the
  writes so a weapon follows an edited hand, in `InstantPose/Posing/PoseWriter.cs`. `Game/Posing/Skeletons/Bone.cs` (`IsHidden`, lines
  49 to 66): an attached skeleton's root shown, in `InstantPose/Posing/Bone.cs`, `InstantPose/Posing/PartialSkeleton.cs` and
  `InstantPose/Posing/SlotChoice.cs`.
- `Config/PosingConfiguration.cs` (`UseOverlayOffset`, `BoneOverlayOffsets`, lines 68 to 69), `UI/Windows/Specialized/PosingOverlayWindow.cs`
  (lines 188 to 193, 245 to 250, 602 to 618 and 706 to 707) and `UI/Windows/SettingsWindow.cs` (`DrawBoneOverlayOffsets`, lines 739 to
  870): the dot offsets per bone name, in the bone's axes, moving the dots and the gizmo and taken off the dragged matrix, with their
  editor, in `InstantPose/Windows/DotOffsets.cs`, `InstantPose/Windows/PosingOverlay.cs`, `InstantPose/Windows/PosingWindow.cs` and
  `InstantPose/Configuration.cs`.
- `Services/Input/InputManagerService.cs`, `Services/Input/InputAction.cs`, `Services/Input/KeyConfig.cs`, `Services/Input/KeyBind.cs`,
  `Services/Input/KeybindEditor.cs` and `Config/InputManagerConfiguration.cs`: the hotkey action table (a key with Ctrl, Shift and Alt
  per action, defaults, back to default), its polling and its editor, in `InstantPose/Windows/Hotkeys.cs`,
  `InstantPose/Windows/PosingWindow.cs`, `InstantPose/Windows/PoseEditor.cs` (`Run`) and `InstantPose/Configuration.cs`.
- `Game/Posing/BoneFilter.cs` and `Resources/Embedded/Data/BoneCategories.json` (the hair, ears and clothing categories): the bones
  the whole-pose mirror leaves to the game's physics, in `InstantPose/Posing/PoseMirror.cs` (`PhysicsDriven`).
- `Files/PoseFile.cs` (`PoseData`, `PoseFile`, lines 78 to 157) and `Core/Transform.cs` (`CalculateDiff`): the fields a pose file keeps
  (the weapon and prop slots, the model difference and absolute values, the legacy root transform, the metadata) and the shape
  Instant Pose writes so Brio reads them, in `InstantPose/Posing/PoseFiles.cs` and `InstantPose/Windows/ImportPreview.cs` (`Export`).
  `Capabilities/Posing/SkeletonPosingCapability.cs` (`ExportSkeletonPose`) and `Game/Posing/PoseImporter.cs`: partial roots other than
  the skeleton's own left out of an export and an import, partials merged by name, in `InstantPose/Windows/ImportPreview.cs` and
  `InstantPose/Posing/ImportChoice.cs`; `Capabilities/Actor/ActorAppearanceCapability.cs` (`GetPoseMetaData`): the model id, race and
  sex, and face type written, in `InstantPose/Windows/ImportPreview.cs`.
- `Game/Posing/PoseImporter.cs` (`ApplyBone`, lines 28 to 86) with `Game/Posing/BoneFilter.cs` (`WeaponsAllowed`, `PropAllowed`,
  `OrnamentsAllowed`) and `Capabilities/Posing/SkeletonPosingCapability.cs` (`ExportSkeletonPose`, lines 70 to 131, and `UpdateCache`,
  lines 216 to 237): the weapon, prop and ornament slots of a pose file routed to the actor's slots of the same name, the main and off
  hand under one switch, and written from them, in `InstantPose/Posing/ImportChoice.cs`, `InstantPose/Posing/PoseFiles.cs` and
  `InstantPose/Windows/ImportPreview.cs`. `Capabilities/Posing/ModelPosingCapability.cs` (`ImportModelPose` and `ExportModelPose`, lines
  80 to 128), `Core/Transform.cs` (`operator +`, `CalculateDiff`) and `UI/Controls/Stateless/FileUIHelpers.cs` (`doTransform`): the
  file's model difference added to the actor's transform on import, off by default, and written on export, in
  `InstantPose/Posing/ActorTransforms.cs` and `InstantPose/Windows/ImportPreview.cs`.
- `Files/Converters/AnamnesisBoneNameConverter.cs`: Anamnesis's bone names and the game's, applied to a file's bones on reading, in
  `InstantPose/Posing/AnamnesisBoneNames.cs`. `Game/Posing/BoneCategories.cs` with the importer's default of leaving `ex` out: the
  categories a pose import leaves out, in `InstantPose/Posing/ImportChoice.cs`.
- `Services/Input/Clipboard.cs` (`ToCompressedBase64`, `FromCompressedBase64`): the clipboard's pose (a version byte and the
  UTF-8 JSON, GZip-compressed, in base64), in `InstantPose/Posing/PoseClipboard.cs`. That file is under the Apache License 2.0
  (its full text in [LICENSE-APACHE](LICENSE-APACHE), as at the bottom of Brio's file) and is, as its header says, based on
  `Functions.cs` from [OtterGui](https://github.com/Ottermandias/OtterGui) by Ottermandias, revision
  `f354444776591ae423e2d8374aae346308d81424`. Instant Pose's file is a rewrite of the format, not a copy of the code.
- `UI/Controls/Stateless/FileUIHelpers.cs` (lines 581 to 628 and 791 to 813): the pose menu's sources (paste from the clipboard, reapply
  the last import, the stash, the A-pose and the T-pose) and copying a pose to the clipboard, in `InstantPose/Windows/ImportPreview.cs`
  and `InstantPose/Windows/PosingWindow.cs`. `Capabilities/Posing/PosingCapability.cs` (`LoadResourcesPose`): the A-pose and the
  T-pose imported as rotations on the body, in `InstantPose/Posing/ImportSources.cs`. `Resources/Embedded/Data/BrioAPose.pose` and
  `BrioTPose.pose` ship unmodified as `InstantPose/Resources/Data/BrioAPose.pose` and `BrioTPose.pose`.
- `Files/CMToolPoseFile.cs` (`Upgrade`, lines 518 to 570): reading a CMTool pose (.cmp), its turns and scales as hex bytes, the
  Hrothgar and Viera bones kept by race, in `InstantPose/Posing/CmpFiles.cs`. That file is MIT, from Anamnesis (below).
- `Game/Posing/PosingService.cs` (lines 41 to 90): the importer's default, body and expression options, as the built-in importer
  presets, in `InstantPose/Posing/ImportSources.cs` (`ImportPresets`).
- `UI/Modals/MetadataModal.cs` and `Resources/ResourceProvider.cs` (`GetNewPreviewImage`): a pose saved with an author, a version, tags,
  a description and a picture kept as its bytes in base64, in `InstantPose/Windows/ExportDetailsWindow.cs` and
  `InstantPose/Posing/PoseFiles.cs` (`PoseMetadata`).
- `Config/LibraryConfiguration.cs` (`Favorites`, and the `Documents/Brio/Poses` and `Documents/Anamnesis/Poses` folders of
  `ReEstablishDefaultPaths`), `Services/Library/ItemEntryBase.cs` (the heart) and `Services/Library/LibraryFavoritesFilter.cs`: favourite
  poses kept in the configuration, made one with a heart and shown alone by a filter, here keyed by the path relative to the library
  folder, and the Brio and Anamnesis pose folders offered, in `InstantPose/Posing/PoseLibrary.cs` (`PoseFavourites`),
  `InstantPose/Windows/PoseLibraryState.cs`, `InstantPose/Windows/PoseBrowserWindow.cs` and `InstantPose/Configuration.cs`.
- `Game/Core/AutoSaveService.cs` (its per-actor poses only), `Config/AutoSaveConfiguration.cs` and `UI/Windows/SettingsWindow.cs` (its
  autosave part): each actor's pose saved every 60 seconds while posing, on by default, in a folder per autosave named for its time, the
  newest 60 kept, set in the settings, in `InstantPose/Posing/PoseAutoSaves.cs`, `InstantPose/Windows/PoseAutoSaver.cs`,
  `InstantPose/Configuration.cs` and `InstantPose/Windows/PosingWindow.cs`.
- `Game/Actor/ActorSpawnService.cs` (`CloneCharacter` and `CreateEmptyCharacter`, lines 108 to 172 and 300 to 330, and `SpawnFlags`,
  lines 398 to 409): a clone created through `CreateBattleCharacter` and placed at the source's drawn spot, in
  `InstantPose/Game/ActorSpawner.cs`.
- `Game/GPose/GPoseService.cs` (`HeightScaleUpdate`, lines 60 to 128): the guard hook's signature and its detour skipping the game's
  function in GPose, in `InstantPose/Game/ActorSpawner.cs`.
- `Game/Core/TargetService.cs` (`OnFrameworkUpdate`, lines 61 to 79) and `Config/PosingConfiguration.cs` (`GPoseTargetChangesWithBrio` and
  `BrioTargetChangesWithGPose`, lines 52 to 53): the GPose target and the posed actor kept together by comparing addresses each tick, with
  its two settings (off and on by default), here following only a tracked actor and set only by the user's pick, in
  `InstantPose/Game/ActorList.cs` (`TargetSync`), `InstantPose/Windows/ActorRoster.cs`, `InstantPose/Windows/PosingWindow.cs` and
  `InstantPose/Configuration.cs`.
- `Capabilities/Actor/ActorLifetimeCapability.cs` (`MoveToCamera`, lines 35 to 48): an actor moved to the GPose camera through its model
  transform, here at the actor's own height, in `InstantPose/Game/ActorList.cs` (`ActorRules.UnderCamera`),
  `InstantPose/Windows/ActorRoster.cs` and `InstantPose/Windows/PoseEditor.cs` (`ModelMove`).
- `Entities/Actor/ActorEntity.cs` (`FriendlyName`, lines 35 to 51, and the rename on a double click, lines 76 to 79): a name shown in the
  actor list only, the game's name when none is given, in `InstantPose/Game/ActorList.cs` (`ActorNames`) and
  `InstantPose/Windows/PosingWindow.cs`.
- `IPC/CustomizePlusService.cs` (`GetActiveProfile`, lines 119 to 131): an actor's Customize+ profile read as its active profile's id,
  then that profile's data, in `InstantPose/Game/CustomizePlusProfiles.cs`.
- `UI/Widgets/Actor/ActorDynamicPoseWidget.cs` (design only: the eyes, head and body each following or not, aimed at the camera or a
  fixed spot): the gaze editor, here kept per actor for the GPose session and also aimed at another actor, in
  `InstantPose/Game/ActorGazes.cs` and `InstantPose/Windows/PosingWindow.cs`. The bones are turned by Instant Pose's writer (Instant
  Edit's look-at, below), not through the game's look-at as Brio does.
- `Capabilities/Actor/StatusEffectCapability.cs` (`CreateIfEligible`, `AddStatus` and `RemoveStatus`, lines 24 to 49),
  `Game/Actor/Extensions/StatusManagerExtensions.cs` (`GetAllStatuses` and `GetStatusManager`, lines 11 to 27),
  `UI/Widgets/Actor/StatusEffectsWidget.cs` and `UI/Controls/Selectors/StatusEffectSelector.cs` (its filter, lines 76 to 89): status
  effects on battle characters only, through the character's status manager (`AddStatus(id)`, `RemoveStatus(slot)` of any listed status),
  the active ones listed from its slots, and a picker of the Status sheet's rows with a status category, searched by name or id, with "a
  visual effect only" on at first. Here the statuses added are kept per actor and taken off again when GPose ends, on unload and on Clear,
  an add the actor has already is refused, and the slots are read from the array rather than through `GetStatusId`. In
  `InstantPose/Game/ActorStatuses.cs`, `InstantPose/Game/StatusGame.cs`, `InstantPose/Game/StatusCatalog.cs` and
  `InstantPose/Windows/PosingWindow.cs`.
- `Game/GPose/GPoseService.cs` (`TargetNameDelegate` and `TargetNameDetour`, lines 51 to 52, 87 to 88 and 95 to 106, the signature
  credited to Ktisis): the GPose target window's name hooked at the same function with the same signature, in
  `InstantPose/Game/TargetNameHook.cs` (Ktisis's design, below).
- `Game/WorldObjects/Objects/BrioPropObject.cs` (`Create`, `Reload`, `SetTransform`, `IsVisible`, `Destroy`) and
  `Game/WorldObjects/WorldObjectService.cs` (`SpawnPropInternal`, `Clone`, `MoveToCamera`, `DestroyAll`, and the prop case of
  `OnFrameworkUpdate`): a prop as a weapon model with no game object (`Weapon.Create` from the model ids and stains, placed, then
  `World.AddChild` and `OnAddedToWorld`), placed at your character with no turn and scale 1, moved by writing its position, rotation and
  scale with `IsTransformChanged`, `NotifyTransformChanged` and `UpdateTransforms(false)`, restained by building it again on the next frame
  (`CleanupRender`, `Initialize`, placed and added again), hidden by its transparency, duplicated with its model, stains and transform,
  destroyed by `CleanupRender` then `Dtor(1)`, every prop destroyed when GPose ends and on unload but not while the game shuts down. Here
  the props are capped at 50, an address is touched only while the world's child list holds it with its virtual table unchanged, a hidden
  prop stays hidden through a restain, and Move to camera keeps the prop's own height (as an actor's). In `InstantPose/Game/Props.cs` and
  `InstantPose/Game/PropGame.cs`.
- `Game/WorldObjects/Objects/BGOObject.cs` (`Create`, `SetTransform`, `Destroy`) and `Game/WorldObjects/Interop/BgObjectEx.cs` (`Create`,
  the model handle): a world object made from a bg model with `BgObject.Create(path, "")`, its position, rotation and scale written, and
  destroyed by `CleanupRender` then `Dtor(1)`. Here only the plugin's own studio models are made, the transform is followed by
  `NotifyTransformChanged`, and an address is touched only while the world's child list holds it with its virtual table and model handle
  unchanged. In `InstantPose/Game/StudioSetGame.cs`.
- `Resources/Extra/ModelDatabase.cs` (the Item sheet's equippable items, their `ModelMain` and `ModelSub`, and the prop list's
  "set, secondary, variant" ids): the prop catalog, here only the main and off hand items and the prop list's weapon ids, repeats of a name
  and model dropped, in `InstantPose/Game/PropCatalog.cs` and `InstantPose/Game/PropSheets.cs`. `Resources/Embedded/Data/Props.json` ships
  unmodified as `InstantPose/Resources/Data/Props.json`; its data is Anamnesis's (Brio's commit `be26807`, "Props handling": "JSON Data
  taken from Anamnesis with" its maintainer's approval), MIT (below).
- `UI/Windows/CatalogWindow.cs` (the favourites and recently spawned strips, a list clipper over the catalog) and
  `UI/Widgets/WorldObjects/WorldObjectWidget.cs` (a prop's model ids typed by hand and its two dyes): the Props tab's catalog with its
  favourites and recents kept in the configuration as model ids, and the prop's fields and stain pickers, in
  `InstantPose/Windows/PropPanel.cs` and `InstantPose/Configuration.cs`.
- `Resources/Extra/ModelDatabase.cs` (the gear part: every equippable item by its EquipSlotCategory's slots, a main hand item's `ModelSub`
  for the off hand, "None" and "Smallclothes"), `Game/Actor/Appearance/AppearanceExtensions.cs` (`GetEquipSlots`, lines 68 to 109),
  `Game/Actor/Appearance/SpecialAppearances.cs` (the Emperor's weapons 301 and 351 type 31, smallclothes 9903, the Emperor's 279 and 53, the
  invisible 6121 variant 12), `Game/Actor/Appearance/ActorEquipment.cs` (`Smallclothes`, `Invisible`, `Emperors`),
  `Capabilities/Actor/ActorAppearanceCapability.cs` (`RemoveAllEquipment`, `ApplySmallclothes`, `ApplyInvisibleClothes`, `ApplyEmperors`,
  lines 382 to 450) and `UI/Controls/Editors/GearEditor.cs` (the four quick state buttons, the hat, visor and Viera ears toggles on the head's
  row, the weapons' on the main hand's, the slot's dyes and ids): the Appearance tab's gear list and quick states. Here a ring goes on either
  hand whichever finger column says so, the waist nowhere, smallclothes only on the armour slots, the prop list's weapon ids for both hands
  (its two-part ids not read); each quick state is one set of exactly its parts, both glasses slots cleared, and the weapons hidden together
  (`HideWeapons`) rather than per hand. In `InstantPose/Game/GearCatalog.cs`, `InstantPose/Game/PropSheets.cs`,
  `InstantPose/Windows/AppearancePanel.Gear.cs` and `InstantPose/Game/AppearanceGame.cs` (`HideVieraEars`).
- `UI/Controls/Editors/ExtendedAppearanceEditor.cs` (alpha, wetness 0 to 1 and depth 0 to 3, the character and both weapons' tints),
  `Game/Actor/ActorAppearanceService.cs` (the wetness and tint writes, lines 292 to 323, on the body's and each weapon's draw object),
  `UI/Controls/Editors/ModelShaderEditor.cs` (muscle tone 0 to 2, the skin, mouth, hair, highlight, eye and feature colours) and
  `UI/Controls/Editors/AppearanceEditorCommon.cs` (the colour transform, lines 18 to 27 and 296 to 352, which credits Glamourer's
  `MaterialValueManager` by Ny: the colour shown as the square root of what is stored, stored squared): the Appearance tab's extended and
  shader editors. Here the values are held (written again every tick while set) rather than written once and hooked; the fields are
  ClientStructs' (`CharacterBase.Tint`, `WeatherWetness`, `SwimmingWetness`, `WetnessDepth`, `ForcedWetness`; `CustomizeParameter` through
  `Human.CustomizeParameterTypedCBuffer`) rather than Brio's hand-laid `BrioCharacterBase` and `BrioHuman`, so the eyes follow ClientStructs'
  `LeftColor` and `RightColor` where Brio has them swapped; the square root keeps the sign as the square does; each tint's fourth value has
  its own slider. In `InstantPose/Game/LookHolds.cs`, `InstantPose/Game/AppearanceGame.cs` and `InstantPose/Windows/AppearancePanel.Extended.cs`.
- `Game/Camera/BrioCamera.cs`: the game camera's fields ClientStructs doesn't name (zoom at `+0x13C`, pan at `+0x160` and collide at
  `+0x218` as two floats each, roll at `+0x170`), in `InstantPose/Game/CameraState.cs` (`CameraLayout`). Brio's file credits some of its offsets
  to [Lights, Camera, Action](https://github.com/NeNeppie/LightsCameraAction) by NeNeppie; only the offsets are taken, no code.
  `Game/Camera/CameraService.cs` (lines 47 to 63) and `Game/Input/GameInputService.cs` (line 47): the camera update, scene view, collision,
  matrix load, projection and input signatures, scanned for the Bridge's report and not hooked (the matrix load called is Ktisis's, below),
  in `InstantPose/Game/CameraHooks.cs`.
- `Game/Camera/VirtualCamera.cs` (`Zoom`, `FoV`, `Pan`, `Angle`, `PivotRotation`, `TogglePortraitMode`, `DelimitCameraStart` and
  `DelimitCameraStop`, lines 54 to 144 and 208 to 212), `Game/Camera/CameraService.cs` (`CameraUpdateDetour`, lines 67 to 85) and
  `UI/Controls/Editors/CameraEditor.cs` (`DrawBrioCam`, lines 231 to 434): the game camera's properties (angle, pan, distance, the FoV offset
  in the camera's `Zoom` field with its slider in degrees, roll), portrait as a quarter turn on the roll, the position offset added to the scene
  camera's position and look-at after the camera's update, lifted distance limits of 0 to 500 with the distance brought back inside on off,
  and a reset per property. Here each field is put back from the camera as GPose found it (the limits too, never ones taken when they were
  lifted), the FoV offset's range follows the camera's own FoV, the update detour changes only the active camera, and the hooks are on only
  while needed. In `InstantPose/Game/CameraControl.cs`, `InstantPose/Game/CameraHooks.cs` and `InstantPose/Windows/CameraPanel.cs`.
- `Game/Camera/VirtualCameraManager.cs` (`CreateCamera`, `CloneCamera`, `DestroyCamera`, `SelectCamera`, `DestroyAll` and
  `OnGPoseStateChange`, lines 68 to 135, 152 to 285 and 455 to 471), `Game/Camera/VirtualCamera.cs` (`ActivateCamera`,
  `DeactivateCamera`, `SaveCameraState` and `LoadCameraState`, lines 146 to 201), `Entities/Camera/CameraType.cs` and
  `UI/Widgets/Camera/CameraLifetimeWidet.cs` (clone, select, delete, rename and lock, lines 17 to 59): the camera list, one game camera and
  several saved cameras whose values a switch saves from the game camera and writes back, a default camera that can't be deleted and that a
  deleted current camera hands over to, the cameras dropped when GPose ends, camera kinds, and the list's buttons. Here the default camera
  holds nothing and switching to it puts the camera back as GPose began; a switch writes a camera whole after putting every touched field
  back, so no delimit, collision, offset, fixed position or orbit of the camera before is left (Brio's delimit leak, `VirtualCamera.cs` line
  108); a locked camera refuses edits and keeps its saved values; ids are never reused. In `InstantPose/Game/CameraList.cs`,
  `InstantPose/Game/CameraControl.cs` and `InstantPose/Windows/CameraPanel.cs`.
- `Game/Camera/VirtualCameraManager.cs` (the free camera, lines 308 to 453), `Config/InputManagerConfiguration.cs` (the free camera's
  keys, lines 35 to 44, and `FlipKeyBindsPastNinety`, line 97), `Config/PosingConfiguration.cs` (the movement switch's default, line 65),
  `Config/InterfaceConfiguration.cs` (the default speed, line 18) and `UI/Controls/Editors/CameraEditor.cs` (lines 26 to 229): the free
  camera as a camera of the list with its own position, rotation, speed and Move2D (forward kept level), the movement switch and the speed
  as settings for new free cameras, portrait turning the keys with the picture and the keys flipped past 90 degrees of roll, and its panel's
  rows. Here it is flown by the game's own turn and Instant Edit's keys without an input hook (below), its
  roll is the up vector written with the view, its speed is in metres a second, and Escape leaves it. In `InstantPose/Game/FreeCamera.cs`,
  `InstantPose/Game/CameraList.cs`, `InstantPose/Game/CameraControl.cs`, `InstantPose/Windows/Hotkeys.cs` and
  `InstantPose/Windows/CameraPanel.cs`.
- `Services/PresetSystem.cs` (`SaveCameraPreset`, `LoadCameraPreset` and `GetRelatievPosition`, lines 91 to 104 and 123 to 152) and
  `UI/Controls/Stateless/FileUIHelpers.cs` (the camera preset popup, lines 227 to 231 and 293 to 320): camera presets, a camera saved by
  name with its position relative to an actor and placed by that actor's position when loaded. Here a preset is a plain JSON record of the
  camera's saved fields (not Brio's MessagePack of its whole camera object), relative to the GPose target (else your GPose character) where
  it is drawn, the orbit target kept by actor, loaded as a new camera of the list, in its own file written atomically with a bad file backed
  up first. In `InstantPose/Game/CameraRecord.cs`, `InstantPose/Game/CameraPresets.cs`, `InstantPose/Game/CameraList.cs`,
  `InstantPose/Windows/CameraPresetActions.cs` and `InstantPose/Windows/CameraPanel.cs`.
- `Capabilities/Camera/BrioCameraCapability.cs` (`TrackEdit`, `Snapshot`, `Undo`, `Redo` and `CameraSnapshot`, lines 21 to 142),
  `Config/PosingConfiguration.cs` (`UndoStackSize`, line 61), `UI/Windows/SettingsWindow.cs` (lines 918 to 921) and
  `UI/Controls/Editors/CameraEditor.cs` (the undo and redo buttons, lines 54 to 66): camera undo and redo, one snapshot per finished edit,
  a history size of 50. Here the history is the camera's own, apart from the pose's and with its own setting and keys (unbound, where
  Brio's camera editor reuses the pose undo key); every step holds the camera's real values before the edit, not Brio's defaults
  (`CaptureBaseline`), and undo sets only the fields the step changed. In `InstantPose/Game/CameraHistory.cs`,
  `InstantPose/Game/CameraList.cs`, `InstantPose/Configuration.cs`, `InstantPose/Windows/Hotkeys.cs`,
  `InstantPose/Windows/CameraPanel.cs` and `InstantPose/Windows/PosingWindow.cs`.
- `Files/XATCameraFile.cs`, `Game/Cutscene/CutsceneManager.cs` (`StartPlayback`, `StopPlayback`, `UpdateCamera` and `OnGPoseStateChange`,
  lines 19, 62 to 66, 101 to 150 and 152 to 250), `Game/Cutscene/CutsceneCameraSettings.cs`, `Game/Camera/CameraService.cs`
  (`CameraSceneUpdateDetour`, lines 95 to 130, and the stop key polled there, line 104), `Config/InputManagerConfiguration.cs`
  (`Interface_StopCutscene`, Shift+B, line 15), `Config/Configuration.cs` (`LastXATPath`, line 46) and `UI/Controls/Editors/CameraEditor.cs`
  (`DrawBrioCutscene`, lines 507 to 631): XAT cutscene camera playback (.xcp): the file's layout (the magic `XCP1`, a keyframe count, records
  of position, rotation and FoV) and its 30 keyframes a second; the camera placed by the GPose target's draw position and turn taken when
  playback starts, the keyframes' positions scaled and offset in its axes; the view matrix written after the scene view calculation and
  loaded into the render camera; scale, offset, loop and FoV settings; hiding the windows while it plays; Shift+B to stop; the last folder
  remembered. Here the reader reads every keyframe (Brio's drops the last), refuses a file whose length isn't its header's and closes it;
  rotations blend by slerp the short way (Brio blends them straight); a loop wraps on the same frame and the end shows the last keyframe; the
  FoV is the camera's FoV offset set from the keyframe's FoV and put back on stop, with no projection hook; the view is written only into the
  active camera's own scene camera; the windows are simply not drawn while it plays, so every way it ends shows them; the stop key is read
  on the framework tick rather than inside the hook; a base actor can be picked. Brio's animation options (start all actors' animations, the
  N and M keys, the delays) are not adopted. In `InstantPose/Game/CutsceneFile.cs`, `InstantPose/Game/CutscenePlayer.cs`,
  `InstantPose/Game/CameraControl.cs`, `InstantPose/Game/CameraHooks.cs`, `InstantPose/Windows/CutsceneKeys.cs`,
  `InstantPose/Windows/Hotkeys.cs`, `InstantPose/Windows/CameraPanel.cs`, `InstantPose/Configuration.cs` and `InstantPose/Plugin.cs`.
- `Game/World/BrioEnvManager.cs` (`EnvState` and its section structs, lines 23 to 122): the environment state's sections at the offsets it
  shares with Ktisis's (below), in `InstantPose/Game/WorldSections.cs`. `Game/World/EnvironmentService.cs` (lines 111, 114 and 122),
  `Game/World/TimeService.cs` (line 97) and `Game/World/WorldRenderingService.cs` (line 42): the state copy, territory weather, Eorzea time,
  water and "environment part" signatures, scanned for the Bridge's report and not hooked; `EnvironmentService.cs` (`OnTerritoryChanged`) and
  `TimeService.cs` (`OnLogout`, `OnTerritoryChanged`): dropping the world's changes on a zone change and on logout, here putting them back.
  In `InstantPose/Game/WorldHooks.cs` and `InstantPose/Game/PoseSession.cs`.
- `Game/World/TimeService.cs` (`MinuteOfDay` and `DayOfMonth`, lines 51 to 82) and `UI/Widgets/World/TimeWeatherWidget.cs` (lines 33 to 70
  and 101): the Eorzea time of day by the minute and the day of a 32-day month, as two sliders where a change locks the time, and the
  weather's id field. Here the time is held by the game's own override and its flag rather than a hook that skips the time function, and a
  minute or day change keeps the month and year (Brio's rebuild drops them). `Game/World/EnvironmentService.cs` (`UpdateWeathersForCurrentTerritory`,
  lines 163 to 194): the zone's weathers with zeros skipped and each once, here read at ClientStructs' `WeatherIds` (+0x30) rather than +0x2C
  and kept in the scene's order. In `InstantPose/Game/EorzeaClock.cs`, `InstantPose/Game/WorldLocks.cs` and `InstantPose/Windows/WorldPanel.cs`.
- `UI/Widgets/World/SkyEditorWidget.cs` and `UI/Widgets/World/EnvironmentEditorWidget.cs`: the environment sections' slider ranges where
  they differ from Ktisis's (fog thickness and opacity, mapped by offset since Brio names the fog's fields differently), and a reset per
  section; `UI/Controls/Selectors/TextureSelector.cs`: the sky, cloud, cloud side and particle texture paths by id with the particle id
  taken as signed, and the highest id listed per kind. Here a section is switched on explicitly (Ktisis's design, below) rather than by any
  edit, the sun's visibility belongs to the fog rather than the sky, and the wind keeps Ktisis's ranges. In `InstantPose/Game/EnvFields.cs`,
  `InstantPose/Windows/EnvTexturePicker.cs` and `InstantPose/Windows/WorldPanel.cs`.
- `Capabilities/World/Environment/SkyEditorCapability.cs` (`IndoorLight`, lines 21 to 41) and `UI/Widgets/World/SkyEditorWidget.cs`
  (lines 280 to 294): the interior brightness setter (target, speed from the current brightness, transition flag) and its 0 to 1 slider,
  usable only inside a house. `Game/World/WorldRenderingService.cs` (lines 15 to 66): the water frozen by skipping its update while frozen.
  Here the brightness goes back when GPose ends (Brio never puts it back) and the water hook is on only while frozen. In
  `InstantPose/Game/WorldWaterHousing.cs`, `InstantPose/Game/WorldState.cs` and `InstantPose/Windows/WorldPanel.cs`.
- `Game/World/FestivalService.cs` (`AddFestival`, `RemoveFestival`, `ChangePhase`, `ResetFestivals`, `CheckFestivalRestrictions`,
  `OnFrameworkUpdate`, `OnTerritoryChanged` and `Dispose`), `Core/NumericsExtensions.cs` (`IsPointInPolygon`),
  `UI/Widgets/World/FestivalWidget.cs` and `UI/Controls/Selectors/FestivalSelector.cs`: the active festivals changed only in GPose through
  `GameMain.SetActiveFestivals` once the active layout's `FestivalStatus` is 0 or 5, the set found at the first change put back when GPose ends
  (through `QueueActiveFestivals` on unload) and forgotten on a zone change, a festival refused inside its interactive area by the player's X
  and Z with the even-odd point test, unsafe festivals hidden, a picker searched by name or id, and phases. Here the slots go to the game in
  order (Brio interleaves them 0, 4, 1, 5, 2, 6, 3, 7), one set waits at a time and a later change builds on it, a festival keeps its slot,
  the area rule covers every festival a change puts on, takes off or re-phases and never the put back, the game's own unsafe or unlisted
  festivals stay on, and the put back runs only in the zone the set was found in. `Resources/Embedded/Data/Festivals.json` ships unmodified as
  `InstantPose/Resources/Data/Festivals.json`; it is Brio's own data (added in Brio's commit `86e3119`, "Festival selection", 2023-01-26, and
  kept up since; neither the file, its commits nor Brio's README name another source). In `InstantPose/Game/FestivalCatalog.cs`,
  `InstantPose/Game/WorldFestivalEdits.cs`, `InstantPose/Game/WorldBaseline.cs`, `InstantPose/Game/WorldState.cs` and
  `InstantPose/Windows/WorldPanel.cs`.
- `Game/World/LightingService.cs` (`SpawnLight`, `SpawnGameLight`, `Destroy`, `DestroyAll`, the toggle's signature and the camera light
  slots read in `LightCtor`; its header credits Dynamis by Exter-N and LightsCameraAction by NeNeppie for help with Brio's lights),
  `Game/World/Interop/BrioLight.cs` (`Destroy`, `UpdateCulling`, `UpdateMaterials`, the render light's fields) and
  `Game/World/Interop/BrioEventGPoseController.cs` (the three camera light pointers at +0xE0), with `Game/Camera/VirtualCamera.cs`
  (`FreeCameraRotationAsQuaternion`): a light made with `Light.Create(shape, null, null)` at the camera, looking where it looks, its render
  light pointed at the scene light's transform and given Brio's values per shape (specular highlights, colour 20, intensity 1, quadratic
  falloff 1, spot 45 degrees, angular falloff 0.5 degrees, range 15, 10 or 8, no skew, character shadow range 110, shadow planes 0.01 to 17),
  destroyed by `CleanupRender` then `Dtor(1)` when GPose ends and on unload but not while the game shuts down, and a camera light turned off
  through the game's toggle. Here the function is ClientStructs' `Light.Create`, no constructor or destructor hook is made, an edit calls the
  light's culling and materials update once rather than `UpdateRender` every frame, the lights are destroyed over a copy of the list, a
  camera light pointer is followed only when its first word is the light virtual table, a camera light is turned off by ClientStructs'
  `DisableCameraLight` unless the toggle is asked for, and the camera lights' changed fields go back when GPose ends and on unload. In
  `InstantPose/Game/Lights.cs`, `InstantPose/Game/LightGame.cs` and `InstantPose/Testing/BridgeTools.Lights.cs`.
- `UI/Controls/Editors/LightEditor.cs` (`DrawLightProperties` and `DrawAdvancedShadows`), `Game/World/LightingService.cs` (`Clone`, lines
  323 to 371) and `Capabilities/World/Lights/LightLifetimeCapability.cs` (`MoveToCamera`): the light editor's fields and their ranges (spot
  angle and angular falloff 0 to 180 degrees, the flat light's skew as two angle sliders of -90 to 90 degrees, falloff power, range,
  intensity, character shadow range and shadow planes), a clone at its source's place and turn, and a light moved to the camera's place
  and turn. Here the colour is plain HDR rather than `sqrt(colour / 6)`, the flags are checkboxes by ClientStructs' names, a clone takes
  every field (the flags, falloff type and skew too), and a light is turned off by its visibility rather than an intensity of 0. In
  `InstantPose/Game/Lights.cs` and `InstantPose/Windows/LightPanel.cs`.
- `UI/Windows/Specialized/PosingOverlayWindow.cs` (`DrawLightOverlays`, `DrawQuad`, `DrawCircle`, `DrawLine`, `DrawCone`, lines 852 to
  1025; Brio's comment there reads "Very kindly inspired and borrowed from Stagehand by universalconquistador
  (https://github.com/universalconquistador/Stagehand)") and `Config/PosingConfiguration.cs` (`LightCircleNormalColor`,
  `LightCircleHoveredColor`, `LightCircleSelectedColor`, lines 17 to 19, and `AutoSelectLightWhenClickingOnALight`, line 56): the light
  shapes on the screen (a world light's three strokes, a point light's three rings and its range, a spot light's cone at its angle with Brio's
  ring spacing and the falloff cone, a flat light's quad, normal and skewed far quad), Brio's light colours, and a click on a light picking
  it. Here the colours are fixed (Brio's shapes take the light's own colour), the small shape is drawn for every light made and also when
  picked, the skew is read as radians as the Lights tab stores it (Brio's overlay reads it as degrees), the angles are held short of a
  quarter turn, a line behind the camera is split rather than joined, and the click is always on. In `InstantPose/Windows/LightShapes.cs`
  and `InstantPose/Windows/PosingOverlay.Lights.cs`.
- `Game/Actor/ActorAppearanceService.cs` (`SetCharacterAppearance`, lines 100 to 333), `Game/Actor/ActorRedrawService.cs` (`Redraw`,
  `DisableDraw`, `EnableDraw`, `DrawWhenReady`, lines 28 to 114), `Game/Actor/Appearance/AppearanceSanitizer.cs` and
  `Game/Actor/Appearance/AppearanceExtensions.cs` (`GetValidTribes`, `GetRace`, `GetAllowedGenders`, `GetAllowedBodyTypes`): a change of race,
  tribe, sex, body type or face (and the model id) redrawn after writing `DrawData`, a weapon loaded in place with its `DrawData` id written,
  the alpha written to the character; a redraw as `DisableDraw`, at least two frames, `IsReadyToDraw`, `EnableDraw`; the sanitizer's tribe,
  sex and body type rules and the Viera ears' fallback of 1. Here the look is read from the draw object for a human (Brio reads `DrawData`),
  the whole drawn look with the change is written into `DrawData` before a redraw, the in place path is live (Brio's always redraws), no
  Glamourer state is reverted or unlocked, the facewear goes through ClientStructs' `SetGlasses` once, the sanitizer runs only for a change
  that asks for race, sex, tribe, body type or tail shape and refuses a value asked for that doesn't fit, and the toggles are set again after a
  redraw only where they read otherwise. In `InstantPose/Game/ActorLook.cs`, `InstantPose/Game/ActorAppearances.cs` and
  `InstantPose/Game/AppearanceGame.cs`.
- `Game/Actor/Appearance/HumanData.cs` (`GetLipColors`, `GetFacepaintColors`) and `Game/Actor/Appearance/ActorCustomize.cs`: a light colour
  list as 96 dark colours, then the light ones from 128 that the byte's 0x80 bit picks, and the customize bytes' 0x80 switches. Here the
  colours are read from the file's interface blocks as Ktisis reads them (below). In `InstantPose/Game/HumanCmp.cs` and
  `InstantPose/Game/CustomizeMenus.cs`.
- `Game/Actor/Appearance/ActorAppearance.cs` (`FromBNpc`, `FromENpc`, `FromNpcEquip`, lines 79 to 336), `Game/Types/ActorAppearanceTypes.cs`
  (a mount's, minion's or ornament's model as a look), `Resources/GameDataProvider.cs` (the BNpcBase, Mount, Companion and Ornament rows with a
  model, and the BNpcLink list from LuminaSupplemental) and `UI/Controls/Selectors/NpcSelector.cs` (the kinds shown, the search by name, row
  and model id, the icons): the NPC library's looks (a battle NPC's BNpcCustomize bytes and NpcEquip row; an event NPC's customize columns
  and NpcEquip row with its own equipment columns over it, a set model replacing the slot with dyes 0, a set first dye replacing both dyes) and
  its picker. Here a mount also takes its Mount row's equipment columns as its gear, the list keeps one entry per kind, name and look, the
  customize and gear an NPC doesn't have are left as the actor has them, the glasses aren't touched, the event NPCs are
  Ktisis's resident ones (below), names come from the sheets' text, and the apply goes through Instant Pose's setter asking for exactly the
  parts taken. In `InstantPose/Game/NpcCatalog.cs`, `InstantPose/Game/NpcSheets.cs` and `InstantPose/Windows/AppearancePanel.Npc.cs`.
- `Files/AnamnesisCharaFile.cs` (lines 36 to 95: the `.chara` fields, their names and types, the vectors as "x, y, z", the shader colours
  and `IsExtendedAppearanceValid`), `Capabilities/Actor/ActorAppearanceCapability.cs` (the import and export: race and model both 0 refused,
  the drawn look and the shader colours written) and `UI/Windows/Specialized/ActorAppearanceWindow.cs` (the import and export buttons): the
  `.chara` reader and writer and the Appearance tab's File section. Here the file is read with every field checked (a repeated key, a number
  outside its field's range and a file over 16 MB refused), Ktisis's field variants are read too, a field the file doesn't have is left as
  the actor has it, the shader colours go through Instant Pose's held values by the buffer slot Brio reads them from, and the apply goes
  through Instant Pose's setter asking for exactly the parts taken. In `InstantPose/Game/CharaFile.cs`,
  `InstantPose/Windows/CharaFileActions.cs` and `InstantPose/Windows/AppearancePanel.Chara.cs`.
- `UI/Controls/Editors/AppearanceEditorCommon.cs` (lines 48 to 273: the collection, design and profile pickers with their search and a way
  back), `Capabilities/Actor/ActorAppearanceCapability.cs` (a collection set then the actor redrawn, a design applied, a profile set and
  reset) and `IPC/GlamourerService.cs`, `IPC/CustomizePlusService.cs` and `IPC/PenumbraService.cs` (the calls, a design applied with
  Glamourer's design default flags): the Appearance tab's plugin panels. Here a collection is changed only on Instant Pose's spawns (as a
  spawn's own assignment, put back at its delete), every change on any other GPose actor is recorded with what puts it back (Glamourer's
  state read before, applied again once and unlocked; a Customize+ temporary profile removed by its id) and put back when GPose ends, no
  lock key is used, and a per-actor route sends the toggles through Glamourer's meta states. In `InstantPose/Game/ActorLinks.cs`,
  `InstantPose/Game/ActorSpawns.cs`, `InstantPose/Game/GlamourerStates.cs` and `InstantPose/Windows/AppearancePanel.Plugins.cs`.
- `Services/MCDF/API/Data/MareCharaFileHeader.cs` (the "MCDF" mark, version 1, the header length and JSON), `MareCharaFileData.cs` (the
  header's fields), `Services/MCDF/Game/Services/MCDFService.cs` (`LoadFileHeader`, `McdfExtractFiles` and `ApplyDataAsync`: the LZ4 legacy
  stream and its flags, the files read in order after the header, the swaps over the files' redirects, a temporary collection with the files
  and the meta string as temporary mods, the Glamourer state, the Customize+ data decoded from base64) and `IPC/PenumbraService.cs` (the
  temporary collection calls): the MCDF import onto Instant Pose's spawns. Brio's MCDF code carries Mare's MIT notice (below, [MCDF](#mcdf)).
  Here every length is capped and read in chunks, a hash must be 40 or 64 hex digits and never names a file, every game path and swap target
  must be a relative game path, the files are written by their position under the plugin's own folder, the collection is kept while the spawn
  lives and deleted by its id with it, no lock key is used, and only Instant Pose's spawns take a file. In `InstantPose/Game/McdfFile.cs`,
  `InstantPose/Game/ActorSpawns.Mcdf.cs`, `InstantPose/Game/PenumbraCollections.cs`, `InstantPose/Windows/McdfFileActions.cs` and
  `InstantPose/Windows/AppearancePanel.Chara.cs`.
- `Services/ReferenceImageService.cs` (`DrawEntityWindow`, `DrawOverlayToolbar` and `DrawZoomedImage`: a borderless window per image,
  see-through until hovered, the toolbar of close, lock, name, opacity, zoom, rotation and reset, the wheel's 0.1 zoom step, a drag moving the
  window and a right drag panning, the picture fitted and turned as an image quad; every image closed when GPose ends),
  `Capabilities/ReferenceImage/ReferenceImageCapability.cs` (the file's bytes through `CreateFromImageAsync`, the texture disposed with the
  image) and `Entities/ReferenceImageEntity.cs` (zoom, pan, opacity and rotation per image): the reference images. Here a load's error is shown
  instead of swallowed, a file is checked first (format, length up to 64 MB, at most 16 open), a texture that arrives after its image closed is
  disposed, one zoom range serves the wheel and the slider, the pan is clamped, a locked window lets clicks through and is unlocked from the World
  tab, and nothing is saved. In `InstantPose/Windows/ReferenceImages.cs` and `InstantPose/Windows/ReferenceImageWindows.cs`.
- `Capabilities/Folder/FolderCapability.cs` (a folder's hide set on each descendant, its delete returning the children or destroying them)
  and `Entities/EntityManager.cs` (folders as entities of the scene tree, gone when GPose ends): the Scene tab's folders (design only). Here
  a folder keeps only its own hide switch and every item below follows it, so what is moved in later and a scene's load are hidden too
  (Brio applies it only at the toggle); a delete with the children deletes only what Instant Pose made (never your GPose character, the
  default camera or another plugin's actor), through each part's own delete, with no exception swallowed; the children are never detached
  while their list is walked. In `InstantPose/Game/SceneTree.cs`, `InstantPose/Windows/SceneTreeActions.cs` and
  `InstantPose/Windows/ScenePanel.cs`.

# MCDF

The MCDF character data file format read in `InstantPose/Game/McdfFile.cs` is Mare's (Mare Synchronos, by rootdarkarchon and contributors),
as Brio's MCDF code (above) and Ktisis's reader (below) read it; Instant Pose uses it through Brio's code, which carries Mare's MIT notice
(Brio's `Acknowledgements.md`, "MCDF", read 2026-12-05):

```text
 MIT License

Copyright (c) 2022 - 2025 rootdarkarchon & contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

# Anamnesis

The physics freeze signature (`0F 11 48 10 41 0F 10 44 24 ?? 0F 11 40 20 48 8B 46 28`) and its patch sites come from
[Anamnesis](https://github.com/imchillin/Anamnesis) by imchillin and contributors, `AddressService.cs`
("SkeletonFreezePhysics"), as Brio's `PhysicsService.cs` credits it. Instant Pose uses it through Brio's code (above).
The .cmp reader in `InstantPose/Posing/CmpFiles.cs` adapts Brio's `Files/CMToolPoseFile.cs`, which carries the MIT notice of
Anamnesis's `Files/CmToolPoseFile.cs` ("Copyright(c) © Anamnesis"). The prop list `InstantPose/Resources/Data/Props.json` is Anamnesis's
data as Brio ships it (above). The `.chara` character file format read and written in `InstantPose/Game/CharaFile.cs` is
Anamnesis's, as Brio's and Ktisis's copies of it describe it (above and below); no Anamnesis source is copied for
it. No other Anamnesis source is included. Anamnesis is under the
MIT License (its `LICENSE.md`, read 2026-12-01):

```text
MIT License

Copyright (c) 2020–2023 W & A Walsh;
Copyright (c) 2023–2026 Aetherworks Group;
For individual Copyright Holders visit: https://github.com/imchillin/Anamnesis/graphs/contributors

Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
documentation files (the "Software"), to deal in the Software without restriction, including without limitation the
rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to permit
persons to whom the Software is furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all copies or substantial portions of the
Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.
```

# Ktisis

[Ktisis](https://github.com/ktisis-tools/Ktisis) by the Ktisis contributors (GPL-3.0), revision `2c8015c6`.
Paths are relative to its `Ktisis/` folder.

- `Scene/Modules/Actors/ActorModule.cs`: hooking character creation and destruction through the FFXIVClientStructs
  `Character` vtable members `OnInitialize`, `Dtor` and `Terminate`, in `InstantPose/Game/ActorTracker.cs`.
- `Scene/Entities/Skeleton/EntityPose.cs`: reading each partial's pose again every frame and rebuilding its bones
  when the partial's skeleton resource id changes, and the `j_f_face` Dawntrail face test, in
  `InstantPose/Posing/SkeletonReader.cs`, `InstantPose/Posing/PartialIdentity.cs` and `InstantPose/Posing/SkeletonFlags.cs`.
- `Data/Config/Sections/CategoryConfig.cs` (`ShowNsfwBones`), `Data/Config/Bones/BoneCategory.cs` (`IsNsfw`),
  `Scene/Factory/Builders/PoseBuilder.cs` (lines 104 to 105, an NSFW category's bones left out while the switch is off) and
  `Data/Schema/Categories.xml` (lines 558 to 605, the IVCS genital and bottom categories marked NSFW): the NSFW switch over the
  same three IVCS categories of Brio's file, in `InstantPose/Posing/BoneCategories.cs`, `InstantPose/Posing/BoneFilter.cs` and
  `InstantPose/Configuration.cs`.
- `Data/Config/Sections/PresetConfig.cs` and `Interface/Components/Config/PresetEditor.cs`: named presets kept in the
  configuration (a name to a set) with a small editor that deletes them, here naming categories rather than bones, in
  `InstantPose/Posing/BoneFilter.cs` (`CategoryPresets`), `InstantPose/Configuration.cs` and `InstantPose/Windows/PosingWindow.cs`.
- `Editor/Posing/PosingManager.cs` (`ApplyPoseFile`, lines 225 to 295), `Editor/Posing/Data/PoseContainer.cs` (lines 130 to 224, a
  selected bone under a parent left out takes its pose relative to that parent), `Common/Utility/PoseUtil.cs` (`EarBones`,
  `BunnyEarBones`) and `Scene/Entities/Skeleton/EntityPose.cs` with `Data/Files/PoseFile.cs` (`HasDTFace`): the import's modes (the face as partials 1 and 2), selected bones with their
  descendants and anchor groups, the ears left out and the face guard on `j_f_face`, in `InstantPose/Posing/ImportChoice.cs`.
  `Interface/Windows/Import/PoseImportDialog.cs` and `Interface/KTK/PreviewNode.cs` (lines 165 to 300): the import's options and their
  live preview, applied or cancelled, and applying on select (`ImportPoseApplyOnSelect`), in `InstantPose/Windows/PosingWindow.cs`,
  `InstantPose/Windows/SettingsWindow.cs` and `InstantPose/Windows/ImportPreview.cs`.
- `Interop/Ipc/GlamourerIpcProvider.cs` (`CopyState`, lines 82 to 86, called by `Interface/Editor/Context/SceneEntityMenuBuilder.cs` line
  206 on a duplicate): a copy's Glamourer state read from its source (`GetStateBase64`) and applied without a lock, so the user can still
  edit it, in `InstantPose/Game/GlamourerStates.cs` and `InstantPose/Game/ActorSpawns.cs`.
- `Interface/Editor/Popup/ActorGazeTargetPopup.cs` (design only: another actor of the scene picked as the gaze target), in
  `InstantPose/Game/ActorGazes.cs` and `InstantPose/Windows/PosingWindow.cs`.
- `Scene/Modules/GroupPoseModule.cs` (`UpdateGposeTarNameHook` and `UpdateGposeTarNameDetour`, lines 71 to 88),
  `Common/Extensions/GameObjectEx.cs` (`IsPcCharacter` and `GetNameOrFallback`, lines 29 to 49) and
  `Data/Config/Sections/EditorConfig.cs` (`IncognitoPlayerNames`, line 28, off by default): the GPose target window's name hooked by
  signature and replaced with the scene's name, a player character shown as "Actor N" while the setting is on. Here the text is the Actors
  list's name of a tracked target, else "Actor N" counted from the player's copy (201 is Actor 1), written as UTF-8 after the game's
  function and only while the game's cache holds the target, with the cache cleared once when it stops; in
  `InstantPose/Game/TargetNames.cs`, `InstantPose/Game/TargetNameHook.cs`, `InstantPose/Configuration.cs`,
  `InstantPose/Windows/ActorRoster.cs` and `InstantPose/Windows/PosingWindow.cs`.
- `Scene/Entities/World/WorldEntity.cs` (lines 37 to 45): the world's children walked as a ring from its first child through
  `NextSiblingObject` until it comes back round, here capped and read once a frame to check that a prop is still in the world, in
  `InstantPose/Game/PropGame.cs`.
- `Services/Game/ActorService.cs` (`GetOverworldActors`, lines 51 to 60) and `Common/Extensions/GameObjectEx.cs` (`IsDrawing` and
  `IsEnabled`, lines 96 to 107): the actors from the world a spawn can add to GPose, objects outside the GPose range that are enabled and
  drawing (their render flags all clear). Here they must also be characters of kind Pc, BattleNpc or EventNpc (Ktisis's minions and mounts
  are left out) with a visible draw object, our own spawns left out, listed nearest first, and each is copied through Instant Pose's native
  spawn rather than Ktisis's GPose event; in `InstantPose/Game/WorldSources.cs`, `InstantPose/Game/ActorSpawner.cs` and
  `InstantPose/Windows/PosingWindow.cs`.
- `Editor/Camera/CameraModule.cs` (lines 120 to 208): the scene view calculation (`CalcViewMatrix`) and camera collision (`CameraCollide`)
  hooks with their signatures and argument lists, here made and left off until a camera feature needs one (the scene view while a cutscene
  plays); the matrix load's signature and argument list (`LoadMatrixDelegate`), called after the scene view detour writes a cutscene's view
  (`CalcViewMatrixDetour`, lines 162 to 177); and the camera control and input signatures, scanned for the Bridge's report and not hooked;
  in `InstantPose/Game/CameraHooks.cs`.
  `Structs/Camera/GameCameraEx.cs`: the same unnamed camera offsets as Brio's (above), in `InstantPose/Game/CameraState.cs`.
- `Editor/Camera/Types/EditorCamera.cs` (`FixedPosition`, `RelativeOffset`, `WritePosition` and `SetDelimited`, lines 30 to 31 and 60 to 97),
  `Editor/Camera/CameraModule.cs` (`CameraCollideDetour`, lines 200 to 208) and `Interface/Windows/CameraWindow.cs` (`DrawFixedPosition`,
  `DrawRelativeOffset` and `DrawAnglePan`, lines 216 to 277): a fixed position the camera stays at with the relative offset added and the
  look-at moved as far, fixed by a lock at the place shown less the offset; lifted pitch limits of -1.5 to 1.5; collision off as the collision
  hook holding the camera at the distance the game wants plus 0.001; angle and pan shown in degrees. Here delimit off writes the limits GPose
  began with rather than Ktisis's constants, and the pitch limits are held before each camera update, as Instant Edit's free camera holds its
  own (below). In `InstantPose/Game/CameraControl.cs`, `InstantPose/Game/CameraHooks.cs` and `InstantPose/Windows/CameraPanel.cs`.
- `Editor/Camera/CameraModule.cs` (`InitVfHook` and `CameraTargetDetour`, lines 58 to 65 and 297 to 307), `Editor/Camera/Types/EditorCamera.cs`
  (`OrbitTarget`, line 29) and `Interface/Windows/CameraWindow.cs` (`DrawOrbitTarget`, lines 142 to 212): the orbit target, the camera's
  `GetCameraTargetObject` (virtual table slot 18) hooked to hand the game a chosen actor in place of its own target. Here the slot is taken
  from the active camera's ClientStructs `Camera` table with no signature, the detour answers only the camera GPose began with while it is
  the active one, only on the framework thread and only for an actor still tracked at its index and address, the hook is on only while a
  camera has an orbit target, and an actor that goes takes the orbit off every camera; no tracking modes. `Editor/Camera/CameraManager.cs`
  (`SetNext` and `SetPrevious`, lines 123 to 135), `Actions/Handlers/Camera/CameraNextAction.cs` and `CameraPreviousAction.cs` (the ] and [
  default keys) and `Interface/Components/Workspace/CameraSelector.cs`: cycling the camera list round its ends, its two keys and the list's
  add and delete. In `InstantPose/Game/CameraHooks.cs`, `InstantPose/Game/CameraControl.cs`, `InstantPose/Game/CameraList.cs`,
  `InstantPose/Windows/Hotkeys.cs` and `InstantPose/Windows/CameraPanel.cs`.
- `Editor/Camera/CameraModule.cs` (`CameraCalculateLookPositionDetour` and `CalculateAveragePosition`, lines 246 to 293),
  `Editor/Camera/Types/EditorCamera.cs` (`TrackingMode`, `Target`, `Tracking` and `RelativeOffset`, lines 14 to 51 and 73) and
  `Interface/Windows/CameraWindow.cs` (`DrawTracking`, lines 279 to 310), behaviour only: a camera that tracks chosen bones of an actor,
  looking at their average world position ("Pan", here Aim) or moving with them ("Follow"), the bones taken from the selection. Here no hook
  of its own (Ktisis hooks the look-position function, for every camera): the camera's update, already hooked, writes the look-at, or moves
  the camera and its look-at together, after the game's update, only for the camera GPose began with while it is the active one and only on
  the framework thread; Follow moves by how far the point has moved from its skeleton's place since tracking began, so nothing jumps;
  a frame with no bone read writes nothing (Ktisis divides by zero there) and a point at the camera aims nowhere; Ktisis's mixed mode isn't
  copied; the bones are saved in camera presets and scenes; an actor that goes takes the tracking off every camera. In
  `InstantPose/Game/CameraTracking.cs`, `InstantPose/Game/CameraControl.cs`, `InstantPose/Game/CameraHooks.cs` and
  `InstantPose/Windows/CameraPanel.cs`.
- `Editor/Camera/Types/EditorCamera.cs` (`SetOrthographic`, lines 99 to 110) and `Services/Game/CameraService.cs` (line 56), behaviour
  only: a camera's orthographic view by the render camera's ortho switch and height. Here the height starts at what the perspective view
  shows, so nothing jumps (Ktisis's starts at a fixed zoom), it is held by the camera's update, already hooked, after the game's update,
  only for the camera GPose began with while it is the active one, and turning it off puts back the game's own switch and height as GPose
  found them, only when Instant Pose wrote them (Ktisis writes 10 back), also at GPose end and on unload; the gizmo goes orthographic with
  the projection. In `InstantPose/Game/CameraControl.cs`, `InstantPose/Game/CameraState.cs`, `InstantPose/Game/CameraHooks.cs`,
  `InstantPose/Camera/PoseGizmo.cs` and `InstantPose/Windows/CameraPanel.cs`.
- `Data/Config/Sections/EditorConfig.cs` (`WorkcamSlowMulti`, line 37) and `Editor/Camera/Types/WorkCamera.cs` (line 69): the free camera's
  slower key, Ctrl, at a quarter of the speed, in `InstantPose/Game/FreeCamera.cs` and `InstantPose/Windows/Hotkeys.cs`.
- `Data/Files/SceneFile.cs` (`CameraInfo`, lines 96 to 109) and `Services/Data/SceneDataService.cs` (lines 230 to 243): a camera's
  scene data as its orbit target by actor, its fixed position relative to an actor, its angle and distance, flags, name and active state
  (design only). Here the record keeps the orbit target as you or by the name the Actors list shows rather than an object index, and the
  setup, view and free camera of Instant Pose's cameras, in `InstantPose/Game/CameraRecord.cs`.
- `Structs/Env/EnvState.cs` and `Structs/Env/Weather/*.cs`: the environment state's sections (sky id, lighting, stars, fog, clouds, rain,
  dust, wind) with their offsets and names, in `InstantPose/Game/WorldSections.cs`. `Scene/Modules/EnvModule.cs` (`EnvOverride` and the
  hooks, lines 16 to 29 and 99 to 147): an override flag per section, and the environment state copy, environment manager update and water
  update hooks with their signatures and argument lists, here made off and turned on only while a feature needs one, the copy's override
  applied only to the environment manager's own state on the framework thread with the game's fresh values kept for the restore, and the
  weather written only into that manager; its Eorzea time signature and argument list (lines 101 and 129 to 139), here a hook made and left
  off as a fallback that would write the override with its flag rather than the clock and the override without it. In
  `InstantPose/Game/WorldSections.cs` and `InstantPose/Game/WorldHooks.cs`.
- `Services/Data/HousingDataService.cs` (`IndoorLight`, `SSAOEnabled`, `SSAOHook` with its signature and argument list, `ResetLighting`,
  `ResetSSAO`, lines 20 to 125), `Interface/Components/Environment/Editors/HousingEditor.cs` and
  `Interface/Components/Environment/Editors/WaterEditor.cs`: the house's brightness written as its runtime target with a transition, the SSAO
  set by calling the game's function, both put back when GPose ends, and the water frozen by skipping its update, dropped when GPose ends.
  Here the brightness and SSAO go back to the values found before the first change rather than the saved ones, only when changed and only
  while the interior is still the one they were found in; the water's unnamed floats are not shown. In `InstantPose/Game/WorldWaterHousing.cs`,
  `InstantPose/Game/WorldBaseline.cs`, `InstantPose/Game/WorldState.cs`, `InstantPose/Game/WorldHooks.cs` and `InstantPose/Windows/WorldPanel.cs`.
- `Interface/Windows/Editors/EnvWindow.cs` (`DrawWeatherTimeControls`, lines 119 to 152), `Interface/Components/Environment/WeatherSelect.cs`,
  `Services/Environment/WeatherService.cs` and `WeatherInfo.cs`: a lock that takes the current time and weather when turned on, and the weather
  picker, a combo of the zone's weathers (the environment scene's `WeatherIds`) with the Weather sheet's names and icons, an unnamed row by
  its number. Here time and weather have a lock each, the time lock is the game's own override rather than a per-frame write, and Ktisis's day
  formula (`Interface/Widgets/Environment/DayTimeControls.cs`) is not used. In `InstantPose/Game/WorldLocks.cs`,
  `InstantPose/Game/WeatherCatalog.cs` and `InstantPose/Windows/WorldPanel.cs`.
- `Interface/Components/Environment/Editors/EditorBase.cs`, `SkyEditor.cs`, `LightingEditor.cs`, `StarsEditor.cs`, `FogEditor.cs`,
  `RainEditor.cs`, `WindEditor.cs` and `ParticlesEditor.cs`, with `Scene/Modules/EnvModule.cs` (`EnvOverride`, `ApplyState`): an enable switch per
  section whose editor stays off until it is on, the fields of each section in its order, their slider ranges (the wind's direction and
  angle in degrees and its speed from 0 to 1.5) and the snow texture for particle id 1. Here switching a section on takes its values as
  found into Instant Pose's plan, which the state copy hook writes over the game's copy only for the environment manager's own state; the
  game's fresh values are kept and written back when the section is switched off; the unnamed fields are not shown. `Interface/Components/Environment/SetTextureSelect.cs`:
  the texture button with its six-wide popup grid and the staggered loading, here five more each frame over only the textures that exist.
  In `InstantPose/Game/EnvFields.cs`, `InstantPose/Game/WorldSectionEdits.cs`, `InstantPose/Windows/EnvTexturePicker.cs` and
  `InstantPose/Windows/WorldPanel.cs`.
- `Scene/Modules/Lights/LightModule.cs` (`BuildLightEntities`, `RefreshLightEntities`, `AddLight`, `UpdateLightObject`, the toggle's
  signature), `Scene/Modules/Lights/LightSpawner.cs` and `Structs/GPose/GPoseState.cs`: the lights as a named list ("Light", "Camera
  Light N"), the three camera lights read from the GPose controller's slots at +0xE0, and a light's culling and materials update after each
  change. Here the updates are the light's own virtual functions (slots 6 and 11) rather than signatures, a light is made by ClientStructs'
  `Light.Create` rather than Ktisis's allocation, constructor, init and setup, `ObjectFlags |= 2` is not set (a named switch, off), a light
  is destroyed with `Dtor(1)`, the slots are polled once a frame rather than through a hook on the toggle, and a slot's pointer is followed
  only when its first word is the light virtual table. In `InstantPose/Game/Lights.cs` and `InstantPose/Game/LightGame.cs`.
- `Scene/Modules/Lights/LightModule.cs` (`UpdateSceneLightTexture` and the signatures of the scene light texture setter and the path's
  resource category, lines 162 to 195), `Scene/Entities/World/LightEntity.cs` (`RemoveGobo` and `SetGobo`, lines 98 to 111),
  `Interface/Windows/Editors/LightWindow.cs` (lines 96 to 110, 156 to 186 and 207 to 245) and `Data/Library/gobos.csv`: a spot or flat light
  given a texture (a gobo) by the path's category and the setter, picked from a list of game textures named by their housing items with
  their previews and a search by name or path, taken off by releasing the scene light's handle, and dropped when the light becomes another
  shape. `Data/Library/gobos.csv` ships unmodified as `InstantPose/Resources/Data/gobos.csv` (added in Ktisis's commit `eeaa6d5e`, "loose
  picker and gobo csv structure", 2025-12-21). Here the list is read by Instant Pose's own reader (blank lines and CRLF taken, where
  Ktisis's `GoboReader` loops forever on a blank line), the signatures are called only when each matches exactly once, a texture the light
  already holds is released before another is set (Ktisis's set doesn't, and its remove clears the render light's texture without letting
  it go): the scene light's handle and the render light's texture each let go once and the light marked as holding none, a set counts
  only when the game keeps a handle, the picker is a grid of previews of only the textures the game has, a camera light takes none, and
  presets and scenes keep the texture.
  In `InstantPose/Game/GoboCatalog.cs`, `InstantPose/Game/Lights.cs`, `InstantPose/Game/LightGame.cs`, `InstantPose/Game/LightRecord.cs`,
  `InstantPose/Windows/GoboPicker.cs` and `InstantPose/Windows/LightPanel.cs`.
- `Interface/Windows/Editors/LightWindow.cs` (`DrawLightTab`, `DrawShadowsTab` and `DrawLightFlag`) and `Scene/Entities/World/LightEntity.cs`
  (`IsHidden`): the light editor grouped Light and Shadows, the shape and falloff type as combos, the flags as checkboxes, the colour as
  an HDR colour edit, and a light hidden by its draw object's `IsVisible`. Here the visibility is set to the value asked rather than
  flipped, Line and Specular are not offered (p6-map open check 12), each field has a reset, and the editor sits under the list in the
  Lights tab rather than in its own window. In `InstantPose/Game/Lights.cs`, `InstantPose/Game/LightGame.cs` and
  `InstantPose/Windows/LightPanel.cs`.
- `Services/Game/WorldService.cs` (`RecurseWorld`, `RecurseChildren`) and `Structs/Objects/WorldObject.cs` (`GetChildren`, `ObjectType`;
  its header credits [ffxiv-pathfinder](https://github.com/ktisis-tools/ffxiv-pathfinder) by the Ktisis contributors), with
  `Scene/Modules/Lights/LightModule.cs` (`AddFromOverworld`) and `Scene/Entities/World/LightEntity.cs` (`UpdateWorldLight`,
  `ResetWorldLight`, `Delete`): the world's lights found by walking `World`'s children recursively and keeping objects whose type is a light,
  and a world light imported by copying its values into a new light and hiding the original by its visibility until the copy is deleted.
  Here the walk runs only on demand rather than at every GPose start, leaves out `World`'s siblings, is bounded by count and depth, reads each
  object's first word safely first and keeps only lights with the light virtual table; no list of world lights outlives the GPose session
  (Ktisis's `Clean` never empties its `Lights`); the copy takes every field through Instant Pose's light values (flags, falloff type, skew,
  place and turn); the original is re-hidden each frame only when it reads visible again and only while its address still holds a light at
  the position recorded at import, and it is shown again only when a fresh walk still finds it there and it was visible when copied. In
  `InstantPose/Game/Lights.cs`, `InstantPose/Game/LightGame.cs`, `InstantPose/Windows/LightPanel.cs` and
  `InstantPose/Testing/BridgeTools.Lights.cs`.
- `Interface/Overlay/SceneDraw.cs` (`DrawWorldLights`, lines 283 to 327) and `Data/Config/Sections/OverlayConfig.cs` (`WorldNodeRadius`,
  `WorldNodeOutlineWidth`, `WorldNodeScaleFactor`, `LightNodeColor`, `WorldCameraRange`, lines 27 to 35): a marker on the screen for each
  world light within 30 metres of the camera and not imported yet, a filled triangle with a dark outline shrinking to 0.6 at the range,
  whose click imports the light. Here the markers come from the last walk (on demand, never each frame) rather than a list kept from the
  GPose start, the distance is measured in three dimensions rather than across the ground, the walk's visibility isn't asked, the
  settings are fixed, and the copy is picked in the Lights tab. In `InstantPose/Windows/LightShapes.cs` and
  `InstantPose/Windows/PosingOverlay.Lights.cs`.
- `Scene/Entities/World/LightEntity.cs` (`SetAttach` and `IsAttached`, lines 46 to 49; `Detach`, line 59; `Update`, lines 79 and 80) and
  `Editor/Posing/Attachment/AttachManager.cs` (`Attach`, `Detach`, `Invalidate` and `Dispose`): a light attached to a bone, given the bone's
  transform each frame, detached when its skeleton goes and all attachments cleared together. Here an offset and turn from the bone are
  taken at attach so nothing jumps (Ktisis puts the light on the bone itself), props attach too (keeping their own scale; the bone's and actor's scale are not applied),
  the bone is found again by name after a redraw (the light or prop holds where it is meanwhile), a light or prop moved by hand while
  attached takes its offset again rather than being written back, nothing is written while the transform is unchanged, the link is
  dropped with a note when its actor goes and all links are cleared when GPose ends, and scenes save and load the link by the scene's actor.
  In `InstantPose/Game/BoneLinks.cs`, `InstantPose/Game/BoneLinkGame.cs` and `InstantPose/Windows/BoneLinkRow.cs`.
- `Editor/Characters/Handlers/CustomizeEditor.cs` (`UpdateCustomizeData` and `IsRedrawRequired`, lines 77 to 94, and the Viera ears' range,
  lines 57 to 60), `Editor/Characters/Handlers/EquipmentEditor.cs` (`SetEquipIndex`, `SetHatVisible`, `SetVisorToggled`, `SetGlassesId`,
  `SetWeaponIndex`, lines 36 to 126) and `Common/Extensions/GameObjectEx.cs` (`Redraw`, lines 144 to 149): customize drawn in place by
  `Human.UpdateDrawData` with the equipment skipped, a redraw when the game refuses it or race, tribe, sex or face changes; gear by
  `SetEquipmentSlotModel`, the hat by `HideHeadgear` with the head slot drawn again when shown, the visor by `SetVisor`, glasses by
  `SetGlasses`, weapons by `LoadWeapon`; and a redraw by `DisableDraw` and `EnableDraw` back to back, here only where no frame can be waited
  for (GPose's end and an unload without Penumbra). Here the new customize bytes are handed to `UpdateDrawData` rather than written into
  `Human.Customize` first, the draw object's equipment and glasses are handed in as drawn, and no state of Ktisis's own (its override table)
  is kept. In `InstantPose/Game/ActorLook.cs`, `InstantPose/Game/ActorAppearances.cs` and `InstantPose/Game/AppearanceGame.cs`.
- `Editor/Characters/CharacterModule.cs` (`EnableDrawDetour`, `CreateCharacterDetour` and `PreHandleCreate`, lines 72 to 178) and
  `Services/Data/CustomizeService.cs` (`CalcDataIdFor`, `IsFaceIdValidFor`, `IsHairIdValidFor`, `FindBestFaceTypeFor` and the face and hair
  path resolvers, lines 26 to 97, which credit Xande): an override layer replayed inside the character create call, the enable draw hook
  noting which actor is drawn and the create hook writing the layer's model id, customize bytes and equipment over the call's arguments
  before the game's function, and the face and hair model paths by tribe and sex with a face also found 100 above. Here both hooks are
  ClientStructs' (`CharacterBase.Create` by its address, `EnableDraw` from the `Character` virtual table) rather than signatures, made off
  and on only while the table holds an entry rather than for the whole GPose session; an actor is matched by object index (201 to 439 only)
  and address on the framework thread; the table holds only the parts a redrawing edit changed, is updated by later edits, drops an actor
  that goes and is emptied on every exit; it replays once per enable draw, the head yielding where the game passed other than `DrawData`'s
  rather than being blanked for a hidden hat; no animation mode is changed; and a face or hair with no model is refused before it reaches
  the game rather than moved to the next one in the hook. In `InstantPose/Game/LookOverrides.cs`, `InstantPose/Game/AppearanceHooks.cs`
  and `InstantPose/Game/ActorAppearances.cs`.
- `Interface/Components/Chara/CustomizeEditorTab.cs`, `Interface/Components/Chara/Popup/FeatureSelectPopup.cs`,
  `Interface/Components/Chara/Popup/ParamColorSelectPopup.cs`, `Editor/Characters/Make/MakeTypeData.cs` (whose facial feature icons credit
  karou), `Editor/Characters/Handlers/CustomizeEditor.cs` (`SetHeterochromia`, `GetHeterochromia`, `SetEyeColor`, lines 96 to 126) and
  `GameData/Chara/CharaCmpReader.cs` (whose tribe offsets credit ergo's [Anamnesis](https://github.com/imchillin/Anamnesis) commit
  `af766e2`): the customize editor's layout (sex, tribe and sliders, the numbered eye, mouth, eyebrow, nose and jaw menus on the left; skin,
  hair, highlight and face paint colours, the icon grids and the facial feature toggles with the legacy tattoo on the right), the menus from
  the CharaMakeType rows (each byte's kind from its `SubMenuType`, a large icon menu as a run of CharaMakeCustomize rows, face paint from its
  second param) with the faces and hairs probed from the game's files, the 0x80 switches (highlights, small iris, lip colour, face paint
  flip, a light colour), the eye link, and the `human.cmp` colour lists by block and by tribe and sex. Here the CharaMakeCustomize run is
  read back and on to the first empty row rather than from two rows before for 99 or 49 rows, face paint gets a "none", the sheet's Iris
  Size row isn't read as byte 15, the face and hair lists keep only what has a model, a tribe or sex change fits the face, hair and other
  listed bytes to the new tribe, highlights are 192 colours rather than 208, every byte can also be typed, each change goes through Instant
  Pose's setter (one set for the bytes it changes) and no state of Ktisis's own is kept. In `InstantPose/Game/CustomizeMenus.cs`,
  `InstantPose/Game/HumanCmp.cs`, `InstantPose/Game/CustomizeSheets.cs` and `InstantPose/Windows/AppearancePanel.cs`.
- `Interface/Components/Chara/EquipmentEditorTab.cs` (the two columns, main hand and head to feet, off hand and the accessories, each slot's
  icon with a right click to unequip, its ids, its two dye buttons with a right click to clear, the glasses row, the fallback icons),
  `Interface/Components/Chara/Types/EquipInfo.cs` and `Types/WeaponInfo.cs` (unequip to 0, an item's dyes kept) and `GameData/Excel/ItemSheet.cs`
  (`ItemModel`: a gear piece's set and variant, a weapon's set, base and variant from the packed id): the Appearance tab's gear editor. Here
  the item list is read once with Brio's specials and the prop list, filtered per slot by a column of 1 (not any non-zero one), searched by
  name or ids under a list clipper; ids typed by hand are set on Enter; both glasses slots are shown; each change goes through Instant Pose's
  setter asking for exactly its slot. In `InstantPose/Game/GearCatalog.cs` and `InstantPose/Windows/AppearancePanel.Gear.cs`.
- `Scene/Entities/Game/ActorEntity.cs` (`UpdateChara`, lines 106 to 115: the wetness written every frame while set) and
  `Interface/Windows/Editors/ActorWindow.cs` (lines 117 to 176: opacity, the actor tint with its reset, the wetness switch and its weather,
  swimming and depth sliders): the held values and the Appearance tab's extended editor. Here every held field (tints, wetness, shader
  colours) is written again each tick only where the game changed it, a release puts back the value first found on the same draw object,
  and the tint is held rather than written once. In `InstantPose/Game/LookHolds.cs` and `InstantPose/Windows/AppearancePanel.Extended.cs`.
- `Services/Data/NpcService.cs` (the battle and resident NPCs, only resident NPCs with a map, one entry per name, model, customize and
  equipment), `GameData/Excel/BattleNpc.cs`, `ResidentNpc.cs` and `EventNpc.cs` (customize bytes all 0 and equipment all 0 as none, the "B:"
  and "E:" labels), `Common/Extensions/StringEx.cs` (`FormatName`), `Editor/Characters/EntityCharaConverter.cs` (`SaveModes` and the parts each
  takes, lines 17 to 30 and 115 to 194) and `Interface/Components/Chara/CharaImportUI.cs` (the part switches, no apply on a pick): the NPC
  library's list, names and import modes. Here the weapons and the kind count in what an entry is told apart by (a battle and an event NPC
  of one name and look both listed), unnamed rows of one look merge,
  both eye colours go with the face (Ktisis's NPC path puts the right one with the body), the event NPC's own equipment columns go over its
  NpcEquip row (Brio's order; Ktisis's is the other way round), and the model id comes with the body. In `InstantPose/Game/NpcCatalog.cs`,
  `InstantPose/Game/NpcSheets.cs` and `InstantPose/Windows/AppearancePanel.Npc.cs`.
- `Data/Files/CharaFile.cs` (lines 29 to 77: the nullable fields, left out when null, the header, the weapon dyes as numbers) and
  `Editor/Characters/EntityCharaConverter.cs` (`SaveModes`, lines 17 to 30, and the `.chara` apply, lines 115 to 214: the customize bytes
  and gear each mode takes) with `Interface/Components/Chara/CharaImportUI.cs` (the import modes, remembered): the `.chara` reader's field
  variants and the import modes. Here a file without glasses leaves the actor's glasses as they are (Ktisis's apply takes them off), the
  transparency and the model id go with the body, the shader colours go with the part they colour, and a spawn can be made from a file. In
  `InstantPose/Game/CharaFile.cs`, `InstantPose/Windows/CharaFileActions.cs` and `InstantPose/Windows/AppearancePanel.Chara.cs`.
- `Interface/Components/Chara/PluginDataEditorTab.cs` (lines 67 to 225: the Customize+, Penumbra and Glamourer pickers on one tab, the
  redraw after a collection change, the design list filtered by name) and `Interop/Ipc/*` (the Glamourer, Penumbra and Customize+ calls):
  the Appearance tab's plugin panels. Here the changes are recorded and put back as the Brio entry above says, Penumbra is changed only on
  Instant Pose's spawns, and no lock key is used. In `InstantPose/Game/ActorLinks.cs` and `InstantPose/Windows/AppearancePanel.Plugins.cs`.
- `Data/Mcdf/McdfReader.cs`, `McdfData.cs` and `McdfManager.cs` (the reader's shape: the header read, then the files extracted in order to a
  temporary folder; the temporary collection assigned, the temporary mods and the meta string, the Glamourer state, the Customize+ data from
  base64, the redraw; the folder deleted on dispose): the MCDF import, with the changes the Brio entry above lists. In
  `InstantPose/Game/McdfFile.cs`, `InstantPose/Game/ActorSpawns.Mcdf.cs` and `InstantPose/Windows/McdfFileActions.cs`.
- `Scene/Entities/Utility/FolderEntity.cs` (lines 19 to 50: a folder dissolved, its children handed on, or deleted with them) and
  `Data/Files/SceneFile.cs` (a scene's folders): the Scene tab's folder delete and the folders kept in scenes (design only). Here a dissolve
  returns the children to the top level, a delete removes only what Instant Pose made, and a scene's folder is a record edited in place
  rather than a struct found and edited as a copy. In `InstantPose/Game/SceneTree.cs` and `InstantPose/Windows/ScenePanel.cs`.
- `Interface/Overlay/Gizmo.cs` (`Manipulate`, lines 104 to 120), `Interface/Overlay/OverlayWindow.cs` (`HandleShiftRaycast`, lines 172 to 185)
  and `Data/Config/Sections/GizmoConfig.cs` (`AllowRaySnap` and `AllowHoldSnap`, lines 48 to 49, on by default): the gizmo snapped while Ctrl
  is held, 5 degree turns and 0.1 moves and scales, a tenth with Shift as well, through ImGuizmo's snap vector; and Shift during a move
  drag putting the gizmo on the world surface under the mouse by Dalamud's `IGameGui.ScreenToWorld`. Here the keys come from Instant Pose's
  shortcut keys rather than ImGui's alone, a gizmo that moves and turns gets the move's steps, a bone's hit is taken into the actor's model
  space and its dot offset taken off before the drag's own step (so IK reaches for it), and a light drops only on a frame whose change is a
  move alone. In `InstantPose/Camera/GizmoSnap.cs`, `InstantPose/Camera/PoseGizmo.cs` (`ToModel`), `InstantPose/Windows/PosingOverlay.cs`,
  `InstantPose/Windows/PosingOverlay.Lights.cs`, `InstantPose/Configuration.cs` and `InstantPose/Windows/PosingWindow.cs`.
- `Interface/Windows/TrayIcon.cs` and `Interface/Windows/ToolbarWindow.cs` (`OnClose`, lines 229 to 230, `OpenTrayOnWorkspaceClose`), the
  behaviour only (none of its art): a small undecorated window without a background in GPose while the main window is closed, which a click
  opens again and a drag moves. Here the button is a FontAwesome glyph, a drag is told from a click by distance rather than by a
  quarter-second hold, the spot is saved when let go, and there is no right-click menu. In `InstantPose/Windows/ReopenButton.cs`,
  `InstantPose/Windows/ReopenRule.cs`, `InstantPose/Configuration.cs` and `InstantPose/Windows/PosingWindow.cs`.
- `Interface/Editor/Popup/SceneMCDFModal.cs` (design only: a scene actor's MCDF that isn't found, with Pick File and Ignore). Here every
  spawn's MCDF is listed with its status in the load options before the load rather than in a modal during it, a picked file is read
  whatever its name and size (a differing size is noted), and a choice can be taken back. In `InstantPose/Game/SceneLoader.cs` and
  `InstantPose/Windows/SceneLoadPanel.cs`.
- `Editor/Expressions/Handlers/ExpressionController.cs` (`Load`, lines 41 to 57, `ResetBlendWeights`, lines 70 to 89, and `ApplyBlend`, lines
  120 to 178), `Editor/Expressions/State/ExpressionState.cs`, `Editor/Posing/PosingManager.cs` (the weights reset with a face import, lines
  219 to 221 and 281 to 285), `Interface/Editor/Properties/ActorPropertyList.cs` (`DrawExpressionsTab`, lines 127 to 252) and
  `Data/Library/Expressions/*.json`: face expression sliders, each a set of face bone targets blended in by its weight, a move lerped from 0, a
  turn slerped from none and a scale lerped from 1, the last weight's delta taken off and the new one put on each bone in its parent's frame
  with the bones below following, one list per race and sex and Blink's bones per face (the first face's for a face the data doesn't list),
  laid out by priority with a pair's left and right on one row, Link and a reset. The 18 JSON files (820 KB) are converted, every number
  kept bit for bit, to one compact file, `InstantPose/Resources/Data/Expressions.bin` (77.5 KB), read by Instant Pose's own reader, which
  refuses a damaged file whole. Here the blend is baked into the bone edits as one gesture per drag and one undo step holding the weights
  (Ktisis keeps each bone's last delta; here it is worked out from the weight the step holds), so an undo moves the sliders back and a gizmo edit made since on the same bones stays; locked
  bones are skipped, weights are clamped to 0 to 1 and kept per actor with the face they were made on, scenes keep them, and a face import,
  a full import, the face reset, reset all and reset to reference on the face set them to 0 in their own step. In
  `InstantPose/Posing/ExpressionData.cs`, `InstantPose/Posing/ExpressionBlend.cs`, `InstantPose/Posing/ExpressionWeights.cs`,
  `InstantPose/Posing/PoseGestures.cs`, `InstantPose/Posing/PoseHistory.cs`, `InstantPose/Windows/PoseEditor.cs`,
  `InstantPose/Windows/ExpressionPanel.cs` and `InstantPose/Testing/BridgeTools.Expression.cs`.

# Instant Edit

Instant Edit is by the same author, GPL-3.0; these files are copied from revision `f0de8cf7`. Paths are relative to
its `Dalamud-Plugin/` folder.

- `Ui/Pose/GameCamera.cs` and `Ui/Pose/PoseGizmo.cs`, in `InstantPose/Camera/`; the camera's view rotation from
  `Ui/Timeline/BoneEditor.cs`, in `InstantPose/Camera/GameCamera.cs`.
- `Ui/Pose/RotationBall.cs`, in `InstantPose/Windows/RotationBall.cs` and `InstantPose/Camera/BallTurns.cs`.
- `Ui/Pose/BoneOverlayModes.cs` (without the onion skins), in `InstantPose/Windows/BoneOverlayModes.cs`.
- `Ui/Timeline/ShortcutKeys.cs` (with `Pressed(KeyBinding)`, the exact-modifier match, and `ClaimOnly`, as `Withhold`), in `InstantPose/Windows/ShortcutKeys.cs` and
  `InstantPose/Windows/Hotkeys.cs`; `Configuration.cs` (`KeyBinding`, a key with Ctrl, Shift and Alt), in `InstantPose/Windows/Hotkeys.cs`
  (`HotkeyBinding`).
- `Ui/BonesOverlay.cs`, with the dots, their lines and the gizmo after `Ui/Timeline/TimelineWorkspace.Overlay.cs`, in
  `InstantPose/Windows/PosingOverlay.cs`.
- The Bones window's layout (`Ui/BonesWindow.cs`, `Ui/Timeline/BonesPanel.cs`, `Ui/Timeline/BoneEditor.cs`) and the click
  rules of `Ui/Timeline/BonePosing.cs` (`ClickBone`, `IsBelow`), in `InstantPose/Windows/PosingWindow.cs` and
  `InstantPose/Posing/BoneTree.cs`.
- The live pose read in `Services/Animations/Preview/ActorPose.cs`, in `InstantPose/Posing/SkeletonReader.cs`.
- The XIV Bridge tool registration in `Services/Testing/BridgeTools.cs`, in `InstantPose/Testing/BridgeTools.cs`.
- `Models/AnimationEdit.cs` (`SkeletonDescription`, `SkeletonBone`, `BoneTransform`, without the fingerprint, float
  slots and partitions), `Services/Animations/Motion/MotionSymmetry.cs` (`RestModel`) and the reference pose read of
  `Services/Animations/AnimationSkeleton.cs` (`Describe`), in `InstantPose/Posing/SkeletonDescription.cs` and
  `InstantPose/Posing/SkeletonReader.cs`.
- `Services/Animations/Motion/MotionClip.cs` (`MotionTransform`), in `InstantPose/Posing/MotionTransform.cs`.
- `Services/Animations/Motion/MotionEvaluator.cs` (`Index`, `Lerp`, `Slerp`, `Align`, `Pow`, `ModelSpace`,
  `LocalSpace`, `Compose`, `Relative`, `Missing`, `Divide`), in `InstantPose/Posing/MotionMath.cs`, and the turn noise
  threshold of `Ui/Pose/PoseEdits.cs` (`KeyTurns`), in `InstantPose/Posing/OffsetConverter.cs`.
- `Services/Animations/AnimationPresentation.cs` (the bone labels and `BoneName`), in `InstantPose/Posing/BoneNames.cs`.
- `Ui/Pose/PoseSelection.cs` (with a version counter for the bone list's cache), in `InstantPose/Posing/PoseSelection.cs`.
- The IK solvers in `Services/Animations/Motion/`: `PinSolver.cs` (without `Pin` and `PinSpace`), `PinChains.cs` (with
  `PinSpec` in place of `MotionPin`, without the pin layer's checks), `TurnSolver.cs` (without `TurnStart`),
  `JointLimits.cs`, `LimbSwing.cs`, `HipSolver.cs` and `HeadSolver.cs`, in `InstantPose/Posing/`, and
  `AnimationPoseRules.cs` (`SmoothStep`), in `InstantPose/Posing/MotionMath.cs`.
- `Ui/Timeline/DragHolds.cs`, in `InstantPose/Posing/DragHolds.cs`.
- When a drag uses IK, from `Ui/Pose/GizmoChoice.cs` and `Ui/TimelineWindowViews.cs` (`DragGizmo`, `Gizmo`, `HeadDrag`),
  and `Ui/Pose/PoseEdits.cs` (`Limb`, `Turned`, `HelperTurn`), in `InstantPose/Posing/PoseIk.cs`.
- The IK drag's solves from `Ui/Pose/PoseEdits.cs` (`Reach`, `ReachSliding`, `DragHips`, `DragHead`, `TurnIk`) and its
  flow from `Ui/Timeline/TimelineWorkspace.Overlay.cs` (`DrawGizmo`, `EndGizmo`), in `InstantPose/Posing/IkDrag.cs`,
  `InstantPose/Windows/PoseEditor.cs` and `InstantPose/Windows/PosingOverlay.cs`.
- The IK row, the Hold boxes and the Bend slider of `Ui/Timeline/BoneEditor.cs` (`DrawGizmoChoice`, `DrawHolds`), in
  `InstantPose/Windows/PosingWindow.cs`.
- The face camera check of `Services/Animations/Preview/AnimationPlayback.cs` (`FaceCameraTurnsHead`), in
  `InstantPose/Game/GPoseService.cs`.
- `Ui/Pose/PoseMap.cs` (the bone map's pictures, positions, layout, the face picture per race, the Viera ears from the
  skeleton and the Select menu's groups; without the breast variant and the used-bone filter), in `InstantPose/Windows/PoseMap.cs`,
  with the map's drawing (`DrawBoneMap`), its Map and All bones pages and the Select menu's groups (`DrawGroupMenu`) of
  `Ui/Timeline/BonesPanel.cs`, in `InstantPose/Windows/PosingWindow.cs`. `Resources/Pose/PoseGroin.png` and the groin's
  positions are Instant Edit's own; the picture ships unmodified in `InstantPose/Resources/Pose`.
- `Services/Animations/Motion/MotionMirror.cs`, in `InstantPose/Posing/MotionMirror.cs`, and `Ui/Pose/PoseEdits.cs` (`MirrorOffset`, `Body`),
  in `InstantPose/Posing/PoseMirror.cs`, with the whole-pose mirror and the mirror modes' twins built on them.
- `Services/Animations/Motion/HandRig.cs` and `HandShapes.cs` (without the saved shapes), with `MotionSide` from
  `Services/Animations/Motion/MotionLayer.cs`, in `InstantPose/Posing/HandRig.cs` and `InstantPose/Posing/HandShapes.cs`; the hand menu
  after `Ui/Timeline/HandShapePanel.cs` (hand, shape, Curl, Spread), in `InstantPose/Windows/PosingWindow.cs`.
- `Services/Animations/Motion/PoseFiles.cs` (reading, `NameProblem`, `PathFor` and the atomic `Save`), in `InstantPose/Posing/PoseFiles.cs`,
  extended with Brio's fields (above). `Services/Animations/Motion/PoseImport.cs` (`PoseImports.FromModel` with `FaceWithHips`,
  `Positional`, `Away`, `Measures`; without `FromLocal`), with `MotionFixes.Twist` and `MotionHold.Body` inlined, and the
  positions rule and hint of `Ui/Timeline/PoseKeyOptions.cs` (positions off for a pose from other proportions), in
  `InstantPose/Posing/PoseImport.cs` and `InstantPose/Posing/ImportChoice.cs`. The file dialog's use (last folder, a read on a task
  with cancel) after `Ui/Timeline/PoseBrowser.cs`, in `InstantPose/Windows/ImportPreview.cs` and `InstantPose/Windows/PosingWindow.cs`.
- `Services/Animations/Preview/LivePoseLayer.cs` (`ReadFile`, and the reading of its stacks in `Offsets`) with the records of
  `Models/AnimationEdit.cs` (`PoseComponents`, `PoseBoneId`, `PoseStack`, `PoseBone`) and the scale limits and the offset rule of
  `Services/Animations/Motion/MotionEvaluator.cs` (`OffsetBone`), in `InstantPose/Posing/LivePoses.cs`; the LivePose cases of
  `Tests/AnimationRegression/TimelineToolsFixture.cs` (lines 50 to 125), in `InstantPose.Tests/SourceScenarios.cs`.
- `Services/Animations/Motion/PoseLibrary.cs` (with the scan's write time and a search that keeps only some poses or finds them by
  their tags), in `InstantPose/Posing/PoseLibrary.cs`; `Ui/Timeline/PoseThumbnails.cs`, in `InstantPose/Windows/PoseThumbnails.cs`;
  `Services/RecycleBin.cs`, in `InstantPose/Posing/RecycleBin.cs`; the pose browser of `Ui/Timeline/PoseBrowser.cs` and
  `Ui/PoseBrowserWindow.cs` (the path bar, the tile grid, the footer, the order and the size, the folders added and taken off, the search,
  Save pose here with its Replace it?, the Recycle Bin; without its timeline half), in `InstantPose/Windows/PoseBrowserWindow.cs`; and
  the library cases of `Tests/AnimationRegression/PoseFileFixture.cs` (lines 249 to 320), in `InstantPose.Tests/LibraryScenarios.cs`.

From Instant Edit revision `99b5344a`: `Services/Actors/ActorSpawner.cs` (the spawn, the address checks, the draw, the draw offset clear
and the delete), in `InstantPose/Game/ActorSpawner.cs`; `Services/Actors/PartnerService.cs` (the frame step with its two-frame
collection wait and the heels clear the step after Ready, the parent check, and the undo: the assignment put back, then the delete) and
`Services/Actors/PartnerCollections.cs` (the Penumbra calls and what their answers mean), in `InstantPose/Game/ActorSpawns.cs` and
`InstantPose/Game/PenumbraCollections.cs`; the owned assignments of `Services/Actors/PartnerPresetStore.cs` (`OwnsAssignment`), kept in
their own file with the collection set and the one before it, in `InstantPose/Game/SpawnAssignments.cs`; and the fake rig of `Tests/AnimationRegression/PartnerFixture.cs`, in
`InstantPose.Tests/ActorScenarios.cs`. From the same revision, `Services/Actors/ActorSpawner.cs` (`SetVisible`, `ShowAll` and `MoveToYou`)
with `Services/Actors/PartnerPlacement.cs` (`Grounded`): hiding an actor by its draw object's flag and only the weapons that were shown,
showing them again on unload, and Move to you, on any tracked actor, in `InstantPose/Game/ActorActions.cs`. From the same revision,
`Services/GlamourerIpc.cs` (the IPC version check, the unlocked apply with flags 6 under a key of the plugin's own, what Glamourer's
answers mean), `Services/CustomizePlusProfiles.cs` (the IPC version check, a profile put on as a temporary one and removed by its id) and
`Services/Actors/PartnerService.cs` (`ApplyLinks`: the look, then the profile, once the actor is drawn, each recorded as it applies; and
the undo in reverse, profile, look, collection, then the delete), in `InstantPose/Game/GlamourerStates.cs`,
`InstantPose/Game/CustomizePlusProfiles.cs` and `InstantPose/Game/ActorSpawns.cs`. From the same revision,
`Services/Animations/Motion/MotionLook.cs` (`MotionLooks.Turn`, `Axes` and `Side`: the head's forward and up from the rest pose, the
smallest turn of that forward toward a spot, shared over the neck and head bottom first with the last closing the angle, a spot straight
behind turned toward the side the head faces, and the ease into a limit), in `InstantPose/Posing/GazeSolver.cs`, which the gaze runs each
frame through the writer (`InstantPose/Posing/PoseWriter.Gaze.cs`). From the same revision, `Ui/Timeline/FreeCamera.cs` (`TurnOn` and
`Detour`): the camera's update hooked at the active camera's `CameraBase` virtual table slot 3 with no signature, its detour telling the
active camera from the others sharing the table, and the game camera's fields kept from the start and put back on the camera still there,
in `InstantPose/Game/CameraHooks.cs` and `InstantPose/Game/CameraBaseline.cs`. From the same revision, `Ui/Timeline/FreeCamera.cs`
(`Detour`, lines 317 to 352): the pitch limits (`DirVMin`, `DirVMax`) written before the game's camera update and the scene camera moved
after it, only for the active camera the hook was made for, in `InstantPose/Game/CameraHooks.cs`. From the same revision, the free camera:
`Ui/Timeline/FreeCamera.cs` (`TurnOn`, `Off`, `Detour`, `Tick`, `Input`, `Take` and `GameInFront`: the pose taken from the view matrix's eye
and the scene's look, the game's own view put back before each update and its turn followed after it, the zoom held clear of first
person, the pitch limits that reach the free camera's with it, position, look-at and up written into the scene camera, the keys read from
the desktop only with the game window in front and nothing typing, taken from the game while held, Ctrl and Alt left to the game, Escape
held from the game until let go) and `Ui/Timeline/FreeCameraMotion.cs` (the step in metres a second by the frame's time, the turn, the
game's pitch limits, Shift faster), in `InstantPose/Game/FreeCamera.cs` and `InstantPose/Windows/FreeCameraKeys.cs`; here without its
input hooks (the keys go through Instant Pose's own), with Brio's model on top (above).

From Instant Edit revision `a8efa893`, the partner presets: `Services/Actors/PartnerPreset.cs` (`PartnerLink`, `PartnerPreset` and
`PartnerNames`, with the names kept for new actors and clones added) and `Services/Actors/PartnerPresetStore.cs` (the presets, their read
with the .bak of a file that didn't read whole; without the owned assignments, which `SpawnAssignments` keeps, with Instant Pose's atomic
writer and an unsaved copy for the Bridge tool), in `InstantPose/Game/PartnerPresets.cs`; `Services/Actors/PartnerService.cs` (`Spawn`: the
name checks, the parent check that refuses a spawn Penumbra treats as you, the preset's collection; `ApplyLinks`: the design, then the
profile, once drawn), in `InstantPose/Game/ActorSpawns.cs`; `Services/GlamourerIpc.cs` (`GetDesignList.V2`, `ApplyDesign` without the
Lock flag, a design not found), `Services/CustomizePlusProfiles.cs` (`GetList`, a profile read by its id to put on as a temporary one) and
`Services/Actors/PartnerCollections.cs` (`List`, Penumbra's collections), in `InstantPose/Game/GlamourerStates.cs`,
`InstantPose/Game/CustomizePlusProfiles.cs` and `InstantPose/Game/PenumbraCollections.cs`; the + popup's presets, editor and pickers of
`Ui/Timeline/ActorList.cs` (`DrawSpawnPopup`, `Edit`, `Picker`, `Link`, `ReadLists`), in `InstantPose/Windows/PresetPanel.cs`; and
`Tests/AnimationRegression/PartnerFixture.cs` (the name, problem and store cases and the spawn and despawn sequences, without the
recording and placement ones), in `InstantPose.Tests/PresetScenarios.cs`.

From Instant Edit revision `c8498f2c`, the save states' frame: `Services/Actors/PartnerPlacement.cs` (`ToLocal`, `ToWorld`, `Turn` and
`Grounded`: a spot and yaw kept relative to your GPose character, in your frame, without the draw offset's height), in
`InstantPose/Game/ScenePlacement.cs`, with the scene's frame built on it for actors, props, lights and cameras.

From Instant Edit revision `be4b911c`, the moved-bone thresholds of `Services/Animations/AnimationBones.cs` (`MovedDegrees`, `MovedDistance`
and `MovedScale`, line 22: 0.5 degrees, 0.5 mm and 0.5 % scale), here measured on a bone's edit rather than on a clip's distance from rest,
for the Only moved bones box, in `InstantPose/Posing/BoneMoved.cs`. From the same revision, `Services/Animations/Motion/NaturalJoints.cs`
(`IsHand` with its wrist and finger prefixes, the one-bone `Clamp` with no margin and its 0.001-degree threshold): every joint past its range
brought to the range's edge, here as a one-shot clamp on a still pose with Instant Pose's copied `JointLimits` table, without the tighter
neck, head and clavicle ranges, the spin and stretch handling and the hand and foot holds, in `InstantPose/Posing/NaturalPose.cs`.

From Instant Edit revision `6279d08a`, the Animation window: `Services/Animations/Preview/AnimationPlayback.cs` (`StartBody`, `Apply`,
`StopSession`, `ClearOverlay`, `Release`, `Resume`, `BodyDrawn`, `Problem`: AnimLock, the base override and its upper body or additive
slot, the slot speeds, the stop that puts the actor's speeds, base and mode back and plays its base again, and the redraw's release and
checked replay; without the seek, the sounds, the held draw offsets, the face and expression rows and the timeline fingerprints) and
`Services/Animations/Preview/AnimationPreviewStore.cs` (`ClampSpeed`, `SlotOf`, `BodyPlayProblem`, `Redraw`), in
`InstantPose/Game/AnimationPlayer.cs` and `InstantPose/Game/AnimationRules.cs`; the skeleton check of `Services/Animations/AnimationEditService.cs`
(`PlayProblemNow`, `FitsNow`, `SkeletonTooSmall`) with `Services/Animations/AnimationRuntime.cs` (`PartialSize`, `RaceCode`),
`Services/Animations/AnimationResources.cs` (`ReadResolvedNow`), `Services/Animations/AnimationSkeleton.cs` (`TracksFit`, `FitsSize`,
`PapFitsSize`, without the fingerprint), `Services/Animations/AnimationNative.cs` (`Document`, `ValidateArray`),
`Services/Animations/AnimationPap.cs` (the envelope's checks), `Services/Animations/AnimationDependencies.cs` (`SafeGamePath`),
`Services/Animations/AnimationCatalog.cs` (the movement rows, `PapKeys`, the body paths of `CandidatePapPaths`, `IsExpressionKey`) and
`Services/PenumbraMods/AnimationModService.cs` (`ResolveAnimationPathOnFramework`), in `InstantPose/Game/AnimationFit.cs`,
`InstantPose/Game/AnimationRules.cs` and `InstantPose/Game/PenumbraCollections.cs`; `Services/Animations/PapLoadTable.cs` (the read and
`Resolve`), in `InstantPose/Game/PapLoadTable.cs`; `Services/Animations/AnimationLibrary.cs` (without the expressions and the read of each
start's timeline file), in `InstantPose/Game/AnimationLibrary.cs` and `InstantPose/Game/AnimationLibrary.Sheets.cs`; the list of
`Ui/Timeline/AnimationPicker.cs`, in `InstantPose/Windows/AnimationControls.cs`; `Services/SlappyIpc.cs` and `Ui/Timeline/SlappyPairs.cs`
(without the You actor), in `InstantPose/Game/SlappyIpc.cs`, `InstantPose/Game/SlappyPairs.cs` and `InstantPose/Windows/SlappyWindow.cs`;
and the cases of `Tests/AnimationRegression/AnimationPreviewFixture.cs`, `SkeletonRepairFixture.cs`, `AnimationMatchingFixture.cs`,
`PapLoadTableFixture.cs`, `TimelineToolsFixture.cs` (`Library`) and `Tests/ExportContextRegression/UiViewModelScenarios.cs`
(`RunSlappyPairs`), in `InstantPose.Tests/AnimationScenarios.cs` and `InstantPose.Tests/SlappyScenarios.cs`. As Instant Edit's playback does,
the Animation window's calls follow [Brio](https://github.com/Etheirys/Brio) by Etheirys and contributors (GPL-3.0), revision `700705a`:
`Brio/Capabilities/Actor/ActionTimelineCapability.cs` (`ApplyBaseOverride`, `ResetBaseOverride`, `SetSlotSpeedOverride`, `BlendTimeline`).

From Instant Edit revision `2711664e` (its look picker as of `5026c90e`), the body surface for hand contact:
`Services/Previews/ModelMeshReader.cs` (LOD 0 of a V6 model: the header's data offsets, the vertex declarations, positions, normals, the skin
weights through each mesh's bone table with eight in a UShort4 element, the submeshes' attribute masks, the bone names and tables and the
shapes; without the UVs and material names), in `InstantPose/Posing/Contact/MdlReader.cs`; `Services/Skeletons/RacialDeformer.cs` (the pbd
reader and the ancestor chain, without the common-ancestor route and the blend), in `InstantPose/Posing/Contact/RacialDeformer.cs`;
`Services/Materials/Looks/PickMath.cs` (`Ray`, `Hit`, `Skin`, `Bind`, `Joint`, `Matrix`), in `InstantPose/Posing/Contact/SkinMath.cs` and
`InstantPose/Posing/Contact/SurfaceBuilder.cs`; `Services/Materials/Looks/LookTrace.cs` (`Joints`, `Bones`, `Swaps`, `ModelGamePath`,
`SlotName`) and `Services/Materials/Looks/LookPicker.cs` (the per-model copy
on the framework thread, the pbd through the actor's collection and the mod file's race from Penumbra's resource list), in
`InstantPose/Posing/Contact/ContactModel.cs`, `InstantPose/Posing/Contact/SurfaceBuilder.cs`, `InstantPose/Posing/Contact/ModelPaths.cs` and
`InstantPose/Game/BodySurfaces.cs`; `Services/ModelVisibility.cs` (hidden gear: the render model's bit 0 at 0x28), in
`InstantPose/Game/BodySurfaces.cs`; and the model file name pattern of `Services/Skeletons/ModelSkeleton.cs` (`ModelSkeletonPaths.Parse`), in
`InstantPose/Posing/Contact/ModelPaths.cs`. The surface's grid, outer layer and query rules follow the ideas of
[Posegraph](https://github.com/extrant/Posegraph)'s `Surface.cs` (a cell three times the median edge, the 8 cm cover ray, hair never
covering, placeholder meshes over an 8 cm median edge); no Posegraph code was copied.

As Instant Edit's notices say for its motion editor, the gizmo on the posed character adapts
[Brio](https://github.com/Etheirys/Brio) by Etheirys and contributors (GPL-3.0), revision
`73e30cb11be94bb3ca72d062c8305a990f58756b`: `UI/Windows/Specialized/PosingOverlayWindow.cs` (the dots and the gizmo)
with the camera's projection from `Game/Camera/CameraExtensions.cs`, and the rotation ball from
`UI/Controls/Stateless/ImBrio.Gizmo.cs` (`DrawRotation`). `GameCamera`, `PoseGizmo` and `PosingOverlay` carry the
overlay and the projection, `RotationBall` and `BallTurns` the ball. The body part
names in `BoneNames` come from that Brio revision's `Resources/Embedded/Language/en.json`, as they do in Instant Edit.

The bone map (`PoseMap`, `PosingWindow`) carries Instant Edit's Brio credits too. Brio revision
`73e30cb11be94bb3ca72d062c8305a990f58756b`: its posing artwork (`Brio/Resources/Embedded/Images/PoseBody.png`, `PoseArmor.png`,
`PoseHand.png`, `PoseToes.png` and `PoseTail.png`), which ships unmodified in `InstantPose/Resources/Pose`; the bone positions on
those pictures from `Resources/Embedded/Data/GraphicalBonePosePositions.json`; the mirrored layout from
`UI/Windows/Specialized/PosingGraphicalWindow.cs`; and the Select menu's bone groups from `Resources/Embedded/Data/BoneCategories.json`.
Brio revision `fd01093cae9f7145025d854c1bdd51a68c4d9f0f`: the head pictures (`Brio/Resources/Embedded/Images/PoseHeadWithEars.png`,
`PoseHeadMiqote.png`, `PoseHeadHroth.png` and `PoseHeadVieraFloppy.png`), unmodified in `InstantPose/Resources/Pose`, and their bone
positions (`human_head`, `miqote_head`, `hrothgar_head`, `viera_head_base` and the Viera ear variants) from that revision's
`GraphicalBonePosePositions.json`.

From Instant Edit revision `fc02c6c6`, `Services/Animations/Motion/PinPlanting.cs` (`Sole`, a foot's sole from the rest pose, and `OnFloor`'s rule
that levels a foot tipped up to 30°), in `InstantPose/Posing/GroundSolver.cs`.

# Slappy & Grabby

[Slappy & Grabby](https://github.com/CandyAppleUwU/SlappyGrabby) is by CandyAppleUwU and contributors (GPL-3.0). From revision
`7d3eb72541a24cda9dbab5c8ab9f9c0b12732769`, the ray under Feet to ground and the named expressions:

- `source/LeadWalk.cs`: `FloorUnder`, the ray down onto the game's collision, in `InstantPose/Game/FloorRay.cs`.
- `source/IdleFacePoses.cs`: the 33 expressions of the game captured on a Miqo'te, each face bone's move, turn and size from its rest pose.
  `scripts/make_named_faces.py` writes them to `InstantPose/Resources/Data/NamedFaces.json`, and 24 stills mixed from them after the recipes of
  `source/IdleExpressions.cs` and `source/ExpressionStyles.cs` (`MixFace`, `Split`). Changes: where a recipe leans on a face of the plugin's
  other styles, the nearest captured face takes its place in those 24 mixes; no recipe that moves; the size a bone takes from its
  parent worked into its own, as Instant Pose sizes each bone alone. One capture is in `InstantPose.Tests/Fixtures/taunt-capture.json` as it was.
- `source/Faces.cs`: the bones left alone, the two regions of a combined expression, the alternate Hrothgar rig's bone names and the strength
  past 100 %, in `InstantPose/Posing/NamedFaces.cs` and `InstantPose/Posing/WornFace.cs`. Changes: rewritten for bone edits, put on what the
  animation shows rather than on the rest pose; no gestures, blinks, talking or tongue.

The same generator uses Slappy & Grabby revision `ad3be748389618bf8af210687e418a051eacd4fe` (GPL-3.0) for eight additional styles.
It converts the captures in `source/FacePoses.cs` and the base and accent recipes in `source/ExpressionPreviews.cs` to still poses.
Instant Pose blends them manually, keeps the two intentional eye rolls and includes the captured tongue for Ahegao. Tongue tilt
uses the joint weights and axes from `source/FaceBones.cs` and `source/FaceWork.cs`.

# VFXEditor

The Animation window's skeleton check (`InstantPose/Game/AnimationFit.cs`, `HavokDocument`, and `InstantPose/Game/AnimationRules.cs`,
`PapHavok`) loads a PAP's Havok data and checks its envelope as Instant Edit does, whose code adapts
[VFXEditor](https://github.com/0ceal0t/Dalamud-VFXEditor) by 0ceal0t and contributors (GPL-3.0): `Formats/PapFormat` (the PAP envelope) and
`Interop/Havok` (the load through the game's Havok), as checked out in the
[link-0402 fork](https://github.com/link-0402/Dalamud-VFXEditor), revision `cebfba38a0b09ef5318f1a86e90c6d96d41a2717`.

# WindowResize+

Window size (`InstantPose/Resize/`, `InstantPose/Windows/WindowSizeWindow.cs` and the ReShade add-on in `ReShadeAddon/`) is
WindowResize+, the same author's retired plugin, merged into Instant Pose. WindowResize+ continued
[XIVWindowResizer](https://github.com/AlexCSDev/XIVWindowResizer) by AlexCSDev, and its resizing follows the approach of
[XIVR](https://github.com/ProjectMimer/xivr) by ProjectMimer. Neither repository states a licence.

The ReShade add-on uses ReShade 6.8.0's add-on SDK headers and mirrors the data layout of ReShade's Generic Depth add-on
(BSD-3-Clause, Patrick Mours), and uses Dear ImGui's headers (MIT). Details are in
[ReShadeAddon/THIRD-PARTY-NOTICES.md](ReShadeAddon/THIRD-PARTY-NOTICES.md); both licences ship next to the add-on in
`Resources/ReShade` (`ReShade-LICENSE.md`, `ImGui-LICENSE.txt`).

# InstantHMR

Pose from image (`InstantPose/ImagePose/ImagePoseMath.cs`) ports the preprocessing of
[InstantHMR](https://github.com/Naturalpad-studio/InstantHMR) v1.0 by Naturalpad-studio (Apache-2.0), `instanthmr/inference.py` (`_crop`,
`_normalise`: the crop square, the warp to 288 x 288, the normalisation and the camera condition), revision
`6b187eada5cf1deac6a2eaa1a85edcad7bfba660`; changes: rewritten in C#, the bilinear warp done by hand instead of OpenCV's, a turn of the
picture folded into the same warp. The model
weights (InstantHMR's network and the MHR body graph) are not shipped with Instant Pose.

The model files are downloaded only on the user's request, after a consent that shows their licence (`InstantPose/ImagePose/ImagePoseModels.cs`,
`InstantPose/Windows/ImagePoseUi.cs`), from [huggingface.co/momolesang/InstantHMR](https://huggingface.co/momolesang/InstantHMR) at revision
`fcde80ffe1181c946ef99251484c80083e8faede`: `instanthmr-medium.onnx` and `mhr-body.onnx`, pinned by size and SHA-256, with the repository's
`LICENSE` kept beside them. They are under the SAM License, and the model card states "the nano, tiny, small and medium weights are for
non-commercial use only". The user may instead point Instant Pose at a folder that already has them; the same check applies.

# Lumia Studio

[Lumia Studio](https://github.com/Avalandor/Lumia-Studio) by Avalandor (GPL-3.0), revision `70cf4ea5d92c00913d845cca79631a0287d20eaa`.

- `LumiaStudio/Optics/StackedDofController.cs`: real depth of field by averaging frames, the camera shifted over a lens opening after the game's
  own matrix load, both projections sheared so the focus distance stays still, and a shift that stops when its tick does, in
  `InstantPose/Game/StillOptics.cs` and `InstantPose/Game/StillGame.cs`. Changes: only the render camera is written, never the scene camera; the
  matrices are put back at the end; the lens points come from the depth of field effect's own shape.

# Packages

Instant Pose references these NuGet packages and ships their binaries unmodified. Licences as each package declares it (read from the
packages, 2026-12-05).

- [LuminaSupplemental.Excel](https://github.com/Critical-Impact/LuminaSupplemental) 7.0.1 by Critical-Impact, GPL-3.0 (the package's
  `LICENSE`, the GNU GPL version 3 text). Its BNpcLink list names the NPC library's battle NPCs (`InstantPose/Game/NpcSheets.cs`).
- Its dependencies:
  - [CSVFile](https://github.com/tspence/csharp-csv-reader) 3.2.1 by Ted Spence, Apache-2.0 (the package's `docs/LICENSE`).
  - [CsvHelper](https://joshclose.github.io/CsvHelper/) 30.0.1 by Josh Close, "MS-PL OR Apache-2.0" (the package's licence expression);
    used under Apache-2.0.
  - [Sylvan.Data.Csv](https://github.com/MarkPflug/Sylvan) 1.4.3 by Mark Pflug, MIT (the package's `license.txt`, "Copyright (c) 2025
    Mark Pflug").
- [K4os.Compression.LZ4.Legacy](https://github.com/MiloszKrajewski/K4os.Compression.LZ4) 1.3.8 by Milosz Krajewski, MIT. It decompresses MCDF
  files (`InstantPose/Game/McdfFile.cs`). Its one dependency is
  [K4os.Compression.LZ4](https://github.com/MiloszKrajewski/K4os.Compression.LZ4) 1.3.8, same author, MIT, which itself has no dependency
  for .NET 6 and later (its nuspec).
  Neither package carries a licence file or a licence expression, only a `licenseUrl` to the repository's `LICENSE` (master branch), which
  reads, as fetched 2026-12-05:

  ```text
  MIT License

  Copyright (c) 2017 Milosz Krajewski

  Permission is hereby granted, free of charge, to any person obtaining a copy
  of this software and associated documentation files (the "Software"), to deal
  in the Software without restriction, including without limitation the rights
  to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
  copies of the Software, and to permit persons to whom the Software is
  furnished to do so, subject to the following conditions:

  The above copyright notice and this permission notice shall be included in all
  copies or substantial portions of the Software.

  THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
  IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
  FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
  AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
  LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
  OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
  SOFTWARE.
  ```
- [Microsoft.ML.OnnxRuntime](https://github.com/Microsoft/onnxruntime) 1.32.0 by Microsoft, MIT (the package's `LICENSE`, "Copyright (c)
  Microsoft Corporation"), read 2026-12-14. Pose from image runs its graphs with it (`InstantPose/ImagePose/ImagePoseRuntime.cs`); of its
  native libraries only the win-x64 `onnxruntime.dll` and `onnxruntime_providers_shared.dll` ship. Its licence and its own third-party
  notices (the package's `LICENSE` and `ThirdPartyNotices.txt`) ship next to them as `OnnxRuntime-LICENSE.txt` and
  `OnnxRuntime-ThirdPartyNotices.txt`. Its dependencies, both by Microsoft, MIT:
  - Microsoft.ML.OnnxRuntime.Managed 1.32.0 (the package's `LICENSE.txt`).
  - System.Numerics.Tensors 9.0.0 (the package's licence expression).
