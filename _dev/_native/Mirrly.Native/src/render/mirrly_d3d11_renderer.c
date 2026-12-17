#include "render/mirrly_d3d11_renderer.h"

#define COBJMACROS
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <dxgi1_3.h>
#include <dxgi1_5.h>
#include <unknwn.h>

#include <libavutil/frame.h>
#include <libswscale/swscale.h>

#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

typedef struct ISwapChainPanelNative ISwapChainPanelNative;

typedef struct ISwapChainPanelNativeVtbl {
    HRESULT (STDMETHODCALLTYPE* QueryInterface)(
        ISwapChainPanelNative* This,
        REFIID riid,
        void** ppvObject);
    ULONG (STDMETHODCALLTYPE* AddRef)(ISwapChainPanelNative* This);
    ULONG (STDMETHODCALLTYPE* Release)(ISwapChainPanelNative* This);
    HRESULT (STDMETHODCALLTYPE* SetSwapChain)(
        ISwapChainPanelNative* This,
        IDXGISwapChain* swapChain);
} ISwapChainPanelNativeVtbl;

struct ISwapChainPanelNative {
    const ISwapChainPanelNativeVtbl* lpVtbl;
};

static const GUID MIRRLY_IID_ISwapChainPanelNative = {
    0x63aad0b8,
    0x7c24,
    0x40ff,
    { 0x85, 0xa8, 0x64, 0x0d, 0x94, 0x4c, 0xc3, 0x25 },
};

static const GUID MIRRLY_IID_IDXGIFactory5 = {
    0x7632e1f5,
    0xee65,
    0x4dca,
    { 0x87, 0xfd, 0x84, 0xcd, 0x75, 0xf8, 0x83, 0x8d },
};

struct mirrly_d3d11_renderer {
    mirrly_callbacks callbacks;
    bool low_latency;
    LARGE_INTEGER qpc_freq;

    /* mailbox_lock + mailbox_cv guard only the 1-slot frame handoff and metrics.
       NEVER nest mailbox_lock and d3d_lock. */
    CRITICAL_SECTION mailbox_lock;
    bool mailbox_lock_initialized;
    CONDITION_VARIABLE mailbox_cv;
    AVFrame* pending_frame;
    bool has_pending_frame;
    LARGE_INTEGER pending_enqueue_qpc;
    bool surface_active;
    bool shutdown;
    uint64_t frames_rendered;
    uint64_t frames_dropped;
    uint64_t latency_sum_ms;
    uint64_t latency_samples;

    /* d3d_lock guards D3D11/DXGI device, swapchain, and GPU staging/VP state. */
    CRITICAL_SECTION d3d_lock;
    bool d3d_lock_initialized;

    ID3D11Device* device;
    ID3D11DeviceContext* context;
    IDXGIFactory2* factory;
    IDXGISwapChain1* swap_chain;
    ISwapChainPanelNative* panel;

    mirrly_surface_kind surface_kind;
    UINT swap_chain_flags;
    bool tearing_supported;
    int32_t width;
    int32_t height;
    float rasterization_scale;
    uint64_t surface_generation;

    /* Cached GPU NV12 -> BGRA VideoProcessor state (protected by d3d_lock). */
    ID3D11VideoDevice* video_device;
    ID3D11VideoContext* video_context;
    ID3D11VideoProcessorEnumerator* vp_enum;
    ID3D11VideoProcessor* vp;
    ID3D11Texture2D* vp_input_tex;
    ID3D11Texture2D* vp_staging_tex;
    ID3D11VideoProcessorInputView* vp_input_view;
    int32_t vp_input_w;
    int32_t vp_input_h;
    int32_t vp_output_w;
    int32_t vp_output_h;
    bool video_processor_available;
    bool video_processor_fallback_logged;

    /* Cached BGRA staging texture (protected by d3d_lock). */
    ID3D11Texture2D* bgra_staging_tex;
    int32_t bgra_staging_w;
    int32_t bgra_staging_h;

    /* CPU scratch buffers owned exclusively by render_thread_main (and freed after join). */
    struct SwsContext* sws;
    uint8_t* cpu_nv12_buffer;
    size_t cpu_nv12_capacity;
    uint8_t* cpu_bgra_buffer;
    size_t cpu_bgra_capacity;

    HANDLE render_thread;
};

static void
emit_log(struct mirrly_d3d11_renderer* renderer,
         mirrly_log_level level,
         const char* message) {
    if (renderer->callbacks.on_log && message) {
        renderer->callbacks.on_log(renderer->callbacks.context, level, message);
    }
}

static void
emit_event(struct mirrly_d3d11_renderer* renderer, const char* event_name) {
    if (renderer->callbacks.on_session_event && event_name) {
        renderer->callbacks.on_session_event(renderer->callbacks.context,
                                             event_name);
    }
}

static mirrly_result
result_from_hr(struct mirrly_d3d11_renderer* renderer,
               HRESULT hr,
               const char* operation) {
    if (SUCCEEDED(hr)) {
        return MIRRLY_RESULT_OK;
    }

    char message[192];
    snprintf(message, sizeof(message), "%s failed with HRESULT 0x%08lx.",
             operation, (unsigned long) hr);
    emit_log(renderer, MIRRLY_LOG_ERROR, message);
    return MIRRLY_RESULT_INTERNAL_ERROR;
}

static void
release_vp_resources_locked(struct mirrly_d3d11_renderer* renderer) {
    if (renderer->vp_input_view) {
        ID3D11VideoProcessorInputView_Release(renderer->vp_input_view);
        renderer->vp_input_view = NULL;
    }

    if (renderer->vp_input_tex) {
        ID3D11Texture2D_Release(renderer->vp_input_tex);
        renderer->vp_input_tex = NULL;
    }

    if (renderer->vp_staging_tex) {
        ID3D11Texture2D_Release(renderer->vp_staging_tex);
        renderer->vp_staging_tex = NULL;
    }

    if (renderer->vp) {
        ID3D11VideoProcessor_Release(renderer->vp);
        renderer->vp = NULL;
    }

    if (renderer->vp_enum) {
        ID3D11VideoProcessorEnumerator_Release(renderer->vp_enum);
        renderer->vp_enum = NULL;
    }

    renderer->vp_input_w = 0;
    renderer->vp_input_h = 0;
    renderer->vp_output_w = 0;
    renderer->vp_output_h = 0;
}

static void
release_bgra_staging_locked(struct mirrly_d3d11_renderer* renderer) {
    if (renderer->bgra_staging_tex) {
        ID3D11Texture2D_Release(renderer->bgra_staging_tex);
        renderer->bgra_staging_tex = NULL;
    }

    renderer->bgra_staging_w = 0;
    renderer->bgra_staging_h = 0;
}

static void
release_swap_chain_resources(struct mirrly_d3d11_renderer* renderer) {
    release_bgra_staging_locked(renderer);
    release_vp_resources_locked(renderer);

    if (renderer->panel) {
        renderer->panel->lpVtbl->SetSwapChain(renderer->panel, NULL);
    }

    if (renderer->swap_chain) {
        IDXGISwapChain1_Release(renderer->swap_chain);
        renderer->swap_chain = NULL;
    }

    if (renderer->panel) {
        renderer->panel->lpVtbl->Release(renderer->panel);
        renderer->panel = NULL;
    }

    renderer->surface_kind = MIRRLY_SURFACE_NONE;
    renderer->swap_chain_flags = 0;
}

static void
release_device_resources(struct mirrly_d3d11_renderer* renderer) {
    release_swap_chain_resources(renderer);

    if (renderer->video_context) {
        ID3D11VideoContext_Release(renderer->video_context);
        renderer->video_context = NULL;
    }

    if (renderer->video_device) {
        ID3D11VideoDevice_Release(renderer->video_device);
        renderer->video_device = NULL;
    }

    renderer->video_processor_available = false;
    renderer->tearing_supported = false;

    if (renderer->factory) {
        IDXGIFactory2_Release(renderer->factory);
        renderer->factory = NULL;
    }

    if (renderer->context) {
        ID3D11DeviceContext_Release(renderer->context);
        renderer->context = NULL;
    }

    if (renderer->device) {
        ID3D11Device_Release(renderer->device);
        renderer->device = NULL;
    }
}

static void
probe_video_processor_locked(struct mirrly_d3d11_renderer* renderer) {
    renderer->video_processor_available = false;
    if (!renderer->device || !renderer->context) {
        return;
    }

    HRESULT hr = ID3D11Device_QueryInterface(renderer->device,
                                             &IID_ID3D11VideoDevice,
                                             (void**) &renderer->video_device);
    if (FAILED(hr) || !renderer->video_device) {
        renderer->video_device = NULL;
        return;
    }

    hr = ID3D11DeviceContext_QueryInterface(renderer->context,
                                            &IID_ID3D11VideoContext,
                                            (void**) &renderer->video_context);
    if (FAILED(hr) || !renderer->video_context) {
        ID3D11VideoDevice_Release(renderer->video_device);
        renderer->video_device = NULL;
        renderer->video_context = NULL;
        return;
    }

    D3D11_VIDEO_PROCESSOR_CONTENT_DESC probe_desc;
    memset(&probe_desc, 0, sizeof(probe_desc));
    probe_desc.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
    probe_desc.InputFrameRate.Numerator = 60;
    probe_desc.InputFrameRate.Denominator = 1;
    probe_desc.InputWidth = 1280;
    probe_desc.InputHeight = 720;
    probe_desc.OutputFrameRate.Numerator = 60;
    probe_desc.OutputFrameRate.Denominator = 1;
    probe_desc.OutputWidth = 1280;
    probe_desc.OutputHeight = 720;
    probe_desc.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;

    ID3D11VideoProcessorEnumerator* probe_enum = NULL;
    hr = ID3D11VideoDevice_CreateVideoProcessorEnumerator(renderer->video_device,
                                                          &probe_desc,
                                                          &probe_enum);
    if (FAILED(hr) || !probe_enum) {
        ID3D11VideoContext_Release(renderer->video_context);
        ID3D11VideoDevice_Release(renderer->video_device);
        renderer->video_context = NULL;
        renderer->video_device = NULL;
        return;
    }

    UINT in_flags = 0;
    UINT out_flags = 0;
    HRESULT hr_in = ID3D11VideoProcessorEnumerator_CheckVideoProcessorFormat(
        probe_enum, DXGI_FORMAT_NV12, &in_flags);
    HRESULT hr_out = ID3D11VideoProcessorEnumerator_CheckVideoProcessorFormat(
        probe_enum, DXGI_FORMAT_B8G8R8A8_UNORM, &out_flags);
    ID3D11VideoProcessorEnumerator_Release(probe_enum);

    if (SUCCEEDED(hr_in) && SUCCEEDED(hr_out)
            && (in_flags & D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_INPUT) != 0
            && (out_flags & D3D11_VIDEO_PROCESSOR_FORMAT_SUPPORT_OUTPUT) != 0) {
        renderer->video_processor_available = true;
        emit_event(renderer, "d3d11-video-processor-enabled");
    } else {
        ID3D11VideoContext_Release(renderer->video_context);
        ID3D11VideoDevice_Release(renderer->video_device);
        renderer->video_context = NULL;
        renderer->video_device = NULL;
    }
}

static mirrly_result
ensure_device(struct mirrly_d3d11_renderer* renderer) {
    if (renderer->device && renderer->context && renderer->factory) {
        return MIRRLY_RESULT_OK;
    }

    D3D_FEATURE_LEVEL levels[] = {
        D3D_FEATURE_LEVEL_11_1,
        D3D_FEATURE_LEVEL_11_0,
        D3D_FEATURE_LEVEL_10_1,
        D3D_FEATURE_LEVEL_10_0,
    };
    D3D_FEATURE_LEVEL selected_level = D3D_FEATURE_LEVEL_10_0;

    static const D3D_DRIVER_TYPE drivers[] = {
        D3D_DRIVER_TYPE_HARDWARE,
        D3D_DRIVER_TYPE_HARDWARE,
        D3D_DRIVER_TYPE_WARP,
        D3D_DRIVER_TYPE_WARP,
    };
    static const UINT flag_candidates[] = {
        D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT,
        D3D11_CREATE_DEVICE_BGRA_SUPPORT,
        D3D11_CREATE_DEVICE_BGRA_SUPPORT | D3D11_CREATE_DEVICE_VIDEO_SUPPORT,
        D3D11_CREATE_DEVICE_BGRA_SUPPORT,
    };

    HRESULT hr = E_FAIL;
    for (size_t i = 0; i < ARRAYSIZE(drivers); ++i) {
        hr = D3D11CreateDevice(NULL,
                               drivers[i],
                               NULL,
                               flag_candidates[i],
                               levels,
                               ARRAYSIZE(levels),
                               D3D11_SDK_VERSION,
                               &renderer->device,
                               &selected_level,
                               &renderer->context);
        if (SUCCEEDED(hr)) {
            break;
        }
    }

    if (FAILED(hr)) {
        return result_from_hr(renderer, hr, "D3D11CreateDevice");
    }

    IDXGIDevice1* dxgi_device1 = NULL;
    hr = ID3D11Device_QueryInterface(renderer->device,
                                     &IID_IDXGIDevice1,
                                     (void**) &dxgi_device1);
    if (SUCCEEDED(hr) && dxgi_device1) {
        IDXGIDevice1_SetMaximumFrameLatency(dxgi_device1, 1);
        IDXGIDevice1_Release(dxgi_device1);
    }

    IDXGIDevice* dxgi_device = NULL;
    IDXGIAdapter* adapter = NULL;
    hr = ID3D11Device_QueryInterface(renderer->device,
                                     &IID_IDXGIDevice,
                                     (void**) &dxgi_device);
    if (FAILED(hr)) {
        return result_from_hr(renderer, hr, "ID3D11Device::QueryInterface(IDXGIDevice)");
    }

    hr = IDXGIDevice_GetAdapter(dxgi_device, &adapter);
    IDXGIDevice_Release(dxgi_device);
    if (FAILED(hr)) {
        return result_from_hr(renderer, hr, "IDXGIDevice::GetAdapter");
    }

    hr = IDXGIAdapter_GetParent(adapter,
                                &IID_IDXGIFactory2,
                                (void**) &renderer->factory);
    IDXGIAdapter_Release(adapter);
    if (FAILED(hr)) {
        return result_from_hr(renderer, hr, "IDXGIAdapter::GetParent(IDXGIFactory2)");
    }

    IDXGIFactory5* factory5 = NULL;
    if (SUCCEEDED(IDXGIFactory2_QueryInterface(renderer->factory,
                                             &MIRRLY_IID_IDXGIFactory5,
                                             (void**) &factory5)) && factory5) {
        BOOL allow_tearing = FALSE;
        if (SUCCEEDED(IDXGIFactory5_CheckFeatureSupport(
                factory5,
                DXGI_FEATURE_PRESENT_ALLOW_TEARING,
                &allow_tearing,
                sizeof(allow_tearing)))) {
            renderer->tearing_supported = allow_tearing ? true : false;
        }
        IDXGIFactory5_Release(factory5);
    }

    probe_video_processor_locked(renderer);

    emit_event(renderer, "d3d11-device-created");
    return MIRRLY_RESULT_OK;
}

static mirrly_result
present_clear_locked(struct mirrly_d3d11_renderer* renderer) {
    if (!renderer->swap_chain || !renderer->device || !renderer->context) {
        return MIRRLY_RESULT_NOT_READY;
    }

    ID3D11Texture2D* back_buffer = NULL;
    ID3D11RenderTargetView* rtv = NULL;
    HRESULT hr = IDXGISwapChain1_GetBuffer(renderer->swap_chain,
                                           0,
                                           &IID_ID3D11Texture2D,
                                           (void**) &back_buffer);
    if (FAILED(hr)) {
        return result_from_hr(renderer, hr, "IDXGISwapChain::GetBuffer");
    }

    hr = ID3D11Device_CreateRenderTargetView(renderer->device,
                                             (ID3D11Resource*) back_buffer,
                                             NULL,
                                             &rtv);
    ID3D11Texture2D_Release(back_buffer);
    if (FAILED(hr)) {
        return result_from_hr(renderer, hr, "ID3D11Device::CreateRenderTargetView");
    }

    const FLOAT color[4] = { 0.015f, 0.017f, 0.018f, 1.0f };
    ID3D11DeviceContext_ClearRenderTargetView(renderer->context, rtv, color);
    ID3D11RenderTargetView_Release(rtv);

    /* Never block UI thread waiting on VSync during attach/resize clear. */
    hr = IDXGISwapChain1_Present(renderer->swap_chain, 0, 0);
    if (FAILED(hr)) {
        return result_from_hr(renderer, hr, "IDXGISwapChain::Present");
    }

    return MIRRLY_RESULT_OK;
}

static void
fill_swap_chain_desc(DXGI_SWAP_CHAIN_DESC1* desc,
                     int32_t width,
                     int32_t height,
                     DXGI_SWAP_EFFECT swap_effect,
                     UINT flags) {
    memset(desc, 0, sizeof(*desc));
    desc->Width = (UINT) width;
    desc->Height = (UINT) height;
    desc->Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    desc->Stereo = FALSE;
    desc->SampleDesc.Count = 1;
    desc->SampleDesc.Quality = 0;
    desc->BufferUsage = DXGI_USAGE_RENDER_TARGET_OUTPUT;
    desc->BufferCount = 2;
    desc->Scaling = DXGI_SCALING_STRETCH;
    desc->SwapEffect = swap_effect;
    desc->AlphaMode = DXGI_ALPHA_MODE_IGNORE;
    desc->Flags = flags;
}

static mirrly_result
finalize_swap_chain_locked(struct mirrly_d3d11_renderer* renderer,
                           int32_t width,
                           int32_t height,
                           float rasterization_scale,
                           mirrly_surface_kind surface_kind,
                           UINT accepted_flags,
                           const char* event_name) {
    renderer->width = width;
    renderer->height = height;
    renderer->rasterization_scale = rasterization_scale;
    renderer->surface_kind = surface_kind;
    renderer->swap_chain_flags = accepted_flags;
    ++renderer->surface_generation;

    mirrly_result clear_result = present_clear_locked(renderer);
    if (clear_result != MIRRLY_RESULT_OK) {
        return clear_result;
    }

    emit_event(renderer, event_name);
    return MIRRLY_RESULT_OK;
}

static mirrly_result
create_panel_swap_chain_locked(struct mirrly_d3d11_renderer* renderer,
                               ISwapChainPanelNative* panel,
                               int32_t width,
                               int32_t height,
                               float rasterization_scale) {
    release_swap_chain_resources(renderer);

    static const DXGI_SWAP_EFFECT effects[] = {
        DXGI_SWAP_EFFECT_FLIP_DISCARD,
        DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
    };

    HRESULT hr = E_FAIL;
    for (size_t i = 0; i < ARRAYSIZE(effects); ++i) {
        DXGI_SWAP_CHAIN_DESC1 desc;
        /* Composition swap chains must not use DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING. */
        fill_swap_chain_desc(&desc, width, height, effects[i], 0);
        hr = IDXGIFactory2_CreateSwapChainForComposition(
            renderer->factory,
            (IUnknown*) renderer->device,
            &desc,
            NULL,
            &renderer->swap_chain);
        if (SUCCEEDED(hr)) {
            break;
        }
    }

    if (FAILED(hr)) {
        return result_from_hr(renderer, hr,
                              "IDXGIFactory2::CreateSwapChainForComposition");
    }

    hr = panel->lpVtbl->SetSwapChain(panel, (IDXGISwapChain*) renderer->swap_chain);
    if (FAILED(hr)) {
        return result_from_hr(renderer, hr, "ISwapChainPanelNative::SetSwapChain");
    }

    panel->lpVtbl->AddRef(panel);
    renderer->panel = panel;

    return finalize_swap_chain_locked(renderer,
                                      width,
                                      height,
                                      rasterization_scale,
                                      MIRRLY_SURFACE_SWAP_CHAIN,
                                      0,
                                      "d3d11-swapchain-attached");
}

static mirrly_result
create_hwnd_swap_chain_locked(struct mirrly_d3d11_renderer* renderer,
                              HWND hwnd,
                              int32_t width,
                              int32_t height,
                              float rasterization_scale) {
    release_swap_chain_resources(renderer);

    struct swap_candidate {
        DXGI_SWAP_EFFECT effect;
        UINT flags;
    } candidates[3];
    size_t candidate_count = 0;

    if (renderer->low_latency && renderer->tearing_supported) {
        candidates[candidate_count++] = (struct swap_candidate) {
            DXGI_SWAP_EFFECT_FLIP_DISCARD,
            DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING,
        };
    }
    candidates[candidate_count++] = (struct swap_candidate) {
        DXGI_SWAP_EFFECT_FLIP_DISCARD,
        0,
    };
    candidates[candidate_count++] = (struct swap_candidate) {
        DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL,
        0,
    };

    HRESULT hr = E_FAIL;
    UINT accepted_flags = 0;
    for (size_t i = 0; i < candidate_count; ++i) {
        DXGI_SWAP_CHAIN_DESC1 desc;
        fill_swap_chain_desc(&desc, width, height, candidates[i].effect, candidates[i].flags);
        hr = IDXGIFactory2_CreateSwapChainForHwnd(
            renderer->factory,
            (IUnknown*) renderer->device,
            hwnd,
            &desc,
            NULL,
            NULL,
            &renderer->swap_chain);
        if (SUCCEEDED(hr)) {
            accepted_flags = candidates[i].flags;
            break;
        }
    }

    if (FAILED(hr)) {
        return result_from_hr(renderer, hr,
                              "IDXGIFactory2::CreateSwapChainForHwnd");
    }

    return finalize_swap_chain_locked(renderer,
                                      width,
                                      height,
                                      rasterization_scale,
                                      MIRRLY_SURFACE_HWND,
                                      accepted_flags,
                                      "d3d11-hwnd-swapchain-attached");
}

static bool
ensure_cpu_buffer(uint8_t** buffer, size_t* capacity, size_t needed) {
    if (*capacity >= needed) {
        return true;
    }

    uint8_t* replacement = realloc(*buffer, needed);
    if (!replacement) {
        return false;
    }

    *buffer = replacement;
    *capacity = needed;
    return true;
}

static bool
is_vp_supported_yuv_format(enum AVPixelFormat fmt) {
    return fmt == AV_PIX_FMT_NV12
        || fmt == AV_PIX_FMT_YUV420P
        || fmt == AV_PIX_FMT_YUVJ420P;
}

static bool
pack_frame_to_nv12(const AVFrame* frame,
                   uint8_t** buffer,
                   size_t* capacity,
                   int32_t* out_w,
                   int32_t* out_h,
                   bool* out_full_range,
                   bool* out_bt709) {
    int32_t nv12_w = frame->width & ~1;
    int32_t nv12_h = frame->height & ~1;
    if (nv12_w < 2 || nv12_h < 2 || frame->linesize[0] <= 0 || frame->linesize[1] <= 0
            || !frame->data[0] || !frame->data[1]) {
        return false;
    }

    enum AVPixelFormat fmt = (enum AVPixelFormat) frame->format;
    if (fmt == AV_PIX_FMT_NV12) {
        if (frame->linesize[0] < nv12_w || frame->linesize[1] < nv12_w) {
            return false;
        }
    } else if (fmt == AV_PIX_FMT_YUV420P || fmt == AV_PIX_FMT_YUVJ420P) {
        if (frame->linesize[2] <= 0 || !frame->data[2]
                || frame->linesize[0] < nv12_w
                || frame->linesize[1] < nv12_w / 2
                || frame->linesize[2] < nv12_w / 2) {
            return false;
        }
    } else {
        return false;
    }

    size_t y_bytes = (size_t) nv12_w * (size_t) nv12_h;
    size_t uv_bytes = (size_t) nv12_w * (size_t) (nv12_h / 2);
    size_t needed = y_bytes + uv_bytes;
    if (!ensure_cpu_buffer(buffer, capacity, needed)) {
        return false;
    }

    uint8_t* dst_y = *buffer;
    uint8_t* dst_uv = dst_y + y_bytes;

    for (int32_t y = 0; y < nv12_h; ++y) {
        memcpy(dst_y + (size_t) y * (size_t) nv12_w,
               frame->data[0] + (size_t) y * (size_t) frame->linesize[0],
               (size_t) nv12_w);
    }

    int32_t chroma_h = nv12_h / 2;
    if (fmt == AV_PIX_FMT_NV12) {
        for (int32_t y = 0; y < chroma_h; ++y) {
            memcpy(dst_uv + (size_t) y * (size_t) nv12_w,
                   frame->data[1] + (size_t) y * (size_t) frame->linesize[1],
                   (size_t) nv12_w);
        }
    } else {
        int32_t chroma_w = nv12_w / 2;
        for (int32_t y = 0; y < chroma_h; ++y) {
            const uint8_t* u = frame->data[1] + (size_t) y * (size_t) frame->linesize[1];
            const uint8_t* v = frame->data[2] + (size_t) y * (size_t) frame->linesize[2];
            uint8_t* uv = dst_uv + (size_t) y * (size_t) nv12_w;
            for (int32_t x = 0; x < chroma_w; ++x) {
                uv[(size_t) x * 2] = u[x];
                uv[(size_t) x * 2 + 1] = v[x];
            }
        }
    }

    *out_w = nv12_w;
    *out_h = nv12_h;
    *out_full_range = (fmt == AV_PIX_FMT_YUVJ420P)
        || (frame->color_range == AVCOL_RANGE_JPEG);
    *out_bt709 = (frame->colorspace == AVCOL_SPC_BT709);
    return true;
}

static bool
convert_frame_to_bgra(struct mirrly_d3d11_renderer* renderer,
                      const AVFrame* frame,
                      int32_t dst_width,
                      int32_t dst_height,
                      int32_t* out_pitch) {
    if (dst_width <= 0 || dst_height <= 0) {
        return false;
    }

    int32_t dst_pitch = dst_width * 4;
    size_t needed = (size_t) dst_pitch * (size_t) dst_height;
    if (needed == 0 || !ensure_cpu_buffer(&renderer->cpu_bgra_buffer, &renderer->cpu_bgra_capacity, needed)) {
        return false;
    }

    enum AVPixelFormat source_format = (enum AVPixelFormat) frame->format;
    renderer->sws = sws_getCachedContext(renderer->sws,
                                         frame->width,
                                         frame->height,
                                         source_format,
                                         dst_width,
                                         dst_height,
                                         AV_PIX_FMT_BGRA,
                                         SWS_FAST_BILINEAR,
                                         NULL,
                                         NULL,
                                         NULL);
    if (!renderer->sws) {
        emit_log(renderer, MIRRLY_LOG_ERROR,
                 "libswscale failed to create BGRA conversion context.");
        return false;
    }

    uint8_t* dst_data[4] = { renderer->cpu_bgra_buffer, NULL, NULL, NULL };
    int dst_linesize[4] = { dst_pitch, 0, 0, 0 };
    int scaled = sws_scale(renderer->sws,
                           (const uint8_t* const*) frame->data,
                           frame->linesize,
                           0,
                           frame->height,
                           dst_data,
                           dst_linesize);
    if (scaled != dst_height) {
        emit_log(renderer, MIRRLY_LOG_WARN,
                 "libswscale produced a partial video frame.");
        return false;
    }

    *out_pitch = dst_pitch;
    return true;
}

static bool
ensure_video_processor_locked(struct mirrly_d3d11_renderer* renderer,
                              int32_t input_w,
                              int32_t input_h,
                              int32_t output_w,
                              int32_t output_h) {
    if (!renderer->video_processor_available || !renderer->video_device || !renderer->video_context) {
        return false;
    }

    if (renderer->vp_enum && renderer->vp
            && renderer->vp_input_tex && renderer->vp_staging_tex && renderer->vp_input_view
            && renderer->vp_input_w == input_w && renderer->vp_input_h == input_h
            && renderer->vp_output_w == output_w && renderer->vp_output_h == output_h) {
        return true;
    }

    release_vp_resources_locked(renderer);

    D3D11_VIDEO_PROCESSOR_CONTENT_DESC desc;
    memset(&desc, 0, sizeof(desc));
    desc.InputFrameFormat = D3D11_VIDEO_FRAME_FORMAT_PROGRESSIVE;
    desc.InputFrameRate.Numerator = 60;
    desc.InputFrameRate.Denominator = 1;
    desc.InputWidth = (UINT) input_w;
    desc.InputHeight = (UINT) input_h;
    desc.OutputFrameRate.Numerator = 60;
    desc.OutputFrameRate.Denominator = 1;
    desc.OutputWidth = (UINT) output_w;
    desc.OutputHeight = (UINT) output_h;
    desc.Usage = D3D11_VIDEO_USAGE_PLAYBACK_NORMAL;

    HRESULT hr = ID3D11VideoDevice_CreateVideoProcessorEnumerator(
        renderer->video_device, &desc, &renderer->vp_enum);
    if (FAILED(hr) || !renderer->vp_enum) {
        release_vp_resources_locked(renderer);
        return false;
    }

    hr = ID3D11VideoDevice_CreateVideoProcessor(
        renderer->video_device, renderer->vp_enum, 0, &renderer->vp);
    if (FAILED(hr) || !renderer->vp) {
        release_vp_resources_locked(renderer);
        return false;
    }

    D3D11_TEXTURE2D_DESC in_desc;
    memset(&in_desc, 0, sizeof(in_desc));
    in_desc.Width = (UINT) input_w;
    in_desc.Height = (UINT) input_h;
    in_desc.MipLevels = 1;
    in_desc.ArraySize = 1;
    in_desc.Format = DXGI_FORMAT_NV12;
    in_desc.SampleDesc.Count = 1;
    in_desc.Usage = D3D11_USAGE_DEFAULT;
    in_desc.BindFlags = 0;

    hr = ID3D11Device_CreateTexture2D(renderer->device, &in_desc, NULL, &renderer->vp_input_tex);
    if (FAILED(hr) || !renderer->vp_input_tex) {
        release_vp_resources_locked(renderer);
        return false;
    }

    D3D11_TEXTURE2D_DESC stage_desc = in_desc;
    stage_desc.Usage = D3D11_USAGE_STAGING;
    stage_desc.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;

    hr = ID3D11Device_CreateTexture2D(renderer->device, &stage_desc, NULL, &renderer->vp_staging_tex);
    if (FAILED(hr) || !renderer->vp_staging_tex) {
        release_vp_resources_locked(renderer);
        return false;
    }

    D3D11_VIDEO_PROCESSOR_INPUT_VIEW_DESC iv_desc;
    memset(&iv_desc, 0, sizeof(iv_desc));
    iv_desc.FourCC = 0;
    iv_desc.ViewDimension = D3D11_VPIV_DIMENSION_TEXTURE2D;
    iv_desc.Texture2D.MipSlice = 0;
    iv_desc.Texture2D.ArraySlice = 0;

    hr = ID3D11VideoDevice_CreateVideoProcessorInputView(
        renderer->video_device,
        (ID3D11Resource*) renderer->vp_input_tex,
        renderer->vp_enum,
        &iv_desc,
        &renderer->vp_input_view);
    if (FAILED(hr) || !renderer->vp_input_view) {
        release_vp_resources_locked(renderer);
        return false;
    }

    renderer->vp_input_w = input_w;
    renderer->vp_input_h = input_h;
    renderer->vp_output_w = output_w;
    renderer->vp_output_h = output_h;
    return true;
}

static bool
render_nv12_with_vp_locked(struct mirrly_d3d11_renderer* renderer,
                           const uint8_t* nv12_data,
                           int32_t nv12_w,
                           int32_t nv12_h,
                           bool is_full_range,
                           bool is_bt709) {
    if (!renderer->swap_chain || renderer->width <= 0 || renderer->height <= 0) {
        return false;
    }

    if (!ensure_video_processor_locked(renderer, nv12_w, nv12_h, renderer->width, renderer->height)) {
        return false;
    }

    D3D11_MAPPED_SUBRESOURCE mapped;
    HRESULT hr = ID3D11DeviceContext_Map(
        renderer->context,
        (ID3D11Resource*) renderer->vp_staging_tex,
        0,
        D3D11_MAP_WRITE,
        0,
        &mapped);
    if (FAILED(hr) || !mapped.pData) {
        release_vp_resources_locked(renderer);
        return false;
    }

    uint8_t* dst = (uint8_t*) mapped.pData;
    const uint8_t* src_y = nv12_data;
    const uint8_t* src_uv = nv12_data + ((size_t) nv12_w * (size_t) nv12_h);

    for (int32_t y = 0; y < nv12_h; ++y) {
        memcpy(dst + (size_t) y * mapped.RowPitch,
               src_y + (size_t) y * (size_t) nv12_w,
               (size_t) nv12_w);
    }

    uint8_t* dst_uv_base = dst + (size_t) nv12_h * mapped.RowPitch;
    int32_t chroma_h = nv12_h / 2;
    for (int32_t y = 0; y < chroma_h; ++y) {
        memcpy(dst_uv_base + (size_t) y * mapped.RowPitch,
               src_uv + (size_t) y * (size_t) nv12_w,
               (size_t) nv12_w);
    }

    ID3D11DeviceContext_Unmap(renderer->context, (ID3D11Resource*) renderer->vp_staging_tex, 0);
    ID3D11DeviceContext_CopyResource(
        renderer->context,
        (ID3D11Resource*) renderer->vp_input_tex,
        (ID3D11Resource*) renderer->vp_staging_tex);

    ID3D11Texture2D* back_buffer = NULL;
    hr = IDXGISwapChain1_GetBuffer(renderer->swap_chain,
                                   0,
                                   &IID_ID3D11Texture2D,
                                   (void**) &back_buffer);
    if (FAILED(hr) || !back_buffer) {
        return false;
    }

    D3D11_VIDEO_PROCESSOR_OUTPUT_VIEW_DESC ov_desc;
    memset(&ov_desc, 0, sizeof(ov_desc));
    ov_desc.ViewDimension = D3D11_VPOV_DIMENSION_TEXTURE2D;
    ov_desc.Texture2D.MipSlice = 0;

    ID3D11VideoProcessorOutputView* output_view = NULL;
    hr = ID3D11VideoDevice_CreateVideoProcessorOutputView(
        renderer->video_device,
        (ID3D11Resource*) back_buffer,
        renderer->vp_enum,
        &ov_desc,
        &output_view);
    ID3D11Texture2D_Release(back_buffer);
    if (FAILED(hr) || !output_view) {
        release_vp_resources_locked(renderer);
        return false;
    }

    RECT src_rect = { 0, 0, nv12_w, nv12_h };
    RECT dst_rect = { 0, 0, renderer->width, renderer->height };
    D3D11_VIDEO_PROCESSOR_COLOR_SPACE color_space;
    memset(&color_space, 0, sizeof(color_space));
    color_space.Usage = 0;
    color_space.RGB_Range = 0;
    color_space.YCbCr_Matrix = is_bt709 ? 1u : 0u;
    color_space.YCbCr_xvYCC = 0;
    color_space.Nominal_Range = is_full_range
        ? D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_0_255
        : D3D11_VIDEO_PROCESSOR_NOMINAL_RANGE_16_235;

    ID3D11VideoContext_VideoProcessorSetStreamColorSpace(
        renderer->video_context, renderer->vp, 0, &color_space);
    ID3D11VideoContext_VideoProcessorSetStreamSourceRect(
        renderer->video_context, renderer->vp, 0, TRUE, &src_rect);
    ID3D11VideoContext_VideoProcessorSetStreamDestRect(
        renderer->video_context, renderer->vp, 0, TRUE, &dst_rect);
    ID3D11VideoContext_VideoProcessorSetOutputTargetRect(
        renderer->video_context, renderer->vp, TRUE, &dst_rect);

    D3D11_VIDEO_PROCESSOR_STREAM stream;
    memset(&stream, 0, sizeof(stream));
    stream.Enable = TRUE;
    stream.pInputSurface = renderer->vp_input_view;

    hr = ID3D11VideoContext_VideoProcessorBlt(
        renderer->video_context,
        renderer->vp,
        output_view,
        0,
        1,
        &stream);
    ID3D11VideoProcessorOutputView_Release(output_view);
    if (FAILED(hr)) {
        release_vp_resources_locked(renderer);
        return false;
    }

    return true;
}

static bool
ensure_bgra_staging_locked(struct mirrly_d3d11_renderer* renderer,
                           int32_t width,
                           int32_t height) {
    if (renderer->bgra_staging_tex
            && renderer->bgra_staging_w == width
            && renderer->bgra_staging_h == height) {
        return true;
    }

    release_bgra_staging_locked(renderer);

    D3D11_TEXTURE2D_DESC desc;
    memset(&desc, 0, sizeof(desc));
    desc.Width = (UINT) width;
    desc.Height = (UINT) height;
    desc.MipLevels = 1;
    desc.ArraySize = 1;
    desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    desc.SampleDesc.Count = 1;
    desc.Usage = D3D11_USAGE_STAGING;
    desc.CPUAccessFlags = D3D11_CPU_ACCESS_WRITE;

    HRESULT hr = ID3D11Device_CreateTexture2D(
        renderer->device, &desc, NULL, &renderer->bgra_staging_tex);
    if (FAILED(hr) || !renderer->bgra_staging_tex) {
        renderer->bgra_staging_tex = NULL;
        return false;
    }

    renderer->bgra_staging_w = width;
    renderer->bgra_staging_h = height;
    return true;
}

static mirrly_result
upload_bgra_locked(struct mirrly_d3d11_renderer* renderer,
                   const uint8_t* bgra_data,
                   int32_t width,
                   int32_t height,
                   int32_t src_pitch) {
    ID3D11Texture2D* back_buffer = NULL;
    HRESULT hr = IDXGISwapChain1_GetBuffer(renderer->swap_chain,
                                           0,
                                           &IID_ID3D11Texture2D,
                                           (void**) &back_buffer);
    if (FAILED(hr) || !back_buffer) {
        return result_from_hr(renderer, hr, "IDXGISwapChain::GetBuffer");
    }

    bool copied_via_staging = false;
    if (ensure_bgra_staging_locked(renderer, width, height)) {
        D3D11_MAPPED_SUBRESOURCE mapped;
        hr = ID3D11DeviceContext_Map(renderer->context,
                                     (ID3D11Resource*) renderer->bgra_staging_tex,
                                     0,
                                     D3D11_MAP_WRITE,
                                     0,
                                     &mapped);
        if (SUCCEEDED(hr) && mapped.pData) {
            uint8_t* dst = (uint8_t*) mapped.pData;
            for (int32_t y = 0; y < height; ++y) {
                memcpy(dst + (size_t) y * mapped.RowPitch,
                       bgra_data + (size_t) y * (size_t) src_pitch,
                       (size_t) src_pitch);
            }
            ID3D11DeviceContext_Unmap(renderer->context,
                                      (ID3D11Resource*) renderer->bgra_staging_tex,
                                      0);
            ID3D11DeviceContext_CopyResource(renderer->context,
                                             (ID3D11Resource*) back_buffer,
                                             (ID3D11Resource*) renderer->bgra_staging_tex);
            copied_via_staging = true;
        }
    }

    if (!copied_via_staging) {
        ID3D11DeviceContext_UpdateSubresource(renderer->context,
                                              (ID3D11Resource*) back_buffer,
                                              0,
                                              NULL,
                                              bgra_data,
                                              (UINT) src_pitch,
                                              0);
    }

    ID3D11Texture2D_Release(back_buffer);
    return MIRRLY_RESULT_OK;
}

static DWORD WINAPI
render_thread_main(LPVOID param) {
    struct mirrly_d3d11_renderer* renderer = (struct mirrly_d3d11_renderer*) param;
    AVFrame* local_frame = av_frame_alloc();
    if (!local_frame) {
        emit_log(renderer, MIRRLY_LOG_ERROR,
                 "D3D11 render thread failed to allocate scratch AVFrame.");
        return 1;
    }

    for (;;) {
        EnterCriticalSection(&renderer->mailbox_lock);
        while (!renderer->shutdown && (!renderer->has_pending_frame || !renderer->surface_active)) {
            SleepConditionVariableCS(&renderer->mailbox_cv, &renderer->mailbox_lock, INFINITE);
        }

        if (renderer->shutdown) {
            LeaveCriticalSection(&renderer->mailbox_lock);
            break;
        }

        av_frame_unref(local_frame);
        av_frame_move_ref(local_frame, renderer->pending_frame);
        LARGE_INTEGER enqueue_qpc = renderer->pending_enqueue_qpc;
        renderer->has_pending_frame = false;
        LeaveCriticalSection(&renderer->mailbox_lock);

        EnterCriticalSection(&renderer->d3d_lock);
        bool has_surface = renderer->swap_chain && renderer->width > 0 && renderer->height > 0;
        int32_t target_w = renderer->width;
        int32_t target_h = renderer->height;
        uint64_t frame_gen = renderer->surface_generation;
        bool can_use_vp = renderer->video_processor_available;
        LeaveCriticalSection(&renderer->d3d_lock);

        if (!has_surface) {
            av_frame_unref(local_frame);
            continue;
        }

        bool use_vp_frame = false;
        int32_t nv12_w = 0;
        int32_t nv12_h = 0;
        bool is_full_range = false;
        bool is_bt709 = false;
        int32_t bgra_pitch = 0;
        bool cpu_prepared = false;

        if (can_use_vp && is_vp_supported_yuv_format((enum AVPixelFormat) local_frame->format)) {
            if (pack_frame_to_nv12(local_frame,
                                   &renderer->cpu_nv12_buffer,
                                   &renderer->cpu_nv12_capacity,
                                   &nv12_w,
                                   &nv12_h,
                                   &is_full_range,
                                   &is_bt709)) {
                use_vp_frame = true;
                cpu_prepared = true;
            }
        }

        if (!cpu_prepared) {
            cpu_prepared = convert_frame_to_bgra(
                renderer, local_frame, target_w, target_h, &bgra_pitch);
        }

        if (!cpu_prepared) {
            av_frame_unref(local_frame);
            continue;
        }

        bool need_bgra_inline_fallback = false;

        EnterCriticalSection(&renderer->mailbox_lock);
        bool has_newer_pending = renderer->has_pending_frame;
        LeaveCriticalSection(&renderer->mailbox_lock);

        EnterCriticalSection(&renderer->d3d_lock);
        bool presented = false;
        HRESULT present_hr = S_OK;

        if (renderer->swap_chain && renderer->width > 0 && renderer->height > 0) {
            if (use_vp_frame) {
                if (render_nv12_with_vp_locked(renderer,
                                               renderer->cpu_nv12_buffer,
                                               nv12_w,
                                               nv12_h,
                                               is_full_range,
                                               is_bt709)) {
                    presented = true;
                } else {
                    renderer->video_processor_available = false;
                    if (!renderer->video_processor_fallback_logged) {
                        renderer->video_processor_fallback_logged = true;
                        emit_log(renderer, MIRRLY_LOG_WARN,
                                 "D3D11 VideoProcessor failed at runtime; switching to BGRA staging path.");
                    }
                    target_w = renderer->width;
                    target_h = renderer->height;
                    frame_gen = renderer->surface_generation;
                    need_bgra_inline_fallback = true;
                }
            } else if (renderer->surface_generation == frame_gen
                       && renderer->width == target_w
                       && renderer->height == target_h) {
                if (upload_bgra_locked(renderer,
                                       renderer->cpu_bgra_buffer,
                                       target_w,
                                       target_h,
                                       bgra_pitch) == MIRRLY_RESULT_OK) {
                    presented = true;
                }
            }

            if (presented) {
                UINT sync_interval = (renderer->low_latency || has_newer_pending) ? 0u : 1u;
                UINT present_flags =
                    (sync_interval == 0u
                     && (renderer->swap_chain_flags & DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING) != 0)
                    ? DXGI_PRESENT_ALLOW_TEARING
                    : 0u;
                present_hr = IDXGISwapChain1_Present(
                    renderer->swap_chain, sync_interval, present_flags);
            }
        }
        LeaveCriticalSection(&renderer->d3d_lock);

        if (need_bgra_inline_fallback
                && convert_frame_to_bgra(renderer, local_frame, target_w, target_h, &bgra_pitch)) {
            EnterCriticalSection(&renderer->d3d_lock);
            if (renderer->swap_chain
                    && renderer->surface_generation == frame_gen
                    && renderer->width == target_w
                    && renderer->height == target_h
                    && upload_bgra_locked(renderer,
                                          renderer->cpu_bgra_buffer,
                                          target_w,
                                          target_h,
                                          bgra_pitch) == MIRRLY_RESULT_OK) {
                presented = true;
                UINT sync_interval = (renderer->low_latency || has_newer_pending) ? 0u : 1u;
                UINT present_flags =
                    (sync_interval == 0u
                     && (renderer->swap_chain_flags & DXGI_SWAP_CHAIN_FLAG_ALLOW_TEARING) != 0)
                    ? DXGI_PRESENT_ALLOW_TEARING
                    : 0u;
                present_hr = IDXGISwapChain1_Present(
                    renderer->swap_chain, sync_interval, present_flags);
            }
            LeaveCriticalSection(&renderer->d3d_lock);
        }

        if (presented && SUCCEEDED(present_hr)) {
            LARGE_INTEGER now_qpc;
            QueryPerformanceCounter(&now_qpc);
            uint64_t elapsed_ms = 0;
            if (renderer->qpc_freq.QuadPart > 0 && now_qpc.QuadPart >= enqueue_qpc.QuadPart) {
                elapsed_ms = (uint64_t) (((now_qpc.QuadPart - enqueue_qpc.QuadPart) * 1000LL)
                    / renderer->qpc_freq.QuadPart);
            }

            EnterCriticalSection(&renderer->mailbox_lock);
            ++renderer->frames_rendered;
            renderer->latency_sum_ms += elapsed_ms;
            ++renderer->latency_samples;
            LeaveCriticalSection(&renderer->mailbox_lock);
        } else if (presented && FAILED(present_hr)) {
            result_from_hr(renderer, present_hr, "IDXGISwapChain::Present");
        }

        av_frame_unref(local_frame);
    }

    av_frame_free(&local_frame);
    return 0;
}

mirrly_result
mirrly_d3d11_renderer_create(const mirrly_callbacks* callbacks,
                             bool low_latency,
                             struct mirrly_d3d11_renderer** out_renderer) {
    if (!out_renderer) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    struct mirrly_d3d11_renderer* renderer = calloc(1, sizeof(*renderer));
    if (!renderer) {
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    if (callbacks) {
        renderer->callbacks = *callbacks;
    }

    renderer->low_latency = low_latency;
    QueryPerformanceFrequency(&renderer->qpc_freq);

    renderer->pending_frame = av_frame_alloc();
    if (!renderer->pending_frame) {
        free(renderer);
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    InitializeCriticalSection(&renderer->mailbox_lock);
    renderer->mailbox_lock_initialized = true;
    InitializeConditionVariable(&renderer->mailbox_cv);

    InitializeCriticalSection(&renderer->d3d_lock);
    renderer->d3d_lock_initialized = true;

    renderer->render_thread = CreateThread(NULL, 0, render_thread_main, renderer, 0, NULL);
    if (!renderer->render_thread) {
        av_frame_free(&renderer->pending_frame);
        DeleteCriticalSection(&renderer->d3d_lock);
        DeleteCriticalSection(&renderer->mailbox_lock);
        free(renderer);
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    *out_renderer = renderer;
    return MIRRLY_RESULT_OK;
}

void
mirrly_d3d11_renderer_destroy(struct mirrly_d3d11_renderer* renderer) {
    if (!renderer) {
        return;
    }

    if (renderer->mailbox_lock_initialized) {
        EnterCriticalSection(&renderer->mailbox_lock);
        renderer->shutdown = true;
        renderer->surface_active = false;
        if (renderer->has_pending_frame && renderer->pending_frame) {
            av_frame_unref(renderer->pending_frame);
            renderer->has_pending_frame = false;
        }
        WakeConditionVariable(&renderer->mailbox_cv);
        LeaveCriticalSection(&renderer->mailbox_lock);
    }

    if (renderer->render_thread) {
        WaitForSingleObject(renderer->render_thread, INFINITE);
        CloseHandle(renderer->render_thread);
        renderer->render_thread = NULL;
    }

    if (renderer->d3d_lock_initialized) {
        EnterCriticalSection(&renderer->d3d_lock);
        release_device_resources(renderer);
        LeaveCriticalSection(&renderer->d3d_lock);
        DeleteCriticalSection(&renderer->d3d_lock);
        renderer->d3d_lock_initialized = false;
    }

    if (renderer->sws) {
        sws_freeContext(renderer->sws);
        renderer->sws = NULL;
    }

    free(renderer->cpu_nv12_buffer);
    renderer->cpu_nv12_buffer = NULL;
    renderer->cpu_nv12_capacity = 0;

    free(renderer->cpu_bgra_buffer);
    renderer->cpu_bgra_buffer = NULL;
    renderer->cpu_bgra_capacity = 0;

    if (renderer->pending_frame) {
        av_frame_free(&renderer->pending_frame);
    }

    if (renderer->mailbox_lock_initialized) {
        DeleteCriticalSection(&renderer->mailbox_lock);
        renderer->mailbox_lock_initialized = false;
    }

    free(renderer);
}

mirrly_result
mirrly_d3d11_renderer_set_surface(struct mirrly_d3d11_renderer* renderer,
                                  const mirrly_surface_desc* surface) {
    if (!renderer || !surface) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    if (surface->kind == MIRRLY_SURFACE_NONE) {
        EnterCriticalSection(&renderer->mailbox_lock);
        renderer->surface_active = false;
        if (renderer->has_pending_frame && renderer->pending_frame) {
            av_frame_unref(renderer->pending_frame);
            renderer->has_pending_frame = false;
        }
        LeaveCriticalSection(&renderer->mailbox_lock);

        EnterCriticalSection(&renderer->d3d_lock);
        release_swap_chain_resources(renderer);
        renderer->width = 0;
        renderer->height = 0;
        ++renderer->surface_generation;
        LeaveCriticalSection(&renderer->d3d_lock);

        emit_event(renderer, "d3d11-swapchain-cleared");
        return MIRRLY_RESULT_OK;
    }

    if ((surface->kind != MIRRLY_SURFACE_SWAP_CHAIN
                && surface->kind != MIRRLY_SURFACE_HWND) ||
            !surface->native_target ||
            surface->width <= 0 ||
            surface->height <= 0 ||
            surface->rasterization_scale <= 0) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    EnterCriticalSection(&renderer->d3d_lock);

    mirrly_result result = ensure_device(renderer);
    if (result != MIRRLY_RESULT_OK) {
        LeaveCriticalSection(&renderer->d3d_lock);
        return result;
    }

    if (surface->kind == MIRRLY_SURFACE_HWND) {
        HWND hwnd = (HWND) surface->native_target;
        if (!IsWindow(hwnd)) {
            LeaveCriticalSection(&renderer->d3d_lock);
            emit_log(renderer, MIRRLY_LOG_ERROR,
                     "Rejected invalid HWND video surface target.");
            return MIRRLY_RESULT_INVALID_ARGUMENT;
        }

        result = create_hwnd_swap_chain_locked(renderer,
                                               hwnd,
                                               surface->width,
                                               surface->height,
                                               surface->rasterization_scale);
        LeaveCriticalSection(&renderer->d3d_lock);
    } else {
        ISwapChainPanelNative* panel = NULL;
        IUnknown* target = (IUnknown*) surface->native_target;
        HRESULT hr = IUnknown_QueryInterface(target,
                                             &MIRRLY_IID_ISwapChainPanelNative,
                                             (void**) &panel);
        if (FAILED(hr)) {
            LeaveCriticalSection(&renderer->d3d_lock);
            return result_from_hr(renderer, hr,
                                  "SwapChainPanel::QueryInterface(ISwapChainPanelNative)");
        }

        result = create_panel_swap_chain_locked(renderer,
                                                panel,
                                                surface->width,
                                                surface->height,
                                                surface->rasterization_scale);
        panel->lpVtbl->Release(panel);
        LeaveCriticalSection(&renderer->d3d_lock);
    }

    EnterCriticalSection(&renderer->mailbox_lock);
    renderer->surface_active = (result == MIRRLY_RESULT_OK);
    if (renderer->surface_active) {
        WakeConditionVariable(&renderer->mailbox_cv);
    }
    LeaveCriticalSection(&renderer->mailbox_lock);

    return result;
}

mirrly_result
mirrly_d3d11_renderer_resize(struct mirrly_d3d11_renderer* renderer,
                             int32_t width,
                             int32_t height,
                             float rasterization_scale) {
    if (!renderer) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    if (width <= 0 || height <= 0 || rasterization_scale <= 0) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    EnterCriticalSection(&renderer->d3d_lock);
    if (!renderer->swap_chain) {
        LeaveCriticalSection(&renderer->d3d_lock);
        return MIRRLY_RESULT_NOT_READY;
    }

    if (renderer->width == width && renderer->height == height
            && renderer->rasterization_scale == rasterization_scale) {
        LeaveCriticalSection(&renderer->d3d_lock);
        return MIRRLY_RESULT_OK;
    }

    release_bgra_staging_locked(renderer);
    release_vp_resources_locked(renderer);

    HRESULT hr = IDXGISwapChain1_ResizeBuffers(renderer->swap_chain,
                                               0,
                                               (UINT) width,
                                               (UINT) height,
                                               DXGI_FORMAT_UNKNOWN,
                                               renderer->swap_chain_flags);
    if (FAILED(hr)) {
        LeaveCriticalSection(&renderer->d3d_lock);
        return result_from_hr(renderer, hr, "IDXGISwapChain::ResizeBuffers");
    }

    renderer->width = width;
    renderer->height = height;
    renderer->rasterization_scale = rasterization_scale;
    ++renderer->surface_generation;
    mirrly_result result = present_clear_locked(renderer);
    LeaveCriticalSection(&renderer->d3d_lock);

    emit_event(renderer, "d3d11-swapchain-resized");
    return result;
}

mirrly_result
mirrly_d3d11_renderer_render_frame(struct mirrly_d3d11_renderer* renderer,
                                   const AVFrame* frame) {
    if (!renderer || !frame) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    EnterCriticalSection(&renderer->mailbox_lock);
    if (renderer->shutdown || !renderer->surface_active || !renderer->pending_frame) {
        LeaveCriticalSection(&renderer->mailbox_lock);
        return MIRRLY_RESULT_NOT_READY;
    }

    if (renderer->has_pending_frame) {
        av_frame_unref(renderer->pending_frame);
        renderer->has_pending_frame = false;
        ++renderer->frames_dropped;
    }

    if (av_frame_ref(renderer->pending_frame, frame) < 0) {
        LeaveCriticalSection(&renderer->mailbox_lock);
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    QueryPerformanceCounter(&renderer->pending_enqueue_qpc);
    renderer->has_pending_frame = true;
    WakeConditionVariable(&renderer->mailbox_cv);
    LeaveCriticalSection(&renderer->mailbox_lock);

    return MIRRLY_RESULT_OK;
}

void
mirrly_d3d11_renderer_get_stats(struct mirrly_d3d11_renderer* renderer,
                                struct mirrly_d3d11_renderer_stats* out_stats) {
    if (!out_stats) {
        return;
    }

    memset(out_stats, 0, sizeof(*out_stats));
    if (!renderer) {
        return;
    }

    out_stats->low_latency = renderer->low_latency;

    EnterCriticalSection(&renderer->mailbox_lock);
    out_stats->frames_rendered = renderer->frames_rendered;
    out_stats->frames_dropped = renderer->frames_dropped;
    if (renderer->latency_samples > 0) {
        out_stats->average_latency_ms =
            (uint32_t) (renderer->latency_sum_ms / renderer->latency_samples);
    }
    LeaveCriticalSection(&renderer->mailbox_lock);

    EnterCriticalSection(&renderer->d3d_lock);
    out_stats->using_video_processor = renderer->video_processor_available;
    LeaveCriticalSection(&renderer->d3d_lock);
}
