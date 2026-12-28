#pragma once
#include <cstdint>

namespace wrp {
void enable_stills(bool enabled);
// Zero outside the game's Present. D3D11 resource handles are the native texture pointers.
uint64_t still_target();
void finish_effects(uint64_t target);
}
