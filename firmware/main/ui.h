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

// Peak-hold tick on the level ring at 0..100 (the ring's scale). 0 hides it. Only visible
// in LIVE; turns the clip colour with the clip warning.
void ui_set_peak(int peak);

// Spinner ring while a request is unanswered for too long (tap feedback).
void ui_set_waiting(bool waiting);

// Brief flash around the edge when a touch is accepted (tap feedback).
void ui_pulse(void);

// Clip warning: "CLIP" label and a yellow level ring. Only visible in LIVE.
void ui_set_clip(bool on);

// Animated scene (pad->scene) on the LIVE and MUTED screens, in place of the mic icon and
// words. Call on every UI tick: it draws the next frame once SCENE_FRAME_MS have passed.
void ui_scene_tick(const pad_t *pad, uint32_t now_ms);
