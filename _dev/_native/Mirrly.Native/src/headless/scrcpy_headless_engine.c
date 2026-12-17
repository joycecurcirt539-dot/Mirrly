#include "mirrly_headless_engine.h"

#if defined(MIRRLY_NATIVE_WITH_SCRCPY_ENGINE)

#include <SDL3/SDL.h>
#include <libavcodec/avcodec.h>

#include <assert.h>
#include <stddef.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifdef _WIN32
#include <stdlib.h>
#endif

#include "control_msg.h"
#include "decoder.h"
#include "demuxer.h"
#include "device_msg.h"
#include "recorder.h"
#include "audio/mirrly_wasapi_audio_renderer.h"
#include "render/mirrly_d3d11_renderer.h"
#include "server.h"
#include "trait/frame_sink.h"
#include "trait/packet_source.h"
#include "util/log.h"
#include "util/net.h"
#include "util/rand.h"
#include "util/thread.h"
#include "util/tick.h"

struct mirrly_headless_frame_sink {
    struct sc_frame_sink frame_sink;
    struct mirrly_headless_engine* engine;
    bool audio;
};

struct mirrly_headless_engine {
    mirrly_session_options options;
    mirrly_callbacks callbacks;
    mirrly_surface_desc surface;
    mirrly_session_stats stats;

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

    struct sc_server server;
    struct sc_demuxer video_demuxer;
    struct sc_demuxer audio_demuxer;
    struct sc_decoder video_decoder;
    struct sc_decoder audio_decoder;
    struct sc_recorder recorder;
    struct mirrly_headless_frame_sink video_sink;
    struct mirrly_headless_frame_sink audio_sink;
    struct mirrly_d3d11_renderer* renderer;
    struct mirrly_wasapi_audio_renderer* audio_renderer;
    sc_thread control_receiver_thread;

    sc_mutex mutex;
    sc_cond server_cond;
    bool sync_initialized;
    bool net_initialized;
    bool server_initialized;
    bool server_started;
    bool server_connected;
    bool server_connection_failed;
    bool video_demuxer_started;
    bool audio_demuxer_started;
    bool video_decoder_initialized;
    bool video_decoder_started;
    bool audio_decoder_initialized;
    bool audio_decoder_started;
    bool recorder_initialized;
    bool recorder_started;
    bool control_receiver_started;
    bool stopped;
    bool faulted;
    bool audio_renderer_warning_emitted;
    uint16_t video_width;
    uint16_t video_height;
    float pointer_x;
    float pointer_y;
    bool has_pointer_position;
};

static void
emit_log(struct mirrly_headless_engine* engine, mirrly_log_level level,
         const char* message) {
    if (engine->callbacks.on_log && message) {
        engine->callbacks.on_log(engine->callbacks.context, level, message);
    }
}

static void
emit_event(struct mirrly_headless_engine* engine, const char* event_name) {
    if (engine->callbacks.on_session_event && event_name) {
        engine->callbacks.on_session_event(engine->callbacks.context,
                                           event_name);
    }
}

static void
emit_unexpected_fault(struct mirrly_headless_engine* engine,
                      const char* event_name) {
    if (!engine || engine->stopped || engine->faulted) {
        return;
    }

    engine->faulted = true;
    emit_event(engine, event_name);
    emit_event(engine, "session-faulted");
}

static bool
has_value(const char* value) {
    return value && *value;
}

static enum sc_record_format
infer_record_format(const char* recording_path) {
    if (!has_value(recording_path)) {
        return SC_RECORD_FORMAT_MP4;
    }

    const char* extension = strrchr(recording_path, '.');
    if (!extension || !extension[1]) {
        return SC_RECORD_FORMAT_MP4;
    }

    ++extension;
    if (!SDL_strcasecmp(extension, "mp4")) {
        return SC_RECORD_FORMAT_MP4;
    }
    if (!SDL_strcasecmp(extension, "mkv")) {
        return SC_RECORD_FORMAT_MKV;
    }
    if (!SDL_strcasecmp(extension, "m4a")) {
        return SC_RECORD_FORMAT_M4A;
    }
    if (!SDL_strcasecmp(extension, "mka")) {
        return SC_RECORD_FORMAT_MKA;
    }
    if (!SDL_strcasecmp(extension, "opus")) {
        return SC_RECORD_FORMAT_OPUS;
    }
    if (!SDL_strcasecmp(extension, "aac")) {
        return SC_RECORD_FORMAT_AAC;
    }
    if (!SDL_strcasecmp(extension, "flac")) {
        return SC_RECORD_FORMAT_FLAC;
    }
    if (!SDL_strcasecmp(extension, "wav")) {
        return SC_RECORD_FORMAT_WAV;
    }

    return SC_RECORD_FORMAT_MP4;
}

static bool
parse_record_format(const char* requested_format, const char* recording_path,
                    enum sc_record_format* out_format) {
    if (!out_format) {
        return false;
    }

    if (!has_value(requested_format)
            || !SDL_strcasecmp(requested_format, "auto")) {
        *out_format = infer_record_format(recording_path);
        return true;
    }

    if (!SDL_strcasecmp(requested_format, "mp4")) {
        *out_format = SC_RECORD_FORMAT_MP4;
        return true;
    }
    if (!SDL_strcasecmp(requested_format, "mkv")) {
        *out_format = SC_RECORD_FORMAT_MKV;
        return true;
    }
    if (!SDL_strcasecmp(requested_format, "m4a")) {
        *out_format = SC_RECORD_FORMAT_M4A;
        return true;
    }
    if (!SDL_strcasecmp(requested_format, "mka")) {
        *out_format = SC_RECORD_FORMAT_MKA;
        return true;
    }
    if (!SDL_strcasecmp(requested_format, "opus")) {
        *out_format = SC_RECORD_FORMAT_OPUS;
        return true;
    }
    if (!SDL_strcasecmp(requested_format, "aac")) {
        *out_format = SC_RECORD_FORMAT_AAC;
        return true;
    }
    if (!SDL_strcasecmp(requested_format, "flac")) {
        *out_format = SC_RECORD_FORMAT_FLAC;
        return true;
    }
    if (!SDL_strcasecmp(requested_format, "wav")) {
        *out_format = SC_RECORD_FORMAT_WAV;
        return true;
    }

    return false;
}

static void
recorder_on_ended(struct sc_recorder* recorder, bool success, void* userdata) {
    (void) recorder;

    struct mirrly_headless_engine* engine = userdata;
    if (!success) {
        emit_log(engine, MIRRLY_LOG_ERROR,
                 "Mirrly.Native recorder thread ended with failure.");
    }

    emit_event(engine, success ? "recording-finished" : "recording-failed");
}

static float
clamp_unit(float value) {
    if (value < 0) {
        return 0;
    }

    if (value > 1) {
        return 1;
    }

    return value;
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
free_options(struct mirrly_headless_engine* engine) {
    free(engine->adb_path);
    free(engine->server_jar_path);
    free(engine->serial);
    free(engine->profile_id);
    free(engine->recording_path);
    free(engine->recording_format);
    free(engine->audio_source);
    free(engine->video_codec);
    free(engine->audio_codec);
    free(engine->video_codec_options);
    free(engine->audio_codec_options);
    free(engine->video_encoder);
    free(engine->audio_encoder);
    free(engine->max_fps);
    free(engine->port_range);
    free(engine->audio_output_device);
}

static mirrly_result
copy_options(struct mirrly_headless_engine* engine,
             const mirrly_session_options* options) {
    engine->adb_path = duplicate_string(options->adb_path);
    engine->server_jar_path = duplicate_string(options->server_jar_path);
    engine->serial = duplicate_string(options->serial);
    engine->profile_id = duplicate_string(options->profile_id);
    engine->recording_path = duplicate_string(options->recording_path);
    engine->recording_format = duplicate_string(options->recording_format);
    engine->audio_source = duplicate_string(options->audio_source);
    engine->video_codec = duplicate_string(options->video_codec);
    engine->audio_codec = duplicate_string(options->audio_codec);
    engine->video_codec_options = duplicate_string(options->video_codec_options);
    engine->audio_codec_options = duplicate_string(options->audio_codec_options);
    engine->video_encoder = duplicate_string(options->video_encoder);
    engine->audio_encoder = duplicate_string(options->audio_encoder);
    engine->max_fps = duplicate_string(options->max_fps);
    engine->port_range = duplicate_string(options->port_range);
    engine->audio_output_device = duplicate_string(options->audio_output_device);

    if (!engine->adb_path || !engine->server_jar_path
            || !engine->serial || !engine->profile_id
            || (options->recording_path && !engine->recording_path)
            || (options->recording_format && !engine->recording_format)
            || (options->audio_source && !engine->audio_source)
            || (options->video_codec && !engine->video_codec)
            || (options->audio_codec && !engine->audio_codec)
            || (options->video_codec_options && !engine->video_codec_options)
            || (options->audio_codec_options && !engine->audio_codec_options)
            || (options->video_encoder && !engine->video_encoder)
            || (options->audio_encoder && !engine->audio_encoder)
            || (options->max_fps && !engine->max_fps)
            || (options->port_range && !engine->port_range)
            || (options->audio_output_device && !engine->audio_output_device)) {
        free_options(engine);
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    engine->options = *options;
    engine->options.adb_path = engine->adb_path;
    engine->options.server_jar_path = engine->server_jar_path;
    engine->options.serial = engine->serial;
    engine->options.profile_id = engine->profile_id;
    engine->options.recording_path = engine->recording_path;
    engine->options.recording_format = engine->recording_format;
    engine->options.audio_source = engine->audio_source;
    engine->options.video_codec = engine->video_codec;
    engine->options.audio_codec = engine->audio_codec;
    engine->options.video_codec_options = engine->video_codec_options;
    engine->options.audio_codec_options = engine->audio_codec_options;
    engine->options.video_encoder = engine->video_encoder;
    engine->options.audio_encoder = engine->audio_encoder;
    engine->options.max_fps = engine->max_fps;
    engine->options.port_range = engine->port_range;
    engine->options.video_bit_rate = options->video_bit_rate;
    engine->options.audio_bit_rate = options->audio_bit_rate;
    engine->options.screen_off_timeout_seconds =
        options->screen_off_timeout_seconds;
    engine->options.force_adb_forward = options->force_adb_forward;
    engine->options.audio_output_device = engine->audio_output_device;
    engine->options.audio_output_buffer_ms = options->audio_output_buffer_ms;
    engine->options.audio_volume_percent = options->audio_volume_percent;
    engine->options.audio_muted = options->audio_muted;
    return MIRRLY_RESULT_OK;
}

static bool
set_process_environment(const char* adb_path, const char* server_jar_path) {
#ifdef _WIN32
    return _putenv_s("ADB", adb_path) == 0
        && _putenv_s("SCRCPY_SERVER_PATH", server_jar_path) == 0;
#else
    return setenv("ADB", adb_path, 1) == 0
        && setenv("SCRCPY_SERVER_PATH", server_jar_path, 1) == 0;
#endif
}

static uint32_t
generate_scid(void) {
    struct sc_rand rand;
    sc_rand_init(&rand);
    uint32_t value = sc_rand_u32(&rand) & 0x7FFFFFFF;
    return value ? value : 1;
}

static enum sc_audio_source
parse_audio_source(const char* audio_source) {
    if (!has_value(audio_source)
            || !SDL_strcasecmp(audio_source, "output")) {
        return SC_AUDIO_SOURCE_OUTPUT;
    }
    if (!SDL_strcasecmp(audio_source, "mic")) {
        return SC_AUDIO_SOURCE_MIC;
    }
    if (!SDL_strcasecmp(audio_source, "playback")) {
        return SC_AUDIO_SOURCE_PLAYBACK;
    }
    if (!SDL_strcasecmp(audio_source, "mic_unprocessed")
            || !SDL_strcasecmp(audio_source, "mic-unprocessed")) {
        return SC_AUDIO_SOURCE_MIC_UNPROCESSED;
    }
    if (!SDL_strcasecmp(audio_source, "camcorder")
            || !SDL_strcasecmp(audio_source, "mic_camcorder")
            || !SDL_strcasecmp(audio_source, "mic-camcorder")) {
        return SC_AUDIO_SOURCE_MIC_CAMCORDER;
    }
    if (!SDL_strcasecmp(audio_source, "voice_recognition")
            || !SDL_strcasecmp(audio_source, "voice-recognition")
            || !SDL_strcasecmp(audio_source, "mic_voice_recognition")
            || !SDL_strcasecmp(audio_source, "mic-voice-recognition")) {
        return SC_AUDIO_SOURCE_MIC_VOICE_RECOGNITION;
    }
    if (!SDL_strcasecmp(audio_source, "voice_communication")
            || !SDL_strcasecmp(audio_source, "voice-communication")
            || !SDL_strcasecmp(audio_source, "mic_voice_communication")
            || !SDL_strcasecmp(audio_source, "mic-voice-communication")) {
        return SC_AUDIO_SOURCE_MIC_VOICE_COMMUNICATION;
    }
    if (!SDL_strcasecmp(audio_source, "voice_call")
            || !SDL_strcasecmp(audio_source, "voice-call")) {
        return SC_AUDIO_SOURCE_VOICE_CALL;
    }
    if (!SDL_strcasecmp(audio_source, "voice_call_uplink")
            || !SDL_strcasecmp(audio_source, "voice-call-uplink")) {
        return SC_AUDIO_SOURCE_VOICE_CALL_UPLINK;
    }
    if (!SDL_strcasecmp(audio_source, "voice_call_downlink")
            || !SDL_strcasecmp(audio_source, "voice-call-downlink")) {
        return SC_AUDIO_SOURCE_VOICE_CALL_DOWNLINK;
    }
    if (!SDL_strcasecmp(audio_source, "voice_performance")
            || !SDL_strcasecmp(audio_source, "voice-performance")) {
        return SC_AUDIO_SOURCE_VOICE_PERFORMANCE;
    }

    return SC_AUDIO_SOURCE_OUTPUT;
}

static enum sc_codec
parse_video_codec(const char* video_codec) {
    if (!has_value(video_codec) || !SDL_strcasecmp(video_codec, "h264")) {
        return SC_CODEC_H264;
    }
    if (!SDL_strcasecmp(video_codec, "h265")) {
        return SC_CODEC_H265;
    }
    if (!SDL_strcasecmp(video_codec, "av1")) {
        return SC_CODEC_AV1;
    }

    return SC_CODEC_H264;
}

static enum sc_codec
parse_audio_codec(const char* audio_codec) {
    if (!has_value(audio_codec) || !SDL_strcasecmp(audio_codec, "opus")) {
        return SC_CODEC_OPUS;
    }
    if (!SDL_strcasecmp(audio_codec, "aac")) {
        return SC_CODEC_AAC;
    }
    if (!SDL_strcasecmp(audio_codec, "flac")) {
        return SC_CODEC_FLAC;
    }
    if (!SDL_strcasecmp(audio_codec, "raw")) {
        return SC_CODEC_RAW;
    }

    return SC_CODEC_OPUS;
}

static struct sc_port_range
parse_port_range(const char* port_range) {
    struct sc_port_range range = {
        .first = DEFAULT_LOCAL_PORT_RANGE_FIRST,
        .last = DEFAULT_LOCAL_PORT_RANGE_LAST,
    };

    if (!has_value(port_range)) {
        return range;
    }

    unsigned first = 0;
    unsigned last = 0;
    if (sscanf(port_range, "%u:%u", &first, &last) == 2
            && first > 0 && first <= UINT16_MAX
            && last > 0 && last <= UINT16_MAX
            && first <= last) {
        range.first = (uint16_t) first;
        range.last = (uint16_t) last;
        return range;
    }

    if (sscanf(port_range, "%u", &first) == 1
            && first > 0 && first <= UINT16_MAX) {
        range.first = (uint16_t) first;
        range.last = (uint16_t) first;
    }

    return range;
}

static sc_tick
parse_screen_off_timeout(uint32_t screen_off_timeout_seconds) {
    return screen_off_timeout_seconds
        ? SC_TICK_FROM_SEC(screen_off_timeout_seconds)
        : (sc_tick) -1;
}

static struct sc_server_params
build_server_params(const mirrly_session_options* options) {
    struct sc_server_params params;
    memset(&params, 0, sizeof(params));

    params.scid = generate_scid();
    params.req_serial = options->serial;
    params.log_level = SC_LOG_LEVEL_INFO;
    params.video_codec = parse_video_codec(options->video_codec);
    params.audio_codec = parse_audio_codec(options->audio_codec);
    params.video_source = SC_VIDEO_SOURCE_DISPLAY;
    params.audio_source = parse_audio_source(options->audio_source);
    params.camera_facing = SC_CAMERA_FACING_ANY;
    params.video_codec_options = has_value(options->video_codec_options)
        ? options->video_codec_options
        : NULL;
    params.audio_codec_options = has_value(options->audio_codec_options)
        ? options->audio_codec_options
        : NULL;
    params.video_encoder = has_value(options->video_encoder)
        ? options->video_encoder
        : NULL;
    params.audio_encoder = has_value(options->audio_encoder)
        ? options->audio_encoder
        : NULL;
    params.port_range = parse_port_range(options->port_range);
    params.video_bit_rate = options->video_bit_rate;
    params.audio_bit_rate = options->audio_bit_rate;
    params.max_fps = has_value(options->max_fps) ? options->max_fps : NULL;
    params.screen_off_timeout =
        parse_screen_off_timeout(options->screen_off_timeout_seconds);
    params.capture_orientation = SC_ORIENTATION_0;
    params.capture_orientation_lock = SC_ORIENTATION_UNLOCKED;
    params.control = options->control_enabled;
    params.video = options->video_enabled;
    params.audio = options->audio_enabled;
    params.force_adb_forward = options->force_adb_forward;
    params.clipboard_autosync = false;
    params.downsize_on_error = true;
    params.cleanup = true;
    params.power_on = true;
    params.vd_destroy_content = true;
    params.vd_system_decorations = true;

    return params;
}

static void
server_on_connection_failed(struct sc_server* server, void* userdata) {
    (void) server;

    struct mirrly_headless_engine* engine = userdata;
    sc_mutex_lock(&engine->mutex);
    engine->server_connection_failed = true;
    sc_cond_signal(&engine->server_cond);
    sc_mutex_unlock(&engine->mutex);

    emit_unexpected_fault(engine, "server-connection-failed");
}

static void
server_on_connected(struct sc_server* server, void* userdata) {
    struct mirrly_headless_engine* engine = userdata;
    sc_mutex_lock(&engine->mutex);
    engine->server_connected = true;
    sc_cond_signal(&engine->server_cond);
    sc_mutex_unlock(&engine->mutex);

    if (server->info.device_name[0]) {
        char event[SC_DEVICE_NAME_FIELD_LENGTH + 32];
        snprintf(event, sizeof(event), "server-device=%s",
                 server->info.device_name);
        emit_event(engine, event);
    }
    emit_event(engine, "server-connected");
}

static void
server_on_disconnected(struct sc_server* server, void* userdata) {
    (void) server;

    struct mirrly_headless_engine* engine = userdata;
    if (engine->stopped) {
        emit_event(engine, "server-disconnected");
        return;
    }

    emit_unexpected_fault(engine, "server-disconnected");
}

static void
video_demuxer_on_ended(struct sc_demuxer* demuxer,
                       enum sc_demuxer_status status,
                       void* userdata) {
    (void) demuxer;

    struct mirrly_headless_engine* engine = userdata;
    if (status == SC_DEMUXER_STATUS_EOS) {
        emit_event(engine, "video-eos");
        return;
    }

    emit_unexpected_fault(engine, "video-demuxer-error");
}

static void
audio_demuxer_on_ended(struct sc_demuxer* demuxer,
                       enum sc_demuxer_status status,
                       void* userdata) {
    (void) demuxer;

    struct mirrly_headless_engine* engine = userdata;
    if (status == SC_DEMUXER_STATUS_EOS) {
        emit_event(engine, "audio-eos");
        return;
    }

    emit_unexpected_fault(engine, "audio-demuxer-ended");
}

static void
decoder_on_ended(struct sc_decoder* decoder, bool success, void* userdata) {
    (void) decoder;

    struct mirrly_headless_engine* engine = userdata;
    if (!success) {
        emit_unexpected_fault(engine, "decoder-error");
    }
}

static void
update_video_size(struct mirrly_headless_engine* engine,
                  int width,
                  int height) {
    if (!engine || width <= 0 || height <= 0) {
        return;
    }

    uint16_t clamped_width =
        width > UINT16_MAX ? UINT16_MAX : (uint16_t) width;
    uint16_t clamped_height =
        height > UINT16_MAX ? UINT16_MAX : (uint16_t) height;
    if (engine->video_width == clamped_width
            && engine->video_height == clamped_height) {
        return;
    }

    engine->video_width = clamped_width;
    engine->video_height = clamped_height;

    char event_name[64];
    snprintf(event_name, sizeof(event_name), "video-size=%ux%u",
             (unsigned) engine->video_width,
             (unsigned) engine->video_height);
    emit_event(engine, event_name);
}

static const char*
get_negotiated_codec_name(const AVCodecContext* ctx, bool audio) {
    if (!ctx) {
        return "unknown";
    }

    switch (ctx->codec_id) {
        case AV_CODEC_ID_H264:
            return "h264";
        case AV_CODEC_ID_HEVC:
            return "h265";
        case AV_CODEC_ID_AV1:
            return "av1";
        case AV_CODEC_ID_OPUS:
            return "opus";
        case AV_CODEC_ID_AAC:
            return "aac";
        case AV_CODEC_ID_FLAC:
            return "flac";
        case AV_CODEC_ID_PCM_S16LE:
        case AV_CODEC_ID_PCM_S16BE:
        case AV_CODEC_ID_PCM_U8:
        case AV_CODEC_ID_PCM_F32LE:
        case AV_CODEC_ID_PCM_F32BE:
            return audio ? "raw" : avcodec_get_name(ctx->codec_id);
        default:
            return avcodec_get_name(ctx->codec_id);
    }
}

#define FRAME_SINK_DOWNCAST(SINK) \
    ((struct mirrly_headless_frame_sink*) (((char*) (SINK)) \
        - offsetof(struct mirrly_headless_frame_sink, frame_sink)))

static bool
frame_sink_open(struct sc_frame_sink* sink,
                const AVCodecContext* ctx,
                const struct sc_stream_session* session) {
    (void) session;
    struct mirrly_headless_frame_sink* mirrly_sink =
        FRAME_SINK_DOWNCAST(sink);
    if (ctx) {
        char codec_event[64];
        snprintf(codec_event, sizeof(codec_event), "%s-codec=%s",
                 mirrly_sink->audio ? "audio" : "video",
                 get_negotiated_codec_name(ctx, mirrly_sink->audio));
        emit_event(mirrly_sink->engine, codec_event);
    }

    if (mirrly_sink->audio && ctx && mirrly_sink->engine->audio_renderer) {
        mirrly_result audio_result =
            mirrly_wasapi_audio_renderer_open(
                mirrly_sink->engine->audio_renderer, ctx);
        if (audio_result != MIRRLY_RESULT_OK) {
            emit_event(mirrly_sink->engine, "audio-renderer-unavailable");
        }
    } else if (!mirrly_sink->audio && ctx) {
        update_video_size(mirrly_sink->engine, ctx->width, ctx->height);
    }

    emit_event(mirrly_sink->engine,
               mirrly_sink->audio ? "audio-decoder-opened"
                                  : "video-decoder-opened");
    return true;
}

static void
frame_sink_close(struct sc_frame_sink* sink) {
    struct mirrly_headless_frame_sink* mirrly_sink =
        FRAME_SINK_DOWNCAST(sink);
    if (mirrly_sink->audio && mirrly_sink->engine->audio_renderer) {
        mirrly_wasapi_audio_renderer_close(
            mirrly_sink->engine->audio_renderer);
    }

    emit_event(mirrly_sink->engine,
               mirrly_sink->audio ? "audio-decoder-closed"
                                  : "video-decoder-closed");
}

static enum sc_sink_result
frame_sink_push(struct sc_frame_sink* sink, const AVFrame* frame) {
    struct mirrly_headless_frame_sink* mirrly_sink =
        FRAME_SINK_DOWNCAST(sink);
    if (mirrly_sink->audio) {
        ++mirrly_sink->engine->stats.audio_packets_decoded;
        if (mirrly_sink->engine->audio_renderer) {
            mirrly_result audio_result =
                mirrly_wasapi_audio_renderer_render_frame(
                    mirrly_sink->engine->audio_renderer, frame);
            if (audio_result != MIRRLY_RESULT_OK
                    && audio_result != MIRRLY_RESULT_NOT_READY
                    && !mirrly_sink->engine->audio_renderer_warning_emitted) {
                emit_log(mirrly_sink->engine, MIRRLY_LOG_WARN,
                         "WASAPI audio renderer failed to play a decoded frame.");
                mirrly_sink->engine->audio_renderer_warning_emitted = true;
                emit_event(mirrly_sink->engine,
                           "audio-renderer-frame-failed");
            }
        }
    } else {
        ++mirrly_sink->engine->stats.video_frames_decoded;
        update_video_size(mirrly_sink->engine, frame->width, frame->height);
        if (mirrly_sink->engine->renderer) {
            mirrly_result render_result =
                mirrly_d3d11_renderer_render_frame(mirrly_sink->engine->renderer,
                                                   frame);
            if (render_result != MIRRLY_RESULT_OK
                    && render_result != MIRRLY_RESULT_NOT_READY) {
                emit_log(mirrly_sink->engine, MIRRLY_LOG_WARN,
                         "D3D11 renderer failed to queue a decoded frame.");
            }
        }
    }

    return SC_SINK_OK;
}

static void
frame_sink_init(struct mirrly_headless_frame_sink* sink,
                struct mirrly_headless_engine* engine,
                bool audio) {
    static const struct sc_frame_sink_ops ops = {
        .open = frame_sink_open,
        .close = frame_sink_close,
        .push = frame_sink_push,
    };

    sink->frame_sink.ops = &ops;
    sink->engine = engine;
    sink->audio = audio;
}

static mirrly_result
wait_for_server(struct mirrly_headless_engine* engine) {
    sc_mutex_lock(&engine->mutex);
    while (!engine->stopped && !engine->server_connected && !engine->server_connection_failed) {
        sc_tick deadline = sc_tick_now() + SC_TICK_FROM_SEC(30);
        if (!sc_cond_timedwait(&engine->server_cond, &engine->mutex,
                               deadline)) {
            sc_mutex_unlock(&engine->mutex);
            emit_event(engine, "server-connect-timeout");
            return MIRRLY_RESULT_NOT_READY;
        }
    }

    if (engine->stopped) {
        sc_mutex_unlock(&engine->mutex);
        emit_event(engine, "server-connect-cancelled");
        return MIRRLY_RESULT_NOT_READY;
    }

    bool connected = engine->server_connected;
    sc_mutex_unlock(&engine->mutex);
    return connected ? MIRRLY_RESULT_OK : MIRRLY_RESULT_INTERNAL_ERROR;
}

static mirrly_result
start_media_graph(struct mirrly_headless_engine* engine) {
    bool recording_enabled = has_value(engine->options.recording_path);
    if (recording_enabled) {
        if (!engine->options.video_enabled && !engine->options.audio_enabled) {
            emit_log(engine, MIRRLY_LOG_ERROR,
                     "Recording requires video or audio to be enabled.");
            emit_event(engine, "recording-invalid");
            return MIRRLY_RESULT_INVALID_ARGUMENT;
        }

        enum sc_record_format recording_format;
        if (!parse_record_format(engine->options.recording_format,
                                 engine->options.recording_path,
                                 &recording_format)) {
            emit_log(engine, MIRRLY_LOG_ERROR,
                     "Unsupported recording format requested.");
            emit_event(engine, "recording-format-unsupported");
            return MIRRLY_RESULT_INVALID_ARGUMENT;
        }

        if (sc_record_format_is_audio_only(recording_format)
                && engine->options.video_enabled) {
            emit_log(engine, MIRRLY_LOG_ERROR,
                     "Audio-only recording format cannot be used while video is enabled.");
            emit_event(engine, "recording-format-invalid");
            return MIRRLY_RESULT_INVALID_ARGUMENT;
        }

        if (sc_record_format_is_audio_only(recording_format)
                && !engine->options.audio_enabled) {
            emit_log(engine, MIRRLY_LOG_ERROR,
                     "Audio-only recording format requires audio to be enabled.");
            emit_event(engine, "recording-format-invalid");
            return MIRRLY_RESULT_INVALID_ARGUMENT;
        }

        static const struct sc_recorder_callbacks recorder_cbs = {
            .on_ended = recorder_on_ended,
        };

        if (!sc_recorder_init(&engine->recorder, engine->options.recording_path,
                              recording_format, engine->options.video_enabled,
                              engine->options.audio_enabled, SC_ORIENTATION_0,
                              &recorder_cbs, engine)) {
            emit_log(engine, MIRRLY_LOG_ERROR,
                     "Failed to initialize the native recorder.");
            emit_event(engine, "recording-init-failed");
            return MIRRLY_RESULT_INTERNAL_ERROR;
        }
        engine->recorder_initialized = true;

        if (!sc_recorder_start(&engine->recorder)) {
            emit_log(engine, MIRRLY_LOG_ERROR,
                     "Failed to start the native recorder thread.");
            emit_event(engine, "recording-start-failed");
            sc_recorder_destroy(&engine->recorder);
            engine->recorder_initialized = false;
            return MIRRLY_RESULT_INTERNAL_ERROR;
        }
        engine->recorder_started = true;
        emit_event(engine, "recording-started");
    }

    static const struct sc_decoder_callbacks decoder_cbs = {
        .on_ended = decoder_on_ended,
    };

    if (engine->options.video_enabled) {
        static const struct sc_demuxer_callbacks video_demuxer_cbs = {
            .on_ended = video_demuxer_on_ended,
        };

        sc_demuxer_init(&engine->video_demuxer, "video",
                        engine->server.video_socket, false, &video_demuxer_cbs,
                        engine);
        if (!sc_decoder_init(&engine->video_decoder, "video", NULL, false,
                             &decoder_cbs, engine)) {
            return MIRRLY_RESULT_INTERNAL_ERROR;
        }
        engine->video_decoder_initialized = true;

        frame_sink_init(&engine->video_sink, engine, false);
        sc_packet_source_add_sink(&engine->video_demuxer.packet_source,
                                  &engine->video_decoder.packet_sink);
        if (recording_enabled) {
            sc_packet_source_add_sink(&engine->video_demuxer.packet_source,
                                      &engine->recorder.video_packet_sink);
        }
        sc_frame_source_add_sink(&engine->video_decoder.frame_source,
                                 &engine->video_sink.frame_sink);

        if (!sc_decoder_start(&engine->video_decoder)) {
            return MIRRLY_RESULT_INTERNAL_ERROR;
        }
        engine->video_decoder_started = true;
    }

    if (engine->options.audio_enabled) {
        static const struct sc_demuxer_callbacks audio_demuxer_cbs = {
            .on_ended = audio_demuxer_on_ended,
        };

        sc_demuxer_init(&engine->audio_demuxer, "audio",
                        engine->server.audio_socket, false, &audio_demuxer_cbs,
                        engine);
        if (!sc_decoder_init(&engine->audio_decoder, "audio", NULL, false,
                             &decoder_cbs, engine)) {
            return MIRRLY_RESULT_INTERNAL_ERROR;
        }
        engine->audio_decoder_initialized = true;

        frame_sink_init(&engine->audio_sink, engine, true);
        sc_packet_source_add_sink(&engine->audio_demuxer.packet_source,
                                  &engine->audio_decoder.packet_sink);
        if (recording_enabled) {
            sc_packet_source_add_sink(&engine->audio_demuxer.packet_source,
                                      &engine->recorder.audio_packet_sink);
        }
        sc_frame_source_add_sink(&engine->audio_decoder.frame_source,
                                 &engine->audio_sink.frame_sink);

        if (!sc_decoder_start(&engine->audio_decoder)) {
            return MIRRLY_RESULT_INTERNAL_ERROR;
        }
        engine->audio_decoder_started = true;
    }

    if (engine->options.video_enabled && !sc_demuxer_start(&engine->video_demuxer)) {
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }
    engine->video_demuxer_started = engine->options.video_enabled;

    if (engine->options.audio_enabled && !sc_demuxer_start(&engine->audio_demuxer)) {
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }
    engine->audio_demuxer_started = engine->options.audio_enabled;

    emit_event(engine, "media-graph-started");
    return MIRRLY_RESULT_OK;
}

static ssize_t
process_device_msgs(struct mirrly_headless_engine* engine,
                    const uint8_t* buf,
                    size_t len) {
    size_t head = 0;
    for (;;) {
        struct sc_device_msg msg;
        ssize_t consumed = sc_device_msg_deserialize(&buf[head], len - head,
                                                     &msg);
        if (consumed == -1) {
            return -1;
        }

        if (consumed == 0) {
            return head;
        }

        switch (msg.type) {
            case DEVICE_MSG_TYPE_CLIPBOARD:
                if (engine->callbacks.on_clipboard) {
                    engine->callbacks.on_clipboard(engine->callbacks.context,
                                                   msg.clipboard.text);
                }
                emit_event(engine, "clipboard-update");
                break;
            case DEVICE_MSG_TYPE_ACK_CLIPBOARD:
                emit_event(engine, "clipboard-ack");
                break;
            case DEVICE_MSG_TYPE_UHID_OUTPUT:
                emit_event(engine, "uhid-output-ignored");
                break;
        }

        sc_device_msg_destroy(&msg);
        head += consumed;
        assert(head <= len);
        if (head == len) {
            return head;
        }
    }
}

static int
run_control_receiver(void* data) {
    struct mirrly_headless_engine* engine = data;

    static uint8_t buf[DEVICE_MSG_MAX_SIZE];
    size_t head = 0;

    for (;;) {
        assert(head < DEVICE_MSG_MAX_SIZE);
        ssize_t read = net_recv(engine->server.control_socket, buf + head,
                                DEVICE_MSG_MAX_SIZE - head);
        if (read <= 0) {
            if (engine->stopped) {
                emit_event(engine, "control-receiver-stopped");
            } else {
                emit_unexpected_fault(engine, "control-receiver-stopped");
            }
            break;
        }

        head += read;
        ssize_t consumed = process_device_msgs(engine, buf, head);
        if (consumed == -1) {
            emit_unexpected_fault(engine, "control-receiver-error");
            break;
        }

        if (consumed) {
            head -= consumed;
            memmove(buf, &buf[consumed], head);
        }
    }

    return 0;
}

static mirrly_result
start_control_receiver(struct mirrly_headless_engine* engine) {
    if (!engine->options.control_enabled) {
        return MIRRLY_RESULT_OK;
    }

    bool ok = sc_thread_create(&engine->control_receiver_thread,
                               run_control_receiver,
                               "mirrly-ctlrx",
                               engine);
    if (!ok) {
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    engine->control_receiver_started = true;
    emit_event(engine, "control-receiver-started");
    return MIRRLY_RESULT_OK;
}

mirrly_result
mirrly_headless_engine_create(const mirrly_session_options* options,
                              const mirrly_callbacks* callbacks,
                              struct mirrly_headless_engine** out_engine) {
    if (!options || !out_engine || !options->adb_path
            || !options->server_jar_path || !options->serial) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    struct mirrly_headless_engine* engine = calloc(1, sizeof(*engine));
    if (!engine) {
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    if (callbacks) {
        engine->callbacks = *callbacks;
    }

    mirrly_result result = copy_options(engine, options);
    if (result != MIRRLY_RESULT_OK) {
        free(engine);
        return result;
    }

    if (!sc_mutex_init(&engine->mutex)) {
        free_options(engine);
        free(engine);
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    if (!sc_cond_init(&engine->server_cond)) {
        sc_mutex_destroy(&engine->mutex);
        free_options(engine);
        free(engine);
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    engine->sync_initialized = true;
    engine->surface.kind = MIRRLY_SURFACE_NONE;

    bool low_latency = engine->profile_id
        && _stricmp(engine->profile_id, "low-latency") == 0;
    mirrly_result renderer_result =
        mirrly_d3d11_renderer_create(&engine->callbacks, low_latency, &engine->renderer);
    if (renderer_result != MIRRLY_RESULT_OK) {
        sc_cond_destroy(&engine->server_cond);
        sc_mutex_destroy(&engine->mutex);
        free_options(engine);
        free(engine);
        return renderer_result;
    }

    mirrly_result audio_renderer_result =
        mirrly_wasapi_audio_renderer_create(&engine->callbacks,
                                            engine->options.audio_output_buffer_ms,
                                            engine->options.audio_output_device,
                                            engine->options.audio_volume_percent,
                                            engine->options.audio_muted,
                                            &engine->audio_renderer);
    if (audio_renderer_result != MIRRLY_RESULT_OK) {
        emit_log(engine, MIRRLY_LOG_WARN,
                 "WASAPI audio renderer is unavailable; audio output is disabled.");
        emit_event(engine, "audio-renderer-unavailable");
    }

    emit_event(engine, "engine-created");
    *out_engine = engine;
    return MIRRLY_RESULT_OK;
}

mirrly_result
mirrly_headless_engine_start(struct mirrly_headless_engine* engine) {
    if (!engine) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    if (engine->server_started) {
        return MIRRLY_RESULT_OK;
    }

    if (!SDL_Init(0)) {
        emit_log(engine, MIRRLY_LOG_ERROR, SDL_GetError());
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    if (!net_init()) {
        emit_log(engine, MIRRLY_LOG_ERROR, "Could not initialize networking.");
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }
    engine->net_initialized = true;

    if (!set_process_environment(engine->adb_path, engine->server_jar_path)) {
        emit_log(engine, MIRRLY_LOG_ERROR,
                 "Could not configure ADB/SCRCPY_SERVER_PATH environment.");
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    struct sc_server_params params = build_server_params(&engine->options);
    static const struct sc_server_callbacks server_callbacks = {
        .on_connection_failed = server_on_connection_failed,
        .on_connected = server_on_connected,
        .on_disconnected = server_on_disconnected,
    };

    if (!sc_server_init(&engine->server, &params, &server_callbacks, engine)) {
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }
    engine->server_initialized = true;

    sc_mutex_lock(&engine->mutex);
    if (engine->stopped) {
        sc_mutex_unlock(&engine->mutex);
        return MIRRLY_RESULT_NOT_READY;
    }
    sc_mutex_unlock(&engine->mutex);

    if (!sc_server_start(&engine->server)) {
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }
    sc_mutex_lock(&engine->mutex);
    engine->server_started = true;
    bool stopped_during_server_start = engine->stopped;
    sc_mutex_unlock(&engine->mutex);
    if (stopped_during_server_start) {
        return MIRRLY_RESULT_NOT_READY;
    }
    emit_event(engine, "server-started");

    mirrly_result result = wait_for_server(engine);
    if (result != MIRRLY_RESULT_OK) {
        return result;
    }

    sc_mutex_lock(&engine->mutex);
    if (engine->stopped) {
        sc_mutex_unlock(&engine->mutex);
        return MIRRLY_RESULT_NOT_READY;
    }
    sc_mutex_unlock(&engine->mutex);

    result = start_control_receiver(engine);
    if (result != MIRRLY_RESULT_OK) {
        return result;
    }

    sc_mutex_lock(&engine->mutex);
    if (engine->stopped) {
        sc_mutex_unlock(&engine->mutex);
        return MIRRLY_RESULT_NOT_READY;
    }
    sc_mutex_unlock(&engine->mutex);

    return start_media_graph(engine);
}

mirrly_result
mirrly_headless_engine_stop(struct mirrly_headless_engine* engine) {
    if (!engine) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    bool should_stop_server = false;
    if (engine->sync_initialized) {
        sc_mutex_lock(&engine->mutex);
        if (engine->stopped) {
            sc_mutex_unlock(&engine->mutex);
            return MIRRLY_RESULT_OK;
        }

        engine->stopped = true;
        should_stop_server = engine->server_started;
        sc_cond_signal(&engine->server_cond);
        sc_mutex_unlock(&engine->mutex);
    } else {
        if (engine->stopped) {
            return MIRRLY_RESULT_OK;
        }
        engine->stopped = true;
        should_stop_server = engine->server_started;
    }

    if (engine->video_decoder_started) {
        sc_decoder_stop(&engine->video_decoder);
    }

    if (engine->audio_decoder_started) {
        sc_decoder_stop(&engine->audio_decoder);
    }

    if (engine->recorder_initialized) {
        sc_recorder_stop(&engine->recorder);
    }

    if (should_stop_server) {
        sc_server_stop(&engine->server);
    }

    if (engine->control_receiver_started) {
        sc_thread_join(&engine->control_receiver_thread, NULL);
        engine->control_receiver_started = false;
    }

    if (engine->video_decoder_started) {
        sc_decoder_join(&engine->video_decoder);
        engine->video_decoder_started = false;
    }

    if (engine->audio_decoder_started) {
        sc_decoder_join(&engine->audio_decoder);
        engine->audio_decoder_started = false;
    }

    if (engine->video_demuxer_started) {
        sc_demuxer_join(&engine->video_demuxer);
        engine->video_demuxer_started = false;
    }

    if (engine->audio_demuxer_started) {
        sc_demuxer_join(&engine->audio_demuxer);
        engine->audio_demuxer_started = false;
    }

    if (engine->recorder_started) {
        sc_recorder_join(&engine->recorder);
        engine->recorder_started = false;
    }

    if (engine->server_started) {
        sc_server_join(&engine->server);
        engine->server_started = false;
    }

    if (engine->server_initialized) {
        sc_server_destroy(&engine->server);
        engine->server_initialized = false;
    }

    if (engine->renderer) {
        mirrly_d3d11_renderer_set_surface(engine->renderer,
                                          &(mirrly_surface_desc) {
                                              .kind = MIRRLY_SURFACE_NONE,
                                          });
    }

    if (engine->renderer) {
        struct mirrly_d3d11_renderer_stats video_stats;
        mirrly_d3d11_renderer_get_stats(engine->renderer, &video_stats);
        engine->stats.video_frames_rendered = video_stats.frames_rendered;
        engine->stats.average_video_latency_ms = video_stats.average_latency_ms;
    }

    if (engine->audio_renderer) {
        mirrly_wasapi_audio_renderer_close(engine->audio_renderer);
    }

    if (engine->video_decoder_initialized) {
        sc_decoder_destroy(&engine->video_decoder);
        engine->video_decoder_initialized = false;
    }

    if (engine->audio_decoder_initialized) {
        sc_decoder_destroy(&engine->audio_decoder);
        engine->audio_decoder_initialized = false;
    }

    if (engine->recorder_initialized) {
        sc_recorder_destroy(&engine->recorder);
        engine->recorder_initialized = false;
    }

    if (engine->net_initialized) {
        net_cleanup();
        engine->net_initialized = false;
    }

    emit_event(engine, "engine-stopped");
    return MIRRLY_RESULT_OK;
}

void
mirrly_headless_engine_destroy(struct mirrly_headless_engine* engine) {
    if (!engine) {
        return;
    }

    mirrly_headless_engine_stop(engine);

    if (engine->sync_initialized) {
        sc_cond_destroy(&engine->server_cond);
        sc_mutex_destroy(&engine->mutex);
    }

    emit_event(engine, "engine-destroyed");
    mirrly_wasapi_audio_renderer_destroy(engine->audio_renderer);
    mirrly_d3d11_renderer_destroy(engine->renderer);
    free_options(engine);
    free(engine);
}

mirrly_result
mirrly_headless_engine_set_surface(struct mirrly_headless_engine* engine,
                                   const mirrly_surface_desc* surface) {
    if (!engine || !surface) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    if (surface->kind != MIRRLY_SURFACE_NONE
            && (!surface->native_target || surface->width <= 0
                || surface->height <= 0 || surface->rasterization_scale <= 0)) {
        emit_log(engine, MIRRLY_LOG_WARN,
                 "Rejected invalid embedded video surface descriptor.");
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    engine->surface = *surface;
    if (surface->kind == MIRRLY_SURFACE_NONE) {
        mirrly_d3d11_renderer_set_surface(engine->renderer, surface);
        emit_event(engine, "surface-cleared");
        return MIRRLY_RESULT_OK;
    }

    char message[160];
    snprintf(message, sizeof(message),
             "Registered embedded video surface kind=%d size=%dx%d scale=%.2f.",
             (int) surface->kind, surface->width, surface->height,
             surface->rasterization_scale);
    emit_log(engine, MIRRLY_LOG_INFO, message);
    mirrly_result renderer_result =
        mirrly_d3d11_renderer_set_surface(engine->renderer, surface);
    if (renderer_result != MIRRLY_RESULT_OK) {
        return renderer_result;
    }

    emit_event(engine, surface->kind == MIRRLY_SURFACE_SWAP_CHAIN
        ? "surface-swapchain-registered"
        : surface->kind == MIRRLY_SURFACE_HWND
            ? "surface-hwnd-registered"
            : "surface-updated");
    return MIRRLY_RESULT_OK;
}

mirrly_result
mirrly_headless_engine_resize(struct mirrly_headless_engine* engine,
                              int32_t width,
                              int32_t height,
                              float rasterization_scale) {
    if (!engine) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    if (width <= 0 || height <= 0 || rasterization_scale <= 0) {
        emit_log(engine, MIRRLY_LOG_WARN,
                 "Rejected invalid embedded video surface resize.");
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    engine->surface.width = width;
    engine->surface.height = height;
    engine->surface.rasterization_scale = rasterization_scale;
    mirrly_result renderer_result =
        mirrly_d3d11_renderer_resize(engine->renderer, width, height,
                                     rasterization_scale);
    if (renderer_result != MIRRLY_RESULT_OK
            && renderer_result != MIRRLY_RESULT_NOT_READY) {
        return renderer_result;
    }

    emit_event(engine, "surface-resized");
    return MIRRLY_RESULT_OK;
}

static mirrly_result
send_control_msg(struct mirrly_headless_engine* engine,
                 const struct sc_control_msg* msg) {
    if (!engine || !msg) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    if (!engine->options.control_enabled
            || engine->server.control_socket == SC_SOCKET_NONE) {
        return MIRRLY_RESULT_NOT_READY;
    }

    static uint8_t serialized_msg[SC_CONTROL_MSG_MAX_SIZE];
    size_t length = sc_control_msg_serialize(msg, serialized_msg);
    if (!length) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    ssize_t written =
        net_send_all(engine->server.control_socket, serialized_msg, length);
    if ((size_t) written != length) {
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    ++engine->stats.control_messages_sent;
    return MIRRLY_RESULT_OK;
}

static bool
get_control_position(struct mirrly_headless_engine* engine,
                     float normalized_x,
                     float normalized_y,
                     struct sc_position* position) {
    if (!engine->video_width || !engine->video_height) {
        return false;
    }

    normalized_x = clamp_unit(normalized_x);
    normalized_y = clamp_unit(normalized_y);

    position->screen_size.width = engine->video_width;
    position->screen_size.height = engine->video_height;
    position->point.x = (int32_t) (normalized_x * (float) engine->video_width);
    position->point.y = (int32_t) (normalized_y * (float) engine->video_height);
    return true;
}

mirrly_result
mirrly_headless_engine_send_key(struct mirrly_headless_engine* engine,
                                int32_t android_keycode,
                                mirrly_key_action action,
                                uint32_t meta_state) {
    struct sc_control_msg msg;
    memset(&msg, 0, sizeof(msg));
    msg.type = SC_CONTROL_MSG_TYPE_INJECT_KEYCODE;
    msg.inject_keycode.action = action == MIRRLY_KEY_ACTION_UP
        ? AKEY_EVENT_ACTION_UP
        : AKEY_EVENT_ACTION_DOWN;
    msg.inject_keycode.keycode = android_keycode;
    msg.inject_keycode.repeat = action == MIRRLY_KEY_ACTION_REPEAT ? 1 : 0;
    msg.inject_keycode.metastate = meta_state;
    return send_control_msg(engine, &msg);
}

mirrly_result
mirrly_headless_engine_send_text(struct mirrly_headless_engine* engine,
                                 const char* utf8_text) {
    if (!utf8_text) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    struct sc_control_msg msg;
    memset(&msg, 0, sizeof(msg));
    msg.type = SC_CONTROL_MSG_TYPE_INJECT_TEXT;
    msg.inject_text.text = (char*) utf8_text;
    return send_control_msg(engine, &msg);
}

mirrly_result
mirrly_headless_engine_send_pointer(struct mirrly_headless_engine* engine,
                                    int64_t pointer_id,
                                    int32_t action,
                                    float normalized_x,
                                    float normalized_y,
                                    uint32_t buttons) {
    if (!engine) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    struct sc_position position;
    if (!get_control_position(engine, normalized_x, normalized_y, &position)) {
        return MIRRLY_RESULT_NOT_READY;
    }

    struct sc_control_msg msg;
    memset(&msg, 0, sizeof(msg));
    enum android_motionevent_buttons action_button = 0;
    if (action == AMOTION_EVENT_ACTION_DOWN
            || action == AMOTION_EVENT_ACTION_UP) {
        action_button = buttons ? buttons : AMOTION_EVENT_BUTTON_PRIMARY;
    }

    msg.type = SC_CONTROL_MSG_TYPE_INJECT_TOUCH_EVENT;
    msg.inject_touch_event.action = action;
    msg.inject_touch_event.action_button = action_button;
    msg.inject_touch_event.buttons = buttons;
    msg.inject_touch_event.pointer_id = (uint64_t) pointer_id;
    msg.inject_touch_event.position = position;
    msg.inject_touch_event.pressure =
        action == AMOTION_EVENT_ACTION_UP
            || action == AMOTION_EVENT_ACTION_CANCEL ? 0.0f : 1.0f;

    mirrly_result result = send_control_msg(engine, &msg);
    if (result == MIRRLY_RESULT_OK) {
        engine->pointer_x = clamp_unit(normalized_x);
        engine->pointer_y = clamp_unit(normalized_y);
        engine->has_pointer_position = true;
    }

    return result;
}

mirrly_result
mirrly_headless_engine_send_scroll(struct mirrly_headless_engine* engine,
                                   float normalized_x,
                                   float normalized_y,
                                   float horizontal_delta,
                                   float vertical_delta) {
    if (!engine) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    struct sc_position position;
    if (!get_control_position(engine, normalized_x, normalized_y, &position)) {
        return MIRRLY_RESULT_NOT_READY;
    }

    struct sc_control_msg msg;
    memset(&msg, 0, sizeof(msg));
    msg.type = SC_CONTROL_MSG_TYPE_INJECT_SCROLL_EVENT;
    msg.inject_scroll_event.position = position;
    msg.inject_scroll_event.hscroll = horizontal_delta;
    msg.inject_scroll_event.vscroll = vertical_delta;
    msg.inject_scroll_event.buttons = 0;
    return send_control_msg(engine, &msg);
}

mirrly_result
mirrly_headless_engine_set_display_power(
    struct mirrly_headless_engine* engine,
    bool display_on) {
    struct sc_control_msg msg;
    memset(&msg, 0, sizeof(msg));
    msg.type = SC_CONTROL_MSG_TYPE_SET_DISPLAY_POWER;
    msg.set_display_power.on = display_on;
    return send_control_msg(engine, &msg);
}

mirrly_result
mirrly_headless_engine_get_stats(struct mirrly_headless_engine* engine,
                                 mirrly_session_stats* out_stats) {
    if (!engine || !out_stats) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    if (engine->renderer) {
        struct mirrly_d3d11_renderer_stats video_stats;
        mirrly_d3d11_renderer_get_stats(engine->renderer, &video_stats);
        engine->stats.video_frames_rendered = video_stats.frames_rendered;
        engine->stats.average_video_latency_ms = video_stats.average_latency_ms;
    }

    if (engine->audio_renderer) {
        struct mirrly_wasapi_audio_renderer_stats audio_stats;
        memset(&audio_stats, 0, sizeof(audio_stats));
        mirrly_wasapi_audio_renderer_get_stats(engine->audio_renderer,
                                              &audio_stats);
        engine->stats.audio_frames_rendered = audio_stats.frames_rendered;
        engine->stats.audio_frames_dropped = audio_stats.frames_dropped;
        engine->stats.audio_renderer_underruns = audio_stats.underrun_count;
        engine->stats.audio_device_reopen_count =
            audio_stats.device_reopen_count;
        engine->stats.audio_sync_correction_count =
            audio_stats.sync_correction_count;
        engine->stats.average_audio_latency_ms =
            audio_stats.average_latency_ms;
        engine->stats.current_audio_latency_ms =
            audio_stats.current_latency_ms;
        engine->stats.max_audio_latency_ms =
            audio_stats.max_latency_ms;
    }

    *out_stats = engine->stats;
    return MIRRLY_RESULT_OK;
}

#endif
