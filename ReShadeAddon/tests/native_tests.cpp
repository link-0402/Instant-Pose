#include "link.hpp"
#include "geometry.hpp"
#include "order.hpp"
#include "depth.hpp"
#include "hdr_shader.hpp"
#include <Windows.h>
#include <d3dcompiler.h>
#include <cmath>
#include <cstddef>
#include <cstdlib>
#include <iostream>
#include <vector>
#define CHECK(x) do { if (!(x)) { std::cerr << "Failed line " << __LINE__ << ": " #x "\n"; std::exit(1); } } while (0)

static void link_tests() {
    CHECK(sizeof(WrpState) == 64 && sizeof(WrpStatus) == 64);
    CHECK(offsetof(WrpState, depth_resource) == 8 && offsetof(WrpState, scene_width) == 24);
    CHECK(offsetof(WrpState, visible_x) == 40 && offsetof(WrpState, sequence) == 56);
    CHECK(offsetof(WrpStatus, tick) == 8 && offsetof(WrpStatus, sequence) == 16);
    CHECK(offsetof(WrpStatus, width) == 24 && offsetof(WrpStatus, preview_x) == 32);
    CHECK(WRP_ApiVersion() == 1);
    WrpState s {}; s.size = 64; s.flags = wrp::state_preview | wrp::state_depth;
    s.depth_resource = 0x2098AF4E0E0; s.scene_width = 2290; s.sequence = 7;
    wrp::publish_at(s, 100);
    CHECK(wrp::current_state(1100).flags == s.flags && wrp::current_state(1100).depth_resource == s.depth_resource);
    CHECK(wrp::current_state(1101).flags == 0 && wrp::current_state(1101).size == 64);   // stale
    CHECK(wrp::current_state(99).flags == 0);                                            // clock behind publish
    CHECK(wrp::plugin_connected(1100) && !wrp::plugin_connected(1101));
    WrpState bad = s; bad.size = 32; bad.flags = 0; wrp::publish_at(bad, 200);
    CHECK(wrp::current_state(300).flags == s.flags);                                     // wrong size ignored
    WrpStatus st {}; st.flags = wrp::status_preview_drawn; st.sequence = 7; st.preview_width = 2560;
    wrp::set_status(st);
    WrpStatus out {}; WRP_GetStatus(&out);
    CHECK(out.size == 64 && out.sequence == 7 && out.preview_width == 2560);
    WRP_Publish(nullptr); WRP_GetStatus(nullptr);                                        // no crash

    CHECK(sizeof(WrpHdrState) == 64 && sizeof(WrpHdrStatus) == 64);
    CHECK(offsetof(WrpHdrState, ui_paper_white_nits) == 8 && offsetof(WrpHdrState, sequence) == 16);
    CHECK(offsetof(WrpHdrStatus, tick) == 8 && offsetof(WrpHdrStatus, display_min_nits) == 16);
    CHECK(offsetof(WrpHdrStatus, width) == 32 && offsetof(WrpHdrStatus, height) == 36);
    CHECK(WRP_HdrApiVersion() == 1);
    WrpHdrState hs {}; hs.size = 64; hs.flags = wrp::hdr_state_active;
    hs.ui_paper_white_nits = 180.0f; hs.sequence = 11;
    wrp::publish_hdr_at(hs, 100);
    CHECK(wrp::current_hdr_state(1100).flags == hs.flags && wrp::current_hdr_state(1100).ui_paper_white_nits == 180.0f);
    CHECK(wrp::current_hdr_state(1101).flags == 0 && wrp::current_hdr_state(1101).size == 64);
    CHECK(wrp::current_hdr_state(99).flags == 0);
    CHECK(wrp::hdr_plugin_connected(1100) && !wrp::hdr_plugin_connected(1101));
    WrpHdrState hbad = hs; hbad.size = 32; hbad.flags = 0; wrp::publish_hdr_at(hbad, 200);
    CHECK(wrp::current_hdr_state(300).flags == hs.flags);
    WrpHdrStatus hst {}; hst.flags = wrp::hdr_status_swapchain_scrgb | wrp::hdr_status_display_hdr;
    hst.display_max_nits = 410.0f; hst.active_ui_paper_white_nits = 180.0f; hst.width = 3440; hst.height = 1440;
    wrp::set_hdr_status(hst);
    WrpHdrStatus hout {}; WRP_GetHdrStatus(&hout);
    CHECK(hout.size == 64 && hout.display_max_nits == 410.0f && hout.width == 3440 && hout.height == 1440);
    WRP_PublishHdr(nullptr); WRP_GetHdrStatus(nullptr); WRP_SetHdrStartup(1, 160.0f);
}

static void geometry_tests() {
    using wrp::fit;
    auto r = fit({200, 360, 3440, 1440}, 3840, 2160, false);
    CHECK(r.x == 640 && r.y == 360 && r.width == 2560 && r.height == 1440);
    r = fit({200, 360, 3440, 1440}, 3840, 2160, true);
    CHECK(r.x == 1515 && r.y == 360 && r.width == 810 && r.height == 1440);
    r = fit({0, 1200, 2160, 1440}, 2160, 3840, false);
    CHECK(r.width == 810 && r.height == 1440 && r.x == 675);
    r = fit({0, 1200, 2160, 1440}, 2160, 3840, true);
    CHECK(r.width == 2160 && r.height == 1215 && r.x == 0 && r.y == 1312.5f);
    CHECK(fit({NAN, 0, 3440, 1440}, 3840, 2160, false).width == 0);
    CHECK(fit({-1, 0, 3440, 1440}, 3840, 2160, false).width == 0);
    CHECK(fit({200, 360, 3642, 1440}, 3840, 2160, false).width == 0); // exceeds by > 1 px
    CHECK(fit({200, 360, 3641, 1440}, 3840, 2160, false).width != 0); // 1 px rounding allowed
    CHECK(fit({200, 360, 3440, 1440}, 0, 2160, false).width == 0);
}

static void order_tests() {
    std::vector<uint64_t> v {1, 9, 2, 8, 3};
    CHECK(wrp::place_ends(v.data(), v.size(), uint64_t(8), uint64_t(9)));
    CHECK((v == std::vector<uint64_t> {8, 1, 2, 3, 9}));
    CHECK(!wrp::place_ends(v.data(), v.size(), uint64_t(8), uint64_t(9)));       // already ordered
    std::vector<uint64_t> w {1, 2, 3};
    CHECK(!wrp::place_ends(w.data(), w.size(), uint64_t(8), uint64_t(9)));       // missing handles
    CHECK(wrp::place_ends(w.data(), w.size(), uint64_t(0), uint64_t(1)));        // only last given
    CHECK((w == std::vector<uint64_t> {2, 3, 1}));
    std::vector<uint64_t> one {5};
    CHECK(!wrp::place_ends(one.data(), one.size(), uint64_t(5), uint64_t(5)));
}

static void depth_tests() {
    using namespace wrp;
    auto d = decide_pin(true, true, true, 0x10, 0, 0);        CHECK(d.write && !d.clear && d.pinned);
    d = decide_pin(true, true, true, 0x10, 0x10, 0x10);       CHECK(!d.write && !d.clear && d.pinned);
    d = decide_pin(true, true, false, 0, 0x10, 0x10);         CHECK(!d.write && d.clear && !d.pinned);   // ours: clear
    d = decide_pin(true, true, false, 0, 0x20, 0x10);         CHECK(!d.write && !d.clear && !d.pinned);  // user's pick kept
    d = decide_pin(true, true, false, 0, 0x20, 0);            CHECK(!d.write && !d.clear);
    d = decide_pin(true, true, true, 0, 0x10, 0x10);          CHECK(d.clear && !d.pinned);              // want with null pointer
    d = decide_pin(false, true, true, 0x10, 0, 0);            CHECK(!d.write && !d.clear && !d.pinned);
    d = decide_pin(true, false, true, 0x10, 0, 0);            CHECK(!d.write && !d.clear && !d.pinned);
    CHECK(pin_effective(true, 0x10, 0x10));
    CHECK(!pin_effective(true, 0x20, 0x10));   // Generic Depth no longer tracks the pin and picked another
    CHECK(!pin_effective(true, 0, 0x10));      // Generic Depth selected nothing
    CHECK(!pin_effective(false, 0x10, 0x10));  // not requested this frame
    CHECK(!pin_effective(true, 0, 0));
    auto s = depth_scale(2290, 959, 3440, 1440);
    CHECK(std::abs(s.x - 2290.f / 3440) < 1e-6f && std::abs(s.y - 959.f / 1440) < 1e-6f);
    s = depth_scale(3440, 1440, 3440, 1440);                  CHECK(s.x == 1 && s.y == 1);
    s = depth_scale(4000, 1440, 3440, 1440);                  CHECK(s.x == 1);
    s = depth_scale(0, 959, 3440, 1440);                      CHECK(s.x == 1 && s.y == 1);
    CHECK(rescale_wanted(true, 1, 2, 2290, 959, 3440, 1440));
    CHECK(!rescale_wanted(false, 1, 2, 2290, 959, 3440, 1440));
    CHECK(!rescale_wanted(true, 0, 2, 2290, 959, 3440, 1440));
    CHECK(!rescale_wanted(true, 1, 0, 2290, 959, 3440, 1440));
    CHECK(!rescale_wanted(true, 1, 2, 2290, 959, 0, 1440));
    depth_binding b {};
    CHECK(decide_binding(b, true, 1, 2, 5) == bind_action::bind);
    b = {1, 2, 5, true};
    CHECK(decide_binding(b, true, 1, 2, 5) == bind_action::none);
    CHECK(decide_binding(b, true, 3, 2, 5) == bind_action::bind);   // Generic Depth made a new view
    CHECK(decide_binding(b, true, 1, 4, 5) == bind_action::bind);   // our texture recreated
    CHECK(decide_binding(b, true, 1, 2, 6) == bind_action::bind);   // reload bumped generation
    CHECK(decide_binding(b, false, 1, 2, 5) == bind_action::restore);
    CHECK(decide_binding(depth_binding {}, false, 1, 2, 5) == bind_action::none);
}

static void hdr_shader_compile_tests() {
    HMODULE mod = GetModuleHandleW(L"d3dcompiler_47.dll");
    if (mod == nullptr) mod = LoadLibraryW(L"d3dcompiler_47.dll");
    CHECK(mod != nullptr);
    auto p_compile = reinterpret_cast<pD3DCompile>(GetProcAddress(mod, "D3DCompile"));
    CHECK(p_compile != nullptr);

    struct target_entry { const char *entry; const char *profile; };
    const target_entry entries[] = {
        { "VS_Main", "vs_5_0" },
        { "PS_ClampForSdrFx", "ps_5_0" },
        { "PS_RestoreAndDecode", "ps_5_0" },
        { "PS_DecodeOnly", "ps_5_0" },
    };
    for (const auto &e : entries) {
        ID3DBlob *blob = nullptr;
        ID3DBlob *err = nullptr;
        const HRESULT hr = p_compile(
            wrp::g_hdr_present_hlsl,
            std::strlen(wrp::g_hdr_present_hlsl),
            "InstantPoseHdrPresent.hlsl",
            nullptr, nullptr, e.entry, e.profile, 0, 0, &blob, &err);
        if (err != nullptr) {
            if (FAILED(hr))
                std::cerr << static_cast<const char *>(err->GetBufferPointer()) << "\n";
            err->Release();
        }
        CHECK(SUCCEEDED(hr) && blob != nullptr && blob->GetBufferSize() > 0);
        blob->Release();
    }
}

int main() {
    link_tests();
    geometry_tests();
    order_tests();
    depth_tests();
    hdr_shader_compile_tests();
    std::cout << "Companion native checks passed\n";
}
