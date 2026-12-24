using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Soundbar.Interop;
using Soundbar.Shell;

namespace Soundbar.UI;

// The settings page shown inside the flyout.
public partial class FlyoutWindow
{
    private const int ModAlt = 1, ModControl = 2, ModShift = 4, ModWin = 8;
    /// <summary>One shortcut on the settings page: its controls and where it is stored.</summary>
    private sealed record HotkeyRow(Button Button, Button Clear, TextBlock Hint, string HintText,
        Func<(int Modifiers, int Key)> Get, Action<int, int> Set, Func<bool> Apply);

    /// <summary>One device on the settings page.</summary>
    private sealed record DeviceLayoutItem(string Id, string Name, bool IsInput, bool IsHidden, bool IsDefault,
        bool CanMoveUp, bool CanMoveDown);

    private HotkeyRow[] _hotkeyRows = Array.Empty<HotkeyRow>();
    private HotkeyRow[] _appHotkeyRows = Array.Empty<HotkeyRow>();
    private HotkeyRow? _recording;
    private AppPref? _shortcutsApp;        // whose shortcuts the shortcuts page shows
    private bool _shortcutsFromSettings;   // where its back button goes

    private bool RecordingHotkey => _recording != null;

    private void CreateHotkeyRows() => _hotkeyRows = new[]
    {
        new HotkeyRow(HotkeyButton, HotkeyClearButton, HotkeyHint, HotkeyHint.Text,
            () => (_settings.HotkeyModifiers, _settings.HotkeyKey),
            (modifiers, key) => (_settings.HotkeyModifiers, _settings.HotkeyKey) = (modifiers, key),
            () => CurrentApp.ApplyHotkey()),
        new HotkeyRow(MicHotkeyButton, MicHotkeyClearButton, MicHotkeyHint, MicHotkeyHint.Text,
            () => (_settings.MicHotkeyModifiers, _settings.MicHotkeyKey),
            (modifiers, key) => (_settings.MicHotkeyModifiers, _settings.MicHotkeyKey) = (modifiers, key),
            () => CurrentApp.ApplyMicHotkey()),
    };

    private void CreateAppHotkeyRows() => _appHotkeyRows = new[]
    {
        AppRow(AppDownButton, AppDownClearButton, AppDownHint, AppShortcut.VolumeDown),
        AppRow(AppUpButton, AppUpClearButton, AppUpHint, AppShortcut.VolumeUp),
        AppRow(AppMuteButton, AppMuteClearButton, AppMuteHint, AppShortcut.Mute),
    };

    private HotkeyRow AppRow(Button button, Button clear, TextBlock hint, AppShortcut kind) =>
        new(button, clear, hint, hint.Text,
            () => _shortcutsApp?.GetShortcut(kind) ?? (0, 0),
            (modifiers, key) => _shortcutsApp?.SetShortcut(kind, modifiers, key),
            () => _shortcutsApp == null || !CurrentApp.ApplyAppHotkeys().Contains((_shortcutsApp.Key, kind)));

    private HotkeyRow RowFor(object sender) =>
        _hotkeyRows.Concat(_appHotkeyRows).Append(_profileHotkeyRow).First(r => r.Button == sender || r.Clear == sender);

    private static App CurrentApp => (App)Application.Current;

    /// <summary>Opens the flyout (if needed) on its settings page.</summary>
    public void ShowSettings()
    {
        ShowFlyout();
        ChangeContent(() => SetSettingsVisible(true), SlideDistance);
    }

    /// <summary>First run: opens the flyout with a one-time "start with Windows?" question.</summary>
    public void ShowStartupPrompt()
    {
        StartupPrompt.Visibility = Visibility.Visible;
        ShowFlyout();
    }

    private void OnStartupPromptYesClick(object sender, RoutedEventArgs e) => AnswerStartupPrompt(true);

    private void OnStartupPromptNoClick(object sender, RoutedEventArgs e) => AnswerStartupPrompt(false);

    private void AnswerStartupPrompt(bool enable)
    {
        if (enable) StartupRegistration.SetEnabled(true);
        _settings.StartupPromptAnswered = true;
        _settings.Save();
        ChangeContent(() => StartupPrompt.Visibility = Visibility.Collapsed);
    }

    private void SetSettingsVisible(bool visible)
    {
        if (visible)
        {
            StartupToggle.IsChecked = StartupRegistration.IsEnabled;
            UpdatesToggle.IsChecked = _settings.CheckForUpdates;
            ScrollToggle.IsChecked = _settings.ScrollOnTrayIcon;
            ReplaceIconToggle.IsChecked = _settings.ReplaceWindowsIcon;
            WindowsIconToggle.IsChecked = _settings.UseWindowsIcon;
            foreach (HotkeyRow row in _hotkeyRows)
            {
                row.Hint.Text = row.HintText;
                UpdateHotkeyButton(row);
            }
            ShowHiddenApps();
            ShowAppShortcutsList();
            ShowDeviceLayout();
            ShowFeatureSettings();
            Version? version = Assembly.GetExecutingAssembly().GetName().Version;
            VersionText.Text = $"Soundbar {version?.ToString(3)}";
        }
        else
        {
            StopRecording();
        }
        LeaveShortcutsPage();
        LeaveFeaturePages();
        SettingsView.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        MixerView.Visibility = visible ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Opens the shortcuts page for one app.</summary>
    /// <param name="fromSettings">Its back button returns to settings rather than the mixer.</param>
    private void ShowAppShortcuts(string key, string name, bool fromSettings)
    {
        ChangeContent(() =>
        {
            StopRecording();
            _shortcutsApp = AppPrefs.GetOrAdd(key, name);
            _shortcutsFromSettings = fromSettings;
            ShortcutsTitle.Text = name;
            foreach (HotkeyRow row in _appHotkeyRows)
            {
                row.Hint.Text = row.HintText;
                UpdateHotkeyButton(row);
            }
            SettingsView.Visibility = Visibility.Collapsed;
            MixerView.Visibility = Visibility.Collapsed;
            ShortcutsView.Visibility = Visibility.Visible;
        }, SlideDistance);
    }

    private void OnShortcutsBackClick(object sender, RoutedEventArgs e)
    {
        bool toSettings = _shortcutsFromSettings;
        ChangeContent(() => SetSettingsVisible(toSettings), -SlideDistance);
    }

    private void LeaveShortcutsPage()
    {
        if (_shortcutsApp == null) return;
        StopRecording();
        _shortcutsApp = null;
        ShortcutsView.Visibility = Visibility.Collapsed;
        // Opening the page for an app adds an entry for it; drop it again if nothing was set.
        AppPrefs.Prune();
        _settings.Save();
    }

    private void ShowAppShortcutsList()
    {
        List<AppPref> apps = AppPrefs.All.Where(p => p.HasShortcuts)
            .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        AppShortcutsList.ItemsSource = apps;
        AppShortcutsSection.Visibility = apps.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnEditAppShortcutsClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is AppPref app) ShowAppShortcuts(app.Key, app.Name, true);
    }

    // Settings comes in from the right and the mixer comes back from the left, like turning a page.
    private void OnSettingsClick(object sender, RoutedEventArgs e) =>
        ChangeContent(() => SetSettingsVisible(true), SlideDistance);

    private void OnSettingsBackClick(object sender, RoutedEventArgs e) =>
        ChangeContent(() => SetSettingsVisible(false), -SlideDistance);

    private void OnStartupClick(object sender, RoutedEventArgs e)
    {
        bool wanted = StartupToggle.IsChecked == true;
        if (!StartupRegistration.SetEnabled(wanted)) StartupToggle.IsChecked = !wanted;
    }

    private void OnUpdatesClick(object sender, RoutedEventArgs e)
    {
        _settings.CheckForUpdates = UpdatesToggle.IsChecked == true;
        _settings.Save();
        CurrentApp.ApplyUpdateSetting();
    }

    private void OnReportBugClick(object sender, RoutedEventArgs e) => CurrentApp.OpenBugReport();

    private void OnCheckUpdatesClick(object sender, RoutedEventArgs e) => _ = CurrentApp.CheckForUpdatesAsync(asked: true);

    private void OnScrollClick(object sender, RoutedEventArgs e)
    {
        _settings.ScrollOnTrayIcon = ScrollToggle.IsChecked == true;
        _settings.Save();
        CurrentApp.ApplyTraySettings();
    }

    private void OnWindowsIconClick(object sender, RoutedEventArgs e)
    {
        _settings.UseWindowsIcon = WindowsIconToggle.IsChecked == true;
        _settings.Save();
        CurrentApp.ApplyIconStyle();
    }

    private void OnReplaceIconClick(object sender, RoutedEventArgs e)
    {
        _settings.ReplaceWindowsIcon = ReplaceIconToggle.IsChecked == true;
        _settings.Save();
        CurrentApp.ApplyCoverSetting();
    }

    private void OnHotkeyClick(object sender, RoutedEventArgs e)
    {
        HotkeyRow row = RowFor(sender);
        _recording = row;
        // A registered shortcut never reaches the window as a key press: Windows runs it instead.
        // Let go of ours while recording so they can be pressed again here.
        CurrentApp.SuspendHotkeys();
        row.Button.Content = "Press keys…";
        row.Button.Focus();
    }

    private void StopRecording()
    {
        if (_recording == null) return;
        _recording = null;
        foreach (HotkeyRow row in _hotkeyRows) row.Apply();
        CurrentApp.ApplyAppHotkeys();
        CurrentApp.ApplyProfileHotkeys();
    }

    private void OnHotkeyLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_recording is not { } row || row.Button != sender) return;
        StopRecording();
        UpdateHotkeyButton(row);
    }

    private void OnHotkeyKeyDown(object sender, KeyEventArgs e)
    {
        if (_recording is not { } row || row.Button != sender) return;
        e.Handled = true;

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift
            or Key.LWin or Key.RWin or Key.ImeProcessed or Key.DeadCharProcessed)
            return; // still holding modifiers

        StopRecording();
        if (key == Key.Escape)
        {
            UpdateHotkeyButton(row);
            return;
        }

        int modifiers = 0;
        ModifierKeys held = Keyboard.Modifiers;
        if (held.HasFlag(ModifierKeys.Control)) modifiers |= ModControl;
        if (held.HasFlag(ModifierKeys.Alt)) modifiers |= ModAlt;
        if (held.HasFlag(ModifierKeys.Shift)) modifiers |= ModShift;
        if (held.HasFlag(ModifierKeys.Windows)) modifiers |= ModWin;

        bool functionKey = key is >= Key.F1 and <= Key.F24;
        if (modifiers == 0 && !functionKey)
        {
            row.Hint.Text = "Include Ctrl, Alt, Shift or Win.";
            UpdateHotkeyButton(row);
            return;
        }

        (int previousModifiers, int previousKey) = row.Get();
        row.Set(modifiers, KeyInterop.VirtualKeyFromKey(key));
        if (row.Apply())
        {
            _settings.Save();
            row.Hint.Text = row.HintText;
        }
        else
        {
            row.Set(previousModifiers, previousKey);
            row.Apply();
            row.Hint.Text = "Already in use.";
        }
        UpdateHotkeyButton(row);
    }

    private void OnHotkeyClearClick(object sender, RoutedEventArgs e)
    {
        HotkeyRow row = RowFor(sender);
        row.Set(0, 0);
        _settings.Save();
        row.Apply();
        UpdateHotkeyButton(row);
    }

    private void UpdateHotkeyButton(HotkeyRow row)
    {
        (int modifiers, int key) = row.Get();
        bool hasHotkey = key != 0;
        row.Clear.Visibility = hasHotkey ? Visibility.Visible : Visibility.Collapsed;
        if (!hasHotkey)
        {
            row.Button.Content = "Set shortcut";
            return;
        }

        var parts = new List<string>();
        if ((modifiers & ModControl) != 0) parts.Add("Ctrl");
        if ((modifiers & ModAlt) != 0) parts.Add("Alt");
        if ((modifiers & ModShift) != 0) parts.Add("Shift");
        if ((modifiers & ModWin) != 0) parts.Add("Win");
        parts.Add(KeyName(key));
        row.Button.Content = string.Join(" + ", parts);
    }

    /// <summary>What a key is called on the shortcut button: "1" rather than "D1", ";" rather than "Oem1".</summary>
    private static string KeyName(int virtualKey)
    {
        Key key = KeyInterop.KeyFromVirtualKey(virtualKey);
        if (key is >= Key.D0 and <= Key.D9) return ((char)('0' + (key - Key.D0))).ToString();
        if (key is >= Key.NumPad0 and <= Key.NumPad9) return "Num " + (key - Key.NumPad0);
        if (key.ToString().StartsWith("Oem", StringComparison.Ordinal))
        {
            // The character this key types on the current keyboard layout.
            const uint virtualKeyToChar = 2;
            uint character = Native.MapVirtualKey((uint)virtualKey, virtualKeyToChar) & 0xFFFF;
            if (character > ' ') return char.ToUpperInvariant((char)character).ToString();
        }
        // These share a value with an older name, and which of the two ToString picks is not defined.
        return key switch
        {
            Key.PageUp => "PageUp",
            Key.PageDown => "PageDown",
            Key.Enter => "Enter",
            Key.CapsLock => "CapsLock",
            Key.PrintScreen => "PrintScreen",
            Key.Back => "Backspace",
            Key.VolumeUp => "Volume up",
            Key.VolumeDown => "Volume down",
            Key.VolumeMute => "Volume mute",
            _ => key.ToString(),
        };
    }

    private void ShowDeviceLayout()
    {
        OutputDevicesList.ItemsSource = DeviceLayoutItems(_viewModel.Playback.Devices, false);
        List<DeviceLayoutItem> inputs = DeviceLayoutItems(_viewModel.Recording.Devices, true);
        InputDevicesList.ItemsSource = inputs;
        InputDevicesSection.Visibility = inputs.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static List<DeviceLayoutItem> DeviceLayoutItems(IEnumerable<ViewModels.DeviceViewModel> devices, bool input)
    {
        List<ViewModels.DeviceViewModel> ordered = DeviceLayout.Order(devices);
        return ordered.Select((d, i) => new DeviceLayoutItem(d.Id, d.Name, input, DeviceLayout.IsHidden(d.Id),
            d.IsDefault, i > 0, i < ordered.Count - 1)).ToList();
    }

    private void OnDeviceMoveUpClick(object sender, RoutedEventArgs e) => MoveDevice(sender, -1);

    private void OnDeviceMoveDownClick(object sender, RoutedEventArgs e) => MoveDevice(sender, 1);

    private void MoveDevice(object sender, int delta)
    {
        if ((sender as FrameworkElement)?.DataContext is not DeviceLayoutItem item) return;
        DeviceLayout.Move(item.IsInput ? _viewModel.Recording.Devices : _viewModel.Playback.Devices, item.Id, delta);
        ShowDeviceLayout();
        // Keep the keyboard on the same device's button so repeated presses keep moving it.
        Dispatcher.BeginInvoke(() => FocusDeviceButton(item.IsInput ? InputDevicesList : OutputDevicesList, item.Id,
            delta < 0 ? "Move up" : "Move down"), System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private static void FocusDeviceButton(ItemsControl list, string id, string tooltip)
    {
        foreach (object entry in list.Items)
        {
            if (entry is not DeviceLayoutItem item || item.Id != id) continue;
            if (list.ItemContainerGenerator.ContainerFromItem(entry) is not DependencyObject row) return;
            Button? button = FindButton(row, tooltip);
            if (button is { IsEnabled: true }) button.Focus();
            return;
        }
    }

    private static Button? FindButton(DependencyObject parent, string tooltip)
    {
        for (int i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is Button b && Equals(b.ToolTip, tooltip)) return b;
            if (FindButton(child, tooltip) is { } found) return found;
        }
        return null;
    }

    private void OnDeviceHideToggleClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not DeviceLayoutItem item) return;
        if (item.IsHidden) DeviceLayout.Show(item.Id);
        else DeviceLayout.Hide(item.Id, item.Name);
        ShowDeviceLayout();
    }

    private void ShowHiddenApps()
    {
        HiddenAppsList.ItemsSource = HiddenApps.All.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        HiddenAppsSection.Visibility = HiddenApps.All.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnShowHiddenAppClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not HiddenApp app) return;
        ChangeContent(() =>
        {
            HiddenApps.Show(app.Key);
            ShowHiddenApps();
        });
    }

    private void OnSoundSettingsClick(object sender, RoutedEventArgs e) => App.Launch("ms-settings:sound");

    private void OnVolumeMixerClick(object sender, RoutedEventArgs e) => App.Launch("ms-settings:apps-volume");

    private void OnControlPanelClick(object sender, RoutedEventArgs e) => App.OpenSoundControlPanel();
}
