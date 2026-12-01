// Bring-up firmware: a full-screen disc that flips colour on each tap and logs
// the tap position. Proves display, touch and backlight before the host protocol.

#include <stdbool.h>

#include "board.h"
#include "esp_log.h"
#include "esp_lvgl_port.h"

static const char *TAG = "mutepad";

static lv_obj_t *s_disc;
static lv_obj_t *s_label;
static bool s_red;

static void apply_state(void)
{
    lv_obj_set_style_bg_color(s_disc, s_red ? lv_color_hex(0xD0021B) : lv_color_hex(0x1E7B34), 0);
    lv_label_set_text(s_label, s_red ? "RED" : "GREEN");
}

static void on_click(lv_event_t *e)
{
    lv_point_t p;
    lv_indev_get_point(lv_indev_get_act(), &p);
    s_red = !s_red;
    apply_state();
    ESP_LOGI(TAG, "tap at x=%d y=%d -> %s", p.x, p.y, s_red ? "RED" : "GREEN");
}

void app_main(void)
{
    board_init();

    lvgl_port_lock(0);
    lv_obj_t *scr = lv_scr_act();
    lv_obj_set_style_bg_color(scr, lv_color_black(), 0);

    s_disc = lv_obj_create(scr);
    lv_obj_remove_style_all(s_disc);
    lv_obj_set_size(s_disc, BOARD_LCD_H_RES, BOARD_LCD_V_RES);
    lv_obj_set_style_radius(s_disc, LV_RADIUS_CIRCLE, 0);
    lv_obj_set_style_bg_opa(s_disc, LV_OPA_COVER, 0);
    lv_obj_center(s_disc);
    lv_obj_add_flag(s_disc, LV_OBJ_FLAG_CLICKABLE);
    lv_obj_add_event_cb(s_disc, on_click, LV_EVENT_CLICKED, NULL);

    s_label = lv_label_create(s_disc);
    lv_obj_set_style_text_font(s_label, &lv_font_montserrat_48, 0);
    lv_obj_set_style_text_color(s_label, lv_color_white(), 0);
    lv_obj_center(s_label);

    apply_state();
    lvgl_port_unlock();

    board_set_backlight(60);
    ESP_LOGI(TAG, "bring-up ready, tap the screen");
}
