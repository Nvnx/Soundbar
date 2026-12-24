using System.Windows.Media;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Soundbar.Audio;
using Soundbar.Interop;
using Soundbar.Shell;

namespace Soundbar.ViewModels;

/// <summary>
/// One app row: every audio session of the same app on one device, driven as a unit.
/// Properties are cached values for the UI thread; session COM objects are only used on
/// <see cref="AudioThread"/>.
/// </summary>
internal sealed class AppViewModel : ObservableObject
{
    private sealed class Session : IAudioSessionEventsHandler
    {
        private readonly AppViewModel _owner;
        public readonly AudioSessionControl Control;
        public readonly string InstanceId;
        public readonly uint ProcessId;

        public Session(AppViewModel owner, AudioSessionControl control, string instanceId, uint processId)
        {
            _owner = owner;
            Control = control;
            InstanceId = instanceId;
            ProcessId = processId;
        }

        // Raised on COM threads.
        public void OnVolumeChanged(float volume, bool isMuted) =>
            _owner._ui.BeginInvoke(() => _owner.ApplyExternal(ToPercent(volume), isMuted));

        public void OnStateChanged(AudioSessionState state)
        {
            if (state == AudioSessionState.AudioSessionStateExpired)
                _owner._ui.BeginInvoke(() => _owner.RemoveSession(this));
        }

        public void OnSessionDisconnected(AudioSessionDisconnectReason disconnectReason) =>
            _owner._ui.BeginInvoke(() => _owner.RemoveSession(this));

        public void OnDisplayNameChanged(string displayName) { }
        public void OnIconPathChanged(string iconPath) { }
        public void OnChannelVolumeChanged(uint channelCount, IntPtr newVolumes, uint channelIndex) { }
        public void OnGroupingParamChanged(ref Guid groupingId) { }
    }

    private const int LocalChangeWindowMs = 250;
    private const float AudibleLevel = 0.001f; // about -60 dB: quieter than this counts as silence

    private readonly DeviceViewModel _device;
    private readonly Dispatcher _ui;
    // Replaced (never mutated) on the UI thread so the audio thread can read it freely.
    private volatile Session[] _sessions = Array.Empty<Session>();
    private int _volume;
    private bool _muted;
    private double _peak;
    private long _localChange;
    private long _lastHeard = long.MinValue / 2;
    private float _duck = 1f;

    public AppViewModel(DeviceViewModel device, AppIdentity identity, Dispatcher ui)
    {
        _device = device;
        _ui = ui;
        Key = identity.Key;
        Name = identity.Name;
        Icon = identity.Icon;
        Glyph = identity.Glyph;
    }

    public string Key { get; }
    public string Name { get; }
    public ImageSource? Icon { get; }
    public string Glyph { get; }
    public DeviceViewModel Device => _device;
    public bool IsSystemSounds => _sessions.Length > 0 && _sessions.All(s => s.ProcessId == 0);

    /// <summary>Left out of the mixer by the user.</summary>
    public bool IsHidden => HiddenApps.Contains(Key);

    public void RefreshHidden() => Raise(nameof(IsHidden));

    /// <summary>Held at <see cref="AppPrefs.LockedVolume"/>: changes made by anything but Soundbar are undone.</summary>
    public bool IsLocked => AppPrefs.LockedVolume(Key) != null;

    /// <summary>Shown after the name: a lock while the volume is locked.</summary>
    public string LockGlyph => IsLocked ? "  " : "";

    /// <summary>The lock was set, moved or removed: show it and move to the locked level.</summary>
    public void RefreshLock()
    {
        Raise(nameof(IsLocked));
        Raise(nameof(LockGlyph));
        if (AppPrefs.LockedVolume(Key) is int locked && locked != _volume) Volume = locked;
    }

    /// <summary>This app's shortcuts, shown under it; null when it has none.</summary>
    public string? Shortcuts => ShortcutText.Describe(AppPrefs.Find(Key));

    public bool HasShortcuts => Shortcuts != null;

    public void RefreshShortcuts()
    {
        Raise(nameof(Shortcuts));
        Raise(nameof(HasShortcuts));
    }

    /// <summary>When this app last made a sound (Environment.TickCount64).</summary>
    public long LastHeard => _lastHeard;

    public void MarkHeard() => _lastHeard = Environment.TickCount64;

    /// <summary>Audio thread: is the app making sound? A muted app counts while its stream runs.</summary>
    public bool SampleActivity(bool muted)
    {
        foreach (Session s in _sessions)
        {
            try
            {
                if (s.Control.AudioMeterInformation.MasterPeakValue > AudibleLevel) return true;
                if (muted && s.Control.State == AudioSessionState.AudioSessionStateActive) return true;
            }
            catch { }
        }
        return false;
    }

    public int Volume
    {
        get => _volume;
        set
        {
            value = Math.Clamp(value, 0, 100);
            if (value == _volume) return;
            _volume = value;
            _localChange = Environment.TickCount64;
            // Something the user is adjusting must not drop out of the list under the pointer.
            MarkHeard();
            Push(value);
            Raise();
            // Moving a locked app's volume in Soundbar moves the lock with it.
            if (IsLocked) AppPrefs.SetLock(Key, Name, value);
        }
    }

    public bool IsMuted
    {
        get => _muted;
        set
        {
            if (value == _muted) return;
            _muted = value;
            MarkHeard();
            Session[] sessions = _sessions;
            AudioThread.Post(() =>
            {
                foreach (Session s in sessions)
                {
                    try { s.Control.SimpleAudioVolume.Mute = value; } catch { }
                }
            });
            Raise();
        }
    }

    public double Peak
    {
        get => _peak;
        private set => Set(ref _peak, value);
    }

    /// <summary>The processes behind this row (none for system sounds).</summary>
    public uint[] ProcessIds => _sessions.Select(s => s.ProcessId).Where(p => p != 0).Distinct().ToArray();

    /// <summary>
    /// Plays the app at this share (0..1) of its own volume, for auto-ducking. Applied through
    /// the sessions' channel volumes, so the volume the app shows, and any lock, stay as they are.
    /// </summary>
    /// <param name="force">Writes it even when unchanged: clears a level left behind by a crash.</param>
    public void SetDuck(float factor, bool force = false)
    {
        factor = Math.Clamp(factor, 0f, 1f);
        if (!force && Math.Abs(factor - _duck) < 0.001f) return;
        _duck = factor;
        Session[] sessions = _sessions;
        AudioThread.Post(() =>
        {
            foreach (Session s in sessions) SessionChannels.SetAll(s.Control, factor);
        });
    }

    /// <summary>The device this app was explicitly routed to, or null when it follows the default.</summary>
    public string? PinnedDeviceId
    {
        get
        {
            uint pid = _sessions.Select(s => s.ProcessId).FirstOrDefault(p => p != 0);
            return pid == 0 ? null : AppAudioRouting.GetDevice(pid);
        }
    }

    public void AddSession(AudioSessionControl control, string instanceId, uint processId, float volume, bool muted)
    {
        var session = new Session(this, control, instanceId, processId);
        bool first = _sessions.Length == 0;
        // A locked app starts at its locked level, whatever it opened with.
        int? locked = AppPrefs.LockedVolume(Key);
        if (first)
        {
            _volume = locked ?? ToPercent(volume);
            _muted = muted;
            Raise(nameof(Volume));
            Raise(nameof(IsMuted));
        }
        _sessions = _sessions.Append(session).ToArray();

        int level = _volume;
        bool mute = _muted;
        float duck = _duck;
        AudioThread.Post(() =>
        {
            try
            {
                // Sessions sharing a row share its level.
                if (!first || (locked != null && locked != ToPercent(volume)))
                {
                    control.SimpleAudioVolume.Volume = level / 100f;
                    control.SimpleAudioVolume.Mute = mute;
                }
                // A row being ducked ducks its new sessions too.
                if (duck < 1f) SessionChannels.SetAll(control, duck);
                control.RegisterEventClient(session);
                // A session that ended before anyone was listening never reports it: without
                // this check its row would stay for good.
                if (control.State == AudioSessionState.AudioSessionStateExpired)
                    _ui.BeginInvoke(() => RemoveSession(session));
            }
            catch { }
        });
    }

    /// <summary>Audio thread: loudest current level across this app's sessions, 0..1.</summary>
    public float SamplePeak()
    {
        float peak = 0;
        foreach (Session s in _sessions)
        {
            try { peak = Math.Max(peak, s.Control.AudioMeterInformation.MasterPeakValue); } catch { }
        }
        return peak;
    }

    public void ApplyPeak(float peak, bool decay = true) =>
        Peak = !decay || peak >= _peak ? peak : Math.Max(peak, _peak * 0.8);

    /// <summary>Finds a playback device by id; set by the flyout, which knows the devices.</summary>
    internal static Func<string, DeviceViewModel?>? FindDevice;

    /// <summary>
    /// The device to show under this app when it plays somewhere other than the default: the one
    /// it was moved to, else the one it is on. Null when it plays on the default device.
    /// </summary>
    public string? OtherDeviceName
    {
        get
        {
            if (_device.IsInput) return null;
            DeviceViewModel? on = PinnedDeviceId is { } pinned ? FindDevice?.Invoke(pinned) ?? _device : _device;
            return on.IsDefault ? null : on.Name;
        }
    }

    public bool PlaysElsewhere => OtherDeviceName != null;

    public void RefreshRouting()
    {
        Raise(nameof(OtherDeviceName));
        Raise(nameof(PlaysElsewhere));
    }

    /// <summary>Moves every process behind this row to another device (null = follow the default).</summary>
    public void MoveTo(string? deviceId)
    {
        foreach (uint pid in _sessions.Select(s => s.ProcessId).Where(p => p != 0).Distinct())
            AppAudioRouting.SetDevice(pid, deviceId);
        RefreshRouting();
    }

    public void Close()
    {
        Session[] sessions = _sessions;
        _sessions = Array.Empty<Session>();
        foreach (Session s in sessions) Release(s);
    }

    private void ApplyExternal(int volume, bool muted)
    {
        // Our own changes echo back here; while the user is dragging, a stale echo must not win.
        bool recentLocalChange = Environment.TickCount64 - _localChange < LocalChangeWindowMs;
        if (AppPrefs.LockedVolume(Key) is int locked)
        {
            // Locked: put back whatever the app (or anything else) changed.
            if (!recentLocalChange && volume != locked)
            {
                Push(locked);
                if (_volume != locked)
                {
                    _volume = locked;
                    Raise(nameof(Volume));
                }
            }
        }
        else if (!recentLocalChange && volume != _volume)
        {
            _volume = volume;
            Raise(nameof(Volume));
        }
        if (muted != _muted)
        {
            _muted = muted;
            Raise(nameof(IsMuted));
        }
    }

    private void Push(int value)
    {
        Session[] sessions = _sessions;
        AudioThread.Post(() =>
        {
            foreach (Session s in sessions)
            {
                try { s.Control.SimpleAudioVolume.Volume = value / 100f; } catch { }
            }
        });
    }

    private void RemoveSession(Session session)
    {
        if (!_sessions.Contains(session)) return;
        _sessions = _sessions.Where(s => s != session).ToArray();
        Release(session);
        if (_sessions.Length == 0) _device.RemoveApp(this);
    }

    private void Release(Session session)
    {
        _device.Forget(session.InstanceId);
        AudioThread.Post(() =>
        {
            try { session.Control.UnRegisterEventClient(session); } catch { }
            try { session.Control.Dispose(); } catch { }
        });
    }

    private static int ToPercent(float scalar) => (int)Math.Round(Math.Clamp(scalar, 0f, 1f) * 100);
}
