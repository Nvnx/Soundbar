using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Soundbar.Interop;
using Soundbar.Shell;

namespace Soundbar.UI;

/// <summary>Builders for the themed context menus (styles live in Styles.xaml).</summary>
internal static class Menus
{
    public static ContextMenu Create()
    {
        var menu = new ContextMenu();
        ThemeService.Apply(menu.Resources, ThemeService.SystemLight);
        return menu;
    }

    public static MenuItem Item(string header, Action onClick, bool isChecked = false, string? glyph = null)
    {
        var item = new MenuItem { Header = header, IsChecked = isChecked, Icon = glyph };
        item.Click += (_, _) => onClick();
        return item;
    }

    public static MenuItem Caption(string text) =>
        new() { Header = text, Style = (Style)Application.Current.FindResource("MenuCaption") };

    /// <summary>Opens at the pointer. Used from inside a window that already has focus.</summary>
    public static void Open(ContextMenu menu)
    {
        menu.Placement = PlacementMode.MousePoint;
        menu.IsOpen = true;
    }

    /// <summary>
    /// Opens from the tray icon, where no window of ours is active: the popup has to be made the
    /// foreground window or it would not close when the user clicks elsewhere.
    /// </summary>
    /// <param name="above">Open above this element (the taskbar cover) instead of at the pointer.</param>
    /// <param name="activate">A window of ours to bring to the foreground first, with <paramref name="above"/>.</param>
    public static void OpenFromTray(ContextMenu menu, UIElement? above = null, IntPtr activate = default)
    {
        if (above != null)
        {
            // From the cover the order matters: become the foreground app first (so a click
            // elsewhere dismisses the menu), then open. Pushing the popup forward after it is
            // open, as below, takes its mouse capture away here and closes it at once.
            if (activate != IntPtr.Zero) Native.SetForegroundWindow(activate);
            menu.PlacementTarget = above;
            menu.Placement = PlacementMode.Top;
            menu.IsOpen = true;
            return;
        }

        Open(menu);
        if (PresentationSource.FromVisual(menu) is HwndSource source)
            Native.SetForegroundWindow(source.Handle);
    }
}
