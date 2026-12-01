#include "proto.h"

#include <stdio.h>
#include <string.h>

void proto_init(proto_parser_t *p)
{
    p->len = 0;
    p->overflow = false;
}

// Strict decimal: 1-3 digits, no sign, no leading zero unless the value is 0, value <= max.
static bool parse_uint(const char *s, int max, int *out)
{
    size_t n = strlen(s);
    if (n == 0 || n > 3 || (n > 1 && s[0] == '0')) {
        return false;
    }
    int v = 0;
    for (size_t i = 0; i < n; i++) {
        if (s[i] < '0' || s[i] > '9') {
            return false;
        }
        v = v * 10 + (s[i] - '0');
    }
    if (v > max) {
        return false;
    }
    *out = v;
    return true;
}

static bool is_printable(const char *s)
{
    for (; *s; s++) {
        if ((unsigned char)*s < 0x20 || (unsigned char)*s > 0x7E) {
            return false;
        }
    }
    return true;
}

static proto_msg_t classify(const char *line, proto_event_t *ev)
{
    ev->value = 0;
    ev->which = 0;
    ev->text = NULL;

    if (strcmp(line, "S1") == 0) {
        return PROTO_MUTED;
    }
    if (strcmp(line, "S0") == 0) {
        return PROTO_LIVE;
    }
    if (strcmp(line, "SX") == 0) {
        return PROTO_NO_MIC;
    }
    if (line[0] == 'L' && parse_uint(line + 1, 100, &ev->value)) {
        return PROTO_LEVEL;
    }
    if (line[0] == 'N') {
        const char *name = line + 1;
        if (strlen(name) <= PROTO_MAX_NAME && is_printable(name)) {
            ev->text = name;
            return PROTO_NAME;
        }
        return PROTO_UNKNOWN;
    }
    if (line[0] == 'B' && (line[1] == 'L' || line[1] == 'M' || line[1] == 'N') &&
        parse_uint(line + 2, 100, &ev->value)) {
        ev->which = line[1];
        return PROTO_BRIGHTNESS;
    }
    if (strcmp(line, "HELLO") == 0) {
        ev->value = 1;
        return PROTO_HELLO;
    }
    if (strncmp(line, "HELLO ", 6) == 0 && parse_uint(line + 6, 999, &ev->value) && ev->value >= 1) {
        return PROTO_HELLO;
    }
    return PROTO_UNKNOWN;
}

proto_msg_t proto_feed(proto_parser_t *p, char c, proto_event_t *ev)
{
    if (c == '\n') {
        proto_event_t tmp = {0};
        if (p->overflow) {
            tmp.type = PROTO_UNKNOWN;
        } else {
            size_t len = p->len;
            if (len > 0 && p->buf[len - 1] == '\r') {
                len--;
            }
            p->buf[len] = '\0';
            tmp.type = (len == 0) ? PROTO_NONE : classify(p->buf, &tmp);
        }
        p->len = 0;  // buf content stays readable via tmp.text until the next byte arrives
        p->overflow = false;
        if (tmp.type != PROTO_NONE) {
            *ev = tmp;
        }
        return tmp.type;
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

int proto_negotiate(int requested)
{
    if (requested < 1) {
        return 1;
    }
    return requested < PROTO_VERSION ? requested : PROTO_VERSION;
}

static size_t fit(int n, size_t size)
{
    return (n > 0 && (size_t)n < size) ? (size_t)n : 0;
}

size_t proto_format_hello(char *buf, size_t size, int version, const char *fw, const char *board)
{
    if (version <= 1) {
        return fit(snprintf(buf, size, "%s", PROTO_REPLY_HELLO_V1), size);
    }
    return fit(snprintf(buf, size, "MUTEPAD v%d fw=%s board=%s\n", version, fw, board), size);
}

size_t proto_format_boot(char *buf, size_t size, const char *fw, const char *board)
{
    return fit(snprintf(buf, size, "MUTEPAD boot fw=%s board=%s\n", fw, board), size);
}
