using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace DFHarmonica.Theme;

public enum AppThemeMode { System, Light, Dark }

/// <summary>配色主題：強調色與四個音區的方塊顏色（低、中、高、高高）。</summary>
public sealed record ThemePalette(string Key, string Name, Color Accent, Color[] Registers);

/// <summary>套用後的完整色票，主介面與懸浮窗共用。</summary>
public sealed record ThemeColors(
    bool IsDark,
    Color Background,
    Color Sidebar,
    Color Card,
    Color Control,
    Color Line,
    Color Text,
    Color Muted,
    Color Accent,
    Color AccentHover,
    Color AccentSoft,
    Color OnAccent,
    Color[] Registers,
    Color OutOfRange);

/// <summary>
/// 管理淺色/深色模式與配色主題。色票寫進 Application.Resources，XAML 以 DynamicResource 取用，
/// 懸浮窗則直接讀 <see cref="Current"/>。
/// </summary>
public static class ThemeManager
{
    public static readonly ThemePalette[] Palettes =
    {
        new("Terracotta", "陶土", Rgb(0xD9, 0x77, 0x57),
            new[] { Rgb(0xE0, 0xA4, 0x58), Rgb(0xD9, 0x77, 0x57), Rgb(0x6A, 0x9B, 0xCC), Rgb(0x9B, 0x87, 0xC4) }),
        new("Ocean", "海洋", Rgb(0x3B, 0x82, 0xC4),
            new[] { Rgb(0x4F, 0xB3, 0xA9), Rgb(0x3B, 0x82, 0xC4), Rgb(0x6C, 0x6F, 0xD1), Rgb(0xB0, 0x6A, 0xB3) }),
        new("Forest", "森林", Rgb(0x5E, 0x8C, 0x61),
            new[] { Rgb(0xC8, 0xA9, 0x51), Rgb(0x5E, 0x8C, 0x61), Rgb(0x4C, 0x8D, 0xAE), Rgb(0x8E, 0x7C, 0xC3) }),
        new("Lavender", "薰衣草", Rgb(0x8B, 0x7F, 0xD1),
            new[] { Rgb(0xE3, 0x9B, 0x7B), Rgb(0x8B, 0x7F, 0xD1), Rgb(0x5A, 0xA5, 0xC8), Rgb(0xD4, 0x7F, 0xA6) }),
    };

    public static ThemeColors Current { get; private set; } = Build(false, Palettes[0]);
    public static AppThemeMode Mode { get; private set; } = AppThemeMode.System;
    public static ThemePalette Palette { get; private set; } = Palettes[0];

    public static event Action? Changed;

    /// <summary>主介面有背景圖時為 true：側欄與卡片改成半透明，讓圖片透出來。</summary>
    public static bool Translucent { get; private set; }

    /// <summary>半透明模式下面板（側欄、卡片、控制項）的不透明度，0~1。</summary>
    public static double PanelOpacity { get; private set; } = 0.6;

    public static void SetTranslucent(bool translucent, double panelOpacity)
    {
        panelOpacity = Math.Clamp(panelOpacity, 0.05, 1);
        if (Translucent == translucent && Math.Abs(PanelOpacity - panelOpacity) < 0.001) return;
        Translucent = translucent;
        PanelOpacity = panelOpacity;
        WriteResources(Current);
        Changed?.Invoke();
    }

    public static void Apply(AppThemeMode mode, string paletteKey)
    {
        Mode = mode;
        Palette = Palettes.FirstOrDefault(p => p.Key == paletteKey) ?? Palettes[0];
        bool dark = mode switch
        {
            AppThemeMode.Dark => true,
            AppThemeMode.Light => false,
            _ => SystemPrefersDark(),
        };
        Current = Build(dark, Palette);
        WriteResources(Current);
        foreach (Window w in Application.Current.Windows)
            ApplyTitleBar(w);
        Changed?.Invoke();
    }

    private static ThemeColors Build(bool dark, ThemePalette p)
    {
        // 暖色中性底，參考 Claude 的米白／深炭配色
        return dark
            ? new ThemeColors(true,
                Background: Rgb(0x26, 0x26, 0x24), Sidebar: Rgb(0x1F, 0x1E, 0x1D), Card: Rgb(0x30, 0x30, 0x2E),
                Control: Rgb(0x3A, 0x39, 0x36), Line: Rgb(0x45, 0x44, 0x40), Text: Rgb(0xF5, 0xF4, 0xEE),
                Muted: Rgb(0xA6, 0xA3, 0x9A), Accent: p.Accent, AccentHover: Mix(p.Accent, Colors.White, 0.12),
                AccentSoft: Mix(Rgb(0x30, 0x30, 0x2E), p.Accent, 0.22), OnAccent: Colors.White,
                Registers: p.Registers, OutOfRange: Rgb(0x6B, 0x6A, 0x65))
            : new ThemeColors(false,
                Background: Rgb(0xFA, 0xF9, 0xF5), Sidebar: Rgb(0xF0, 0xEE, 0xE6), Card: Colors.White,
                Control: Rgb(0xF0, 0xEE, 0xE6), Line: Rgb(0xE5, 0xE2, 0xD8), Text: Rgb(0x1F, 0x1E, 0x1D),
                Muted: Rgb(0x6B, 0x6A, 0x65), Accent: p.Accent, AccentHover: Mix(p.Accent, Colors.Black, 0.10),
                AccentSoft: Mix(Colors.White, p.Accent, 0.14), OnAccent: Colors.White,
                Registers: p.Registers, OutOfRange: Rgb(0xA8, 0xA6, 0x9E));
    }

    private static void WriteResources(ThemeColors c)
    {
        var res = Application.Current.Resources;
        void Set(string key, Color color)
        {
            var b = new SolidColorBrush(color);
            b.Freeze();
            res[key] = b;
        }
        Set("BgBrush", c.Background);
        // 有背景圖時所有面板一起變透明；彈出的選單與提示維持不透明，避免文字疊在圖上看不清
        double p = Translucent ? PanelOpacity : 1;
        Set("SidebarBrush", WithAlpha(c.Sidebar, Translucent ? p * 0.85 : 1));
        Set("CardBrush", WithAlpha(c.Card, p));
        Set("PopupBrush", c.Card);
        // 半透明時控制項改用淡淡的白（深色）／黑（淺色）毛玻璃底，不論背後是什麼圖都看得出輪廓
        var ink = c.IsDark ? Colors.White : Colors.Black;
        Set("ControlBrush", Translucent ? WithAlpha(ink, c.IsDark ? 0.12 : 0.07) : c.Control);
        Set("ControlHoverBrush", Translucent
            ? WithAlpha(ink, c.IsDark ? 0.20 : 0.12)
            : Mix(c.Control, ink, 0.06));
        Set("LineBrush", c.Line);
        Set("TextBrush", c.Text);
        Set("MutedBrush", c.Muted);
        Set("AccentBrush", c.Accent);
        Set("AccentHoverBrush", c.AccentHover);
        Set("AccentSoftBrush", Translucent ? WithAlpha(c.Accent, 0.28) : c.AccentSoft);
        Set("OnAccentBrush", c.OnAccent);
        Set("DangerBrush", c.IsDark ? Rgb(0xF2, 0x8B, 0x82) : Rgb(0xB4, 0x3C, 0x30));
        Set("SuccessBrush", c.IsDark ? Rgb(0x8C, 0xC9, 0x8F) : Rgb(0x2E, 0x7D, 0x32));
        for (int i = 0; i < 4; i++) Set($"Reg{i}Brush", c.Registers[i]);
        Set("OutOfRangeBrush", c.OutOfRange);
    }

    private static bool SystemPrefersDark()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>讓 Windows 標題列跟著深淺色（Windows 11 另外套用標題列底色）。</summary>
    public static void ApplyTitleBar(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return;
        int dark = Current.IsDark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        var bg = Current.Background;
        int colorRef = bg.R | (bg.G << 8) | (bg.B << 16);
        DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref colorRef, sizeof(int));
    }

    public static Color Mix(Color a, Color b, double t) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * t), (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    public static Color WithAlpha(Color c, double alpha) =>
        Color.FromArgb((byte)Math.Clamp(alpha * 255, 0, 255), c.R, c.G, c.B);

    private static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_CAPTION_COLOR = 35;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
}
