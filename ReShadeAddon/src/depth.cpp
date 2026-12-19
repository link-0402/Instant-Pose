#include "companion_data.hpp"

using namespace reshade::api;

namespace {
// Mirror of Generic Depth's per-runtime data (examples/09-depth/generic_depth_addon.cpp),
// identical with this GUID from ReShade 6.1.0 to 6.9.0. Only read or written where pinning
// is supported (pin_version_supported).
struct __declspec(uuid("7c6363c7-f94e-437a-9160-141782c44a98")) generic_depth_data_mirror {
    resource selected_depth_stencil;
    resource override_depth_stencil;
    resource_view selected_shader_resource;
    bool using_backup_texture;
};
}

void wrp::depth_present(swapchain *swapchain, companion_data &d, bool pin_supported) {
    // Effect-runtime private data lives on the swap chain, so this is Generic Depth's own record.
    auto *const gd = pin_supported ? swapchain->get_private_data<generic_depth_data_mirror>() : nullptr;
    d.gd_missing = pin_supported && gd == nullptr;
    const auto &s = d.frame_state;
    const bool want = (s.flags & state_depth) != 0 && s.depth_resource != 0;
    const auto decision = decide_pin(pin_supported, gd != nullptr, want, s.depth_resource,
        gd ? gd->override_depth_stencil.handle : 0, d.last_written_override);
    // Generic Depth ignores an override it does not track, so a stale pointer is harmless.
    if (decision.write) gd->override_depth_stencil = { s.depth_resource };
    else if (decision.clear) gd->override_depth_stencil = { 0 };
    if (decision.pinned) d.last_written_override = s.depth_resource;
    else if (decision.clear) d.last_written_override = 0;
    d.pin_requested = decision.pinned;
}

void wrp::depth_begin(effect_runtime *runtime, companion_data &d, bool pin_supported) {
    // Runs after Generic Depth's own callback, so its view is this frame's.
    const auto *const gd = pin_supported ? runtime->get_private_data<generic_depth_data_mirror>() : nullptr;
    const resource_view raw = gd ? gd->selected_shader_resource : resource_view { 0 };
    resource_view scaled { 0 };
    if (d.handles_valid) runtime->get_texture_binding(d.depth_texture, &scaled, nullptr);
    const auto &s = d.frame_state;
    // During a resize the plugin still sends the destroyed buffer; Generic Depth then picks
    // its own, whose size the state does not describe.
    d.pinned = pin_effective(d.pin_requested, gd ? gd->selected_depth_stencil.handle : 0, s.depth_resource);
    const bool want = rescale_wanted(d.pinned, raw.handle, scaled.handle,
        s.scene_width, s.scene_height, s.depth_width, s.depth_height);
    if (d.handles_valid) {
        const auto scale = depth_scale(s.scene_width, s.scene_height, s.depth_width, s.depth_height);
        const float values[2] = { scale.x, scale.y };
        runtime->set_uniform_value_bool(d.depth_active, want);
        runtime->set_uniform_value_float(d.depth_scale, values, 2);
    }
    switch (decide_binding(d.binding, want, raw.handle, scaled.handle, d.bind_generation)) {
    case bind_action::bind:
        runtime->update_texture_bindings("WRP_RAW_DEPTH", raw, resource_view { 0 });
        runtime->update_texture_bindings("DEPTH", scaled, resource_view { 0 });
        d.binding = { raw.handle, scaled.handle, d.bind_generation, true };
        break;
    case bind_action::restore:
        // Generic Depth only rebinds DEPTH when its selection changes, so hand it back here.
        runtime->update_texture_bindings("DEPTH", raw, resource_view { 0 });
        runtime->update_texture_bindings("WRP_RAW_DEPTH", resource_view { 0 }, resource_view { 0 });
        d.binding = {};
        break;
    case bind_action::none:
        break;
    }
    d.rescaled = want;
}
