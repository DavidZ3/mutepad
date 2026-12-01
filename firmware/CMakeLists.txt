cmake_minimum_required(VERSION 3.16)

# Reported to the host in the v2 handshake ("fw=") and the boot announcement.
set(PROJECT_VER "2.0.0-dev")

include($ENV{IDF_PATH}/tools/cmake/project.cmake)
project(mutepad)
