#include "pad.h"

void pad_init(pad_t *pad)
{
    pad->state = PAD_NO_HOST;
    pad->last_host_ms = 0;
    pad->last_tap_ms = 0;
    pad->tap_seen = false;
}

bool pad_on_host_state(pad_t *pad, bool muted, uint32_t now_ms)
{
    const pad_state_t next = muted ? PAD_MUTED : PAD_LIVE;
    const bool changed = (pad->state != next);
    pad->state = next;
    pad->last_host_ms = now_ms;
    return changed;
}

bool pad_tick(pad_t *pad, uint32_t now_ms)
{
    if (pad->state == PAD_NO_HOST) {
        return false;
    }
    // unsigned subtraction handles clock wraparound
    if ((uint32_t)(now_ms - pad->last_host_ms) >= PAD_HOST_TIMEOUT_MS) {
        pad->state = PAD_NO_HOST;
        return true;
    }
    return false;
}

bool pad_on_tap(pad_t *pad, uint32_t now_ms)
{
    if (pad->state == PAD_NO_HOST) {
        return false;
    }
    if (pad->tap_seen && (uint32_t)(now_ms - pad->last_tap_ms) < PAD_TAP_DEBOUNCE_MS) {
        return false;
    }
    pad->tap_seen = true;
    pad->last_tap_ms = now_ms;
    return true;
}
