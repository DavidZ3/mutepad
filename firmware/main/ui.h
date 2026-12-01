// Full-screen state view for the 240x240 round display.
// All functions must be called with the LVGL port lock held.
#pragma once

#include <stdbool.h>

#include "lvgl.h"
#include "pad.h"

// Build the screen. `on_touch` receives LV_EVENT_PRESSED, LV_EVENT_RELEASED and
// LV_EVENT_PRESS_LOST from the full-screen touch area.
void ui_init(lv_event_cb_t on_touch);

// Show the pad's current state (colours, icon, word, name and ring visibility) and
// apply its backlight.
void ui_show(const pad_t *pad);

// Mic name shown under the state word; scrolls when too wide. Call only when it changes
// (setting the text restarts the scroll). Empty hides it.
void ui_set_name(const char *name);

// Input level ring around the edge, 0..100. Only visible in LIVE.
void ui_set_level(int level);

// Mic level marker: a faint tick on the ring at the Windows mic level, 0..100 % of a turn
// clockwise from 12 o'clock. -1 hides it. Only visible in LIVE.
void ui_set_marker(int percent);

// Spinner ring while a request is unanswered for too long (tap feedback).
void ui_set_waiting(bool waiting);

// Brief flash around the edge when a touch is accepted (tap feedback).
void ui_pulse(void);

// Clip warning: "CLIP" label and a yellow level ring. Only visible in LIVE.
void ui_set_clip(bool on);
