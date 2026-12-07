#include "preview.hpp"

using namespace reshade::api;

bool wrp::resolve_handles(effect_runtime *runtime, companion_data &d) {
    d.depth_technique = runtime->find_technique(effect_file, "WRP_Depth");
    d.preview_technique = runtime->find_technique(effect_file, "WRP_Preview");
    d.depth_active = runtime->find_uniform_variable(effect_file, "WRP_DepthActive");
    d.depth_scale = runtime->find_uniform_variable(effect_file, "WRP_DepthScale");
    d.active = runtime->find_uniform_variable(effect_file, "WRP_Active");
    d.rect = runtime->find_uniform_variable(effect_file, "WRP_Rect");
    d.rotated = runtime->find_uniform_variable(effect_file, "WRP_Rotated");
    d.depth_texture = runtime->find_texture_variable(effect_file, "WRP_DepthTex");
    d.old_shader = runtime->find_technique("WindowResizePreview.fx", "WindowResizePreview") != 0 ||
        runtime->find_technique("WindowResizePlus.addonfx", "WRP_Preview") != 0;
    d.handles_valid = d.depth_technique != 0 && d.preview_technique != 0 && d.depth_active != 0 &&
        d.depth_scale != 0 && d.active != 0 && d.rect != 0 && d.rotated != 0 && d.depth_texture != 0;
    return d.handles_valid;
}

void wrp::preview_begin(effect_runtime *runtime, companion_data &d) {
    uint32_t width = 0, height = 0;
    runtime->get_screenshot_width_and_height(&width, &height);
    const auto &s = d.frame_state;
    const bool rotated = (s.flags & state_rotated) != 0;
    // While a resize is in flight the back buffer and the plugin's geometry disagree: no preview.
    wrp::rect r {};
    if ((s.flags & state_preview) && s.render_width == width && s.render_height == height)
        r = fit({ s.visible_x, s.visible_y, s.visible_width, s.visible_height }, width, height, rotated);
    d.prepared_active = d.handles_valid && r.width > 0 && r.height > 0;
    d.prepared_rotated = rotated;
    d.prepared_rect = r;
    d.prepared_width = width;
    d.prepared_height = height;
    d.prepared_sequence = s.sequence;
    if (!d.handles_valid) return;
    const float rectangle[4] = { r.x, r.y, r.width, r.height };
    runtime->set_uniform_value_bool(d.active, d.prepared_active);
    runtime->set_uniform_value_bool(d.rotated, rotated);
    runtime->set_uniform_value_float(d.rect, rectangle, 4);
}
