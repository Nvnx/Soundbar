using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Soundbar.Interop;

namespace Soundbar.Audio;

/// <summary>What an audio session is shown as: one row per <see cref="Key"/>.</summary>
internal sealed record AppIdentity(string Key, string Name, ImageSource? Icon, string Glyph);

internal static class AppInfo
{
    private const string AppGlyph = "";
    private const string SystemGlyph = "";
    private const int IconSize = 64;

    private static readonly ConcurrentDictionary<string, AppIdentity> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly AppIdentity SystemSounds = new("system-sounds", "System sounds", null, SystemGlyph);

    [ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr bindContext, ref Guid handler, ref Guid riid, out IntPtr result);
        [PreserveSig] int GetParent(out IntPtr parent);
        [PreserveSig] int GetDisplayName(uint sigdn, out IntPtr name);
        [PreserveSig] int GetAttributes(uint mask, out uint attributes);
        [PreserveSig] int Compare(IntPtr other, uint hint, out int order);
    }

    [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellItemImageFactory
    {
        [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr bitmap);
    }

    /// <summary>Resolves the app behind a session. Returns null when the process is already gone.</summary>
    public static AppIdentity? Resolve(uint processId, bool isSystemSounds)
    {
        if (isSystemSounds || processId == 0) return SystemSounds;

        string? path = null, appId = null;
        IntPtr process = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, processId);
        if (process != IntPtr.Zero)
        {
            try
            {
                path = QueryPath(process);
                appId = QueryAppId(process);
            }
            finally
            {
                Native.CloseHandle(process);
            }
        }
        else
        {
            try
            {
                using var p = Process.GetProcessById((int)processId);
                return new AppIdentity("pid:" + processId, p.ProcessName, null, AppGlyph);
            }
            catch
            {
                return null;
            }
        }

        string key = appId ?? path ?? "pid:" + processId;
        return Cache.GetOrAdd(key, _ => Build(key, appId, path, processId));
    }

    private static AppIdentity Build(string key, string? appId, string? path, uint processId)
    {
        string? name = null;
        ImageSource? icon = null;

        if (appId != null) TryShellItem(@"shell:AppsFolder\" + appId, out name, out icon);

        if (path != null)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                try { name = FileVersionInfo.GetVersionInfo(path).FileDescription?.Trim(); } catch { }
                if (string.IsNullOrWhiteSpace(name)) name = Path.GetFileNameWithoutExtension(path);
            }
            if (icon == null) TryShellItem(path, out _, out icon);
        }

        return new AppIdentity(key, string.IsNullOrWhiteSpace(name) ? "Process " + processId : name, icon, AppGlyph);
    }

    private static string? QueryPath(IntPtr process)
    {
        var buffer = new StringBuilder(1024);
        uint size = (uint)buffer.Capacity;
        return Native.QueryFullProcessImageName(process, 0, buffer, ref size) ? buffer.ToString() : null;
    }

    private static string? QueryAppId(IntPtr process)
    {
        var buffer = new StringBuilder(256);
        uint length = (uint)buffer.Capacity;
        return Native.GetApplicationUserModelId(process, ref length, buffer) == 0 && buffer.Length > 0
            ? buffer.ToString()
            : null;
    }

    private static void TryShellItem(string parsingName, out string? name, out ImageSource? icon)
    {
        name = null;
        icon = null;
        try
        {
            Guid iid = typeof(IShellItem).GUID;
            if (Native.SHCreateItemFromParsingName(parsingName, IntPtr.Zero, ref iid, out object? item) != 0 || item == null)
                return;
            try
            {
                if (((IShellItem)item).GetDisplayName(0, out IntPtr namePtr) == 0 && namePtr != IntPtr.Zero)
                {
                    name = Marshal.PtrToStringUni(namePtr);
                    Marshal.FreeCoTaskMem(namePtr);
                }

                const int iconOnly = 0x4;
                var size = new SIZE { cx = IconSize, cy = IconSize };
                if (((IShellItemImageFactory)item).GetImage(size, iconOnly, out IntPtr bitmap) == 0 && bitmap != IntPtr.Zero)
                {
                    try { icon = ToImageSource(bitmap); }
                    finally { Native.DeleteObject(bitmap); }
                }
            }
            finally
            {
                Marshal.ReleaseComObject(item);
            }
        }
        catch
        {
            // Shell lookups are best-effort; the row falls back to a generic glyph.
        }
    }

    private static ImageSource? ToImageSource(IntPtr bitmap)
    {
        if (Native.GetObject(bitmap, Marshal.SizeOf<BITMAP>(), out BITMAP info) == 0) return null;
        int width = info.bmWidth, height = Math.Abs(info.bmHeight);
        if (width <= 0 || height <= 0) return null;

        var header = new BITMAPINFOHEADER
        {
            biSize = Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = width,
            biHeight = -height, // top-down
            biPlanes = 1,
            biBitCount = 32,
        };
        byte[] pixels = new byte[width * height * 4];
        IntPtr dc = Native.GetDC(IntPtr.Zero);
        try
        {
            if (Native.GetDIBits(dc, bitmap, 0, (uint)height, pixels, ref header, 0) == 0) return null;
        }
        finally
        {
            Native.ReleaseDC(IntPtr.Zero, dc);
        }

        bool hasAlpha = false;
        for (int i = 3; i < pixels.Length; i += 4)
        {
            if (pixels[i] != 0) { hasAlpha = true; break; }
        }

        var source = BitmapSource.Create(width, height, 96, 96,
            hasAlpha ? PixelFormats.Pbgra32 : PixelFormats.Bgr32, null, pixels, width * 4);
        source.Freeze();
        return source;
    }
}
