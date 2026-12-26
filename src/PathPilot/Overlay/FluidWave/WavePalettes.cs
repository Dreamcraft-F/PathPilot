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
            Line0:    new SKColor(241, 245, 249, 192),
            Line1:    new SKColor(203, 213, 225, 88),
            Line2:    new SKColor(148, 163, 184, 46),
            Glow:     new SKColor(226, 232, 240, 74),
            Accent:   new SKColor(248, 250, 252, 255),
            Sub:      new SKColor(226, 232, 240, 194),
            Muted:    new SKColor(203, 213, 225, 134),
            Stem:     new SKColor(226, 232, 240, 68),
            Favorite: new SKColor(251, 191, 36, 255),
            AuraBase: new SKColor(11, 13, 19, 255)),

        (WavePaletteKind.MoonSilver, false) => new WavePalette(
            Line0:    new SKColor(30, 41, 59, 190),
            Line1:    new SKColor(71, 85, 105, 88),
            Line2:    new SKColor(100, 116, 139, 46),
            Glow:     new SKColor(15, 23, 42, 38),
            Accent:   new SKColor(15, 23, 42, 255),
            Sub:      new SKColor(30, 41, 59, 200),
            Muted:    new SKColor(51, 65, 85, 138),
            Stem:     new SKColor(30, 41, 59, 60),
            Favorite: new SKColor(217, 119, 6, 255),
            AuraBase: new SKColor(248, 247, 243, 255)),

        (WavePaletteKind.CyanMist, true) => new WavePalette(
            Line0:    new SKColor(186, 230, 253, 200),
            Line1:    new SKColor(125, 211, 252, 88),
            Line2:    new SKColor(56, 189, 248, 42),
            Glow:     new SKColor(125, 211, 252, 78),
            Accent:   new SKColor(224, 242, 254, 255),
            Sub:      new SKColor(186, 230, 253, 196),
            Muted:    new SKColor(186, 230, 253, 134),
            Stem:     new SKColor(125, 211, 252, 72),
            Favorite: new SKColor(252, 211, 77, 255),
            AuraBase: new SKColor(9, 14, 24, 255)),

        (WavePaletteKind.CyanMist, false) => new WavePalette(
            Line0:    new SKColor(14, 116, 144, 190),
            Line1:    new SKColor(8, 145, 178, 84),
            Line2:    new SKColor(6, 182, 212, 44),
            Glow:     new SKColor(14, 116, 144, 42),
            Accent:   new SKColor(12, 74, 110, 255),
            Sub:      new SKColor(12, 74, 110, 202),
            Muted:    new SKColor(14, 116, 144, 140),
            Stem:     new SKColor(14, 116, 144, 62),
            Favorite: new SKColor(217, 119, 6, 255),
            AuraBase: new SKColor(244, 247, 249, 255)),

        (WavePaletteKind.WarmSand, true) => new WavePalette(
            Line0:    new SKColor(245, 222, 192, 200),
            Line1:    new SKColor(214, 185, 148, 92),
            Line2:    new SKColor(168, 142, 110, 46),
            Glow:     new SKColor(245, 222, 192, 62),
            Accent:   new SKColor(254, 243, 199, 255),
            Sub:      new SKColor(245, 222, 192, 196),
            Muted:    new SKColor(245, 222, 192, 134),
            Stem:     new SKColor(245, 222, 192, 68),
            Favorite: new SKColor(251, 191, 36, 255),
            AuraBase: new SKColor(16, 14, 12, 255)),

        _ => new WavePalette(
            Line0:    new SKColor(68, 54, 42, 196),
            Line1:    new SKColor(120, 96, 76, 88),
            Line2:    new SKColor(168, 142, 118, 46),
            Glow:     new SKColor(87, 67, 50, 36),
            Accent:   new SKColor(41, 32, 24, 255),
            Sub:      new SKColor(68, 54, 42, 204),
            Muted:    new SKColor(87, 67, 50, 144),
            Stem:     new SKColor(68, 54, 42, 58),
            Favorite: new SKColor(180, 83, 9, 255),
            AuraBase: new SKColor(247, 244, 238, 255))
    };
}
