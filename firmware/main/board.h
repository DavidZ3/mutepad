// Board support for the Waveshare ESP32-S3-Touch-LCD-1.28:
// GC9A01 240x240 round SPI display, CST816S I2C touch, PWM backlight.
#pragma once

#include <stdint.h>
#include "lvgl.h"

#define BOARD_LCD_H_RES 240
#define BOARD_LCD_V_RES 240

// Bring up SPI, panel, I2C, touch, backlight and the LVGL port task.
// Returns the LVGL display with the touch input already attached.
lv_disp_t *board_init(void);

// Backlight brightness, 0..100 %.
void board_set_backlight(uint8_t percent);

// Rotate the display by quarter turns clockwise (0..3). LVGL remaps touch to match.
// Call with the LVGL port lock held.
void board_set_rotation(int quarter_turns);
