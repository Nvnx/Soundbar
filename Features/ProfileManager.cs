using Soundbar.Audio;
using Soundbar.Interop;
using Soundbar.Shell;
using Soundbar.ViewModels;

namespace Soundbar.Features;

/// <summary>
/// Audio profiles: saved default devices plus each app's volume and mute, switched to as one.
/// Apps a profile lists that are not running yet get their level when they start, for as long
/// as that profile is the one last switched to. UI thread only.
/// </summary>
internal sealed class ProfileManager
{
    private readonly AudioService _playback, _recording;
    private readonly AppTracker _apps;
    private readonly AppSettings _settings;

    public ProfileManager(AudioService playback, AudioService recording, AppTracker apps, AppSettings settings)
    {
        _playback = playback;
        _recording = recording;
        _apps = apps;
        _settings = settings;
        _apps.AppStarted += OnAppStarted;
    }

    public bool Enabled => _settings.ProfilesEnabled;
    public IReadOnlyList<AudioProfile> All => _settings.Profiles;

    /// <summary>The profile switched to last, until another one is (not kept across restarts).</summary>
    public AudioProfile? Active { get; private set; }

    /// <summary>Saves the current devices and app levels as a new profile.</summary>
    public AudioProfile AddFromCurrent()
    {
        int number = 1;
        while (All.Any(p => p.Name == "Profile " + number)) number++;
        var profile = new AudioProfile { Name = "Profile " + number };
        Capture(profile);
        _settings.Profiles.Add(profile);
        _settings.Save();
        return profile;
    }

    /// <summary>Replaces a profile's devices and app levels with the current ones.</summary>
    public void Capture(AudioProfile profile)
    {
        profile.OutputId = _playback.Default?.Id;
        profile.OutputName = _playback.Default?.Name;
        profile.InputId = _recording.Default?.Id;
        profile.InputName = _recording.Default?.Name;
        profile.Apps = _apps.All
            .Where(a => !a.Key.StartsWith("pid:", StringComparison.Ordinal))
            .GroupBy(a => a.Key, StringComparer.OrdinalIgnoreCase)
            .Select(g => new ProfileApp { Key = g.Key, Name = g.First().Name, Volume = g.First().Volume, Muted = g.First().IsMuted })
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
        _settings.Save();
    }

    public void Remove(AudioProfile profile)
    {
        _settings.Profiles.Remove(profile);
        if (Active == profile) Active = null;
        _settings.Save();
    }

    /// <summary>Switches to a profile. Devices that are not connected are left as they are.</summary>
    public void Apply(AudioProfile profile)
    {
        Active = profile;
        if (profile.OutputId is { } output && _playback.Devices.Any(d => SameId(d.Id, output)) &&
            !SameId(_playback.Default?.Id, output))
            DefaultDevice.Set(output);
        // Chat apps listen on the communications role, so the microphone takes both (as in the picker).
        if (profile.InputId is { } input && _recording.Devices.Any(d => SameId(d.Id, input)) &&
            !SameId(_recording.Default?.Id, input))
        {
            DefaultDevice.Set(input);
            DefaultDevice.SetCommunications(input);
        }
        foreach (AppViewModel app in _apps.All) ApplyTo(profile, app);
    }

    private void OnAppStarted(AppViewModel app)
    {
        if (Enabled && Active != null && All.Contains(Active)) ApplyTo(Active, app);
    }

    private static void ApplyTo(AudioProfile profile, AppViewModel app)
    {
        ProfileApp? entry = profile.Apps.FirstOrDefault(a => string.Equals(a.Key, app.Key, StringComparison.OrdinalIgnoreCase));
        if (entry == null) return;
        app.Volume = entry.Volume;
        app.IsMuted = entry.Muted;
    }

    /// <summary>One line on what a profile holds, for the settings page.</summary>
    public static string Describe(AudioProfile profile)
    {
        var parts = new List<string>();
        if (profile.OutputName != null) parts.Add("Output: " + profile.OutputName);
        if (profile.InputName != null) parts.Add("Input: " + profile.InputName);
        parts.Add(profile.Apps.Count == 1 ? "1 app" : profile.Apps.Count + " apps");
        return string.Join("\n", parts);
    }

    private static bool SameId(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
