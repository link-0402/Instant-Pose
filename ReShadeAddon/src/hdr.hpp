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
void hdr_present_decode(reshade::api::command_queue *queue, reshade::api::swapchain *swapchain, companion_data &d);
void hdr_draw_panel(const companion_data &d);
}
