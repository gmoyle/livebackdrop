#pragma once
// LiveBackdrop Camera: a DirectShow video capture source that shows the
// frames LiveBackdrop publishes in shared memory. Written without the
// DirectShow base classes so it has no build dependencies beyond the SDK.

#include <windows.h>
#include <dshow.h>
#include <dvdmedia.h>
#include <atomic>
#include <cstdint>
#include <vector>

// {60CA7BC7-8057-4CE2-A1DB-F2B5A288E79A}
static const GUID CLSID_LiveBackdropCam =
    {0x60ca7bc7, 0x8057, 0x4ce2, {0xa1, 0xdb, 0xf2, 0xb5, 0xa2, 0x88, 0xe7, 0x9a}};

#define LBC_FRIENDLY_NAME L"LiveBackdrop Camera"
#define LBC_PIN_NAME L"Capture"

extern HINSTANCE g_module;
extern std::atomic<long> g_objects;
extern std::atomic<long> g_locks;

// Media subtype GUIDs are the FOURCC followed by the standard suffix.
inline GUID FourccGuid(DWORD fourcc)
{
    GUID g = {fourcc, 0x0000, 0x0010, {0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71}};
    return g;
}

constexpr DWORD MakeFourcc(char a, char b, char c, char d)
{
    return (DWORD)(BYTE)a | ((DWORD)(BYTE)b << 8) | ((DWORD)(BYTE)c << 16) | ((DWORD)(BYTE)d << 24);
}

enum class PixelFormat { NV12 = 0, YUY2 = 1, I420 = 2 };

struct VideoFormat
{
    PixelFormat format;
    int width;
    int height;
    REFERENCE_TIME interval; // 100 ns units
};

DWORD FourccOf(PixelFormat f);
WORD BitsOf(PixelFormat f);
DWORD ImageSize(PixelFormat f, int w, int h);

void FreeMediaTypeContents(AM_MEDIA_TYPE& mt);
void DeleteMediaType(AM_MEDIA_TYPE* mt);
HRESULT CopyMediaType(AM_MEDIA_TYPE* dst, const AM_MEDIA_TYPE* src);
HRESULT BuildMediaType(const VideoFormat& vf, AM_MEDIA_TYPE* mt);
bool ParseMediaType(const AM_MEDIA_TYPE* mt, VideoFormat* out);
