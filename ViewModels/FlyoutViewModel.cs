using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows.Threading;
using Soundbar.Audio;
using Soundbar.Shell;

namespace Soundbar.ViewModels;

internal sealed class FlyoutViewModel : ObservableObject
{
    /// <summary>How long an app stays in the active list after its last sound.</summary>
    private const long ActiveWindowMs = 2 * 60 * 1000;
    // Rows of one app playing on two devices at once are heard within this of each other, so both stay.
    private const long MovedGraceMs = 3 * 1000;

    private readonly AudioService _playback, _recording;
    private readonly AppSettings _settings;
    private readonly DispatcherTimer _meterTimer, _activityTimer;
    private readonly HashSet<DeviceViewModel> _watched = new();
    private bool _checkingActivity;
    private readonly Dispatcher _ui = Dispatcher.CurrentDispatcher;
    private bool _sampling;

    public FlyoutViewModel(AudioService playback, AudioService recording, AppSettings settings)
    {
        _playback = playback;
        _recording = recording;
        _settings = settings;
        _meterTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
        _meterTimer.Tick += (_, _) => SamplePeaks();
        // Runs with the flyout closed too, so the list is already right when it opens.
        _activityTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(500) };
        _activityTimer.Tick += (_, _) => CheckActivity();
        _activityTimer.Start();
        AppViewModel.FindDevice = id =>
            _playback.Devices.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
        _playback.Changed += Rebuild;
        _recording.DefaultStateChanged += () =>
        {
            Raise(nameof(MicGlyph));
            Raise(nameof(IsMicMuted));
        };
        HiddenApps.Changed += () =>
        {
            foreach (DeviceViewModel d in _playback.Devices)
                foreach (AppViewModel app in d.Apps) app.RefreshHidden();
            UpdateActive();
        };
        DeviceLayout.Changed += Rebuild;
        AppPrefs.LockChanged += () =>
        {
            foreach (AppViewModel app in AllApps()) app.RefreshLock();
        };
        Rebuild();
    }

    /// <summary>The footer's microphone button mirrors the default microphone.</summary>
    public string MicGlyph => _recording.Default?.Glyph ?? "";
    public bool IsMicMuted => _recording.Default?.IsMuted == true;

    public AudioService Playback => _playback;

    /// <summary>Microphones and other inputs: only listed in the default-device picker.</summary>
    public AudioService Recording => _recording;

    /// <summary>Just the default playback device when collapsed, every one when expanded.</summary>
    public ObservableCollection<DeviceViewModel> VisibleDevices { get; } = new();

    /// <summary>
    /// Collapsed view: every app that made a sound in the last couple of minutes, on any
    /// playback device, in the order they started.
    /// </summary>
    public ObservableCollection<AppViewModel> ActiveApps { get; } = new();

    /// <summary>Each device lists all of its apps (expanded, or no default device to anchor the active list).</summary>
    public bool ShowDeviceApps => IsExpanded || _playback.Default == null;
    public bool ShowActive => !ShowDeviceApps && !HasNoDevices;
    public bool ShowNothingPlaying => ShowActive && ActiveApps.Count == 0;

    public bool IsExpanded
    {
        get => _settings.Expanded;
        set
        {
            if (_settings.Expanded == value) return;
            _settings.Expanded = value;
            _settings.Save();
            Rebuild();
        }
    }

    // With one device the button still matters: it shows the apps that are quiet right now.
    public bool CanExpand => _playback.Devices.Count > 0;
    public bool HasNoDevices => _playback.Devices.Count == 0;
    public string ExpandLabel => IsExpanded ? "Show less" : DeviceLayout.Visible(_playback.Devices).Count > 1 ? "All devices" : "All apps";
    public string ExpandGlyph => IsExpanded ? "" : "";

    public void OnOpening()
    {
        foreach (DeviceViewModel d in _playback.Devices) d.SyncSessions();
        _meterTimer.Start();
    }

    public void OnClosed()
    {
        _meterTimer.Stop();
        foreach (DeviceViewModel d in _playback.Devices) d.ResetPeaks();
    }

    // Meters are read on the audio thread; at most one read is in flight at a time.
    private void SamplePeaks()
    {
        if (_sampling) return;
        _sampling = true;
        DeviceViewModel[] devices = VisibleDevices.ToArray();
        AppViewModel[] apps = ShowDeviceApps ? devices.SelectMany(d => d.Apps).ToArray() : ActiveApps.ToArray();
        AudioThread.Post(() =>
        {
            float[] devicePeaks = devices.Select(d => d.SamplePeak()).ToArray();
            float[] appPeaks = apps.Select(a => a.SamplePeak()).ToArray();
            _ui.BeginInvoke(DispatcherPriority.Render, () =>
            {
                _sampling = false;
                if (!_meterTimer.IsEnabled) return;
                for (int i = 0; i < devices.Length; i++) devices[i].ApplyPeak(devicePeaks[i]);
                for (int i = 0; i < apps.Length; i++) apps[i].ApplyPeak(appPeaks[i]);
            });
        });
    }

    private IEnumerable<AppViewModel> AllApps() => _playback.Devices.SelectMany(d => d.Apps);

    /// <summary>An app's shortcuts were changed: show the new ones under it.</summary>
    public void RefreshShortcuts()
    {
        foreach (AppViewModel app in AllApps()) app.RefreshShortcuts();
    }

    /// <summary>Notes which apps are making sound, on every device, then updates the active list.</summary>
    private void CheckActivity()
    {
        if (_checkingActivity) return;
        _checkingActivity = true;
        var apps = AllApps().Select(a => (App: a, Muted: a.IsMuted)).ToArray();
        AudioThread.Post(() =>
        {
            bool[] heard = apps.Select(a => a.App.SampleActivity(a.Muted)).ToArray();
            _ui.BeginInvoke(DispatcherPriority.Background, () =>
            {
                _checkingActivity = false;
                for (int i = 0; i < apps.Length; i++)
                    if (heard[i]) apps[i].App.MarkHeard();
                UpdateActive();
            });
        });
    }

    /// <summary>
    /// Brings the active list up to date. Rows keep their place: new ones go to the end, and
    /// one only leaves once it has been quiet for the whole window (or its app has gone).
    /// </summary>
    private void UpdateActive()
    {
        long now = Environment.TickCount64;
        // Apps on a hidden device stay out too (the default device is never hidden from view).
        var wanted = AllApps().Where(a => !a.IsHidden && now - a.LastHeard < ActiveWindowMs
                                          && (a.Device.IsDefault || !DeviceLayout.IsHidden(a.Device.Id))).ToHashSet();
        // An app moved to another device often keeps its old, now quiet session: once the same app
        // has been heard on a different device since, drop the old row instead of waiting out the window.
        var moved = wanted.Where(a => wanted.Any(b => b.Device != a.Device
                                                     && string.Equals(b.Key, a.Key, StringComparison.OrdinalIgnoreCase)
                                                     && b.LastHeard - a.LastHeard > MovedGraceMs)).ToList();
        wanted.ExceptWith(moved);
        bool changed = false;
        for (int i = ActiveApps.Count - 1; i >= 0; i--)
        {
            if (wanted.Contains(ActiveApps[i])) continue;
            ActiveApps.RemoveAt(i);
            changed = true;
        }
        // System sounds stays pinned to the top, like the Windows mixer.
        foreach (AppViewModel app in wanted.Where(a => !ActiveApps.Contains(a)).OrderBy(a => a.LastHeard).ToList())
        {
            app.RefreshRouting();
            if (app.IsSystemSounds) ActiveApps.Insert(0, app);
            else ActiveApps.Add(app);
            changed = true;
        }
        if (changed) Raise(nameof(ShowNothingPlaying));
    }

    // An app whose sessions all ended leaves its device's list: take it off the active list at once.
    private void OnDeviceAppsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add) UpdateActive();
    }

    private void Rebuild()
    {
        foreach (DeviceViewModel d in _playback.Devices.Where(d => _watched.Add(d)).ToList())
            d.Apps.CollectionChanged += OnDeviceAppsChanged;
        foreach (DeviceViewModel gone in _watched.Except(_playback.Devices).ToList())
        {
            gone.Apps.CollectionChanged -= OnDeviceAppsChanged;
            _watched.Remove(gone);
        }
        UpdateActive();

        AudioService audio = _playback;
        DeviceViewModel? def = audio.Default;
        // Collapsed: the default device. Expanded: every device that is not hidden, in the user's order.
        var wanted = new List<DeviceViewModel>();
        if (IsExpanded || def == null) wanted.AddRange(DeviceLayout.Visible(audio.Devices));
        else wanted.Add(def);

        if (!wanted.SequenceEqual(VisibleDevices))
        {
            VisibleDevices.Clear();
            foreach (DeviceViewModel d in wanted) VisibleDevices.Add(d);
        }

        for (int i = 0; i < wanted.Count; i++)
        {
            wanted[i].IsFirst = i == 0;
            wanted[i].ShowDefaultBadge = wanted[i].IsDefault && wanted.Count > 1;
        }

        // The default may have changed, and with it which apps play somewhere else.
        foreach (AppViewModel app in AllApps()) app.RefreshRouting();

        Raise(nameof(IsExpanded));
        Raise(nameof(CanExpand));
        Raise(nameof(HasNoDevices));
        Raise(nameof(ExpandLabel));
        Raise(nameof(ExpandGlyph));
        Raise(nameof(ShowDeviceApps));
        Raise(nameof(ShowActive));
        Raise(nameof(ShowNothingPlaying));
    }
}
