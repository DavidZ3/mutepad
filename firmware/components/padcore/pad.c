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
}

void pad_on_hello(pad_t *pad, int version)
{
    pad->proto = version >= 2 ? 2 : 1;
    pad->press_open = false;  // never send a release the new session has no press for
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
