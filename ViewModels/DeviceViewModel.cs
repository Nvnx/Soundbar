using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Soundbar.Audio;
using Soundbar.Shell;

namespace Soundbar.ViewModels;

/// <summary>
/// A playback device: its master volume plus the apps currently playing through it.
/// Properties are cached values for the UI thread; the COM objects are only used on
/// <see cref="AudioThread"/>.
/// </summary>
internal sealed class DeviceViewModel : ObservableObject, IDisposable
{
    private const int LocalChangeWindowMs = 250;

    private readonly Dispatcher _ui;
    private readonly ConcurrentDictionary<string, byte> _known = new();
    private string _name;
    private int _volume;
    private bool _muted, _isDefault, _isFirst, _showBadge;
    private volatile bool _disposed;
    private double _peak;
    private long _localChange;

    // Audio thread only.
    private readonly MMDevice _device;
    private readonly AudioEndpointVolume _endpoint;
    private readonly AudioMeterInformation? _meter;
    private AudioSessionManager? _manager;

    private DeviceViewModel(MMDevice device, Dispatcher ui, AudioEndpointVolume endpoint, AudioMeterInformation? meter)
    {
        _device = device;
        _ui = ui;
        _endpoint = endpoint;
        _meter = meter;
        Id = device.ID;
        _name = ""; // set with the device list, which knows whether another device has the same name
        _volume = ToPercent(endpoint.MasterVolumeLevelScalar);
        _muted = endpoint.Mute;
    }

    /// <summary>Audio thread: wraps a device and starts watching its volume and sessions.</summary>
    public static DeviceViewModel Create(MMDevice device, Dispatcher ui, bool isInput)
    {
        AudioEndpointVolume endpoint = device.AudioEndpointVolume;
        AudioMeterInformation? meter = null;
        try { meter = device.AudioMeterInformation; } catch { }

        var result = new DeviceViewModel(device, ui, endpoint, meter) { IsInput = isInput };
        endpoint.OnVolumeNotification += result.OnEndpointVolume;
        result.SyncSessionsCore();
        return result;
    }

    public string Id { get; }
    public ObservableCollection<AppViewModel> Apps { get; } = new();

    /// <summary>Windows' own full name for it, as its volume icon's tooltip has it.</summary>
    public string FullName { get; set; } = "";

    /// <summary>The name to show (see <see cref="DeviceName"/>).</summary>
    public string Name
    {
        get => _name;
        set => Set(ref _name, value);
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

            // Like the Windows slider: moving it un-mutes.
            bool unmute = _muted;
            _muted = false;
            AudioThread.Post(() =>
            {
                try
                {
                    // Un-mute first: the volume change is reported back with the mute state of
                    // that moment, and "still muted" would flash the mute icon back on.
                    if (unmute) _endpoint.Mute = false;
                    _endpoint.MasterVolumeLevelScalar = value / 100f;
                }
                catch { }
            });

            Raise();
            if (unmute) Raise(nameof(IsMuted));
            Raise(nameof(Glyph));
        }
    }

    public bool IsMuted
    {
        get => _muted;
        set
        {
            if (value == _muted) return;
            _muted = value;
            AudioThread.Post(() =>
            {
                try { _endpoint.Mute = value; } catch { }
            });
            Raise();
            Raise(nameof(Glyph));
        }
    }

    /// <summary>A microphone or other recording device rather than a playback one.</summary>
    public bool IsInput { get; private init; }

    /// <summary>Segoe Fluent Icons glyph: microphone for inputs, a speaker matching the level otherwise.</summary>
    public string Glyph => IsInput ? (_muted ? "" : "") : _muted ? "" : _volume switch
    {
        0 => "",
        < 33 => "",
        < 66 => "",
        _ => "",
    };

    public double Peak
    {
        get => _peak;
        private set => Set(ref _peak, value);
    }

    public bool IsDefault
    {
        get => _isDefault;
        set => Set(ref _isDefault, value);
    }

    /// <summary>First section in the flyout (no divider above it).</summary>
    public bool IsFirst
    {
        get => _isFirst;
        set => Set(ref _isFirst, value);
    }

    public bool ShowDefaultBadge
    {
        get => _showBadge;
        set => Set(ref _showBadge, value);
    }

    /// <summary>Re-enumerates sessions to pick up anything a notification missed.</summary>
    public void SyncSessions() => AudioThread.Post(SyncSessionsCore);

    /// <summary>Audio thread: current output level, 0..1.</summary>
    public float SamplePeak()
    {
        try { return _meter?.MasterPeakValue ?? 0; }
        catch { return 0; }
    }

    public void ApplyPeak(float peak) => Peak = peak >= _peak ? peak : Math.Max(peak, _peak * 0.8);

    public void ResetPeaks()
    {
        Peak = 0;
        foreach (AppViewModel app in Apps) app.ApplyPeak(0, decay: false);
    }

    internal void RemoveApp(AppViewModel app) => Apps.Remove(app);

    internal void Forget(string instanceId) => _known.TryRemove(instanceId, out _);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        foreach (AppViewModel app in Apps) app.Close();
        Apps.Clear();
        AudioThread.Post(() =>
        {
            try { _endpoint.OnVolumeNotification -= OnEndpointVolume; } catch { }
            try { if (_manager != null) _manager.OnSessionCreated -= OnSessionCreated; } catch { }
            // Queued behind the session releases above. Lets go of the endpoint volume and the
            // session manager too, which would otherwise keep their Windows callbacks registered.
            try { _device.Dispose(); } catch { }
        });
    }

    private void SyncSessionsCore()
    {
        if (_disposed) return;
        try
        {
            if (_manager == null)
            {
                _manager = _device.AudioSessionManager;
                _manager.OnSessionCreated += OnSessionCreated;
            }
            _manager.RefreshSessions();
            SessionCollection? sessions = _manager.Sessions;
            if (sessions == null) return;
            for (int i = 0; i < sessions.Count; i++) Track(sessions[i]);
        }
        catch (Exception e)
        {
            // Usually the device went away mid-enumeration; the device list refresh removes it.
            Log.Error("Session sync for " + (_name.Length > 0 ? _name : Id), e);
        }
    }

    // Raised on a COM thread.
    private void OnSessionCreated(object sender, IAudioSessionControl newSession)
    {
        if (_disposed) return;
        try { Track(new AudioSessionControl(newSession)); }
        catch (Exception e) { Log.Error("Session created", e); }
    }

    // Audio or COM thread (both in the MTA).
    private void Track(AudioSessionControl session)
    {
        string instanceId = session.GetSessionInstanceIdentifier;
        if (!_known.TryAdd(instanceId, 0)) return;
        try
        {
            if (session.State == AudioSessionState.AudioSessionStateExpired)
            {
                _known.TryRemove(instanceId, out _);
                return;
            }
            uint processId = session.GetProcessID;
            bool systemSounds = session.IsSystemSoundsSession || processId == 0;
            // Recording devices report a system-sounds session too, but nothing records through it.
            AppIdentity? identity = IsInput && systemSounds ? null : AppInfo.Resolve(processId, systemSounds);
            if (identity == null)
            {
                _known.TryRemove(instanceId, out _);
                return;
            }
            float volume = session.SimpleAudioVolume.Volume;
            bool muted = session.SimpleAudioVolume.Mute;
            _ui.BeginInvoke(() => Attach(session, instanceId, processId, identity, volume, muted));
        }
        catch (Exception e)
        {
            _known.TryRemove(instanceId, out _);
            Log.Error("Session setup", e);
        }
    }

    private void Attach(AudioSessionControl session, string instanceId, uint processId, AppIdentity identity,
        float volume, bool muted)
    {
        if (_disposed) return;
        AppViewModel? app = Apps.FirstOrDefault(a => a.Key == identity.Key);
        if (app == null)
        {
            app = new AppViewModel(this, identity, _ui);
            // System sounds stays pinned to the top, like the Windows mixer.
            if (processId == 0) Apps.Insert(0, app);
            else Apps.Add(app);
        }
        app.AddSession(session, instanceId, processId, volume, muted);
    }

    // Raised on a COM thread.
    private void OnEndpointVolume(AudioVolumeNotificationData data)
    {
        int volume = ToPercent(data.MasterVolume);
        bool muted = data.Muted;
        _ui.BeginInvoke(() => ApplyExternal(volume, muted));
    }

    private void ApplyExternal(int volume, bool muted)
    {
        if (_disposed) return;
        // Our own changes echo back here; while the user is dragging, a stale echo must not win.
        bool recentLocalChange = Environment.TickCount64 - _localChange < LocalChangeWindowMs;
        bool changed = false;
        if (!recentLocalChange && volume != _volume)
        {
            _volume = volume;
            Raise(nameof(Volume));
            changed = true;
        }
        if (muted != _muted)
        {
            _muted = muted;
            Raise(nameof(IsMuted));
            changed = true;
        }
        if (changed) Raise(nameof(Glyph));
    }

    private static int ToPercent(float scalar) => (int)Math.Round(Math.Clamp(scalar, 0f, 1f) * 100);
}
