using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Soundbar.Interop;
using Soundbar.Shell;

namespace Soundbar.UI;

/// <summary>
/// A brief note above the taskbar saying what a shortcut just did (mute the microphone, change
/// an app's volume). It never takes focus and clicks pass through it.
/// </summary>
internal sealed class Toast : Window
{
    private const double LevelWidth = 160;

    private const int VisibleMs = 1500;
    private const double EdgeMargin = 16; // gap to the taskbar, DIPs

    private readonly TextBlock _glyph = new() { FontSize = 18, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
    private readonly TextBlock _title = new();
    private readonly TextBlock _detail = new() { FontSize = 11.5, MaxWidth = 260, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Image _icon = new() { Width = 24, Height = 24, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _levelFill = new() { Height = 4, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Grid _level = new() { Width = LevelWidth, Margin = new Thickness(0, 7, 0, 2), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(VisibleMs) };
    private readonly IntPtr _hwnd;

    public Toast()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = Top = -32000; // off-screen until it has been measured and placed
        UseLayoutRounding = true;
        FontFamily = (FontFamily)FindResource("TextFont");
        FontSize = 13;

        _glyph.FontFamily = (FontFamily)FindResource("IconFont");
        _title.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
        _detail.SetResourceReference(TextBlock.ForegroundProperty, "Brush.TextSecondary");

        RenderOptions.SetBitmapScalingMode(_icon, BitmapScalingMode.HighQuality);
        var track = new Border { Height = 4, CornerRadius = new CornerRadius(2) };
        track.SetResourceReference(Border.BackgroundProperty, "Brush.SliderTrack");
        _level.Children.Add(track);
        _level.Children.Add(_levelFill);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(_title);
        text.Children.Add(_detail);
        text.Children.Add(_level);
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_icon);
        row.Children.Add(_glyph);
        row.Children.Add(text);
        var border = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 10, 18, 11),
            Child = row,
        };
        border.SetResourceReference(Border.BackgroundProperty, "Brush.Menu");
        border.SetResourceReference(Border.BorderBrushProperty, "Brush.Stroke");
        Content = border;

        _hwnd = new WindowInteropHelper(this).EnsureHandle();
        long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
        Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE,
            new IntPtr(ex | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TRANSPARENT));

        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            Hide();
        };
    }

    /// <param name="muted">The microphone's new state, or null when there is no microphone.</param>
    public void ShowMic(bool? muted, string? deviceName) =>
        Show(muted == false ? "" : "", muted == true, muted switch
        {
            true => "Microphone muted",
            false => "Microphone on",
            null => "No microphone",
        }, deviceName);

    /// <param name="icon">Shown in place of <paramref name="glyph"/> when there is one.</param>
    /// <param name="level">0..100: draws a volume bar under the text.</param>
    /// <param name="levelMuted">Draws that bar greyed out.</param>
    public void Show(string glyph, bool alert, string title, string? detail, ImageSource? icon = null,
        int? level = null, bool levelMuted = false)
    {
        ThemeService.Apply(Resources, ThemeService.SystemLight);
        _icon.Source = icon;
        _icon.Visibility = icon != null ? Visibility.Visible : Visibility.Collapsed;
        _glyph.Text = glyph;
        _glyph.Visibility = icon == null ? Visibility.Visible : Visibility.Collapsed;
        _glyph.SetResourceReference(TextBlock.ForegroundProperty, alert ? "Brush.Alert" : "Brush.Text");
        _title.Text = title;
        _detail.Text = detail ?? "";
        _detail.Visibility = string.IsNullOrEmpty(detail) ? Visibility.Collapsed : Visibility.Visible;
        _level.Visibility = level != null ? Visibility.Visible : Visibility.Collapsed;
        _levelFill.Width = LevelWidth * Math.Clamp(level ?? 0, 0, 100) / 100.0;
        _levelFill.SetResourceReference(Border.BackgroundProperty, levelMuted ? "Brush.SliderMuted" : "Brush.Accent");

        if (!IsVisible) Show();
        UpdateLayout();

        // Centred along the taskbar's edge of the work area, in physical pixels.
        TaskbarInfo taskbar = TaskbarInfo.Get();
        RECT work = taskbar.WorkArea;
        int width = (int)Math.Ceiling(ActualWidth * taskbar.Scale), height = (int)Math.Ceiling(ActualHeight * taskbar.Scale);
        int margin = (int)Math.Round(EdgeMargin * taskbar.Scale);
        int x = work.Left + (work.Width - width) / 2;
        int y = taskbar.Edge == TaskbarEdge.Top ? work.Top + margin : work.Bottom - height - margin;
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);

        _timer.Stop();
        _timer.Start();
    }
}
