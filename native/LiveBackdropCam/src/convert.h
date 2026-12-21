#pragma once
#include "common.h"

// Converts an NV12 source frame (any size) into the negotiated output
// format and size, scaling with nearest-neighbour when sizes differ.
void ConvertFrame(const uint8_t* nv12, int sw, int sh, PixelFormat fmt, uint8_t* dst, int dw, int dh);

// Fills the output with the "LiveBackdrop isn't running" placeholder.
void FillPlaceholder(PixelFormat fmt, uint8_t* dst, int w, int h);
