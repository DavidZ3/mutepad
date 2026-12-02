// Host-side unit tests for components/padcore. Run with test/host/run.ps1.
#include <stdio.h>
#include <string.h>

#include "pad.h"
#include "proto.h"
#include "scene.h"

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

// Feed a whole string; return the last non-NONE message (or NONE) and its event.
// ev->text points into the parser buffer and is valid until the next feed.
static proto_msg_t feed_ev(proto_parser_t *p, const char *s, proto_event_t *ev)
{
    proto_msg_t last = PROTO_NONE;
    for (; *s; s++) {
        proto_msg_t m = proto_feed(p, *s, ev);
        if (m != PROTO_NONE) {
            last = m;
        }
    }
    return last;
}

static proto_msg_t feed_str(proto_parser_t *p, const char *s)
{
    proto_event_t ev;
    return feed_ev(p, s, &ev);
}

/* ---------- parser: v1 behaviour (must not change) ---------- */

static void test_proto_v1_lines(void)
{
    proto_parser_t p;
    proto_event_t ev;
    proto_init(&p);
    CHECK(feed_ev(&p, "HELLO\n", &ev) == PROTO_HELLO);
    CHECK(ev.value == 1);
    CHECK(feed_str(&p, "S0\n") == PROTO_LIVE);
    CHECK(feed_str(&p, "S1\n") == PROTO_MUTED);
}

static void test_proto_crlf(void)
{
    proto_parser_t p;
    proto_init(&p);
    CHECK(feed_str(&p, "S1\r\n") == PROTO_MUTED);
    CHECK(feed_str(&p, "HELLO 2\r\n") == PROTO_HELLO);
}

static void test_proto_no_message_until_newline(void)
{
    proto_parser_t p;
    proto_event_t ev;
    proto_init(&p);
    CHECK(proto_feed(&p, 'S', &ev) == PROTO_NONE);
    CHECK(proto_feed(&p, '1', &ev) == PROTO_NONE);
    CHECK(proto_feed(&p, '\n', &ev) == PROTO_MUTED);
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
    const char *bad[] = {
        "S2\n", "s1\n", "S1 \n", "HELLOX\n", "garbage\n", "Sx\n", "SX \n",
        "HELLO 0\n", "HELLO -1\n", "HELLO  2\n", "HELLO 02\n", "HELLO 1000\n", "HELLO two\n", "hello 2\n",
        "L\n", "L101\n", "L-1\n", "L05\n", "L 5\n", "L5x\n", "l5\n",
        "B\n", "BL\n", "BX50\n", "BL101\n", "Bl50\n", "BL 5\n", "BL05\n",
        "T\n", "P\n", "R\n",  // board->host lines are not host commands
    };
    for (size_t i = 0; i < sizeof bad / sizeof bad[0]; i++) {
        CHECK(feed_str(&p, bad[i]) == PROTO_UNKNOWN);
    }
    CHECK(feed_str(&p, "S0\n") == PROTO_LIVE);  // recovers on the next line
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
    proto_event_t ev;
    proto_init(&p);
    // An N line of exactly PROTO_MAX_LINE characters would be N + 78 chars (> 64), so use a
    // max-length unknown line to check the boundary, then a max-length name.
    char line[PROTO_MAX_LINE + 2];
    memset(line, 'Q', PROTO_MAX_LINE);
    line[PROTO_MAX_LINE] = '\n';
    line[PROTO_MAX_LINE + 1] = '\0';
    CHECK(feed_str(&p, line) == PROTO_UNKNOWN);
    CHECK(p.overflow == false);

    char name[PROTO_MAX_NAME + 3];
    name[0] = 'N';
    memset(name + 1, 'n', PROTO_MAX_NAME);
    name[PROTO_MAX_NAME + 1] = '\n';
    name[PROTO_MAX_NAME + 2] = '\0';
    CHECK(feed_ev(&p, name, &ev) == PROTO_NAME);
    CHECK(strlen(ev.text) == PROTO_MAX_NAME);
}

static void test_proto_boot_noise_before_hello(void)
{
    proto_parser_t p;
    proto_event_t ev;
    proto_init(&p);
    CHECK(feed_ev(&p, "\xff\xfe" "ESP-ROM:esp32s3\r\nHELLO 2\n", &ev) == PROTO_HELLO);
    CHECK(ev.value == 2);
}

/* ---------- parser: v2 lines ---------- */

static void test_proto_hello_versions(void)
{
    proto_parser_t p;
    proto_event_t ev;
    proto_init(&p);
    CHECK(feed_ev(&p, "HELLO 2\n", &ev) == PROTO_HELLO && ev.value == 2);
    CHECK(feed_ev(&p, "HELLO 1\n", &ev) == PROTO_HELLO && ev.value == 1);
    CHECK(feed_ev(&p, "HELLO 3\n", &ev) == PROTO_HELLO && ev.value == 3);
    CHECK(feed_ev(&p, "HELLO 999\n", &ev) == PROTO_HELLO && ev.value == 999);
}

static void test_proto_no_mic(void)
{
    proto_parser_t p;
    proto_init(&p);
    CHECK(feed_str(&p, "SX\n") == PROTO_NO_MIC);
}

static void test_proto_level(void)
{
    proto_parser_t p;
    proto_event_t ev;
    proto_init(&p);
    CHECK(feed_ev(&p, "L0\n", &ev) == PROTO_LEVEL && ev.value == 0);
    CHECK(feed_ev(&p, "L7\n", &ev) == PROTO_LEVEL && ev.value == 7);
    CHECK(feed_ev(&p, "L42\n", &ev) == PROTO_LEVEL && ev.value == 42);
    CHECK(feed_ev(&p, "L100\n", &ev) == PROTO_LEVEL && ev.value == 100);
}

static void test_proto_brightness(void)
{
    proto_parser_t p;
    proto_event_t ev;
    proto_init(&p);
    CHECK(feed_ev(&p, "BL12\n", &ev) == PROTO_BRIGHTNESS && ev.which == 'L' && ev.value == 12);
    CHECK(feed_ev(&p, "BM100\n", &ev) == PROTO_BRIGHTNESS && ev.which == 'M' && ev.value == 100);
    CHECK(feed_ev(&p, "BN0\n", &ev) == PROTO_BRIGHTNESS && ev.which == 'N' && ev.value == 0);
}

static void test_proto_name(void)
{
    proto_parser_t p;
    proto_event_t ev;
    proto_init(&p);
    CHECK(feed_ev(&p, "NMicrophone (2- USB Audio CODEC )\n", &ev) == PROTO_NAME);
    CHECK(strcmp(ev.text, "Microphone (2- USB Audio CODEC )") == 0);
    CHECK(feed_ev(&p, "N\n", &ev) == PROTO_NAME);
    CHECK(strcmp(ev.text, "") == 0);
    CHECK(feed_ev(&p, "N  leading spaces kept\r\n", &ev) == PROTO_NAME);
    CHECK(strcmp(ev.text, "  leading spaces kept") == 0);
}

static void test_proto_name_rejects_bad_input(void)
{
    proto_parser_t p;
    proto_init(&p);
    char toolong[PROTO_MAX_NAME + 4];
    toolong[0] = 'N';
    memset(toolong + 1, 'n', PROTO_MAX_NAME + 1);
    toolong[PROTO_MAX_NAME + 2] = '\n';
    toolong[PROTO_MAX_NAME + 3] = '\0';
    CHECK(feed_str(&p, toolong) == PROTO_UNKNOWN);
    CHECK(feed_str(&p, "NMicro\xc3\xa9phone\n") == PROTO_UNKNOWN);  // UTF-8, not ASCII
    CHECK(feed_str(&p, "NTab\there\n") == PROTO_UNKNOWN);
}

static void test_proto_event_untouched_without_message(void)
{
    proto_parser_t p;
    proto_event_t ev = {.type = PROTO_LEVEL, .value = 55};
    proto_init(&p);
    CHECK(proto_feed(&p, 'S', &ev) == PROTO_NONE);  // partial line
    CHECK(ev.type == PROTO_LEVEL && ev.value == 55);
    proto_init(&p);
    CHECK(feed_ev(&p, "\n\r\n", &ev) == PROTO_NONE);  // empty lines
    CHECK(ev.type == PROTO_LEVEL && ev.value == 55);
}

/* ---------- negotiation and replies ---------- */

static void test_proto_negotiate(void)
{
    CHECK(proto_negotiate(1) == 1);
    CHECK(proto_negotiate(2) == 2);
    CHECK(proto_negotiate(3) == 3);
    CHECK(proto_negotiate(4) == PROTO_VERSION);
    CHECK(proto_negotiate(999) == PROTO_VERSION);
    CHECK(proto_negotiate(0) == 1);
}

static void test_proto_format_hello(void)
{
    char buf[96];
    CHECK(proto_format_hello(buf, sizeof buf, 1, "2.0.0", "ws-s3-lcd-1.28") > 0);
    CHECK(strcmp(buf, "MUTEPAD v1\n") == 0);  // exactly what a v1 host accepts
    CHECK(proto_format_hello(buf, sizeof buf, 2, "2.0.0", "ws-s3-lcd-1.28") > 0);
    CHECK(strcmp(buf, "MUTEPAD v2 fw=2.0.0 board=ws-s3-lcd-1.28\n") == 0);
    CHECK(proto_format_hello(buf, 10, 2, "2.0.0", "ws-s3-lcd-1.28") == 0);  // does not fit
}

static void test_proto_format_boot(void)
{
    char buf[96];
    size_t n = proto_format_boot(buf, sizeof buf, "2.0.0", "ws-s3-lcd-1.28");
    CHECK(n == strlen(buf));
    CHECK(strcmp(buf, "MUTEPAD boot fw=2.0.0 board=ws-s3-lcd-1.28\n") == 0);
    CHECK(strncmp(buf, "MUTEPAD v", 9) != 0);  // never mistaken for a handshake reply
}

/* ---------- pad state ---------- */

static void test_pad_starts_no_host_v1(void)
{
    pad_t pad;
    pad_init(&pad);
    CHECK(pad.state == PAD_NO_HOST);
    CHECK(pad.proto == 1);
    CHECK(pad.name[0] == '\0');
    CHECK(pad_backlight(&pad) == PAD_DEFAULT_BL_NO_HOST);
}

static void test_pad_host_state_changes(void)
{
    pad_t pad;
    pad_init(&pad);
    CHECK(pad_on_host_state(&pad, PAD_HOST_MUTED, 100) == true);
    CHECK(pad.state == PAD_MUTED);
    CHECK(pad_on_host_state(&pad, PAD_HOST_MUTED, 200) == false);  // heartbeat, no change
    CHECK(pad_on_host_state(&pad, PAD_HOST_LIVE, 300) == true);
    CHECK(pad.state == PAD_LIVE);
    CHECK(pad_on_host_state(&pad, PAD_HOST_NO_MIC, 400) == true);
    CHECK(pad.state == PAD_NO_MIC);
}

static void test_pad_timeout(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 1000);
    pad_set_level(&pad, 60);
    CHECK(pad_tick(&pad, 1000 + PAD_HOST_TIMEOUT_MS - 1) == false);
    CHECK(pad.state == PAD_LIVE);
    CHECK(pad_tick(&pad, 1000 + PAD_HOST_TIMEOUT_MS) == true);
    CHECK(pad.state == PAD_NO_HOST);
    CHECK(pad.level == 0);
    CHECK(pad_tick(&pad, 1000 + PAD_HOST_TIMEOUT_MS + 500) == false);
}

static void test_pad_no_mic_is_a_heartbeat_and_times_out(void)
{
    pad_t pad;
    pad_init(&pad);
    uint32_t t = 0;
    for (int i = 0; i < 10; i++, t += 1000) {
        pad_on_host_state(&pad, PAD_HOST_NO_MIC, t);
        CHECK(pad_tick(&pad, t + 999) == false);
    }
    CHECK(pad.state == PAD_NO_MIC);
    CHECK(pad_tick(&pad, t - 1000 + PAD_HOST_TIMEOUT_MS) == true);
    CHECK(pad.state == PAD_NO_HOST);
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
    pad_on_host_state(&pad, PAD_HOST_MUTED, t);
    CHECK(pad_tick(&pad, t + 2000u) == false);
    CHECK(pad.state == PAD_MUTED);
    CHECK(pad_tick(&pad, t + PAD_HOST_TIMEOUT_MS) == true);
}

static void test_pad_v1_press_sends_tap_and_no_release(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_hello(&pad, 1);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    CHECK(pad_on_press(&pad, 100) == PAD_SEND_TAP);
    CHECK(pad_on_release(&pad) == PAD_SEND_NONE);
}

static void test_pad_boot_default_is_v1(void)
{
    // a pad that rebooted under a running v2 host still talks v1 until the next handshake
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    CHECK(pad_on_press(&pad, 100) == PAD_SEND_TAP);
}

static void test_pad_v2_press_release_pair(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_hello(&pad, 2);
    pad_on_host_state(&pad, PAD_HOST_MUTED, 0);
    CHECK(pad_on_press(&pad, 100) == PAD_SEND_PRESS);
    CHECK(pad_on_release(&pad) == PAD_SEND_RELEASE);
    CHECK(pad_on_release(&pad) == PAD_SEND_NONE);  // only one release per press
}

static void test_pad_v2_debounced_press_drops_its_release(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_hello(&pad, 2);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    CHECK(pad_on_press(&pad, 100) == PAD_SEND_PRESS);
    CHECK(pad_on_release(&pad) == PAD_SEND_RELEASE);
    CHECK(pad_on_press(&pad, 100 + PAD_TAP_DEBOUNCE_MS - 1) == PAD_SEND_NONE);
    CHECK(pad_on_release(&pad) == PAD_SEND_NONE);
    CHECK(pad_on_press(&pad, 100 + PAD_TAP_DEBOUNCE_MS) == PAD_SEND_PRESS);
}

static void test_pad_v2_hold_keeps_release_after_host_loss(void)
{
    // push-to-talk: the host must always get the release, even if it went quiet meanwhile
    pad_t pad;
    pad_init(&pad);
    pad_on_hello(&pad, 2);
    pad_on_host_state(&pad, PAD_HOST_MUTED, 0);
    CHECK(pad_on_press(&pad, 100) == PAD_SEND_PRESS);
    pad_tick(&pad, PAD_HOST_TIMEOUT_MS + 10);
    CHECK(pad.state == PAD_NO_HOST);
    CHECK(pad_on_release(&pad) == PAD_SEND_RELEASE);
}

static void test_pad_new_handshake_cancels_open_press(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_hello(&pad, 2);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    CHECK(pad_on_press(&pad, 100) == PAD_SEND_PRESS);
    pad_on_hello(&pad, 2);  // host reconnected mid-hold
    CHECK(pad_on_release(&pad) == PAD_SEND_NONE);
}

static void test_pad_press_ignored_without_host_or_mic(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_hello(&pad, 2);
    CHECK(pad_on_press(&pad, 100) == PAD_SEND_NONE);
    CHECK(pad_on_release(&pad) == PAD_SEND_NONE);
    pad_on_host_state(&pad, PAD_HOST_NO_MIC, 150);
    CHECK(pad_on_press(&pad, 200) == PAD_SEND_NONE);
    CHECK(pad_on_release(&pad) == PAD_SEND_NONE);
    // ignored presses do not start a debounce window
    pad_on_host_state(&pad, PAD_HOST_LIVE, 250);
    CHECK(pad_on_press(&pad, 260) == PAD_SEND_PRESS);
}

static void test_pad_press_does_not_change_state(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_hello(&pad, 2);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    pad_on_press(&pad, 100);
    pad_on_release(&pad);
    CHECK(pad.state == PAD_LIVE);
}

static void test_pad_first_press_at_time_zero(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, PAD_HOST_MUTED, 0);
    CHECK(pad_on_press(&pad, 0) == PAD_SEND_TAP);
}

static void test_pad_name(void)
{
    pad_t pad;
    pad_init(&pad);
    CHECK(pad_set_name(&pad, "USB Audio CODEC") == true);
    CHECK(strcmp(pad.name, "USB Audio CODEC") == 0);
    CHECK(pad_set_name(&pad, "USB Audio CODEC") == false);
    CHECK(pad_set_name(&pad, "") == true);
    CHECK(pad.name[0] == '\0');
}

static void test_pad_level_clamped(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_set_level(&pad, 42);
    CHECK(pad.level == 42);
    pad_set_level(&pad, 150);
    CHECK(pad.level == 100);
    pad_set_level(&pad, -3);
    CHECK(pad.level == 0);
}

static void test_pad_brightness_per_state(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    CHECK(pad_backlight(&pad) == PAD_DEFAULT_BL_LIVE);
    CHECK(pad_set_brightness(&pad, 'M', 90) == false);  // not the current state
    CHECK(pad_set_brightness(&pad, 'L', 20) == true);
    CHECK(pad_backlight(&pad) == 20);
    CHECK(pad_set_brightness(&pad, 'L', 20) == false);  // unchanged
    pad_on_host_state(&pad, PAD_HOST_MUTED, 10);
    CHECK(pad_backlight(&pad) == 90);
    pad_on_host_state(&pad, PAD_HOST_NO_MIC, 20);
    CHECK(pad_set_brightness(&pad, 'N', 40) == true);  // NO MIC shares the NO HOST value
    CHECK(pad_backlight(&pad) == 40);
    CHECK(pad_set_brightness(&pad, 'Z', 50) == false);
}

/* ---------- tap feedback: pending / waiting ---------- */

static void test_pad_answered_request_never_shows_waiting(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_hello(&pad, 2);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    pad_on_press(&pad, 1000);
    CHECK(pad.pending == true);
    CHECK(pad_waiting(&pad, 1000 + PAD_WAIT_SHOW_MS - 1) == false);
    pad_on_host_state(&pad, PAD_HOST_MUTED, 1030);  // host answered
    CHECK(pad.pending == false);
    CHECK(pad_waiting(&pad, 1000 + PAD_WAIT_SHOW_MS + 100) == false);
}

static void test_pad_unanswered_request_shows_waiting_after_500ms(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    pad_on_press(&pad, 1000);  // v1: T
    CHECK(pad_waiting(&pad, 1000 + PAD_WAIT_SHOW_MS - 1) == false);
    CHECK(pad_waiting(&pad, 1000 + PAD_WAIT_SHOW_MS) == true);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 1000 + PAD_WAIT_SHOW_MS + 50);  // even an unchanged S answers
    CHECK(pad_waiting(&pad, 1000 + PAD_WAIT_SHOW_MS + 60) == false);
}

static void test_pad_release_does_not_start_pending(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_hello(&pad, 2);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    pad_on_press(&pad, 1000);
    pad_on_host_state(&pad, PAD_HOST_MUTED, 1020);
    pad_on_release(&pad);  // toggle mode: host sends nothing for R
    CHECK(pad.pending == false);
    CHECK(pad_waiting(&pad, 5000) == false);
}

static void test_pad_ignored_or_debounced_press_starts_no_pending(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_press(&pad, 100);  // no host
    CHECK(pad.pending == false);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 200);
    pad_on_press(&pad, 300);
    pad_on_host_state(&pad, PAD_HOST_MUTED, 320);
    pad_on_press(&pad, 400);  // debounced (< 300 ms after 300)
    CHECK(pad.pending == false);
}

static void test_pad_pending_keeps_oldest_start(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    pad_on_press(&pad, 1000);
    pad_on_press(&pad, 1400);  // second unanswered request
    CHECK(pad_waiting(&pad, 1000 + PAD_WAIT_SHOW_MS) == true);
}

static void test_pad_timeout_clears_pending(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    pad_on_press(&pad, 1000);
    pad_tick(&pad, PAD_HOST_TIMEOUT_MS + 10);
    CHECK(pad.state == PAD_NO_HOST);
    CHECK(pad_waiting(&pad, PAD_HOST_TIMEOUT_MS + 20) == false);
}

static void test_pad_waiting_across_wraparound(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0xFFFFFF00u);
    pad_on_press(&pad, 0xFFFFFF00u);
    CHECK(pad_waiting(&pad, 0xFFFFFF00u + 100u) == false);
    CHECK(pad_waiting(&pad, 0xFFFFFF00u + PAD_WAIT_SHOW_MS) == true);
}

static void test_pad_level_cleared_when_leaving_live(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    pad_set_level(&pad, 70);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 10);
    CHECK(pad.level == 70);  // still live: kept
    pad_on_host_state(&pad, PAD_HOST_MUTED, 20);
    CHECK(pad.level == 0);
    pad_set_level(&pad, 40);  // stale L arriving after the change
    pad_on_host_state(&pad, PAD_HOST_NO_MIC, 30);
    CHECK(pad.level == 0);
}

/* ---------- v3: colours, rotation, clip ---------- */

static void test_proto_v3_lines(void)
{
    proto_parser_t p;
    proto_event_t ev;
    proto_init(&p);
    CHECK(feed_ev(&p, "CL1E7B34FFFFFF\n", &ev) == PROTO_COLORS);
    CHECK(ev.which == 'L' && ev.bg == 0x1E7B34u && ev.fg == 0xFFFFFFu);
    CHECK(feed_ev(&p, "CXabcdef012345\r\n", &ev) == PROTO_COLORS);
    CHECK(ev.which == 'X' && ev.bg == 0xABCDEFu && ev.fg == 0x012345u);
    CHECK(feed_ev(&p, "O0\n", &ev) == PROTO_ROTATION && ev.value == 0);
    CHECK(feed_ev(&p, "O3\n", &ev) == PROTO_ROTATION && ev.value == 3);
    CHECK(feed_ev(&p, "K\n", &ev) == PROTO_CLIP);
}

static void test_proto_v3_rejects(void)
{
    proto_parser_t p;
    proto_init(&p);
    const char *bad[] = {
        "CL1E7B34FFFFF\n",    // 11 hex digits
        "CL1E7B34FFFFFF0\n",  // 13
        "CQ1E7B34FFFFFF\n",   // unknown screen
        "Cl1E7B34FFFFFF\n",   // lower-case screen letter
        "CL1E7B3GFFFFFF\n",   // not hex
        "CL 1E7B34FFFFFF\n",
        "O4\n", "O\n", "O-1\n", "O01\n", "o1\n",
        "K1\n", "k\n", "KK\n",
        "G\n", "G101\n", "G-1\n", "G5x\n", "g50\n",
    };
    for (size_t i = 0; i < sizeof bad / sizeof bad[0]; i++) {
        CHECK(feed_str(&p, bad[i]) == PROTO_UNKNOWN);
    }
}

static void test_proto_negotiates_v4(void)
{
    CHECK(PROTO_VERSION == 4);
    CHECK(proto_negotiate(4) == 4);
    CHECK(proto_negotiate(3) == 3);
    CHECK(proto_negotiate(2) == 2);
    CHECK(proto_negotiate(9) == 4);
    char buf[96];
    CHECK(proto_format_hello(buf, sizeof buf, 4, "3.1.0", "ws-s3-lcd-1.28") > 0);
    CHECK(strcmp(buf, "MUTEPAD v4 fw=3.1.0 board=ws-s3-lcd-1.28\n") == 0);
}

static void test_pad_v3_hello_keeps_press_release(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_hello(&pad, 3);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    CHECK(pad_on_press(&pad, 100) == PAD_SEND_PRESS);
    CHECK(pad_on_release(&pad) == PAD_SEND_RELEASE);
}

static void test_pad_default_colors_are_classic(void)
{
    pad_t pad;
    pad_init(&pad);
    CHECK(pad.bg[PAD_LIVE] == PAD_DEFAULT_BG_LIVE && pad.fg[PAD_LIVE] == PAD_DEFAULT_FG_LIVE);
    CHECK(pad.bg[PAD_MUTED] == PAD_DEFAULT_BG_MUTED);
    CHECK(pad.bg[PAD_NO_HOST] == PAD_DEFAULT_BG_NO_HOST);
    CHECK(pad.bg[PAD_NO_MIC] == PAD_DEFAULT_BG_NO_MIC);
}

static void test_pad_set_colors(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    CHECK(pad_set_colors(&pad, 'M', 0x111111, 0x222222) == false);  // not the current screen
    CHECK(pad.bg[PAD_MUTED] == 0x111111u && pad.fg[PAD_MUTED] == 0x222222u);
    CHECK(pad_set_colors(&pad, 'L', 0x0000FF, 0xFFFF00) == true);   // current screen: redraw
    CHECK(pad_set_colors(&pad, 'L', 0x0000FF, 0xFFFF00) == false);  // unchanged
    CHECK(pad_set_colors(&pad, 'X', 0x333333, 0x444444) == false);
    CHECK(pad.bg[PAD_NO_MIC] == 0x333333u);
    CHECK(pad_set_colors(&pad, 'N', 0x555555, 0x666666) == false);
    CHECK(pad.bg[PAD_NO_HOST] == 0x555555u);
    CHECK(pad_set_colors(&pad, 'Z', 1, 2) == false);
    CHECK(pad_set_colors(&pad, 'L', 0xFF0000FF, 0x1000000) == true);  // masked to 24 bits
    CHECK(pad.bg[PAD_LIVE] == 0x0000FFu && pad.fg[PAD_LIVE] == 0x000000u);
}

static void test_pad_rotation(void)
{
    pad_t pad;
    pad_init(&pad);
    CHECK(pad.rotation == 0);
    CHECK(pad_set_rotation(&pad, 1) == true);
    CHECK(pad_set_rotation(&pad, 1) == false);
    CHECK(pad_set_rotation(&pad, 4) == false);
    CHECK(pad_set_rotation(&pad, -1) == false);
    CHECK(pad.rotation == 1);
    CHECK(pad_set_rotation(&pad, 0) == true);
}

static void test_pad_peak_hold_then_fall(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    CHECK(pad.peak == 0);

    pad_set_level(&pad, 80);
    CHECK(pad_update_peak(&pad, 1000) == true);
    CHECK(pad.peak == 80);

    pad_set_level(&pad, 20);  // the bar falls; the peak holds
    CHECK(pad_update_peak(&pad, 1500) == false);
    CHECK(pad_update_peak(&pad, 2000) == false);  // the hold ends here
    CHECK(pad.peak == 80);

    CHECK(pad_update_peak(&pad, 2500) == true);  // 0.5 s at 60/s
    CHECK(pad.peak == 50);
    for (uint32_t t = 2510; t <= 2900; t += 10) {  // called often: same rate
        pad_update_peak(&pad, t);
    }
    CHECK(pad.peak >= 25 && pad.peak <= 27);  // 0.9 s of falling: 80 - 54
    pad_update_peak(&pad, 5000);
    CHECK(pad.peak == 20);  // never below the level
}

static void test_pad_peak_new_peak_restarts_hold(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    pad_set_level(&pad, 50);
    pad_update_peak(&pad, 0);
    pad_set_level(&pad, 10);
    pad_update_peak(&pad, 1500);  // 0.5 s past the hold: 50 - 30
    CHECK(pad.peak == 20);
    pad_set_level(&pad, 60);      // louder than the falling peak
    CHECK(pad_update_peak(&pad, 1600) == true);
    CHECK(pad.peak == 60);
    pad_set_level(&pad, 0);
    CHECK(pad_update_peak(&pad, 2599) == false);  // held again for a full second
    CHECK(pad.peak == 60);
}

static void test_pad_peak_cleared_outside_live(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    pad_set_level(&pad, 70);
    pad_update_peak(&pad, 0);
    pad_on_host_state(&pad, PAD_HOST_MUTED, 100);
    CHECK(pad_update_peak(&pad, 100) == true);
    CHECK(pad.peak == 0);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 200);
    CHECK(pad_update_peak(&pad, 200) == false);  // the level was cleared too
    CHECK(pad.peak == 0);
}

static void test_pad_clip_holds_then_expires(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    CHECK(pad_clip_active(&pad, 0) == false);
    CHECK(pad_on_clip(&pad, 1000) == true);   // turned on: show it
    CHECK(pad_clip_active(&pad, 1000 + PAD_CLIP_HOLD_MS - 1) == true);
    CHECK(pad_on_clip(&pad, 1500) == false);  // already showing: just extends
    CHECK(pad_clip_active(&pad, 1000 + PAD_CLIP_HOLD_MS + 100) == true);
    CHECK(pad_clip_active(&pad, 1500 + PAD_CLIP_HOLD_MS) == false);
    CHECK(pad_on_clip(&pad, 1500 + PAD_CLIP_HOLD_MS) == true);  // a new burst shows again
}

static void test_pad_clip_only_in_live(void)
{
    pad_t pad;
    pad_init(&pad);
    CHECK(pad_on_clip(&pad, 100) == false);  // no host
    pad_on_host_state(&pad, PAD_HOST_MUTED, 200);
    CHECK(pad_on_clip(&pad, 300) == false);
    CHECK(pad_clip_active(&pad, 310) == false);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 400);
    CHECK(pad_on_clip(&pad, 500) == true);
    pad_on_host_state(&pad, PAD_HOST_MUTED, 600);  // muting clears it at once
    CHECK(pad_clip_active(&pad, 610) == false);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 700);
    CHECK(pad_clip_active(&pad, 710) == false);    // and it doesn't come back on unmute
}

static void test_pad_clip_cleared_by_host_timeout(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    pad_on_clip(&pad, 2900);
    pad_tick(&pad, PAD_HOST_TIMEOUT_MS);
    CHECK(pad.state == PAD_NO_HOST);
    CHECK(pad_clip_active(&pad, PAD_HOST_TIMEOUT_MS + 1) == false);
}

static void test_pad_clip_across_wraparound(void)
{
    pad_t pad;
    pad_init(&pad);
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0xFFFFFF00u);
    pad_on_clip(&pad, 0xFFFFFF00u);
    CHECK(pad_clip_active(&pad, 0xFFFFFF00u + 1000u) == true);  // wrapped past 0
    CHECK(pad_clip_active(&pad, 0xFFFFFF00u + PAD_CLIP_HOLD_MS) == false);
}

/* ---------- v4: scenes ---------- */

static void test_proto_v4_scene_line(void)
{
    proto_parser_t p;
    proto_event_t ev;
    proto_init(&p);
    CHECK(feed_ev(&p, "A1\n", &ev) == PROTO_SCENE && ev.value == 1);
    CHECK(feed_ev(&p, "A0\r\n", &ev) == PROTO_SCENE && ev.value == 0);
    CHECK(feed_ev(&p, "A9\n", &ev) == PROTO_SCENE && ev.value == 9);
    const char *bad[] = {"A\n", "A10\n", "A-1\n", "a1\n", "Ax\n", "A 1\n"};
    for (size_t i = 0; i < sizeof bad / sizeof bad[0]; i++) {
        CHECK(feed_str(&p, bad[i]) == PROTO_UNKNOWN);
    }
}

static void test_pad_scene(void)
{
    pad_t pad;
    pad_init(&pad);
    CHECK(pad.scene == SCENE_NONE);
    pad_on_hello(&pad, 4);
    CHECK(pad_set_scene(&pad, SCENE_MIKU) == true);
    CHECK(pad_set_scene(&pad, SCENE_MIKU) == false);
    CHECK(pad_scene_active(&pad) == false);  // NO HOST keeps its own screen
    pad_on_host_state(&pad, PAD_HOST_LIVE, 0);
    CHECK(pad_scene_active(&pad) == true);
    pad_on_host_state(&pad, PAD_HOST_MUTED, 10);
    CHECK(pad_scene_active(&pad) == true);
    pad_on_host_state(&pad, PAD_HOST_NO_MIC, 20);
    CHECK(pad_scene_active(&pad) == false);  // so does NO MIC
    CHECK(pad_set_scene(&pad, 7) == true);   // unknown id: none
    CHECK(pad.scene == SCENE_NONE);
    pad_set_scene(&pad, SCENE_MIKU);
    pad_on_hello(&pad, 3);                   // a new host has to ask again
    CHECK(pad.scene == SCENE_NONE);
}

static int count_colour(const scene_t *s, uint8_t c)
{
    int n = 0;
    for (int k = 0; k < SCENE_SIZE * SCENE_SIZE; k++) {
        n += s->px[k] == c;
    }
    return n;
}

static uint8_t at(const scene_t *s, int x, int y)
{
    return s->px[y * SCENE_SIZE + x];
}

static void test_scene_deterministic(void)
{
    static scene_t a, b;
    scene_init(&a, 42);
    scene_init(&b, 42);
    for (int i = 0; i < 200; i++) {
        const bool live = (i / 50) % 2 == 0;
        scene_step(&a, live, i % 101);
        scene_step(&b, live, i % 101);
    }
    CHECK(memcmp(a.px, b.px, sizeof a.px) == 0);
}

static void test_scene_palette_in_range(void)
{
    static scene_t s;
    scene_init(&s, 1);
    bool ok = true;
    for (int i = 0; i < 300; i++) {
        scene_step(&s, i % 120 < 80, (i * 37) % 101);
        for (int k = 0; k < SCENE_SIZE * SCENE_SIZE; k++) {
            ok = ok && s.px[k] < SCENE_PALETTE_SIZE;
        }
    }
    CHECK(ok);
}

static void test_scene_draws_miku(void)
{
    static scene_t s;
    scene_init(&s, 7);
    scene_step(&s, true, 0);
    CHECK(count_colour(&s, SCENE_HAIR) > 400);     // twin tails and head
    CHECK(count_colour(&s, SCENE_SKIN) > 150);     // face
    CHECK(count_colour(&s, SCENE_OL_HAIR) > 100);  // outlined
    CHECK(count_colour(&s, SCENE_RED) > 30);       // Santa hat and scarf
    CHECK(count_colour(&s, SCENE_GROUND) > 300);   // snow on the ground
    CHECK(at(&s, 40, 36) == SCENE_SKIN);           // her face is in the middle
}

static void test_scene_live_dances_muted_shushes(void)
{
    static scene_t s;
    scene_init(&s, 3);
    scene_step(&s, true, 50);
    CHECK(count_colour(&s, SCENE_IRIS_DARK) > 10);  // eyes open
    scene_step(&s, false, 0);
    CHECK(count_colour(&s, SCENE_IRIS_DARK) == 0);  // eyes closed
    CHECK(at(&s, 38, 39) == SCENE_SKIN && at(&s, 38, 41) == SCENE_SKIN);  // finger over her lips
    const float phase = s.phase;
    scene_step(&s, false, 100);
    CHECK(s.phase == phase);  // no dancing while muted
}

static void test_scene_dance_follows_level(void)
{
    static scene_t quiet, loud;
    scene_init(&quiet, 5);
    scene_init(&loud, 5);
    for (int i = 0; i < 5; i++) {
        scene_step(&quiet, true, 0);
        scene_step(&loud, true, 100);
    }
    CHECK(loud.phase > quiet.phase * 3.0f);
    CHECK(quiet.phase > 0.0f);  // she sways a little even in silence
}

static void test_scene_runs_for_days(void)
{
    static scene_t s;
    scene_init(&s, 9);
    for (int i = 0; i < 100000; i++) {
        scene_step(&s, true, (i * 13) % 101);
    }
    CHECK(s.phase >= 0.0f && s.phase < 6.3f);
    CHECK(s.wave >= 0.0f && s.wave < 6.3f);
    CHECK(count_colour(&s, SCENE_HAIR) > 400);
}

int main(void)
{
    test_proto_v1_lines();
    test_proto_crlf();
    test_proto_no_message_until_newline();
    test_proto_empty_lines_ignored();
    test_proto_unknown_and_near_misses();
    test_proto_overflow_discards_line_then_recovers();
    test_proto_line_at_max_length_is_kept();
    test_proto_boot_noise_before_hello();
    test_proto_hello_versions();
    test_proto_no_mic();
    test_proto_level();
    test_proto_brightness();
    test_proto_name();
    test_proto_name_rejects_bad_input();
    test_proto_event_untouched_without_message();
    test_proto_negotiate();
    test_proto_format_hello();
    test_proto_format_boot();

    test_pad_starts_no_host_v1();
    test_pad_host_state_changes();
    test_pad_timeout();
    test_pad_no_mic_is_a_heartbeat_and_times_out();
    test_pad_no_host_tick_is_quiet();
    test_pad_timeout_across_wraparound();
    test_pad_v1_press_sends_tap_and_no_release();
    test_pad_boot_default_is_v1();
    test_pad_v2_press_release_pair();
    test_pad_v2_debounced_press_drops_its_release();
    test_pad_v2_hold_keeps_release_after_host_loss();
    test_pad_new_handshake_cancels_open_press();
    test_pad_press_ignored_without_host_or_mic();
    test_pad_press_does_not_change_state();
    test_pad_first_press_at_time_zero();
    test_pad_name();
    test_pad_level_clamped();
    test_pad_brightness_per_state();
    test_pad_answered_request_never_shows_waiting();
    test_pad_unanswered_request_shows_waiting_after_500ms();
    test_pad_release_does_not_start_pending();
    test_pad_ignored_or_debounced_press_starts_no_pending();
    test_pad_pending_keeps_oldest_start();
    test_pad_timeout_clears_pending();
    test_pad_waiting_across_wraparound();
    test_pad_level_cleared_when_leaving_live();

    test_proto_v3_lines();
    test_proto_v3_rejects();
    test_proto_negotiates_v4();
    test_pad_v3_hello_keeps_press_release();
    test_pad_default_colors_are_classic();
    test_pad_set_colors();
    test_pad_rotation();
    test_pad_peak_hold_then_fall();
    test_pad_peak_new_peak_restarts_hold();
    test_pad_peak_cleared_outside_live();
    test_pad_clip_holds_then_expires();
    test_pad_clip_only_in_live();
    test_pad_clip_cleared_by_host_timeout();
    test_pad_clip_across_wraparound();
    test_proto_v4_scene_line();
    test_pad_scene();
    test_scene_deterministic();
    test_scene_palette_in_range();
    test_scene_draws_miku();
    test_scene_live_dances_muted_shushes();
    test_scene_dance_follows_level();
    test_scene_runs_for_days();

    printf("%d checks, %d failed\n", s_checks, s_failures);
    return s_failures ? 1 : 0;
}
