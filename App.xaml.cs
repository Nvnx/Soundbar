using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using Soundbar.Audio;
using Soundbar.Features;
using Soundbar.Interop;
using Soundbar.Shell;
using Soundbar.UI;
using Soundbar.ViewModels;

namespace Soundbar;

public partial class App : Application
{
    private const int FlyoutHotkeyId = 1, MicHotkeyId = 2;
    private const int TrayWheelStep = 1;
    private const int FirstAppHotkeyId = 100;
    private const int FirstProfileHotkeyId = 1000;
    private const int AppHotkeyStep = 2;     // volume change per press of an app's shortcut

    private Mutex? _mutex;
    private AppSettings _settings = null!;
    private AudioService _audio = null!;   // playback: also drives the tray icon
    private AudioService _inputs = null!;  // microphones and other recording devices
    private TrayIcon _tray = null!;
    private FlyoutWindow _flyout = null!;
    private TaskbarCover? _cover;
    private Toast? _toast;
    // Registered app shortcuts: hotkey id -> app key and what it does.
    private readonly Dictionary<int, (string Key, AppShortcut Kind)> _appHotkeys = new();
    // Registered profile shortcuts: hotkey id -> profile.
    private readonly Dictionary<int, AudioProfile> _profileHotkeys = new();
    private AppTracker _apps = null!;
    private Ducking? _ducking;

    internal ProfileManager Profiles { get; private set; } = null!;
    internal DeviceRuleManager DeviceRules { get; private set; } = null!;
    internal Ducking Ducking => _ducking!;
    internal AppTracker Apps => _apps;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mutex = new Mutex(true, @"Local\Soundbar.SingleInstance", out bool isFirstInstance);
        // After an update the new exe starts while the old copy is still closing: wait for it.
        if (!isFirstInstance && e.Args.Contains(RestartedSwitch)) isFirstInstance = WaitForPreviousCopy(_mutex);
        if (!isFirstInstance)
        {
            _mutex.Dispose();
            _mutex = null;
            Shutdown();
            return;
        }

        ListenForExitRequest();

        DispatcherUnhandledException += (_, args) =>
        {
            Log.Error("Unhandled", args.Exception);
            args.Handled = true;
        };

        ThemeService.Apply(Resources, ThemeService.AppsLight);
        _settings = AppSettings.Load();
        HiddenApps.Attach(_settings);
        AppPrefs.Attach(_settings);
        DeviceLayout.Attach(_settings);
        _audio = new AudioService(Dispatcher, DataFlow.Render);
        _inputs = new AudioService(Dispatcher, DataFlow.Capture);
        _apps = new AppTracker(_audio, Dispatcher);
        Profiles = new ProfileManager(_audio, _inputs, _apps, _settings);
        DeviceRules = new DeviceRuleManager(_audio, _apps, _settings);
        _ducking = new Ducking(_apps, _settings, Dispatcher);

        var viewModel = new FlyoutViewModel(_audio, _inputs, _settings);
        _flyout = new FlyoutWindow(viewModel, _settings);

        _tray = new TrayIcon { WheelEnabled = _settings.ScrollOnTrayIcon };
        _tray.Click += _flyout.ToggleFromTray;
        _tray.MenuRequested += ShowTrayMenu;
        _tray.MiddleClick += MiddleClickMute;
        _tray.Wheel += StepVolume;
        _tray.HotKey += id =>
        {
            if (id == FlyoutHotkeyId) _flyout.Toggle();
            else if (id == MicHotkeyId) ToggleMicMute();
            else if (_appHotkeys.TryGetValue(id, out var target)) RunAppHotkey(target.Key, target.Kind);
            else if (_profileHotkeys.TryGetValue(id, out AudioProfile? profile)) SwitchProfile(profile);
        };
        _tray.AppearanceChanged += OnAppearanceChanged;

        _audio.DefaultStateChanged += UpdateTray;
        _audio.Changed += UpdateSavedDeviceNames;
        _inputs.Changed += UpdateSavedDeviceNames;
        UpdateTray();
        ApplyHotkey();
        ApplyMicHotkey();
        ApplyAppHotkeys();
        ApplyProfileHotkeys();
        ApplyCoverSetting();

        PinTrayIcon();

        UpdateService.RemoveLeftovers();
        ScheduleUpdateCheck(UpdateFirstCheck);

        // Command-line switches: --open shows the flyout, --pin keeps it open, --settings opens settings.
        if (e.Args.Contains("--pin")) _flyout.Pinned = true;
        if (e.Args.Contains("--open")) _flyout.ShowFlyout();
        if (e.Args.Contains("--settings")) _flyout.ShowSettings();

        // First ever start: ask once whether to launch at sign-in.
        if (!_settings.StartupPromptAnswered)
        {
            if (StartupRegistration.IsEnabled)
            {
                _settings.StartupPromptAnswered = true;
                _settings.Save();
            }
            else
            {
                _flyout.ShowStartupPrompt();
            }
        }
    }

    // Explorer creates its record for a new tray icon a moment after the icon is added,
    // so retry briefly until it exists.
    private void PinTrayIcon()
    {
        int attempts = 0;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (_, _) =>
        {
            if (_tray.PinToTaskbar() || ++attempts >= 10) timer.Stop();
        };
        timer.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_mutex != null)
        {
            Native.UnregisterHotKey(_tray.Handle, FlyoutHotkeyId);
            Native.UnregisterHotKey(_tray.Handle, MicHotkeyId);
            UnregisterAppHotkeys();
            UnregisterProfileHotkeys();
            _exitRequestWait?.Unregister(null);
            _exitRequest?.Dispose();
            _ducking?.Dispose();
            _tray.Dispose();
            _audio.Dispose();
            _inputs.Dispose();
            // Let go of it now, so a copy started by an update can take over straight away.
            try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
            _mutex.Dispose();
        }
        base.OnExit(e);
    }

    /// <summary>
    /// Signalled by the setup (and the uninstaller) to close Soundbar the way its tray Exit does,
    /// instead of killing it, so its tray icon and the cover over the Windows volume icon go away.
    /// </summary>
    private const string ExitEventName = @"Local\Soundbar.Exit";

    private EventWaitHandle? _exitRequest;
    private RegisteredWaitHandle? _exitRequestWait;

    private void ListenForExitRequest()
    {
        try
        {
            _exitRequest = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
            _exitRequestWait = ThreadPool.RegisterWaitForSingleObject(_exitRequest, (_, _) =>
                Dispatcher.InvokeAsync(() =>
                {
                    Log.Info("Exit", "Asked to exit by the setup");
                    Shutdown();
                }), null, Timeout.Infinite, executeOnlyOnce: true);
        }
        catch (Exception ex)
        {
            Log.Error("Listening for the setup's exit request", ex);
        }
    }

    /// <summary>Registers the open-flyout shortcut from settings. Returns false if it is taken.</summary>
    internal bool ApplyHotkey() => RegisterHotkey(FlyoutHotkeyId, _settings.HotkeyModifiers, _settings.HotkeyKey);

    /// <summary>Same, for the mute-microphone shortcut.</summary>
    internal bool ApplyMicHotkey() => RegisterHotkey(MicHotkeyId, _settings.MicHotkeyModifiers, _settings.MicHotkeyKey);

    /// <summary>
    /// Registers every app's shortcuts from settings. Returns the ones that could not be
    /// registered (taken by another program, or used twice).
    /// </summary>
    internal HashSet<(string Key, AppShortcut Kind)> ApplyAppHotkeys()
    {
        UnregisterAppHotkeys();
        var failed = new HashSet<(string, AppShortcut)>();
        int id = FirstAppHotkeyId;
        foreach (AppPref pref in AppPrefs.All)
        {
            foreach (AppShortcut kind in Enum.GetValues<AppShortcut>())
            {
                (int modifiers, int key) = pref.GetShortcut(kind);
                if (key == 0) continue;
                // Holding a volume key keeps stepping; mute fires once per press.
                if (RegisterHotkey(id, modifiers, key, repeat: kind != AppShortcut.Mute))
                    _appHotkeys[id++] = (pref.Key, kind);
                else
                    failed.Add((pref.Key, kind));
            }
        }
        return failed;
    }

    /// <summary>
    /// Registers the profile shortcuts (only while profiles are on). Returns the profiles whose
    /// shortcut could not be registered.
    /// </summary>
    internal HashSet<AudioProfile> ApplyProfileHotkeys()
    {
        UnregisterProfileHotkeys();
        var failed = new HashSet<AudioProfile>();
        if (!_settings.ProfilesEnabled) return failed;
        int id = FirstProfileHotkeyId;
        foreach (AudioProfile profile in _settings.Profiles)
        {
            if (profile.HotkeyKey == 0) continue;
            if (RegisterHotkey(id, profile.HotkeyModifiers, profile.HotkeyKey)) _profileHotkeys[id++] = profile;
            else failed.Add(profile);
        }
        return failed;
    }

    private void UnregisterProfileHotkeys()
    {
        foreach (int id in _profileHotkeys.Keys) Native.UnregisterHotKey(_tray.Handle, id);
        _profileHotkeys.Clear();
    }

    /// <summary>Switches to a profile and says so, since the flyout is usually closed.</summary>
    internal void SwitchProfile(AudioProfile profile)
    {
        if (!_settings.ProfilesEnabled) return;
        Profiles.Apply(profile);
        _toast ??= new Toast();
        _toast.Show("", false, profile.Name, "Profile on");
    }

    private void UnregisterAppHotkeys()
    {
        foreach (int id in _appHotkeys.Keys) Native.UnregisterHotKey(_tray.Handle, id);
        _appHotkeys.Clear();
    }

    /// <summary>Lets go of every shortcut while one is being recorded in settings.</summary>
    internal void SuspendHotkeys()
    {
        Native.UnregisterHotKey(_tray.Handle, FlyoutHotkeyId);
        Native.UnregisterHotKey(_tray.Handle, MicHotkeyId);
        UnregisterAppHotkeys();
        UnregisterProfileHotkeys();
    }

    private bool RegisterHotkey(int id, int modifiers, int key, bool repeat = false)
    {
        Native.UnregisterHotKey(_tray.Handle, id);
        if (key == 0) return true;
        const uint noRepeat = 0x4000;
        return Native.RegisterHotKey(_tray.Handle, id, (uint)modifiers | (repeat ? 0 : noRepeat), (uint)key);
    }

    /// <summary>
    /// One press of an app's shortcut. Acts on the app on every device it is playing through,
    /// and says what happened in a toast, since the flyout is usually closed (or a game is in front).
    /// </summary>
    private void RunAppHotkey(string key, AppShortcut kind)
    {
        List<AppViewModel> apps = _audio.Devices.SelectMany(d => d.Apps)
            .Where(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase)).ToList();
        _toast ??= new Toast();
        if (apps.Count == 0)
        {
            string name = AppPrefs.Find(key)?.Name ?? "App";
            _toast.Show("", false, name, "Not running");
            return;
        }

        AppViewModel first = apps[0];
        switch (kind)
        {
            case AppShortcut.Mute:
                bool mute = !first.IsMuted;
                foreach (AppViewModel app in apps) app.IsMuted = mute;
                break;
            default:
                int level = Math.Clamp(first.Volume + (kind == AppShortcut.VolumeUp ? AppHotkeyStep : -AppHotkeyStep), 0, 100);
                foreach (AppViewModel app in apps) app.Volume = level;
                break;
        }
        string detail = first.IsMuted ? "Muted" : $"Volume {first.Volume}";
        if (first.IsLocked) detail += " (locked)";
        _toast.Show(first.Glyph, first.IsMuted, first.Name, detail, first.Icon, first.Volume, first.IsMuted);
    }

    internal void ApplyTraySettings() => _tray.WheelEnabled = _settings.ScrollOnTrayIcon;

    /// <summary>
    /// Turns the "replace the Windows volume icon" cover on or off. While the cover is on screen
    /// it is Soundbar's icon, so the separate tray icon is withdrawn; whenever the cover cannot
    /// be placed, the tray icon comes back.
    /// </summary>
    internal void ApplyCoverSetting()
    {
        if (_settings.ReplaceWindowsIcon && _cover == null)
        {
            _cover = new TaskbarCover();
            _cover.Clicked += _flyout.ToggleFromTray;
            _cover.MenuRequested += () => ShowTrayMenu(_cover);
            _cover.MiddleClicked += MiddleClickMute;
            _cover.Wheel += delta =>
            {
                if (_settings.ScrollOnTrayIcon) StepVolume(delta);
            };
            _cover.CoveringChanged += () => _tray.Visible = _cover is not { IsCovering: true };
            // The cover is owned by the taskbar. If Windows ever closes it along with its owner,
            // fall back to the tray icon and build a new cover.
            TaskbarCover created = _cover;
            created.Closed += (_, _) =>
            {
                if (_cover != created) return;
                _cover = null;
                _tray.Visible = true;
                if (!Dispatcher.HasShutdownStarted) Dispatcher.BeginInvoke(ApplyCoverSetting);
            };
            UpdateTray();
            _cover.Start();
        }
        else if (!_settings.ReplaceWindowsIcon && _cover != null)
        {
            TaskbarCover cover = _cover;
            _cover = null;
            cover.Stop();
            cover.Close();
            UpdateTray(); // to the logo
            _tray.Visible = true;
        }
    }

    private void MiddleClickMute()
    {
        if (_settings.MiddleClickMute) ToggleMute();
    }

    private void ToggleMute()
    {
        if (_audio.Default is { } device) device.IsMuted = !device.IsMuted;
    }

    // The shortcut works with the flyout closed, so say what happened on screen.
    private void ToggleMicMute()
    {
        DeviceViewModel? mic = _inputs.Default;
        if (mic != null) mic.IsMuted = !mic.IsMuted;
        _toast ??= new Toast();
        _toast.ShowMic(mic?.IsMuted, mic?.Name);
    }

    private void StepVolume(int wheelDelta)
    {
        if (_audio.Default is { } device) device.Volume += Math.Sign(wheelDelta) * TrayWheelStep;
    }

    // Full path: a bare "control.exe" would be looked up through the current directory and PATH.
    internal static void OpenSoundControlPanel() =>
        Launch(System.IO.Path.Combine(Environment.SystemDirectory, "control.exe"), "mmsys.cpl");

    internal static void Launch(string target, string? arguments = null)
    {
        try
        {
            Process.Start(new ProcessStartInfo(target, arguments ?? "") { UseShellExecute = true });
        }
        catch
        {
        }
    }

    private void UpdateTray()
    {
        DeviceViewModel? device = _audio.Default;
        string tip = device == null ? "No playback device"
            : device.IsMuted ? $"{device.Name}: Muted"
            : $"{device.Name}: {device.Volume}%";
        bool windowsStyle = _settings.UseWindowsIcon;
        _tray.Update(device?.Volume ?? 0, device?.IsMuted ?? true, tip, ThemeService.SystemLight, windowsStyle,
            logo: !_settings.ReplaceWindowsIcon);
        _cover?.Update(device?.Volume ?? 0, device?.IsMuted ?? true, tip, device?.FullName, windowsStyle);
    }

    /// <summary>Profiles and device rules keep a device's name for when it is unplugged: follow renames.</summary>
    private void UpdateSavedDeviceNames()
    {
        Dictionary<string, string> names = _audio.Devices.Concat(_inputs.Devices)
            .ToDictionary(d => d.Id, d => d.Name, StringComparer.OrdinalIgnoreCase);
        bool changed = false;
        string? Current(string? id, string? saved)
        {
            if (id == null || !names.TryGetValue(id, out string? name) || name == saved) return saved;
            changed = true;
            return name;
        }

        foreach (AudioProfile profile in _settings.Profiles)
        {
            profile.OutputName = Current(profile.OutputId, profile.OutputName);
            profile.InputName = Current(profile.InputId, profile.InputName);
        }
        foreach (DeviceRule rule in _settings.DeviceRules)
            rule.DeviceName = Current(rule.DeviceId, rule.DeviceName) ?? "";
        if (changed) _settings.Save();
    }

    /// <summary>Redraws the tray icon and cover after the icon-style setting changed.</summary>
    internal void ApplyIconStyle() => UpdateTray();

    private void OnAppearanceChanged()
    {
        ThemeService.Apply(Resources, ThemeService.AppsLight);
        UpdateTray();
        _flyout.ApplyTheme();
        _cover?.ApplyTheme();
    }

    private void ShowTrayMenu() => ShowTrayMenu(null);

    /// <param name="above">The taskbar cover when the menu was requested from it.</param>
    private void ShowTrayMenu(UIElement? above)
    {
        ContextMenu menu = Menus.Create();
        if (_audio.Devices.Count > 0)
        {
            menu.Items.Add(Menus.Caption("Playback device"));
            foreach (DeviceViewModel device in DeviceLayout.Visible(_audio.Devices))
            {
                string id = device.Id;
                menu.Items.Add(Menus.Item(device.Name, () => DefaultDevice.Set(id), device.IsDefault));
            }
            menu.Items.Add(new Separator());
        }
        if (_settings.ProfilesEnabled && _settings.Profiles.Count > 0)
        {
            menu.Items.Add(Menus.Caption("Profile"));
            foreach (AudioProfile profile in _settings.Profiles)
            {
                AudioProfile chosen = profile;
                menu.Items.Add(Menus.Item(profile.Name, () => SwitchProfile(chosen), Profiles.Active == profile));
            }
            menu.Items.Add(new Separator());
        }
        menu.Items.Add(Menus.Item("Sound settings", () => Launch("ms-settings:sound"), glyph: ""));
        menu.Items.Add(Menus.Item("Windows volume mixer", () => Launch("ms-settings:apps-volume"), glyph: ""));
        menu.Items.Add(Menus.Item("Legacy sound settings", OpenSoundControlPanel, glyph: ""));
        menu.Items.Add(new Separator());
        AddSupportItems(menu);
        menu.Items.Add(Menus.Item("Settings", _flyout.ShowSettings, glyph: ""));
        menu.Items.Add(Menus.Item("Exit", Shutdown, glyph: ""));
        Menus.OpenFromTray(menu, above, _tray.Handle);
    }

    /// <summary>Report a bug, update and check-for-updates items, put just above Settings.</summary>
    private void AddSupportItems(ContextMenu menu)
    {
        if (_update is { } update)
        {
            string label = UpdateService.CanInstall(update) ? "Update to" : "Download";
            menu.Items.Add(Menus.Item($"{label} Soundbar {update.Version}…", ApplyUpdate, glyph: ""));
        }
        menu.Items.Add(Menus.Item("Report a bug", OpenBugReport, glyph: ""));
        menu.Items.Add(Menus.Item("Check for updates", () => _ = CheckForUpdatesAsync(asked: true), glyph: ""));
        menu.Items.Add(new Separator());
    }

    // --- Bug reports ---

    internal void OpenBugReport() => BugReportWindow.ShowOrActivate(DescribeForReport);

    /// <summary>The settings and state that matter when reading a bug report.</summary>
    private string DescribeForReport()
    {
        string device = _audio.Default is { } d ? $"{_audio.Devices.Count} playback, default has {d.Apps.Count} apps" : "no default playback device";
        return $"Devices: {device}; {_inputs.Devices.Count} recording\n" +
               $"Cover Windows icon: {_settings.ReplaceWindowsIcon} (covering: {_cover?.IsCovering == true}); " +
               $"Windows icon style: {_settings.UseWindowsIcon}; profiles: {_settings.ProfilesEnabled} ({_settings.Profiles.Count}); " +
               $"device rules: {_settings.DeviceRulesEnabled} ({_settings.DeviceRules.Count}); ducking: {_settings.DuckingEnabled}; " +
               $"locked or shortcut apps: {AppPrefs.All.Count()}; update checks: {_settings.CheckForUpdates}";
    }

    // --- Updates ---

    internal const string RestartedSwitch = "--restarted";

    private static readonly TimeSpan UpdateFirstCheck = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan UpdateEvery = TimeSpan.FromHours(24);
    private static readonly TimeSpan UpdateRetry = TimeSpan.FromHours(1);

    private DispatcherTimer? _updateTimer;
    private UpdateService.Release? _update;   // a newer release, once one is known
    private bool _updateBusy;                 // checking or installing
    private string? _updateNotified;          // version already announced

    /// <summary>Waits for the copy an update replaced to let go of the single-instance claim.</summary>
    private static bool WaitForPreviousCopy(Mutex mutex)
    {
        try
        {
            return mutex.WaitOne(TimeSpan.FromSeconds(20));
        }
        catch (AbandonedMutexException)
        {
            return true;   // it exited without letting go; the claim is ours now
        }
    }

    /// <summary>The next automatic check, or none when automatic checks are off.</summary>
    internal void ScheduleUpdateCheck(TimeSpan delay)
    {
        if (_updateTimer is null)
        {
            _updateTimer = new DispatcherTimer(DispatcherPriority.Background);
            _updateTimer.Tick += (_, _) =>
            {
                _updateTimer.Stop();
                if (_updateBusy) ScheduleUpdateCheck(UpdateRetry);
                else _ = CheckForUpdatesAsync(asked: false);
            };
        }

        _updateTimer.Stop();
        if (!_settings.CheckForUpdates) return;

        _updateTimer.Interval = delay;
        _updateTimer.Start();
    }

    /// <summary>Called when the setting is turned on or off.</summary>
    internal void ApplyUpdateSetting() => ScheduleUpdateCheck(UpdateFirstCheck);

    /// <param name="asked">The user wants to hear the outcome, whatever it is.</param>
    internal async Task CheckForUpdatesAsync(bool asked)
    {
        if (_updateBusy)
        {
            if (asked) ShowMessage("Soundbar is already checking for or installing an update.");
            return;
        }

        _updateBusy = true;
        UpdateService.Release? release;

        try
        {
            release = await UpdateService.CheckAsync();
        }
        catch (Exception ex)
        {
            _updateBusy = false;
            Log.Info("Update", $"check failed: {ex.GetType().Name}: {ex.Message}");

            // Offline or GitHub unreachable: try again sooner than usual.
            ScheduleUpdateCheck(UpdateRetry);
            if (asked) ShowMessage($"Couldn't check for updates.\n\n{ex.Message}", MessageBoxImage.Warning);
            return;
        }

        _updateBusy = false;
        ScheduleUpdateCheck(UpdateEvery);
        _update = release;

        string current = UpdateService.CurrentVersion.ToString(3);

        if (release is null)
        {
            if (asked) ShowMessage($"Soundbar is up to date (version {current}).");
            return;
        }

        Log.Info("Update", $"{release.Version} is available (this is {current})");

        if (asked)
        {
            string what = UpdateService.CanInstall(release)
                ? "Install it now? Soundbar restarts by itself."
                : "Open the download page?";

            if (MessageBox.Show($"Soundbar {release.Version} is available (you have {current}).\n\n{what}",
                                "Soundbar", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                ApplyUpdate();
        }
        else if (_updateNotified != release.Version)
        {
            // Soundbar's tray icon has no balloons; its toast says so, and the tray menu offers it.
            _updateNotified = release.Version;
            _toast ??= new Toast();
            _toast.Show("", false, $"Soundbar {release.Version} is available", "Right-click the tray icon to get it.");
        }
    }

    /// <summary>
    /// Installs the known update or, for a copy that cannot update itself, opens the release page.
    /// The download is checked before anything is replaced; this copy then exits and the new
    /// version takes over.
    /// </summary>
    private async void ApplyUpdate()
    {
        var release = _update;
        if (release is null || _updateBusy) return;

        if (!UpdateService.CanInstall(release))
        {
            Launch(release.Page);
            return;
        }

        _updateBusy = true;
        _toast ??= new Toast();
        _toast.Show("", false, "Soundbar update", $"Downloading version {release.Version}…");

        try
        {
            var handover = await UpdateService.PrepareAsync(release);
            Log.Info("Update", $"{release.Version} is ready; handing over to {System.IO.Path.GetFileName(handover.Program)}");

            // A new portable exe waits for this copy to let go of the single-instance claim; the
            // setup asks this copy to exit, installs, and starts the new version itself.
            Process.Start(new ProcessStartInfo(handover.Program, handover.Arguments) { UseShellExecute = true });
            Shutdown();
        }
        catch (Exception ex)
        {
            _updateBusy = false;
            Log.Error("Installing an update", ex);
            ShowMessage($"Soundbar couldn't install the update: {ex.Message}\n\nYou can download it from {UpdateService.ReleasePage}",
                        MessageBoxImage.Warning);
        }
    }

    private static void ShowMessage(string text, MessageBoxImage icon = MessageBoxImage.Information) =>
        MessageBox.Show(text, "Soundbar", MessageBoxButton.OK, icon);
}
