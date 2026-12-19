#pragma once
#include <algorithm>
#include <cstdint>

namespace wrp {
struct pin_decision { bool write = false, clear = false, pinned = false; };

// Generic Depth's data (layout and GUID) is unchanged from ReShade 6.1.0 to 6.9.0, and this
// add-on's API version loads only in 6.8.0 or newer, so pinning has no upper version bound.
// A later change to the layout would need a new mirror here.
inline bool pin_version_supported(uint32_t major, uint32_t minor) {
    return major > 6 || (major == 6 && minor >= 8);
}

// Decides what to do with Generic Depth's manual-selection slot this frame. Only an
// override this add-on wrote is ever cleared, so a buffer the user picked stays.
inline pin_decision decide_pin(bool supported, bool generic_depth_present, bool want,
    uint64_t requested, uint64_t current_override, uint64_t last_written) {
    pin_decision d;
    if (!supported || !generic_depth_present) return d;
    if (want && requested != 0) {
        d.pinned = true;
        d.write = current_override != requested;
        return d;
    }
    d.clear = last_written != 0 && current_override == last_written;
    return d;
}

// Generic Depth uses an override only while it still tracks that buffer (a resize destroys
// the old ones), so the pin counts only once Generic Depth's own selection is the request.
inline bool pin_effective(bool requested_this_frame, uint64_t gd_selected, uint64_t requested) {
    return requested_this_frame && requested != 0 && gd_selected == requested;
}

struct scale2 { float x = 1, y = 1; };

// The fraction of the depth texture the scene was rendered into (DLSS renders into
// the top-left corner of output-sized buffers).
inline scale2 depth_scale(uint32_t scene_w, uint32_t scene_h, uint32_t depth_w, uint32_t depth_h) {
    if (!scene_w || !scene_h || !depth_w || !depth_h) return {};
    return { std::min(1.f, static_cast<float>(scene_w) / static_cast<float>(depth_w)),
             std::min(1.f, static_cast<float>(scene_h) / static_cast<float>(depth_h)) };
}

inline bool rescale_wanted(bool pinned, uint64_t raw_view, uint64_t scaled_view,
    uint32_t scene_w, uint32_t scene_h, uint32_t depth_w, uint32_t depth_h) {
    return pinned && raw_view && scaled_view && scene_w && scene_h && depth_w && depth_h;
}

struct depth_binding { uint64_t raw_view = 0, scaled_view = 0, generation = 0; bool active = false; };
enum class bind_action { none, bind, restore };

// Rebinds whenever either view or the effect generation changed while rescaling, and
// hands DEPTH back to Generic Depth once when rescaling stops.
inline bind_action decide_binding(const depth_binding &current, bool want,
    uint64_t raw_view, uint64_t scaled_view, uint64_t generation) {
    if (!want) return current.active ? bind_action::restore : bind_action::none;
    if (!current.active || current.raw_view != raw_view || current.scaled_view != scaled_view ||
        current.generation != generation) return bind_action::bind;
    return bind_action::none;
}
}

#ifdef WRP_RESHADE
namespace reshade::api { struct swapchain; struct effect_runtime; }
namespace wrp {
struct companion_data;
// Present event, before effects: pins or unpins Generic Depth's manual selection.
void depth_present(reshade::api::swapchain *swapchain, companion_data &data, bool pin_supported);
// reshade_begin_effects: sets the rescale uniforms and points DEPTH at WRP_DepthTex.
void depth_begin(reshade::api::effect_runtime *runtime, companion_data &data, bool pin_supported);
}
#endif
