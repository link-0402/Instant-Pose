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

struct WrpHdrState {                    // plugin -> add-on (HDR ABI v1)
    uint32_t size;                      // 64
    uint32_t flags;                     // hdr_state_*
    float ui_paper_white_nits;          // UI brightness target in nits (80..400)
    uint32_t reserved0;
    uint64_t sequence;                  // monotonic sequence
    uint64_t reserved[5];
};

struct WrpHdrStatus {                   // add-on -> plugin (HDR ABI v1)
    uint32_t size;                      // 64
    uint32_t flags;                     // hdr_status_*
    uint64_t tick;                      // GetTickCount64 at last update
    float display_min_nits;
    float display_max_nits;
    float display_max_full_frame_nits;
    float active_ui_paper_white_nits;
    uint32_t width;
    uint32_t height;
    uint32_t reserved[6];
};
#pragma pack(pop)
static_assert(sizeof(WrpState) == 64 && sizeof(WrpStatus) == 64);
static_assert(sizeof(WrpHdrState) == 64 && sizeof(WrpHdrStatus) == 64);

namespace wrp {
constexpr uint32_t api_version = 1;
constexpr uint32_t hdr_api_version = 1;
// A published state older than this counts as empty.
constexpr uint64_t state_timeout_ms = 1000;

constexpr uint32_t state_preview = 1, state_rotated = 2, state_depth = 4;
constexpr uint32_t status_shader_ready = 1, status_preview_drawn = 2, status_overlay_mouse = 4,
    status_depth_pinned = 8, status_depth_rescaled = 16, status_generic_depth_missing = 32,
    status_pin_unsupported = 64, status_preview_rotated = 128, status_old_shader = 256;

constexpr uint32_t hdr_state_active = 1;
constexpr uint32_t hdr_status_swapchain_scrgb = 1, hdr_status_display_hdr = 2,
    hdr_status_decode_ran = 4, hdr_status_startup_enabled = 8, hdr_status_shader_error = 16;

void publish_at(const WrpState &state, uint64_t now_ms);
WrpState current_state(uint64_t now_ms);
bool plugin_connected(uint64_t now_ms);
void set_status(const WrpStatus &status);
WrpStatus current_status();

void publish_hdr_at(const WrpHdrState &state, uint64_t now_ms);
WrpHdrState current_hdr_state(uint64_t now_ms);
bool hdr_plugin_connected(uint64_t now_ms);
void set_hdr_status(const WrpHdrStatus &status);
WrpHdrStatus current_hdr_status();
#ifdef WRP_RESHADE
void persist_hdr_startup(bool enabled, float default_ui_paper_white_nits);
#endif
}

extern "C" {
__declspec(dllexport) uint32_t WRP_ApiVersion();
__declspec(dllexport) void WRP_Publish(const WrpState *state);
__declspec(dllexport) void WRP_GetStatus(WrpStatus *status);
__declspec(dllexport) uint32_t WRP_HdrApiVersion();
__declspec(dllexport) void WRP_PublishHdr(const WrpHdrState *state);
__declspec(dllexport) void WRP_GetHdrStatus(WrpHdrStatus *status);
__declspec(dllexport) void WRP_SetHdrStartup(uint32_t enabled, float default_ui_paper_white_nits);
#ifdef WRP_LINK_TEST
// Latest published state, ignoring its age.
__declspec(dllexport) void WRP_Test_GetState(WrpState *state);
__declspec(dllexport) void WRP_Test_SetStatus(const WrpStatus *status);
__declspec(dllexport) void WRP_Test_GetHdrState(WrpHdrState *state);
__declspec(dllexport) void WRP_Test_SetHdrStatus(const WrpHdrStatus *status);
#endif
}
