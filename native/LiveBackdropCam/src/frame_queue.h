#pragma once
#include "common.h"

// Reader for LiveBackdrop's shared-memory frame queue. Layout (little-endian),
// mirrored by LiveBackdrop.Core.Output.FrameQueueLayout and compatible with
// OBS's shared-memory-queue.c:
//   header (80 bytes, slots start at 96), then three slots of
//   [32-byte frame header: u64 timestamp][NV12 frame].
#pragma pack(push, 1)
struct QueueHeader
{
    volatile uint32_t write_idx;
    volatile uint32_t read_idx;
    volatile uint32_t state;
    uint32_t offsets[3];
    uint32_t type;
    uint32_t cx;
    uint32_t cy;
    uint32_t pad;
    uint64_t interval;
    uint32_t reserved[8];
};
#pragma pack(pop)
static_assert(sizeof(QueueHeader) == 80, "QueueHeader must match the writer");

enum QueueState : uint32_t { kInvalid = 0, kStarting = 1, kReady = 2, kStopping = 3 };
constexpr uint32_t kFrameHeaderSize = 32;

class FrameQueue
{
public:
    explicit FrameQueue(const wchar_t* name) : name_(name) {}
    ~FrameQueue() { Close(); }

    // Size the writer publishes, if it is running.
    bool PeekSize(int* cx, int* cy);

    // Copies the newest frame (NV12) into 'out' if one is available.
    // Returns false when the writer isn't running or has gone quiet.
    bool ReadLatest(std::vector<uint8_t>& out, int* cx, int* cy);

private:
    bool EnsureOpen();
    void Close();

    const wchar_t* name_;
    HANDLE map_ = nullptr;
    const uint8_t* base_ = nullptr;
    uint32_t lastRead_ = 0;
    DWORD lastChangeTick_ = 0;
    DWORD lastOpenAttempt_ = 0;
};
