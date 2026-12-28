#include "still.hpp"
#include <atomic>
#include <d3d11.h>

namespace {
// The module can stay pinned across AddonUninit.
std::atomic<bool> enabled {
#ifdef WRP_LINK_TEST
    true
#else
    false
#endif
};

// The two exports bracket exactly one synchronous DXGI Present on the calling thread.
// The game owns the context and backbuffer throughout. Keep the plugin's scratch
// texture alive independently in case the framework cancels the run during Present.
struct still_frame {
    ID3D11DeviceContext *context;
    ID3D11Texture2D *buffer, *scene;
    bool copied;
};
thread_local still_frame frame {};
}

void wrp::enable_stills(bool value) { enabled = value; }
uint64_t wrp::still_target() { return reinterpret_cast<uint64_t>(frame.buffer); }

extern "C" __declspec(dllexport) uint32_t WRP_StillReady() { return enabled ? 1 : 0; }

extern "C" __declspec(dllexport) uint32_t WRP_BeginStillFrame(
    ID3D11DeviceContext *context, ID3D11Texture2D *buffer, ID3D11Texture2D *scene) {
    if (!enabled || frame.scene || !context || !buffer || !scene || buffer == scene) return 0;
    scene->AddRef();
    frame = { context, buffer, scene, false };
    // Replace the HUD before *any* Present add-on runs, regardless of registration order.
    context->CopyResource(buffer, scene);
    return 1;
}

void wrp::finish_effects(uint64_t target) {
    if (!target || target != still_target()) return;
    // A manually rendered technique can also fire this event. Keep the last result
    // on the game's own target, before ReShade draws its overlay.
    frame.context->CopyResource(frame.scene, frame.buffer);
    frame.copied = true;
}

extern "C" __declspec(dllexport) uint32_t WRP_EndStillFrame() {
    const auto done = frame;
    frame = {};
    if (done.scene) done.scene->Release();
    return done.copied ? 1 : 0;
}

#ifdef WRP_LINK_TEST
extern "C" __declspec(dllexport) void WRP_Test_FinishEffects(uint64_t target) { wrp::finish_effects(target); }
#endif
