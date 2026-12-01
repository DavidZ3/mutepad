idf_component_register(
    SRCS "main.c" "board.c" "ui.c"
    INCLUDE_DIRS "."
    REQUIRES driver esp_lcd esp_timer esp_app_format padcore
)
