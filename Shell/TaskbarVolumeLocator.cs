using System.Windows;
using System.Windows.Automation;
using Soundbar.Interop;

namespace Soundbar.Shell;

/// <summary>
/// Finds where the built-in Windows volume icon sits on the taskbar, through UI Automation
/// (read-only, from outside Explorer). Call from a background thread: it talks to Explorer.
/// </summary>
internal static class TaskbarVolumeLocator
{
    private static AutomationElement? _cached;
    private static IntPtr _cachedTaskbar;

    /// <summary>Screen rectangle (physical pixels) of the icon, or null if it can't be found.</summary>
    public static (IntPtr Taskbar, RECT Bounds)? Find(string? defaultDeviceName)
    {
        IntPtr taskbar = Native.FindWindow("Shell_TrayWnd", null);
        if (taskbar == IntPtr.Zero) return null;

        try
        {
            if (_cached != null && _cachedTaskbar == taskbar && IsVolume(_cached.Current.Name, defaultDeviceName))
                return ToResult(taskbar, _cached.Current.BoundingRectangle);
        }
        catch
        {
            // Explorer restarted or the tray was rebuilt: look it up again.
        }
        _cached = null;

        try
        {
            AutomationElement root = AutomationElement.FromHandle(taskbar);
            AutomationElementCollection icons = root.FindAll(TreeScope.Descendants,
                new PropertyCondition(AutomationElement.AutomationIdProperty, "SystemTrayIcon"));
            foreach (AutomationElement icon in icons)
            {
                if (!IsVolume(icon.Current.Name, defaultDeviceName)) continue;
                _cached = icon;
                _cachedTaskbar = taskbar;
                return ToResult(taskbar, icon.Current.BoundingRectangle);
            }
        }
        catch
        {
        }
        return null;
    }

    /// <summary>
    /// Where the icon found last is now, without searching for it again: cheap enough to ask
    /// many times a second. Null when there is nothing to ask.
    /// </summary>
    public static RECT? CurrentBounds()
    {
        try
        {
            if (_cached != null) return ToResult(_cachedTaskbar, _cached.Current.BoundingRectangle)?.Item2;
        }
        catch
        {
        }
        return null;
    }

    // Its accessible name is "<Volume> <device name>: NN%". The word "Volume" is localized, the
    // device name is not, so prefer matching on the device.
    private static bool IsVolume(string name, string? defaultDeviceName) =>
        (!string.IsNullOrEmpty(defaultDeviceName) && name.Contains(defaultDeviceName, StringComparison.OrdinalIgnoreCase))
        || name.StartsWith("Volume", StringComparison.OrdinalIgnoreCase);

    private static (IntPtr, RECT)? ToResult(IntPtr taskbar, Rect bounds)
    {
        if (bounds.IsEmpty || bounds.Width < 4 || bounds.Height < 4) return null;
        return (taskbar, new RECT
        {
            Left = (int)Math.Round(bounds.Left),
            Top = (int)Math.Round(bounds.Top),
            Right = (int)Math.Round(bounds.Right),
            Bottom = (int)Math.Round(bounds.Bottom),
        });
    }
}
