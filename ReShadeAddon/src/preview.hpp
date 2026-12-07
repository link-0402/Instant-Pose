#pragma once
#include "companion_data.hpp"

namespace wrp {
constexpr const char *effect_file = "InstantPose.addonfx";

// Looks up every technique, uniform and texture the add-on uses. find_* returns 0 while
// ReShade is loading, so this fails then and nothing is used that frame.
bool resolve_handles(reshade::api::effect_runtime *runtime, companion_data &data);
// reshade_begin_effects: decides whether this frame shows the fitted preview and sets its uniforms.
void preview_begin(reshade::api::effect_runtime *runtime, companion_data &data);
}
