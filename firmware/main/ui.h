// Full-screen state view for the 240x240 round display.
#pragma once

#include "lvgl.h"
#include "pad.h"

// Build the screen. Call with the LVGL port lock held. `on_press` fires on every touch-down.
void ui_init(lv_event_cb_t on_press);

// Show a state (colours, icon, word, backlight). Call with the LVGL port lock held.
void ui_show(pad_state_t state);
