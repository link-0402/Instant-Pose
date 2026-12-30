# Instant Pose ReShade add-on

An optional add-on for **FFXIV DirectX 11 with ReShade 6.8.0 or newer (full add-on support)**.

- **Photos and high-quality stills** include the active ReShade preset and effects already applied to the scene when ReShade finishes rendering.
- **Depth:** it pins ReShade's `DEPTH` texture to FFXIV's real scene depth, with no manual buffer selection, across normal play, GPose, resolution changes, DLSS modes and game restarts. Under DLSS it also rescales the depth so it lines up with the image.
- **Preview:** while the game window is larger than the monitor, the monitor shows the whole frame fitted with black bars. For 3440x1440 -> 3840x2160 the preview is 2560x1440 with 440-pixel bars on either side. ReShade screenshots still capture the full-resolution frame without bars.

It works alongside the DLSS 5 Bridge and RenoDX DLSS add-ons. The game keeps rendering at the requested resolution; the preview does not reduce GPU load.

## Install

1. In Instant Pose's setup (`/ipose setup`, its ReShade add-on step) or the Window size window, click **Install add-on**. It copies `InstantPoseReShade.addon64` to the folder ReShade loads add-ons from (the `game` folder, or `[ADDON] AddonPath`) and `InstantPose.addonfx` to `reshade-shaders/Shaders/InstantPose` (or under the first `EffectSearchPaths` entry), and removes WindowResize+'s add-on and shader. Restart the game. Under Program Files the copy may be refused: close the game and copy the two files by hand from the plugin's `Resources/ReShade` folder.
2. Keep **Generic Depth enabled** in ReShade's Add-ons tab. The add-on tells Generic Depth which buffer to use; Generic Depth still tracks and provides it.
3. WindowResize+'s older `WindowResizePlus.Profile`, `WindowResizePlus.DepthSettings` and `WindowResizePlus.Preview` sections in `ReShade.ini` are no longer used and can be deleted.
4. In the Window size window (`/ipose size`), choose a **Depth buffer** mode and turn on **Fit the frame to the monitor**. The setup shows when the installed add-on differs from the one this Instant Pose ships, and updates it.

The plugin window shows the add-on status. ReShade's Add-ons tab has a read-only add-on panel showing the connection, the pinned buffer and the preview state. All settings are in Instant Pose.

## Photos and high-quality stills

With add-on 1.2.0 or later, the camera button and **Take a photo** hotkey save one unshifted frame with active ReShade effects. **Effects → Take still** averages multiple processed frames. Both save a full-resolution 16-bit PNG in the original orientation without the UI.

ReShade capture requires the game's standard 8-bit SDR output (RGBA or BGRA). The game HUD and fitted preview pause during capture. Without a compatible add-on, photos and stills include only Instant Pose effects. To include ReShade, install or update the add-on in `/ipose setup` and restart the game.

The plugin puts the clean scene back before the game's Present call so that Present add-ons and temporal effects receive it on every frame, including settling frames. The companion copies the result at `reshade_finish_effects`, before ReShade's menus. Effects applied after that point, including display-only processing, stay outside the PNG. If the callback is missing, for example while shaders are reloading, the run stops without saving a partial image.

## Depth

FFXIV keeps several depth buffers of the same size and format, and recreates them under new addresses on every resize, so a buffer picked by hand in Generic Depth is lost. Instant Pose reads the game's own render-target fields each frame and the add-on writes the chosen buffer into Generic Depth's manual selection. It reports the buffer as pinned only once Generic Depth has actually selected it; during a resize, while the old buffers are gone, Generic Depth briefly picks on its own.

- **With hair strands** (default) uses the buffer that holds the main depth plus the game's semi-transparent pass, so depth of field keeps fine hair strands sharp. This buffer is an unnamed game field. It is used only while it has the same allocated size and format as the solid depth; otherwise the add-on uses solid depth and the status says "hair-strand buffer not recognised".
- **Solid only** uses the main depth-stencil, the one the game hands to DLSS and the one Generic Depth picks on its own.
- **Off** leaves the choice to Generic Depth. A buffer you select by hand in Generic Depth is never cleared by the add-on.

**Rescaling under DLSS.** DLSS renders the scene into the top-left corner of output-sized depth buffers (for example 2290x959 of 3440x1440 under DLSS Quality), but effects sample the whole texture. Instant Pose sends the game's render size and the buffer's allocated size (not the game's per-texture "actual" size, which under DLSS is the render size too). While a buffer is pinned, an always-on hidden pass stretches that corner over the full frame into its own texture, and `DEPTH` points at that. Depth values, including reversed depth, are kept. The stretch is edge-aware: surfaces are blended bilinearly, so depth gradients and normals reconstructed from them (MXAO, RTGI, SSR, DisplayDepth) stay smooth, while across a depth edge (more than 5% relative difference, or a cleared texel) the nearest texel is kept, so silhouettes get no in-between depths. Plain nearest sampling repeated every third row at DLSS Quality and banded those normals. At scale 1 the pass is an exact copy. Without rescaling every depth effect would be mis-scaled under DLSS.

**ReShade 6.8.0 or newer.** Pinning writes into Generic Depth's internal data in `ffxiv_dx11.exe`. That struct, and the GUID ReShade stores it under, is identical in every release from 6.1.0 (where it appeared) to 6.9.0, compared in the upstream source. The add-on is built against 6.8.0's SDK (add-on API 20), so ReShade refuses to load it before 6.8.0; later releases accept older API versions. Pinning therefore has no upper version bound. If Generic Depth's data is not found under that GUID the add-on never touches it, and the status reads "Depth pin needs Generic Depth enabled". A future release that changed the struct but kept the GUID would need a new mirror in `src/depth.cpp`: compare `generic_depth_data` in `examples/09-depth/generic_depth_addon.cpp` when a new ReShade comes out. Below 6.8.0 the status reads "Depth pin needs ReShade 6.8.0 or newer". If Generic Depth is disabled, the status reads "Depth pin needs Generic Depth enabled".

When Instant Pose unloads or stops responding, the add-on removes its own selection within a second and hands `DEPTH` back to Generic Depth.

## Preview

The preview appears while Instant Pose has scaled the window beyond the monitor and the back buffer has reached the requested size. Other target aspect ratios, including portrait, are fitted automatically. The frame is downscaled with a small box filter, so UI text and edges stay legible.

- **F11** hides or shows the preview while one is on screen. Hiding lasts for the current scaled session: the next resize, or restoring the original size, shows the preview again, and while it is hidden the plugin's status line says so. **F9** rotates it 90 degrees clockwise; the rotated 3840x2160 example is 810x1440. Both keys, and turning them off, are in Instant Pose. If keys collide, resizing wins over hiding, which wins over rotation, and the plugin shows a note.
- Native game UI input (hover, clicks, wheel, drags, including the GPose menu) follows the fitted image. ImGui plugin windows and the ReShade overlay keep their normal input and take priority. Clicks in the bars do nothing; a drag started inside the preview can end outside it. The Windows cursor is never moved, and camera input outside the native UI is not rescaled. Both of the game's UI input passes (input handling and the hit-test that finds the window under the cursor) see the mapped cursor.
- With **Preserve game and plugin UI scale** on, the native HUD is laid out for the fitted preview while it shows: elements keep their usual physical size and stay inside the preview, as close to their usual positions as it allows. The switch happens after the preview has been drawn for 10 consecutive frames and reverts after 30 frames without it, or at once when the preview is hidden, disabled, rotated or a resize starts, so one dropped frame doesn't move the HUD. ImGui plugin windows and the rotated preview keep the window layout. Full-resolution screenshots show the HUD at that preserved scale; hide the HUD in GPose for clean shots.
- **Screenshots:** use ReShade's screenshot key. The preview is skipped on screenshot frames, so captures are full size (for example 3840x2160) without bars; the enlarged view may flash for that frame. Windows or desktop captures record what is displayed.

## Build and test

Requires an x64 MSVC C++ toolchain, the Windows SDK, CMake 3.24+ and PowerShell. From the repository root:

```powershell
./scripts/build-reshade-addon.ps1 -ValidateShader -Ship
dotnet run --project InstantPose.Tests -c Debug
```

The script imports a Visual Studio developer environment when available. `-ValidateShader` downloads a SHA-256-pinned ReShade 6.8.0 source archive into the ignored `vendor/` folder and compiles `InstantPose.addonfx` with ReShade's FX compiler and DXBC code generator. `-Ship` copies the add-on and the shader into `InstantPose/Resources/ReShade`, which the plugin ships (commit them).

Native checks (`companion_native`) cover the link's struct layout and staleness, fit geometry, technique ordering, pin decisions (including keeping a buffer picked by hand) and depth scaling. `wrp_link_test.dll` is the link without ReShade registration; the offline suite's `ReShadeLinkTests` round-trips real structs C# -> native -> C# through it (found in `ReShadeAddon/build`, or at `WRP_LINK_TEST_DLL`), and skips only that test without it. The live acceptance checks are WindowResize+'s, not yet run for this add-on; a passing build is not evidence of them.

## Design notes

**Techniques are never switched on or off.** The previous add-on enabled its preview technique from inside `reshade_begin_effects`. ReShade builds an effect's GPU resources only at the start of the next present, but its render loop already drew the compiled, unbuilt technique, which bound a null descriptor table and crashed the game on resize. Both techniques now carry `enabled = true`, so ReShade builds them during its own effect load like any preset-enabled technique. The add-on controls them only through uniforms (`WRP_DepthActive`, `WRP_Active`, ...); an inactive preview is a passthrough and an inactive depth pass discards.

**Why `.addonfx`.** ReShade always compiles `.addonfx` files, even with "Load only enabled effects", and renders them even when effects are toggled off. `hidden = true` keeps both techniques out of the effect list and `nosave = true` keeps them out of presets. The uniforms have no initial values, so Performance Mode cannot turn them into constants.

**Order.** `WRP_Depth` is kept first, so every effect sees rescaled depth, and `WRP_Preview` last, so it fits the finished image. The add-on edits ReShade's reorder event when you drag techniques, and checks the order after every frame, correcting it only when something moved. A per-frame check is needed because loading a preset sorts techniques without that event: a preset transition re-sorts every frame, and preset hotkeys or other add-ons switch presets without any notification.

**Reloads.** ReShade reloads effects after every resize and manual reload, and on a preset change that needs recompiling (Performance Mode, or changed preprocessor definitions); other preset changes only re-apply values. The add-on drops every cached technique, uniform and texture handle on `reshade_reloaded_effects`, `reshade_set_current_preset_path` and runtime creation or destruction, looks them up again only once loading has finished, and rebinds its depth textures. A resize also destroys Generic Depth's view and the add-on's depth texture while ReShade keeps its texture bindings, so the add-on unbinds its slots before the runtime goes away.

**Registration.** The add-on registers in its exported `AddonInit` and unregisters in `AddonUninit`, not in `DllMain`. ReShade calls these even for a module that stays loaded (the plugin pins it), so if ReShade ever reloads its add-ons, Generic Depth is registered first again and its callbacks keep running before the add-on's.

**Link.** The plugin finds `InstantPoseReShade.addon64` already loaded in the game, checks `WRP_ApiVersion` and calls `WRP_Publish` and `WRP_GetStatus` every frame. Both 64-byte structs are defined in `src/link.hpp` and `InstantPose/Resize/ReShadeLink.cs` (8-byte packing, little-endian, no bools). A state older than 1 second counts as empty. The status reports what the last frame actually drew, and only the runtime presenting the game's back buffer reports it (secondary swap chains, such as Dalamud multi-monitor windows, have their own). Mouse mapping uses the status only if it is at most 500 ms old and matches the state's sequence number, back-buffer size and rotation. The sequence changes only with the preview's geometry or rotation, so a changing render scale never interrupts mapping. The depth selection code never dereferences the depth pointer it sends. Generic Depth ignores an override for a buffer it does not track.

**Still capture.** The optional `WRP_StillReady`, `WRP_BeginStillFrame` and `WRP_EndStillFrame` exports leave the v1 structs unchanged. A thread-local request matches the game's exact D3D11 backbuffer for one Present. The companion holds a reference to the accumulator's input texture until End, even when a run is cancelled mid-frame.

## Remove

Delete `InstantPoseReShade.addon64` and `reshade-shaders/Shaders/InstantPose/InstantPose.addonfx` while the game is closed. Generic Depth returns to its own selection.
