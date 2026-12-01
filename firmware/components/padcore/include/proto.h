// Line parser and reply formatting for the mutepad serial protocol (docs/protocol.md).
// Pure C, no ESP-IDF dependencies, so it is unit-tested on the PC.
#pragma once

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#define PROTO_VERSION   3   // highest protocol version this firmware speaks
#define PROTO_MAX_LINE  79  // longest accepted line, without the terminator
#define PROTO_MAX_NAME  64  // longest mic name in an N line

#define PROTO_REPLY_HELLO_V1 "MUTEPAD v1\n"
#define PROTO_TAP     "T\n"  // v1: tap
#define PROTO_PRESS   "P\n"  // v2: finger down
#define PROTO_RELEASE "R\n"  // v2: finger up

typedef enum {
    PROTO_NONE = 0,   // no complete line yet (or an empty line)
    PROTO_HELLO,      // "HELLO" or "HELLO <n>": value = requested version (1 for bare HELLO)
    PROTO_LIVE,       // "S0"
    PROTO_MUTED,      // "S1"
    PROTO_NO_MIC,     // "SX"
    PROTO_NAME,       // "N<text>": text = name (may be empty), valid until the next feed
    PROTO_LEVEL,      // "L<0-100>": value = level
    PROTO_BRIGHTNESS, // "B<L|M|N><0-100>": which = 'L'/'M'/'N', value = percent
    PROTO_COLORS,     // v3 "C<L|M|N|X><RRGGBB><RRGGBB>": which, bg, fg
    PROTO_ROTATION,   // v3 "O<0-3>": value = quarter turns clockwise
    PROTO_CLIP,       // v3 "K"
    PROTO_CEILING,    // v3 "G<0-100>": value = highest level the mic can reach (mic level marker)
    PROTO_UNKNOWN,    // any other line, including one that overflowed the buffer
} proto_msg_t;

typedef struct {
    proto_msg_t type;
    int value;
    char which;
    const char *text;
    uint32_t bg;  // PROTO_COLORS
    uint32_t fg;
} proto_event_t;

typedef struct {
    char buf[PROTO_MAX_LINE + 1];
    size_t len;
    bool overflow;
} proto_parser_t;

void proto_init(proto_parser_t *p);

// Feed one received byte. When the byte completes a line, fills *ev and returns its type.
// Otherwise returns PROTO_NONE and leaves *ev untouched.
proto_msg_t proto_feed(proto_parser_t *p, char c, proto_event_t *ev);

// The version to speak after the host asked for `requested` (min of the two, at least 1).
int proto_negotiate(int requested);

// Handshake reply for a negotiated version, newline-terminated, into buf.
// v1: exactly "MUTEPAD v1\n". v2+: "MUTEPAD v<n> fw=<fw> board=<board>\n".
// Returns the length written, or 0 if it does not fit.
size_t proto_format_hello(char *buf, size_t size, int version, const char *fw, const char *board);

// Unsolicited boot announcement: "MUTEPAD boot fw=<fw> board=<board>\n". Returns length or 0.
size_t proto_format_boot(char *buf, size_t size, const char *fw, const char *board);
