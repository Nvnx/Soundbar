using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Soundbar.Interop;
using Soundbar.Shell;

namespace Soundbar.UI;

/// <summary>Draws <see cref="SpeakerIcon"/> as an element.</summary>
internal sealed class SpeakerGlyph : FrameworkElement
{
    public static readonly DependencyProperty VolumeProperty = Register(nameof(Volume), 0);
    public static readonly DependencyProperty IsMutedProperty = Register(nameof(IsMuted), false);
    public static readonly DependencyProperty BrushProperty = Register<Brush>(nameof(Brush), Brushes.White);

    public int Volume
    {
        get => (int)GetValue(VolumeProperty);
        set => SetValue(VolumeProperty, value);
    }

    public bool IsMuted
    {
        get => (bool)GetValue(IsMutedProperty);
        set => SetValue(IsMutedProperty, value);
    }

    public Brush Brush
    {
        get => (Brush)GetValue(BrushProperty);
        set => SetValue(BrushProperty, value);
    }

    private static DependencyProperty Register<T>(string name, T defaultValue) =>
        DependencyProperty.Register(name, typeof(T), typeof(SpeakerGlyph),
            new FrameworkPropertyMetadata(defaultValue, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>Draw the stock Windows volume glyph instead of Soundbar's mark.</summary>
    public bool WindowsStyle
    {
        get => (bool)GetValue(WindowsStyleProperty);
        set => SetValue(WindowsStyleProperty, value);
    }

    public static readonly DependencyProperty WindowsStyleProperty = Register(nameof(WindowsStyle), false);

    public SpeakerGlyph()
    {
        // The Windows glyph is text: without this ClearType gives it coloured fringes, which the
        // real taskbar icon does not have.
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.Grayscale);
    }

    protected override void OnRender(DrawingContext dc) =>
        SpeakerIcon.Draw(dc, Math.Min(ActualWidth, ActualHeight), Brush, Volume, IsMuted, WindowsStyle,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);
}

/// <summary>
/// Windows 11 offers no way to remove its own volume icon, so this small window
/// sits exactly over it and shows Soundbar's icon instead. It repaints the taskbar colour
/// underneath and follows the icon when the tray rearranges. It never steps aside by choice,
/// and it never climbs over other windows either: it is kept directly above the taskbar in the
/// stack, so whatever is in front of the taskbar (a game, a screen dimmer, a capture overlay)
/// is in front of the cover in the same way. Only a taskbar that has slid off the screen
/// (auto-hide) takes the cover with it, and a full-screen window over the taskbar hides it
/// (see <see cref="FullScreenAbove"/>).
/// </summary>
internal sealed class TaskbarCover : Window
{
    private const int PollMs = 400;
    private const int WatchMs = 20;

    private readonly Image _background = new() { Stretch = Stretch.Fill };
    private readonly Border _hover = new() { CornerRadius = new CornerRadius(4), Margin = new Thickness(0, 6, 0, 6) };
    private readonly SpeakerGlyph _glyph = new()
    {
        Width = 16,
        Height = 16,
        HorizontalAlignment = HorizontalAlignment.Center,
        VerticalAlignment = VerticalAlignment.Center,
    };
    private readonly IntPtr _hwnd;
    private readonly WindowInteropHelper _interop;
    private volatile string? _deviceName;
    private volatile bool _running;
    private bool _covering;
    private byte[]? _lastColumn; // poll thread only

    public TaskbarCover()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        // Not Topmost: the cover takes the taskbar's place in the stack (see PlaceAboveTaskbar),
        // topmost exactly while the taskbar is. Pinned topmost, it stayed in front of a game
        // after Windows had moved the taskbar behind it.
        Focusable = false;
        Width = 24;
        Height = 48;
        UseLayoutRounding = true;
        SnapsToDevicePixels = true;
        Background = Brushes.Black;
        RenderOptions.SetBitmapScalingMode(_background, BitmapScalingMode.NearestNeighbor);

        var root = new Grid { Background = Brushes.Transparent };
        root.Children.Add(_background);
        root.Children.Add(_hover);
        root.Children.Add(_glyph);
        Content = root;
        ToolTipService.SetInitialShowDelay(this, 500);
        // Above the taskbar, like the tray's own tooltips: at the pointer it opens behind the taskbar.
        ToolTipService.SetPlacement(this, PlacementMode.Top);

        _interop = new WindowInteropHelper(this);
        _hwnd = _interop.EnsureHandle();
        long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        // Tool window: no Alt+Tab entry. No-activate: clicking it never steals focus.
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE,
            new IntPtr(ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE));
        ApplyTheme();

        MouseEnter += (_, _) => _hover.Background = (Brush)FindResource("Brush.Hover");
        MouseLeave += (_, _) => _hover.Background = null;
        MouseLeftButtonUp += (_, _) => Clicked?.Invoke();
        // Deferred: a menu opened while this mouse-up is still being processed closes again at once.
        MouseRightButtonUp += (_, e) =>
        {
            e.Handled = true;
            Dispatcher.BeginInvoke(() => MenuRequested?.Invoke());
        };
        MouseDown += (_, e) =>
        {
            if (e.ChangedButton == MouseButton.Middle) MiddleClicked?.Invoke();
        };
        MouseWheel += (_, e) => Wheel?.Invoke(e.Delta);
    }

    /// <summary>True while the cover is actually on screen over the Windows icon.</summary>
    public bool IsCovering => _covering;

    public event Action? Clicked;
    public event Action? MenuRequested;
    public event Action? MiddleClicked;
    public event Action<int>? Wheel;
    public event Action? CoveringChanged;

    public void ApplyTheme()
    {
        bool light = ThemeService.SystemLight;
        ThemeService.Apply(Resources, light);
        _glyph.Brush = light ? Brushes.Black : Brushes.White;
    }

    /// <summary>Mirrors the tray icon's state.</summary>
    public void Update(int volume, bool muted, string tip, string? defaultDeviceName, bool windowsStyle)
    {
        _glyph.Volume = volume;
        _glyph.IsMuted = muted;
        _glyph.WindowsStyle = windowsStyle;
        ToolTip = tip;
        _deviceName = defaultDeviceName;
    }

    public void Start()
    {
        if (_running) return;
        _running = true;
        Task.Run(PollLoop);
    }

    public void Stop()
    {
        _running = false;
        Apply(null);
    }

    // Normally the cover outlives a taskbar it was owned by (Explorer restarting) and is handed
    // to the new one. Should Windows ever take it down with its owner, the app notices through
    // Closed and makes a new cover.
    protected override void OnClosed(EventArgs e)
    {
        _running = false;
        base.OnClosed(e);
    }

    /// <param name="OnTop">False when the cover is in position but the taskbar is drawn over it.</param>
    /// <param name="Monitor">The screen the icon is on.</param>
    /// <param name="UnderFullScreen">A full-screen window is over the taskbar: the cover keeps its
    /// place but is hidden.</param>
    private sealed record Placement(IntPtr Taskbar, RECT Bounds, byte[] Column, bool OnTop, RECT Monitor,
        bool UnderFullScreen);

    // A lookup that fails once (Explorer busy, the tray being rebuilt) must not uncover the
    // Windows icon: the last placement is kept for this many polls first.
    private const int MissedProbesAllowed = 5;
    private Placement? _lastPlacement; // poll thread only
    private int _missedProbes;         // poll thread only

    // Where the cover was last put (boxed RECT), or null while it is hidden. Written on the UI
    // thread, read by the poll thread.
    private volatile object? _placed;

    // Background thread: UI Automation and screen reads can be slow and must not stall the UI.
    private async Task PollLoop()
    {
        while (_running)
        {
            Placement? placement = null;
            try { placement = Probe(); }
            catch (Exception e) { Log.Error("Taskbar cover", e); }

            Placement? result = placement;
            await Dispatcher.BeginInvoke(() =>
            {
                if (_running) Apply(result);
            });

            // The tray reshuffles in one step when an icon comes or goes (the "do not disturb"
            // bell, say), and until the cover follows, the Windows icon shows next to it. So
            // between full probes keep an eye on the icon's position and follow at once.
            for (int waited = 0; waited < PollMs && _running; waited += WatchMs)
            {
                await Task.Delay(WatchMs);
                // Windows re-stacks the taskbar when it is clicked or when a full-screen window
                // comes and goes, and does not always bring the cover along.
                if (_lastPlacement is { UnderFullScreen: false } && _placed != null) EnsureAboveTaskbar(_lastPlacement.Taskbar);
                // A game going full screen (or giving the screen back) must hide or show the
                // cover at once, not on the next full probe.
                if (_lastPlacement is { } current &&
                    FullScreenAbove(current.Taskbar, current.Monitor) != current.UnderFullScreen)
                    break;
                if (_lastPlacement is { } last && TaskbarVolumeLocator.CurrentBounds() is RECT now &&
                    (now.Left != last.Bounds.Left || now.Top != last.Bounds.Top ||
                     now.Right != last.Bounds.Right || now.Bottom != last.Bounds.Bottom))
                    break;
            }
        }
    }

    private Placement? Probe()
    {
        (IntPtr Taskbar, RECT Bounds)? found = TaskbarVolumeLocator.Find(_deviceName);
        if (found == null)
        {
            if (_lastPlacement == null || ++_missedProbes > MissedProbesAllowed) return _lastPlacement = null;
            return _lastPlacement;
        }
        _missedProbes = 0;
        return _lastPlacement = Probe(found.Value.Taskbar, found.Value.Bounds);
    }

    private Placement? Probe(IntPtr taskbar, RECT bounds)
    {
        // Step aside only while the icon itself is off the screen: an auto-hiding taskbar has
        // slid away.
        var center = new POINT { X = (bounds.Left + bounds.Right) / 2, Y = (bounds.Top + bounds.Bottom) / 2 };
        var monitor = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        const uint nearest = 2;
        if (!Native.GetMonitorInfo(Native.MonitorFromPoint(center, nearest), ref monitor) ||
            !monitor.rcMonitor.Contains(center) || bounds.Bottom > monitor.rcMonitor.Bottom + 2)
            return null;

        // What is actually on screen in the gap just left of the icon decides the rest. Asking
        // "is a full-screen app running" is not enough: pressing the Windows key over a game
        // brings the taskbar back in front while the game keeps running, and the cover has to
        // come back with it.
        var probe = new POINT { X = bounds.Left - 2, Y = center.Y };
        IntPtr at = Native.WindowFromPoint(probe);
        IntPtr top = at == IntPtr.Zero ? IntPtr.Zero : Native.GetAncestor(at, Native.GA_ROOT);
        bool taskbarOnTop = top == taskbar;

        // One pixel column of taskbar colour from that gap, stretched across the cover as its
        // background. Only re-read it while the taskbar itself is showing there: menus and their
        // shadows pass over that spot, and they must not tint the cover. Neither must a screen
        // dimmer, which mouse lookups see straight through: the cover sits under it and would
        // be dimmed twice.
        byte[]? previous = _lastColumn is { } last && last.Length == bounds.Height * 4 ? last : null;
        byte[] column = previous ?? [];
        if (previous == null || (taskbarOnTop && !IsOverlaid(taskbar, probe)))
        {
            column = ReadScreenColumn(probe.X, bounds.Top, bounds.Height) ?? previous ?? new byte[bounds.Height * 4];
            // A dimmer that came up while this was being read is in it: throw that read away.
            if (previous != null && IsOverlaid(taskbar, probe)) column = previous;
            _lastColumn = column;
        }

        // Being owned by the taskbar should keep the cover in front of it, but that is Windows'
        // call. Once the cover has been in place for a poll, check that it really is above the
        // taskbar in the stack. What else is in front does not matter: a dimmer, a capture
        // overlay or a menu's backdrop over the cover is over the Windows icon just the same.
        // Put it back first, and only report the taskbar as being in front (which brings the
        // tray icon out and shifts the whole tray) when that keeps failing.
        // Under a full-screen window the cover is hidden: no fighting the game for a place in the stack.
        bool fullScreen = FullScreenAbove(taskbar, monitor.rcMonitor);
        if (fullScreen || _placed == null || EnsureAboveTaskbar(taskbar)) _buried = 0;
        else if (_buried < BuriedPollsAllowed) _buried++;
        return new Placement(taskbar, bounds, column, _buried < BuriedPollsAllowed, monitor.rcMonitor, fullScreen);
    }

    /// <summary>
    /// True while a window covering the whole screen is stacked above the taskbar: a game, or a
    /// video played full screen. The cover should be under it, like the taskbar, but some games
    /// (The Finals, for one) keep it from getting there, so it hides instead. Nothing shows in its
    /// place: the taskbar and the Windows icon are behind the game too. When the taskbar comes
    /// back in front (the Windows key, Alt+Tab) this turns false and the cover shows again.
    /// Click-through overlays (Discord, Steam, GPU stats) spanning the screen do not count.
    /// </summary>
    private bool FullScreenAbove(IntPtr taskbar, RECT screen)
    {
        if (IsLifted(taskbar)) return false;
        IntPtr window = taskbar;
        for (int i = 0; i < 1000; i++) // the stack can change under the walk; never loop forever
        {
            window = Native.GetWindow(window, Native.GW_HWNDPREV);
            if (window == IntPtr.Zero) return false;
            if (window == _hwnd || !Native.IsWindowVisible(window)) continue;
            if (!Native.GetWindowRect(window, out RECT rect) || rect.Left > screen.Left || rect.Top > screen.Top ||
                rect.Right < screen.Right || rect.Bottom < screen.Bottom)
                continue;
            if ((Native.GetWindowLongPtr(window, Native.GWL_EXSTYLE).ToInt64() & Native.WS_EX_TRANSPARENT) != 0)
                continue;
            if (Native.DwmGetWindowAttribute(window, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 &&
                cloaked != 0)
                continue;
            return true;
        }
        return false;
    }

    private const int BuriedPollsAllowed = 3;
    private int _buried; // poll thread only

    /// <summary>Puts the cover directly above the taskbar in the stack. Safe from any thread.</summary>
    private void PlaceAboveTaskbar(IntPtr taskbar, int x, int y, int width, int height, uint flags)
    {
        // Not to the front, which would put it over a game, a screen dimmer or a capture
        // overlay: just above the taskbar, wherever Windows has that now. Following a window
        // that is not topmost makes the cover not topmost either, which is right while the
        // taskbar is not; with nothing above the taskbar, take the top of the taskbar's layer.
        IntPtr above = Native.GetWindow(taskbar, Native.GW_HWNDPREV);
        if (above == _hwnd || IsLifted(taskbar)) flags |= Native.SWP_NOZORDER;
        IntPtr top = (Native.GetWindowLongPtr(taskbar, Native.GWL_EXSTYLE).ToInt64() & Native.WS_EX_TOPMOST) != 0
            ? Native.HWND_TOPMOST : Native.HWND_NOTOPMOST;
        Native.SetWindowPos(_hwnd, above == IntPtr.Zero ? top : above, x, y, width, height,
            flags | Native.SWP_NOACTIVATE);
    }

    private enum Stacking { JustAbove, TooHigh, Below }

    private string? _lastStackingNote; // poll thread only

    /// <summary>
    /// Puts the cover back just above the taskbar if it has fallen behind it or got in front of
    /// something that is in front of the taskbar. False while the taskbar stays in front.
    /// </summary>
    private bool EnsureAboveTaskbar(IntPtr taskbar)
    {
        Stacking before = GetStacking(taskbar);
        if (before == Stacking.JustAbove) return true;
        PlaceAboveTaskbar(taskbar, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE);
        Stacking after = GetStacking(taskbar);
        string note = (before, after) switch
        {
            (Stacking.TooHigh, Stacking.JustAbove) => "was in front of a window that is over the taskbar; put back under it",
            (Stacking.TooHigh, _) => "is in front of a window that is over the taskbar; could not get under it",
            (_, Stacking.Below) => "taskbar is in front; could not get above it",
            _ => "taskbar came in front; put back above it",
        };
        // Checked every 20 ms: a state that will not go away must not flood the trace.
        if (note != _lastStackingNote) Log.Info("Taskbar cover", note);
        _lastStackingNote = after == Stacking.JustAbove ? null : note;
        return after != Stacking.Below;
    }

    /// <summary>
    /// While Start or search is open Windows lifts the taskbar into a layer of its own, above
    /// every ordinary window, and takes the cover along as its owned window. In there the stack
    /// can neither be read nor rearranged from outside, and does not need to be.
    /// </summary>
    private static bool IsLifted(IntPtr taskbar) =>
        Native.GetWindowBand(taskbar, out uint band) && band != Native.ZBID_DESKTOP;

    /// <summary>
    /// Where the cover sits relative to the taskbar. Above it is not enough: a full-screen game
    /// is above the taskbar too, and the cover must be under that, like the taskbar. So anything
    /// showing over the cover's spot between the taskbar and the cover means it is too high.
    /// </summary>
    private Stacking GetStacking(IntPtr taskbar)
    {
        if (IsLifted(taskbar)) return Stacking.JustAbove;
        RECT? spot = _placed is RECT placed ? placed : null;
        bool passedOne = false;
        IntPtr window = taskbar;
        for (int i = 0; i < 1000; i++)
        {
            window = Native.GetWindow(window, Native.GW_HWNDPREV);
            if (window == IntPtr.Zero) return Stacking.Below;
            if (window == _hwnd) return passedOne ? Stacking.TooHigh : Stacking.JustAbove;
            if (!passedOne && spot is RECT r && IsShowingOver(window, r)) passedOne = true;
        }
        return Stacking.JustAbove; // lost in a stack that keeps changing: assume the usual
    }

    private static bool IsShowingOver(IntPtr window, RECT spot)
    {
        if (!Native.IsWindowVisible(window) || !Native.GetWindowRect(window, out RECT rect)) return false;
        if (rect.Right <= spot.Left || rect.Left >= spot.Right || rect.Bottom <= spot.Top || rect.Top >= spot.Bottom)
            return false;
        return !(Native.DwmGetWindowAttribute(window, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 &&
                 cloaked != 0);
    }

    /// <summary>
    /// One column of screen pixels as opaque BGRA, top to bottom. Copied in a single step: asking
    /// for the pixels one at a time takes a third of a second, long enough to see the cover lag.
    /// </summary>
    private static byte[]? ReadScreenColumn(int x, int top, int height)
    {
        var header = new BITMAPINFOHEADER
        {
            biSize = System.Runtime.InteropServices.Marshal.SizeOf<BITMAPINFOHEADER>(),
            biWidth = 1,
            biHeight = -height, // top-down
            biPlanes = 1,
            biBitCount = 32,
        };
        byte[] pixels = new byte[height * 4];
        IntPtr screen = Native.GetDC(IntPtr.Zero);
        IntPtr memory = Native.CreateCompatibleDC(screen);
        IntPtr bitmap = Native.CreateCompatibleBitmap(screen, 1, height);
        try
        {
            IntPtr old = Native.SelectObject(memory, bitmap);
            bool copied = Native.BitBlt(memory, 0, 0, 1, height, screen, x, top, Native.SRCCOPY);
            Native.SelectObject(memory, old);
            if (!copied || Native.GetDIBits(screen, bitmap, 0, (uint)height, pixels, ref header, 0) == 0) return null;
        }
        finally
        {
            Native.DeleteObject(bitmap);
            Native.DeleteDC(memory);
            Native.ReleaseDC(IntPtr.Zero, screen);
        }
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        return pixels;
    }

    /// <summary>
    /// True when some window stacked above the taskbar is showing at this point, whether or not
    /// the mouse can reach it (dimmers and other click-through overlays included).
    /// </summary>
    private bool IsOverlaid(IntPtr taskbar, POINT point)
    {
        IntPtr window = taskbar;
        for (int i = 0; i < 1000; i++) // the stack can change under the walk; never loop forever
        {
            window = Native.GetWindow(window, Native.GW_HWNDPREV);
            if (window == IntPtr.Zero) return false;
            if (window == _hwnd || !Native.IsWindowVisible(window)) continue;
            if (!Native.GetWindowRect(window, out RECT rect) || !rect.Contains(point)) continue;
            if (Native.DwmGetWindowAttribute(window, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 &&
                cloaked != 0) continue;
            return true;
        }
        return false;
    }

    private bool _wasHiddenForFullScreen;

    private void Apply(Placement? placement)
    {
        // "Covering" means the Windows icon really is hidden behind ours. When the cover is in
        // position but Windows is drawing the taskbar over it, it stays put (so it takes over
        // again by itself) and the tray icon stands in meanwhile.
        bool covering = placement is { OnTop: true };
        if (placement != null && _placed is RECT before && before.Left != placement.Bounds.Left)
            Log.Info("Taskbar cover", $"followed the Windows icon from x={before.Left} to x={placement.Bounds.Left}");
        _placed = placement?.Bounds;
        if (placement != null)
        {
            RECT b = placement.Bounds;
            var bitmap = BitmapSource.Create(1, b.Height, 96, 96, PixelFormats.Bgra32, null, placement.Column, 4);
            bitmap.Freeze();
            _background.Source = bitmap;

            // The taskbar is topmost too, and when it is clicked Windows lifts it above every
            // other topmost window, where it stays. Windows keeps an owned window in front of
            // its owner whatever happens (Start and search included), so make the taskbar ours.
            if (_interop.Owner != placement.Taskbar) _interop.Owner = placement.Taskbar;

            PlaceAboveTaskbar(placement.Taskbar, b.Left, b.Top, b.Width, b.Height,
                placement.UnderFullScreen ? Native.SWP_NOZORDER : 0);
            // Under a full-screen game it keeps its place and still counts as covering, so the
            // tray icon does not come and go (and shift the tray) every time a game starts.
            if (placement.UnderFullScreen)
            {
                if (IsVisible)
                {
                    Hide();
                    Log.Info("Taskbar cover", "hidden: a full-screen window is over the taskbar");
                }
            }
            else if (!IsVisible)
            {
                Show();
                if (_wasHiddenForFullScreen) Log.Info("Taskbar cover", "shown again: nothing full screen over the taskbar");
            }
            _wasHiddenForFullScreen = placement.UnderFullScreen;
        }
        else if (IsVisible)
        {
            Hide();
        }

        if (covering == _covering) return;
        _covering = covering;
        // When this flips the tray icon comes or goes and the whole tray shifts: worth a trace.
        Log.Info("Taskbar cover", covering ? "covering" :
            placement == null ? "not covering: Windows icon not found or off screen" : "not covering: taskbar is in front");
        CoveringChanged?.Invoke();
    }
}
