// mutepad firmware: shows the host's mic mute state and sends touch requests.
//
// Serial protocol on UART0 (the CH343 USB-serial), 115200 baud, line based.
// See docs/protocol.md. In short:
//   host -> board: HELLO [n], S0 / S1 / SX (state + heartbeat), N<name>, L<level>, B<state><pct>,
//                  C<state><bg><fg>, O<rot>, K (v3), A<scene> (v4)
//   board -> host: handshake reply, boot announce, T (v1) or P/R (v2)
// Logging is limited to errors (sdkconfig.defaults) so it does not mix into the protocol.

#include <string.h>

#include "board.h"
#include "driver/uart.h"
#include "esp_app_desc.h"
#include "esp_lvgl_port.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "pad.h"
#include "proto.h"
#include "ui.h"

#define LINK_UART    UART_NUM_0
#define LINK_RX_BUF  1024
#define PAD_TICK_MS  40   // also paces the peak tick's fall (25 steps a second)
#define BOARD_ID     "ws-s3-lcd-1.28"

// Guarded by the LVGL port lock: touched from the LVGL task (touches, tick timer)
// and from the link task (host messages).
static pad_t s_pad;
static bool s_waiting_shown;

static uint32_t now_ms(void)
{
    return (uint32_t)(esp_timer_get_time() / 1000);
}

static const char *fw_version(void)
{
    return esp_app_get_description()->version;
}

static void link_send(const char *line)
{
    uart_write_bytes(LINK_UART, line, strlen(line));
}

static void link_send_touch(pad_send_t what)
{
    switch (what) {
    case PAD_SEND_TAP:
        link_send(PROTO_TAP);
        break;
    case PAD_SEND_PRESS:
        link_send(PROTO_PRESS);
        break;
    case PAD_SEND_RELEASE:
        link_send(PROTO_RELEASE);
        break;
    case PAD_SEND_NONE:
        break;
    }
}

// LVGL task, lock held.
static void on_touch(lv_event_t *e)
{
    switch (lv_event_get_code(e)) {
    case LV_EVENT_PRESSED: {
        const pad_send_t what = pad_on_press(&s_pad, now_ms());
        if (what != PAD_SEND_NONE) {
            ui_pulse();  // the touch counted; the screen changes when the host answers
        }
        link_send_touch(what);
        break;
    }
    case LV_EVENT_RELEASED:
    case LV_EVENT_PRESS_LOST:
        link_send_touch(pad_on_release(&s_pad));
        break;
    default:
        break;
    }
}

// LVGL task, lock held.
static void update_waiting(uint32_t now)
{
    const bool waiting = pad_waiting(&s_pad, now);
    if (waiting != s_waiting_shown) {
        s_waiting_shown = waiting;
        ui_set_waiting(waiting);
    }
}

static bool s_clip_shown;

// Lock held. Shows or hides the clip warning to match the pad state (expiry, leaving LIVE).
static void update_clip(uint32_t now)
{
    const bool clip = pad_clip_active(&s_pad, now);
    if (clip != s_clip_shown) {
        s_clip_shown = clip;
        ui_set_clip(clip);
    }
}

// Lock held. Moves the peak tick to match the pad state (new peak, hold, fall, leaving LIVE).
static void update_peak(uint32_t now)
{
    if (pad_update_peak(&s_pad, now)) {
        ui_set_peak(s_pad.peak);
    }
}

// LVGL task, lock held.
static void on_pad_tick(lv_timer_t *t)
{
    const uint32_t now = now_ms();
    if (pad_tick(&s_pad, now)) {
        ui_show(&s_pad);
    }
    update_waiting(now);
    update_clip(now);
    update_peak(now);  // lets a held peak fall while no L lines arrive
    ui_scene_tick(&s_pad, now);
}

// Link task. Takes the LVGL lock for anything that touches s_pad or the screen.
static void handle_message(const proto_event_t *ev)
{
    if (ev->type == PROTO_UNKNOWN) {
        return;
    }
    if (!lvgl_port_lock(0)) {
        return;
    }
    // read the clock under the lock so it never runs behind on_pad_tick's reading
    const uint32_t now = now_ms();
    switch (ev->type) {
    case PROTO_HELLO: {
        const int version = proto_negotiate(ev->value);
        const bool had_scene = pad_scene_active(&s_pad);
        pad_on_hello(&s_pad, version);  // turns any scene off until the host asks again
        if (had_scene) {
            ui_show(&s_pad);
        }
        char reply[96];
        if (proto_format_hello(reply, sizeof reply, version, fw_version(), BOARD_ID) > 0) {
            link_send(reply);
        }
        break;
    }
    case PROTO_LIVE:
    case PROTO_MUTED:
    case PROTO_NO_MIC: {
        const pad_host_state_t host = ev->type == PROTO_MUTED  ? PAD_HOST_MUTED
                                      : ev->type == PROTO_NO_MIC ? PAD_HOST_NO_MIC
                                                                 : PAD_HOST_LIVE;
        if (pad_on_host_state(&s_pad, host, now)) {
            ui_show(&s_pad);
        }
        update_waiting(now);  // any S line answers a pending request
        update_clip(now);     // leaving LIVE clears the clip warning
        update_peak(now);     // ... and the peak tick
        break;
    }
    case PROTO_COLORS:
        if (pad_set_colors(&s_pad, ev->which, ev->bg, ev->fg)) {
            ui_show(&s_pad);  // the current screen's colours changed
        }
        break;
    case PROTO_ROTATION:
        if (pad_set_rotation(&s_pad, ev->value)) {
            board_set_rotation(s_pad.rotation);
        }
        break;
    case PROTO_CLIP:
        pad_on_clip(&s_pad, now);
        update_clip(now);
        break;
    case PROTO_SCENE:
        if (pad_set_scene(&s_pad, ev->value)) {
            ui_show(&s_pad);
        }
        break;
    case PROTO_NAME:
        if (pad_set_name(&s_pad, ev->text)) {
            ui_set_name(s_pad.name);
        }
        break;
    case PROTO_LEVEL:
        if (s_pad.state == PAD_LIVE) {
            pad_set_level(&s_pad, ev->value);
            ui_set_level(s_pad.level);
            update_peak(now);
        }
        break;
    case PROTO_BRIGHTNESS:
        if (pad_set_brightness(&s_pad, ev->which, ev->value)) {
            board_set_backlight(pad_backlight(&s_pad));
        }
        break;
    case PROTO_NONE:
    case PROTO_UNKNOWN:
        break;
    }
    lvgl_port_unlock();
}

static void link_task(void *arg)
{
    proto_parser_t parser;
    proto_init(&parser);
    proto_event_t ev;
    uint8_t buf[64];

    for (;;) {
        // Block for the first byte only, then take whatever else is already buffered.
        // (Asking for a full buffer would wait out the whole timeout on every short line.)
        int n = uart_read_bytes(LINK_UART, buf, 1, portMAX_DELAY);
        if (n > 0) {
            size_t avail = 0;
            uart_get_buffered_data_len(LINK_UART, &avail);
            if (avail > sizeof buf - 1) {
                avail = sizeof buf - 1;
            }
            if (avail > 0) {
                const int more = uart_read_bytes(LINK_UART, buf + 1, avail, 0);
                if (more > 0) {
                    n += more;
                }
            }
        }
        for (int i = 0; i < n; i++) {
            if (proto_feed(&parser, (char)buf[i], &ev) != PROTO_NONE) {
                handle_message(&ev);  // ev.text is only valid until the next feed
            }
        }
    }
}

void app_main(void)
{
    board_init();
    pad_init(&s_pad);

    lvgl_port_lock(0);
    ui_init(on_touch);
    lv_timer_create(on_pad_tick, PAD_TICK_MS, NULL);
    lvgl_port_unlock();

    // The console already configured UART0 at 115200; install the driver for buffered RX/TX.
    ESP_ERROR_CHECK(uart_driver_install(LINK_UART, LINK_RX_BUF, 0, 0, NULL, 0));

    // Tell a running v2 host that we (re)started, so it re-runs the handshake.
    char boot[96];
    if (proto_format_boot(boot, sizeof boot, fw_version(), BOARD_ID) > 0) {
        link_send(boot);
    }

    xTaskCreate(link_task, "link", 3072, NULL, 5, NULL);
}
