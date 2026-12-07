#pragma once
#include <algorithm>
#include <cmath>
#include <cstdint>

namespace wrp {
struct rect { float x = 0, y = 0, width = 0, height = 0; };

// Scales the whole frame (width and height swapped when rotated) uniformly into the
// visible rectangle and centres it there. Invalid input gives an empty rectangle.
inline rect fit(rect visible, uint32_t render_width, uint32_t render_height, bool rotated) {
    if (!render_width || !render_height || !std::isfinite(visible.x) || !std::isfinite(visible.y) ||
        !std::isfinite(visible.width) || !std::isfinite(visible.height) ||
        visible.x < 0 || visible.y < 0 || visible.width <= 0 || visible.height <= 0 ||
        // Allow one pixel for client-to-render rounding.
        visible.x + visible.width > render_width + 1.f || visible.y + visible.height > render_height + 1.f) return {};
    const float source_width = static_cast<float>(rotated ? render_height : render_width);
    const float source_height = static_cast<float>(rotated ? render_width : render_height);
    const float scale = std::min(visible.width / source_width, visible.height / source_height);
    const float w = source_width * scale, h = source_height * scale;
    return { visible.x + (visible.width - w) * .5f, visible.y + (visible.height - h) * .5f, w, h };
}
}
