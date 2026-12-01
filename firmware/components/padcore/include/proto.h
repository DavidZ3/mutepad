// Line parser for the host -> board side of the mutepad serial protocol.
// Pure C, no ESP-IDF dependencies, so it is unit-tested on the PC.
//
// Host -> board lines: "HELLO", "S0" (live), "S1" (muted). LF or CRLF terminated.
// Board -> host lines are fixed strings, see PROTO_REPLY_* below.
#pragma once

#include <stdbool.h>
#include <stddef.h>

#define PROTO_MAX_LINE 31

#define PROTO_REPLY_HELLO "MUTEPAD v1\n"
#define PROTO_REPLY_TAP   "T\n"

typedef enum {
    PROTO_NONE = 0,  // no complete line yet (or an empty line)
    PROTO_HELLO,
    PROTO_LIVE,      // "S0"
    PROTO_MUTED,     // "S1"
    PROTO_UNKNOWN,   // any other line, including one that overflowed the buffer
} proto_msg_t;

typedef struct {
    char buf[PROTO_MAX_LINE + 1];
    size_t len;
    bool overflow;
} proto_parser_t;

void proto_init(proto_parser_t *p);

// Feed one received byte. Returns the message when this byte completes a line.
proto_msg_t proto_feed(proto_parser_t *p, char c);
