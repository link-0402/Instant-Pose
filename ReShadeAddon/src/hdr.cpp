#include "hdr.hpp"
#include "hdr_shader.hpp"
#include <Windows.h>
#include <d3d11.h>
#include <d3dcompiler.h>
#include <dxgi1_6.h>
#include <algorithm>
#include <atomic>
#include <cmath>
#include <cstring>
#include <mutex>
#include <string>

using namespace reshade::api;

namespace {
// ReShade's internal private-data GUID for tracking swapchain colorspace (source/d3d11/d3d11_impl_swapchain.cpp).
constexpr GUID skid_swapchain_color_space = { 0x18b57e4, 0x1493, 0x4953, { 0xad, 0xf2, 0xde, 0x6d, 0x99, 0xcc, 0x5, 0xe5 } };

std::atomic<bool> g_startup_enabled { true };
std::atomic<float> g_default_ui_nits { 160.0f };

struct display_hdr_info {
    bool hdr_active = false;
    float min_nits = 0.0f;
    float max_nits = 0.0f;
    float max_full_frame_nits = 0.0f;
};

struct alignas(16) hdr_cb_data {
    float ui_scale;
    float peak_scrgb;
    float pad[2];
};

template <typename T>
void safe_release(T *&ptr) {
    if (ptr != nullptr) {
        ptr->Release();
        ptr = nullptr;
    }
}

bool host_is_ffxiv() {
    static const bool ok = [] {
        std::wstring path(32768, L'\0');
        GetModuleFileNameW(nullptr, path.data(), static_cast<DWORD>(path.size()));
        const auto *name = wcsrchr(path.c_str(), L'\\');
        return name != nullptr && _wcsicmp(name + 1, L"ffxiv_dx11.exe") == 0;
    }();
    return ok;
}

float clamp_ui_nits(float v) {
    if (!std::isfinite(v)) return 160.0f;
    return std::clamp(v, 80.0f, 400.0f);
}

display_hdr_info query_output_hdr_from_output(IDXGIOutput *output) {
    display_hdr_info info {};
    if (output == nullptr) return info;
    IDXGIOutput6 *out6 = nullptr;
    if (SUCCEEDED(output->QueryInterface(__uuidof(IDXGIOutput6), reinterpret_cast<void **>(&out6))) && out6 != nullptr) {
        DXGI_OUTPUT_DESC1 od {};
        if (SUCCEEDED(out6->GetDesc1(&od))) {
            info.hdr_active = (od.ColorSpace == DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020);
            info.min_nits = od.MinLuminance;
            info.max_nits = od.MaxLuminance;
            info.max_full_frame_nits = od.MaxFullFrameLuminance;
        }
        out6->Release();
    }
    return info;
}

display_hdr_info query_output_hdr(HWND hwnd) {
    display_hdr_info fallback {};
    HMONITOR target_mon = hwnd != nullptr ? MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST) : nullptr;
    IDXGIFactory1 *factory = nullptr;
    if (FAILED(CreateDXGIFactory1(__uuidof(IDXGIFactory1), reinterpret_cast<void **>(&factory))) || factory == nullptr)
        return fallback;

    IDXGIAdapter1 *adapter = nullptr;
    for (UINT a = 0; factory->EnumAdapters1(a, &adapter) != DXGI_ERROR_NOT_FOUND; ++a) {
        IDXGIOutput *output = nullptr;
        for (UINT o = 0; adapter->EnumOutputs(o, &output) != DXGI_ERROR_NOT_FOUND; ++o) {
            DXGI_OUTPUT_DESC od {};
            if (SUCCEEDED(output->GetDesc(&od))) {
                auto info = query_output_hdr_from_output(output);
                if (od.Monitor == target_mon) {
                    output->Release();
                    adapter->Release();
                    factory->Release();
                    return info;
                }
                if (od.AttachedToDesktop && !fallback.hdr_active && info.hdr_active)
                    fallback = info;
            }
            output->Release();
        }
        adapter->Release();
    }
    factory->Release();
    return fallback;
}

display_hdr_info query_swapchain_output_hdr(IDXGISwapChain *dxgi_sc) {
    if (dxgi_sc == nullptr) return {};
    IDXGIOutput *out = nullptr;
    if (SUCCEEDED(dxgi_sc->GetContainingOutput(&out)) && out != nullptr) {
        auto info = query_output_hdr_from_output(out);
        out->Release();
        return info;
    }
    DXGI_SWAP_CHAIN_DESC desc {};
    if (SUCCEEDED(dxgi_sc->GetDesc(&desc)))
        return query_output_hdr(desc.OutputWindow);
    return {};
}

struct hdr_gpu_state {
    std::mutex mutex;
    IDXGISwapChain *owner_swapchain = nullptr;
    ID3D11Device *device = nullptr;
    ID3D11VertexShader *vs = nullptr;
    ID3D11PixelShader *ps_clamp = nullptr;
    ID3D11PixelShader *ps_restore_decode = nullptr;
    ID3D11PixelShader *ps_decode_only = nullptr;
    ID3D11Buffer *cb = nullptr;
    ID3D11BlendState *blend_opaque = nullptr;
    ID3D11DepthStencilState *depth_disabled = nullptr;
    ID3D11RasterizerState *raster_none = nullptr;
    bool compiled = false;
    bool compile_failed = false;

    ID3D11Texture2D *copy_tex = nullptr;
    ID3D11ShaderResourceView *copy_srv = nullptr;
    ID3D11Texture2D *pre_fx_tex = nullptr;
    ID3D11ShaderResourceView *pre_fx_srv = nullptr;
    UINT width = 0;
    UINT height = 0;

    ID3D11Texture2D *cached_bb_tex = nullptr;
    ID3D11RenderTargetView *cached_bb_rtv = nullptr;

    bool last_swapchain_scrgb = false;
    display_hdr_info last_display {};

    void release_swapchain_targets() {
        safe_release(cached_bb_rtv);
        cached_bb_tex = nullptr;
        safe_release(copy_srv);
        safe_release(copy_tex);
        safe_release(pre_fx_srv);
        safe_release(pre_fx_tex);
        width = 0;
        height = 0;
    }

    void release_all() {
        release_swapchain_targets();
        safe_release(vs);
        safe_release(ps_clamp);
        safe_release(ps_restore_decode);
        safe_release(ps_decode_only);
        safe_release(cb);
        safe_release(blend_opaque);
        safe_release(depth_disabled);
        safe_release(raster_none);
        safe_release(device);
        owner_swapchain = nullptr;
        compiled = false;
        compile_failed = false;
    }
};

hdr_gpu_state g_gpu;

bool compile_shader_bytecode(const char *entry, const char *target, ID3DBlob **out_blob) {
    *out_blob = nullptr;
    static const auto p_d3d_compile = []() -> pD3DCompile {
        HMODULE mod = GetModuleHandleW(L"d3dcompiler_47.dll");
        if (mod == nullptr) mod = LoadLibraryW(L"d3dcompiler_47.dll");
        return mod != nullptr ? reinterpret_cast<pD3DCompile>(GetProcAddress(mod, "D3DCompile")) : nullptr;
    }();
    if (p_d3d_compile == nullptr) return false;
    ID3DBlob *err = nullptr;
    HRESULT hr = p_d3d_compile(wrp::g_hdr_present_hlsl, std::strlen(wrp::g_hdr_present_hlsl), "InstantPoseHdrPresent.hlsl",
        nullptr, nullptr, entry, target, 0, 0, out_blob, &err);
    safe_release(err);
    return SUCCEEDED(hr) && *out_blob != nullptr;
}

bool ensure_gpu_compiled(ID3D11Device *dev) {
    if (g_gpu.device != dev) {
        g_gpu.release_all();
        g_gpu.device = dev;
        g_gpu.device->AddRef();
    }
    if (g_gpu.compiled) return true;
    if (g_gpu.compile_failed) return false;

    ID3DBlob *vs_blob = nullptr;
    ID3DBlob *ps_clamp_blob = nullptr;
    ID3DBlob *ps_restore_blob = nullptr;
    ID3DBlob *ps_decode_blob = nullptr;
    bool ok = compile_shader_bytecode("VS_Main", "vs_5_0", &vs_blob) &&
        compile_shader_bytecode("PS_ClampForSdrFx", "ps_5_0", &ps_clamp_blob) &&
        compile_shader_bytecode("PS_RestoreAndDecode", "ps_5_0", &ps_restore_blob) &&
        compile_shader_bytecode("PS_DecodeOnly", "ps_5_0", &ps_decode_blob) &&
        SUCCEEDED(dev->CreateVertexShader(vs_blob->GetBufferPointer(), vs_blob->GetBufferSize(), nullptr, &g_gpu.vs)) &&
        SUCCEEDED(dev->CreatePixelShader(ps_clamp_blob->GetBufferPointer(), ps_clamp_blob->GetBufferSize(), nullptr, &g_gpu.ps_clamp)) &&
        SUCCEEDED(dev->CreatePixelShader(ps_restore_blob->GetBufferPointer(), ps_restore_blob->GetBufferSize(), nullptr, &g_gpu.ps_restore_decode)) &&
        SUCCEEDED(dev->CreatePixelShader(ps_decode_blob->GetBufferPointer(), ps_decode_blob->GetBufferSize(), nullptr, &g_gpu.ps_decode_only));
    safe_release(vs_blob);
    safe_release(ps_clamp_blob);
    safe_release(ps_restore_blob);
    safe_release(ps_decode_blob);

    if (ok) {
        D3D11_BUFFER_DESC cbd {};
        cbd.ByteWidth = sizeof(hdr_cb_data);
        cbd.Usage = D3D11_USAGE_DEFAULT;
        cbd.BindFlags = D3D11_BIND_CONSTANT_BUFFER;
        ok = SUCCEEDED(dev->CreateBuffer(&cbd, nullptr, &g_gpu.cb));
    }
    if (ok) {
        D3D11_BLEND_DESC bd {};
        bd.RenderTarget[0].BlendEnable = FALSE;
        bd.RenderTarget[0].SrcBlend = D3D11_BLEND_ONE;
        bd.RenderTarget[0].DestBlend = D3D11_BLEND_ZERO;
        bd.RenderTarget[0].BlendOp = D3D11_BLEND_OP_ADD;
        bd.RenderTarget[0].SrcBlendAlpha = D3D11_BLEND_ONE;
        bd.RenderTarget[0].DestBlendAlpha = D3D11_BLEND_ZERO;
        bd.RenderTarget[0].BlendOpAlpha = D3D11_BLEND_OP_ADD;
        bd.RenderTarget[0].RenderTargetWriteMask = D3D11_COLOR_WRITE_ENABLE_ALL;
        ok = SUCCEEDED(dev->CreateBlendState(&bd, &g_gpu.blend_opaque));
    }
    if (ok) {
        D3D11_DEPTH_STENCIL_DESC dsd {};
        dsd.DepthEnable = FALSE;
        dsd.DepthWriteMask = D3D11_DEPTH_WRITE_MASK_ZERO;
        dsd.DepthFunc = D3D11_COMPARISON_ALWAYS;
        ok = SUCCEEDED(dev->CreateDepthStencilState(&dsd, &g_gpu.depth_disabled));
    }
    if (ok) {
        D3D11_RASTERIZER_DESC rsd {};
        rsd.FillMode = D3D11_FILL_SOLID;
        rsd.CullMode = D3D11_CULL_NONE;
        rsd.DepthClipEnable = TRUE;
        ok = SUCCEEDED(dev->CreateRasterizerState(&rsd, &g_gpu.raster_none));
    }

    if (!ok) {
        g_gpu.release_all();
        g_gpu.compile_failed = true;
        return false;
    }
    g_gpu.compiled = true;
    return true;
}

bool create_srv_tex_pair(ID3D11Device *dev, UINT w, UINT h, ID3D11Texture2D *&tex, ID3D11ShaderResourceView *&srv) {
    safe_release(srv);
    safe_release(tex);

    D3D11_TEXTURE2D_DESC td {};
    td.Width = w;
    td.Height = h;
    td.MipLevels = 1;
    td.ArraySize = 1;
    td.Format = DXGI_FORMAT_R16G16B16A16_FLOAT;
    td.SampleDesc.Count = 1;
    td.Usage = D3D11_USAGE_DEFAULT;
    td.BindFlags = D3D11_BIND_SHADER_RESOURCE;
    if (FAILED(dev->CreateTexture2D(&td, nullptr, &tex)) || tex == nullptr)
        return false;

    D3D11_SHADER_RESOURCE_VIEW_DESC sd {};
    sd.Format = DXGI_FORMAT_R16G16B16A16_FLOAT;
    sd.ViewDimension = D3D11_SRV_DIMENSION_TEXTURE2D;
    sd.Texture2D.MostDetailedMip = 0;
    sd.Texture2D.MipLevels = 1;
    if (FAILED(dev->CreateShaderResourceView(tex, &sd, &srv)) || srv == nullptr) {
        safe_release(tex);
        return false;
    }
    return true;
}

bool ensure_copy_targets(ID3D11Device *dev, UINT w, UINT h) {
    if (g_gpu.copy_tex != nullptr && g_gpu.copy_srv != nullptr &&
        g_gpu.pre_fx_tex != nullptr && g_gpu.pre_fx_srv != nullptr &&
        g_gpu.width == w && g_gpu.height == h)
        return true;

    g_gpu.width = 0;
    g_gpu.height = 0;
    if (!create_srv_tex_pair(dev, w, h, g_gpu.copy_tex, g_gpu.copy_srv) ||
        !create_srv_tex_pair(dev, w, h, g_gpu.pre_fx_tex, g_gpu.pre_fx_srv)) {
        safe_release(g_gpu.copy_srv);
        safe_release(g_gpu.copy_tex);
        safe_release(g_gpu.pre_fx_srv);
        safe_release(g_gpu.pre_fx_tex);
        return false;
    }
    g_gpu.width = w;
    g_gpu.height = h;
    return true;
}

bool ensure_bb_rtv(ID3D11Device *dev, ID3D11Texture2D *bb_tex) {
    if (g_gpu.cached_bb_tex == bb_tex && g_gpu.cached_bb_rtv != nullptr)
        return true;
    safe_release(g_gpu.cached_bb_rtv);
    g_gpu.cached_bb_tex = nullptr;

    D3D11_RENDER_TARGET_VIEW_DESC rd {};
    rd.Format = DXGI_FORMAT_R16G16B16A16_FLOAT;
    rd.ViewDimension = D3D11_RTV_DIMENSION_TEXTURE2D;
    if (FAILED(dev->CreateRenderTargetView(bb_tex, &rd, &g_gpu.cached_bb_rtv)) || g_gpu.cached_bb_rtv == nullptr)
        return false;
    g_gpu.cached_bb_tex = bb_tex;
    return true;
}

struct d3d11_state_backup {
    static constexpr UINT max_rtvs = 8;
    static constexpr UINT max_vps = 16;
    static constexpr UINT max_ci = 16;
    ID3D11RenderTargetView *rtvs[max_rtvs] {};
    ID3D11DepthStencilView *dsv = nullptr;
    ID3D11BlendState *blend = nullptr;
    FLOAT blend_factor[4] {};
    UINT sample_mask = 0xFFFFFFFFu;
    ID3D11DepthStencilState *ds_state = nullptr;
    UINT stencil_ref = 0;
    ID3D11RasterizerState *rs_state = nullptr;
    UINT vp_count = max_vps;
    D3D11_VIEWPORT vps[max_vps] {};
    UINT sc_count = max_vps;
    D3D11_RECT scissors[max_vps] {};
    ID3D11InputLayout *il = nullptr;
    D3D11_PRIMITIVE_TOPOLOGY topo = D3D11_PRIMITIVE_TOPOLOGY_UNDEFINED;
    ID3D11VertexShader *vs = nullptr;
    ID3D11ClassInstance *vs_ci[max_ci] {};
    UINT vs_ci_count = max_ci;
    ID3D11PixelShader *ps = nullptr;
    ID3D11ClassInstance *ps_ci[max_ci] {};
    UINT ps_ci_count = max_ci;
    ID3D11GeometryShader *gs = nullptr;
    ID3D11ClassInstance *gs_ci[max_ci] {};
    UINT gs_ci_count = max_ci;
    ID3D11HullShader *hs = nullptr;
    ID3D11ClassInstance *hs_ci[max_ci] {};
    UINT hs_ci_count = max_ci;
    ID3D11DomainShader *ds = nullptr;
    ID3D11ClassInstance *ds_ci[max_ci] {};
    UINT ds_ci_count = max_ci;
    ID3D11ShaderResourceView *ps_srvs[2] {};
    ID3D11Buffer *ps_cb = nullptr;

    void capture(ID3D11DeviceContext *ctx) {
        ctx->OMGetRenderTargets(max_rtvs, rtvs, &dsv);
        ctx->OMGetBlendState(&blend, blend_factor, &sample_mask);
        ctx->OMGetDepthStencilState(&ds_state, &stencil_ref);
        ctx->RSGetState(&rs_state);
        ctx->RSGetViewports(&vp_count, vps);
        ctx->RSGetScissorRects(&sc_count, scissors);
        ctx->IAGetInputLayout(&il);
        ctx->IAGetPrimitiveTopology(&topo);
        ctx->VSGetShader(&vs, vs_ci, &vs_ci_count);
        ctx->PSGetShader(&ps, ps_ci, &ps_ci_count);
        ctx->GSGetShader(&gs, gs_ci, &gs_ci_count);
        ctx->HSGetShader(&hs, hs_ci, &hs_ci_count);
        ctx->DSGetShader(&ds, ds_ci, &ds_ci_count);
        ctx->PSGetShaderResources(0, 2, ps_srvs);
        ctx->PSGetConstantBuffers(0, 1, &ps_cb);
    }

    void restore(ID3D11DeviceContext *ctx) {
        ctx->OMSetRenderTargets(max_rtvs, rtvs, dsv);
        for (auto *&r : rtvs) safe_release(r);
        safe_release(dsv);
        ctx->OMSetBlendState(blend, blend_factor, sample_mask);
        safe_release(blend);
        ctx->OMSetDepthStencilState(ds_state, stencil_ref);
        safe_release(ds_state);
        ctx->RSSetState(rs_state);
        safe_release(rs_state);
        ctx->RSSetViewports(vp_count, vps);
        ctx->RSSetScissorRects(sc_count, scissors);
        ctx->IASetInputLayout(il);
        safe_release(il);
        ctx->IASetPrimitiveTopology(topo);

        ctx->VSSetShader(vs, vs_ci, (std::min)(vs_ci_count, max_ci));
        safe_release(vs);
        for (UINT i = 0; i < (std::min)(vs_ci_count, max_ci); ++i) safe_release(vs_ci[i]);

        ctx->PSSetShader(ps, ps_ci, (std::min)(ps_ci_count, max_ci));
        safe_release(ps);
        for (UINT i = 0; i < (std::min)(ps_ci_count, max_ci); ++i) safe_release(ps_ci[i]);

        ctx->GSSetShader(gs, gs_ci, (std::min)(gs_ci_count, max_ci));
        safe_release(gs);
        for (UINT i = 0; i < (std::min)(gs_ci_count, max_ci); ++i) safe_release(gs_ci[i]);

        ctx->HSSetShader(hs, hs_ci, (std::min)(hs_ci_count, max_ci));
        safe_release(hs);
        for (UINT i = 0; i < (std::min)(hs_ci_count, max_ci); ++i) safe_release(hs_ci[i]);

        ctx->DSSetShader(ds, ds_ci, (std::min)(ds_ci_count, max_ci));
        safe_release(ds);
        for (UINT i = 0; i < (std::min)(ds_ci_count, max_ci); ++i) safe_release(ds_ci[i]);

        ctx->PSSetShaderResources(0, 2, ps_srvs);
        safe_release(ps_srvs[0]);
        safe_release(ps_srvs[1]);
        ctx->PSSetConstantBuffers(0, 1, &ps_cb);
        safe_release(ps_cb);
    }
};

bool has_enabled_user_technique(effect_runtime *runtime, const wrp::companion_data &d) {
    if (runtime == nullptr || !runtime->get_effects_state())
        return false;
    bool found = false;
    runtime->enumerate_techniques(nullptr, [&](effect_runtime *rt, effect_technique t) {
        if (!found && t != d.depth_technique && t != d.preview_technique && rt->get_technique_state(t))
            found = true;
    });
    return found;
}

ID3D11Texture2D *resolve_scrgb_bb_texture(resource_view rtv, IDXGISwapChain *dxgi_sc, D3D11_TEXTURE2D_DESC &out_desc) {
    ID3D11Texture2D *bb_tex = nullptr;
    if (rtv != 0) {
        auto *d3d_rtv = reinterpret_cast<ID3D11RenderTargetView *>(rtv.handle);
        ID3D11Resource *res = nullptr;
        d3d_rtv->GetResource(&res);
        if (res != nullptr) {
            res->QueryInterface(__uuidof(ID3D11Texture2D), reinterpret_cast<void **>(&bb_tex));
            res->Release();
        }
    }
    if (bb_tex == nullptr && dxgi_sc != nullptr)
        dxgi_sc->GetBuffer(0, __uuidof(ID3D11Texture2D), reinterpret_cast<void **>(&bb_tex));
    if (bb_tex == nullptr)
        return nullptr;

    out_desc = {};
    bb_tex->GetDesc(&out_desc);
    if (out_desc.Format != DXGI_FORMAT_R16G16B16A16_FLOAT || out_desc.Width < 320 || out_desc.Height < 200 || out_desc.SampleDesc.Count > 1) {
        bb_tex->Release();
        return nullptr;
    }
    return bb_tex;
}

bool run_bb_pass(
    ID3D11Device *dev,
    ID3D11DeviceContext *ctx,
    IDXGISwapChain *dxgi_sc,
    ID3D11Texture2D *bb_tex,
    UINT w,
    UINT h,
    bool save_pre_fx,
    bool use_pre_fx_restore,
    float ui_scale,
    float peak_scrgb,
    display_hdr_info &out_disp) {
    std::lock_guard lock(g_gpu.mutex);
    g_gpu.owner_swapchain = dxgi_sc;
    g_gpu.last_swapchain_scrgb = true;
    out_disp = g_gpu.last_display;

    if (!ensure_gpu_compiled(dev) || !ensure_copy_targets(dev, w, h) || !ensure_bb_rtv(dev, bb_tex))
        return false;

    ID3D11PixelShader *ps = save_pre_fx
        ? g_gpu.ps_clamp
        : (use_pre_fx_restore ? g_gpu.ps_restore_decode : g_gpu.ps_decode_only);
    if (ps == nullptr)
        return false;

    d3d11_state_backup backup {};
    backup.capture(ctx);

    ID3D11ShaderResourceView *null_srvs[2] { nullptr, nullptr };
    ID3D11RenderTargetView *null_rtv = nullptr;
    ctx->OMSetRenderTargets(1, &null_rtv, nullptr);
    ctx->PSSetShaderResources(0, 2, null_srvs);
    ctx->CopyResource(g_gpu.copy_tex, bb_tex);
    if (save_pre_fx)
        ctx->CopyResource(g_gpu.pre_fx_tex, g_gpu.copy_tex);

    hdr_cb_data cb_data { ui_scale, peak_scrgb, { 0.0f, 0.0f } };
    ctx->UpdateSubresource(g_gpu.cb, 0, nullptr, &cb_data, 0, 0);

    D3D11_VIEWPORT vp { 0.0f, 0.0f, static_cast<float>(w), static_cast<float>(h), 0.0f, 1.0f };
    const FLOAT bf[4] = { 0.0f, 0.0f, 0.0f, 0.0f };
    ctx->IASetInputLayout(nullptr);
    ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    ctx->VSSetShader(g_gpu.vs, nullptr, 0);
    ctx->PSSetShader(ps, nullptr, 0);
    ctx->GSSetShader(nullptr, nullptr, 0);
    ctx->HSSetShader(nullptr, nullptr, 0);
    ctx->DSSetShader(nullptr, nullptr, 0);
    ctx->OMSetBlendState(g_gpu.blend_opaque, bf, 0xFFFFFFFFu);
    ctx->OMSetDepthStencilState(g_gpu.depth_disabled, 0);
    ctx->RSSetState(g_gpu.raster_none);
    ctx->RSSetScissorRects(0, nullptr);
    ctx->RSSetViewports(1, &vp);
    ctx->PSSetConstantBuffers(0, 1, &g_gpu.cb);
    ID3D11ShaderResourceView *srvs[2] { g_gpu.copy_srv, (!save_pre_fx && use_pre_fx_restore) ? g_gpu.pre_fx_srv : nullptr };
    ctx->PSSetShaderResources(0, 2, srvs);
    ctx->OMSetRenderTargets(1, &g_gpu.cached_bb_rtv, nullptr);
    ctx->Draw(3, 0);

    ctx->PSSetShaderResources(0, 2, null_srvs);
    ctx->OMSetRenderTargets(1, &null_rtv, nullptr);
    backup.restore(ctx);
    return true;
}

float resolve_ui_nits(uint64_t now) {
    const auto plugin_hdr = wrp::current_hdr_state(now);
    return (plugin_hdr.size == sizeof(WrpHdrState) && (plugin_hdr.flags & wrp::hdr_state_active) != 0)
        ? clamp_ui_nits(plugin_hdr.ui_paper_white_nits)
        : g_default_ui_nits.load(std::memory_order_relaxed);
}

void publish_decode_status(const display_hdr_info &disp, UINT w, UINT h, float ui_nits, bool ran, bool err, uint64_t now, wrp::companion_data &d) {
    d.hdr_scrgb = true;
    d.hdr_decode_ran = ran;
    d.hdr_shader_error = err;
    d.hdr_ui_nits = ui_nits;
    d.hdr_display_max_nits = disp.max_nits;

    WrpHdrStatus st {};
    st.size = sizeof(WrpHdrStatus);
    if (g_startup_enabled.load(std::memory_order_relaxed)) st.flags |= wrp::hdr_status_startup_enabled;
    st.flags |= wrp::hdr_status_swapchain_scrgb;
    if (disp.hdr_active) st.flags |= wrp::hdr_status_display_hdr;
    if (ran) st.flags |= wrp::hdr_status_decode_ran;
    if (err) st.flags |= wrp::hdr_status_shader_error;
    st.tick = now;
    st.display_min_nits = disp.min_nits;
    st.display_max_nits = disp.max_nits;
    st.display_max_full_frame_nits = disp.max_full_frame_nits;
    st.active_ui_paper_white_nits = ui_nits;
    st.width = w;
    st.height = h;
    wrp::set_hdr_status(st);
}
} // namespace

void wrp::persist_hdr_startup(bool enabled, float default_ui_paper_white_nits) {
    float clamped = clamp_ui_nits(default_ui_paper_white_nits);
    g_startup_enabled.store(enabled, std::memory_order_relaxed);
    g_default_ui_nits.store(clamped, std::memory_order_relaxed);
    reshade::set_config_value(nullptr, "InstantPoseHDR", "Enabled", enabled);
    reshade::set_config_value(nullptr, "InstantPoseHDR", "UiPaperWhiteNits", clamped);
}

void wrp::hdr_init_config() {
    bool enabled = true;
    reshade::get_config_value(nullptr, "InstantPoseHDR", "Enabled", enabled);
    float ui_nits = 160.0f;
    reshade::get_config_value(nullptr, "InstantPoseHDR", "UiPaperWhiteNits", ui_nits);
    g_startup_enabled.store(enabled, std::memory_order_relaxed);
    g_default_ui_nits.store(clamp_ui_nits(ui_nits), std::memory_order_relaxed);

    WrpHdrStatus st {};
    st.size = sizeof(WrpHdrStatus);
    if (enabled) st.flags |= hdr_status_startup_enabled;
    st.active_ui_paper_white_nits = clamp_ui_nits(ui_nits);
    st.tick = GetTickCount64();
    set_hdr_status(st);
}

void wrp::hdr_shutdown() {
    std::lock_guard lock(g_gpu.mutex);
    g_gpu.release_all();
}

bool wrp::hdr_on_create_swapchain(device_api api, swapchain_desc &desc, void *hwnd) {
    if (!host_is_ffxiv() || api != device_api::d3d11 || hwnd == nullptr)
        return false;
    if (!g_startup_enabled.load(std::memory_order_relaxed))
        return false;
    if (desc.back_buffer.texture.width < 320 || desc.back_buffer.texture.height < 200 || desc.back_buffer.texture.samples > 1)
        return false;

    const auto out_info = query_output_hdr(static_cast<HWND>(hwnd));
    if (!out_info.hdr_active)
        return false;

    desc.back_buffer.texture.format = format::r16g16b16a16_float;
    desc.present_mode = static_cast<uint32_t>(DXGI_SWAP_EFFECT_FLIP_DISCARD);
    if (desc.back_buffer_count < 2)
        desc.back_buffer_count = 2;
    desc.present_flags &= ~static_cast<uint32_t>(DXGI_SWAP_CHAIN_FLAG_GDI_COMPATIBLE);
    desc.color_space = color_space::scrgb;
    return true;
}

void wrp::hdr_on_init_swapchain(swapchain *swapchain, bool) {
    if (!host_is_ffxiv() || swapchain == nullptr || swapchain->get_device()->get_api() != device_api::d3d11)
        return;

    auto *dxgi_sc = reinterpret_cast<IDXGISwapChain *>(swapchain->get_native());
    if (dxgi_sc == nullptr)
        return;

    ID3D11Texture2D *bb_tex = nullptr;
    if (FAILED(dxgi_sc->GetBuffer(0, __uuidof(ID3D11Texture2D), reinterpret_cast<void **>(&bb_tex))) || bb_tex == nullptr)
        return;

    D3D11_TEXTURE2D_DESC bb_desc {};
    bb_tex->GetDesc(&bb_desc);
    bb_tex->Release();

    if (bb_desc.Width < 320 || bb_desc.Height < 200)
        return;

    const bool is_scrgb = (bb_desc.Format == DXGI_FORMAT_R16G16B16A16_FLOAT);
    if (is_scrgb) {
        IDXGISwapChain3 *sc3 = nullptr;
        if (SUCCEEDED(dxgi_sc->QueryInterface(__uuidof(IDXGISwapChain3), reinterpret_cast<void **>(&sc3))) && sc3 != nullptr) {
            sc3->SetColorSpace1(DXGI_COLOR_SPACE_RGB_FULL_G10_NONE_P709);
            sc3->Release();
        }
        const DXGI_COLOR_SPACE_TYPE cs = DXGI_COLOR_SPACE_RGB_FULL_G10_NONE_P709;
        dxgi_sc->SetPrivateData(skid_swapchain_color_space, sizeof(cs), &cs);
    }

    const auto out_info = query_swapchain_output_hdr(dxgi_sc);

    {
        std::lock_guard lock(g_gpu.mutex);
        g_gpu.owner_swapchain = dxgi_sc;
        g_gpu.last_swapchain_scrgb = is_scrgb;
        g_gpu.last_display = out_info;
    }

    WrpHdrStatus st {};
    st.size = sizeof(WrpHdrStatus);
    if (g_startup_enabled.load(std::memory_order_relaxed)) st.flags |= hdr_status_startup_enabled;
    if (is_scrgb) st.flags |= hdr_status_swapchain_scrgb;
    if (out_info.hdr_active) st.flags |= hdr_status_display_hdr;
    st.tick = GetTickCount64();
    st.display_min_nits = out_info.min_nits;
    st.display_max_nits = out_info.max_nits;
    st.display_max_full_frame_nits = out_info.max_full_frame_nits;
    st.active_ui_paper_white_nits = g_default_ui_nits.load(std::memory_order_relaxed);
    st.width = bb_desc.Width;
    st.height = bb_desc.Height;
    set_hdr_status(st);
}

void wrp::hdr_on_destroy_swapchain(swapchain *swapchain, bool) {
    if (swapchain == nullptr)
        return;
    std::lock_guard lock(g_gpu.mutex);
    if (g_gpu.owner_swapchain == nullptr || reinterpret_cast<IDXGISwapChain *>(swapchain->get_native()) == g_gpu.owner_swapchain)
        g_gpu.release_swapchain_targets();
}

bool wrp::hdr_on_create_resource_view(device *device, resource resource, resource_usage, resource_view_desc &desc) {
    if (!host_is_ffxiv() || device == nullptr || device->get_api() != device_api::d3d11 || resource == 0)
        return false;

    const auto rdesc = device->get_resource_desc(resource);
    if (rdesc.type != resource_type::texture_2d || rdesc.texture.format != format::r16g16b16a16_float)
        return false;

    switch (desc.format) {
    case format::r8g8b8a8_typeless:
    case format::r8g8b8a8_unorm:
    case format::r8g8b8a8_unorm_srgb:
    case format::b8g8r8a8_typeless:
    case format::b8g8r8a8_unorm:
    case format::b8g8r8a8_unorm_srgb:
    case format::b8g8r8x8_typeless:
    case format::b8g8r8x8_unorm:
    case format::b8g8r8x8_unorm_srgb:
        desc.format = format::r16g16b16a16_float;
        return true;
    default:
        return false;
    }
}

void wrp::hdr_on_present_begin(companion_data &d) {
    d.hdr_decoded_this_frame = false;
    d.hdr_fx_clamped = false;
}

void wrp::hdr_begin_effects(effect_runtime *runtime, command_list *cmd_list, resource_view rtv, companion_data &d) {
    d.hdr_fx_clamped = false;
    if (!host_is_ffxiv() || runtime == nullptr || runtime->get_device()->get_api() != device_api::d3d11)
        return;

    auto *dxgi_sc = reinterpret_cast<IDXGISwapChain *>(runtime->get_native());
    auto *dev = reinterpret_cast<ID3D11Device *>(runtime->get_device()->get_native());
    auto *ctx = reinterpret_cast<ID3D11DeviceContext *>(
        cmd_list != nullptr ? cmd_list->get_native() : (runtime->get_command_queue() != nullptr ? runtime->get_command_queue()->get_native() : 0));
    if (dxgi_sc == nullptr || dev == nullptr || ctx == nullptr)
        return;

    D3D11_TEXTURE2D_DESC bb_desc {};
    ID3D11Texture2D *bb_tex = resolve_scrgb_bb_texture(rtv, dxgi_sc, bb_desc);
    if (bb_tex == nullptr)
        return;

    if (!has_enabled_user_technique(runtime, d)) {
        bb_tex->Release();
        return;
    }

    display_hdr_info disp {};
    const bool ok = run_bb_pass(dev, ctx, dxgi_sc, bb_tex, bb_desc.Width, bb_desc.Height, true, false, 1.0f, 1.0f, disp);
    bb_tex->Release();
    d.hdr_fx_clamped = ok;
    if (!ok)
        d.hdr_shader_error = true;
}

void wrp::hdr_finish_effects(effect_runtime *runtime, command_list *cmd_list, resource_view rtv, companion_data &d) {
    if (!host_is_ffxiv() || runtime == nullptr || runtime->get_device()->get_api() != device_api::d3d11)
        return;

    auto *dxgi_sc = reinterpret_cast<IDXGISwapChain *>(runtime->get_native());
    auto *dev = reinterpret_cast<ID3D11Device *>(runtime->get_device()->get_native());
    auto *ctx = reinterpret_cast<ID3D11DeviceContext *>(
        cmd_list != nullptr ? cmd_list->get_native() : (runtime->get_command_queue() != nullptr ? runtime->get_command_queue()->get_native() : 0));
    if (dxgi_sc == nullptr || dev == nullptr || ctx == nullptr)
        return;

    D3D11_TEXTURE2D_DESC bb_desc {};
    ID3D11Texture2D *bb_tex = resolve_scrgb_bb_texture(rtv, dxgi_sc, bb_desc);
    if (bb_tex == nullptr) {
        d.hdr_scrgb = false;
        d.hdr_decode_ran = false;
        d.hdr_shader_error = false;
        return;
    }

    const uint64_t now = GetTickCount64();
    const float ui_nits = resolve_ui_nits(now);
    display_hdr_info disp {};
    {
        std::lock_guard lock(g_gpu.mutex);
        disp = g_gpu.last_display;
    }
    const float peak_scrgb = (disp.max_nits >= 200.0f ? disp.max_nits * 1.15f : 10000.0f) / 80.0f;

    const bool ran = run_bb_pass(dev, ctx, dxgi_sc, bb_tex, bb_desc.Width, bb_desc.Height, false, d.hdr_fx_clamped, ui_nits / 80.0f, peak_scrgb, disp);
    bb_tex->Release();
    d.hdr_decoded_this_frame = true;
    d.hdr_fx_clamped = false;
    publish_decode_status(disp, bb_desc.Width, bb_desc.Height, ui_nits, ran, !ran, now, d);
}

void wrp::hdr_present_fallback(effect_runtime *runtime, companion_data &d) {
    if (d.hdr_decoded_this_frame || !host_is_ffxiv() || runtime == nullptr || runtime->get_device()->get_api() != device_api::d3d11)
        return;

    auto *dxgi_sc = reinterpret_cast<IDXGISwapChain *>(runtime->get_native());
    auto *dev = reinterpret_cast<ID3D11Device *>(runtime->get_device()->get_native());
    auto *queue = runtime->get_command_queue();
    auto *ctx = reinterpret_cast<ID3D11DeviceContext *>(queue != nullptr ? queue->get_native() : 0);
    if (dxgi_sc == nullptr || dev == nullptr || ctx == nullptr)
        return;

    D3D11_TEXTURE2D_DESC bb_desc {};
    ID3D11Texture2D *bb_tex = resolve_scrgb_bb_texture(resource_view { 0 }, dxgi_sc, bb_desc);
    if (bb_tex == nullptr) {
        d.hdr_scrgb = false;
        d.hdr_decode_ran = false;
        d.hdr_shader_error = false;
        return;
    }

    const uint64_t now = GetTickCount64();
    const float ui_nits = resolve_ui_nits(now);
    display_hdr_info disp {};
    {
        std::lock_guard lock(g_gpu.mutex);
        disp = g_gpu.last_display;
    }
    const float peak_scrgb = (disp.max_nits >= 200.0f ? disp.max_nits * 1.15f : 10000.0f) / 80.0f;

    const bool ran = run_bb_pass(dev, ctx, dxgi_sc, bb_tex, bb_desc.Width, bb_desc.Height, false, false, ui_nits / 80.0f, peak_scrgb, disp);
    bb_tex->Release();
    d.hdr_decoded_this_frame = true;
    publish_decode_status(disp, bb_desc.Width, bb_desc.Height, ui_nits, ran, !ran, now, d);
}

void wrp::hdr_draw_panel(const companion_data &d) {
    const auto st = current_hdr_status();
    const bool startup = (st.flags & hdr_status_startup_enabled) != 0;
    if (d.hdr_scrgb) {
        ImGui::Text("Native HDR: scRGB RGBA16F active (%.0f nits display peak, %.0f nits UI)",
            d.hdr_display_max_nits > 0.f ? d.hdr_display_max_nits : st.display_max_nits,
            d.hdr_ui_nits);
    } else if (startup && (st.flags & hdr_status_display_hdr) == 0) {
        ImGui::TextUnformatted("Native HDR: waiting for Windows HDR (enable HDR in Windows Display settings)");
    } else if (startup) {
        ImGui::TextUnformatted("Native HDR: startup upgrade enabled (restart FFXIV if still 8-bit SDR)");
    } else {
        ImGui::TextUnformatted("Native HDR: off in startup config");
    }
    if (d.hdr_shader_error)
        ImGui::TextUnformatted("Native HDR: present decode shader failed to compile.");
}
