#pragma once
#include <imgui.h>
#include <reshade.hpp>
#include "companion_data.hpp"

namespace wrp {
void hdr_init_config();
void hdr_shutdown();
bool hdr_on_create_swapchain(reshade::api::device_api api, reshade::api::swapchain_desc &desc, void *hwnd);
void hdr_on_init_swapchain(reshade::api::swapchain *swapchain, bool resize);
void hdr_on_destroy_swapchain(reshade::api::swapchain *swapchain, bool resize);
bool hdr_on_create_resource_view(reshade::api::device *device, reshade::api::resource resource, reshade::api::resource_usage usage_type, reshade::api::resource_view_desc &desc);
void hdr_on_present_begin(companion_data &d);
void hdr_begin_effects(reshade::api::effect_runtime *runtime, reshade::api::command_list *cmd_list, reshade::api::resource_view rtv, companion_data &d);
void hdr_finish_effects(reshade::api::effect_runtime *runtime, reshade::api::command_list *cmd_list, reshade::api::resource_view rtv, companion_data &d);
void hdr_present_fallback(reshade::api::effect_runtime *runtime, companion_data &d);
void hdr_draw_panel(const companion_data &d);
}
