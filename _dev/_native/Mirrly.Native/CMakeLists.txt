cmake_minimum_required(VERSION 3.26)

project(MirrlyNative LANGUAGES C)

if(NOT CMAKE_CONFIGURATION_TYPES AND NOT CMAKE_BUILD_TYPE)
    set(CMAKE_BUILD_TYPE Release CACHE STRING "Choose the build type (Release, Debug, RelWithDebInfo)" FORCE)
endif()

option(MIRRLY_NATIVE_WITH_SCRCPY_ENGINE
       "Build the experimental in-process scrcpy headless engine" OFF)

add_library(mirrly_native SHARED
    src/mirrly_native.c
    src/session_stub.c)

set_target_properties(
    mirrly_native
    PROPERTIES
        PREFIX ""
        OUTPUT_NAME "Mirrly.Native")

target_include_directories(
    mirrly_native
    PUBLIC
        ${CMAKE_CURRENT_SOURCE_DIR}/include)

target_compile_definitions(
    mirrly_native
    PRIVATE
        MIRRLY_NATIVE_BUILD)

target_link_options(
    mirrly_native
    PRIVATE
        $<$<AND:$<BOOL:${MINGW}>,$<CONFIG:Release>>:-s>)

if(MIRRLY_NATIVE_WITH_SCRCPY_ENGINE)
    set(SCRCPY_ROOT "${CMAKE_CURRENT_SOURCE_DIR}/../../third_party/scrcpy")
    set(SCRCPY_APP_SRC "${SCRCPY_ROOT}/app/src")

    find_package(PkgConfig REQUIRED)
    pkg_check_modules(LIBAVCODEC REQUIRED IMPORTED_TARGET libavcodec)
    pkg_check_modules(LIBAVFORMAT REQUIRED IMPORTED_TARGET libavformat)
    pkg_check_modules(LIBAVUTIL REQUIRED IMPORTED_TARGET libavutil)
    pkg_check_modules(LIBSWSCALE REQUIRED IMPORTED_TARGET libswscale)
    pkg_check_modules(SDL3 REQUIRED IMPORTED_TARGET sdl3)

    target_sources(
        mirrly_native
        PRIVATE
            src/headless/scrcpy_headless_engine.c
            src/audio/mirrly_wasapi_audio_renderer.c
            src/render/mirrly_d3d11_renderer.c
            ${SCRCPY_APP_SRC}/adb/adb.c
            ${SCRCPY_APP_SRC}/adb/adb_device.c
            ${SCRCPY_APP_SRC}/adb/adb_parser.c
            ${SCRCPY_APP_SRC}/adb/adb_tunnel.c
            ${SCRCPY_APP_SRC}/compat.c
            ${SCRCPY_APP_SRC}/control_msg.c
            ${SCRCPY_APP_SRC}/decoder.c
            ${SCRCPY_APP_SRC}/demuxer.c
            ${SCRCPY_APP_SRC}/device_msg.c
            ${SCRCPY_APP_SRC}/hwdec.c
            ${SCRCPY_APP_SRC}/options.c
            ${SCRCPY_APP_SRC}/packet_merger.c
            ${SCRCPY_APP_SRC}/recorder.c
            ${SCRCPY_APP_SRC}/server.c
            ${SCRCPY_APP_SRC}/trait/frame_source.c
            ${SCRCPY_APP_SRC}/trait/packet_source.c
            ${SCRCPY_APP_SRC}/util/env.c
            ${SCRCPY_APP_SRC}/util/file.c
            ${SCRCPY_APP_SRC}/util/intr.c
            ${SCRCPY_APP_SRC}/util/log.c
            ${SCRCPY_APP_SRC}/util/memory.c
            ${SCRCPY_APP_SRC}/util/net.c
            ${SCRCPY_APP_SRC}/util/net_intr.c
            ${SCRCPY_APP_SRC}/util/process.c
            ${SCRCPY_APP_SRC}/util/process_intr.c
            ${SCRCPY_APP_SRC}/util/rand.c
            ${SCRCPY_APP_SRC}/util/str.c
            ${SCRCPY_APP_SRC}/util/strbuf.c
            ${SCRCPY_APP_SRC}/util/thread.c
            ${SCRCPY_APP_SRC}/util/tick.c)

    if(WIN32)
        target_sources(
            mirrly_native
            PRIVATE
                ${SCRCPY_APP_SRC}/util/command.c
                ${SCRCPY_APP_SRC}/sys/win/file.c
                ${SCRCPY_APP_SRC}/sys/win/process.c)
        target_link_libraries(mirrly_native PRIVATE ws2_32)
    else()
        target_sources(
            mirrly_native
            PRIVATE
                ${SCRCPY_APP_SRC}/sys/unix/file.c
                ${SCRCPY_APP_SRC}/sys/unix/process.c)
    endif()

    target_include_directories(
        mirrly_native
        PRIVATE
            ${SCRCPY_APP_SRC}
            ${CMAKE_CURRENT_SOURCE_DIR}/src
            ${CMAKE_CURRENT_SOURCE_DIR}/scrcpy_config)

    target_compile_definitions(
        mirrly_native
        PRIVATE
            MIRRLY_NATIVE_WITH_SCRCPY_ENGINE
            PORTABLE)

    target_link_libraries(
        mirrly_native
        PRIVATE
            PkgConfig::LIBAVCODEC
            PkgConfig::LIBAVFORMAT
            PkgConfig::LIBAVUTIL
            PkgConfig::LIBSWSCALE
            PkgConfig::SDL3)

    if(WIN32)
        target_link_libraries(
            mirrly_native
            PRIVATE
                d3d11
                dxgi
                ole32
                ksguid
                uuid)
    endif()
endif()
