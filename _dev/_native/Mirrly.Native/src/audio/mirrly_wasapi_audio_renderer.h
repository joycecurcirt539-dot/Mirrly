#ifndef MIRRLY_WASAPI_AUDIO_RENDERER_H
#define MIRRLY_WASAPI_AUDIO_RENDERER_H

#include "mirrly_native.h"

#include <libavcodec/avcodec.h>

struct mirrly_wasapi_audio_renderer;

struct mirrly_wasapi_audio_renderer_stats {
    uint64_t frames_rendered;
    uint64_t frames_dropped;
    uint64_t underrun_count;
    uint64_t device_reopen_count;
    uint64_t sync_correction_count;
    uint32_t average_latency_ms;
    uint32_t current_latency_ms;
    uint32_t max_latency_ms;
};

mirrly_result
mirrly_wasapi_audio_renderer_create(
    const mirrly_callbacks* callbacks,
    uint32_t requested_buffer_ms,
    const char* selected_device_id,
    uint32_t volume_percent,
    bool muted,
    struct mirrly_wasapi_audio_renderer** out_renderer);

void
mirrly_wasapi_audio_renderer_destroy(
    struct mirrly_wasapi_audio_renderer* renderer);

mirrly_result
mirrly_wasapi_audio_renderer_open(
    struct mirrly_wasapi_audio_renderer* renderer,
    const AVCodecContext* codec_context);

void
mirrly_wasapi_audio_renderer_close(
    struct mirrly_wasapi_audio_renderer* renderer);

mirrly_result
mirrly_wasapi_audio_renderer_render_frame(
    struct mirrly_wasapi_audio_renderer* renderer,
    const AVFrame* frame);

void
mirrly_wasapi_audio_renderer_get_stats(
    const struct mirrly_wasapi_audio_renderer* renderer,
    struct mirrly_wasapi_audio_renderer_stats* out_stats);

#endif
