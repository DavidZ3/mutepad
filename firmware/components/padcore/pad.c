#include "pad.h"

#include <string.h>

void pad_init(pad_t *pad)
{
    memset(pad, 0, sizeof *pad);
    pad->state = PAD_NO_HOST;
    pad->proto = 1;
    pad->brightness[0] = PAD_DEFAULT_BL_LIVE;
    pad->brightness[1] = PAD_DEFAULT_BL_MUTED;
    pad->brightness[2] = PAD_DEFAULT_BL_NO_HOST;
    pad->bg[PAD_NO_HOST] = PAD_DEFAULT_BG_NO_HOST;
    pad->fg[PAD_NO_HOST] = PAD_DEFAULT_FG_NO_HOST;
    pad->bg[PAD_LIVE] = PAD_DEFAULT_BG_LIVE;
    pad->fg[PAD_LIVE] = PAD_DEFAULT_FG_LIVE;
    pad->bg[PAD_MUTED] = PAD_DEFAULT_BG_MUTED;
    pad->fg[PAD_MUTED] = PAD_DEFAULT_FG_MUTED;
    pad->bg[PAD_NO_MIC] = PAD_DEFAULT_BG_NO_MIC;
    pad->fg[PAD_NO_MIC] = PAD_DEFAULT_FG_NO_MIC;
}

void pad_on_hello(pad_t *pad, int version)
{
    pad->proto = version < 1 ? 1 : version;
    pad->press_open = false;  // never send a release the new session has no press for
    pad->scene = SCENE_NONE;  // a host that doesn't know scenes must not inherit one
}

bool pad_on_host_state(pad_t *pad, pad_host_state_t host, uint32_t now_ms)
{
    pad_state_t next;
    switch (host) {
    case PAD_HOST_MUTED:
        next = PAD_MUTED;
        break;
    case PAD_HOST_NO_MIC:
        next = PAD_NO_MIC;
        break;
    case PAD_HOST_LIVE:
    default:
        next = PAD_LIVE;
        break;
    }
    const bool changed = (pad->state != next);
    pad->state = next;
    pad->last_host_ms = now_ms;
    pad->pending = false;  // the host answers every request with an S line
    if (next != PAD_LIVE) {
        pad->level = 0;
        pad->clip_seen = false;
    }
    return changed;
}

bool pad_waiting(const pad_t *pad, uint32_t now_ms)
{
    return pad->pending && (uint32_t)(now_ms - pad->pending_since_ms) >= PAD_WAIT_SHOW_MS;
}

bool pad_tick(pad_t *pad, uint32_t now_ms)
{
    if (pad->state == PAD_NO_HOST) {
        return false;
    }
    // unsigned subtraction handles clock wraparound
    if ((uint32_t)(now_ms - pad->last_host_ms) >= PAD_HOST_TIMEOUT_MS) {
        pad->state = PAD_NO_HOST;
        pad->level = 0;
        pad->clip_seen = false;
        pad->pending = false;  // NO HOST says it all
        return true;
    }
    return false;
}

pad_send_t pad_on_press(pad_t *pad, uint32_t now_ms)
{
    if (pad->state == PAD_NO_HOST || pad->state == PAD_NO_MIC) {
        return PAD_SEND_NONE;
    }
    if (pad->press_seen && (uint32_t)(now_ms - pad->last_press_ms) < PAD_TAP_DEBOUNCE_MS) {
        return PAD_SEND_NONE;
    }
    pad->press_seen = true;
    pad->last_press_ms = now_ms;
    if (!pad->pending) {
        pad->pending = true;  // keep the oldest unanswered request's start time
        pad->pending_since_ms = now_ms;
    }
    if (pad->proto >= 2) {
        pad->press_open = true;
        return PAD_SEND_PRESS;
    }
    return PAD_SEND_TAP;
}

pad_send_t pad_on_release(pad_t *pad)
{
    if (!pad->press_open) {
        return PAD_SEND_NONE;
    }
    pad->press_open = false;
    return PAD_SEND_RELEASE;
}

bool pad_set_name(pad_t *pad, const char *name)
{
    if (strncmp(pad->name, name, sizeof pad->name) == 0) {
        return false;
    }
    strncpy(pad->name, name, sizeof pad->name - 1);
    pad->name[sizeof pad->name - 1] = '\0';
    return true;
}

void pad_set_level(pad_t *pad, int level)
{
    pad->level = level < 0 ? 0 : (level > 100 ? 100 : level);
}

bool pad_set_brightness(pad_t *pad, char which, int percent)
{
    int idx;
    switch (which) {
    case 'L':
        idx = 0;
        break;
    case 'M':
        idx = 1;
        break;
    case 'N':
        idx = 2;
        break;
    default:
        return false;
    }
    const uint8_t before = pad_backlight(pad);
    pad->brightness[idx] = (uint8_t)(percent < 0 ? 0 : (percent > 100 ? 100 : percent));
    return pad_backlight(pad) != before;
}

uint8_t pad_backlight(const pad_t *pad)
{
    switch (pad->state) {
    case PAD_LIVE:
        return pad->brightness[0];
    case PAD_MUTED:
        return pad->brightness[1];
    case PAD_NO_HOST:
    case PAD_NO_MIC:
    default:
        return pad->brightness[2];
    }
}

static int screen_index(char which)
{
    switch (which) {
    case 'L':
        return PAD_LIVE;
    case 'M':
        return PAD_MUTED;
    case 'N':
        return PAD_NO_HOST;
    case 'X':
        return PAD_NO_MIC;
    default:
        return -1;
    }
}

bool pad_set_colors(pad_t *pad, char which, uint32_t bg, uint32_t fg)
{
    const int i = screen_index(which);
    if (i < 0) {
        return false;
    }
    bg &= 0xFFFFFFu;
    fg &= 0xFFFFFFu;
    const bool changed = pad->bg[i] != bg || pad->fg[i] != fg;
    pad->bg[i] = bg;
    pad->fg[i] = fg;
    return changed && i == (int)pad->state;
}

bool pad_set_rotation(pad_t *pad, int rotation)
{
    if (rotation < 0 || rotation > 3 || rotation == pad->rotation) {
        return false;
    }
    pad->rotation = rotation;
    return true;
}

bool pad_update_peak(pad_t *pad, uint32_t now_ms)
{
    const int old = pad->peak;
    if (pad->state != PAD_LIVE) {
        pad->peak = 0;
    } else if (pad->level > pad->peak) {
        pad->peak = pad->level;
        pad->peak_fall_from_ms = now_ms + PAD_PEAK_HOLD_MS;
    } else {
        // signed difference: past the hold (wraparound-safe)
        const int32_t falling_ms = (int32_t)(now_ms - pad->peak_fall_from_ms);
        const int fall = falling_ms > 0 ? (int)((uint32_t)falling_ms * PAD_PEAK_FALL_PER_S / 1000u) : 0;
        if (fall > 0) {
            pad->peak = (pad->peak - fall > pad->level) ? pad->peak - fall : pad->level;
            // keep the remainder so the fall rate doesn't depend on how often this is called
            pad->peak_fall_from_ms += (uint32_t)fall * 1000u / PAD_PEAK_FALL_PER_S;
        }
    }
    return pad->peak != old;
}

bool pad_clip_active(const pad_t *pad, uint32_t now_ms)
{
    // signed difference: "until" is still in the future (wraparound-safe)
    return pad->state == PAD_LIVE && pad->clip_seen && (int32_t)(pad->clip_until_ms - now_ms) > 0;
}

bool pad_on_clip(pad_t *pad, uint32_t now_ms)
{
    if (pad->state != PAD_LIVE) {
        return false;
    }
    const bool was_active = pad_clip_active(pad, now_ms);
    pad->clip_seen = true;
    pad->clip_until_ms = now_ms + PAD_CLIP_HOLD_MS;
    return !was_active;
}

bool pad_set_scene(pad_t *pad, int scene)
{
    if (scene < 0 || scene >= SCENE_COUNT) {
        scene = SCENE_NONE;
    }
    const bool changed = pad->scene != scene;
    pad->scene = scene;
    return changed;
}

bool pad_scene_active(const pad_t *pad)
{
    return pad->scene != SCENE_NONE && (pad->state == PAD_LIVE || pad->state == PAD_MUTED);
}
