using SkiaSharp;

namespace PathPilot.Overlay.FluidWave;

public sealed record WavePalette(
    SKColor Line0,
    SKColor Line1,
    SKColor Line2,
    SKColor Glow,
    SKColor Accent,
    SKColor Sub,
    SKColor Muted,
    SKColor Stem,
    SKColor Favorite,
    SKColor AuraBase);

public static class WavePalettes
{
    public static WavePalette Get(WavePaletteKind kind, bool dark) => (kind, dark) switch
    {
        (WavePaletteKind.MoonSilver, true) => new WavePalette(
            Line0:    new SKColor(244, 247, 252, 205),
            Line1:    new SKColor(203, 213, 225, 96),
            Line2:    new SKColor(148, 163, 184, 48),
            Glow:     new SKColor(226, 232, 240, 86),
            Accent:   new SKColor(248, 250, 252, 255),
            Sub:      new SKColor(226, 232, 240, 198),
            Muted:    new SKColor(203, 213, 225, 138),
            Stem:     new SKColor(226, 232, 240, 72),
            Favorite: new SKColor(251, 191, 36, 255),
            AuraBase: new SKColor(11, 13, 19, 255)),

        // 浅底配色克制柔和：用冷银灰雾替代生硬深黑线，避免在纯白网页上像铅笔划痕
        (WavePaletteKind.MoonSilver, false) => new WavePalette(
            Line0:    new SKColor(71, 85, 105, 152),
            Line1:    new SKColor(100, 116, 139, 76),
            Line2:    new SKColor(148, 163, 184, 38),
            Glow:     new SKColor(100, 116, 139, 34),
            Accent:   new SKColor(15, 23, 42, 255),
            Sub:      new SKColor(30, 41, 59, 204),
            Muted:    new SKColor(71, 85, 105, 146),
            Stem:     new SKColor(51, 65, 85, 62),
            Favorite: new SKColor(217, 119, 6, 255),
            AuraBase: new SKColor(248, 248, 246, 255)),

        (WavePaletteKind.CyanMist, true) => new WavePalette(
            Line0:    new SKColor(186, 230, 253, 210),
            Line1:    new SKColor(125, 211, 252, 96),
            Line2:    new SKColor(56, 189, 248, 46),
            Glow:     new SKColor(125, 211, 252, 88),
            Accent:   new SKColor(224, 242, 254, 255),
            Sub:      new SKColor(186, 230, 253, 200),
            Muted:    new SKColor(186, 230, 253, 138),
            Stem:     new SKColor(125, 211, 252, 76),
            Favorite: new SKColor(252, 211, 77, 255),
            AuraBase: new SKColor(9, 14, 24, 255)),

        (WavePaletteKind.CyanMist, false) => new WavePalette(
            Line0:    new SKColor(14, 116, 144, 155),
            Line1:    new SKColor(8, 145, 178, 72),
            Line2:    new SKColor(6, 182, 212, 36),
            Glow:     new SKColor(14, 116, 144, 34),
            Accent:   new SKColor(12, 74, 110, 255),
            Sub:      new SKColor(12, 74, 110, 204),
            Muted:    new SKColor(14, 116, 144, 146),
            Stem:     new SKColor(14, 116, 144, 62),
            Favorite: new SKColor(217, 119, 6, 255),
            AuraBase: new SKColor(244, 248, 250, 255)),

        (WavePaletteKind.WarmSand, true) => new WavePalette(
            Line0:    new SKColor(245, 222, 192, 206),
            Line1:    new SKColor(214, 185, 148, 94),
            Line2:    new SKColor(168, 142, 110, 48),
            Glow:     new SKColor(245, 222, 192, 72),
            Accent:   new SKColor(254, 243, 199, 255),
            Sub:      new SKColor(245, 222, 192, 198),
            Muted:    new SKColor(245, 222, 192, 138),
            Stem:     new SKColor(245, 222, 192, 72),
            Favorite: new SKColor(251, 191, 36, 255),
            AuraBase: new SKColor(16, 14, 12, 255)),

        _ => new WavePalette(
            Line0:    new SKColor(110, 92, 74, 155),
            Line1:    new SKColor(145, 122, 98, 76),
            Line2:    new SKColor(180, 156, 132, 38),
            Glow:     new SKColor(110, 92, 74, 32),
            Accent:   new SKColor(41, 32, 24, 255),
            Sub:      new SKColor(68, 54, 42, 204),
            Muted:    new SKColor(105, 86, 68, 148),
            Stem:     new SKColor(87, 67, 50, 60),
            Favorite: new SKColor(180, 83, 9, 255),
            AuraBase: new SKColor(248, 245, 240, 255))
    };

    public static WavePalette Lerp(WavePalette light, WavePalette dark, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        if (t <= 0.001f) return light;
        if (t >= 0.999f) return dark;
        return new WavePalette(
            LerpColor(light.Line0, dark.Line0, t),
            LerpColor(light.Line1, dark.Line1, t),
            LerpColor(light.Line2, dark.Line2, t),
            LerpColor(light.Glow, dark.Glow, t),
            LerpColor(light.Accent, dark.Accent, t),
            LerpColor(light.Sub, dark.Sub, t),
            LerpColor(light.Muted, dark.Muted, t),
            LerpColor(light.Stem, dark.Stem, t),
            LerpColor(light.Favorite, dark.Favorite, t),
            LerpColor(light.AuraBase, dark.AuraBase, t));
    }

    private static SKColor LerpColor(SKColor a, SKColor b, float t) => new(
        (byte)(a.Red + (b.Red - a.Red) * t),
        (byte)(a.Green + (b.Green - a.Green) * t),
        (byte)(a.Blue + (b.Blue - a.Blue) * t),
        (byte)(a.Alpha + (b.Alpha - a.Alpha) * t));
}
