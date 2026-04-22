#include "mirrly_native.h"

#if defined(MIRRLY_NATIVE_WITH_SCRCPY_ENGINE)
#include "headless/mirrly_headless_engine.h"
#endif

#include <stdlib.h>
#include <string.h>

struct mirrly_session {
    bool started;
    struct mirrly_session_options options;
    struct mirrly_callbacks callbacks;
    struct mirrly_surface_desc surface;
    struct mirrly_session_stats stats;
    char* adb_path;
    char* server_jar_path;
    char* serial;
    char* profile_id;
    char* recording_path;
    char* recording_format;
    char* audio_source;
    char* video_codec;
    char* audio_codec;
    char* video_codec_options;
    char* audio_codec_options;
    char* video_encoder;
    char* audio_encoder;
    char* max_fps;
    char* port_range;
    char* audio_output_device;
#if defined(MIRRLY_NATIVE_WITH_SCRCPY_ENGINE)
    struct mirrly_headless_engine* engine;
#endif
};

static mirrly_result
validate_session(mirrly_session_handle session) {
    return session ? MIRRLY_RESULT_OK : MIRRLY_RESULT_INVALID_ARGUMENT;
}

static char*
duplicate_string(const char* value) {
    if (!value) {
        return NULL;
    }

    size_t length = strlen(value);
    char* copy = malloc(length + 1);
    if (!copy) {
        return NULL;
    }

    memcpy(copy, value, length + 1);
    return copy;
}

static void
free_option_copies(struct mirrly_session* session) {
    free(session->adb_path);
    free(session->server_jar_path);
    free(session->serial);
    free(session->profile_id);
    free(session->recording_path);
    free(session->recording_format);
    free(session->audio_source);
    free(session->video_codec);
    free(session->audio_codec);
    free(session->video_codec_options);
    free(session->audio_codec_options);
    free(session->video_encoder);
    free(session->audio_encoder);
    free(session->max_fps);
    free(session->port_range);
    free(session->audio_output_device);
}

static void
emit_log(struct mirrly_session* session, mirrly_log_level level,
         const char* message) {
    if (session->callbacks.on_log && message) {
        session->callbacks.on_log(session->callbacks.context, level, message);
    }
}

static void
emit_event(struct mirrly_session* session, const char* event_name) {
    if (session->callbacks.on_session_event && event_name) {
        session->callbacks.on_session_event(session->callbacks.context,
                                            event_name);
    }
}

static mirrly_result
initialize_session(struct mirrly_session* session,
                   const mirrly_session_options* options,
                   const mirrly_callbacks* callbacks) {
    session->adb_path = duplicate_string(options->adb_path);
    session->server_jar_path = duplicate_string(options->server_jar_path);
    session->serial = duplicate_string(options->serial);
    session->profile_id = duplicate_string(options->profile_id);
    session->recording_path = duplicate_string(options->recording_path);
    session->recording_format = duplicate_string(options->recording_format);
    session->audio_source = duplicate_string(options->audio_source);
    session->video_codec = duplicate_string(options->video_codec);
    session->audio_codec = duplicate_string(options->audio_codec);
    session->video_codec_options = duplicate_string(options->video_codec_options);
    session->audio_codec_options = duplicate_string(options->audio_codec_options);
    session->video_encoder = duplicate_string(options->video_encoder);
    session->audio_encoder = duplicate_string(options->audio_encoder);
    session->max_fps = duplicate_string(options->max_fps);
    session->port_range = duplicate_string(options->port_range);
    session->audio_output_device = duplicate_string(options->audio_output_device);

    if (!session->adb_path || !session->server_jar_path
            || !session->serial || !session->profile_id
            || (options->recording_path && !session->recording_path)
            || (options->recording_format && !session->recording_format)
            || (options->audio_source && !session->audio_source)
            || (options->video_codec && !session->video_codec)
            || (options->audio_codec && !session->audio_codec)
            || (options->video_codec_options && !session->video_codec_options)
            || (options->audio_codec_options && !session->audio_codec_options)
            || (options->video_encoder && !session->video_encoder)
            || (options->audio_encoder && !session->audio_encoder)
            || (options->max_fps && !session->max_fps)
            || (options->port_range && !session->port_range)
            || (options->audio_output_device && !session->audio_output_device)) {
        free_option_copies(session);
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    session->options = *options;
    session->options.adb_path = session->adb_path;
    session->options.server_jar_path = session->server_jar_path;
    session->options.serial = session->serial;
    session->options.profile_id = session->profile_id;
    session->options.recording_path = session->recording_path;
    session->options.recording_format = session->recording_format;
    session->options.audio_source = session->audio_source;
    session->options.video_codec = session->video_codec;
    session->options.audio_codec = session->audio_codec;
    session->options.video_codec_options = session->video_codec_options;
    session->options.audio_codec_options = session->audio_codec_options;
    session->options.video_encoder = session->video_encoder;
    session->options.audio_encoder = session->audio_encoder;
    session->options.max_fps = session->max_fps;
    session->options.port_range = session->port_range;
    session->options.video_bit_rate = options->video_bit_rate;
    session->options.audio_bit_rate = options->audio_bit_rate;
    session->options.screen_off_timeout_seconds =
        options->screen_off_timeout_seconds;
    session->options.force_adb_forward = options->force_adb_forward;
    session->options.audio_output_device = session->audio_output_device;
    session->options.audio_output_buffer_ms = options->audio_output_buffer_ms;
    session->options.audio_volume_percent = options->audio_volume_percent;
    session->options.audio_muted = options->audio_muted;

    if (callbacks) {
        session->callbacks = *callbacks;
    }

    session->surface.kind = MIRRLY_SURFACE_NONE;

#if defined(MIRRLY_NATIVE_WITH_SCRCPY_ENGINE)
    mirrly_result engine_result =
        mirrly_headless_engine_create(&session->options, &session->callbacks,
                                      &session->engine);
    if (engine_result != MIRRLY_RESULT_OK) {
        free_option_copies(session);
        return engine_result;
    }
#endif

    return MIRRLY_RESULT_OK;
}

mirrly_result
mirrly_session_create(const mirrly_session_options* options,
                      const mirrly_callbacks* callbacks,
                      mirrly_session_handle* out_session) {
    if (!options || !out_session || !options->adb_path || !options->server_jar_path
            || !options->serial || !options->profile_id) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    struct mirrly_session* session = malloc(sizeof(*session));
    if (!session) {
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    memset(session, 0, sizeof(*session));
    mirrly_result result = initialize_session(session, options, callbacks);
    if (result != MIRRLY_RESULT_OK) {
        free(session);
        return result;
    }

    emit_log(session, MIRRLY_LOG_INFO,
             "Mirrly.Native created headless session scaffold.");
    emit_event(session, "session-created");

    *out_session = session;
    return MIRRLY_RESULT_OK;
}

mirrly_result
mirrly_session_start(mirrly_session_handle session) {
    mirrly_result result = validate_session(session);
    if (result != MIRRLY_RESULT_OK) {
        return result;
    }

    if (session->started) {
        return MIRRLY_RESULT_OK;
    }

#if defined(MIRRLY_NATIVE_WITH_SCRCPY_ENGINE)
    result = mirrly_headless_engine_start(session->engine);
    if (result == MIRRLY_RESULT_OK) {
        session->started = true;
        emit_event(session, "session-started");
    }
    return result;
#else
    emit_log(session, MIRRLY_LOG_WARN,
             "Mirrly.Native headless engine is scaffolded but not wired to vendored scrcpy yet.");
    emit_event(session, "session-start-pending");
    return MIRRLY_RESULT_NOT_SUPPORTED;
#endif
}

mirrly_result
mirrly_session_stop(mirrly_session_handle session) {
    mirrly_result result = validate_session(session);
    if (result != MIRRLY_RESULT_OK) {
        return result;
    }

#if defined(MIRRLY_NATIVE_WITH_SCRCPY_ENGINE)
    result = mirrly_headless_engine_stop(session->engine);
    if (result != MIRRLY_RESULT_OK) {
        return result;
    }
#endif
    session->started = false;
    emit_event(session, "session-stopped");
    return MIRRLY_RESULT_OK;
}

void
mirrly_session_destroy(mirrly_session_handle session) {
    if (!session) {
        return;
    }

    emit_event(session, "session-destroyed");
#if defined(MIRRLY_NATIVE_WITH_SCRCPY_ENGINE)
    mirrly_headless_engine_destroy(session->engine);
#endif
    free_option_copies(session);
    free(session);
}

mirrly_result
mirrly_session_set_surface(mirrly_session_handle session,
                           const mirrly_surface_desc* surface) {
    if (!surface) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    if (validate_session(session) != MIRRLY_RESULT_OK) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    session->surface = *surface;
    emit_event(session, "surface-updated");
#if defined(MIRRLY_NATIVE_WITH_SCRCPY_ENGINE)
    return mirrly_headless_engine_set_surface(session->engine, surface);
#else
    return MIRRLY_RESULT_NOT_SUPPORTED;
#endif
}

mirrly_result
mirrly_session_resize(mirrly_session_handle session,
                      int32_t width,
                      int32_t height,
                      float rasterization_scale) {
    if (validate_session(session) != MIRRLY_RESULT_OK) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    session->surface.width = width;
    session->surface.height = height;
    session->surface.rasterization_scale = rasterization_scale;
    emit_event(session, "surface-resized");
#if defined(MIRRLY_NATIVE_WITH_SCRCPY_ENGINE)
    return mirrly_headless_engine_resize(session->engine, width, height,
                                         rasterization_scale);
#else
    return MIRRLY_RESULT_NOT_SUPPORTED;
#endif
}

mirrly_result
mirrly_session_send_key(mirrly_session_handle session,
                        int32_t android_keycode,
                        mirrly_key_action action,
                        uint32_t meta_state) {
#if defined(MIRRLY_NATIVE_WITH_SCRCPY_ENGINE)
    if (validate_session(session) != MIRRLY_RESULT_OK) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    return mirrly_headless_engine_send_key(session->engine, android_keycode,
                                           action, meta_state);
#else
    (void) android_keycode;
    (void) action;
    (void) meta_state;
    return validate_session(session) == MIRRLY_RESULT_OK
        ? MIRRLY_RESULT_NOT_SUPPORTED
        : MIRRLY_RESULT_INVALID_ARGUMENT;
#endif
}

mirrly_result
mirrly_session_send_text(mirrly_session_handle session,
                         const char* utf8_text) {
#if defined(MIRRLY_NATIVE_WITH_SCRCPY_ENGINE)
    if (validate_session(session) != MIRRLY_RESULT_OK) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    return mirrly_headless_engine_send_text(session->engine, utf8_text);
#else
    (void) utf8_text;
    return validate_session(session) == MIRRLY_RESULT_OK
        ? MIRRLY_RESULT_NOT_SUPPORTED
        : MIRRLY_RESULT_INVALID_ARGUMENT;
#endif
}

mirrly_result
mirrly_session_send_pointer(mirrly_session_handle session,
                            int64_t pointer_id,
                            int32_t action,
                            float normalized_x,
                            float normalized_y,
                            uint32_t buttons) {
#if defined(MIRRLY_NATIVE_WITH_SCRCPY_ENGINE)
    if (validate_session(session) != MIRRLY_RESULT_OK) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    return mirrly_headless_engine_send_pointer(session->engine, pointer_id,
                                               action, normalized_x,
                                               normalized_y, buttons);
#else
    (void) pointer_id;
    (void) action;
    (void) normalized_x;
    (void) normalized_y;
    (void) buttons;
    return validate_session(session) == MIRRLY_RESULT_OK
        ? MIRRLY_RESULT_NOT_SUPPORTED
        : MIRRLY_RESULT_INVALID_ARGUMENT;
#endif
}

mirrly_result
mirrly_session_send_scroll(mirrly_session_handle session,
                           float normalized_x,
                           float normalized_y,
                           float horizontal_delta,
                           float vertical_delta) {
#if defined(MIRRLY_NATIVE_WITH_SCRCPY_ENGINE)
    if (validate_session(session) != MIRRLY_RESULT_OK) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    return mirrly_headless_engine_send_scroll(session->engine,
                                              normalized_x,
                                              normalized_y,
                                              horizontal_delta,
                                              vertical_delta);
#else
    (void) normalized_x;
    (void) normalized_y;
    (void) horizontal_delta;
    (void) vertical_delta;
    return validate_session(session) == MIRRLY_RESULT_OK
        ? MIRRLY_RESULT_NOT_SUPPORTED
        : MIRRLY_RESULT_INVALID_ARGUMENT;
#endif
}

mirrly_result
mirrly_session_set_display_power(mirrly_session_handle session,
                                 bool display_on) {
#if defined(MIRRLY_NATIVE_WITH_SCRCPY_ENGINE)
    if (validate_session(session) != MIRRLY_RESULT_OK) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    return mirrly_headless_engine_set_display_power(session->engine,
                                                    display_on);
#else
    (void) display_on;
    return validate_session(session) == MIRRLY_RESULT_OK
        ? MIRRLY_RESULT_NOT_SUPPORTED
        : MIRRLY_RESULT_INVALID_ARGUMENT;
#endif
}

mirrly_result
mirrly_session_get_stats(mirrly_session_handle session,
                         mirrly_session_stats* out_stats) {
    if (!out_stats) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    if (validate_session(session) != MIRRLY_RESULT_OK) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

#if defined(MIRRLY_NATIVE_WITH_SCRCPY_ENGINE)
    return mirrly_headless_engine_get_stats(session->engine, out_stats);
#else
    *out_stats = session->stats;
    return MIRRLY_RESULT_OK;
#endif
}
