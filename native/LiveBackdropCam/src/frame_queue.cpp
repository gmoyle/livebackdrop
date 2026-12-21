#include "frame_queue.h"

bool FrameQueue::EnsureOpen()
{
    if (base_) return true;
    DWORD now = GetTickCount();
    if (lastOpenAttempt_ && now - lastOpenAttempt_ < 500) return false; // don't hammer the kernel
    lastOpenAttempt_ = now;

    // Read-write lets us report that the camera is in use. Sandboxed apps may only
    // get read access; video still works then.
    writable_ = true;
    map_ = OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, name_);
    if (!map_)
    {
        writable_ = false;
        map_ = OpenFileMappingW(FILE_MAP_READ, FALSE, name_);
    }
    if (!map_) return false;
    base_ = static_cast<uint8_t*>(MapViewOfFile(map_, writable_ ? (FILE_MAP_READ | FILE_MAP_WRITE) : FILE_MAP_READ, 0, 0, 0));
    if (!base_)
    {
        CloseHandle(map_);
        map_ = nullptr;
        return false;
    }
    lastRead_ = 0;
    lastChangeTick_ = now;
    return true;
}

void FrameQueue::Close()
{
    if (base_) UnmapViewOfFile(base_);
    if (map_) CloseHandle(map_);
    base_ = nullptr;
    map_ = nullptr;
}

void FrameQueue::Heartbeat()
{
    if (!base_ || !writable_) return;
    ULONGLONG now = GetTickCount64();
    if (now - lastBeat_ < 250) return;
    lastBeat_ = now;
    auto h = reinterpret_cast<QueueHeader*>(base_);
    h->consumer_pid = GetCurrentProcessId();
    MemoryBarrier();
    h->consumer_tick = now;
}

bool FrameQueue::PeekSize(int* cx, int* cy)
{
    if (!EnsureOpen()) return false;
    auto h = reinterpret_cast<const QueueHeader*>(base_);
    if (h->state == kStopping || h->state == kInvalid || h->cx == 0 || h->cy == 0) return false;
    *cx = (int)h->cx;
    *cy = (int)h->cy;
    return true;
}

bool FrameQueue::ReadLatest(std::vector<uint8_t>& out, int* cx, int* cy)
{
    if (!EnsureOpen()) return false;
    auto h = reinterpret_cast<const QueueHeader*>(base_);

    if (h->state == kStopping)
    {
        // The writer stopped; drop our view so a restarted writer's new mapping is picked up.
        Close();
        return false;
    }
    if (h->state != kReady) return false;

    DWORD now = GetTickCount();
    uint32_t idx = h->read_idx;
    if (idx != lastRead_)
    {
        lastRead_ = idx;
        lastChangeTick_ = now;
    }
    else if (now - lastChangeTick_ > 3000)
    {
        // Writer crashed without marking the queue stopped: reopen later.
        Close();
        return false;
    }

    uint32_t w = h->cx, ht = h->cy;
    if (w == 0 || ht == 0 || w > 7680 || ht > 4320) return false;
    size_t size = (size_t)w * ht * 3 / 2;
    uint32_t off = h->offsets[idx % 3];
    out.resize(size);
    MemoryBarrier();
    memcpy(out.data(), base_ + off + kFrameHeaderSize, size);
    *cx = (int)w;
    *cy = (int)ht;
    return true;
}
