using System.IO;

namespace Soundbar.Shell;

/// <summary>Appends unexpected failures to %AppData%\Soundbar\error.log.</summary>
internal static class Log
{
    private static readonly object Gate = new();

    public static void Error(string context, Exception exception) =>
        Append("error.log", $"{DateTime.Now:u}  {context}: {exception}{Environment.NewLine}{Environment.NewLine}");

    /// <summary>Appends a rare state change worth tracing afterwards to %AppData%\Soundbar\trace.log.</summary>
    public static void Info(string context, string message) =>
        Append("trace.log", $"{DateTime.Now:HH:mm:ss.fff}  {context}: {message}{Environment.NewLine}");

    private static void Append(string file, string text)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppSettings.DataFolder);
                string path = Path.Combine(AppSettings.DataFolder, file);
                // A repeating failure must not fill the disk: start over past 1 MB.
                if (File.Exists(path) && new FileInfo(path).Length > 1_000_000) File.Delete(path);
                File.AppendAllText(path, text);
            }
        }
        catch
        {
        }
    }
}
