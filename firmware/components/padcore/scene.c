#include "scene.h"

#include <math.h>
#include <string.h>

#define W  SCENE_SIZE
#define PI 3.14159265f
#define TAU (2.0f * PI)

const uint32_t scene_palette[SCENE_PALETTE_SIZE] = {
    [SCENE_BG] = 0x000000,
    [SCENE_HAIR] = 0x3FD0C4,
    [SCENE_HAIR_SHADE] = 0x2BA89D,
    [SCENE_HAIR_SHINE] = 0xA6F5EC,
    [SCENE_SKIN] = 0xFFE9DE,
    [SCENE_SKIN_SHADE] = 0xF7CDBF,
    [SCENE_BLUSH] = 0xFF9EB5,
    [SCENE_LASH] = 0x2A2340,
    [SCENE_IRIS_DARK] = 0x1A7F86,
    [SCENE_IRIS] = 0x3CC7C0,
    [SCENE_IRIS_LIGHT] = 0x9DF0E4,
    [SCENE_WHITE] = 0xFFFFFF,
    [SCENE_RED] = 0xE8344E,
    [SCENE_FUR] = 0xF7FBFF,
    [SCENE_FUR_SHADE] = 0xD7E6F2,
    [SCENE_BLACK] = 0x30323A,
    [SCENE_BLACK_SHADE] = 0x22242A,
    [SCENE_GREY] = 0xB9C2C8,
    [SCENE_GREY_SHADE] = 0x959FA6,
    [SCENE_MOUTH] = 0xB53A55,
    [SCENE_PINK] = 0xFF6FA3,
    [SCENE_HEADSET] = 0x4A505A,
    [SCENE_TONGUE] = 0xFF8DA1,
    [SCENE_OL_HAIR] = 0x16645F,
    [SCENE_OL_SKIN] = 0xB0675C,
    [SCENE_OL_RED] = 0x7A1426,
    [SCENE_OL_FUR] = 0x7E97AD,
    [SCENE_OL_BLACK] = 0x121318,
    [SCENE_OL_GREY] = 0x4F5961,
    [SCENE_STAR] = 0xFFF1A8,
    [SCENE_SNOW] = 0xFFFFFF,
    [SCENE_GROUND] = 0xEAF4FF,
    [SCENE_SHADOW] = 0xC9DDF2,
};

// Outline colour drawn around each material (0: no outline).
static const uint8_t OUTLINE[SCENE_PALETTE_SIZE] = {
    [SCENE_HAIR] = SCENE_OL_HAIR,
    [SCENE_HAIR_SHADE] = SCENE_OL_HAIR,
    [SCENE_HAIR_SHINE] = SCENE_OL_HAIR,
    [SCENE_SKIN] = SCENE_OL_SKIN,
    [SCENE_SKIN_SHADE] = SCENE_OL_SKIN,
    [SCENE_BLUSH] = SCENE_OL_SKIN,
    [SCENE_WHITE] = SCENE_OL_FUR,
    [SCENE_RED] = SCENE_OL_RED,
    [SCENE_PINK] = SCENE_OL_RED,
    [SCENE_FUR] = SCENE_OL_FUR,
    [SCENE_FUR_SHADE] = SCENE_OL_FUR,
    [SCENE_BLACK] = SCENE_OL_BLACK,
    [SCENE_BLACK_SHADE] = SCENE_OL_BLACK,
    [SCENE_HEADSET] = SCENE_OL_BLACK,
    [SCENE_GREY] = SCENE_OL_GREY,
    [SCENE_GREY_SHADE] = SCENE_OL_GREY,
};

// Miku is drawn part by part, back to front. Each part goes into s_layer, gets its outline,
// and is then laid over s_figure, so overlapping parts stay outlined against each other.
static uint8_t s_figure[W * W];
static uint8_t s_layer[W * W];
static uint8_t *s_target = s_figure;

static int rnd(float v)
{
    return (int)floorf(v + 0.5f);
}

static void px(float x, float y, uint8_t c)
{
    const int xi = rnd(x);
    const int yi = rnd(y);
    if (xi >= 0 && yi >= 0 && xi < W && yi < W) {
        s_target[yi * W + xi] = c;
    }
}

static void rect(float x, float y, int w, int h, uint8_t c)
{
    const int x0 = rnd(x);
    const int y0 = rnd(y);
    for (int yy = y0; yy < y0 + h; yy++) {
        for (int xx = x0; xx < x0 + w; xx++) {
            px((float)xx, (float)yy, c);
        }
    }
}

// Pixels whose centres fall inside the ellipse.
static void ell(float cx, float cy, float rx, float ry, uint8_t c)
{
    if (rx <= 0.0f || ry <= 0.0f) {
        return;
    }
    for (int y = (int)floorf(cy - ry); y <= (int)ceilf(cy + ry); y++) {
        const float dy = ((float)y + 0.5f - cy) / ry;
        if (fabsf(dy) > 1.0f) {
            continue;
        }
        const float hw = rx * sqrtf(1.0f - dy * dy);
        const int x0 = (int)ceilf(cx - hw - 0.5f);
        const int x1 = (int)floorf(cx + hw - 0.5f);
        for (int x = x0; x <= x1; x++) {
            px((float)x, (float)y, c);
        }
    }
}

static void disc(float cx, float cy, float r, uint8_t c)
{
    ell(cx, cy, r, r, c);
}

// A stroke from (x0,y0) to (x1,y1) whose radius goes from r0 to r1.
static void stroke(float x0, float y0, float x1, float y1, float r0, float r1, uint8_t c)
{
    int n = (int)ceilf(hypotf(x1 - x0, y1 - y0) * 2.0f);
    if (n < 2) {
        n = 2;
    }
    for (int k = 0; k <= n; k++) {
        const float t = (float)k / (float)n;
        disc(x0 + (x1 - x0) * t, y0 + (y1 - y0) * t, r0 + (r1 - r0) * t, c);
    }
}

static void begin_part(void)
{
    memset(s_layer, 0, sizeof s_layer);
    s_target = s_layer;
}

// Outline the part and lay it over the figure.
static void end_part(void)
{
    static const int8_t N4[4][2] = {{1, 0}, {-1, 0}, {0, 1}, {0, -1}};
    for (int y = 0; y < W; y++) {
        for (int x = 0; x < W; x++) {
            const int k = y * W + x;
            if (s_layer[k]) {
                s_figure[k] = s_layer[k];
                continue;
            }
            for (int i = 0; i < 4; i++) {
                const int xx = x + N4[i][0];
                const int yy = y + N4[i][1];
                if (xx < 0 || yy < 0 || xx >= W || yy >= W) {
                    continue;
                }
                const uint8_t v = s_layer[yy * W + xx];
                if (v && OUTLINE[v]) {
                    s_figure[k] = OUTLINE[v];
                    break;
                }
            }
        }
    }
    s_target = s_figure;
}

// Big kawaii eye, 5x8, under the lash line. '.' leaves the skin.
static const char *const EYE[8] = {
    "LLLLL", "LdddL", "dwwdd", "dwwdd", "ddddd", "mmmmm", "mmmwm", ".lll.",
};

static uint8_t eye_colour(char c)
{
    switch (c) {
    case 'L': return SCENE_LASH;
    case 'd': return SCENE_IRIS_DARK;
    case 'w': return SCENE_WHITE;
    case 'm': return SCENE_IRIS;
    case 'l': return SCENE_IRIS_LIGHT;
    default:  return 0;
    }
}

typedef struct {
    float ph;    // dance phase
    float am;    // dance amplitude, 0 while muted
    float lvl;   // mic level 0..1
    bool muted;
    uint32_t tick;
    int b;       // bounce (upper body offset, <= 0)
    int hx;      // head centre x
} pose_t;

static void draw_arms(const pose_t *p)
{
    const int hx = p->hx;
    const int b = p->b;
    begin_part();
    for (int s = -1; s <= 1; s += 2) {
        const float sx = (float)(hx + s * 5);
        const float sy = (float)(47 + b);
        float x1;
        float y1;
        if (!p->muted) {
            const float a = -sinf(p->ph) * (float)s;
            const float up = fmaxf(0.0f, a) * fminf(1.0f, p->am * 1.5f);
            x1 = (float)hx + (float)s * (9.0f + 3.0f * up);
            y1 = (float)(55 + b) - 15.0f * up;
        } else if (s < 0) {
            x1 = (float)(hx - 2);  // hand up to her mouth: "shh"
            y1 = (float)(45 + b);
        } else {
            x1 = (float)(hx + s * 8);
            y1 = (float)(55 + b);
        }
        const float mx = sx + (x1 - sx) * 0.4f;
        const float my = sy + (y1 - sy) * 0.4f;
        stroke(sx, sy, mx, my, 0.8f, 0.8f, SCENE_SKIN);
        stroke(mx, my, x1, y1, 0.9f, 1.7f, SCENE_BLACK);  // flared sleeve
        disc(x1 + (mx - x1) * 0.15f, y1 + (my - y1) * 0.15f, 1.6f, SCENE_HAIR);  // teal cuff
        disc(x1, y1, 1.2f, SCENE_SKIN);
        if (p->muted && s < 0) {
            rect((float)(hx - 2), (float)(38 + b), 2, 6, SCENE_SKIN);  // finger over her lips
        }
    }
    end_part();
}

static void draw_miku(const pose_t *p)
{
    const int hx = p->hx;
    const int b = p->b;
    const float ph = p->ph;
    const float am = p->am;
    const float sw = sinf(ph - 0.7f) * am * 5.0f;

    memset(s_figure, 0, sizeof s_figure);

    // twin tails, swinging a little behind the beat
    begin_part();
    for (int s = -1; s <= 1; s += 2) {
        const float ax = (float)(hx + s * 15);
        const float ay = (float)(19 + b);
        for (int pass = 0; pass < 3; pass++) {
            const int from = pass == 0 ? 0 : pass == 1 ? 8 : 6;
            const int to = pass == 0 ? 60 : pass == 1 ? 50 : 28;
            for (int i = from; i <= to; i++) {
                const float t = (float)i / 60.0f;
                const float x = ax + (float)s * 9.0f * sinf(t * 1.6f) + sw * t * t;
                const float y = ay + t * 44.0f - (float)b * t * 0.5f;
                const float r = (1.8f + 3.4f * sinf(fminf(1.0f, t * 1.3f) * PI * 0.8f)) *
                                (1.0f - t * t * t * 0.75f);
                if (pass == 0) {
                    disc(x, y, r, SCENE_HAIR);
                } else if (pass == 1) {
                    px(x + (float)s * r * 0.45f, y, SCENE_HAIR_SHADE);
                } else {
                    px(x - (float)s * r * 0.5f, y, SCENE_HAIR_SHINE);
                }
            }
        }
    }
    end_part();

    // legs and boots, stepping with the beat
    begin_part();
    for (int s = -1; s <= 1; s += 2) {
        const int lift = rnd(fmaxf(0.0f, sinf(ph) * (float)-s) * 2.0f * am);
        const int lx = s < 0 ? hx - 4 : hx + 1;
        const int top = 58 + b;
        const int boot = 62 - lift;
        const int foot = 69 - lift;
        if (boot > top) {
            rect((float)lx, (float)top, 3, boot - top, SCENE_SKIN);
        }
        rect((float)lx, (float)boot, 3, foot - boot + 1, SCENE_BLACK);
        rect((float)lx, (float)boot, 3, 1, SCENE_HAIR);
    }
    end_part();

    // pleated skirt with a teal hem
    begin_part();
    for (int y = 52; y <= 58; y++) {
        const int hw = rnd(6.0f + (float)(y - 52) * 1.1f);
        for (int x = -hw; x < hw; x++) {
            uint8_t c = SCENE_BLACK;
            if (y == 58) {
                c = SCENE_HAIR;
            } else if ((x + hw) % 3 == 2 && y > 53) {
                c = SCENE_BLACK_SHADE;
            }
            px((float)(hx + x), (float)(y + b), c);
        }
    }
    end_part();

    // grey top with the teal tie
    begin_part();
    rect((float)(hx - 1), (float)(43 + b), 2, 2, SCENE_SKIN_SHADE);
    for (int y = 45; y <= 52; y++) {
        const int hw = y < 47 ? 4 + (y - 45) : 6;
        for (int x = -hw; x < hw; x++) {
            px((float)(hx + x), (float)(y + b), (x == -hw || x == hw - 1) ? SCENE_GREY_SHADE : SCENE_GREY);
        }
    }
    rect((float)(hx - 4), (float)(45 + b), 8, 1, SCENE_HAIR);
    rect((float)(hx - 1), (float)(45 + b), 2, 1, SCENE_HAIR_SHADE);
    rect((float)(hx - 1), (float)(46 + b), 2, 5, SCENE_HAIR);
    end_part();

    if (!p->muted) {
        draw_arms(p);
    }

    // red and white scarf
    begin_part();
    ell((float)hx, (float)(45 + b), 7.0f, 1.6f, SCENE_RED);
    rect((float)(hx + 2), (float)(45 + b), 3, 7, SCENE_RED);
    rect((float)(hx + 2), (float)(48 + b), 3, 1, SCENE_FUR);
    rect((float)(hx + 2), (float)(50 + b), 3, 1, SCENE_FUR);
    end_part();

    // head: hair, face, pointed bangs parted in the middle, long side locks
    begin_part();
    ell((float)hx, (float)(29 + b), 17.0f, 15.0f, SCENE_HAIR);
    ell((float)hx, (float)(34 + b), 13.0f, 10.0f, SCENE_SKIN);
    for (int y = 14 + b; y <= 31 + b; y++) {
        for (int x = hx - 17; x <= hx + 17; x++) {
            const float dx = ((float)x + 0.5f - (float)hx) / 17.0f;
            const float dy = ((float)y + 0.5f - (float)(29 + b)) / 15.0f;
            if (dx * dx + dy * dy > 1.0f) {
                continue;
            }
            const int k = ((x - hx) % 6 + 6) % 6;
            const int edge = 27 + b + (3 - (k > 3 ? k - 3 : 3 - k));
            if (y <= edge) {
                px((float)x, (float)y, y == edge ? SCENE_HAIR_SHADE : SCENE_HAIR);
            }
        }
    }
    for (int s = -1; s <= 1; s += 2) {
        stroke((float)(hx + s * 13), (float)(27 + b), (float)(hx + s * 14), (float)(48 + b), 1.6f, 0.7f, SCENE_HAIR);
    }
    rect((float)(hx - 10), (float)(18 + b), 4, 1, SCENE_HAIR_SHINE);
    rect((float)(hx - 12), (float)(19 + b), 3, 1, SCENE_HAIR_SHINE);
    rect((float)(hx + 6), (float)(18 + b), 3, 1, SCENE_HAIR_SHINE);
    end_part();

    // hair ties and headset ear cups
    begin_part();
    for (int s = -1; s <= 1; s += 2) {
        rect((float)(hx + s * 15 - 2), (float)(17 + b), 4, 4, SCENE_BLACK);
        px((float)(hx + s * 15 - 2), (float)(17 + b), SCENE_PINK);
        px((float)(hx + s * 15 + 1), (float)(17 + b), SCENE_PINK);
        rect((float)(hx + s * 17 - 1), (float)(31 + b), 3, 6, SCENE_HEADSET);
        px((float)(hx + s * 17), (float)(33 + b), SCENE_HAIR);
        px((float)(hx + s * 17), (float)(34 + b), SCENE_HAIR);
    }
    end_part();

    // headset mic arm
    for (int k = 0; k <= 7; k++) {
        px((float)(hx - 16 + k), (float)(37 + b + rnd((float)k * 0.55f)), SCENE_HEADSET);
    }
    rect((float)(hx - 9), (float)(40 + b), 2, 2, SCENE_HEADSET);

    // eyes: open, blinking, or happily closed while muted
    const bool blink = !p->muted && p->tick % 50 >= 47;  // every 4 s
    for (int s = -1; s <= 1; s += 2) {
        const int ex = s < 0 ? hx - 7 : hx + 6;
        const int ey = 35 + b;
        if (p->muted) {
            static const int8_t ARCH[5][2] = {{-2, 2}, {-1, 1}, {0, 1}, {1, 1}, {2, 2}};
            for (int i = 0; i < 5; i++) {
                px((float)(ex + ARCH[i][0]), (float)(ey + ARCH[i][1]), SCENE_LASH);
            }
        } else if (blink) {
            for (int dx = -1; dx <= 1; dx++) {
                px((float)(ex + dx), (float)(ey + 2), SCENE_LASH);
            }
            px((float)(ex - 2), (float)(ey + 1), SCENE_LASH);
            px((float)(ex + 2), (float)(ey + 1), SCENE_LASH);
        } else {
            for (int r = 0; r < 8; r++) {
                for (int c = 0; c < 5; c++) {
                    const uint8_t col = eye_colour(EYE[r][c]);
                    if (col) {
                        px((float)(ex - 2 + c), (float)(ey - 3 + r), col);
                    }
                }
            }
            px((float)(ex + s * 3), (float)(ey - 4), SCENE_LASH);  // outer flick
        }
        for (int dx = 0; dx < 3; dx++) {
            px((float)(ex - 2 + dx + s), (float)(ey + 5), SCENE_BLUSH);
        }
    }

    // mouth: a little smile, opening as she sings
    if (p->muted) {
        rect((float)(hx - 1), (float)(41 + b), 3, 1, SCENE_MOUTH);
    } else if (p->lvl < 0.35f) {
        px((float)(hx - 1), (float)(41 + b), SCENE_MOUTH);
        px((float)hx, (float)(42 + b), SCENE_MOUTH);
        px((float)(hx + 1), (float)(41 + b), SCENE_MOUTH);
    } else {
        const bool wide = p->lvl > 0.65f;
        rect((float)(hx - 1), (float)(41 + b), 3, wide ? 3 : 2, SCENE_MOUTH);
        px((float)hx, (float)((wide ? 43 : 42) + b), SCENE_TONGUE);
    }

    // Santa hat, its tip flopping with the beat
    begin_part();
    const float hs = sinf(ph - 1.1f) * am * 3.0f;
    float tip_x = 0.0f;
    float tip_y = 0.0f;
    for (int i = 0; i <= 40; i++) {
        const float t = (float)i / 40.0f;
        const float u = 1.0f - t;
        const float x = u * u * (float)hx + 2.0f * u * t * (float)(hx + 4) + t * t * ((float)(hx + 12) + hs);
        const float y = u * u * (float)(15 + b) + 2.0f * u * t * (float)(6 + b) + t * t * (float)(11 + b);
        disc(x, y, 7.5f - 6.0f * t, SCENE_RED);
        tip_x = x;
        tip_y = y;
    }
    const int brim_row = 16 + b;
    if (brim_row >= 0 && brim_row < W) {
        memset(&s_layer[brim_row * W], 0, (size_t)(W - brim_row) * W);  // nothing below the brim
    }
    ell((float)hx, (float)(17 + b), 15.0f, 2.2f, SCENE_FUR_SHADE);
    ell((float)hx, (float)(16 + b), 15.0f, 1.8f, SCENE_FUR);
    disc(tip_x, tip_y, 2.2f, SCENE_FUR);
    end_part();

    if (p->muted) {
        draw_arms(p);  // the "shh" hand goes over her face
    }
}

/* ---------- background and frame ---------- */

static const int8_t STARS[10][2] = {
    {12, 22}, {20, 12}, {31, 6}, {58, 8}, {66, 16}, {70, 30}, {9, 36}, {73, 44}, {16, 48}, {62, 26},
};

static uint32_t next_rng(scene_t *s)
{
    uint32_t x = s->rng;  // xorshift32
    x ^= x << 13;
    x ^= x >> 17;
    x ^= x << 5;
    s->rng = x;
    return x;
}

static float rand01(scene_t *s)
{
    return (float)(next_rng(s) >> 8) / 16777216.0f;
}

static void put(scene_t *s, float x, float y, uint8_t c)
{
    const int xi = rnd(x);
    const int yi = rnd(y);
    if (xi >= 0 && yi >= 0 && xi < W && yi < W) {
        s->px[yi * W + xi] = c;
    }
}

static void put_plus(scene_t *s, float x, float y, uint8_t c)
{
    put(s, x, y, c);
    put(s, x - 1.0f, y, c);
    put(s, x + 1.0f, y, c);
    put(s, x, y - 1.0f, c);
    put(s, x, y + 1.0f, c);
}

static void draw_flakes(scene_t *s, bool front)
{
    for (int i = 0; i < SCENE_FLAKES; i++) {
        const scene_flake_t *f = &s->flakes[i];
        if (f->front != front) {
            continue;
        }
        if (f->big) {
            put_plus(s, f->x, f->y, SCENE_SNOW);
        } else {
            put(s, f->x, f->y, SCENE_SNOW);
        }
    }
}

static void render(scene_t *s, bool live, float lvl, float am)
{
    pose_t p = {
        .ph = s->phase,
        .am = am,
        .lvl = lvl,
        .muted = !live,
        .tick = s->tick,
    };
    p.b = rnd(-fabsf(sinf(p.ph)) * 2.0f * am);
    p.hx = 40 + rnd(sinf(p.ph) * 1.5f * am);
    draw_miku(&p);

    memset(s->px, SCENE_BG, sizeof s->px);
    for (int i = 0; i < 10; i++) {
        const int x = STARS[i][0];
        const int y = STARS[i][1];
        const uint32_t tw = ((uint32_t)(x * 7 + y) + s->tick / 6) % 9;  // twinkle
        if (tw == 0) {
            put_plus(s, (float)x, (float)y, SCENE_STAR);
        } else if (tw < 6) {
            put(s, (float)x, (float)y, SCENE_STAR);
        }
    }
    draw_flakes(s, false);
    for (int x = 0; x < W; x++) {
        const int g = 70 - (sinf((float)x * 0.3f) > 0.55f ? 1 : 0);
        put(s, (float)x, (float)g, SCENE_SNOW);
        for (int y = g + 1; y < W; y++) {
            put(s, (float)x, (float)y, SCENE_GROUND);
        }
    }
    for (int dx = -7; dx <= 7; dx++) {
        put(s, (float)(p.hx + dx), 70.0f, SCENE_SHADOW);
    }
    for (int dx = -5; dx <= 5; dx++) {
        put(s, (float)(p.hx + dx), 71.0f, SCENE_SHADOW);
    }
    for (int k = 0; k < W * W; k++) {
        if (s_figure[k]) {
            s->px[k] = s_figure[k];
        }
    }
    draw_flakes(s, true);
    for (int i = 0; i < SCENE_SPARKS; i++) {
        const scene_spark_t *sp = &s->sparks[i];
        if (sp->life > 3) {
            put_plus(s, sp->x, sp->y, SCENE_STAR);
        } else if (sp->life > 0) {
            put(s, sp->x, sp->y, SCENE_STAR);
        }
    }
}

void scene_init(scene_t *s, uint32_t seed)
{
    memset(s, 0, sizeof *s);
    s->rng = seed ? seed : 0x9E3779B9u;  // xorshift never leaves 0
    for (int i = 0; i < SCENE_FLAKES; i++) {
        scene_flake_t *f = &s->flakes[i];
        f->x = rand01(s) * W;
        f->y = rand01(s) * W;
        f->speed = 0.18f + rand01(s) * 0.3f;
        f->big = rand01(s) < 0.2f;
        f->wave = rand01(s) * 6.0f;
        f->front = rand01(s) < 0.3f;
    }
    render(s, false, 0.0f, 0.0f);
}

void scene_step(scene_t *s, bool live, int level)
{
    const float lvl = (float)(level < 0 ? 0 : level > 100 ? 100 : level) / 100.0f;
    const float am = live ? 0.25f + lvl * 0.85f : 0.0f;
    s->tick++;
    if (live) {
        s->phase += 0.07f + lvl * 0.42f;
        if (s->phase >= TAU) {
            s->phase -= TAU;
        }
    }
    s->wave += 0.05f;
    if (s->wave >= TAU) {
        s->wave -= TAU;
    }

    const float fall = live ? 1.0f : 0.6f;
    for (int i = 0; i < SCENE_FLAKES; i++) {
        scene_flake_t *f = &s->flakes[i];
        f->y += f->speed * fall;
        f->x += sinf(f->wave + s->wave) * 0.12f;
        if (f->y > W + 1) {
            f->y = -2.0f;
            f->x = rand01(s) * W;
        }
    }

    for (int i = 0; i < SCENE_SPARKS; i++) {
        if (s->sparks[i].life > 0) {
            s->sparks[i].life--;
        }
    }
    if (live && lvl > 0.7f && rand01(s) < 0.25f) {
        for (int i = 0; i < SCENE_SPARKS; i++) {
            if (s->sparks[i].life == 0) {
                s->sparks[i].x = (int8_t)(14.0f + rand01(s) * 52.0f);
                s->sparks[i].y = (int8_t)(8.0f + rand01(s) * 30.0f);
                s->sparks[i].life = 7;
                break;
            }
        }
    }

    render(s, live, lvl, am);
}
