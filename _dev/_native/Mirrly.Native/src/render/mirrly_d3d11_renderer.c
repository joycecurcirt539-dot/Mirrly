#include "render/mirrly_d3d11_renderer.h"

#define COBJMACROS
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <unknwn.h>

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

struct mirrly_d3d11_renderer {
    mirrly_callbacks callbacks;
    CRITICAL_SECTION lock;
    bool lock_initialized;

    ID3D11Device* device;
    ID3D11DeviceContext* context;
    IDXGIFactory2* factory;
    IDXGISwapChain1* swap_chain;
    ISwapChainPanelNative* panel;

    int32_t width;
    int32_t height;
    float rasterization_scale;

    struct SwsContext* sws;
    uint8_t* bgra_buffer;
    size_t bgra_buffer_size;
    int bgra_width;
    int bgra_height;
    enum AVPixelFormat bgra_source_format;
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
release_swap_chain_resources(struct mirrly_d3d11_renderer* renderer) {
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
}

static void
release_device_resources(struct mirrly_d3d11_renderer* renderer) {
    release_swap_chain_resources(renderer);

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
    UINT flags = D3D11_CREATE_DEVICE_BGRA_SUPPORT;

    HRESULT hr = D3D11CreateDevice(NULL,
                                   D3D_DRIVER_TYPE_HARDWARE,
                                   NULL,
                                   flags,
                                   levels,
                                   ARRAYSIZE(levels),
                                   D3D11_SDK_VERSION,
                                   &renderer->device,
                                   &selected_level,
                                   &renderer->context);
    if (FAILED(hr)) {
        hr = D3D11CreateDevice(NULL,
                               D3D_DRIVER_TYPE_WARP,
                               NULL,
                               flags,
                               levels,
                               ARRAYSIZE(levels),
                               D3D11_SDK_VERSION,
                               &renderer->device,
                               &selected_level,
                               &renderer->context);
    }

    if (FAILED(hr)) {
        return result_from_hr(renderer, hr, "D3D11CreateDevice");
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

    hr = IDXGISwapChain1_Present(renderer->swap_chain, 1, 0);
    if (FAILED(hr)) {
        return result_from_hr(renderer, hr, "IDXGISwapChain::Present");
    }

    return MIRRLY_RESULT_OK;
}

static void
fill_swap_chain_desc(DXGI_SWAP_CHAIN_DESC1* desc,
                     int32_t width,
                     int32_t height) {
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
    desc->SwapEffect = DXGI_SWAP_EFFECT_FLIP_SEQUENTIAL;
    desc->AlphaMode = DXGI_ALPHA_MODE_IGNORE;
}

static mirrly_result
finalize_swap_chain_locked(struct mirrly_d3d11_renderer* renderer,
                           int32_t width,
                           int32_t height,
                           float rasterization_scale,
                           const char* event_name) {
    renderer->width = width;
    renderer->height = height;
    renderer->rasterization_scale = rasterization_scale;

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

    DXGI_SWAP_CHAIN_DESC1 desc;
    fill_swap_chain_desc(&desc, width, height);

    HRESULT hr = IDXGIFactory2_CreateSwapChainForComposition(
        renderer->factory,
        (IUnknown*) renderer->device,
        &desc,
        NULL,
        &renderer->swap_chain);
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
                                      "d3d11-swapchain-attached");
}

static mirrly_result
create_hwnd_swap_chain_locked(struct mirrly_d3d11_renderer* renderer,
                              HWND hwnd,
                              int32_t width,
                              int32_t height,
                              float rasterization_scale) {
    release_swap_chain_resources(renderer);

    DXGI_SWAP_CHAIN_DESC1 desc;
    fill_swap_chain_desc(&desc, width, height);

    HRESULT hr = IDXGIFactory2_CreateSwapChainForHwnd(
        renderer->factory,
        (IUnknown*) renderer->device,
        hwnd,
        &desc,
        NULL,
        NULL,
        &renderer->swap_chain);
    if (FAILED(hr)) {
        return result_from_hr(renderer, hr,
                              "IDXGIFactory2::CreateSwapChainForHwnd");
    }

    return finalize_swap_chain_locked(renderer,
                                      width,
                                      height,
                                      rasterization_scale,
                                      "d3d11-hwnd-swapchain-attached");
}

mirrly_result
mirrly_d3d11_renderer_create(const mirrly_callbacks* callbacks,
                             struct mirrly_d3d11_renderer** out_renderer) {
    if (!out_renderer) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    struct mirrly_d3d11_renderer* renderer = calloc(1, sizeof(*renderer));
    if (!renderer) {
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    InitializeCriticalSection(&renderer->lock);
    renderer->lock_initialized = true;
    renderer->bgra_source_format = AV_PIX_FMT_NONE;

    if (callbacks) {
        renderer->callbacks = *callbacks;
    }

    *out_renderer = renderer;
    return MIRRLY_RESULT_OK;
}

void
mirrly_d3d11_renderer_destroy(struct mirrly_d3d11_renderer* renderer) {
    if (!renderer) {
        return;
    }

    if (renderer->lock_initialized) {
        EnterCriticalSection(&renderer->lock);
    }

    release_device_resources(renderer);

    if (renderer->sws) {
        sws_freeContext(renderer->sws);
        renderer->sws = NULL;
    }

    free(renderer->bgra_buffer);
    renderer->bgra_buffer = NULL;
    renderer->bgra_buffer_size = 0;

    if (renderer->lock_initialized) {
        LeaveCriticalSection(&renderer->lock);
        DeleteCriticalSection(&renderer->lock);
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
        EnterCriticalSection(&renderer->lock);
        release_swap_chain_resources(renderer);
        renderer->width = 0;
        renderer->height = 0;
        LeaveCriticalSection(&renderer->lock);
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

    EnterCriticalSection(&renderer->lock);

    mirrly_result result = ensure_device(renderer);
    if (result != MIRRLY_RESULT_OK) {
        LeaveCriticalSection(&renderer->lock);
        return result;
    }

    if (surface->kind == MIRRLY_SURFACE_HWND) {
        HWND hwnd = (HWND) surface->native_target;
        if (!IsWindow(hwnd)) {
            LeaveCriticalSection(&renderer->lock);
            emit_log(renderer, MIRRLY_LOG_ERROR,
                     "Rejected invalid HWND video surface target.");
            return MIRRLY_RESULT_INVALID_ARGUMENT;
        }

        result = create_hwnd_swap_chain_locked(renderer,
                                               hwnd,
                                               surface->width,
                                               surface->height,
                                               surface->rasterization_scale);
        LeaveCriticalSection(&renderer->lock);
        return result;
    }

    ISwapChainPanelNative* panel = NULL;
    IUnknown* target = (IUnknown*) surface->native_target;
    HRESULT hr = IUnknown_QueryInterface(target,
                                         &MIRRLY_IID_ISwapChainPanelNative,
                                         (void**) &panel);
    if (FAILED(hr)) {
        LeaveCriticalSection(&renderer->lock);
        return result_from_hr(renderer, hr,
                              "SwapChainPanel::QueryInterface(ISwapChainPanelNative)");
    }

    result = create_panel_swap_chain_locked(renderer,
                                            panel,
                                            surface->width,
                                            surface->height,
                                            surface->rasterization_scale);
    panel->lpVtbl->Release(panel);
    LeaveCriticalSection(&renderer->lock);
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

    EnterCriticalSection(&renderer->lock);
    if (!renderer->swap_chain) {
        LeaveCriticalSection(&renderer->lock);
        return MIRRLY_RESULT_NOT_READY;
    }

    if (renderer->width == width && renderer->height == height
            && renderer->rasterization_scale == rasterization_scale) {
        LeaveCriticalSection(&renderer->lock);
        return MIRRLY_RESULT_OK;
    }

    HRESULT hr = IDXGISwapChain1_ResizeBuffers(renderer->swap_chain,
                                               0,
                                               (UINT) width,
                                               (UINT) height,
                                               DXGI_FORMAT_UNKNOWN,
                                               0);
    if (FAILED(hr)) {
        LeaveCriticalSection(&renderer->lock);
        return result_from_hr(renderer, hr, "IDXGISwapChain::ResizeBuffers");
    }

    renderer->width = width;
    renderer->height = height;
    renderer->rasterization_scale = rasterization_scale;
    mirrly_result result = present_clear_locked(renderer);
    LeaveCriticalSection(&renderer->lock);

    emit_event(renderer, "d3d11-swapchain-resized");
    return result;
}

mirrly_result
mirrly_d3d11_renderer_render_frame(struct mirrly_d3d11_renderer* renderer,
                                   const AVFrame* frame) {
    if (!renderer || !frame) {
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    EnterCriticalSection(&renderer->lock);
    if (!renderer->swap_chain || renderer->width <= 0 || renderer->height <= 0) {
        LeaveCriticalSection(&renderer->lock);
        return MIRRLY_RESULT_NOT_READY;
    }

    int dst_width = renderer->width;
    int dst_height = renderer->height;
    int dst_pitch = dst_width * 4;
    size_t needed = (size_t) dst_pitch * (size_t) dst_height;
    if (needed == 0) {
        LeaveCriticalSection(&renderer->lock);
        return MIRRLY_RESULT_INVALID_ARGUMENT;
    }

    if (renderer->bgra_buffer_size < needed) {
        uint8_t* replacement = realloc(renderer->bgra_buffer, needed);
        if (!replacement) {
            LeaveCriticalSection(&renderer->lock);
            return MIRRLY_RESULT_INTERNAL_ERROR;
        }

        renderer->bgra_buffer = replacement;
        renderer->bgra_buffer_size = needed;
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
        LeaveCriticalSection(&renderer->lock);
        emit_log(renderer, MIRRLY_LOG_ERROR,
                 "libswscale failed to create BGRA conversion context.");
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    uint8_t* dst_data[4] = { renderer->bgra_buffer, NULL, NULL, NULL };
    int dst_linesize[4] = { dst_pitch, 0, 0, 0 };
    int scaled = sws_scale(renderer->sws,
                           (const uint8_t* const*) frame->data,
                           frame->linesize,
                           0,
                           frame->height,
                           dst_data,
                           dst_linesize);
    if (scaled != dst_height) {
        LeaveCriticalSection(&renderer->lock);
        emit_log(renderer, MIRRLY_LOG_WARN,
                 "libswscale produced a partial video frame.");
        return MIRRLY_RESULT_INTERNAL_ERROR;
    }

    ID3D11Texture2D* back_buffer = NULL;
    HRESULT hr = IDXGISwapChain1_GetBuffer(renderer->swap_chain,
                                           0,
                                           &IID_ID3D11Texture2D,
                                           (void**) &back_buffer);
    if (FAILED(hr)) {
        LeaveCriticalSection(&renderer->lock);
        return result_from_hr(renderer, hr, "IDXGISwapChain::GetBuffer");
    }

    ID3D11DeviceContext_UpdateSubresource(renderer->context,
                                          (ID3D11Resource*) back_buffer,
                                          0,
                                          NULL,
                                          renderer->bgra_buffer,
                                          (UINT) dst_pitch,
                                          0);
    ID3D11Texture2D_Release(back_buffer);

    hr = IDXGISwapChain1_Present(renderer->swap_chain, 1, 0);
    LeaveCriticalSection(&renderer->lock);

    if (FAILED(hr)) {
        return result_from_hr(renderer, hr, "IDXGISwapChain::Present");
    }

    return MIRRLY_RESULT_OK;
}
