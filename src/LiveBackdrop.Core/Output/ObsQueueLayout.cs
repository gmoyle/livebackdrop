namespace LiveBackdrop.Core.Output;

/// <summary>
/// Memory layout of the shared-memory frame queue read by the OBS Virtual
/// Camera DirectShow filter ("OBSVirtualCamVideo"). Mirrors
/// <c>shared-memory-queue.c</c> in obs-studio's win-dshow plugin: a header,
/// then three NV12 frame slots, each preceded by a 32-byte frame header whose
/// first 8 bytes are the timestamp. Slots are 32-byte aligned.
/// </summary>
/// <remarks>
/// Header (little-endian):
/// <code>
/// 0  uint32 write_idx     4  uint32 read_idx     8  uint32 state
/// 12 uint32 offsets[3]    24 uint32 type         28 uint32 cx
/// 32 uint32 cy            40 uint64 interval     48 uint32 reserved[8]
/// </code>
/// sizeof = 80, aligned to 96.
/// </remarks>
public sealed class ObsQueueLayout
{
    public const string MappingName = "OBSVirtualCamVideo";
    public const int HeaderSize = 80;
    public const int FrameHeaderSize = 32;

    public const int OffWriteIndex = 0, OffReadIndex = 4, OffState = 8, OffOffsets = 12, OffType = 24,
        OffWidth = 28, OffHeight = 32, OffInterval = 40;

    public const uint StateInvalid = 0, StateStarting = 1, StateReady = 2, StateStopping = 3;

    public int Width { get; }
    public int Height { get; }
    public int FrameSize { get; }
    public int[] SlotOffsets { get; } = new int[3];
    public int TotalSize { get; }
    /// <summary>Frame interval in 100 ns units, as OBS stores it.</summary>
    public ulong Interval { get; }

    public ObsQueueLayout(int width, int height, int fps)
    {
        Width = width;
        Height = height;
        FrameSize = width * height * 3 / 2;
        Interval = (ulong)(10_000_000.0 / Math.Max(1, fps));

        int size = Align(HeaderSize);
        for (int i = 0; i < 3; i++)
        {
            SlotOffsets[i] = size;
            size = Align(size + FrameSize + FrameHeaderSize);
        }
        TotalSize = size;
    }

    public static int Align(int v) => (v + 31) & ~31;
}
