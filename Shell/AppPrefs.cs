using System.Windows.Threading;

namespace Soundbar.Shell;

/// <summary>What a per-app shortcut does.</summary>
internal enum AppShortcut { VolumeDown, VolumeUp, Mute }

/// <summary>Per-app choices kept across runs: a locked volume and shortcuts.</summary>
internal sealed class AppPref
{
    /// <summary>The app's <see cref="Audio.AppIdentity.Key"/>.</summary>
    public string Key { get; set; } = "";

    /// <summary>Its name when last seen, for the settings page.</summary>
    public string Name { get; set; } = "";

    /// <summary>The level the app is held at, or null when it is not locked.</summary>
    public int? LockedVolume { get; set; }

    /// <summary>MOD_* flags and virtual key of each shortcut; 0 key means none.</summary>
    public int DownModifiers { get; set; }
    public int DownKey { get; set; }
    public int UpModifiers { get; set; }
    public int UpKey { get; set; }
    public int MuteModifiers { get; set; }
    public int MuteKey { get; set; }

    public (int Modifiers, int Key) GetShortcut(AppShortcut kind) => kind switch
    {
        AppShortcut.VolumeDown => (DownModifiers, DownKey),
        AppShortcut.VolumeUp => (UpModifiers, UpKey),
        _ => (MuteModifiers, MuteKey),
    };

    public void SetShortcut(AppShortcut kind, int modifiers, int key)
    {
        switch (kind)
        {
            case AppShortcut.VolumeDown: (DownModifiers, DownKey) = (modifiers, key); break;
            case AppShortcut.VolumeUp: (UpModifiers, UpKey) = (modifiers, key); break;
            default: (MuteModifiers, MuteKey) = (modifiers, key); break;
        }
    }

    public bool HasShortcuts => DownKey != 0 || UpKey != 0 || MuteKey != 0;
}

/// <summary>The per-app choices in settings. UI thread only.</summary>
internal static class AppPrefs
{
    private static AppSettings? _settings;
    private static DispatcherTimer? _saveTimer;

    /// <summary>A lock was set, moved or removed.</summary>
    public static event Action? LockChanged;

    public static void Attach(AppSettings settings) => _settings = settings;

    public static IReadOnlyList<AppPref> All => _settings?.AppPrefs ?? (IReadOnlyList<AppPref>)Array.Empty<AppPref>();

    /// <summary>False for apps known only by process id: that would not match the next time they run.</summary>
    public static bool CanKeep(string key) => HiddenApps.CanHide(key);

    public static AppPref? Find(string key) =>
        All.FirstOrDefault(p => string.Equals(p.Key, key, StringComparison.OrdinalIgnoreCase));

    public static AppPref GetOrAdd(string key, string name)
    {
        AppPref? pref = Find(key);
        if (pref == null)
        {
            pref = new AppPref { Key = key, Name = name };
            _settings?.AppPrefs.Add(pref);
        }
        else
        {
            pref.Name = name;
        }
        return pref;
    }

    public static int? LockedVolume(string key) => Find(key)?.LockedVolume;

    /// <param name="volume">The level to hold, or null to unlock.</param>
    public static void SetLock(string key, string name, int? volume)
    {
        if (!CanKeep(key)) return;
        AppPref pref = GetOrAdd(key, name);
        if (pref.LockedVolume == volume) return;
        pref.LockedVolume = volume;
        Prune();
        // Dragging a locked app's slider moves the lock with it: write once it settles.
        SaveSoon();
        LockChanged?.Invoke();
    }

    /// <summary>Drops entries that no longer hold anything.</summary>
    public static void Prune() => _settings?.AppPrefs.RemoveAll(p => p.LockedVolume == null && !p.HasShortcuts);

    private static void SaveSoon()
    {
        if (_saveTimer == null)
        {
            _saveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
            _saveTimer.Tick += (_, _) =>
            {
                _saveTimer.Stop();
                _settings?.Save();
            };
        }
        _saveTimer.Stop();
        _saveTimer.Start();
    }
}
