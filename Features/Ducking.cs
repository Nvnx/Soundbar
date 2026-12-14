using System.IO;
using System.Windows.Threading;
using Soundbar.Audio;
using Soundbar.Shell;
using Soundbar.ViewModels;

namespace Soundbar.Features;

/// <summary>
/// Auto-ducking: while a call app (Discord, Teams, ...) makes sound, other apps drop to a set
/// share of their volume, and come back up once it has been quiet for a moment. The drop is
/// applied on top of each app's own volume, so sliders and locks never move. UI thread only.
/// </summary>
internal sealed class Ducking : IDisposable
{
    private const int TickMs = 100;
    private const long HoldMs = 1500;         // quiet this long before apps come back up
    private const float DownPerTick = 0.34f;  // about 300 ms to drop fully
    private const float UpPerTick = 0.1f;     // about a second to come back
    private const double ScaleRangeDb = 60;   // the threshold scale runs from -60 dB (0) to 0 dB (100)

    /// <summary>Recognised as call apps by their executable or display name.</summary>
    private static readonly string[] CallExecutables =
    {
        "discord", "discordptb", "discordcanary", "teams", "ms-teams", "zoom", "slack", "skype",
        "webex", "ciscocollabhost", "mumble", "teamspeak", "ts3client_win64", "ts3client_win32",
        "signal", "telegram", "whatsapp", "element",
    };
    private static readonly string[] CallNames =
    {
        "Discord", "Microsoft Teams", "Zoom", "Slack", "Skype", "Webex", "Mumble", "TeamSpeak",
        "Signal", "Telegram", "WhatsApp",
    };

    /// <summary>For the settings page.</summary>
    public const string CallAppList = "Discord, Teams, Zoom, Slack, Skype, Webex, Mumble, TeamSpeak, Signal, Telegram, WhatsApp";

    private readonly AppTracker _apps;
    private readonly AppSettings _settings;
    private readonly Dispatcher _ui;
    private readonly DispatcherTimer _timer;
    private float _level = 1f;   // current share applied to ducked apps
    private long _lastVoice = long.MinValue / 2;
    private bool _sampling;

    /// <summary>
    /// After each check: how loud the loudest trigger app is, on the threshold scale, or null
    /// when no trigger app is playing. For the settings page.
    /// </summary>
    public event Action<int?>? TriggerLevel;

    /// <summary>A meter peak (0..1) on the threshold scale (0..100).</summary>
    public static int ToScale(float peak) =>
        peak <= 0 ? 0 : (int)Math.Clamp(Math.Round(100 + 20 * Math.Log10(peak) * 100 / ScaleRangeDb), 0, 100);

    /// <summary>The meter peak (0..1) a point on the threshold scale stands for.</summary>
    public static float FromScale(int scale) =>
        (float)Math.Pow(10, (Math.Clamp(scale, 0, 100) - 100) * ScaleRangeDb / 100 / 20);

    public Ducking(AppTracker apps, AppSettings settings, Dispatcher ui)
    {
        _apps = apps;
        _settings = settings;
        _ui = ui;
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(TickMs) };
        _timer.Tick += (_, _) => Tick();
        _apps.AppStarted += OnAppStarted;
        Reconfigure();
    }

    /// <summary>Ducking was turned on or off, or its level or apps changed.</summary>
    public void Reconfigure()
    {
        if (_settings.DuckingEnabled) _timer.Start();
        // Off: the next tick brings everything back up, then the timer stops.
        else if (_level < 1f) _timer.Start();
        Spread();
    }

    public void Dispose()
    {
        _timer.Stop();
        _level = 1f;
        foreach (AppViewModel app in _apps.All) app.SetDuck(1f);
        // Ducking is stored with the session: put it back before the process goes.
        using var done = new ManualResetEventSlim();
        AudioThread.Post(done.Set);
        done.Wait(TimeSpan.FromSeconds(1));
    }

    private void OnAppStarted(AppViewModel app)
    {
        // Windows remembers channel levels per app: one left low by a crash is reset here.
        if (_settings.DuckingEnabled) app.SetDuck(IsDucked(app) ? _level : 1f, force: true);
    }

    private void Tick()
    {
        if (!_settings.DuckingEnabled)
        {
            _lastVoice = long.MinValue / 2;
            Step(1f);
            if (_level >= 1f) _timer.Stop();
            return;
        }

        if (_sampling) return;
        AppViewModel[] triggers = _apps.All.Where(a => IsTrigger(a) && !a.IsMuted && a.Volume > 0).ToArray();
        if (triggers.Length == 0)
        {
            TriggerLevel?.Invoke(null);
            Step(Target());
            return;
        }

        _sampling = true;
        AudioThread.Post(() =>
        {
            float loudest = triggers.Max(t => t.SamplePeak());
            _ui.BeginInvoke(DispatcherPriority.Background, () =>
            {
                _sampling = false;
                // Threshold 0 means any sound at all; above that, quieter noise is ignored.
                if (loudest > 0 && loudest >= FromScale(_settings.DuckThreshold)) _lastVoice = Environment.TickCount64;
                TriggerLevel?.Invoke(ToScale(loudest));
                Step(Target());
            });
        });
    }

    private float Target() =>
        _settings.DuckingEnabled && Environment.TickCount64 - _lastVoice < HoldMs
            ? Math.Clamp(_settings.DuckLevel, 0, 100) / 100f
            : 1f;

    private void Step(float target)
    {
        if (_level > target) _level = Math.Max(target, _level - DownPerTick);
        else if (_level < target) _level = Math.Min(target, _level + UpPerTick);
        Spread();
    }

    // Unchanged levels are skipped inside SetDuck, so this is cheap to run every tick.
    private void Spread()
    {
        foreach (AppViewModel app in _apps.All) app.SetDuck(IsDucked(app) ? _level : 1f);
    }

    private bool IsTrigger(AppViewModel app) =>
        (_settings.DuckOnCallApps && IsCallApp(app)) || Contains(_settings.DuckTriggers, app.Key);

    /// <summary>Chosen apps, or with none chosen every app that is not a trigger (system sounds aside).</summary>
    private bool IsDucked(AppViewModel app)
    {
        if (!_settings.DuckingEnabled || IsTrigger(app)) return false;
        return _settings.DuckedApps.Count > 0 ? Contains(_settings.DuckedApps, app.Key) : !app.IsSystemSounds;
    }

    private static bool Contains(List<AppRef> list, string key) =>
        list.Any(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase));

    private static bool IsCallApp(AppViewModel app)
    {
        string key = app.Key;
        // Desktop apps are keyed by their path, packaged ones by their app id.
        string file = key.Contains('\\') ? Path.GetFileNameWithoutExtension(key) : key;
        if (CallExecutables.Any(e => string.Equals(e, file, StringComparison.OrdinalIgnoreCase))) return true;
        return CallNames.Any(n => app.Name.Contains(n, StringComparison.OrdinalIgnoreCase)) ||
               (!key.Contains('\\') && CallNames.Any(n => key.Contains(n.Replace(" ", ""), StringComparison.OrdinalIgnoreCase)));
    }
}
