#include "ui.h"

#include "board.h"

// Per-state look. Backlight comes from the pad (host-set, with defaults in pad.h).
typedef struct {
    uint32_t bg;
    uint32_t fg;
    const char *word;
} look_t;

static const look_t LOOKS[] = {
    [PAD_NO_HOST] = {.bg = 0xE69500, .fg = 0x000000, .word = "NO HOST"},
    [PAD_LIVE]    = {.bg = 0x1E7B34, .fg = 0xFFFFFF, .word = "LIVE"},
    [PAD_MUTED]   = {.bg = 0xD0021B, .fg = 0xFFFFFF, .word = "MUTED"},
    [PAD_NO_MIC]  = {.bg = 0x3D4A66, .fg = 0xC8D0E0, .word = "NO MIC"},
};

// Icon geometry, in screen coordinates. The mic sits above centre, the word below.
#define CX         120
#define CAP_W      34
#define CAP_H      58
#define CAP_TOP    44
#define CRADLE_R   31
#define CRADLE_CY  (CAP_TOP + CAP_H - 22)
#define STROKE     6

static lv_obj_t *s_disc;
static lv_obj_t *s_mic;       // container for the mic shapes
static lv_obj_t *s_capsule;
static lv_obj_t *s_cradle;
static lv_obj_t *s_stem;
static lv_obj_t *s_base;
static lv_obj_t *s_slash_gap;  // background-coloured stroke that separates slash from mic
static lv_obj_t *s_slash;
static lv_obj_t *s_warn;      // NO HOST icon
static lv_obj_t *s_word;

static lv_point_t s_stem_pts[] = {
    {CX, CRADLE_CY + CRADLE_R}, {CX, CRADLE_CY + CRADLE_R + 14},
};
static lv_point_t s_base_pts[] = {
    {CX - 20, CRADLE_CY + CRADLE_R + 14}, {CX + 20, CRADLE_CY + CRADLE_R + 14},
};
static lv_point_t s_slash_pts[] = {
    {CX - 36, CAP_TOP - 2}, {CX + 36, CRADLE_CY + CRADLE_R + 16},
};

static void make_passive(lv_obj_t *obj)
{
    lv_obj_clear_flag(obj, LV_OBJ_FLAG_CLICKABLE | LV_OBJ_FLAG_SCROLLABLE);
}

static lv_obj_t *make_line(lv_obj_t *parent, lv_point_t *pts, lv_coord_t width)
{
    lv_obj_t *line = lv_line_create(parent);
    lv_line_set_points(line, pts, 2);
    lv_obj_set_style_line_width(line, width, 0);
    lv_obj_set_style_line_rounded(line, true, 0);
    lv_obj_set_pos(line, 0, 0);
    make_passive(line);
    return line;
}

void ui_init(lv_event_cb_t on_touch)
{
    lv_obj_t *scr = lv_scr_act();
    lv_obj_set_style_bg_color(scr, lv_color_black(), 0);
    make_passive(scr);

    // The disc fills the round panel and takes every touch.
    s_disc = lv_obj_create(scr);
    lv_obj_remove_style_all(s_disc);
    lv_obj_set_size(s_disc, BOARD_LCD_H_RES, BOARD_LCD_V_RES);
    lv_obj_set_pos(s_disc, 0, 0);
    lv_obj_set_style_radius(s_disc, LV_RADIUS_CIRCLE, 0);
    lv_obj_set_style_bg_opa(s_disc, LV_OPA_COVER, 0);
    lv_obj_clear_flag(s_disc, LV_OBJ_FLAG_SCROLLABLE);
    lv_obj_add_flag(s_disc, LV_OBJ_FLAG_CLICKABLE);
    lv_obj_add_event_cb(s_disc, on_touch, LV_EVENT_PRESSED, NULL);
    lv_obj_add_event_cb(s_disc, on_touch, LV_EVENT_RELEASED, NULL);
    lv_obj_add_event_cb(s_disc, on_touch, LV_EVENT_PRESS_LOST, NULL);

    // Mic: capsule, cradle arc, stem, base. Children use screen coordinates.
    s_mic = lv_obj_create(s_disc);
    lv_obj_remove_style_all(s_mic);
    lv_obj_set_size(s_mic, BOARD_LCD_H_RES, BOARD_LCD_V_RES);
    lv_obj_set_pos(s_mic, 0, 0);
    make_passive(s_mic);

    s_capsule = lv_obj_create(s_mic);
    lv_obj_remove_style_all(s_capsule);
    lv_obj_set_size(s_capsule, CAP_W, CAP_H);
    lv_obj_set_pos(s_capsule, CX - CAP_W / 2, CAP_TOP);
    lv_obj_set_style_radius(s_capsule, LV_RADIUS_CIRCLE, 0);
    lv_obj_set_style_bg_opa(s_capsule, LV_OPA_COVER, 0);
    make_passive(s_capsule);

    s_cradle = lv_arc_create(s_mic);
    lv_obj_set_size(s_cradle, CRADLE_R * 2, CRADLE_R * 2);
    lv_obj_set_pos(s_cradle, CX - CRADLE_R, CRADLE_CY - CRADLE_R);
    lv_arc_set_bg_angles(s_cradle, 0, 180);  // 0 = 3 o'clock, clockwise: the lower half
    lv_obj_remove_style(s_cradle, NULL, LV_PART_KNOB);
    lv_obj_set_style_arc_opa(s_cradle, LV_OPA_TRANSP, LV_PART_INDICATOR);
    lv_obj_set_style_arc_width(s_cradle, STROKE, LV_PART_MAIN);
    lv_obj_set_style_arc_rounded(s_cradle, true, LV_PART_MAIN);
    lv_obj_set_style_bg_opa(s_cradle, LV_OPA_TRANSP, LV_PART_MAIN);
    lv_obj_set_style_pad_all(s_cradle, 0, LV_PART_MAIN);
    make_passive(s_cradle);

    s_stem = make_line(s_mic, s_stem_pts, STROKE);
    s_base = make_line(s_mic, s_base_pts, STROKE);

    // Slash for MUTED: a wide background-coloured stroke under a narrower foreground one.
    s_slash_gap = make_line(s_disc, s_slash_pts, STROKE + 10);
    s_slash = make_line(s_disc, s_slash_pts, STROKE + 2);

    // NO HOST icon
    s_warn = lv_label_create(s_disc);
    lv_obj_set_style_text_font(s_warn, &lv_font_montserrat_48, 0);
    lv_label_set_text(s_warn, LV_SYMBOL_WARNING);
    lv_obj_align(s_warn, LV_ALIGN_CENTER, 0, -30);

    s_word = lv_label_create(s_disc);
    lv_obj_set_style_text_font(s_word, &lv_font_montserrat_28, 0);
    lv_obj_align(s_word, LV_ALIGN_CENTER, 0, 62);

    pad_t initial;
    pad_init(&initial);
    ui_show(&initial);
}

static void set_hidden(lv_obj_t *obj, bool hidden)
{
    if (hidden) {
        lv_obj_add_flag(obj, LV_OBJ_FLAG_HIDDEN);
    } else {
        lv_obj_clear_flag(obj, LV_OBJ_FLAG_HIDDEN);
    }
}

void ui_show(const pad_t *pad)
{
    const pad_state_t state = pad->state;
    const look_t *look = &LOOKS[state];
    const lv_color_t bg = lv_color_hex(look->bg);
    const lv_color_t fg = lv_color_hex(look->fg);

    lv_obj_set_style_bg_color(s_disc, bg, 0);
    lv_obj_set_style_bg_color(s_capsule, fg, 0);
    lv_obj_set_style_arc_color(s_cradle, fg, LV_PART_MAIN);
    lv_obj_set_style_line_color(s_stem, fg, 0);
    lv_obj_set_style_line_color(s_base, fg, 0);
    lv_obj_set_style_line_color(s_slash_gap, bg, 0);
    lv_obj_set_style_line_color(s_slash, fg, 0);
    lv_obj_set_style_text_color(s_warn, fg, 0);
    lv_obj_set_style_text_color(s_word, fg, 0);

    set_hidden(s_mic, state == PAD_NO_HOST);
    set_hidden(s_slash_gap, state != PAD_MUTED);
    set_hidden(s_slash, state != PAD_MUTED);
    set_hidden(s_warn, state != PAD_NO_HOST);
    lv_label_set_text(s_word, look->word);

    board_set_backlight(pad_backlight(pad));
}
