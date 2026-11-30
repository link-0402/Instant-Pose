# Instant Pose

A Dalamud plugin for posing actors and building GPose scenes. Early scaffold: the plugin loads and opens an empty window (`/ipose`); features come next.

## Build

```
git submodule update --init
dotnet build InstantPose/InstantPose.csproj -c Debug
```

The UI uses [LinkUi](https://github.com/link-0402/LinkUi), included as the `LinkUi/` submodule. `LinkUi.dll` ships next to `InstantPose.dll`.

## License

GPL-3.0, see `LICENSE`.
