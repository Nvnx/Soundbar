using System.Collections.Specialized;
using System.Windows.Threading;
using Soundbar.Audio;
using Soundbar.ViewModels;

namespace Soundbar.Features;

/// <summary>Every app row on every playback device, and word when a new one appears. UI thread only.</summary>
internal sealed class AppTracker
{
    private readonly AudioService _playback;
    private readonly Dispatcher _ui;
    private readonly HashSet<DeviceViewModel> _watched = new();

    public AppTracker(AudioService playback, Dispatcher ui)
    {
        _playback = playback;
        _ui = ui;
        _playback.Changed += Sync;
        Sync();
    }

    /// <summary>
    /// A new app row, on any device, once its first session is attached (so its volume and
    /// process ids are known). Also raised for the rows of a device that just appeared.
    /// </summary>
    public event Action<AppViewModel>? AppStarted;

    public IEnumerable<AppViewModel> All => _playback.Devices.SelectMany(d => d.Apps);

    /// <summary>The running apps, one entry per app, for "add app" pickers. Leaves out apps known only by process id.</summary>
    public List<AppRef> Running() => All
        .Where(a => !a.Key.StartsWith("pid:", StringComparison.Ordinal))
        .GroupBy(a => a.Key, StringComparer.OrdinalIgnoreCase)
        .Select(g => new AppRef(g.Key, g.First().Name))
        .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
        .ToList();

    private void Sync()
    {
        foreach (DeviceViewModel device in _playback.Devices.Where(d => _watched.Add(d)).ToList())
        {
            device.Apps.CollectionChanged += OnAppsChanged;
            foreach (AppViewModel app in device.Apps) Announce(app);
        }
        foreach (DeviceViewModel gone in _watched.Except(_playback.Devices).ToList())
        {
            gone.Apps.CollectionChanged -= OnAppsChanged;
            _watched.Remove(gone);
        }
    }

    private void OnAppsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action != NotifyCollectionChangedAction.Add || e.NewItems == null) return;
        foreach (AppViewModel app in e.NewItems) Announce(app);
    }

    // A row is added to its device's list just before its first session is attached to it:
    // wait for that.
    private void Announce(AppViewModel app) => _ui.BeginInvoke(() =>
    {
        if (app.Device.Apps.Contains(app)) AppStarted?.Invoke(app);
    });
}
