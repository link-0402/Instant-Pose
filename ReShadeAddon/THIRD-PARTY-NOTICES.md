# Third-party notices

## ReShade 6.8.0

Upstream: https://github.com/crosire/reshade/tree/v6.8.0

Source archive SHA-256: `936d3e9cc0506f16e635266299f43a6b9db49023af1573fae572195506e5b764`.

`third_party/reshade/*.hpp` are the unmodified add-on SDK headers from that archive. `src/depth.cpp` mirrors the per-runtime data layout of the Generic Depth add-on, `examples/09-depth/generic_depth_addon.cpp`, Copyright (C) 2021 Patrick Mours, BSD-3-Clause, so that the add-on can set Generic Depth's manual buffer selection. No other Generic Depth code is used; Generic Depth itself stays in charge of tracking the buffer. The source archive license is included in `third_party/reshade/LICENSE.md` and ships with Instant Pose as `Resources/ReShade/ReShade-LICENSE.md`.

The optional standalone shader-validation tool builds ReShade's FX compiler sources under the same license. These sources are downloaded for development, not included in what Instant Pose ships.

## Dear ImGui

Upstream: https://github.com/ocornut/imgui/tree/3912b3d9a9c1b3f17431aebafd86d2f40ee6e59c

`third_party/imgui/imgui.h` and `imconfig.h` are unmodified headers from ReShade 6.8.0's pinned ImGui submodule (version 1.92.5). Their MIT license is included in `third_party/imgui/LICENSE.txt`, shipped as `Resources/ReShade/ImGui-LICENSE.txt`. Calls are routed through ReShade's ImGui function table; the add-on does not embed a second ImGui runtime.

## Add-on shader

`InstantPose.addonfx` (formerly WindowResize+'s `WindowResizePlus.addonfx`) is a new, independent full-frame fit/mask and depth-rescale shader. VerticalPreviewer and AspectRatioMultiGrid inspired the preview workflow; their source is not copied or bundled.
