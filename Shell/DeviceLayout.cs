using Soundbar.ViewModels;

namespace Soundbar.Shell;

/// <param name="Id">The device's endpoint id.</param>
/// <param name="Name">Its name when it was hidden.</param>
internal sealed record HiddenDevice(string Id, string Name);

/// <summary>
/// The user's order for devices, and the devices they chose to leave out of Soundbar's lists.
/// Devices never placed sort after the placed ones, by name. UI thread only.
/// </summary>
internal static class DeviceLayout
{
    private static AppSettings? _settings;

    /// <summary>The order or the hidden set changed.</summary>
    public static event Action? Changed;

    public static void Attach(AppSettings settings) => _settings = settings;

    public static bool IsHidden(string id) =>
        _settings?.HiddenDevices.Any(d => Same(d.Id, id)) == true;

    /// <summary>The devices in the user's order.</summary>
    public static List<DeviceViewModel> Order(IEnumerable<DeviceViewModel> devices)
    {
        List<string> order = _settings?.DeviceOrder ?? new List<string>();
        return devices
            .Select(d => (Device: d, Index: order.FindIndex(id => Same(id, d.Id))))
            .OrderBy(x => x.Index < 0 ? int.MaxValue : x.Index)
            .ThenBy(x => x.Device.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => x.Device)
            .ToList();
    }

    /// <summary>
    /// The devices to list: in order, without hidden ones. The default device always stays,
    /// so the flyout and pickers never lose what is actually playing.
    /// </summary>
    public static List<DeviceViewModel> Visible(IEnumerable<DeviceViewModel> devices) =>
        Order(devices).Where(d => d.IsDefault || !IsHidden(d.Id)).ToList();

    /// <summary>Moves a device one place up (-1) or down (+1) among <paramref name="devices"/>.</summary>
    public static void Move(IEnumerable<DeviceViewModel> devices, string id, int delta)
    {
        if (_settings == null) return;
        List<DeviceViewModel> ordered = Order(devices);
        int from = ordered.FindIndex(d => Same(d.Id, id));
        int to = from + delta;
        if (from < 0 || to < 0 || to >= ordered.Count) return;
        (ordered[from], ordered[to]) = (ordered[to], ordered[from]);

        // Write this group's whole order, keeping places of devices not connected right now.
        var ids = ordered.Select(d => d.Id).ToList();
        _settings.DeviceOrder = ids.Concat(_settings.DeviceOrder.Where(o => !ids.Any(i => Same(i, o)))).ToList();
        Commit();
    }

    public static void Hide(string id, string name)
    {
        if (_settings == null || IsHidden(id)) return;
        _settings.HiddenDevices.Add(new HiddenDevice(id, name));
        Commit();
    }

    public static void Show(string id)
    {
        if (_settings == null || _settings.HiddenDevices.RemoveAll(d => Same(d.Id, id)) == 0) return;
        Commit();
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static void Commit()
    {
        _settings!.Save();
        Changed?.Invoke();
    }
}
