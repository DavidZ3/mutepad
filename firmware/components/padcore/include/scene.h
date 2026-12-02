// Animated scenes for the LIVE and MUTED screens. Pure C, no ESP-IDF dependencies.
//
// Scene 1 is Snow Miku, a pixel-art Christmas Miku: she dances to the mic level while LIVE and
// goes "shh" while MUTED, with snow falling. scene_step() renders one frame into an 80x80
// grid of palette indices; the firmware scales it 3x to fill the 240 px panel and draws the
// level ring on top.
#pragma once

#include <stdbool.h>
#include <stdint.h>

#define SCENE_NONE  0
#define SCENE_MIKU  1
#define SCENE_COUNT 2  // valid ids are 0..SCENE_COUNT-1

#define SCENE_SIZE     80  // the grid is SCENE_SIZE x SCENE_SIZE
#define SCENE_SCALE    3   // screen pixels per grid pixel
#define SCENE_FRAME_MS 80  // one scene_step() per frame
#define SCENE_FLAKES   34
#define SCENE_SPARKS   8

// Palette indices. SCENE_BG is the screen's background (the theme colour for LIVE or MUTED);
// every other index has a fixed colour in scene_palette.
enum {
    SCENE_BG = 0,
    SCENE_HAIR, SCENE_HAIR_SHADE, SCENE_HAIR_SHINE, SCENE_SKIN, SCENE_SKIN_SHADE, SCENE_BLUSH,
    SCENE_LASH, SCENE_IRIS_DARK, SCENE_IRIS, SCENE_IRIS_LIGHT, SCENE_WHITE, SCENE_RED,
    SCENE_FUR, SCENE_FUR_SHADE, SCENE_BLACK, SCENE_BLACK_SHADE, SCENE_GREY, SCENE_GREY_SHADE,
    SCENE_MOUTH, SCENE_PINK, SCENE_HEADSET, SCENE_TONGUE,
    // outlines, one per material
    SCENE_OL_HAIR, SCENE_OL_SKIN, SCENE_OL_RED, SCENE_OL_FUR, SCENE_OL_BLACK, SCENE_OL_GREY,
    // background
    SCENE_STAR, SCENE_SNOW, SCENE_GROUND, SCENE_SHADOW,
    SCENE_PALETTE_SIZE,
};

// 0xRRGGBB for each index; entry SCENE_BG is unused.
extern const uint32_t scene_palette[SCENE_PALETTE_SIZE];

typedef struct {
    float x, y, speed, wave;
    bool big;    // a plus-shaped flake instead of a dot
    bool front;  // drawn over Miku
} scene_flake_t;

typedef struct {
    int8_t x, y;
    uint8_t life;  // frames left; 0 = unused
} scene_spark_t;

typedef struct {
    uint8_t px[SCENE_SIZE * SCENE_SIZE];  // the latest frame, row by row
    float phase;  // dance cycle, radians
    float wave;   // snow sway, radians
    uint32_t tick;
    uint32_t rng;
    scene_flake_t flakes[SCENE_FLAKES];
    scene_spark_t sparks[SCENE_SPARKS];
} scene_t;

// Same seed, same inputs, same frames. Renders a first (still) frame.
void scene_init(scene_t *s, uint32_t seed);

// Advance one frame and render it. live: dancing (LIVE) rather than "shh" (MUTED).
// level: the mic level, 0..100; louder means a faster, bigger dance and an open mouth.
void scene_step(scene_t *s, bool live, int level);
