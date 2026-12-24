using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Soundbar.Features;
using Soundbar.Shell;
using Soundbar.ViewModels;

namespace Soundbar.UI;

// Settings and pages for audio profiles, device rules and auto-ducking.
public partial class FlyoutWindow
{
    /// <summary>A profile or device rule in its settings list.</summary>
    private sealed record FeatureItem(object Source, string Title, string Detail, bool CanApply, bool IsActive);

    private static readonly int[] DuckLevels = { 0, 10, 20, 30, 40, 50, 60, 70, 80 };

    private HotkeyRow _profileHotkeyRow = null!;
    private AudioProfile? _editingProfile;
    private DeviceRule? _editingRule;
    private bool _editingDucking;
    private bool _showingThreshold;   // the slider is being set from settings, not by the user

    private void CreateFeatureRows()
    {
        CreateProfileHotkeyRow();
        CurrentApp.Ducking.TriggerLevel += ShowTriggerLevel;
    }

    private void CreateProfileHotkeyRow() => _profileHotkeyRow = new HotkeyRow(ProfileHotkeyButton, ProfileHotkeyClearButton,
        ProfileHotkeyHint, ProfileHotkeyHint.Text,
        () => _editingProfile == null ? (0, 0) : (_editingProfile.HotkeyModifiers, _editingProfile.HotkeyKey),
        (modifiers, key) =>
        {
            if (_editingProfile != null) (_editingProfile.HotkeyModifiers, _editingProfile.HotkeyKey) = (modifiers, key);
        },
        () => _editingProfile == null || !CurrentApp.ApplyProfileHotkeys().Contains(_editingProfile));

    /// <summary>Fills in the feature sections of the settings page.</summary>
    private void ShowFeatureSettings()
    {
        MiddleClickToggle.IsChecked = _settings.MiddleClickMute;
        ProfilesToggle.IsChecked = _settings.ProfilesEnabled;
        RulesToggle.IsChecked = _settings.DeviceRulesEnabled;
        DuckingToggle.IsChecked = _settings.DuckingEnabled;
        ShowProfilesList();
        ShowRulesList();
        ShowDuckingSettings();
    }

    private void ShowProfilesList()
    {
        ProfilesPanel.Visibility = _settings.ProfilesEnabled ? Visibility.Visible : Visibility.Collapsed;
        AudioProfile? active = CurrentApp.Profiles.Active;
        ProfilesList.ItemsSource = _settings.Profiles
            .Select(p => new FeatureItem(p, p.Name, ProfileManager.Describe(p).Replace("\n", " · "), true, p == active))
            .ToList();
    }

    private void ShowRulesList()
    {
        RulesPanel.Visibility = _settings.DeviceRulesEnabled ? Visibility.Visible : Visibility.Collapsed;
        RulesList.ItemsSource = _settings.DeviceRules
            .Select(r => new FeatureItem(r, r.DeviceName, DeviceRuleManager.Describe(r), false, false))
            .ToList();
    }

    private void ShowDuckingSettings()
    {
        DuckingPanel.Visibility = _settings.DuckingEnabled ? Visibility.Visible : Visibility.Collapsed;
        DuckLevelButton.Content = _settings.DuckLevel == 0 ? "Silent" : $"{_settings.DuckLevel}%";
        _showingThreshold = true;
        DuckThresholdSlider.Value = _settings.DuckThreshold;
        _showingThreshold = false;
        DuckThresholdValue.Text = ThresholdText(_settings.DuckThreshold);
        DuckTriggerNow.Text = "";

        var triggers = new List<string>();
        if (_settings.DuckOnCallApps) triggers.Add("Call apps");
        triggers.AddRange(_settings.DuckTriggers.Select(a => a.Name));
        string when = triggers.Count == 0 ? "Nothing triggers it yet" : string.Join(", ", triggers);
        string what = _settings.DuckedApps.Count == 0 ? "lowers every other app"
            : "lowers " + string.Join(", ", _settings.DuckedApps.Select(a => a.Name));
        DuckingSummary.Text = $"{when}: {what}";
        DuckingSummary.ToolTip = DuckingSummary.Text;
    }

    /// <summary>Closes whichever feature page is open, keeping what was changed on it.</summary>
    private void LeaveFeaturePages()
    {
        if (_editingProfile != null)
        {
            StopRecording();
            if (string.IsNullOrWhiteSpace(_editingProfile.Name)) _editingProfile.Name = "Profile";
            _editingProfile = null;
            _settings.Save();
            CurrentApp.ApplyProfileHotkeys();
        }
        if (_editingRule != null)
        {
            // A new rule left without a device does nothing: drop it.
            if (_editingRule.DeviceId.Length == 0) _settings.DeviceRules.Remove(_editingRule);
            _editingRule = null;
            _settings.Save();
            CurrentApp.DeviceRules.Reconfigure();
        }
        _editingDucking = false;
        ProfileView.Visibility = RuleView.Visibility = DuckingView.Visibility = Visibility.Collapsed;
    }

    /// <summary>Swaps the settings page for one of the feature pages.</summary>
    private void OpenFeaturePage(Action fill, UIElement page) => ChangeContent(() =>
    {
        StopRecording();
        LeaveFeaturePages();
        fill();
        SettingsView.Visibility = SettingsPageView.Visibility = Visibility.Collapsed;
        MixerView.Visibility = Visibility.Collapsed;
        page.Visibility = Visibility.Visible;
    }, SlideDistance);

    private void OnFeatureBackClick(object sender, RoutedEventArgs e) =>
        ReturnToSettingsPage();

    private void OnEditFeatureClick(object sender, RoutedEventArgs e)
    {
        switch ((sender as FrameworkElement)?.DataContext)
        {
            case FeatureItem { Source: AudioProfile profile }: ShowProfilePage(profile); break;
            case FeatureItem { Source: DeviceRule rule }: ShowRulePage(rule); break;
        }
    }

    // --- Tray icon ---

    private void OnMiddleClickClick(object sender, RoutedEventArgs e)
    {
        _settings.MiddleClickMute = MiddleClickToggle.IsChecked == true;
        _settings.Save();
    }

    // --- Audio profiles ---

    private void OnProfilesToggleClick(object sender, RoutedEventArgs e)
    {
        _settings.ProfilesEnabled = ProfilesToggle.IsChecked == true;
        _settings.Save();
        CurrentApp.ApplyProfileHotkeys();
        ShowProfilesList();
    }

    private void OnNewProfileClick(object sender, RoutedEventArgs e) =>
        ShowProfilePage(CurrentApp.Profiles.AddFromCurrent());

    private void OnApplyProfileClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not FeatureItem { Source: AudioProfile profile }) return;
        CurrentApp.SwitchProfile(profile);
        ShowProfilesList();
    }

    private void ShowProfilePage(AudioProfile profile) => OpenFeaturePage(() =>
    {
        _editingProfile = profile;
        ProfileNameBox.Text = profile.Name;
        ProfileSummary.Text = ProfileManager.Describe(profile);
        _profileHotkeyRow.Hint.Text = _profileHotkeyRow.HintText;
        UpdateHotkeyButton(_profileHotkeyRow);
    }, ProfileView);

    private void OnProfileNameChanged(object sender, TextChangedEventArgs e)
    {
        if (_editingProfile != null) _editingProfile.Name = ProfileNameBox.Text.Trim();
    }

    private void OnProfilePageApplyClick(object sender, RoutedEventArgs e)
    {
        if (_editingProfile != null) CurrentApp.SwitchProfile(_editingProfile);
    }

    private void OnProfileUpdateClick(object sender, RoutedEventArgs e)
    {
        if (_editingProfile == null) return;
        CurrentApp.Profiles.Capture(_editingProfile);
        ProfileSummary.Text = ProfileManager.Describe(_editingProfile) + "\nSaved.";
    }

    private void OnProfileDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_editingProfile == null) return;
        AudioProfile profile = _editingProfile;
        _editingProfile = null;
        StopRecording();
        CurrentApp.Profiles.Remove(profile);
        CurrentApp.ApplyProfileHotkeys();
        ReturnToSettingsPage();
    }

    // --- Device rules ---

    private void OnRulesToggleClick(object sender, RoutedEventArgs e)
    {
        _settings.DeviceRulesEnabled = RulesToggle.IsChecked == true;
        _settings.Save();
        CurrentApp.DeviceRules.Reconfigure();
        ShowRulesList();
    }

    private void OnNewRuleClick(object sender, RoutedEventArgs e)
    {
        var rule = new DeviceRule();
        _settings.DeviceRules.Add(rule);
        ShowRulePage(rule);
    }

    private void ShowRulePage(DeviceRule rule) => OpenFeaturePage(() =>
    {
        _editingRule = rule;
        ShowRule();
    }, RuleView);

    private void ShowRule()
    {
        if (_editingRule == null) return;
        RuleDeviceText.Text = _editingRule.DeviceId.Length == 0 ? "Choose a device" : _editingRule.DeviceName;
        RuleDeviceButton.ToolTip = _editingRule.DeviceId.Length == 0 ? null : _editingRule.DeviceName;
        RuleDefaultToggle.IsChecked = _editingRule.MakeDefault;
        RuleAppsList.ItemsSource = _editingRule.Apps.ToList();
    }

    private void OnRuleDeviceClick(object sender, RoutedEventArgs e)
    {
        if (_editingRule == null) return;
        DeviceRule rule = _editingRule;
        ContextMenu menu = Menus.Create();
        menu.Items.Add(Menus.Caption("Playback device"));
        List<DeviceViewModel> devices = DeviceLayout.Order(_viewModel.Playback.Devices);
        foreach (DeviceViewModel device in devices)
        {
            string id = device.Id, name = device.Name;
            menu.Items.Add(Menus.Item(name, () => SetRuleDevice(rule, id, name),
                string.Equals(id, rule.DeviceId, StringComparison.OrdinalIgnoreCase)));
        }
        // The rule's device is usually unplugged while it is being edited: keep it on the list.
        if (rule.DeviceId.Length > 0 && !devices.Any(d => string.Equals(d.Id, rule.DeviceId, StringComparison.OrdinalIgnoreCase)))
            menu.Items.Add(Menus.Item(rule.DeviceName + " (not connected)", () => { }, true));
        menu.PlacementTarget = (UIElement)sender;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void SetRuleDevice(DeviceRule rule, string id, string name)
    {
        rule.DeviceId = id;
        rule.DeviceName = name;
        _settings.Save();
        CurrentApp.DeviceRules.Reconfigure();
        ShowRule();
    }

    private void OnRuleDefaultClick(object sender, RoutedEventArgs e)
    {
        if (_editingRule == null) return;
        _editingRule.MakeDefault = RuleDefaultToggle.IsChecked == true;
        _settings.Save();
        CurrentApp.DeviceRules.Reconfigure();
    }

    private void OnRuleDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_editingRule == null) return;
        _settings.DeviceRules.Remove(_editingRule);
        _editingRule = null;
        _settings.Save();
        CurrentApp.DeviceRules.Reconfigure();
        ReturnToSettingsPage();
    }

    // --- Auto-ducking ---

    private void OnDuckingToggleClick(object sender, RoutedEventArgs e)
    {
        _settings.DuckingEnabled = DuckingToggle.IsChecked == true;
        _settings.Save();
        CurrentApp.Ducking.Reconfigure();
        ShowDuckingSettings();
    }

    private void OnDuckLevelClick(object sender, RoutedEventArgs e)
    {
        ContextMenu menu = Menus.Create();
        foreach (int level in DuckLevels)
        {
            int chosen = level;
            menu.Items.Add(Menus.Item(level == 0 ? "Silent" : $"{level}%", () =>
            {
                _settings.DuckLevel = chosen;
                _settings.Save();
                CurrentApp.Ducking.Reconfigure();
                ShowDuckingSettings();
            }, level == _settings.DuckLevel));
        }
        menu.PlacementTarget = (UIElement)sender;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnDuckThresholdChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        int value = (int)Math.Round(e.NewValue);
        DuckThresholdValue.Text = ThresholdText(value);
        if (_showingThreshold || value == _settings.DuckThreshold) return;
        _settings.DuckThreshold = value;
        _settings.Save();
    }

    private static string ThresholdText(int value) => value == 0 ? "Any sound" : value.ToString();

    // Live reading next to the threshold, so it can be set just above the app's background noise.
    private void ShowTriggerLevel(int? level)
    {
        if (!IsVisible || SettingsPageView.Visibility != Visibility.Visible || _settingsPage != DuckingPage
            || DuckingPanel.Visibility != Visibility.Visible)
            return;
        DuckTriggerNow.Text = level == null ? "No call app is playing right now."
            : $"Loudest call app right now: {level}" + (level > 0 && level >= _settings.DuckThreshold ? " (ducking)" : "");
    }

    private void OnDuckingAppsClick(object sender, RoutedEventArgs e) => OpenFeaturePage(() =>
    {
        _editingDucking = true;
        ShowDuckingApps();
    }, DuckingView);

    private void ShowDuckingApps()
    {
        DuckCallAppsToggle.IsChecked = _settings.DuckOnCallApps;
        CallAppsText.Text = Ducking.CallAppList + ".";
        DuckTriggersList.ItemsSource = _settings.DuckTriggers.ToList();
        DuckedAppsList.ItemsSource = _settings.DuckedApps.ToList();
        DuckedHint.Visibility = _settings.DuckedApps.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnDuckCallAppsClick(object sender, RoutedEventArgs e)
    {
        _settings.DuckOnCallApps = DuckCallAppsToggle.IsChecked == true;
        _settings.Save();
        CurrentApp.Ducking.Reconfigure();
    }

    // --- App lists (rule apps, ducking triggers, ducked apps) ---

    /// <summary>The list an "add app" button (by its Tag) or a row's remove button (by its list) belongs to.</summary>
    private List<AppRef>? AppListFor(string? tag) => tag switch
    {
        "Rule" => _editingRule?.Apps,
        "Trigger" => _settings.DuckTriggers,
        "Ducked" => _settings.DuckedApps,
        _ => null,
    };

    private string? TagOfList(ItemsControl? list) =>
        list == RuleAppsList ? "Rule" : list == DuckTriggersList ? "Trigger" : list == DuckedAppsList ? "Ducked" : null;

    private void OnAddAppRefClick(object sender, RoutedEventArgs e)
    {
        string? tag = (sender as FrameworkElement)?.Tag as string;
        if (AppListFor(tag) is not { } list) return;
        ShowRunningAppsMenu((UIElement)sender, list.Select(a => a.Key), app =>
        {
            list.Add(app);
            AppListChanged(tag);
        });
    }

    /// <summary>Offers the running apps, leaving out those already on the list being added to.</summary>
    private void ShowRunningAppsMenu(UIElement anchor, IEnumerable<string> listed, Action<AppRef> add)
    {
        var skip = listed.ToHashSet(StringComparer.OrdinalIgnoreCase);
        List<AppRef> running = CurrentApp.Apps.Running().Where(a => !skip.Contains(a.Key)).ToList();

        ContextMenu menu = Menus.Create();
        menu.Items.Add(Menus.Caption("Running apps"));
        foreach (AppRef app in running)
        {
            AppRef chosen = app;
            menu.Items.Add(Menus.Item(app.Name, () => add(chosen)));
        }
        if (running.Count == 0)
            menu.Items.Add(new MenuItem { Header = "Start the app, then add it here", IsEnabled = false });
        menu.PlacementTarget = anchor;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnRemoveAppRefClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not AppRef app) return;
        string? tag = TagOfList(FindAncestor<ItemsControl>((DependencyObject)sender));
        if (AppListFor(tag) is not { } list) return;
        list.RemoveAll(a => string.Equals(a.Key, app.Key, StringComparison.OrdinalIgnoreCase));
        AppListChanged(tag);
    }

    private void AppListChanged(string? tag)
    {
        _settings.Save();
        if (tag == "Rule")
        {
            CurrentApp.DeviceRules.Reconfigure();
            ShowRule();
        }
        else
        {
            CurrentApp.Ducking.Reconfigure();
            if (_editingDucking) ShowDuckingApps();
        }
    }

    private static T? FindAncestor<T>(DependencyObject child) where T : DependencyObject
    {
        for (DependencyObject? node = VisualTreeHelper.GetParent(child); node != null; node = VisualTreeHelper.GetParent(node))
            if (node is T found) return found;
        return null;
    }
}
