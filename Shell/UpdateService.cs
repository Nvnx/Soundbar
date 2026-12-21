using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Soundbar.Shell;

/// <summary>
/// New versions come from the project's GitHub releases, the way BotBar, NewStart and Monifocus
/// get theirs.
/// <para>
/// A copy installed by <c>Soundbar-Setup.exe</c> downloads the new setup and runs it silently; the
/// setup closes Soundbar, installs and starts the new version. The portable <c>Soundbar.exe</c>
/// downloads the new exe and swaps it in over itself. Either file must come from this repository's
/// own release downloads, be a Windows program, and match the SHA-256 checksum GitHub publishes
/// for it. A build run from source cannot update itself and is sent to the release page instead.
/// </para>
/// <para>
/// <c>SOUNDBAR_RELEASE_API</c> points the check at another address, for testing with a fake
/// release.
/// </para>
/// </summary>
internal static class UpdateService
{
    public const string Repository = "Nvnx/Soundbar";

    public static readonly string ReleasePage = $"https://github.com/{Repository}/releases/latest";

    private static readonly string DownloadRoot = $"https://github.com/{Repository}/releases/download/";

    private static string ReleaseApi =>
        Environment.GetEnvironmentVariable("SOUNDBAR_RELEASE_API") is { Length: > 0 } custom
            ? custom
            : $"https://api.github.com/repos/{Repository}/releases/latest";

    public const string PortableAsset = "Soundbar.exe";
    public const string SetupAsset    = "Soundbar-Setup.exe";

    /// <summary>The setup's switches for an update: no pages, no questions, no restart.</summary>
    public const string SetupArguments = "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART";

    private const string TempPrefix = "Soundbar-update-";

    private const long MaxDownloadBytes = 300L * 1024 * 1024;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(5) };

    public static Version CurrentVersion =>
        typeof(App).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);

    public sealed record Release(string Version, string Page, string? DownloadUrl, string? Sha256);

    // --- What kind of copy this is ---

    /// <summary>
    /// Whether this is the published single-file exe. The empty assembly path the analyser warns
    /// about (IL3000) is exactly the sign being asked for.
    /// </summary>
#pragma warning disable IL3000
    public static bool IsSingleFile => string.IsNullOrEmpty(typeof(App).Assembly.Location);
#pragma warning restore IL3000

    public enum CopyKind { Installed, Portable, Source }

    /// <summary>
    /// How this copy came to be here: put in place by the setup, the portable exe, or a build from
    /// source. Only the published single file is a release.
    /// </summary>
    public static CopyKind Kind
    {
        get
        {
            if (!IsSingleFile || string.IsNullOrEmpty(Environment.ProcessPath)) return CopyKind.Source;

            // The setup leaves its uninstaller beside the exe it installed.
            return File.Exists(Path.Combine(Path.GetDirectoryName(Environment.ProcessPath)!, "unins000.exe"))
                ? CopyKind.Installed
                : CopyKind.Portable;
        }
    }

    /// <summary>Whether this copy is a release that can update itself.</summary>
    public static bool CanUpdateItself => Kind != CopyKind.Source;

    /// <summary>The release download this copy updates from.</summary>
    internal static string? AssetFor(CopyKind kind) => kind switch
    {
        CopyKind.Installed => SetupAsset,
        CopyKind.Portable  => PortableAsset,
        _                  => null,
    };

    /// <summary>Whether this copy can install <paramref name="release"/> by itself.</summary>
    public static bool CanInstall(Release release) =>
        CanUpdateItself && release.DownloadUrl is not null && release.Sha256 is not null;

    // --- Checking ---

    /// <summary>The latest release when it is newer than this copy, else null. Throws when the check fails.</summary>
    public static async Task<Release?> CheckAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, ReleaseApi);
        request.Headers.UserAgent.ParseAdd($"Soundbar/{CurrentVersion.ToString(3)}");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");

        using var response = await Http.SendAsync(request).ConfigureAwait(false);

        // Nothing published yet.
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();

        return ReadRelease(await response.Content.ReadAsStringAsync().ConfigureAwait(false), CurrentVersion, AssetFor(Kind));
    }

    /// <summary>
    /// The release GitHub describes in <paramref name="json"/> when it is newer than
    /// <paramref name="current"/>, else null. The download is only filled in when the release has
    /// <paramref name="wantedAsset"/> with a SHA-256 digest, at this repository's own download
    /// address.
    /// </summary>
    internal static Release? ReadRelease(string json, Version current, string? wantedAsset)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;

        string tag = Text(root, "tag_name");
        if (ParseVersion(tag) is not { } latest || latest <= current) return null;

        string page = Text(root, "html_url");
        if (!page.StartsWith($"https://github.com/{Repository}/releases/", StringComparison.Ordinal)) page = ReleasePage;

        string? url = null, sha = null;
        if (wantedAsset is not null && root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                if (Text(asset, "name") != wantedAsset) continue;

                string link   = Text(asset, "browser_download_url");
                var    digest = Regex.Match(Text(asset, "digest"), "^sha256:([0-9a-fA-F]{64})$");

                if (digest.Success && link.StartsWith(DownloadRoot, StringComparison.Ordinal))
                {
                    url = link;
                    sha = digest.Groups[1].Value.ToLowerInvariant();
                }
            }
        }

        return new Release(latest.ToString(3), page, url, sha);
    }

    /// <summary>"v1.2" → 1.2.0, or null when it is not a plain version number.</summary>
    public static Version? ParseVersion(string? text)
    {
        var m = Regex.Match(text?.Trim() ?? "", @"^[vV]?(\d+)(?:\.(\d+))?(?:\.(\d+))?$");
        if (!m.Success) return null;

        static int Part(Group g) => g.Success ? int.Parse(g.Value) : 0;
        return new Version(Part(m.Groups[1]), Part(m.Groups[2]), Part(m.Groups[3]));
    }

    private static string Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : "";

    // --- Installing ---

    /// <summary>What to start once this copy has exited, to finish an update.</summary>
    public sealed record Handover(string Program, string Arguments);

    /// <summary>
    /// Downloads and checks the update, and puts it in place as far as this copy can while it is
    /// still running: the portable exe is swapped in now (a running exe can be renamed, not
    /// overwritten); the setup is left ready to run. Throws with a message fit to show.
    /// </summary>
    public static async Task<Handover> PrepareAsync(Release release)
    {
        if (!CanInstall(release)) throw new InvalidOperationException("This copy of Soundbar can't update itself.");

        string exe = Environment.ProcessPath!;

        if (Kind == CopyKind.Installed)
        {
            string folder = Path.Combine(Path.GetTempPath(), TempPrefix + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(folder);
            string setup = Path.Combine(folder, SetupAsset);
            try
            {
                await DownloadVerifiedAsync(release.DownloadUrl!, release.Sha256!, setup).ConfigureAwait(false);
            }
            catch
            {
                TryDeleteFolder(folder);
                throw;
            }

            return new Handover(setup, SetupArguments);
        }
        string download = exe + ".download", old = exe + ".old";
        try
        {
            await DownloadVerifiedAsync(release.DownloadUrl!, release.Sha256!, download).ConfigureAwait(false);

            File.Delete(old);
            File.Move(exe, old);
            try
            {
                File.Move(download, exe);
            }
            catch
            {
                File.Move(old, exe);   // put the working copy back
                throw;
            }
        }
        finally
        {
            TryDelete(download);       // already gone after a successful swap
        }

        return new Handover(exe, App.RestartedSwitch);
    }

    private static async Task DownloadVerifiedAsync(string url, string sha256, string destination)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd($"Soundbar/{CurrentVersion.ToString(3)}");

            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            // GitHub hands the file over from its own CDN; the address it ends at is not ours to
            // check, but the checksum below is, and it is what the release published.
            using var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false);
            await using (var file = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None))
                await CopyVerifiedAsync(source, file, sha256).ConfigureAwait(false);
        }
        catch
        {
            TryDelete(destination);
            throw;
        }
    }

    /// <summary>
    /// Copies <paramref name="source"/> to <paramref name="destination"/>, then throws unless it was
    /// a Windows program of a sensible size whose SHA-256 is <paramref name="sha256"/>.
    /// </summary>
    internal static async Task CopyVerifiedAsync(Stream source, Stream destination, string sha256, long maxBytes = MaxDownloadBytes)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        long size = 0;
        var head = new List<byte>(2);
        var buffer = new byte[81920];
        int read;
        while ((read = await source.ReadAsync(buffer).ConfigureAwait(false)) > 0)
        {
            size += read;
            if (size > maxBytes) throw new InvalidDataException("The download is far too large.");
            for (int i = 0; i < read && head.Count < 2; i++) head.Add(buffer[i]);

            hash.AppendData(buffer, 0, read);
            await destination.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
        }

        if (head is not [(byte)'M', (byte)'Z'])
            throw new InvalidDataException("The download isn't a Windows program.");

        if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The download doesn't match its published checksum.");
    }

    // --- Leftovers ---

    /// <summary>
    /// The exe an update replaced. It stays locked until the copy that ran it has fully exited, so
    /// this keeps trying for a while.
    /// </summary>
    public static void RemoveLeftovers()
    {
        if (Environment.ProcessPath is not { } exe) return;

        _ = Task.Run(async () =>
        {
            for (int attempt = 0; attempt < 10; attempt++)
            {
                bool left = false;
                foreach (var path in new[] { exe + ".old", exe + ".download" })
                {
                    if (!File.Exists(path)) continue;
                    try { File.Delete(path); }
                    catch { left = true; }
                }

                // Setups from earlier updates, once they have finished running.
                try
                {
                    foreach (var folder in Directory.EnumerateDirectories(Path.GetTempPath(), TempPrefix + "*"))
                    {
                        if (Directory.GetLastWriteTimeUtc(folder) < DateTime.UtcNow.AddMinutes(-5)) TryDeleteFolder(folder);
                    }
                }
                catch { }

                if (!left) return;
                await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
        });
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch { }
    }

    private static void TryDeleteFolder(string path)
    {
        try { Directory.Delete(path, recursive: true); } catch { }
    }
}
