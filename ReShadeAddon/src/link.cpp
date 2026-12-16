#include "link.hpp"
#include <Windows.h>
#include <mutex>

namespace {
// Critical sections are struct copies only; neither side ever waits on the other.
std::mutex gate;
WrpState latest {};
uint64_t published = 0;
bool has_state = false;
WrpStatus status {};

WrpHdrState latest_hdr {};
uint64_t published_hdr = 0;
bool has_hdr_state = false;
WrpHdrStatus hdr_status {};

bool fresh_at(bool active, uint64_t at, uint64_t now_ms) {
    return active && at <= now_ms && now_ms - at <= wrp::state_timeout_ms;
}
}

void wrp::publish_at(const WrpState &state, uint64_t now_ms) {
    if (state.size != sizeof(WrpState)) return;
    std::lock_guard lock(gate);
    latest = state;
    published = now_ms;
    has_state = true;
}

WrpState wrp::current_state(uint64_t now_ms) {
    {
        std::lock_guard lock(gate);
        if (fresh_at(has_state, published, now_ms)) return latest;
    }
    // A plugin that stopped publishing (crash, reload) reads as an empty state.
    WrpState empty {};
    empty.size = sizeof(WrpState);
    return empty;
}

bool wrp::plugin_connected(uint64_t now_ms) {
    std::lock_guard lock(gate);
    return fresh_at(has_state, published, now_ms);
}

void wrp::set_status(const WrpStatus &value) {
    std::lock_guard lock(gate);
    status = value;
}

WrpStatus wrp::current_status() {
    std::lock_guard lock(gate);
    WrpStatus value = status;
    value.size = sizeof(WrpStatus);
    return value;
}

void wrp::publish_hdr_at(const WrpHdrState &state, uint64_t now_ms) {
    if (state.size != sizeof(WrpHdrState)) return;
    std::lock_guard lock(gate);
    latest_hdr = state;
    published_hdr = now_ms;
    has_hdr_state = true;
}

WrpHdrState wrp::current_hdr_state(uint64_t now_ms) {
    {
        std::lock_guard lock(gate);
        if (fresh_at(has_hdr_state, published_hdr, now_ms)) return latest_hdr;
    }
    WrpHdrState empty {};
    empty.size = sizeof(WrpHdrState);
    return empty;
}

bool wrp::hdr_plugin_connected(uint64_t now_ms) {
    std::lock_guard lock(gate);
    return fresh_at(has_hdr_state, published_hdr, now_ms);
}

void wrp::set_hdr_status(const WrpHdrStatus &value) {
    std::lock_guard lock(gate);
    hdr_status = value;
}

WrpHdrStatus wrp::current_hdr_status() {
    std::lock_guard lock(gate);
    WrpHdrStatus value = hdr_status;
    value.size = sizeof(WrpHdrStatus);
    return value;
}

extern "C" __declspec(dllexport) uint32_t WRP_ApiVersion() { return wrp::api_version; }

extern "C" __declspec(dllexport) void WRP_Publish(const WrpState *state) {
    if (state == nullptr || state->size != sizeof(WrpState)) return;
    wrp::publish_at(*state, GetTickCount64());
}

extern "C" __declspec(dllexport) void WRP_GetStatus(WrpStatus *out) {
    if (out != nullptr) *out = wrp::current_status();
}

extern "C" __declspec(dllexport) uint32_t WRP_HdrApiVersion() { return wrp::hdr_api_version; }

extern "C" __declspec(dllexport) void WRP_PublishHdr(const WrpHdrState *state) {
    if (state == nullptr || state->size != sizeof(WrpHdrState)) return;
    wrp::publish_hdr_at(*state, GetTickCount64());
}

extern "C" __declspec(dllexport) void WRP_GetHdrStatus(WrpHdrStatus *out) {
    if (out != nullptr) *out = wrp::current_hdr_status();
}

extern "C" __declspec(dllexport) void WRP_SetHdrStartup(uint32_t enabled, float default_ui_paper_white_nits) {
#ifdef WRP_RESHADE
    wrp::persist_hdr_startup(enabled != 0, default_ui_paper_white_nits);
#else
    (void)enabled;
    (void)default_ui_paper_white_nits;
#endif
}

#ifdef WRP_LINK_TEST
extern "C" __declspec(dllexport) void WRP_Test_GetState(WrpState *out) {
    if (out == nullptr) return;
    std::lock_guard lock(gate);
    *out = latest;
}

extern "C" __declspec(dllexport) void WRP_Test_SetStatus(const WrpStatus *value) {
    if (value != nullptr) wrp::set_status(*value);
}

extern "C" __declspec(dllexport) void WRP_Test_GetHdrState(WrpHdrState *out) {
    if (out == nullptr) return;
    std::lock_guard lock(gate);
    *out = latest_hdr;
}

extern "C" __declspec(dllexport) void WRP_Test_SetHdrStatus(const WrpHdrStatus *value) {
    if (value != nullptr) wrp::set_hdr_status(*value);
}
#endif
