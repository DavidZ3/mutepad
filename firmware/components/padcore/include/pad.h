// Board-side state for the mute pad. Pure C, no ESP-IDF dependencies.
//
// The host is the only source of truth for mute state. The board only shows
// what the host last reported, falls back to NO_HOST when the host goes quiet,
// and turns taps into toggle requests.
//
// Times are milliseconds from any free-running uint32_t clock; wraparound is fine.
#pragma once

#include <stdbool.h>
#include <stdint.h>

#define PAD_HOST_TIMEOUT_MS 3000u  // no state line for this long -> NO_HOST
#define PAD_TAP_DEBOUNCE_MS 300u   // ignore taps this soon after an accepted one

typedef enum {
    PAD_NO_HOST = 0,
    PAD_LIVE,
    PAD_MUTED,
} pad_state_t;

typedef struct {
    pad_state_t state;
    uint32_t last_host_ms;
    uint32_t last_tap_ms;
    bool tap_seen;
} pad_t;

// Starts in PAD_NO_HOST.
void pad_init(pad_t *pad);

// Host reported a state ("S0"/"S1"). Refreshes the heartbeat.
// Returns true if the displayed state changed.
bool pad_on_host_state(pad_t *pad, bool muted, uint32_t now_ms);

// Periodic check. Returns true if the state changed (the host timed out).
bool pad_tick(pad_t *pad, uint32_t now_ms);

// Screen was tapped. Returns true if a toggle request should be sent to the host.
// Taps are dropped while there is no host, and debounced otherwise.
bool pad_on_tap(pad_t *pad, uint32_t now_ms);
