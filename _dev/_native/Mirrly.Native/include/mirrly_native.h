#ifndef MIRRLY_NATIVE_H
#define MIRRLY_NATIVE_H

#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#if defined(_WIN32)
#  if defined(MIRRLY_NATIVE_BUILD)
#    define MIRRLY_NATIVE_API __declspec(dllexport)
#  else
#    define MIRRLY_NATIVE_API __declspec(dllimport)
#  endif
#else
#  define MIRRLY_NATIVE_API
#endif

#ifdef __cplusplus
extern "C" {
#endif

typedef struct mirrly_session* mirrly_session_handle;

typedef enum mirrly_result {
    MIRRLY_RESULT_OK = 0,
    MIRRLY_RESULT_INVALID_ARGUMENT = 1,
    MIRRLY_RESULT_NOT_READY = 2,
    MIRRLY_RESULT_NOT_SUPPORTED = 3,
    MIRRLY_RESULT_INTERNAL_ERROR = 4
} mirrly_result;

typedef enum mirrly_log_level {
    MIRRLY_LOG_TRACE = 0,
    MIRRLY_LOG_DEBUG = 1,
    MIRRLY_LOG_INFO = 2,
    MIRRLY_LOG_WARN = 3,
    MIRRLY_LOG_ERROR = 4
} mirrly_log_level;

typedef enum mirrly_key_action {
    MIRRLY_KEY_ACTION_DOWN = 0,
    MIRRLY_KEY_ACTION_UP = 1,
    MIRRLY_KEY_ACTION_REPEAT = 2
} mirrly_key_action;

typedef enum mirrly_surface_kind {
    MIRRLY_SURFACE_NONE = 0,
    MIRRLY_SURFACE_SWAP_CHAIN = 1,
    MIRRLY_SURFACE_FRAME_CALLBACKS = 2,
    MIRRLY_SURFACE_HWND = 3
} mirrly_surface_kind;

typedef struct mirrly_session_options {
    const char* adb_path;
    const char* server_jar_path;
    const char* serial;
    const char* profile_id;
    const char* recording_path;
    const char* recording_format;
    const char* audio_source;
    const char* video_codec;
    const char* audio_codec;
    const char* video_codec_options;
    const char* audio_codec_options;
    const char* video_encoder;
    const char* audio_encoder;
    const char* max_fps;
    const char* port_range;
    uint32_t video_bit_rate;
    uint32_t audio_bit_rate;
    uint32_t screen_off_timeout_seconds;
    bool force_adb_forward;
    const char* audio_output_device;
    uint32_t audio_output_buffer_ms;
    uint32_t audio_volume_percent;
    bool audio_muted;
    bool video_enabled;
    bool audio_enabled;
    bool control_enabled;
} mirrly_session_options;

typedef struct mirrly_surface_desc {
    mirrly_surface_kind kind;
    void* native_target;
    int32_t width;
    int32_t height;
    float rasterization_scale;
} mirrly_surface_desc;

typedef struct mirrly_session_stats {
    uint64_t video_frames_decoded;
    uint64_t video_frames_rendered;
    uint64_t audio_packets_decoded;
    uint64_t audio_frames_rendered;
    uint64_t audio_frames_dropped;
    uint64_t audio_renderer_underruns;
    uint64_t audio_device_reopen_count;
    uint64_t audio_sync_correction_count;
    uint64_t control_messages_sent;
    uint32_t average_video_latency_ms;
    uint32_t average_audio_latency_ms;
    uint32_t current_audio_latency_ms;
    uint32_t max_audio_latency_ms;
} mirrly_session_stats;

typedef void (*mirrly_log_callback)(void* context, mirrly_log_level level, const char* message);
typedef void (*mirrly_clipboard_callback)(void* context, const char* text);
typedef void (*mirrly_session_event_callback)(void* context, const char* event_name);

typedef struct mirrly_callbacks {
    void* context;
    mirrly_log_callback on_log;
    mirrly_clipboard_callback on_clipboard;
    mirrly_session_event_callback on_session_event;
} mirrly_callbacks;

MIRRLY_NATIVE_API const char* mirrly_get_version(void);

MIRRLY_NATIVE_API mirrly_result mirrly_session_create(
    const mirrly_session_options* options,
    const mirrly_callbacks* callbacks,
    mirrly_session_handle* out_session);

MIRRLY_NATIVE_API mirrly_result mirrly_session_start(mirrly_session_handle session);
MIRRLY_NATIVE_API mirrly_result mirrly_session_stop(mirrly_session_handle session);
MIRRLY_NATIVE_API void mirrly_session_destroy(mirrly_session_handle session);

MIRRLY_NATIVE_API mirrly_result mirrly_session_set_surface(
    mirrly_session_handle session,
    const mirrly_surface_desc* surface);

MIRRLY_NATIVE_API mirrly_result mirrly_session_resize(
    mirrly_session_handle session,
    int32_t width,
    int32_t height,
    float rasterization_scale);

MIRRLY_NATIVE_API mirrly_result mirrly_session_send_key(
    mirrly_session_handle session,
    int32_t android_keycode,
    mirrly_key_action action,
    uint32_t meta_state);

MIRRLY_NATIVE_API mirrly_result mirrly_session_send_text(
    mirrly_session_handle session,
    const char* utf8_text);

MIRRLY_NATIVE_API mirrly_result mirrly_session_send_pointer(
    mirrly_session_handle session,
    int64_t pointer_id,
    int32_t action,
    float normalized_x,
    float normalized_y,
    uint32_t buttons);

MIRRLY_NATIVE_API mirrly_result mirrly_session_send_scroll(
    mirrly_session_handle session,
    float normalized_x,
    float normalized_y,
    float horizontal_delta,
    float vertical_delta);

MIRRLY_NATIVE_API mirrly_result mirrly_session_set_display_power(
    mirrly_session_handle session,
    bool display_on);

MIRRLY_NATIVE_API mirrly_result mirrly_session_get_stats(
    mirrly_session_handle session,
    mirrly_session_stats* out_stats);

#ifdef __cplusplus
}
#endif

#endif
