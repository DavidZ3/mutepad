// Host-side unit tests for components/padcore. Run with test/host/run.ps1.
#include <stdio.h>
#include <string.h>

#include "pad.h"
#include "proto.h"

static int s_failures;
static int s_checks;

#define CHECK(cond)                                                        \
    do {                                                                   \
        s_checks++;                                                        \
        if (!(cond)) {                                                     \
            s_failures++;                                                  \
            printf("FAIL %s:%d: %s\n", __FILE__, __LINE__, #cond);         \
        }                                                                  \
    } while (0)

// Feed a whole string, return the last non-NONE message (or NONE).
static proto_msg_t feed_str(proto_parser_t *p, const char *s)
{
    proto_msg_t last = PROTO_NONE;
    for (; *s; s++) {
        proto_msg_t m = proto_feed(p, *s);
        if (m != PROTO_NONE) {
            last = m;
        }
    }
    return last;
}

static void test_proto_basic_lines(void)
{
    proto_parser_t p;
    proto_init(&p);
    CHECK(feed_str(&p, "HELLO\n") == PROTO_HELLO);
    CHECK(feed_str(&p, "S0\n") == PROTO_LIVE);
    CHECK(feed_str(&p, "S1\n") == PROTO_MUTED);
}

static void test_proto_crlf(void)
{
    proto_parser_t p;
    proto_init(&p);
    CHECK(feed_str(&p, "S1\r\n") == PROTO_MUTED);
    CHECK(feed_str(&p, "HELLO\r\n") == PROTO_HELLO);
}

static void test_proto_no_message_until_newline(void)
{
    proto_parser_t p;
    proto_init(&p);
    CHECK(proto_feed(&p, 'S') == PROTO_NONE);
    CHECK(proto_feed(&p, '1') == PROTO_NONE);
    CHECK(proto_feed(&p, '\n') == PROTO_MUTED);
}

static void test_proto_empty_lines_ignored(void)
{
    proto_parser_t p;
    proto_init(&p);
    CHECK(feed_str(&p, "\n\r\n\n") == PROTO_NONE);
}

static void test_proto_unknown_and_near_misses(void)
{
    proto_parser_t p;
    proto_init(&p);
    CHECK(feed_str(&p, "S2\n") == PROTO_UNKNOWN);
    CHECK(feed_str(&p, "s1\n") == PROTO_UNKNOWN);
    CHECK(feed_str(&p, "S1 \n") == PROTO_UNKNOWN);
    CHECK(feed_str(&p, "HELLOX\n") == PROTO_UNKNOWN);
    CHECK(feed_str(&p, "garbage\n") == PROTO_UNKNOWN);
    // parser recovers on the next line
    CHECK(feed_str(&p, "S0\n") == PROTO_LIVE);
}

static void test_proto_overflow_discards_line_then_recovers(void)
{
    proto_parser_t p;
    proto_init(&p);
    char longline[PROTO_MAX_LINE * 3 + 2];
    memset(longline, 'A', sizeof longline - 2);
    longline[sizeof longline - 2] = '\n';
    longline[sizeof longline - 1] = '\0';
    CHECK(feed_str(&p, longline) == PROTO_UNKNOWN);
    // An over-long line ending in "S1" must never be read as S1, whatever the padding
    // length (catches a parser that wraps or restarts its buffer when full).
    for (size_t pad = PROTO_MAX_LINE - 1; pad <= 2 * PROTO_MAX_LINE + 2; pad++) {
        char tricky[2 * PROTO_MAX_LINE + 8];
        memset(tricky, 'x', pad);
        strcpy(&tricky[pad], "S1\n");
        CHECK(feed_str(&p, tricky) == PROTO_UNKNOWN);
    }
    CHECK(feed_str(&p, "S1\n") == PROTO_MUTED);
}

static void test_proto_line_at_max_length_is_kept(void)
{
    proto_parser_t p;
    proto_init(&p);
    char line[PROTO_MAX_LINE + 2];
    memset(line, 'B', PROTO_MAX_LINE);
    line[PROTO_MAX_LINE] = '\n';
    line[PROTO_MAX_LINE + 1] = '\0';
    CHECK(feed_str(&p, line) == PROTO_UNKNOWN);  // unknown, but not an overflow
    CHECK(p.overflow == false);
}

static void test_proto_boot_noise_before_hello(void)
{
    // ROM banner bytes or a half line from before the host opened the port
    proto_parser_t p;
    proto_init(&p);
    CHECK(feed_str(&p, "\xff\xfe" "ESP-ROM:esp32s3\r\nHELLO\n") == PROTO_HELLO);
}

static void test_pad_starts_no_host(void)
{
    pad_t pad;
    pad_init(&pad);
    CHECK(pad.state == PAD_NO_HOST);
}

static void test_pad_host_state_changes(void)
{
    pad_t pad;
    pad_init(&pad);
    CHECK(pad_on_host_state(&pad, true, 100) == true);
    CHECK(pad.state == PAD_MUTED);
    CHECK(pad_on_host_state(&pad, true, 200) == false);  // heartbeat, no change
    CHECK(pad_on_host_state(&pad, false, 300) == true);
    CHECK(pad.state == PAD_LIVE);
}

static void test_pad_timeout(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, false, 1000);
    CHECK(pad_tick(&pad, 1000 + PAD_HOST_TIMEOUT_MS - 1) == false);
    CHECK(pad.state == PAD_LIVE);
    CHECK(pad_tick(&pad, 1000 + PAD_HOST_TIMEOUT_MS) == true);
    CHECK(pad.state == PAD_NO_HOST);
    CHECK(pad_tick(&pad, 1000 + PAD_HOST_TIMEOUT_MS + 500) == false);  // stays, no repeat change
}

static void test_pad_heartbeat_keeps_alive(void)
{
    pad_t pad;
    pad_init(&pad);
    uint32_t t = 0;
    for (int i = 0; i < 10; i++, t += 1000) {
        pad_on_host_state(&pad, true, t);
        CHECK(pad_tick(&pad, t + 999) == false);
    }
    CHECK(pad.state == PAD_MUTED);
}

static void test_pad_no_host_tick_is_quiet(void)
{
    pad_t pad;
    pad_init(&pad);
    CHECK(pad_tick(&pad, 0) == false);
    CHECK(pad_tick(&pad, 100000) == false);
}

static void test_pad_timeout_across_wraparound(void)
{
    pad_t pad;
    pad_init(&pad);
    uint32_t t = 0xFFFFFFFFu - 1000u;
    pad_on_host_state(&pad, true, t);
    CHECK(pad_tick(&pad, t + 2000u) == false);  // wrapped, only 2 s elapsed
    CHECK(pad.state == PAD_MUTED);
    CHECK(pad_tick(&pad, t + PAD_HOST_TIMEOUT_MS) == true);
}

static void test_pad_tap_ignored_without_host(void)
{
    pad_t pad;
    pad_init(&pad);
    CHECK(pad_on_tap(&pad, 100) == false);
    // and an ignored tap does not start a debounce window
    pad_on_host_state(&pad, false, 150);
    CHECK(pad_on_tap(&pad, 200) == true);
}

static void test_pad_tap_debounce(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, false, 0);
    CHECK(pad_on_tap(&pad, 100) == true);
    CHECK(pad_on_tap(&pad, 100 + PAD_TAP_DEBOUNCE_MS - 1) == false);
    CHECK(pad_on_tap(&pad, 100 + PAD_TAP_DEBOUNCE_MS) == true);
}

static void test_pad_tap_does_not_change_state(void)
{
    // host owns the state: a tap only requests a toggle
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, false, 0);
    pad_on_tap(&pad, 100);
    CHECK(pad.state == PAD_LIVE);
}

static void test_pad_first_tap_at_time_zero(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, true, 0);
    CHECK(pad_on_tap(&pad, 0) == true);
}

static void test_pad_tap_after_timeout_ignored(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, true, 0);
    pad_tick(&pad, PAD_HOST_TIMEOUT_MS);
    CHECK(pad_on_tap(&pad, PAD_HOST_TIMEOUT_MS + 10) == false);
}

int main(void)
{
    test_proto_basic_lines();
    test_proto_crlf();
    test_proto_no_message_until_newline();
    test_proto_empty_lines_ignored();
    test_proto_unknown_and_near_misses();
    test_proto_overflow_discards_line_then_recovers();
    test_proto_line_at_max_length_is_kept();
    test_proto_boot_noise_before_hello();

    test_pad_starts_no_host();
    test_pad_host_state_changes();
    test_pad_timeout();
    test_pad_heartbeat_keeps_alive();
    test_pad_no_host_tick_is_quiet();
    test_pad_timeout_across_wraparound();
    test_pad_tap_ignored_without_host();
    test_pad_tap_debounce();
    test_pad_tap_does_not_change_state();
    test_pad_first_tap_at_time_zero();
    test_pad_tap_after_timeout_ignored();

    printf("%d checks, %d failed\n", s_checks, s_failures);
    return s_failures ? 1 : 0;
}
