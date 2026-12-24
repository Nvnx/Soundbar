using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using Soundbar.Interop;

namespace Soundbar.Shell;

/// <summary>The notification-area icon, plus the hidden window that receives its messages.</summary>
internal sealed class TrayIcon : IDisposable
{
    private const int CallbackMessage = Native.WM_APP + 1;
    private const int IconId = 1;

    private readonly HwndSource _source;
    private readonly uint _taskbarCreated;
    private readonly DispatcherTimer _hookTimer;
    private Native.HookProc? _hookProc;
    private IntPtr _hook;
    private RECT _iconRect;
    private IntPtr _icon;
    private string _tip = "Soundbar";
    private bool _added;
    private bool _visible = true;
    private (string, bool, int) _rendered;

    public TrayIcon()
    {
        // A real (never shown) top-level window: message-only windows miss the TaskbarCreated broadcast.
        _source = new HwndSource(new HwndSourceParameters("Soundbar.Tray")
        {
            Width = 0,
            Height = 0,
            WindowStyle = unchecked((int)0x80000000), // WS_POPUP
            ExtendedWindowStyle = Native.WS_EX_TOOLWINDOW,
        });
        _source.AddHook(WndProc);
        _taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
        _hookTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
        _hookTimer.Tick += (_, _) =>
        {
            if (!WheelEnabled || !CursorOverIcon()) RemoveWheelHook();
        };
    }

    public IntPtr Handle => _source.Handle;
    public bool WheelEnabled { get; set; } = true;

    public event Action? Click;
    public event Action? MenuRequested;
    public event Action? MiddleClick;
    public event Action<int>? Wheel;
    public event Action<int>? HotKey;
    public event Action? AppearanceChanged;

    /// <summary>
    /// Shows the speaker mark with its slider knob at the volume (0-100), or Soundbar's logo,
    /// tinted for the taskbar theme.
    /// </summary>
    /// <param name="logo">Show the logo, which looks the same at any volume.</param>
    public void Update(int volume, bool muted, string tip, bool lightTaskbar, bool windowsStyle = false,
        bool logo = false)
    {
        // Rendering is the expensive part: redraw only when the picture would actually differ.
        IntPtr old = IntPtr.Zero;
        int size = Native.GetSystemMetrics(Native.SM_CXSMICON);
        int knobStep = (int)Math.Round(volume / 100.0 * SpeakerIcon.KnobSteps(size));
        string look = logo ? "logo" : windowsStyle ? "w" + SpeakerIcon.WindowsGlyph(volume, muted) : $"{knobStep}{muted}";
        var rendered = (look, lightTaskbar, size);
        if (_icon == IntPtr.Zero || rendered != _rendered)
        {
            old = _icon;
            _icon = Render(lightTaskbar, (dc, pixels, brush) =>
            {
                if (logo) LogoIcon.Draw(dc, pixels, brush);
                else SpeakerIcon.Draw(dc, pixels, brush, volume, muted, windowsStyle);
            });
            _rendered = rendered;
        }
        _tip = tip.Length > 120 ? tip[..120] : tip;
        Push();
        if (old != IntPtr.Zero) Native.DestroyIcon(old);
    }

    /// <summary>
    /// Windows 11 parks new tray icons in the overflow menu. This marks ours as shown on the
    /// taskbar, but only while Windows has no recorded choice for it, so hiding it later sticks.
    /// Returns false while Explorer has not created its record for the icon yet.
    /// </summary>
    public bool PinToTaskbar()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            using RegistryKey? root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings");
            if (exe == null || root == null) return true; // older Windows: nothing to do

            bool found = false, changed = false;
            foreach (string name in root.GetSubKeyNames())
            {
                using RegistryKey? key = root.OpenSubKey(name, writable: true);
                if (key?.GetValue("ExecutablePath") is not string path ||
                    !string.Equals(path, exe, StringComparison.OrdinalIgnoreCase))
                    continue;
                found = true;
                if (key.GetValue("IsPromoted") != null) continue;
                key.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                changed = true;
            }

            if (changed && _added)
            {
                // Re-add the icon so Explorer applies the new placement right away.
                NOTIFYICONDATA data = CreateData();
                Native.Shell_NotifyIcon(Native.NIM_DELETE, ref data);
                _added = false;
                Push();
            }
            return found;
        }
        catch
        {
            return true;
        }
    }

    public void Dispose()
    {
        RemoveWheelHook();
        if (_added)
        {
            NOTIFYICONDATA data = CreateData();
            Native.Shell_NotifyIcon(Native.NIM_DELETE, ref data);
            _added = false;
        }
        if (_icon != IntPtr.Zero) Native.DestroyIcon(_icon);
        _icon = IntPtr.Zero;
        _source.Dispose();
    }

    private NOTIFYICONDATA CreateData() => new()
    {
        cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
        hWnd = _source.Handle,
        uID = IconId,
        uFlags = Native.NIF_MESSAGE | Native.NIF_ICON | Native.NIF_TIP | Native.NIF_SHOWTIP,
        uCallbackMessage = CallbackMessage,
        hIcon = _icon,
        szTip = _tip,
        szInfo = "",
        szInfoTitle = "",
    };

    /// <summary>
    /// False removes the icon from the tray (the taskbar cover stands in for it) while keeping
    /// the message window alive for hotkeys and theme changes.
    /// </summary>
    public bool Visible
    {
        get => _visible;
        set
        {
            if (_visible == value) return;
            _visible = value;
            if (value)
            {
                Push();
            }
            else if (_added)
            {
                RemoveWheelHook();
                NOTIFYICONDATA data = CreateData();
                Native.Shell_NotifyIcon(Native.NIM_DELETE, ref data);
                _added = false;
            }
        }
    }

    private void Push()
    {
        if (!_visible || _icon == IntPtr.Zero) return;
        NOTIFYICONDATA data = CreateData();
        if (_added && Native.Shell_NotifyIcon(Native.NIM_MODIFY, ref data)) return;

        _added = Native.Shell_NotifyIcon(Native.NIM_ADD, ref data);
        if (_added)
        {
            data.uVersion = 4; // NOTIFYICON_VERSION_4
            Native.Shell_NotifyIcon(Native.NIM_SETVERSION, ref data);
        }
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == CallbackMessage)
        {
            switch ((int)(lParam.ToInt64() & 0xFFFF))
            {
                case Native.NIN_SELECT:
                case Native.NIN_KEYSELECT:
                    Click?.Invoke();
                    break;
                case Native.WM_CONTEXTMENU:
                    MenuRequested?.Invoke();
                    break;
                case Native.WM_MBUTTONUP:
                    MiddleClick?.Invoke();
                    break;
                case Native.WM_MOUSEMOVE:
                    InstallWheelHook();
                    break;
            }
            handled = true;
        }
        else if (msg == _taskbarCreated)
        {
            // Explorer restarted: our icon is gone, add it again.
            _added = false;
            Push();
            AppearanceChanged?.Invoke();
        }
        else if (msg == Native.WM_HOTKEY)
        {
            HotKey?.Invoke(wParam.ToInt32());
            handled = true;
        }
        else if (msg == Native.WM_DISPLAYCHANGE ||
                 (msg == Native.WM_SETTINGCHANGE && lParam != IntPtr.Zero &&
                  Marshal.PtrToStringUni(lParam) == "ImmersiveColorSet"))
        {
            AppearanceChanged?.Invoke();
        }
        return IntPtr.Zero;
    }

    // The tray gives icons no wheel messages, so while the pointer rests on ours a low-level
    // mouse hook picks them up. It is removed again as soon as the pointer leaves.
    private void InstallWheelHook()
    {
        if (!WheelEnabled || _hook != IntPtr.Zero || !RefreshIconRect()) return;
        _hookProc = HookCallback;
        _hook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _hookProc, Native.GetModuleHandle(null), 0);
        if (_hook != IntPtr.Zero) _hookTimer.Start();
    }

    private void RemoveWheelHook()
    {
        _hookTimer.Stop();
        if (_hook == IntPtr.Zero) return;
        Native.UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
        _hookProc = null;
    }

    private IntPtr HookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && wParam.ToInt64() == Native.WM_MOUSEWHEEL)
        {
            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            if (_iconRect.Contains(info.pt))
            {
                int delta = (short)((info.mouseData >> 16) & 0xFFFF);
                Wheel?.Invoke(delta);
                return new IntPtr(1);
            }
        }
        return Native.CallNextHookEx(_hook, code, wParam, lParam);
    }

    private bool RefreshIconRect()
    {
        var id = new NOTIFYICONIDENTIFIER
        {
            cbSize = Marshal.SizeOf<NOTIFYICONIDENTIFIER>(),
            hWnd = _source.Handle,
            uID = IconId,
        };
        return Native.Shell_NotifyIconGetRect(ref id, out _iconRect) == 0;
    }

    private bool CursorOverIcon() =>
        RefreshIconRect() && Native.GetCursorPos(out POINT cursor) && _iconRect.Contains(cursor);

    private static IntPtr Render(bool lightTaskbar, Action<DrawingContext, int, Brush> draw)
    {
        int size = Math.Max(16, Native.GetSystemMetrics(Native.SM_CXSMICON));
        Brush brush = lightTaskbar ? Brushes.Black : Brushes.White;

        var visual = new DrawingVisual();
        using (DrawingContext dc = visual.RenderOpen())
            draw(dc, size, brush);

        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        byte[] png = stream.ToArray();
        return Native.CreateIconFromResourceEx(png, (uint)png.Length, true, 0x00030000, size, size, 0);
    }
}
