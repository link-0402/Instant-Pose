#pragma once
// Every translation unit that sees reshade.hpp includes ImGui first, so the inline
// add-on registration (which sets up the ImGui function table) has one definition.
#include <imgui.h>
#include <reshade.hpp>
#include "depth.hpp"
#include "geometry.hpp"
#include "link.hpp"
#include <vector>

namespace wrp {
// Per-runtime state, stored as effect-runtime (swap chain) private data.
struct __declspec(uuid("3c7b186c-8810-42ae-be9a-45e9465e8a7b")) companion_data {
    // Handles into InstantPose.addonfx. Never used once ReShade reloads effects.
    reshade::api::effect_technique depth_technique {}, preview_technique {};
    reshade::api::effect_uniform_variable depth_active {}, depth_scale {}, active {}, rect {}, rotated {};
    reshade::api::effect_texture_variable depth_texture {};
    bool handles_valid = false, old_shader = false;
    // Reused every frame for the technique-order check.
    std::vector<reshade::api::effect_technique> order;

    uint64_t bind_generation = 1;
    depth_binding binding {};
    uint64_t last_written_override = 0;
    // pin_requested: the override was written this frame; pinned: Generic Depth actually selected it.
    bool pin_requested = false, pinned = false, rescaled = false, gd_missing = false;

    // The plugin's state, snapshotted once per frame in the present event.
    WrpState frame_state {};

    // The preview as prepared in reshade_begin_effects.
    bool prepared_active = false, prepared_rotated = false;
    wrp::rect prepared_rect {};
    uint32_t prepared_width = 0, prepared_height = 0;
    uint64_t prepared_sequence = 0;

    bool drawn = false, overlay_mouse = false;

    // Native HDR status for the last frame drawn on this runtime.
    bool hdr_scrgb = false, hdr_decode_ran = false, hdr_shader_error = false;
    bool hdr_decoded_this_frame = false, hdr_fx_clamped = false;
    float hdr_ui_nits = 160.0f, hdr_display_max_nits = 0.0f;
};
}
