using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Threading;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;
using Soundbar.ViewModels;

namespace Soundbar.Audio;

/// <summary>Tracks the active devices of one direction (playback or recording) and the default one.</summary>
internal sealed class AudioService : IMMNotificationClient, IDisposable
{
    private readonly Dispatcher _ui;
    private int _refreshQueued;

    // Audio thread only.
    private MMDeviceEnumerator? _enumerator;
    private readonly Dictionary<string, DeviceViewModel> _byId = new();

    private readonly DataFlow _flow;

    // The property sets holding a device's own name ("Headphones") and its adapter's name
    // ("Focusrite USB Audio"); the name shown is built from both.
    private static readonly Guid DeviceNameProperties = new("a45c254e-df1c-4efd-8020-67d146a850e0");
    private static readonly Guid InterfaceNameProperties = new("026e516e-b814-414b-83cd-856d6fef4822");

    /// <param name="flow">Render for playback devices, Capture for microphones and other inputs.</param>
    public AudioService(Dispatcher ui, DataFlow flow)
    {
        _ui = ui;
        _flow = flow;
        AudioThread.Post(() =>
        {
            _enumerator = new MMDeviceEnumerator();
            _enumerator.RegisterEndpointNotificationCallback(this);
            Refresh();
        });
    }

    /// <summary>UI thread. Filled shortly after construction, then kept current.</summary>
    public ObservableCollection<DeviceViewModel> Devices { get; } = new();
    public DeviceViewModel? Default { get; private set; }

    /// <summary>The device list or the default device changed.</summary>
    public event Action? Changed;

    /// <summary>The default device, its volume or its mute state changed.</summary>
    public event Action? DefaultStateChanged;

    public void Dispose() => AudioThread.Post(() =>
    {
        try { _enumerator?.UnregisterEndpointNotificationCallback(this); } catch { }
    });

    // Audio thread: enumerate, then hand the UI a consistent snapshot.
    private void Refresh()
    {
        if (_enumerator == null) return;

        List<MMDevice> active;
        try { active = _enumerator.EnumerateAudioEndPoints(_flow, DeviceState.Active).ToList(); }
        catch { active = new List<MMDevice>(); }

        string? defaultId = null;
        try
        {
            if (_enumerator.HasDefaultAudioEndpoint(_flow, Role.Multimedia))
            {
                using MMDevice current = _enumerator.GetDefaultAudioEndpoint(_flow, Role.Multimedia);
                defaultId = current.ID;
            }
        }
        catch { }

        var snapshot = new List<(DeviceViewModel Device, DeviceName Name)>();
        Dictionary<string, string> standardNames = DeviceName.LoadStandardNames();
        foreach (MMDevice device in active)
        {
            try
            {
                string id = device.ID;
                DeviceName name = DeviceName.Read(device, standardNames);
                if (_byId.TryGetValue(id, out DeviceViewModel? existing))
                {
                    device.Dispose();
                }
                else
                {
                    existing = DeviceViewModel.Create(device, _ui, _flow == DataFlow.Capture);
                    _byId[id] = existing;
                }
                snapshot.Add((existing, name));
            }
            catch
            {
                // Device vanished between enumeration and setup.
                try { device.Dispose(); } catch { }
            }
        }

        foreach (string goneId in _byId.Keys.Except(snapshot.Select(s => s.Device.Id)).ToList())
            _byId.Remove(goneId);

        // Two devices given the same name: only the full names tell them apart.
        var shared = snapshot.GroupBy(s => s.Name.Short, StringComparer.CurrentCultureIgnoreCase)
            .Where(g => g.Count() > 1).SelectMany(g => g).Select(s => s.Device).ToHashSet();
        List<(DeviceViewModel Device, DeviceName Name)> named = snapshot
            .Select(s => shared.Contains(s.Device) ? (s.Device, s.Name with { Short = s.Name.Full }) : s).ToList();

        _ui.BeginInvoke(() => Apply(named, defaultId));
    }

    private void Apply(List<(DeviceViewModel Device, DeviceName Name)> snapshot, string? defaultId)
    {
        var current = snapshot.Select(s => s.Device).ToHashSet();
        for (int i = Devices.Count - 1; i >= 0; i--)
        {
            if (current.Contains(Devices[i])) continue;
            DeviceViewModel gone = Devices[i];
            Devices.RemoveAt(i);
            gone.Dispose();
        }

        foreach ((DeviceViewModel device, DeviceName name) in snapshot)
        {
            device.FullName = name.Full; // first: setting Name is what others react to
            device.Name = name.Short;
            if (!Devices.Contains(device)) Devices.Add(device);
        }

        DeviceViewModel? newDefault = Devices.FirstOrDefault(d => d.Id == defaultId);
        foreach (DeviceViewModel d in Devices) d.IsDefault = d == newDefault;
        if (!ReferenceEquals(newDefault, Default))
        {
            if (Default != null) Default.PropertyChanged -= OnDefaultPropertyChanged;
            Default = newDefault;
            if (Default != null) Default.PropertyChanged += OnDefaultPropertyChanged;
        }

        Changed?.Invoke();
        DefaultStateChanged?.Invoke();
    }

    private void OnDefaultPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeviceViewModel.Volume) or nameof(DeviceViewModel.IsMuted) or nameof(DeviceViewModel.Name))
            DefaultStateChanged?.Invoke();
    }

    // Device notifications arrive in bursts on COM threads; coalesce them into one refresh.
    private void QueueRefresh()
    {
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 1) return;
        AudioThread.Post(() =>
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
            Refresh();
        });
    }

    void IMMNotificationClient.OnDeviceStateChanged(string deviceId, DeviceState newState) => QueueRefresh();
    void IMMNotificationClient.OnDeviceAdded(string pwstrDeviceId) => QueueRefresh();
    void IMMNotificationClient.OnDeviceRemoved(string deviceId) => QueueRefresh();
    void IMMNotificationClient.OnDefaultDeviceChanged(DataFlow flow, Role role, string defaultDeviceId) => QueueRefresh();

    // Fires for every property of every device, often in bursts; only a new name matters here.
    void IMMNotificationClient.OnPropertyValueChanged(string pwstrDeviceId, PropertyKey key)
    {
        if (key.formatId == DeviceNameProperties || key.formatId == InterfaceNameProperties) QueueRefresh();
    }
}
