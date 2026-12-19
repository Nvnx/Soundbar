using System.IO;
using System.Text.Json;

namespace Soundbar.Shell;

internal sealed class AppSettings
{
    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Soundbar", "settings.json");

    /// <summary>Flyout shows every playback device instead of only the default one.</summary>
    public bool Expanded { get; set; }

    /// <summary>Scrolling over the tray icon changes the default device volume.</summary>
    public bool ScrollOnTrayIcon { get; set; } = true;

    /// <summary>Middle-clicking the tray icon mutes the default device.</summary>
    public bool MiddleClickMute { get; set; } = true;

    /// <summary>Cover the built-in Windows volume icon with Soundbar's own (see TaskbarCover).</summary>
    public bool ReplaceWindowsIcon { get; set; }

    /// <summary>Draw the stock Windows volume glyph as Soundbar's icon instead of its own mark.</summary>
    public bool UseWindowsIcon { get; set; }

    /// <summary>Look for a new release on GitHub after starting and once a day.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>The first-run "start with Windows?" question has been answered.</summary>
    public bool StartupPromptAnswered { get; set; }

    /// <summary>MOD_* flags and virtual key of the open-flyout shortcut; 0 key means none.</summary>
    public int HotkeyModifiers { get; set; }
    public int HotkeyKey { get; set; }

    /// <summary>Same, for the shortcut that mutes the default microphone.</summary>
    public int MicHotkeyModifiers { get; set; }
    public int MicHotkeyKey { get; set; }

    /// <summary>Apps the user chose to leave out of the mixer (see <see cref="Shell.HiddenApps"/>).</summary>
    public List<HiddenApp> HiddenApps { get; set; } = new();

    /// <summary>Device ids in the user's order, playback and recording mixed (see <see cref="DeviceLayout"/>).</summary>
    public List<string> DeviceOrder { get; set; } = new();

    /// <summary>Devices left out of Soundbar's lists.</summary>
    public List<HiddenDevice> HiddenDevices { get; set; } = new();

    /// <summary>Locked volumes and shortcuts per app (see <see cref="Shell.AppPrefs"/>).</summary>
    public List<AppPref> AppPrefs { get; set; } = new();

    /// <summary>Saved sets of default devices and app levels (see <see cref="Features.ProfileManager"/>).</summary>
    public bool ProfilesEnabled { get; set; }
    public List<Features.AudioProfile> Profiles { get; set; } = new();

    /// <summary>What happens when a chosen device connects (see <see cref="Features.DeviceRuleManager"/>).</summary>
    public bool DeviceRulesEnabled { get; set; }
    public List<Features.DeviceRule> DeviceRules { get; set; } = new();

    /// <summary>Lowering other apps while a call app makes sound (see <see cref="Features.Ducking"/>).</summary>
    public bool DuckingEnabled { get; set; }

    /// <summary>Ducked apps play at this percentage of their own volume.</summary>
    public int DuckLevel { get; set; } = 30;

    /// <summary>
    /// How loud a trigger app has to be to start ducking, 0..100 over -60..0 dB
    /// (see <see cref="Features.Ducking.ToScale"/>). The default is about -40 dB.
    /// </summary>
    public int DuckThreshold { get; set; } = 33;

    /// <summary>Known call apps (Discord, Teams, Zoom...) trigger ducking.</summary>
    public bool DuckOnCallApps { get; set; } = true;

    /// <summary>More apps that trigger ducking.</summary>
    public List<Features.AppRef> DuckTriggers { get; set; } = new();

    /// <summary>The apps that get lowered; empty means every app that is not a trigger.</summary>
    public List<Features.AppRef> DuckedApps { get; set; } = new();

    public static string DataFolder => Path.GetDirectoryName(FilePath)!;

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch
        {
            // Corrupt settings fall back to defaults.
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
        }
    }
}
