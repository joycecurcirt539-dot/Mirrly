#ifndef MIRRLY_HEADLESS_ENGINE_H
#define MIRRLY_HEADLESS_ENGINE_H

#include "mirrly_native.h"

struct mirrly_headless_engine;

mirrly_result
mirrly_headless_engine_create(const mirrly_session_options* options,
                              const mirrly_callbacks* callbacks,
                              struct mirrly_headless_engine** out_engine);

mirrly_result
mirrly_headless_engine_start(struct mirrly_headless_engine* engine);

mirrly_result
mirrly_headless_engine_stop(struct mirrly_headless_engine* engine);

void
mirrly_headless_engine_destroy(struct mirrly_headless_engine* engine);

mirrly_result
mirrly_headless_engine_set_surface(struct mirrly_headless_engine* engine,
                                   const mirrly_surface_desc* surface);

mirrly_result
mirrly_headless_engine_resize(struct mirrly_headless_engine* engine,
                              int32_t width,
                              int32_t height,
                              float rasterization_scale);

mirrly_result
mirrly_headless_engine_send_key(struct mirrly_headless_engine* engine,
                                int32_t android_keycode,
                                mirrly_key_action action,
                                uint32_t meta_state);

mirrly_result
mirrly_headless_engine_send_text(struct mirrly_headless_engine* engine,
                                 const char* utf8_text);

mirrly_result
mirrly_headless_engine_send_pointer(struct mirrly_headless_engine* engine,
                                    int64_t pointer_id,
                                    int32_t action,
                                    float normalized_x,
                                    float normalized_y,
                                    uint32_t buttons);

mirrly_result
mirrly_headless_engine_send_scroll(struct mirrly_headless_engine* engine,
                                   float normalized_x,
                                   float normalized_y,
                                   float horizontal_delta,
                                   float vertical_delta);

mirrly_result
mirrly_headless_engine_set_display_power(
    struct mirrly_headless_engine* engine,
    bool display_on);

mirrly_result
mirrly_headless_engine_get_stats(struct mirrly_headless_engine* engine,
                                 mirrly_session_stats* out_stats);

#endif
