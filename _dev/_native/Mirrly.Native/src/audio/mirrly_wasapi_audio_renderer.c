#include "audio/mirrly_wasapi_audio_renderer.h"

#include <initguid.h>

#define COBJMACROS
#include <windows.h>
#include <audioclient.h>
#include <mmdeviceapi.h>
#include <mmreg.h>

#include <libavutil/channel_layout.h>
#include <libavutil/samplefmt.h>

#include <math.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#ifndef REFTIMES_PER_SEC
#define REFTIMES_PER_SEC 10000000
#endif

struct mirrly_wasapi_audio_renderer {
    mirrly_callbacks callbacks;

    IMMDeviceEnumerator* enumerator;
    IMMDevice* device;
    IAudioClient* audio_client;
    IAudioRenderClient* render_client;

    UINT32 buffer_frame_count;
    int sample_rate;
    int channels;
    bool started;
    bool initialized;
    bool unavailable_reported;
    bool com_initialized;
    DWORD com_thread_id;
    uint32_t requested_buffer_ms;
    char* selected_device_id;
    uint32_t volume_percent;
    bool muted;
    uint64_t frames_rendered;
    uint64_t frames_dropped;
    uint64_t underrun_count;
    uint64_t device_reopen_count;
    uint64_t sync_correction_count;
    uint64_t latency_sample_count;
    uint64_t latency_sum_ms;
    uint32_t current_latency_ms;
    uint32_t max_latency_ms;
    bool device_opened_once;
    UINT32 start_threshold_frames;
    UINT32 target_padding_frames;
    UINT32 low_padding_frames;
    UINT32 high_padding_frames;
    UINT32 fade_in_frames_remaining;
    UINT32 fade_in_total_frames;
    bool underrun_active;
};

static void
emit_log(struct mirrly_wasapi_audio_renderer* renderer,
         mirrly_log_level level,
         const char* message) {
    if (renderer->callbacks.on_log && message) {
        renderer->callbacks.on_log(renderer->callbacks.context, level, message);
    }
}

static void
emit_event(struct mirrly_wasapi_audio_renderer* renderer,
           const char* event_name) {
    if (renderer->callbacks.on_session_event && event_name) {
        renderer->callbacks.on_session_event(renderer->callbacks.context,
                                             event_name);
    }
}

static void
safe_release_unknown(IUnknown** object) {
    if (object && *object) {
        IUnknown_Release(*object);
        *object = NULL;
    }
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

static wchar_t*
utf8_to_wide(const char* value) {
    if (!value || !*value) {
        return NULL;
    }

    int required = MultiByteToWideChar(CP_UTF8, 0, value, -1, NULL, 0);
    if (required <= 0) {
        return NULL;
    }

    wchar_t* wide = calloc((size_t) required, sizeof(wchar_t));
    if (!wide) {
        return NULL;
    }

    if (!MultiByteToWideChar(CP_UTF8, 0, value, -1, wide, required)) {
        free(wide);
        return NULL;
    }

    return wide;
}

static mirrly_result
ensure_com_initialized(struct mirrly_wasapi_audio_renderer* renderer) {
    DWORD current_thread_id = GetCurrentThreadId();
    if (renderer->com_initialized
            && renderer->com_thread_id == current_thread_id) {
        return MIRRLY_RESULT_OK;
    }

    if (renderer->com_initialized) {
        return MIRRLY_RESULT_NOT_READY;
    }

    HRESULT hr = CoInitializeEx(NULL, COINIT_MULTITHREADED);
    if (FAILED(hr) && hr != RPC_E_CHANGED_MODE) {
        emit_log(renderer, MIRRLY_LOG_WARN,
                 "WASAPI audio renderer could not initialize COM.");
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    renderer->com_initialized = hr != RPC_E_CHANGED_MODE;
    renderer->com_thread_id = current_thread_id;
    return MIRRLY_RESULT_OK;
}

static UINT32
ms_to_frames(int sample_rate, uint32_t duration_ms) {
    if (sample_rate <= 0 || duration_ms == 0) {
        return 0;
    }

    uint64_t frames = ((uint64_t) sample_rate * duration_ms + 999u) / 1000u;
    return (UINT32) frames;
}

static void
queue_fade_in(struct mirrly_wasapi_audio_renderer* renderer,
              uint32_t duration_ms) {
    UINT32 fade_frames = ms_to_frames(renderer->sample_rate, duration_ms);
    if (fade_frames == 0) {
        return;
    }

    if (fade_frames > renderer->fade_in_frames_remaining) {
        renderer->fade_in_frames_remaining = fade_frames;
        renderer->fade_in_total_frames = fade_frames;
    }
}

static void
update_latency_stats(struct mirrly_wasapi_audio_renderer* renderer,
                     UINT32 padding) {
    if (!renderer || renderer->sample_rate <= 0) {
        return;
    }

    renderer->current_latency_ms =
        (uint32_t) (((uint64_t) padding * 1000u)
            / (uint64_t) renderer->sample_rate);
    if (renderer->current_latency_ms > renderer->max_latency_ms) {
        renderer->max_latency_ms = renderer->current_latency_ms;
    }

    renderer->latency_sum_ms += renderer->current_latency_ms;
    ++renderer->latency_sample_count;

    bool low_buffer = renderer->started
        && padding <= (renderer->low_padding_frames > 1
                ? renderer->low_padding_frames
                : 1u);
    if (low_buffer && !renderer->underrun_active) {
        ++renderer->underrun_count;
        renderer->underrun_active = true;
    } else if (!low_buffer) {
        renderer->underrun_active = false;
    }
}

static int
codec_channel_count(const AVCodecContext* codec_context) {
    if (!codec_context) {
        return 0;
    }

    return codec_context->ch_layout.nb_channels;
}

static int
frame_channel_count(const AVFrame* frame) {
    if (!frame) {
        return 0;
    }

    return frame->ch_layout.nb_channels;
}

static bool
is_supported_sample_format(enum AVSampleFormat format) {
    switch (format) {
        case AV_SAMPLE_FMT_U8:
        case AV_SAMPLE_FMT_U8P:
        case AV_SAMPLE_FMT_S16:
        case AV_SAMPLE_FMT_S16P:
        case AV_SAMPLE_FMT_S32:
        case AV_SAMPLE_FMT_S32P:
        case AV_SAMPLE_FMT_FLT:
        case AV_SAMPLE_FMT_FLTP:
        case AV_SAMPLE_FMT_DBL:
        case AV_SAMPLE_FMT_DBLP:
            return true;
        default:
            return false;
    }
}

static float
sample_to_float(const AVFrame* frame, int sample_index, int channel_index) {
    int channels = frame_channel_count(frame);
    enum AVSampleFormat format = (enum AVSampleFormat) frame->format;
    bool planar = av_sample_fmt_is_planar(format) != 0;
    int packed_index = sample_index * channels + channel_index;

    switch (format) {
        case AV_SAMPLE_FMT_U8:
            return (((const uint8_t*) frame->extended_data[0])[packed_index]
                - 128) / 128.0f;
        case AV_SAMPLE_FMT_U8P:
            return (((const uint8_t*) frame->extended_data[channel_index])
                [sample_index] - 128) / 128.0f;
        case AV_SAMPLE_FMT_S16:
            return ((const int16_t*) frame->extended_data[0])[packed_index]
                / 32768.0f;
        case AV_SAMPLE_FMT_S16P:
            return ((const int16_t*) frame->extended_data[channel_index])
                [sample_index] / 32768.0f;
        case AV_SAMPLE_FMT_S32:
            return ((const int32_t*) frame->extended_data[0])[packed_index]
                / 2147483648.0f;
        case AV_SAMPLE_FMT_S32P:
            return ((const int32_t*) frame->extended_data[channel_index])
                [sample_index] / 2147483648.0f;
        case AV_SAMPLE_FMT_FLT:
            return ((const float*) frame->extended_data[0])[packed_index];
        case AV_SAMPLE_FMT_FLTP:
            return ((const float*) frame->extended_data[channel_index])
                [sample_index];
        case AV_SAMPLE_FMT_DBL:
            return (float) ((const double*) frame->extended_data[0])
                [packed_index];
        case AV_SAMPLE_FMT_DBLP:
            return (float) ((const double*) frame->extended_data[channel_index])
                [sample_index];
        default:
            (void) planar;
            return 0;
    }
}

static float
clamp_sample(float value) {
    if (value < -1.0f) {
        return -1.0f;
    }

    if (value > 1.0f) {
        return 1.0f;
    }

    return value;
}

static void
write_float_interleaved(const AVFrame* frame,
                        int source_offset,
                        int frame_count,
                        int output_channels,
                        float gain,
                        bool muted,
                        UINT32* fade_in_frames_remaining,
                        UINT32* fade_in_total_frames,
                        float* output) {
    int input_channels = frame_channel_count(frame);
    UINT32 fade_remaining = fade_in_frames_remaining
        ? *fade_in_frames_remaining
        : 0;
    UINT32 fade_total = fade_in_total_frames ? *fade_in_total_frames : 0;
    for (int sample = 0; sample < frame_count; ++sample) {
        float fade = 1.0f;
        if (fade_remaining > 0 && fade_total > 0) {
            UINT32 completed = fade_total - fade_remaining;
            fade = (float) (completed + 1) / (float) fade_total;
        }

        for (int channel = 0; channel < output_channels; ++channel) {
            int source_channel =
                channel < input_channels ? channel : input_channels - 1;
            float value = muted
                ? 0.0f
                : sample_to_float(frame, source_offset + sample,
                                  source_channel) * gain * fade;
            output[sample * output_channels + channel] = clamp_sample(value);
        }

        if (fade_remaining > 0) {
            --fade_remaining;
        }
    }

    if (fade_in_frames_remaining) {
        *fade_in_frames_remaining = fade_remaining;
    }

    if (fade_in_total_frames && fade_remaining == 0) {
        *fade_in_total_frames = 0;
    }
}

static void
release_wasapi_objects(struct mirrly_wasapi_audio_renderer* renderer) {
    if (renderer->audio_client && renderer->started) {
        IAudioClient_Stop(renderer->audio_client);
    }

    safe_release_unknown((IUnknown**) &renderer->render_client);
    safe_release_unknown((IUnknown**) &renderer->audio_client);
    safe_release_unknown((IUnknown**) &renderer->device);
    safe_release_unknown((IUnknown**) &renderer->enumerator);

    renderer->buffer_frame_count = 0;
    renderer->sample_rate = 0;
    renderer->channels = 0;
    renderer->started = false;
    renderer->initialized = false;
}

static bool
open_output_device(struct mirrly_wasapi_audio_renderer* renderer) {
    HRESULT hr;
    if (renderer->selected_device_id && renderer->selected_device_id[0]) {
        wchar_t* device_id_wide = utf8_to_wide(renderer->selected_device_id);
        if (device_id_wide) {
            hr = IMMDeviceEnumerator_GetDevice(renderer->enumerator,
                                               device_id_wide,
                                               &renderer->device);
            free(device_id_wide);
            if (SUCCEEDED(hr)) {
                return true;
            }

            emit_log(renderer, MIRRLY_LOG_WARN,
                     "Configured audio output device is unavailable; falling back to the system default endpoint.");
            emit_event(renderer, "audio-renderer-device-fallback");
        }
    }

    hr = IMMDeviceEnumerator_GetDefaultAudioEndpoint(renderer->enumerator,
                                                     eRender,
                                                     eConsole,
                                                     &renderer->device);
    return SUCCEEDED(hr);
}

static mirrly_result
initialize_wasapi(struct mirrly_wasapi_audio_renderer* renderer,
                  int sample_rate,
                  int channels) {
    mirrly_result com_result = ensure_com_initialized(renderer);
    if (com_result != MIRRLY_RESULT_OK) {
        return com_result;
    }

    HRESULT hr = CoCreateInstance(&CLSID_MMDeviceEnumerator, NULL, CLSCTX_ALL,
                                  &IID_IMMDeviceEnumerator,
                                  (void**) &renderer->enumerator);
    if (FAILED(hr)) {
        emit_log(renderer, MIRRLY_LOG_WARN,
                 "WASAPI audio renderer could not create device enumerator.");
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    if (!open_output_device(renderer)) {
        emit_log(renderer, MIRRLY_LOG_WARN,
                 "WASAPI audio renderer could not find a usable output device.");
        return MIRRLY_RESULT_NOT_READY;
    }

    hr = IMMDevice_Activate(renderer->device, &IID_IAudioClient, CLSCTX_ALL,
                            NULL, (void**) &renderer->audio_client);
    if (FAILED(hr)) {
        emit_log(renderer, MIRRLY_LOG_WARN,
                 "WASAPI audio renderer could not activate IAudioClient.");
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    WAVEFORMATEXTENSIBLE format;
    memset(&format, 0, sizeof(format));
    format.Format.wFormatTag = WAVE_FORMAT_EXTENSIBLE;
    format.Format.nChannels = (WORD) channels;
    format.Format.nSamplesPerSec = (DWORD) sample_rate;
    format.Format.wBitsPerSample = 32;
    format.Format.nBlockAlign = (WORD) (channels * sizeof(float));
    format.Format.nAvgBytesPerSec =
        format.Format.nSamplesPerSec * format.Format.nBlockAlign;
    format.Format.cbSize =
        (WORD) (sizeof(WAVEFORMATEXTENSIBLE) - sizeof(WAVEFORMATEX));
    format.Samples.wValidBitsPerSample = 32;
    format.dwChannelMask = channels == 1 ? SPEAKER_FRONT_CENTER
        : SPEAKER_FRONT_LEFT | SPEAKER_FRONT_RIGHT;
    format.SubFormat = KSDATAFORMAT_SUBTYPE_IEEE_FLOAT;

    WAVEFORMATEX* closest_match = NULL;
    hr = IAudioClient_IsFormatSupported(renderer->audio_client,
                                        AUDCLNT_SHAREMODE_SHARED,
                                        &format.Format,
                                        &closest_match);
    if (closest_match) {
        CoTaskMemFree(closest_match);
    }

    if (FAILED(hr)) {
        emit_log(renderer, MIRRLY_LOG_WARN,
                 "WASAPI audio renderer rejected the decoded audio format.");
        return MIRRLY_RESULT_NOT_SUPPORTED;
    }

    uint32_t requested_buffer_ms = renderer->requested_buffer_ms;
    if (!requested_buffer_ms) {
        requested_buffer_ms = 45;
    }

    uint32_t stream_buffer_ms = requested_buffer_ms + 80;
    if (stream_buffer_ms < 120) {
        stream_buffer_ms = 120;
    }
    if (stream_buffer_ms > 250) {
        stream_buffer_ms = 250;
    }

    REFERENCE_TIME buffer_duration =
        ((REFERENCE_TIME) stream_buffer_ms * REFTIMES_PER_SEC) / 1000;
    hr = IAudioClient_Initialize(renderer->audio_client,
                                 AUDCLNT_SHAREMODE_SHARED,
                                 AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM
                                     | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY,
                                 buffer_duration,
                                 0,
                                 &format.Format,
                                 NULL);
    if (FAILED(hr)) {
        emit_log(renderer, MIRRLY_LOG_WARN,
                 "WASAPI audio renderer could not initialize shared stream.");
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    hr = IAudioClient_GetService(renderer->audio_client,
                                 &IID_IAudioRenderClient,
                                 (void**) &renderer->render_client);
    if (FAILED(hr)) {
        emit_log(renderer, MIRRLY_LOG_WARN,
                 "WASAPI audio renderer could not get render client.");
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    hr = IAudioClient_GetBufferSize(renderer->audio_client,
                                    &renderer->buffer_frame_count);
    if (FAILED(hr) || renderer->buffer_frame_count == 0) {
        emit_log(renderer, MIRRLY_LOG_WARN,
                 "WASAPI audio renderer could not query buffer size.");
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    renderer->sample_rate = sample_rate;
    renderer->channels = channels;
    renderer->initialized = true;
    renderer->underrun_active = false;
    renderer->current_latency_ms = 0;
    renderer->fade_in_frames_remaining = 0;
    renderer->fade_in_total_frames = 0;

    uint32_t desired_buffer_ms = renderer->requested_buffer_ms;
    if (!desired_buffer_ms) {
        desired_buffer_ms = 45;
    }

    UINT32 min_target_frames = ms_to_frames(sample_rate, 20);
    UINT32 desired_target_frames = ms_to_frames(sample_rate, desired_buffer_ms);
    if (desired_target_frames < min_target_frames) {
        desired_target_frames = min_target_frames;
    }

    UINT32 max_target_frames = renderer->buffer_frame_count > 1
        ? renderer->buffer_frame_count - 1
        : renderer->buffer_frame_count;
    if (desired_target_frames > max_target_frames) {
        desired_target_frames = max_target_frames;
    }

    renderer->target_padding_frames = desired_target_frames;
    renderer->start_threshold_frames = desired_target_frames;
    renderer->low_padding_frames = desired_target_frames / 2;
    if (renderer->low_padding_frames == 0) {
        renderer->low_padding_frames = 1;
    }

    renderer->high_padding_frames =
        desired_target_frames + desired_target_frames / 2;
    if (renderer->high_padding_frames > max_target_frames) {
        renderer->high_padding_frames = max_target_frames;
    }
    if (renderer->high_padding_frames < renderer->target_padding_frames) {
        renderer->high_padding_frames = renderer->target_padding_frames;
    }
    queue_fade_in(renderer, 3);

    if (renderer->device_opened_once) {
        ++renderer->device_reopen_count;
    } else {
        renderer->device_opened_once = true;
    }
    emit_event(renderer, "audio-renderer-opened");
    return MIRRLY_RESULT_OK;
}

mirrly_result
mirrly_wasapi_audio_renderer_create(
    const mirrly_callbacks* callbacks,
    uint32_t requested_buffer_ms,
    const char* selected_device_id,
    uint32_t volume_percent,
    bool muted,
    struct mirrly_wasapi_audio_renderer** out_renderer) {
    if (!out_renderer) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    struct mirrly_wasapi_audio_renderer* renderer =
        calloc(1, sizeof(*renderer));
    if (!renderer) {
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    if (callbacks) {
        renderer->callbacks = *callbacks;
    }

    renderer->requested_buffer_ms = requested_buffer_ms;
    renderer->selected_device_id = duplicate_string(selected_device_id);
    if (selected_device_id && !renderer->selected_device_id) {
        free(renderer);
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }
    renderer->volume_percent = volume_percent;
    renderer->muted = muted;

    *out_renderer = renderer;
    return MIRRLY_RESULT_OK;
}

void
mirrly_wasapi_audio_renderer_destroy(
    struct mirrly_wasapi_audio_renderer* renderer) {
    if (!renderer) {
        return;
    }

    mirrly_wasapi_audio_renderer_close(renderer);
    free(renderer->selected_device_id);
    free(renderer);
}

mirrly_result
mirrly_wasapi_audio_renderer_open(
    struct mirrly_wasapi_audio_renderer* renderer,
    const AVCodecContext* codec_context) {
    if (!renderer || !codec_context) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    int sample_rate = codec_context->sample_rate;
    int channels = codec_channel_count(codec_context);
    if (sample_rate <= 0 || channels <= 0 || channels > 2) {
        emit_log(renderer, MIRRLY_LOG_WARN,
                 "WASAPI audio renderer received an unsupported codec layout.");
        return MIRRLY_RESULT_NOT_SUPPORTED;
    }

    release_wasapi_objects(renderer);
    return initialize_wasapi(renderer, sample_rate, channels);
}

void
mirrly_wasapi_audio_renderer_close(
    struct mirrly_wasapi_audio_renderer* renderer) {
    if (!renderer) {
        return;
    }

    bool was_initialized = renderer->initialized;
    release_wasapi_objects(renderer);
    if (was_initialized) {
        emit_event(renderer, "audio-renderer-closed");
    }

    if (renderer->com_initialized
            && renderer->com_thread_id == GetCurrentThreadId()) {
        CoUninitialize();
    }

    renderer->com_initialized = false;
    renderer->com_thread_id = 0;
}

mirrly_result
mirrly_wasapi_audio_renderer_render_frame(
    struct mirrly_wasapi_audio_renderer* renderer,
    const AVFrame* frame) {
    if (!renderer || !frame) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    int frame_channels = frame_channel_count(frame);
    if (frame->sample_rate <= 0 || frame_channels <= 0 || frame->nb_samples <= 0
            || frame_channels > 2) {
        return MIRRLY_RESULT_NOT_SUPPORTED;
    }

    enum AVSampleFormat format = (enum AVSampleFormat) frame->format;
    if (!is_supported_sample_format(format)) {
        if (!renderer->unavailable_reported) {
            emit_log(renderer, MIRRLY_LOG_WARN,
                     "WASAPI audio renderer received an unsupported sample format.");
            renderer->unavailable_reported = true;
        }
        return MIRRLY_RESULT_NOT_SUPPORTED;
    }

    if (!renderer->initialized
            || renderer->sample_rate != frame->sample_rate
            || renderer->channels != frame_channels) {
        release_wasapi_objects(renderer);
        mirrly_result init_result =
            initialize_wasapi(renderer, frame->sample_rate, frame_channels);
        if (init_result != MIRRLY_RESULT_OK) {
            return init_result;
        }
    }

    int frames_remaining = frame->nb_samples;
    int source_offset = 0;
    int wait_attempts = 0;
    float gain = (float) renderer->volume_percent / 100.0f;
    while (frames_remaining > 0) {
        UINT32 padding = 0;
        HRESULT hr = IAudioClient_GetCurrentPadding(renderer->audio_client,
                                                    &padding);
        if (FAILED(hr)) {
            return MIRRLY_RESULT_INTERNAL_ERROR;
        }

        update_latency_stats(renderer, padding);

        if (renderer->started
                && padding > renderer->high_padding_frames
                && renderer->target_padding_frames < padding) {
            UINT32 overshoot = padding - renderer->target_padding_frames;
            bool low_latency_audio =
                renderer->requested_buffer_ms > 0
                && renderer->requested_buffer_ms <= 25;
            bool stable_experiment_audio =
                renderer->requested_buffer_ms > 25
                && renderer->requested_buffer_ms <= 35;
            uint32_t trim_slack_ms = stable_experiment_audio ? 45
                : low_latency_audio ? 30 : 20;
            UINT32 trim_slack_frames =
                ms_to_frames(renderer->sample_rate, trim_slack_ms);
            if (overshoot > trim_slack_frames) {
                int max_wait_attempts = stable_experiment_audio ? 60
                    : low_latency_audio ? 30 : 20;
                if (wait_attempts++ < max_wait_attempts) {
                    Sleep(1);
                    continue;
                }

                wait_attempts = 0;
                UINT32 trim_cap_frames =
                    ms_to_frames(renderer->sample_rate, 1);
                UINT32 trim_frames = overshoot - trim_slack_frames;
                if (trim_frames > trim_cap_frames) {
                    trim_frames = trim_cap_frames;
                }

                int frames_to_trim = (int) trim_frames;
                if (frames_to_trim > frames_remaining) {
                    frames_to_trim = frames_remaining;
                }

                source_offset += frames_to_trim;
                frames_remaining -= frames_to_trim;
                renderer->frames_dropped += (uint64_t) frames_to_trim;
                ++renderer->sync_correction_count;
                // Keep sync trims rare. Frequent tiny discontinuities are more
                // audible than a little extra buffered latency.
                continue;
            }
        }

        UINT32 available = renderer->buffer_frame_count > padding
            ? renderer->buffer_frame_count - padding
            : 0;
        if (available == 0) {
            if (!renderer->started
                    && padding >= renderer->start_threshold_frames) {
                hr = IAudioClient_Start(renderer->audio_client);
                if (FAILED(hr)) {
                    return MIRRLY_RESULT_INTERNAL_ERROR;
                }

                renderer->started = true;
                emit_event(renderer, "audio-renderer-started");
                wait_attempts = 0;
                continue;
            }

            if (wait_attempts++ < 12) {
                Sleep(1);
                continue;
            }

            renderer->frames_dropped += (uint64_t) frames_remaining;
            ++renderer->sync_correction_count;
            // Dropping a full frame is already a discontinuity; forcing the
            // next queued samples through a zero fade makes it more audible.
            break;
        }
        wait_attempts = 0;

        UINT32 frames_to_write = (UINT32) frames_remaining < available
            ? (UINT32) frames_remaining
            : available;

        BYTE* wasapi_data = NULL;
        hr = IAudioRenderClient_GetBuffer(renderer->render_client,
                                          frames_to_write,
                                          &wasapi_data);
        if (FAILED(hr)) {
            return MIRRLY_RESULT_INTERNAL_ERROR;
        }

        write_float_interleaved(frame, source_offset, (int) frames_to_write,
                                renderer->channels, gain, renderer->muted,
                                &renderer->fade_in_frames_remaining,
                                &renderer->fade_in_total_frames,
                                (float*) wasapi_data);

        hr = IAudioRenderClient_ReleaseBuffer(renderer->render_client,
                                              frames_to_write,
                                              0);
        if (FAILED(hr)) {
            return MIRRLY_RESULT_INTERNAL_ERROR;
        }

        renderer->frames_rendered += frames_to_write;

        UINT32 buffered_after_write = padding + frames_to_write;
        bool should_start = !renderer->started
            && buffered_after_write >= renderer->start_threshold_frames;
        if (should_start) {
            hr = IAudioClient_Start(renderer->audio_client);
            if (FAILED(hr)) {
                return MIRRLY_RESULT_INTERNAL_ERROR;
            }

            renderer->started = true;
            emit_event(renderer, "audio-renderer-started");
        }

        frames_remaining -= (int) frames_to_write;
        source_offset += (int) frames_to_write;
    }

    if (frames_remaining > 0) {
        renderer->frames_dropped += (uint64_t) frames_remaining;
    }

    return MIRRLY_RESULT_OK;
}

void
mirrly_wasapi_audio_renderer_get_stats(
    const struct mirrly_wasapi_audio_renderer* renderer,
    struct mirrly_wasapi_audio_renderer_stats* out_stats) {
    if (!renderer || !out_stats) {
        return;
    }

    out_stats->frames_rendered = renderer->frames_rendered;
    out_stats->frames_dropped = renderer->frames_dropped;
    out_stats->underrun_count = renderer->underrun_count;
    out_stats->device_reopen_count = renderer->device_reopen_count;
    out_stats->sync_correction_count = renderer->sync_correction_count;
    out_stats->current_latency_ms = renderer->current_latency_ms;
    out_stats->average_latency_ms = renderer->latency_sample_count
        ? (uint32_t) (renderer->latency_sum_ms / renderer->latency_sample_count)
        : 0;
    out_stats->max_latency_ms = renderer->max_latency_ms;
}
