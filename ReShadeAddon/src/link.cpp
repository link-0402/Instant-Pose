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

bool fresh(uint64_t now_ms) {
    return has_state && published <= now_ms && now_ms - published <= wrp::state_timeout_ms;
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
        if (fresh(now_ms)) return latest;
    }
    // A plugin that stopped publishing (crash, reload) reads as an empty state.
    WrpState empty {};
    empty.size = sizeof(WrpState);
    return empty;
}

bool wrp::plugin_connected(uint64_t now_ms) {
    std::lock_guard lock(gate);
    return fresh(now_ms);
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

extern "C" __declspec(dllexport) uint32_t WRP_ApiVersion() { return wrp::api_version; }

extern "C" __declspec(dllexport) void WRP_Publish(const WrpState *state) {
    if (state == nullptr || state->size != sizeof(WrpState)) return;
    wrp::publish_at(*state, GetTickCount64());
}

extern "C" __declspec(dllexport) void WRP_GetStatus(WrpStatus *out) {
    if (out != nullptr) *out = wrp::current_status();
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
#endif
