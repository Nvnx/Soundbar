using Soundbar.Audio;
using Soundbar.Interop;
using Soundbar.Shell;
using Soundbar.ViewModels;

namespace Soundbar.Features;

/// <summary>
/// Device rules: while a chosen playback device is connected, chosen apps play through it and,
/// if asked, it is the default device. When it goes away the apps follow the default again and
/// the device that was the default before comes back. UI thread only.
/// </summary>
internal sealed class DeviceRuleManager
{
    private readonly AudioService _playback;
    private readonly AppTracker _apps;
    private readonly AppSettings _settings;

    // Per rule device id: connected as far as the rules know, the default it replaced, the processes it moved.
    private readonly HashSet<string> _connected = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _previousDefault = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<uint>> _moved = new(StringComparer.OrdinalIgnoreCase);
    private string? _lastDefault;
    private bool _started;

    public DeviceRuleManager(AudioService playback, AppTracker apps, AppSettings settings)
    {
        _playback = playback;
        _apps = apps;
        _settings = settings;
        _playback.Changed += OnDevicesChanged;
        _apps.AppStarted += OnAppStarted;
    }

    private bool Enabled => _settings.DeviceRulesEnabled;

    private void OnDevicesChanged()
    {
        Evaluate();
        // Devices already connected when Soundbar starts route their apps, but do not take
        // over as the default: the user may have picked another since.
        _started = true;
    }

    /// <summary>Rules were turned on or off, added, changed or removed.</summary>
    public void Reconfigure()
    {
        // Rules that no longer exist (or all of them, when turned off) let their apps go.
        var live = Enabled ? _settings.DeviceRules.Select(r => r.DeviceId).ToHashSet(StringComparer.OrdinalIgnoreCase)
                           : new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string id in _connected.Where(id => !live.Contains(id)).ToList())
        {
            _connected.Remove(id);
            _previousDefault.Remove(id);
            ReleaseApps(id);
        }
        Evaluate();
        // A rule's app list may have grown: route what is running now.
        if (Enabled)
        {
            foreach (DeviceRule rule in _settings.DeviceRules.Where(r => _connected.Contains(r.DeviceId)))
                foreach (AppViewModel app in _apps.All) Route(rule, app);
        }
    }

    private void Evaluate()
    {
        string? currentDefault = _playback.Default?.Id;
        if (Enabled)
        {
            var present = _playback.Devices.Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (DeviceRule rule in _settings.DeviceRules.Where(r => r.DeviceId.Length > 0))
            {
                bool on = present.Contains(rule.DeviceId);
                if (on && _connected.Add(rule.DeviceId)) Connect(rule, currentDefault);
                else if (!on && _connected.Remove(rule.DeviceId)) Disconnect(rule, present);
            }
        }
        _lastDefault = _playback.Default?.Id ?? currentDefault;
    }

    private void Connect(DeviceRule rule, string? currentDefault)
    {
        if (rule.MakeDefault && _started)
        {
            // Windows may already have made the new device the default by the time we hear of
            // it: then the one before it is the default from the last look.
            string? previous = Same(currentDefault, rule.DeviceId) ? _lastDefault : currentDefault;
            if (previous != null && !Same(previous, rule.DeviceId)) _previousDefault[rule.DeviceId] = previous;
            if (!Same(currentDefault, rule.DeviceId)) DefaultDevice.Set(rule.DeviceId);
        }
        foreach (AppViewModel app in _apps.All) Route(rule, app);
    }

    private void Disconnect(DeviceRule rule, HashSet<string> present)
    {
        ReleaseApps(rule.DeviceId);
        if (_previousDefault.Remove(rule.DeviceId, out string? previous) && rule.MakeDefault && present.Contains(previous))
            DefaultDevice.Set(previous);
    }

    private void OnAppStarted(AppViewModel app)
    {
        if (!Enabled) return;
        foreach (DeviceRule rule in _settings.DeviceRules.Where(r => _connected.Contains(r.DeviceId)))
            Route(rule, app);
    }

    /// <summary>Sends the app's processes to the rule's device if the rule lists it.</summary>
    private void Route(DeviceRule rule, AppViewModel app)
    {
        if (!rule.Apps.Any(a => Same(a.Key, app.Key))) return;
        foreach (uint pid in app.ProcessIds)
        {
            if (Same(AppAudioRouting.GetDevice(pid), rule.DeviceId)) continue;
            if (!AppAudioRouting.SetDevice(pid, rule.DeviceId)) continue;
            if (!_moved.TryGetValue(rule.DeviceId, out HashSet<uint>? moved)) _moved[rule.DeviceId] = moved = new();
            moved.Add(pid);
        }
    }

    /// <summary>Lets the processes a rule moved follow the default device again.</summary>
    private void ReleaseApps(string deviceId)
    {
        if (!_moved.Remove(deviceId, out HashSet<uint>? moved)) return;
        foreach (uint pid in moved)
        {
            // Leave it if something else (the user, from the mixer) has moved it on since.
            if (Same(AppAudioRouting.GetDevice(pid), deviceId)) AppAudioRouting.SetDevice(pid, null);
        }
    }

    /// <summary>One line on what a rule does, for the settings page.</summary>
    public static string Describe(DeviceRule rule)
    {
        var parts = new List<string>();
        if (rule.MakeDefault) parts.Add("Becomes the default");
        if (rule.Apps.Count > 0) parts.Add("Moves " + string.Join(", ", rule.Apps.Select(a => a.Name)));
        return parts.Count == 0 ? "Does nothing yet" : string.Join(" · ", parts);
    }

    private static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
