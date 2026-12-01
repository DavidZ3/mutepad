// mutepad firmware: shows the host's mic mute state and sends toggle requests.
//
// Serial protocol on UART0 (the CH343 USB-serial), 115200 baud, line based:
//   host -> board: "HELLO" (reply "MUTEPAD v1"), "S1" muted, "S0" live (on change + ~1 s heartbeat)
//   board -> host: "T" on a tap
// Logging is limited to errors (sdkconfig.defaults) so it does not mix into the protocol.

#include <string.h>

#include "board.h"
#include "driver/uart.h"
#include "esp_lvgl_port.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "pad.h"
#include "proto.h"
#include "ui.h"

#define LINK_UART      UART_NUM_0
#define LINK_RX_BUF    1024
#define PAD_TICK_MS    100

// Guarded by the LVGL port lock: touched from the LVGL task (taps, tick timer)
// and from the link task (host messages).
static pad_t s_pad;

static uint32_t now_ms(void)
{
    return (uint32_t)(esp_timer_get_time() / 1000);
}

static void link_send(const char *line)
{
    uart_write_bytes(LINK_UART, line, strlen(line));
}

// LVGL task, lock held.
static void on_press(lv_event_t *e)
{
    if (pad_on_tap(&s_pad, now_ms())) {
        link_send(PROTO_REPLY_TAP);
    }
}

// LVGL task, lock held.
static void on_pad_tick(lv_timer_t *t)
{
    if (pad_tick(&s_pad, now_ms())) {
        ui_show(s_pad.state);
    }
}

static void handle_host_state(bool muted)
{
    if (lvgl_port_lock(0)) {
        // read the clock under the lock so it never runs behind on_pad_tick's reading
        if (pad_on_host_state(&s_pad, muted, now_ms())) {
            ui_show(s_pad.state);
        }
        lvgl_port_unlock();
    }
}

static void link_task(void *arg)
{
    proto_parser_t parser;
    proto_init(&parser);
    uint8_t buf[64];

    for (;;) {
        const int n = uart_read_bytes(LINK_UART, buf, sizeof buf, pdMS_TO_TICKS(100));
        for (int i = 0; i < n; i++) {
            switch (proto_feed(&parser, (char)buf[i])) {
            case PROTO_HELLO:
                link_send(PROTO_REPLY_HELLO);
                break;
            case PROTO_MUTED:
                handle_host_state(true);
                break;
            case PROTO_LIVE:
                handle_host_state(false);
                break;
            case PROTO_NONE:
            case PROTO_UNKNOWN:
                break;
            }
        }
    }
}

void app_main(void)
{
    board_init();
    pad_init(&s_pad);

    lvgl_port_lock(0);
    ui_init(on_press);
    lv_timer_create(on_pad_tick, PAD_TICK_MS, NULL);
    lvgl_port_unlock();

    // The console already configured UART0 at 115200; install the driver for buffered RX/TX.
    ESP_ERROR_CHECK(uart_driver_install(LINK_UART, LINK_RX_BUF, 0, 0, NULL, 0));
    xTaskCreate(link_task, "link", 3072, NULL, 5, NULL);
}
