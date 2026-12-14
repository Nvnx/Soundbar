namespace Soundbar.Features;

/// <param name="Key">The app's <see cref="Audio.AppIdentity.Key"/>.</param>
/// <param name="Name">Its name when it was chosen, for the settings page.</param>
internal sealed record AppRef(string Key, string Name);

/// <summary>One app's level in a profile.</summary>
internal sealed class ProfileApp
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public int Volume { get; set; }
    public bool Muted { get; set; }
}

/// <summary>A saved set of default devices and app levels, switched to as one.</summary>
internal sealed class AudioProfile
{
    public string Name { get; set; } = "";

    /// <summary>Default playback and recording device; null leaves it as it is.</summary>
    public string? OutputId { get; set; }
    public string? OutputName { get; set; }
    public string? InputId { get; set; }
    public string? InputName { get; set; }

    public List<ProfileApp> Apps { get; set; } = new();

    /// <summary>MOD_* flags and virtual key of the shortcut that switches to it; 0 key means none.</summary>
    public int HotkeyModifiers { get; set; }
    public int HotkeyKey { get; set; }
}

/// <summary>What happens while one playback device is connected.</summary>
internal sealed class DeviceRule
{
    public string DeviceId { get; set; } = "";
    public string DeviceName { get; set; } = "";

    /// <summary>The device becomes the default while connected; the previous one comes back after.</summary>
    public bool MakeDefault { get; set; } = true;

    /// <summary>Apps moved to the device while connected, and back to the default after.</summary>
    public List<AppRef> Apps { get; set; } = new();
}
