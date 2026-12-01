// Board-side state for the mute pad. Pure C, no ESP-IDF dependencies.
//
// The host is the only source of truth for mute state. The board only shows what the host
// last reported, falls back to NO_HOST when the host goes quiet, and turns touches into
// requests: "T" for a v1 host, a "P"/"R" pair for a v2 host (docs/protocol.md).
//
// Times are milliseconds from any free-running uint32_t clock; wraparound is fine.
#pragma once

#include <stdbool.h>
#include <stdint.h>

#include "proto.h"

#define PAD_HOST_TIMEOUT_MS 3000u  // no state line for this long -> NO_HOST
#define PAD_TAP_DEBOUNCE_MS 300u   // ignore presses this soon after an accepted one
#define PAD_WAIT_SHOW_MS    500u   // unanswered request this old -> show "waiting"

#define PAD_DEFAULT_BL_LIVE    12
#define PAD_DEFAULT_BL_MUTED   80
#define PAD_DEFAULT_BL_NO_HOST 30  // also used for NO_MIC

typedef enum {
    PAD_NO_HOST = 0,
    PAD_LIVE,
    PAD_MUTED,
    PAD_NO_MIC,
} pad_state_t;

typedef enum {
    PAD_HOST_LIVE,
    PAD_HOST_MUTED,
    PAD_HOST_NO_MIC,
} pad_host_state_t;

// What the board should send in response to a touch event.
typedef enum {
    PAD_SEND_NONE = 0,
    PAD_SEND_TAP,      // "T"
    PAD_SEND_PRESS,    // "P"
    PAD_SEND_RELEASE,  // "R"
} pad_send_t;

typedef struct {
    pad_state_t state;
    int proto;                 // negotiated protocol version, 1 until a v2 handshake
    uint32_t last_host_ms;
    uint32_t last_press_ms;
    bool press_seen;
    bool press_open;           // an accepted v2 press still waiting for its release
    bool pending;              // a request (T or P) the host hasn't answered with an S line yet
    uint32_t pending_since_ms;
    int level;                 // 0..100, last L line
    uint8_t brightness[3];     // [0] live, [1] muted, [2] no host / no mic
    char name[PROTO_MAX_NAME + 1];
} pad_t;

// Starts in PAD_NO_HOST, protocol 1, default brightness, no name.
void pad_init(pad_t *pad);

// Host completed a handshake at this negotiated version.
void pad_on_hello(pad_t *pad, int version);

// Host reported its state (S0 / S1 / SX). Refreshes the heartbeat, answers any pending
// request, and clears the level when leaving LIVE.
// Returns true if the displayed state changed.
bool pad_on_host_state(pad_t *pad, pad_host_state_t host, uint32_t now_ms);

// Periodic check. Returns true if the state changed (the host timed out).
bool pad_tick(pad_t *pad, uint32_t now_ms);

// True while a request has gone unanswered for PAD_WAIT_SHOW_MS or more (tap feedback).
bool pad_waiting(const pad_t *pad, uint32_t now_ms);

// Finger down / finger up. Presses are dropped without a host or mic, and debounced.
// A release is reported only for a press that was accepted, so P/R always pair up.
// An accepted press starts a pending request (releases don't: in toggle mode the host
// sends nothing for a release).
pad_send_t pad_on_press(pad_t *pad, uint32_t now_ms);
pad_send_t pad_on_release(pad_t *pad);

// N line. Returns true if the name changed.
bool pad_set_name(pad_t *pad, const char *name);

// L line (clamped to 0..100).
void pad_set_level(pad_t *pad, int level);

// B line: which is 'L', 'M' or 'N'. Returns true if the backlight for the
// current state changed (so the caller should apply it now).
bool pad_set_brightness(pad_t *pad, char which, int percent);

// Backlight percent for the current state.
uint8_t pad_backlight(const pad_t *pad);
