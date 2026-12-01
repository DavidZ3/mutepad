// Full-screen state view for the 240x240 round display.
#pragma once

#include "lvgl.h"
#include "pad.h"

// Build the screen. Call with the LVGL port lock held. `on_touch` receives LV_EVENT_PRESSED,
// LV_EVENT_RELEASED and LV_EVENT_PRESS_LOST from the full-screen touch area.
void ui_init(lv_event_cb_t on_touch);

// Show the pad's current state (colours, icon, word) and apply its backlight.
// Call with the LVGL port lock held.
void ui_show(const pad_t *pad);
