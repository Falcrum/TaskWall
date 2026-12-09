using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;

namespace TaskWall;

/// <summary>
/// The themes. Glass ("dark", the XAML default of Theme.xaml): dark tint over the blurred wallpaper. Light ("light", or "auto"
/// on a light wallpaper): the same glass, light. Dark ("studio", in the style of Shader Studio): flat graphite panels with fine
/// lines, no wallpaper behind them, small corners. Light and dark replace the shared brushes at start-up, before any window is
/// built (changing the theme restarts the app, like the language). Code that draws translucent overlays uses <see cref="Ink"/>
/// – white on the dark themes, graphite on the light one.
/// </summary>
static class Th
{
    public static bool Light { get; private set; }

    /// <summary>The flat dark theme ("studio"): opaque surfaces, no blurred wallpaper, no glow, corners of at most 8 px.</summary>
    public static bool Studio { get; private set; }

    /// <summary>Overlay colour: white with alpha on dark, near-black with alpha on light.</summary>
    public static Color Ink(byte a) => Light ? Color.FromArgb((byte)(a * 0.9), 0x10, 0x14, 0x1C) : Color.FromArgb(a, 255, 255, 255);

    /// <summary>Solid panel colour (toasts, cards, the backlog drawer).</summary>
    public static Color Panel(byte a) => Light ? Color.FromArgb(a, 0xF7, 0xF8, 0xFA) : Studio ? Color.FromArgb(a, 0x1A, 0x1A, 0x1B) : Color.FromArgb(a, 0x16, 0x19, 0x21);

    /// <summary>Tint over the blurred wallpaper (the glass); in the dark theme the surface itself.</summary>
    public static Color Glass(byte a) => Light ? Color.FromArgb(a, 0xF4, 0xF5, 0xF8) : Studio ? Color.FromArgb(a, 0x13, 0x13, 0x14) : Color.FromArgb(a, 0x08, 0x09, 0x0D);

    /// <summary>The corners of the glass windows: the dark theme's are small, like the panels of Shader Studio.</summary>
    public static double Corner(double radius) => Studio ? System.Math.Min(radius, 8) : radius;

    /// <summary>"dark" (Glass), "studio" (Dark), "light" or "auto" (light wallpaper → light theme).</summary>
    public static void Apply(ResourceDictionary res, string setting)
    {
        Light = setting == "light" || (setting == "auto" && WallpaperIsLight());
        Studio = setting == "studio";
        SetColors(res);
        // the text brushes stay the very same objects for the app's life (every window takes them), so that Readable can retune
        // them in place when the wallpaper changes: never frozen, their designed colours kept
        var d = res.MergedDictionaries[0];
        foreach (var key in TextKeys)
        {
            if (d[key] is SolidColorBrush { IsFrozen: true } frozen) d[key] = frozen.Clone();
            Designed[key] = ((SolidColorBrush)d[key]).Color;
        }
    }

    static void SetColors(ResourceDictionary res)
    {
        if (!Light && !Studio) return;
        // a fresh colour dictionary in place of Colors.xaml (the first merged one): the styles of Theme.xaml
        // and all windows take their brushes from it, since nothing has been built yet
        var colors = new ResourceDictionary();
        void Set(string key, string color) => colors[key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        if (Studio)
        {
            // neutral greys without a blue cast, lines finer and clearer than on the glass, opaque menus and dialogs
            Set("Fg", "#E4E4E4");
            Set("FgDim", "#A0A0A0");
            Set("FgFaint", "#6E6E6E");
            Set("Line", "#24FFFFFF");
            Set("Hover", "#12FFFFFF");
            Set("Field", "#FF1C1C1D");
            Set("FieldBorder", "#FF2E2E30");
            Set("MenuBg", "#FF1B1B1C");
            Set("DialogBg", "#FF161617");
            Set("CardBg", "#FF1E1E1F");
            Set("MenuBorder", "#FF2E2E30");
            Set("InkSoft", "#1CFFFFFF");
            Set("InkMid", "#36FFFFFF");
            Set("InkLine", "#5CFFFFFF");
            Set("InkHi", "#A0FFFFFF");
            res.MergedDictionaries[0] = colors;
            return;
        }
        Set("Fg", "#1D222C");
        Set("FgDim", "#4A5162");
        Set("FgFaint", "#79808F");
        Set("Line", "#2E10141C"); // day lines a bit stronger: on a light wallpaper the faint ones vanish
        Set("Hover", "#1410141C");
        Set("Field", "#0F10141C");
        Set("FieldBorder", "#2E10141C");
        Set("MenuBg", "#F5F7F8FA");
        Set("DialogBg", "#FFF3F4F7");
        Set("CardBg", "#FFFFFFFF");
        Set("MenuBorder", "#2410141C");
        Set("InkSoft", "#1C10141C");
        Set("InkMid", "#3310141C");
        Set("InkLine", "#5C10141C");
        Set("InkHi", "#9910141C");
        res.MergedDictionaries[0] = colors;
    }

    static bool WallpaperIsLight()
    {
        try
        {
            var mon = Monitors.Pick(App.Settings.Monitor);
            return Wallpaper.Luminance(Wallpaper.Resolve(mon), mon.Work) is > 0.6;
        }
        catch { return false; }
    }

    // ---------- readable text on the glass ----------

    static readonly string[] TextKeys = { "Fg", "FgDim", "FgFaint" };
    /// <summary>The text colours as the theme designs them (before <see cref="Readable"/> retuned them).</summary>
    static readonly Dictionary<string, Color> Designed = new();

    /// <summary>
    /// Keeps the text readable on the glass over a bright (on the light theme: a dark) wallpaper. <paramref name="behind"/> is the
    /// average colour of the wallpaper under the board (null: nothing shows through – an opaque surface, no blur – and the designed
    /// colours come back). The effective background is the tint over it. First the tint gets denser, up to a limit, until the
    /// main and the dim text read well; then each text colour that still falls short moves towards white or black (whichever
    /// reads better) until it does: about 4.5:1 for normal text (7:1 for the main text), the faint text no stronger than the
    /// theme draws it on an ordinary wallpaper – so on a wallpaper of the kind the theme was made for nothing changes.
    /// The shared brushes change in place, so every window follows at once. Returns the tint's alpha to use.
    /// </summary>
    public static byte Readable(ResourceDictionary res, byte tint, Color? behind)
    {
        var d = res.MergedDictionaries[0];
        var brushes = TextKeys.Select(k => (Key: k, Brush: d[k] as SolidColorBrush)).Where(x => x.Brush is { IsFrozen: false } && Designed.ContainsKey(x.Key)).ToList();
        if (behind is not { } wall)
        {
            foreach (var (k, b) in brushes) b!.Color = Designed[k];
            return tint;
        }
        // what the theme was made for: its usual tint over an ordinary wallpaper (dark for the dark themes, light for the light one)
        var usual = Over(Glass(0x6B), Light ? Color.FromRgb(0xC8, 0xCC, 0xD4) : Color.FromRgb(0x2A, 0x30, 0x3C));
        double Target(string k) => Math.Min(k == "Fg" ? 7 : 4.5, Contrast(Designed[k], usual));
        bool Reads(Color bg, params string[] keys) => keys.All(k => !Designed.ContainsKey(k) || Contrast(Designed[k], bg) >= Target(k) - 0.05);

        // 1) a denser tint, at most a quarter more of it and never quite opaque: the glass stays glass
        byte cap = (byte)Math.Max(tint, Math.Min(tint + 0x40, Light ? 0xD8 : 0xD0));
        byte a = tint;
        while (a < cap && !Reads(Over(Glass(a), wall), "Fg", "FgDim")) a = (byte)Math.Min(cap, a + 4);
        var bgEff = Over(Glass(a), wall);
        // 2) each text colour that still reads too weakly: towards white or black, whichever stands out more on this background
        foreach (var (k, b) in brushes)
        {
            var c = Designed[k];
            double target = Target(k);
            if (Contrast(c, bgEff) < target)
            {
                var extreme = Contrast(Colors.White, bgEff) >= Contrast(Colors.Black, bgEff) ? Colors.White : Colors.Black;
                for (double t = 0.05; t <= 1.0001 && Contrast(c, bgEff) < target; t += 0.05) c = Mix(Designed[k], extreme, t);
            }
            if (b!.Color != c) b.Color = c;
        }
        return a;
    }

    /// <summary>WCAG relative luminance of an sRGB colour (0 black … 1 white).</summary>
    public static double RelLuminance(Color c)
    {
        static double Lin(byte v) { double s = v / 255.0; return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * Lin(c.R) + 0.7152 * Lin(c.G) + 0.0722 * Lin(c.B);
    }

    /// <summary>WCAG contrast ratio of two colours (1 … 21; 4.5 is the usual minimum for normal text).</summary>
    public static double Contrast(Color a, Color b)
    {
        double x = RelLuminance(a), y = RelLuminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }

    /// <summary><paramref name="top"/> (with its alpha) over the opaque <paramref name="under"/>.</summary>
    static Color Over(Color top, Color under)
    {
        double k = top.A / 255.0;
        byte M(byte t, byte u) => (byte)Math.Round(t * k + u * (1 - k));
        return Color.FromRgb(M(top.R, under.R), M(top.G, under.G), M(top.B, under.B));
    }

    static Color Mix(Color a, Color b, double t)
    {
        byte M(byte x, byte y) => (byte)Math.Round(x + (y - x) * t);
        return Color.FromArgb(a.A, M(a.R, b.R), M(a.G, b.G), M(a.B, b.B));
    }
}
