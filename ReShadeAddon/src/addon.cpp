#include "companion_data.hpp"
#include "hdr.hpp"
#include "order.hpp"
#include "preview.hpp"
#include <atomic>
#include <string>
#include <vector>

using namespace reshade::api;
using wrp::companion_data;

namespace {
// The runtime whose status the plugin sees. Secondary swap chains (for example a Dalamud
// multi-monitor window) also get effect runtimes, but never draw the preview.
std::atomic<effect_runtime *> status_owner { nullptr };

// Pinning writes into Generic Depth's private data, whose layout is verified only for
// ReShade 6.8.0 hosting FFXIV's DirectX 11 renderer. The preview needs only D3D11.
bool host_supported() {
    static const bool supported = [] {
        std::wstring path(32768, L'\0');
        GetModuleFileNameW(nullptr, path.data(), static_cast<DWORD>(path.size()));
        const auto *name = wcsrchr(path.c_str(), L'\\');
        if (!name || _wcsicmp(name + 1, L"ffxiv_dx11.exe") != 0) return false;
        GetModuleFileNameW(reshade::internal::get_reshade_module_handle(), path.data(), static_cast<DWORD>(path.size()));
        const DWORD size = GetFileVersionInfoSizeW(path.c_str(), nullptr);
        if (!size) return false;
        std::vector<uint8_t> buffer(size);
        if (!GetFileVersionInfoW(path.c_str(), 0, size, buffer.data())) return false;
        VS_FIXEDFILEINFO *info = nullptr; UINT length = 0;
        if (!VerQueryValueW(buffer.data(), L"\\", reinterpret_cast<void **>(&info), &length) || length < sizeof(*info)) return false;
        return HIWORD(info->dwProductVersionMS) == 6 && LOWORD(info->dwProductVersionMS) == 8 && HIWORD(info->dwProductVersionLS) == 0;
    }();
    return supported;
}
bool pin_supported(device *device) { return host_supported() && device->get_api() == device_api::d3d11; }

companion_data *data(effect_runtime *runtime) { return runtime->get_private_data<companion_data>(); }

void on_init(effect_runtime *runtime) { runtime->create_private_data<companion_data>(); }

void on_destroy(effect_runtime *runtime) {
    // Only the runtime the plugin is reading from clears the status.
    if (effect_runtime *expected = runtime; status_owner.compare_exchange_strong(expected, nullptr))
        wrp::set_status({});
    // ReShade keeps semantic bindings across a runtime reset (every resize), but our depth
    // texture and Generic Depth's view die with the runtime. Unbind both, so effects
    // recreated afterwards never receive a destroyed view.
    if (const auto *const d = data(runtime); d != nullptr && d->binding.active)
        runtime->update_texture_bindings("DEPTH", resource_view { 0 }, resource_view { 0 });
    runtime->update_texture_bindings("WRP_RAW_DEPTH", resource_view { 0 }, resource_view { 0 });
    runtime->destroy_private_data<companion_data>();
}

// Fires inside Present before ReShade renders effects.
void on_present(command_queue *queue, swapchain *swapchain, const rect *, const rect *, uint32_t, const rect *) {
    if (queue == nullptr || swapchain->get_device()->get_api() != device_api::d3d11) return;
    // Present-event swap chains without our runtime data are not effect runtimes.
    auto *const d = swapchain->get_private_data<companion_data>();
    if (d == nullptr) return;
    d->frame_state = wrp::current_state(GetTickCount64());
    wrp::hdr_on_present_begin(*d);
    wrp::depth_present(swapchain, *d, pin_supported(swapchain->get_device()));
}

void on_begin_effects(effect_runtime *runtime, command_list *cmd_list, resource_view rtv, resource_view) {
    auto *const d = data(runtime);
    if (d == nullptr) return;
    wrp::hdr_begin_effects(runtime, cmd_list, rtv, *d);
    if (!d->handles_valid) wrp::resolve_handles(runtime, *d);
    wrp::depth_begin(runtime, *d, pin_supported(runtime->get_device()));
    wrp::preview_begin(runtime, *d);
}

void on_finish_effects(effect_runtime *runtime, command_list *cmd_list, resource_view rtv, resource_view) {
    auto *const d = data(runtime);
    if (d == nullptr) return;
    wrp::hdr_finish_effects(runtime, cmd_list, rtv, *d);
}

void on_render_technique(effect_runtime *runtime, effect_technique technique, command_list *, resource_view, resource_view) {
    auto *const d = data(runtime);
    if (d != nullptr && d->prepared_active && technique == d->preview_technique) d->drawn = true;
}

void on_overlay(effect_runtime *runtime) {
    if (auto *const d = data(runtime)) d->overlay_mouse = ImGui::GetIO().WantCaptureMouse;
}

// Keeps WRP_Depth first and WRP_Preview last. Runs every frame: a preset transition
// re-sorts techniques each frame, and preset hotkeys or other add-ons switch presets
// without any event. Handles invalidated this frame (a preset switched in the overlay) are
// looked up again here so the next frame already renders in order; find_* and
// enumerate_techniques yield nothing while ReShade is loading.
void keep_order(effect_runtime *runtime, companion_data &d) {
    if (!d.handles_valid && !wrp::resolve_handles(runtime, d)) return;
    d.order.clear();
    runtime->enumerate_techniques(nullptr, [&d](effect_runtime *, effect_technique technique) { d.order.push_back(technique); });
    // ReShade skips this add-on's own reorder callback while it is calling in.
    if (wrp::place_ends(d.order.data(), d.order.size(), d.depth_technique, d.preview_technique))
        runtime->reorder_techniques(d.order.size(), d.order.data());
}

// After effects, screenshot and overlay: report what this frame actually drew.
void on_reshade_present(effect_runtime *runtime) {
    auto *const d = data(runtime);
    if (d == nullptr) return;
    wrp::hdr_present_fallback(runtime, *d);
    keep_order(runtime, *d);
    // Only the runtime presenting the plugin's back buffer reports.
    uint32_t width = 0, height = 0;
    runtime->get_screenshot_width_and_height(&width, &height);
    const bool reporting = d->frame_state.render_width == width && d->frame_state.render_height == height;
    if (!reporting) {
        d->drawn = d->overlay_mouse = false;
        return;
    }
    WrpStatus status {};
    status.tick = GetTickCount64();
    uint32_t flags = 0;
    if (d->handles_valid) flags |= wrp::status_shader_ready;
    if (d->overlay_mouse) flags |= wrp::status_overlay_mouse;
    if (d->pinned) flags |= wrp::status_depth_pinned;
    if (d->rescaled) flags |= wrp::status_depth_rescaled;
    if (d->gd_missing) flags |= wrp::status_generic_depth_missing;
    if (!pin_supported(runtime->get_device())) flags |= wrp::status_pin_unsupported;
    if (d->old_shader) flags |= wrp::status_old_shader;
    // A screenshot frame skips WRP_Preview, so no render callback arrives and this stays clear.
    if (d->drawn) {
        flags |= wrp::status_preview_drawn;
        if (d->prepared_rotated) flags |= wrp::status_preview_rotated;
        status.sequence = d->prepared_sequence;
        status.width = d->prepared_width;
        status.height = d->prepared_height;
        status.preview_x = d->prepared_rect.x;
        status.preview_y = d->prepared_rect.y;
        status.preview_width = d->prepared_rect.width;
        status.preview_height = d->prepared_rect.height;
    }
    status.flags = flags;
    wrp::set_status(status);
    status_owner.store(runtime);
    d->drawn = d->overlay_mouse = false;
}

// The user dragged techniques: keep the depth pass first and the preview last.
bool on_reorder(effect_runtime *runtime, size_t count, effect_technique *techniques) {
    auto *const d = data(runtime);
    if (d != nullptr && d->handles_valid) wrp::place_ends(techniques, count, d->depth_technique, d->preview_technique);
    return false;
}

// ReShade destroyed (or is about to replace) every effect: drop all cached handles.
void invalidate(effect_runtime *runtime) {
    auto *const d = data(runtime);
    if (d == nullptr) return;
    d->handles_valid = false;
    ++d->bind_generation;
}
void on_reloaded(effect_runtime *runtime) { invalidate(runtime); }
void on_preset(effect_runtime *runtime, const char *) { invalidate(runtime); }

void draw_panel(effect_runtime *runtime) {
    const auto *const d = data(runtime);
    if (d == nullptr) return;
    const auto &s = d->frame_state;
    const bool connected = wrp::plugin_connected(GetTickCount64());
    ImGui::TextUnformatted(connected ? "Instant Pose: connected" : "Instant Pose: not connected");

    if (!pin_supported(runtime->get_device()))
        ImGui::TextWrapped("Depth: pinning is off. It needs ffxiv_dx11.exe, ReShade 6.8.0 and DirectX 11.");
    else if (d->gd_missing)
        ImGui::TextWrapped("Depth: pinning is off because Generic Depth is disabled. Enable it in the add-on list.");
    else if (!connected)
        ImGui::TextUnformatted("Depth: Generic Depth decides");
    else if (!(s.flags & wrp::state_depth))
        ImGui::TextUnformatted("Depth: Generic Depth decides (depth buffer Off in Instant Pose)");
    else if (d->pinned) {
        ImGui::Text("Depth: pinned 0x%llX (%u x %u)", static_cast<unsigned long long>(s.depth_resource), s.depth_width, s.depth_height);
        if (d->rescaled) {
            const auto scale = wrp::depth_scale(s.scene_width, s.scene_height, s.depth_width, s.depth_height);
            ImGui::Text("Rescaled from %u x %u (scale %.3f x %.3f)", s.scene_width, s.scene_height, scale.x, scale.y);
        } else
            ImGui::TextUnformatted("Not rescaled: waiting for Generic Depth and the shader");
    } else if (d->pin_requested)
        ImGui::Text("Depth: requested 0x%llX, waiting for Generic Depth to select it",
            static_cast<unsigned long long>(s.depth_resource));
    else
        ImGui::TextUnformatted("Depth: waiting for Instant Pose");

    const auto &r = d->prepared_rect;
    if (d->prepared_active)
        ImGui::Text("Preview: active, %.0f x %.0f at %.0f, %.0f%s", r.width, r.height, r.x, r.y, d->prepared_rotated ? ", rotated" : "");
    else if (s.flags & wrp::state_preview)
        ImGui::TextUnformatted("Preview: waiting for the resize to finish");
    else
        ImGui::TextUnformatted("Preview: inactive (not scaled, hidden or disabled in Instant Pose)");

    if (!d->handles_valid)
        ImGui::TextWrapped("InstantPose.addonfx is not loaded. Install it in reshade-shaders/Shaders/InstantPose and reload effects.");
    if (d->old_shader)
        ImGui::TextWrapped("An old WindowResize+ shader is still installed. Delete reshade-shaders/Shaders/WindowResizePlus and reload effects.");
    wrp::hdr_draw_panel(*d);
    ImGui::Separator();
    ImGui::TextWrapped("Settings are in Instant Pose's Window size and Settings windows. Keep Generic Depth enabled.");
}
}

extern "C" __declspec(dllexport) const char *NAME = "Instant Pose";
extern "C" __declspec(dllexport) const char *DESCRIPTION = "Upgrades FFXIV to native scRGB HDR, pins and rescales depth for Generic Depth, and shows a fitted preview for Instant Pose.";
extern "C" __declspec(dllexport) const char *VERSION = "1.1.1";

// Registration lives in AddonInit/AddonUninit rather than DllMain. ReShade calls these even
// for a module that stays loaded (the plugin pins it), so after ReShade reloads its add-ons
// Generic Depth is registered again before this add-on and its callbacks keep running first.
extern "C" __declspec(dllexport) bool AddonInit(HMODULE addon_module, HMODULE reshade_module) {
    if (!reshade::register_addon(addon_module, reshade_module)) return false;
    wrp::hdr_init_config();
    reshade::register_event<reshade::addon_event::create_swapchain>(wrp::hdr_on_create_swapchain);
    reshade::register_event<reshade::addon_event::init_swapchain>(wrp::hdr_on_init_swapchain);
    reshade::register_event<reshade::addon_event::destroy_swapchain>(wrp::hdr_on_destroy_swapchain);
    reshade::register_event<reshade::addon_event::create_resource_view>(wrp::hdr_on_create_resource_view);
    reshade::register_event<reshade::addon_event::init_effect_runtime>(on_init);
    reshade::register_event<reshade::addon_event::destroy_effect_runtime>(on_destroy);
    reshade::register_event<reshade::addon_event::present>(on_present);
    reshade::register_event<reshade::addon_event::reshade_begin_effects>(on_begin_effects);
    reshade::register_event<reshade::addon_event::reshade_finish_effects>(on_finish_effects);
    reshade::register_event<reshade::addon_event::reshade_render_technique>(on_render_technique);
    reshade::register_event<reshade::addon_event::reshade_overlay>(on_overlay);
    reshade::register_event<reshade::addon_event::reshade_present>(on_reshade_present);
    reshade::register_event<reshade::addon_event::reshade_reorder_techniques>(on_reorder);
    reshade::register_event<reshade::addon_event::reshade_reloaded_effects>(on_reloaded);
    reshade::register_event<reshade::addon_event::reshade_set_current_preset_path>(on_preset);
    reshade::register_overlay(nullptr, draw_panel);
    return true;
}

extern "C" __declspec(dllexport) void AddonUninit(HMODULE addon_module, HMODULE reshade_module) {
    wrp::hdr_shutdown();
    reshade::unregister_addon(addon_module, reshade_module);
}

BOOL APIENTRY DllMain(HMODULE, DWORD, LPVOID) { return TRUE; }
