#include "proto.h"

#include <string.h>

void proto_init(proto_parser_t *p)
{
    p->len = 0;
    p->overflow = false;
}

static proto_msg_t classify(const char *line)
{
    if (strcmp(line, "S1") == 0) {
        return PROTO_MUTED;
    }
    if (strcmp(line, "S0") == 0) {
        return PROTO_LIVE;
    }
    if (strcmp(line, "HELLO") == 0) {
        return PROTO_HELLO;
    }
    return PROTO_UNKNOWN;
}

proto_msg_t proto_feed(proto_parser_t *p, char c)
{
    if (c == '\n') {
        proto_msg_t msg;
        if (p->overflow) {
            msg = PROTO_UNKNOWN;
        } else {
            size_t len = p->len;
            if (len > 0 && p->buf[len - 1] == '\r') {
                len--;
            }
            p->buf[len] = '\0';
            msg = (len == 0) ? PROTO_NONE : classify(p->buf);
        }
        proto_init(p);
        return msg;
    }

    if (p->overflow) {
        return PROTO_NONE;  // discard the rest of an over-long line
    }
    if (p->len >= PROTO_MAX_LINE) {
        p->overflow = true;
        return PROTO_NONE;
    }
    p->buf[p->len++] = c;
    return PROTO_NONE;
}
