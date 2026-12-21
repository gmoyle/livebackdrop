using LiveBackdrop.Core.Config;
using LiveBackdrop.Core.Imaging;

namespace LiveBackdrop.Core.Pipeline;

/// <summary>Effect parameters that can change live, every frame, without restarting anything.</summary>
public sealed record EffectSettings(
    bool BackgroundRemoval = true,
    int BlurPercent = 15,
    ColorAdjustment? BackgroundColor = null,
    ColorAdjustment? ForegroundColor = null,
    bool Mirror = false,
    int MaskSmoothing = 35,
    int MaskFeather = 2,
    CutoutMode CutoutMode = CutoutMode.Automatic,
    int CleanPlateStrength = 90,
    int CleanPlateTolerance = 40,
    int RelightStrength = 0,
    int ParallaxStrength = 0,
    bool AlwaysDaylight = false,
    bool HideOthers = false)
{
    public ColorAdjustment Bg => BackgroundColor ?? ColorAdjustment.Identity;
    public ColorAdjustment Fg => ForegroundColor ?? ColorAdjustment.Identity;

    public static EffectSettings From(AppSettings s) => new(
        s.BackgroundRemoval, s.BackgroundBlurPercent, s.BackgroundColor, s.ForegroundColor,
        s.MirrorForeground, s.MaskSmoothing, s.MaskFeather,
        s.CutoutMode, s.CleanPlateStrength, s.CleanPlateTolerance, s.RelightStrength, s.ParallaxStrength, s.AlwaysDaylight, s.HideOthers);
}
