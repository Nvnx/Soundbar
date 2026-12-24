using Microsoft.Win32;
using NAudio.CoreAudioApi;

namespace Soundbar.Audio;

/// <summary>What a device is called.</summary>
/// <param name="Short">
/// The name to show: only the device's own name ("Desk speakers") when the user renamed it, else
/// the same as <paramref name="Full"/>.
/// </param>
/// <param name="Full">Windows' full name, with the hardware in brackets: "Speakers (Realtek USB2.0 Audio)".</param>
internal sealed record DeviceName(string Short, string Full)
{
    // PKEY_Device_DeviceDesc: the device's own name, the part Windows lets the user change.
    private static readonly PropertyKey OwnName = new(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 2);

    // PKEY_AudioEndpoint_JackSubType: the kind of jack, as the id of a media category.
    private static readonly PropertyKey JackKind = new(new Guid("1da5d803-d492-4edd-8c23-e0c0ffee7f0e"), 8);

    /// <param name="standardNames">From <see cref="LoadStandardNames"/>.</param>
    public static DeviceName Read(MMDevice device, Dictionary<string, string> standardNames)
    {
        string full;
        try { full = device.FriendlyName; }
        catch { return new DeviceName("Audio device", "Audio device"); }

        try
        {
            if (Text(device, OwnName) is { } own && !string.IsNullOrWhiteSpace(own) && IsRenamed(own, Text(device, JackKind), standardNames))
                return new DeviceName(own, full);
        }
        catch
        {
            // No own name to be had: the full one will do.
        }
        return new DeviceName(full, full);
    }

    /// <summary>
    /// Windows does not record that a device was renamed. A device starts out named after its kind
    /// of jack, though, so one called anything else was renamed: "Speakers" on a headphone jack, say.
    /// Where the kind has no name (monitors, some Bluetooth devices), any standard name counts as
    /// not renamed. Those names say little without the hardware's, so they keep it.
    /// </summary>
    private static bool IsRenamed(string own, string? jackKind, Dictionary<string, string> standardNames)
    {
        if (jackKind != null && standardNames.TryGetValue(jackKind, out string? original))
            return !string.Equals(own, original, StringComparison.CurrentCultureIgnoreCase);
        return !standardNames.ContainsValue(own);
    }

    private static string? Text(MMDevice device, PropertyKey key) =>
        device.Properties.Contains(key) ? device.Properties[key].Value as string : null;

    /// <summary>Windows' names for kinds of jack ("Speakers", "Headphones") by category id, in the system's language.</summary>
    public static Dictionary<string, string> LoadStandardNames()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using RegistryKey? categories = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\MediaCategories");
            foreach (string id in categories?.GetSubKeyNames() ?? Array.Empty<string>())
            {
                using RegistryKey? category = categories!.OpenSubKey(id);
                if (category?.GetValue("Name") is string { Length: > 0 } name) names[id] = name;
            }
        }
        catch
        {
        }
        return names;
    }
}
