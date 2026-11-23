using System.Runtime.InteropServices;
using Soundbar.Interop;

namespace Soundbar.Shell;

internal enum TaskbarEdge
{
    Left = 0,
    Top = 1,
    Right = 2,
    Bottom = 3,
}

/// <summary>Where the taskbar sits and the usable area of its monitor, in physical pixels.</summary>
internal readonly record struct TaskbarInfo(TaskbarEdge Edge, RECT WorkArea, uint Dpi)
{
    public double Scale => Dpi / 96.0;

    public static TaskbarInfo Get()
    {
        var data = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
        bool found = Native.SHAppBarMessage(Native.ABM_GETTASKBARPOS, ref data) != IntPtr.Zero;

        IntPtr monitor;
        const uint defaultToPrimary = 1;
        if (found) monitor = Native.MonitorFromRect(ref data.rc, defaultToPrimary);
        else monitor = Native.MonitorFromPoint(new POINT(), defaultToPrimary);

        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        Native.GetMonitorInfo(monitor, ref info);
        RECT work = info.rcWork;
        TaskbarEdge edge = found ? (TaskbarEdge)data.uEdge : TaskbarEdge.Bottom;

        // An auto-hiding taskbar doesn't reserve space, so keep the flyout clear of it manually.
        if (found && ((long)Native.SHAppBarMessage(Native.ABM_GETSTATE, ref data) & Native.ABS_AUTOHIDE) != 0)
        {
            switch (edge)
            {
                case TaskbarEdge.Bottom: work.Bottom = Math.Min(work.Bottom, data.rc.Top); break;
                case TaskbarEdge.Top: work.Top = Math.Max(work.Top, data.rc.Bottom); break;
                case TaskbarEdge.Left: work.Left = Math.Max(work.Left, data.rc.Right); break;
                case TaskbarEdge.Right: work.Right = Math.Min(work.Right, data.rc.Left); break;
            }
        }

        uint dpi = 96;
        try
        {
            if (Native.GetDpiForMonitor(monitor, 0, out uint dpiX, out _) == 0 && dpiX > 0) dpi = dpiX;
        }
        catch { }

        return new TaskbarInfo(edge, work, dpi);
    }
}
