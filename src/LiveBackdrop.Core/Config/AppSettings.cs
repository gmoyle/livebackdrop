using LiveBackdrop.Core.Imaging;
using LiveBackdrop.Core.Pipeline;

namespace LiveBackdrop.Core.Config;

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
public enum CutoutMode
{
    /// <summary>Choose for me, based on how well the room matches the saved empty-room pictures.</summary>
    Automatic,
    AiAndEmptyRoom,
    EmptyRoomOnly,
    AiOnly,
}

/// <summary>Everything the user can configure. Serialised to settings.json.</summary>
public sealed class AppSettings
{
    public int SchemaVersion { get; set; } = 1;

    // ---- Output ----------------------------------------------------------
    public int OutputWidth { get; set; } = 1280;
    public int OutputHeight { get; set; } = 720;
    public int OutputFps { get; set; } = 30;

    // ---- Cameras ---------------------------------------------------------
    public List<CameraDefinition> Cameras { get; set; } = new();
    /// <summary>The main camera in use (a source whose role is Main).</summary>
    public string? ForegroundCameraId { get; set; }
    /// <summary>The background in use. Null means the backup background (or the built-in gradient if there is none).</summary>
    public string? BackgroundCameraId { get; set; }

    // ---- Effects ---------------------------------------------------------
    public bool BackgroundRemoval { get; set; } = true;
    public int BackgroundBlurPercent { get; set; } = 0; // a live view looks wrong blurred; blur is there for those who want it
    public ColorAdjustment BackgroundColor { get; set; } = new();
    public ColorAdjustment ForegroundColor { get; set; } = new();
    public bool MirrorForeground { get; set; }

    /// <summary>0-100. Higher = steadier edges, slower to follow fast movement.</summary>
    public int MaskSmoothing { get; set; } = 35;
    /// <summary>Edge softness in output pixels at 720p.</summary>
    public int MaskFeather { get; set; } = 2;

    /// <summary>How the cut-out is made. Automatic picks the fastest method that's accurate right now.</summary>
    public CutoutMode CutoutMode { get; set; } = CutoutMode.Automatic;
    /// <summary>0-100: how much the empty-room image may override the AI.</summary>
    public int CleanPlateStrength { get; set; } = 90;
    /// <summary>0-100: how different a pixel must be from the empty room to count as you.</summary>
    public int CleanPlateTolerance { get; set; } = 40;
    /// <summary>0..100: how much your lighting follows the background's (brightness and colour cast).</summary>
    public int RelightStrength { get; set; } = 50;
    /// <summary>0..100: how much the background shifts against your head movements, like a window.</summary>
    public int ParallaxStrength { get; set; } = 30;
    /// <summary>At night, show a daytime recording of the background camera (recorded automatically around midday).</summary>
    public bool AlwaysDaylight { get; set; } = true;
    /// <summary>Keep people who walk behind you out of the cut-out (someone who sits down next to you appears after a few seconds).</summary>
    public bool HideOthers { get; set; } = true;
    /// <summary>What "Be right back" (Ctrl+Alt+B) shows.</summary>
    public AwayMode AwayStyle { get; set; } = AwayMode.Card;
    /// <summary>Optional second line on the "Be right back" card.</summary>
    public string? AwayMessage { get; set; }
    /// <summary>Offer to capture another empty-room picture when the room looks different at a new time of day.</summary>
    public bool SuggestCleanPlates { get; set; } = true;
    /// <summary>"Not now" on a suggestion: no more until this local time.</summary>
    public DateTime? CleanPlateSnoozeUntil { get; set; }

    // ---- Resilience ------------------------------------------------------
    public bool AutomaticRecovery { get; set; } = true;
    /// <summary>
    /// Old settings only: the picture shown when the background dropped. On load it becomes a
    /// background marked <see cref="CameraDefinition.IsBackup"/>; always null after that.
    /// </summary>
    public string? FallbackImagePath { get; set; }
    /// <summary>A stream that delivers no frame for this long is treated as dead.</summary>
    public int StallTimeoutSeconds { get; set; } = 6;

    // ---- Engine ----------------------------------------------------------
    /// <summary>Explicit ffmpeg executable; null = bundled copy, then PATH.</summary>
    public string? FfmpegPath { get; set; }
    /// <summary>Explicit segmentation model; null = the default model location.</summary>
    public string? ModelPath { get; set; }
    public bool UseGpu { get; set; } = true;
    /// <summary>Width the person-segmentation model runs at (height follows aspect).</summary>
    public int SegmentationWidth { get; set; } = 512;
    /// <summary>Run the AI only on the area around you (faster; same detail on you).</summary>
    public bool FocusOnPerson { get; set; } = true;
    /// <summary>Run the AI on the NPU if Windows has one set up (Copilot+ PCs); falls back to the GPU.</summary>
    public bool PreferNpu { get; set; }

    /// <summary>
    /// Which AI finds you. On the Mac, the system's own (Vision) is the default and
    /// needs no download; the downloaded model works everywhere.
    /// </summary>
    public PersonFinder PersonFinder { get; set; } = PersonFinder.BuiltIn;

    /// <summary>The built-in finder's quality: 0 fast, 1 balanced, 2 accurate.</summary>
    public int BuiltInQuality { get; set; } = 1;
    /// <summary>Reuse the last cut-out while nothing in the picture moves.</summary>
    public bool SkipStillFrames { get; set; } = true;

    // ---- App behaviour (used by the Windows host) ------------------------
    public bool StartVirtualCameraOnLaunch { get; set; } = true;
    /// <summary>
    /// While the virtual camera is on, only do the work when an app is actually
    /// showing it (or the preview is open). Needs the LiveBackdrop Camera driver.
    /// </summary>
    public bool CameraOnDemand { get; set; } = true;
    public bool StartMinimized { get; set; }
    /// <summary>
    /// How wide the main window's settings panel is, dragged by its edge (Mac: points; Windows:
    /// pixels). The preview takes the rest of the window.
    /// </summary>
    public int SettingsPanelWidth { get; set; } = DefaultSettingsPanelWidth;
    public const int DefaultSettingsPanelWidth = 420, MinSettingsPanelWidth = 380, MaxSettingsPanelWidth = 1200;
    /// <summary>The main window's Look panel is showing (hidden from the toolbar to give the preview the room).</summary>
    public bool LookPanelVisible { get; set; } = true;

    /// <summary>The first-run setup has been shown (finished, skipped or closed).</summary>
    public bool SetupCompleted { get; set; }
    public bool RunAtStartup { get; set; }
    public bool EnableHotkeys { get; set; } = true;
    /// <summary>Look for a new version on GitHub once a day.</summary>
    public bool CheckForUpdates { get; set; } = true;
    public DateTime? LastUpdateCheckUtc { get; set; }
    /// <summary>The newest version already offered unasked ("0.5.0"); it's not offered again (it stays in the menu).</summary>
    public string? OfferedUpdateVersion { get; set; }
    /// <summary>Wyze sign-in, used to list cameras and refresh their addresses. Secrets are DPAPI-protected.</summary>
    public WyzeAccount? Wyze { get; set; }

    public CameraDefinition? FindCamera(string? id) =>
        id is null ? null : Cameras.FirstOrDefault(c => c.Id == id);

    /// <summary>Sources that can be the main camera, in saved order.</summary>
    public IReadOnlyList<CameraDefinition> MainCameras => Cameras.Where(c => c.Role == SourceRole.Main).ToList();

    /// <summary>All backgrounds in saved order, the backup included.</summary>
    public IReadOnlyList<CameraDefinition> Backgrounds => Cameras.Where(c => c.Role == SourceRole.Background).ToList();

    /// <summary>The backup background (⌃⌥0), if one is marked.</summary>
    public CameraDefinition? Backup => Cameras.FirstOrDefault(c => c.Role == SourceRole.Background && c.IsBackup);

    /// <summary>Where the backup's picture or video is, for the pipeline's fallback frame.</summary>
    public string? BackupPath => Backup is { Kind: CameraKind.File } b ? b.Address : null;

    /// <summary>Clamps out-of-range values a hand-edited file might contain.</summary>
    public void Normalize()
    {
        OutputWidth = Even(Math.Clamp(OutputWidth, 160, 3840));
        OutputHeight = Even(Math.Clamp(OutputHeight, 120, 2160));
        OutputFps = Math.Clamp(OutputFps, 5, 60);
        BackgroundBlurPercent = Math.Clamp(BackgroundBlurPercent, 0, 100);
        MaskSmoothing = Math.Clamp(MaskSmoothing, 0, 95);
        MaskFeather = Math.Clamp(MaskFeather, 0, 20);
        StallTimeoutSeconds = Math.Clamp(StallTimeoutSeconds, 2, 120);
        SegmentationWidth = Math.Clamp(SegmentationWidth, 128, 1920);
        BuiltInQuality = Math.Clamp(BuiltInQuality, 0, 2);
        SettingsPanelWidth = SettingsPanelWidth <= 0 ? DefaultSettingsPanelWidth : Math.Clamp(SettingsPanelWidth, MinSettingsPanelWidth, MaxSettingsPanelWidth);
        BackgroundColor ??= new();
        ForegroundColor ??= new();
        Cameras ??= new();
        Cameras.RemoveAll(c => c is null);
        AssignRoles();
        if (FindCamera(ForegroundCameraId) is not { Role: SourceRole.Main }) ForegroundCameraId = null;
        if (FindCamera(BackgroundCameraId) is not { Role: SourceRole.Background, IsBackup: false }) BackgroundCameraId = null;
    }

    /// <summary>
    /// Gives every source a role. Settings from before roles existed had one list: the main
    /// camera and other cameras on this computer become main cameras, the rest backgrounds,
    /// and the old fallback picture becomes the backup background.
    /// </summary>
    private void AssignRoles()
    {
        foreach (var c in Cameras.Where(c => c.Role is null))
            c.Role = c.Id == ForegroundCameraId || (c.IsLocal && c.Id != BackgroundCameraId) ? SourceRole.Main : SourceRole.Background;

        if (!string.IsNullOrWhiteSpace(FallbackImagePath))
        {
            if (Backup is null)
            {
                var path = FallbackImagePath!;
                var existing = Cameras.FirstOrDefault(c => c.Role == SourceRole.Background && c.Kind == CameraKind.File && c.Address == path);
                var backup = existing ?? new CameraDefinition
                {
                    Name = System.IO.Path.GetFileNameWithoutExtension(path),
                    Kind = CameraKind.File,
                    Address = path,
                    Role = SourceRole.Background,
                    Origin = "fallback",
                };
                backup.IsBackup = true;
                if (existing is null) Cameras.Add(backup);
            }
            FallbackImagePath = null;
        }

        // A main camera is never the backup, and there is at most one backup.
        bool seen = false;
        foreach (var c in Cameras)
        {
            if (c.Role != SourceRole.Background) c.IsBackup = false;
            else if (c.IsBackup) { if (seen) c.IsBackup = false; seen = true; }
        }
    }

    private static int Even(int v) => v & ~1;
}

public sealed class WyzeAccount
{
    public string Email { get; set; } = "";
    public string? ProtectedPassword { get; set; }
    public string ApiId { get; set; } = "";
    public string? ProtectedApiKey { get; set; }

    public bool IsComplete => !string.IsNullOrWhiteSpace(Email) && !string.IsNullOrEmpty(ProtectedPassword)
                              && !string.IsNullOrWhiteSpace(ApiId) && !string.IsNullOrEmpty(ProtectedApiKey);
}

[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
public enum PersonFinder
{
    /// <summary>The operating system's own, where there is one (macOS Vision); otherwise the model.</summary>
    BuiltIn,
    /// <summary>The downloaded Robust Video Matting model, run by ONNX Runtime.</summary>
    Model,
}
