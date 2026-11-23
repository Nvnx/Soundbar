using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace Soundbar.Shell;

/// <summary>Reads the Windows light/dark + accent settings and publishes them as brush resources.</summary>
internal static class ThemeService
{
    private const string Personalize = @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";
    private const string AccentKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent";

    /// <summary>"Windows mode": taskbar, tray and flyouts.</summary>
    public static bool SystemLight => ReadDword(Personalize, "SystemUsesLightTheme", 1) == 1;

    /// <summary>"App mode": regular windows.</summary>
    public static bool AppsLight => ReadDword(Personalize, "AppsUseLightTheme", 1) == 1;

    public static bool TransparencyEnabled => ReadDword(Personalize, "EnableTransparency", 1) == 1;

    /// <summary>The accent shade Windows uses for controls on the given theme.</summary>
    public static Color Accent(bool light)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(AccentKey);
            if (key?.GetValue("AccentPalette") is byte[] palette && palette.Length >= 32)
            {
                // Eight RGBA entries, lightest to darkest: light controls use Dark1, dark ones Light2.
                int i = (light ? 4 : 1) * 4;
                return Color.FromRgb(palette[i], palette[i + 1], palette[i + 2]);
            }
        }
        catch { }
        return light ? Color.FromRgb(0x00, 0x5F, 0xB8) : Color.FromRgb(0x60, 0xCD, 0xFF);
    }

    /// <summary>
    /// Sets the theme brushes in a resource dictionary. <paramref name="translucent"/> thins the
    /// surface so an acrylic backdrop shows through.
    /// </summary>
    public static void Apply(ResourceDictionary resources, bool light, bool translucent = false)
    {
        Color accent = Accent(light);
        void Put(string key, string color) => PutColor(key, (Color)ColorConverter.ConvertFromString(color));
        void PutColor(string key, Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            resources["Brush." + key] = brush;
        }

        PutColor("Accent", accent);
        if (light)
        {
            Put("Surface", translucent ? "#73F3F3F3" : "#FFF3F3F3");
            Put("Window", "#FFF3F3F3");
            Put("Menu", "#FFF9F9F9");
            Put("Card", "#B3FFFFFF");
            Put("Footer", "#0A000000");
            Put("Stroke", "#1F000000");
            Put("Divider", "#14000000");
            Put("Text", "#E4000000");
            Put("TextSecondary", "#9E000000");
            Put("TextTertiary", "#72000000");
            Put("Hover", "#0B000000");
            Put("Pressed", "#07000000");
            Put("Control", "#B3FFFFFF");
            Put("ControlStroke", "#72000000");
            Put("SliderTrack", "#38000000");
            Put("SliderMuted", "#72000000");
            Put("Thumb", "#FFFFFFFF");
            Put("ThumbStroke", "#29000000");
            Put("Peak", "#73FFFFFF");
            Put("OnAccent", "#FFFFFFFF");
            Put("ScrollThumb", "#72000000");
            Put("Alert", "#FFC42B1C");
        }
        else
        {
            Put("Surface", translucent ? "#73202020" : "#FF202020");
            Put("Window", "#FF202020");
            Put("Menu", "#FF2C2C2C");
            Put("Card", "#0DFFFFFF");
            Put("Footer", "#14000000");
            Put("Stroke", "#24FFFFFF");
            Put("Divider", "#15FFFFFF");
            Put("Text", "#FFFFFFFF");
            Put("TextSecondary", "#C5FFFFFF");
            Put("TextTertiary", "#87FFFFFF");
            Put("Hover", "#0FFFFFFF");
            Put("Pressed", "#0AFFFFFF");
            Put("Control", "#0FFFFFFF");
            Put("ControlStroke", "#8BFFFFFF");
            Put("SliderTrack", "#3DFFFFFF");
            Put("SliderMuted", "#8BFFFFFF");
            Put("Thumb", "#FF454545");
            Put("ThumbStroke", "#33000000");
            Put("Peak", "#80FFFFFF");
            Put("OnAccent", "#FF000000");
            Put("ScrollThumb", "#8BFFFFFF");
            Put("Alert", "#FFFF99A4");
        }
    }

    /// <summary>Acrylic tint (0xAABBGGRR) matching <see cref="Apply"/>'s surface.</summary>
    public static uint AcrylicTint(bool light) => light ? 0x99F3F3F3u : 0x99202020u;

    private static int ReadDword(string keyPath, string name, int fallback)
    {
        try
        {
            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(keyPath);
            return key?.GetValue(name) is int value ? value : fallback;
        }
        catch
        {
            return fallback;
        }
    }
}
