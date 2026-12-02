# Pure-C protocol parser and pad state logic. No ESP-IDF APIs in here, so the
# same sources build for the host unit tests in test/host/.
idf_component_register(
    SRCS "proto.c" "pad.c" "scene.c"
    INCLUDE_DIRS "include"
)
