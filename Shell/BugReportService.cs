using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using Soundbar.Interop;

namespace Soundbar.Shell;

/// <summary>
/// Bug reports sent from inside the app to nvnx.dev, in the same form BotBar, NewStart and
/// Monifocus send theirs: <c>{ app, version, message, log, contact }</c> as JSON, answered with 201
/// and <c>{"ok": true}</c>, or an error status and <c>{"ok": false, "error": "text to show"}</c>.
/// <para>
/// Nothing leaves the machine until the user presses Send. The log is the end of Soundbar's own
/// trace.log and error.log, with the profile folder, account name and computer name taken out
/// first.
/// </para>
/// <para>
/// <c>SOUNDBAR_BUG_API</c> points it at another address, for testing against a fake server.
/// </para>
/// </summary>
internal static class BugReportService
{
    public const int MessageMax = 4000;   // characters, as the server counts them
    public const int ContactMax = 200;
    private const int LogMax    = 60_000;
    private const int BodyMax   = 100_000; // bytes
    private const int VersionMax = 40;

    internal const string LogMark = "--- log ---\n";

    public static string Endpoint =>
        Environment.GetEnvironmentVariable("SOUNDBAR_BUG_API") is { Length: > 0 } custom
            ? custom
            : "https://nvnx.dev/api/bug-report";

    public static string Version =>
        typeof(App).Assembly.GetName().Version?.ToString(3) ?? "dev";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    // --- Building the report ---

    /// <summary>App, Windows and display details, a few settings, then the end of the logs.</summary>
    public static string BuildLog(string details) => BuildLog(details, AppSettings.DataFolder);

    internal static string BuildLog(string details, string logFolder)
    {
        var head = new StringBuilder();
        head.Append("Soundbar ").Append(Version).Append(" (").Append(BuildKind()).Append(")\n");
        head.Append(WindowsVersion()).Append('\n');

        try
        {
            var screens = new List<MONITORINFO>();
            Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr _, ref RECT _, IntPtr _) =>
            {
                var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
                if (Native.GetMonitorInfo(monitor, ref info)) screens.Add(info);
                return true;
            }, IntPtr.Zero);

            head.Append("Monitors: ").Append(screens.Count).Append('\n');
            for (int i = 0; i < screens.Count; i++)
            {
                var b = screens[i].rcMonitor;
                head.Append("  ").Append(i + 1).Append(": ").Append(b.Right - b.Left).Append('x').Append(b.Bottom - b.Top)
                    .Append(" at ").Append(b.Left).Append(',').Append(b.Top)
                    .Append((screens[i].dwFlags & 1) != 0 ? " (primary)" : "").Append('\n');   // MONITORINFOF_PRIMARY
            }
        }
        catch { head.Append("Monitors: unknown\n"); }

        if (!string.IsNullOrWhiteSpace(details)) head.Append(details.TrimEnd()).Append('\n');
        head.Append('\n').Append(LogMark);

        // The trace first, so the oldest of it is what a cut drops before any error.
        string trace  = ReadLog(Path.Combine(logFolder, "trace.log"));
        string errors = ReadLog(Path.Combine(logFolder, "error.log"));

        var log = new StringBuilder();
        if (trace.Length > 0)  log.Append("[trace.log]\n").Append(trace.TrimEnd()).Append("\n\n");
        if (errors.Length > 0) log.Append("[error.log]\n").Append(errors.TrimEnd()).Append('\n');

        // Names are hidden before trimming, so a cut cannot leave half a path unrecognised.
        string text = HideNames(log.ToString());
        if (string.IsNullOrWhiteSpace(text)) text = "nothing logged";

        int room = Math.Max(0, LogMax - head.Length);
        if (text.Length > room) text = text[^room..];

        return head + text;
    }

    /// <summary>The JSON to send, as UTF-8. The oldest log text is dropped if it is too large.</summary>
    public static byte[] BuildBody(string message, string log, string contact)
    {
        string version = Version.Length > VersionMax ? Version[..VersionMax] : Version;

        while (true)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string>
            {
                ["app"]     = "Soundbar",
                ["version"] = version,
                ["message"] = message,
                ["log"]     = log,
                ["contact"] = contact,
            });

            if (bytes.Length <= BodyMax || log.Length == 0) return bytes;

            // A character is at most 6 bytes of JSON, so this never drops too much.
            int cut  = Math.Max(1, (bytes.Length - BodyMax) / 6);
            int at   = log.IndexOf(LogMark, StringComparison.Ordinal);
            int from = at >= 0 ? at + LogMark.Length : 0;

            if (log.Length - from > cut) log = log[..from] + log[(from + cut)..];
            else if (log.Length > cut)   log = log[cut..];
            else                         log = "";
        }
    }

    // --- Sending ---

    /// <summary>Null once the server has accepted the report, else text to show.</summary>
    public static async Task<string?> SendAsync(byte[] body)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Endpoint)
            {
                Content = new ByteArrayContent(body),
            };
            request.Content.Headers.ContentType = new("application/json") { CharSet = "utf-8" };
            request.Headers.UserAgent.ParseAdd($"Soundbar/{Version}");

            using var response = await Http.SendAsync(request).ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);

            return Interpret((int)response.StatusCode, text);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            Log.Info("Bug report", $"not sent: {ex.GetType().Name}: {ex.Message}");
            return "Couldn't reach the server. Check your internet connection.";
        }
        catch (Exception ex)
        {
            Log.Error("Sending a bug report", ex);
            return "Something went wrong while sending the report.";
        }
    }

    /// <summary>Null when the server's answer means the report arrived, else text to show.</summary>
    internal static string? Interpret(int status, string text)
    {
        (bool ok, string? said) = ReadReply(text);

        if (status == 201 && ok) return null;
        if (said is not null) return said;

        return status is >= 200 and < 300
            ? "The server didn't confirm that it received the report."
            : $"The server couldn't take the report (error {status}).";
    }

    private static (bool Ok, string? Error) ReadReply(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (false, null);

            bool ok = root.TryGetProperty("ok", out var o) && o.ValueKind == JsonValueKind.True;

            string? error = null;
            if (root.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String &&
                e.GetString() is { } s && !string.IsNullOrWhiteSpace(s))
            {
                error = s.Trim();
                if (error.Length > 300) error = error[..300];
            }

            return (ok, error);
        }
        catch
        {
            return (false, null);
        }
    }

    // --- Pieces ---

    /// <summary>A log file's text, read the way it is shared; empty when there is none.</summary>
    private static string ReadLog(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                                              FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (FileNotFoundException) { return ""; }
        catch (DirectoryNotFoundException) { return ""; }
        catch (Exception) { return $"({Path.GetFileName(path)} could not be read)"; }
    }

    private static string BuildKind() =>
        UpdateService.Kind == UpdateService.CopyKind.Installed ? "installed exe"
        : UpdateService.Kind == UpdateService.CopyKind.Portable ? "portable exe"
        : AppContext.BaseDirectory.Contains(@"\bin\Debug\", StringComparison.OrdinalIgnoreCase) ? "debug build"
        : "folder build";

    private static string WindowsVersion()
    {
        var os = Environment.OSVersion.Version;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            string display = key?.GetValue("DisplayVersion") as string ?? "";
            object? ubr    = key?.GetValue("UBR");
            return $"Windows {(os.Build >= 22000 ? 11 : os.Major)} {display} (version {os.Major}.{os.Minor}.{os.Build}.{ubr})".Replace("  ", " ");
        }
        catch
        {
            return $"Windows (version {os})";
        }
    }

    /// <summary>Takes the profile path, account name and computer name out of text that leaves the PC.</summary>
    public static string HideNames(string text)
    {
        if (string.IsNullOrEmpty(text)) return text;

        var homes = new[]
            {
                Environment.GetEnvironmentVariable("USERPROFILE"),
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            }
            .Where(h => !string.IsNullOrEmpty(h) && h!.Length > 3)
            .Select(h => h!.TrimEnd('\\', '/'))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(h => h.Length)
            .ToList();

        foreach (var home in homes)
        {
            // As written, with forward slashes, and with doubled backslashes as JSON writes it.
            foreach (var form in new[] { home, home.Replace('\\', '/'), home.Replace(@"\", @"\\") })
                text = Regex.Replace(text, Regex.Escape(form), "<profile>", RegexOptions.IgnoreCase);
        }

        // Other spellings of a user folder, such as the short NAME~1 form.
        text = Regex.Replace(text, @"(?i)\b(users(?:\\{1,2}|/))[^\\/\r\n""'<>:]+", "$1<user>");

        var names = new List<(string Name, string As)>
        {
            (Environment.UserName, "<user>"),
        };
        names.AddRange(homes.Select(h => (Path.GetFileName(h), "<user>")));
        names.Add((Environment.MachineName, "<computer>"));
        names.Add((Environment.UserDomainName, "<computer>"));

        foreach (var (name, placeholder) in names)
        {
            if (string.IsNullOrEmpty(name) || name.Length <= 1) continue;
            text = Regex.Replace(text, @"(?<![^\W_])" + Regex.Escape(name) + @"(?![^\W_])",
                                 placeholder, RegexOptions.IgnoreCase);
        }

        return text;
    }
}
