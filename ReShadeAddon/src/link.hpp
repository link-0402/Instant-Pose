#pragma once
#include <cstdint>

// ABI v1, shared with InstantPose/Resize/ReShadeLink.cs. Both structs are
// 64 bytes, 8-byte packed, little-endian and contain no bools.
#pragma pack(push, 8)
struct WrpState {                       // plugin -> add-on
    uint32_t size;                      // 64
    uint32_t flags;                     // 1 preview, 2 rotated, 4 depth
    uint64_t depth_resource;            // ID3D11Texture2D* to pin, 0 = none
    uint32_t depth_width, depth_height; // allocated size of that texture
    uint32_t scene_width, scene_height; // game render size (valid corner)
    uint32_t render_width, render_height; // back buffer size the geometry uses
    float visible_x, visible_y, visible_width, visible_height; // in back-buffer px
    uint64_t sequence;                  // changes whenever content changes
};

struct WrpStatus {                      // add-on -> plugin
    uint32_t size;                      // 64
    uint32_t flags;                     // status flags below
    uint64_t tick;                      // GetTickCount64 at last reshade_present
    uint64_t sequence;                  // state sequence used by that frame
    uint32_t width, height;             // back buffer size of that frame
    float preview_x, preview_y, preview_width, preview_height; // drawn rect
    uint32_t reserved[4];
};
#pragma pack(pop)
static_assert(sizeof(WrpState) == 64 && sizeof(WrpStatus) == 64);

namespace wrp {
constexpr uint32_t api_version = 1;
// A published state older than this counts as empty.
constexpr uint64_t state_timeout_ms = 1000;

constexpr uint32_t state_preview = 1, state_rotated = 2, state_depth = 4;
constexpr uint32_t status_shader_ready = 1, status_preview_drawn = 2, status_overlay_mouse = 4,
    status_depth_pinned = 8, status_depth_rescaled = 16, status_generic_depth_missing = 32,
    status_pin_unsupported = 64, status_preview_rotated = 128, status_old_shader = 256;

void publish_at(const WrpState &state, uint64_t now_ms);
WrpState current_state(uint64_t now_ms);
bool plugin_connected(uint64_t now_ms);
void set_status(const WrpStatus &status);
WrpStatus current_status();
}

extern "C" {
__declspec(dllexport) uint32_t WRP_ApiVersion();
__declspec(dllexport) void WRP_Publish(const WrpState *state);
__declspec(dllexport) void WRP_GetStatus(WrpStatus *status);
#ifdef WRP_LINK_TEST
// Latest published state, ignoring its age.
__declspec(dllexport) void WRP_Test_GetState(WrpState *state);
__declspec(dllexport) void WRP_Test_SetStatus(const WrpStatus *status);
#endif
}
