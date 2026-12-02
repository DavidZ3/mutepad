cmake_minimum_required(VERSION 3.16)

# Reported to the host in the v2 handshake ("fw=") and the boot announcement.
# CI sets MUTEPAD_VERSION from the release tag; local builds are "-dev".
if(DEFINED ENV{MUTEPAD_VERSION})
    set(PROJECT_VER "$ENV{MUTEPAD_VERSION}")
else()
    set(PROJECT_VER "3.0.0-dev")
endif()

include($ENV{IDF_PATH}/tools/cmake/project.cmake)
project(mutepad)
