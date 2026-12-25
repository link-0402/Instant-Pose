# Instant Pose

A Dalamud plugin for posing actors and building GPose scenes: bone posing with a gizmo, IK and mirroring, actors, camera, lighting, environment and stage tools. Open it with `/ipose`.

To put a hand on a body, select the hand and use **Place on body** under **Reach to**: click a spot in the view, or pick a place such as a shoulder, the waist or a thigh from the list. A place is listed only when it was found on that body.

With **IK** on, dragging a forearm swings the elbow while the hand stays where it is. It stops where the shoulder or wrist would bend unnaturally.

With **Keep out of bodies** on in the IK row, a dragged hand or foot goes where you drag it and the elbow or knee swings around bodies. When you drag the hips, the knees do the same.

## Install

1. In Dalamud, open `/xlsettings`, go to **Experimental**, and add this under **Custom Plugin Repositories**:

   ```text
   https://raw.githubusercontent.com/link-0402/DalamudPlugins/main/repo.json
   ```

2. Save, then install **Instant Pose** from `/xlplugins`.

## Build

```
git submodule update --init
dotnet build InstantPose/InstantPose.csproj -c Debug
dotnet run --project InstantPose.Tests -c Debug
```

The UI uses [LinkUi](https://github.com/link-0402/LinkUi), included as the `LinkUi/` submodule. `LinkUi.dll` ships next to `InstantPose.dll`.

The posing solvers, hand contact and the reading of people's bodies come from [APE](https://github.com/link-0402/AnatomyPhysicsPosingEngine), included as the `Ape/` submodule. `Ape.dll` and `Ape.Game.dll` ship next to `InstantPose.dll`.

## License

GPL-3.0, see `LICENSE`. Third-party code and data: `THIRD-PARTY-NOTICES.md`.
