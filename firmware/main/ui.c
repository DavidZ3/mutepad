#include "ui.h"

#include "board.h"
#include "esp_random.h"
#include "scene.h"

// Per-state word. Colours come from the pad (host theme via C lines, defaults in pad.h) and so
// does the backlight (B lines).
static const char *const WORDS[] = {
    [PAD_NO_HOST] = "NO HOST",
    [PAD_LIVE]    = "LIVE",
    [PAD_MUTED]   = "MUTED",
    [PAD_NO_MIC]  = "NO MIC",
};

// Clip warning colour: a saturated yellow reads on every built-in theme's LIVE background.
#define CLIP_COLOR 0xFFD400u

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
static lv_obj_t *s_name;      // controlled mic's name, scrolls when too wide
static lv_obj_t *s_level;     // input level ring (LIVE only)
static lv_obj_t *s_peak;     // peak-hold tick on the level ring (LIVE only)
static lv_obj_t *s_spinner;   // shown while a request is unanswered
static lv_obj_t *s_pulse;     // edge flash on an accepted touch
static lv_obj_t *s_clip;      // "CLIP" label near the top
static lv_obj_t *s_scene;     // animated scene, drawn straight into LVGL's buffer
static scene_t s_scene_frame;
static lv_color_t s_scene_pal[SCENE_PALETTE_SIZE];
static bool s_scene_on;
static uint32_t s_scene_last_ms;
static pad_state_t s_state = PAD_NO_HOST;
static bool s_has_name;
static bool s_clip_on;
static int s_peak_level;
static lv_color_t s_fg;

// Rings sit just inside the panel edge.
#define RING_INSET 3
#define RING_SIZE  (BOARD_LCD_H_RES - 2 * RING_INSET)
#define RING_WIDTH 7
#define PEAK_DEG   4  // peak tick width in degrees (about 8 px on the ring)

// Text below the icon. The name sits low on the round panel, so keep it narrow enough
// that its ends stay inside the rings.
#define WORD_Y     52
#define NAME_Y     84
#define NAME_WIDTH 120

// On a scene the name moves down onto the snow bank (which starts 90 px below centre), where
// the round panel and the level ring leave it less room.
#define SCENE_NAME_Y     98
#define SCENE_NAME_WIDTH 84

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

// Scales the scene's 80x80 frame up SCENE_SCALE times into whatever part of the screen LVGL
// is drawing now. No frame buffer of our own: LVGL draws in strips, so only the strip's rows
// are written.
static void scene_draw(lv_event_t *e)
{
    lv_draw_ctx_t *ctx = lv_event_get_draw_ctx(e);
    lv_area_t obj;
    lv_obj_get_coords(lv_event_get_target(e), &obj);
    lv_area_t clip;
    if (!_lv_area_intersect(&clip, &obj, ctx->clip_area)) {
        return;
    }
    const lv_coord_t buf_w = lv_area_get_width(ctx->buf_area);
    lv_color_t *buf = ctx->buf;
    for (lv_coord_t y = clip.y1; y <= clip.y2; y++) {
        const uint8_t *row = &s_scene_frame.px[((y - obj.y1) / SCENE_SCALE) * SCENE_SIZE];
        lv_color_t *dst = buf + (y - ctx->buf_area->y1) * buf_w + (clip.x1 - ctx->buf_area->x1);
        for (lv_coord_t x = clip.x1; x <= clip.x2; x++) {
            *dst++ = s_scene_pal[row[(x - obj.x1) / SCENE_SCALE]];
        }
    }
}

static void place_name(bool on_scene)
{
    lv_obj_set_width(s_name, on_scene ? SCENE_NAME_WIDTH : NAME_WIDTH);
    lv_obj_align(s_name, LV_ALIGN_CENTER, 0, on_scene ? SCENE_NAME_Y : NAME_Y);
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

    // Scene: under everything else, so the rings, spinner and flashes draw over it.
    for (int i = 1; i < SCENE_PALETTE_SIZE; i++) {
        s_scene_pal[i] = lv_color_hex(scene_palette[i]);
    }
    scene_init(&s_scene_frame, esp_random());
    s_scene = lv_obj_create(s_disc);
    lv_obj_remove_style_all(s_scene);
    lv_obj_set_size(s_scene, SCENE_SIZE * SCENE_SCALE, SCENE_SIZE * SCENE_SCALE);
    lv_obj_set_pos(s_scene, 0, 0);
    lv_obj_add_event_cb(s_scene, scene_draw, LV_EVENT_DRAW_MAIN, NULL);
    lv_obj_add_flag(s_scene, LV_OBJ_FLAG_HIDDEN);
    make_passive(s_scene);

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
    lv_obj_align(s_word, LV_ALIGN_CENTER, 0, WORD_Y);

    s_name = lv_label_create(s_disc);
    lv_obj_set_style_text_font(s_name, &lv_font_montserrat_14, 0);
    lv_obj_set_style_text_opa(s_name, LV_OPA_80, 0);
    lv_obj_set_style_text_align(s_name, LV_TEXT_ALIGN_CENTER, 0);
    lv_obj_set_width(s_name, NAME_WIDTH);
    lv_label_set_long_mode(s_name, LV_LABEL_LONG_SCROLL_CIRCULAR);
    lv_label_set_text(s_name, "");
    lv_obj_align(s_name, LV_ALIGN_CENTER, 0, NAME_Y);
    make_passive(s_name);

    // Level ring: indicator arc grows clockwise from 12 o'clock; no background track.
    s_level = lv_arc_create(s_disc);
    lv_obj_set_size(s_level, RING_SIZE, RING_SIZE);
    lv_obj_set_pos(s_level, RING_INSET, RING_INSET);
    lv_arc_set_rotation(s_level, 270);
    lv_arc_set_bg_angles(s_level, 0, 360);
    lv_arc_set_range(s_level, 0, 100);
    lv_arc_set_value(s_level, 0);
    lv_obj_remove_style(s_level, NULL, LV_PART_KNOB);
    lv_obj_set_style_arc_opa(s_level, LV_OPA_TRANSP, LV_PART_MAIN);
    lv_obj_set_style_arc_width(s_level, RING_WIDTH, LV_PART_INDICATOR);
    lv_obj_set_style_arc_rounded(s_level, false, LV_PART_INDICATOR);
    lv_obj_set_style_arc_opa(s_level, LV_OPA_80, LV_PART_INDICATOR);
    lv_obj_set_style_bg_opa(s_level, LV_OPA_TRANSP, LV_PART_MAIN);
    lv_obj_set_style_pad_all(s_level, 0, LV_PART_MAIN);
    make_passive(s_level);

    // Peak-hold tick: a short solid segment of the ring ending at the peak, over the bar.
    s_peak = lv_arc_create(s_disc);
    lv_obj_set_size(s_peak, RING_SIZE, RING_SIZE);
    lv_obj_set_pos(s_peak, RING_INSET, RING_INSET);
    lv_arc_set_rotation(s_peak, 270);
    lv_obj_remove_style(s_peak, NULL, LV_PART_KNOB);
    lv_obj_set_style_arc_opa(s_peak, LV_OPA_TRANSP, LV_PART_INDICATOR);
    lv_obj_set_style_arc_width(s_peak, RING_WIDTH, LV_PART_MAIN);
    lv_obj_set_style_arc_rounded(s_peak, false, LV_PART_MAIN);
    lv_obj_set_style_arc_opa(s_peak, LV_OPA_COVER, LV_PART_MAIN);
    lv_obj_set_style_bg_opa(s_peak, LV_OPA_TRANSP, LV_PART_MAIN);
    lv_obj_set_style_pad_all(s_peak, 0, LV_PART_MAIN);
    make_passive(s_peak);
    lv_obj_add_flag(s_peak, LV_OBJ_FLAG_HIDDEN);  // until a peak (apply_visibility needs every object)

    // Waiting spinner on the same ring.
    s_spinner = lv_spinner_create(s_disc, 1000, 60);
    lv_obj_set_size(s_spinner, RING_SIZE, RING_SIZE);
    lv_obj_set_pos(s_spinner, RING_INSET, RING_INSET);
    lv_obj_set_style_arc_opa(s_spinner, LV_OPA_TRANSP, LV_PART_MAIN);
    lv_obj_set_style_arc_width(s_spinner, RING_WIDTH, LV_PART_INDICATOR);
    lv_obj_set_style_pad_all(s_spinner, 0, LV_PART_MAIN);
    lv_obj_add_flag(s_spinner, LV_OBJ_FLAG_HIDDEN);
    make_passive(s_spinner);

    // Clip warning: label above the mic (the ring turns CLIP_COLOR at the same time).
    s_clip = lv_label_create(s_disc);
    lv_obj_set_style_text_font(s_clip, &lv_font_montserrat_14, 0);
    lv_obj_set_style_text_color(s_clip, lv_color_hex(CLIP_COLOR), 0);
    lv_label_set_text(s_clip, "CLIP");
    lv_obj_align(s_clip, LV_ALIGN_CENTER, 0, -92);
    lv_obj_add_flag(s_clip, LV_OBJ_FLAG_HIDDEN);
    make_passive(s_clip);

    // Pulse: a ring border that flashes in and fades out.
    s_pulse = lv_obj_create(s_disc);
    lv_obj_remove_style_all(s_pulse);
    lv_obj_set_size(s_pulse, BOARD_LCD_H_RES, BOARD_LCD_V_RES);
    lv_obj_set_pos(s_pulse, 0, 0);
    lv_obj_set_style_radius(s_pulse, LV_RADIUS_CIRCLE, 0);
    lv_obj_set_style_border_width(s_pulse, 10, 0);
    lv_obj_set_style_border_opa(s_pulse, LV_OPA_TRANSP, 0);
    make_passive(s_pulse);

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

static void apply_visibility(void)
{
    set_hidden(s_name, s_state == PAD_NO_HOST || !s_has_name);
    set_hidden(s_level, s_state != PAD_LIVE);
    set_hidden(s_peak, s_state != PAD_LIVE || s_peak_level <= 0);
    set_hidden(s_clip, s_state != PAD_LIVE || !s_clip_on);
}

void ui_set_clip(bool on)
{
    s_clip_on = on;
    lv_obj_set_style_arc_color(s_level, on ? lv_color_hex(CLIP_COLOR) : s_fg, LV_PART_INDICATOR);
    lv_obj_set_style_arc_color(s_peak, on ? lv_color_hex(CLIP_COLOR) : s_fg, LV_PART_MAIN);
    apply_visibility();
}

void ui_set_peak(int peak)
{
    s_peak_level = peak;
    // PEAK_DEG wide, ending at the peak's angle (0 = 12 o'clock, clockwise); kept clear of 0
    // so the segment never wraps
    int end = peak * 360 / 100;
    end = end < PEAK_DEG ? PEAK_DEG : end;
    lv_arc_set_bg_angles(s_peak, (uint16_t)(end - PEAK_DEG), (uint16_t)end);
    apply_visibility();
}

void ui_set_name(const char *name)
{
    s_has_name = name[0] != '\0';
    lv_label_set_text(s_name, name);
    apply_visibility();
}

void ui_set_level(int level)
{
    lv_arc_set_value(s_level, (int16_t)level);
}

void ui_set_waiting(bool waiting)
{
    set_hidden(s_spinner, !waiting);
}

static void pulse_opa_cb(void *obj, int32_t v)
{
    lv_obj_set_style_border_opa(obj, (lv_opa_t)v, 0);
}

void ui_pulse(void)
{
    lv_anim_t a;
    lv_anim_init(&a);
    lv_anim_set_var(&a, s_pulse);
    lv_anim_set_exec_cb(&a, pulse_opa_cb);
    lv_anim_set_values(&a, LV_OPA_COVER, LV_OPA_TRANSP);
    lv_anim_set_time(&a, 250);
    lv_anim_set_path_cb(&a, lv_anim_path_ease_out);
    lv_anim_start(&a);  // restarting replaces a running pulse on the same object
}

void ui_show(const pad_t *pad)
{
    const pad_state_t state = pad->state;
    s_state = state;
    const lv_color_t bg = lv_color_hex(pad->bg[state]);
    const lv_color_t fg = lv_color_hex(pad->fg[state]);
    s_fg = fg;

    lv_obj_set_style_bg_color(s_disc, bg, 0);
    lv_obj_set_style_bg_color(s_capsule, fg, 0);
    lv_obj_set_style_arc_color(s_cradle, fg, LV_PART_MAIN);
    lv_obj_set_style_line_color(s_stem, fg, 0);
    lv_obj_set_style_line_color(s_base, fg, 0);
    lv_obj_set_style_line_color(s_slash_gap, bg, 0);
    lv_obj_set_style_line_color(s_slash, fg, 0);
    lv_obj_set_style_text_color(s_warn, fg, 0);
    lv_obj_set_style_text_color(s_word, fg, 0);
    lv_obj_set_style_arc_color(s_level, s_clip_on ? lv_color_hex(CLIP_COLOR) : fg, LV_PART_INDICATOR);
    lv_obj_set_style_arc_color(s_peak, s_clip_on ? lv_color_hex(CLIP_COLOR) : fg, LV_PART_MAIN);
    lv_obj_set_style_arc_color(s_spinner, fg, LV_PART_INDICATOR);
    lv_obj_set_style_border_color(s_pulse, fg, 0);

    const bool scene_was_on = s_scene_on;
    s_scene_on = pad_scene_active(pad);
    s_scene_pal[SCENE_BG] = bg;
    if (s_scene_on && !scene_was_on) {
        scene_step(&s_scene_frame, state == PAD_LIVE, pad->level);  // no stale frame
    }
    if (s_scene_on != scene_was_on) {
        place_name(s_scene_on);
    }
    // on the scene the name sits on the pale snow bank, so it takes dark ink
    lv_obj_set_style_text_color(s_name, s_scene_on ? lv_color_hex(scene_palette[SCENE_LASH]) : fg, 0);
    set_hidden(s_scene, !s_scene_on);
    lv_obj_invalidate(s_scene);
    set_hidden(s_mic, state == PAD_NO_HOST || s_scene_on);
    set_hidden(s_slash_gap, state != PAD_MUTED || s_scene_on);
    set_hidden(s_slash, state != PAD_MUTED || s_scene_on);
    set_hidden(s_warn, state != PAD_NO_HOST);
    set_hidden(s_word, s_scene_on);
    lv_label_set_text(s_word, WORDS[state]);
    lv_arc_set_value(s_level, (int16_t)pad->level);
    apply_visibility();

    board_set_backlight(pad_backlight(pad));
}

void ui_scene_tick(const pad_t *pad, uint32_t now_ms)
{
    if (!s_scene_on || (uint32_t)(now_ms - s_scene_last_ms) < SCENE_FRAME_MS) {
        return;
    }
    s_scene_last_ms = now_ms;
    scene_step(&s_scene_frame, pad->state == PAD_LIVE, pad->level);
    lv_obj_invalidate(s_scene);
}
