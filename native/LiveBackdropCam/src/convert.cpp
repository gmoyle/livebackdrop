#include "convert.h"

namespace
{
// Source column/row for a destination coordinate (nearest neighbour).
inline int Map(int d, int dn, int sn) { return (int)(((int64_t)d * sn) / dn); }
}

void ConvertFrame(const uint8_t* nv12, int sw, int sh, PixelFormat fmt, uint8_t* dst, int dw, int dh)
{
    const uint8_t* sy = nv12;
    const uint8_t* suv = nv12 + (size_t)sw * sh;
    const bool same = sw == dw && sh == dh;

    // Precompute column maps once per frame.
    std::vector<int> colY(dw), colUV(dw / 2 + 1);
    for (int x = 0; x < dw; x++) colY[x] = same ? x : Map(x, dw, sw);
    for (int x = 0; x < dw / 2; x++) colUV[x] = (same ? x : Map(x, dw / 2, sw / 2)) * 2;

    switch (fmt)
    {
    case PixelFormat::NV12:
    {
        if (same)
        {
            memcpy(dst, nv12, (size_t)sw * sh * 3 / 2);
            return;
        }
        for (int y = 0; y < dh; y++)
        {
            const uint8_t* srow = sy + (size_t)Map(y, dh, sh) * sw;
            uint8_t* drow = dst + (size_t)y * dw;
            for (int x = 0; x < dw; x++) drow[x] = srow[colY[x]];
        }
        uint8_t* duv = dst + (size_t)dw * dh;
        for (int y = 0; y < dh / 2; y++)
        {
            const uint8_t* srow = suv + (size_t)Map(y, dh / 2, sh / 2) * sw;
            uint8_t* drow = duv + (size_t)y * dw;
            for (int x = 0; x < dw / 2; x++)
            {
                drow[x * 2] = srow[colUV[x]];
                drow[x * 2 + 1] = srow[colUV[x] + 1];
            }
        }
        return;
    }
    case PixelFormat::I420:
    {
        for (int y = 0; y < dh; y++)
        {
            const uint8_t* srow = sy + (size_t)(same ? y : Map(y, dh, sh)) * sw;
            uint8_t* drow = dst + (size_t)y * dw;
            for (int x = 0; x < dw; x++) drow[x] = srow[colY[x]];
        }
        uint8_t* du = dst + (size_t)dw * dh;
        uint8_t* dv = du + (size_t)(dw / 2) * (dh / 2);
        for (int y = 0; y < dh / 2; y++)
        {
            const uint8_t* srow = suv + (size_t)(same ? y : Map(y, dh / 2, sh / 2)) * sw;
            for (int x = 0; x < dw / 2; x++)
            {
                du[(size_t)y * (dw / 2) + x] = srow[colUV[x]];
                dv[(size_t)y * (dw / 2) + x] = srow[colUV[x] + 1];
            }
        }
        return;
    }
    case PixelFormat::YUY2:
    {
        for (int y = 0; y < dh; y++)
        {
            int syy = same ? y : Map(y, dh, sh);
            const uint8_t* srow = sy + (size_t)syy * sw;
            const uint8_t* uvrow = suv + (size_t)(syy / 2) * sw;
            uint8_t* drow = dst + (size_t)y * dw * 2;
            for (int x = 0; x < dw / 2; x++)
            {
                drow[x * 4 + 0] = srow[colY[x * 2]];
                drow[x * 4 + 1] = uvrow[colUV[x]];
                drow[x * 4 + 2] = srow[colY[x * 2 + 1]];
                drow[x * 4 + 3] = uvrow[colUV[x] + 1];
            }
        }
        return;
    }
    }
}

void FillPlaceholder(PixelFormat fmt, uint8_t* dst, int w, int h)
{
    // A dark slate frame with a lighter band across the middle, so it reads
    // as "camera present, nothing to show yet" rather than a broken feed.
    auto lumaAt = [&](int y) -> uint8_t { return (y > h * 45 / 100 && y < h * 55 / 100) ? 60 : 32; };
    const uint8_t u = 136, v = 124;
    switch (fmt)
    {
    case PixelFormat::NV12:
    case PixelFormat::I420:
    {
        for (int y = 0; y < h; y++) memset(dst + (size_t)y * w, lumaAt(y), w);
        uint8_t* c = dst + (size_t)w * h;
        if (fmt == PixelFormat::NV12)
        {
            for (size_t i = 0; i < (size_t)w * h / 2; i += 2) { c[i] = u; c[i + 1] = v; }
        }
        else
        {
            size_t q = (size_t)(w / 2) * (h / 2);
            memset(c, u, q);
            memset(c + q, v, q);
        }
        return;
    }
    case PixelFormat::YUY2:
        for (int y = 0; y < h; y++)
        {
            uint8_t l = lumaAt(y);
            uint8_t* row = dst + (size_t)y * w * 2;
            for (int x = 0; x < w / 2; x++) { row[x * 4] = l; row[x * 4 + 1] = u; row[x * 4 + 2] = l; row[x * 4 + 3] = v; }
        }
        return;
    }
}
