namespace Soundbar.Shell;

/// <param name="Key">The app's <see cref="Audio.AppIdentity.Key"/>.</param>
/// <param name="Name">Its name when it was hidden, for the list in settings.</param>
internal sealed record HiddenApp(string Key, string Name);

/// <summary>
/// The apps left out of the mixer. They keep playing and keep their volume; only their row is
/// not shown. UI thread only.
/// </summary>
internal static class HiddenApps
{
    private static AppSettings? _settings;

    public static event Action? Changed;

    public static void Attach(AppSettings settings) => _settings = settings;

    public static IReadOnlyList<HiddenApp> All => _settings?.HiddenApps ?? (IReadOnlyList<HiddenApp>)Array.Empty<HiddenApp>();

    /// <summary>False for apps known only by process id: that would not match the next time they run.</summary>
    public static bool CanHide(string key) => !key.StartsWith("pid:", StringComparison.Ordinal);

    public static bool Contains(string key) => All.Any(a => Matches(a, key));

    public static void Hide(string key, string name)
    {
        if (_settings == null || Contains(key)) return;
        _settings.HiddenApps.Add(new HiddenApp(key, name));
        Commit();
    }

    public static void Show(string key)
    {
        if (_settings == null || _settings.HiddenApps.RemoveAll(a => Matches(a, key)) == 0) return;
        Commit();
    }

    private static bool Matches(HiddenApp app, string key) =>
        string.Equals(app.Key, key, StringComparison.OrdinalIgnoreCase);

    private static void Commit()
    {
        _settings!.Save();
        Changed?.Invoke();
    }
}
