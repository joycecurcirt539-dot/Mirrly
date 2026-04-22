#ifndef MIRRLY_D3D11_RENDERER_H
#define MIRRLY_D3D11_RENDERER_H

#include "mirrly_native.h"

#include <libavcodec/avcodec.h>

struct mirrly_d3d11_renderer;

mirrly_result
mirrly_d3d11_renderer_create(const mirrly_callbacks* callbacks,
                             struct mirrly_d3d11_renderer** out_renderer);

void
mirrly_d3d11_renderer_destroy(struct mirrly_d3d11_renderer* renderer);

mirrly_result
mirrly_d3d11_renderer_set_surface(struct mirrly_d3d11_renderer* renderer,
                                  const mirrly_surface_desc* surface);

mirrly_result
mirrly_d3d11_renderer_resize(struct mirrly_d3d11_renderer* renderer,
                             int32_t width,
                             int32_t height,
                             float rasterization_scale);

mirrly_result
mirrly_d3d11_renderer_render_frame(struct mirrly_d3d11_renderer* renderer,
                                   const AVFrame* frame);

#endif
