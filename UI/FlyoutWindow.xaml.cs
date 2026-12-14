using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Soundbar.Interop;
using Soundbar.Shell;
using Soundbar.ViewModels;

namespace Soundbar.UI;

/// <summary>The volume flyout that opens above the tray and closes when it loses focus.</summary>
public partial class FlyoutWindow : Window
{
    private const double EdgeMargin = 12;      // gap to the screen edge, DIPs
    private const double SlideDistance = 20;   // how far the open animation travels, DIPs
    private const double SlideMs = 200;
    private const double FadeInPart = 0.5;     // share of the slide over which the flyout fades in
    private const int ReopenGuardMs = 250;
    private const double BlankMs = 34;         // two frames: long enough for the blanked content to reach the screen
    private const double FadeMs = 80;
    private const int WheelStep = 1;           // volume change per wheel notch over a row

    private readonly FlyoutViewModel _viewModel;
    private readonly AppSettings _settings;
    private readonly IntPtr _hwnd;
    private readonly Stopwatch _slideClock = new();
    private double _slideFrom, _slideOffset;
    private bool _sliding;
    private bool _offScreen; // shown, but parked off-screen until the slide's first frame
    private long _hiddenAt;
    private readonly Stopwatch _fadeClock = new();
    private readonly TranslateTransform _bodyShift = new();
    private Action? _pendingChange;
    private bool _fading;
    private double _pageSlide; // where the content slides in from, DIPs; 0 = fade only

    internal FlyoutWindow(FlyoutViewModel viewModel, AppSettings settings)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _settings = settings;
        DataContext = viewModel;
        Body.RenderTransform = _bodyShift;
        CreateHotkeyRows();
        CreateAppHotkeyRows();
        CreateFeatureRows();

        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        Native.SetToolWindow(_hwnd); // keep it out of Alt+Tab
        Native.SetRoundedCorners(_hwnd);
        Native.DisableTransitions(_hwnd); // the flyout animates itself
        ApplyTheme();

        // Re-anchor whenever the content height changes (devices expanded, apps come and go).
        // WM_SIZE rather than SizeChanged: that event fires before the HWND has its new size.
        HwndSource.FromHwnd(_hwnd)?.AddHook(OnWindowMessage);
        Deactivated += (_, _) =>
        {
            if (!Pinned) HideFlyout();
        };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && !RecordingHotkey) HideFlyout();
        };
    }

    /// <summary>Keeps the flyout open when it loses focus (diagnostics).</summary>
    public bool Pinned { get; set; }

    public void ApplyTheme()
    {
        bool light = ThemeService.SystemLight;
        bool acrylic = ThemeService.TransparencyEnabled;
        ThemeService.Apply(Resources, light, acrylic);
        Native.SetAcrylic(_hwnd, acrylic, ThemeService.AcrylicTint(light));
    }

    public void Toggle()
    {
        if (IsVisible) HideFlyout();
        else ShowFlyout();
    }

    /// <summary>
    /// Clicking the tray icon while the flyout is open first deactivates (and hides) it, then
    /// delivers the click; without this guard that click would immediately reopen it.
    /// </summary>
    public void ToggleFromTray()
    {
        if (!IsVisible && Environment.TickCount64 - _hiddenAt < ReopenGuardMs) return;
        Toggle();
    }

    public void ShowFlyout()
    {
        if (IsVisible)
        {
            Activate();
            return;
        }

        _viewModel.OnOpening();
        SetSettingsVisible(false); // always open on the mixer
        TaskbarInfo taskbar = TaskbarInfo.Get();
        MaxHeight = Math.Max(160, taskbar.WorkArea.Height / taskbar.Scale - 2 * EdgeMargin);

        // Show off-screen first so layout settles before the first visible frame. The window
        // stays there until the first frame of the slide (see OnSlideFrame): brought on screen
        // any earlier, its empty backdrop would sit in place while the content is still being
        // laid out.
        Native.SetWindowPos(_hwnd, IntPtr.Zero, -32000, -32000, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
        Root.Opacity = 0;
        _slideFrom = _slideOffset = SlideDistance * taskbar.Scale;
        _offScreen = true;
        Show();
        UpdateLayout();
        Activate();

        // The clock starts once frames are being drawn, not here: showing and activating the
        // window takes a few frames' worth of time, which would swallow the start of the slide.
        _slideClock.Reset();
        if (!_sliding)
        {
            _sliding = true;
            CompositionTarget.Rendering += OnSlideFrame;
        }
    }

    public void HideFlyout()
    {
        if (!IsVisible) return;
        StopSlide();
        StopFade();
        StopRecording();
        Hide();
        _hiddenAt = Environment.TickCount64;
        _viewModel.OnClosed();
    }

    private IntPtr OnWindowMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_SIZE = 0x0005;
        if (msg == WM_SIZE && IsVisible && !_offScreen) Reposition();
        return IntPtr.Zero;
    }

    private void OnSlideFrame(object? sender, EventArgs e)
    {
        if (_offScreen)
        {
            // First frame: only bring the window on screen at the start of its travel. The clock
            // starts with the next one, once the work of opening is out of the way.
            _offScreen = false;
            Reposition();
            return;
        }
        if (!_slideClock.IsRunning) _slideClock.Start();
        double t = Math.Min(1, _slideClock.Elapsed.TotalMilliseconds / SlideMs);
        double eased = 1 - Math.Pow(1 - t, 3);
        _slideOffset = _slideFrom * (1 - eased);
        Root.Opacity = Math.Min(1, t / FadeInPart);
        Reposition();
        if (t >= 1) StopSlide();
    }

    private void StopSlide()
    {
        if (!_sliding) return;
        _sliding = false;
        _offScreen = false;
        CompositionTarget.Rendering -= OnSlideFrame;
        _slideOffset = 0;
        Root.Opacity = 1;
    }

    /// <summary>
    /// For changes that resize the open flyout. Windows applies a new window size at once, but
    /// the picture for it arrives a frame later, and for that frame the old content would show
    /// cut off at the new edge. So the content is blanked first, changed while nothing is
    /// showing, then faded back in.
    /// </summary>
    /// <param name="slideFrom">
    /// For a change of page: the new content also slides in from this many DIPs to the right
    /// (negative: from the left), with the timing of the opening animation.
    /// </param>
    private void ChangeContent(Action change, double slideFrom = 0)
    {
        if (!IsVisible || _sliding)
        {
            change();
            return;
        }

        _pendingChange += change;
        _pageSlide = slideFrom;
        Body.Opacity = 0;
        _fadeClock.Restart();
        if (_fading) return;
        _fading = true;
        CompositionTarget.Rendering += OnFadeFrame;
    }

    private void OnFadeFrame(object? sender, EventArgs e)
    {
        if (_pendingChange is { } change)
        {
            if (_fadeClock.Elapsed.TotalMilliseconds < BlankMs) return;
            _pendingChange = null;
            change();
            _bodyShift.X = _pageSlide;
            _fadeClock.Restart();
            return;
        }

        if (_pageSlide == 0)
        {
            double fade = Math.Min(1, _fadeClock.Elapsed.TotalMilliseconds / FadeMs);
            Body.Opacity = fade;
            if (fade >= 1) StopFade();
            return;
        }

        double t = Math.Min(1, _fadeClock.Elapsed.TotalMilliseconds / SlideMs);
        double eased = 1 - Math.Pow(1 - t, 3);
        _bodyShift.X = _pageSlide * (1 - eased);
        Body.Opacity = Math.Min(1, t / FadeInPart);
        if (t >= 1) StopFade();
    }

    private void StopFade()
    {
        if (!_fading) return;
        _fading = false;
        CompositionTarget.Rendering -= OnFadeFrame;
        Action? change = _pendingChange;
        _pendingChange = null;
        change?.Invoke();
        Body.Opacity = 1;
        _bodyShift.X = 0;
    }

    /// <summary>Anchors the window to the taskbar corner, in physical pixels.</summary>
    private void Reposition()
    {
        if (!Native.GetWindowRect(_hwnd, out RECT window)) return;
        TaskbarInfo taskbar = TaskbarInfo.Get();
        RECT work = taskbar.WorkArea;
        int margin = (int)Math.Round(EdgeMargin * taskbar.Scale);
        int offset = (int)Math.Round(_slideOffset);

        int x = taskbar.Edge == TaskbarEdge.Left ? work.Left + margin : work.Right - window.Width - margin;
        int y = taskbar.Edge == TaskbarEdge.Top ? work.Top + margin : work.Bottom - window.Height - margin;
        switch (taskbar.Edge)
        {
            case TaskbarEdge.Left: x -= offset; break;
            case TaskbarEdge.Right: x += offset; break;
            case TaskbarEdge.Top: y -= offset; break;
            default: y += offset; break;
        }

        Native.SetWindowPos(_hwnd, IntPtr.Zero, x, y, 0, 0,
            Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    private void OnExpandClick(object sender, RoutedEventArgs e) =>
        ChangeContent(() => _viewModel.IsExpanded = !_viewModel.IsExpanded);

    private void OnOutputPickerClick(object sender, RoutedEventArgs e) =>
        ShowDevicePicker((UIElement)sender, "Output device", _viewModel.Playback.Devices,
            id => DefaultDevice.Set(id));

    // Chat apps listen on the communications role, so a chosen microphone takes both.
    private void OnInputPickerClick(object sender, RoutedEventArgs e) =>
        ShowDevicePicker((UIElement)sender, "Input device", _viewModel.Recording.Devices, id =>
        {
            DefaultDevice.Set(id);
            DefaultDevice.SetCommunications(id);
        }, _viewModel.Recording.Default);

    /// <summary>Lists devices above a footer button; the default is ticked, clicking another makes it the default.</summary>
    /// <param name="mutable">Adds a mute / unmute entry for this device (the default microphone).</param>
    private static void ShowDevicePicker(UIElement anchor, string caption, IEnumerable<DeviceViewModel> devices,
        Action<string> setDefault, DeviceViewModel? mutable = null)
    {
        ContextMenu menu = Menus.Create();
        menu.Items.Add(Menus.Caption(caption));
        List<DeviceViewModel> ordered = DeviceLayout.Visible(devices);
        foreach (DeviceViewModel device in ordered)
        {
            string id = device.Id;
            menu.Items.Add(Menus.Item(device.Name, () => setDefault(id), device.IsDefault));
        }
        if (ordered.Count == 0) menu.Items.Add(new MenuItem { Header = "No devices found", IsEnabled = false });
        if (mutable != null)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Menus.Item(mutable.IsMuted ? "Unmute microphone" : "Mute microphone",
                () => mutable.IsMuted = !mutable.IsMuted, glyph: mutable.IsMuted ? "" : ""));
        }

        menu.PlacementTarget = anchor;
        menu.Placement = PlacementMode.Top;
        menu.IsOpen = true;
    }

    private void OnDeviceMuteClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is DeviceViewModel device) device.IsMuted = !device.IsMuted;
    }

    private void OnAppMuteClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AppViewModel app) app.IsMuted = !app.IsMuted;
    }

    // The wheel works anywhere on a row, not only on its slider (which handles its own). When
    // the mixer is taller than the screen the wheel is left to scroll it instead.
    private void OnDeviceWheel(object sender, MouseWheelEventArgs e)
    {
        if (MixerScroll.ScrollableHeight > 0) return;
        if ((sender as FrameworkElement)?.DataContext is not DeviceViewModel device) return;
        device.Volume += Math.Sign(e.Delta) * WheelStep;
        e.Handled = true;
    }

    private void OnAppWheel(object sender, MouseWheelEventArgs e)
    {
        if (MixerScroll.ScrollableHeight > 0) return;
        if ((sender as FrameworkElement)?.DataContext is not AppViewModel app) return;
        app.Volume += Math.Sign(e.Delta) * WheelStep;
        e.Handled = true;
    }

    private void OnDeviceRightClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not DeviceViewModel device) return;
        e.Handled = true;

        ContextMenu menu = Menus.Create();
        menu.Items.Add(Menus.Caption(device.Name));
        menu.Items.Add(Menus.Item(device.IsMuted ? "Unmute" : "Mute", () => device.IsMuted = !device.IsMuted,
            glyph: device.IsMuted ? "" : ""));
        menu.Items.Add(new Separator());
        menu.Items.Add(Menus.Item("Set as default device", () => DefaultDevice.Set(device.Id), device.IsDefault));
        menu.Items.Add(Menus.Item("Set as default communications device",
            () => DefaultDevice.SetCommunications(device.Id)));
        // The default device always shows, so hiding it would do nothing until another takes over.
        if (!device.IsDefault)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Menus.Item("Hide device",
                () => ChangeContent(() => DeviceLayout.Hide(device.Id, device.Name)), glyph: ""));
        }
        Menus.Open(menu);
    }

    private void OnAppRightClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not AppViewModel app) return;
        e.Handled = true;

        ContextMenu menu = Menus.Create();
        menu.Items.Add(Menus.Caption(app.Name));
        menu.Items.Add(Menus.Item(app.IsMuted ? "Unmute" : "Mute", () => app.IsMuted = !app.IsMuted,
            glyph: app.IsMuted ? "" : ""));
        if (AppPrefs.CanKeep(app.Key))
        {
            // Locked: anything but Soundbar that changes the volume gets put back.
            bool locked = app.IsLocked;
            menu.Items.Add(Menus.Item(locked ? "Unlock volume" : $"Lock volume at {app.Volume}",
                () => AppPrefs.SetLock(app.Key, app.Name, locked ? null : app.Volume),
                glyph: locked ? "" : ""));
            menu.Items.Add(Menus.Item("Shortcuts…", () => ShowAppShortcuts(app.Key, app.Name, false),
                glyph: ""));
        }

        // Routing is for playback; system sounds has no process to re-route.
        if (!app.Device.IsInput && !app.IsSystemSounds && _viewModel.Playback.Devices.Count > 0)
        {
            string? pinned = app.PinnedDeviceId;
            menu.Items.Add(new Separator());
            menu.Items.Add(Menus.Caption("Play on"));
            menu.Items.Add(Menus.Item("Default device", () => app.MoveTo(null), pinned == null));
            foreach (DeviceViewModel device in DeviceLayout.Visible(_viewModel.Playback.Devices))
            {
                string id = device.Id;
                menu.Items.Add(Menus.Item(device.Name, () => app.MoveTo(id),
                    string.Equals(pinned, id, StringComparison.OrdinalIgnoreCase)));
            }
        }

        if (HiddenApps.CanHide(app.Key))
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Menus.Item("Hide from mixer",
                () => ChangeContent(() => HiddenApps.Hide(app.Key, app.Name)), glyph: ""));
        }
        Menus.Open(menu);
    }
}
