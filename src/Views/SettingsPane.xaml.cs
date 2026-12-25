using System;
using System.Windows;
using System.Windows.Controls;

namespace GameShelf
{
    public partial class SettingsPane : UserControl
    {
        private readonly LibraryPreferences preferences;
        private readonly Action save;
        private readonly AppearanceEditor editor;
        private bool refreshing;
        internal event Action Closed;
        internal event Action<AppearanceTarget> HighlightChanged;
        internal event Action LibrarySyncChanged;
        internal event Action ResponsiveScalingChanged;
        internal event Action UiSoundsChanged;
        internal event Action UpdateNotificationsChanged;
        internal event Action HoverArtworkChanged;
        internal event Action CornerArtworkRequested;
        internal event Action ClearCornerArtworkRequested;
        internal event Action EasterEggChanged;
        internal Func<int, int, string> RegisterQuickShortcut;
        internal event Action ShortcutManagerRequested;

        internal SettingsPane(LibraryPreferences preferences, Action save, Action apply, Action resizeTiles, string dataDirectory)
        {
            this.preferences = preferences;
            this.save = save;
            refreshing = true;
            InitializeComponent();
            ConfirmLaunchToggle.IsChecked = preferences.ConfirmLaunch;
            AfterLaunchPicker.SelectedIndex = preferences.QuitAfterLaunch ? 2 : preferences.MinimizeAfterLaunch ? 1 : 0;
            QuickModifiers.ItemsSource = LaunchHotkeys.ModifierLabels;
            QuickKey.ItemsSource = LaunchHotkeys.Keys;
            QuickKey.SelectedIndex = Math.Max(0, Array.IndexOf(LaunchHotkeys.Keys, (char)(preferences.QuickLaunchKey ?? LaunchHotkeys.DefaultKey)));
            QuickModifiers.SelectedIndex = Math.Max(0, Array.IndexOf(LaunchHotkeys.ModifierValues,
                preferences.QuickLaunchModifiers ?? LaunchHotkeys.DefaultModifiers));
            OnClosePicker.SelectedIndex = preferences.QuitOnWindowClose ? 1 : 0;
            ResponsiveScalingToggle.IsChecked = !preferences.DisableResponsiveScaling;
            ConfirmQuitToggle.IsChecked = !preferences.SkipQuitConfirmation;
            ReducedTrayMemoryToggle.IsChecked = preferences.ReducedTrayMemory;
            UpdateTrayMemoryNotice();
            UiSoundsToggle.IsChecked = preferences.UiSoundsEnabled;
            UpdateNotificationsToggle.IsChecked = !preferences.DisableUpdateNotifications;
#if APPDEX_MANUAL_DOWNLOAD
            UpdateNotificationsToggle.Visibility = Visibility.Collapsed;
#else
            if (AppBuild.IsPreview) UpdateNotificationsToggle.Visibility = Visibility.Collapsed;
#endif
            HoverArtworkToggle.IsChecked = !preferences.DisableHoverArtwork;
            SteamSyncToggle.IsChecked = preferences.SyncSteam;
            SteamPlaytimeToggle.IsChecked = preferences.SyncSteamPlaytime;
            UpdateSteamPlaytimeVisibility();
            EpicSyncToggle.IsChecked = preferences.SyncEpic;
            if (preferences.EasterEgg == EasterEggState.Unlocked || preferences.EasterEgg == EasterEggState.Armed)
            {
                EasterEggCard.Visibility = Visibility.Visible;
                EasterEggToggle.IsChecked = preferences.EasterEgg == EasterEggState.Armed;
            }
            FreddyScareCard.Visibility = preferences.FreddyScareSeen ? Visibility.Visible : Visibility.Collapsed;
            FreddyScareToggle.IsChecked = !preferences.DisableFreddyScare;
            if (AppBuild.IsPreview) LibrarySyncCard.Visibility = TrayMemorySettings.Visibility = Visibility.Collapsed;
            editor = new AppearanceEditor(preferences, apply, resizeTiles, save, dataDirectory);
            editor.HighlightChanged += target => HighlightChanged?.Invoke(target);
            AppearanceHost.Content = editor;
            refreshing = false;
            UpdateCloseWarnings();
        }

        internal void CommitAppearance() { editor.Commit(); }

        internal void FocusQuickShortcut()
        {
            QuickModifiers.BringIntoView();
            QuickModifiers.Focus();
        }

        internal void FocusSteamPlaytime()
        {
            SettingsTabs.SelectedIndex = 0;
            SteamPlaytimeToggle.BringIntoView();
            SteamPlaytimeToggle.Focus();
        }

        internal void FocusUpdateNotifications()
        {
            SettingsTabs.SelectedIndex = 0;
            UpdateNotificationsToggle.BringIntoView();
            UpdateNotificationsToggle.Focus();
        }

        internal void FocusEpicSync()
        {
            SettingsTabs.SelectedIndex = 0;
            EpicSyncToggle.BringIntoView();
            EpicSyncToggle.Focus();
        }

        private void OpenShortcutManager(object sender, RoutedEventArgs e)
        {
            editor.Commit();
            ShortcutManagerRequested?.Invoke();
        }

        private void ChangeQuickModifiers(object sender, RoutedEventArgs e)
        {
            QuickKey.IsEnabled = QuickModifiers.SelectedIndex > 0;
        }

        private void SaveQuickShortcut(object sender, RoutedEventArgs e)
        {
            int modifiers = LaunchHotkeys.ModifierValues[Math.Max(0, QuickModifiers.SelectedIndex)];
            int key = modifiers == 0 ? 0 : (char)QuickKey.SelectedItem;
            string error = RegisterQuickShortcut?.Invoke(modifiers, key);
            QuickShortcutStatus.SetResourceReference(TextBlock.ForegroundProperty, error == null ? "AppMuted" : "AppDanger");
            if (error != null) AppError.Write(QuickShortcutStatus, error);
            else QuickShortcutStatus.Text = modifiers == 0 ? "Quick Launch shortcut turned off." : "Shortcut saved.";
            QuickShortcutStatus.Visibility = Visibility.Visible;
            if (error != null) return;
            preferences.QuickLaunchModifiers = modifiers;
            preferences.QuickLaunchKey = key;
            save();
        }

        internal void ShowAppearanceSample(FrameworkElement source, HighlightPart part, double radius) =>
            editor.ShowAppearanceSample(source, part, radius);

        private void ChangeBehavior(object sender, RoutedEventArgs e)
        {
            if (refreshing) return;
            preferences.ConfirmLaunch = ConfirmLaunchToggle.IsChecked == true;
            preferences.QuitAfterLaunch = AfterLaunchPicker.SelectedIndex == 2;
            preferences.MinimizeAfterLaunch = AfterLaunchPicker.SelectedIndex == 1;
            preferences.QuitOnWindowClose = OnClosePicker.SelectedIndex == 1;
            preferences.SkipQuitConfirmation = ConfirmQuitToggle.IsChecked == false;
            UpdateCloseWarnings();
            save();
        }

        private void UpdateCloseWarnings()
        {
            AfterLaunchWarning.Visibility = preferences.QuitAfterLaunch ? Visibility.Visible : Visibility.Collapsed;
            OnCloseWarning.Visibility = preferences.QuitOnWindowClose ? Visibility.Visible : Visibility.Collapsed;
            ConfirmQuitToggle.Visibility = OnCloseWarning.Visibility;
        }

        private void ChangeResponsiveScaling(object sender, RoutedEventArgs e)
        {
            if (refreshing) return;
            preferences.DisableResponsiveScaling = ResponsiveScalingToggle.IsChecked != true;
            ResponsiveScalingChanged?.Invoke();
            save();
        }

        private void ChangeEasterEgg(object sender, RoutedEventArgs e)
        {
            if (refreshing || EasterEggCard.Visibility != Visibility.Visible) return;
            preferences.EasterEgg = EasterEggToggle.IsChecked == true ? EasterEggState.Armed : EasterEggState.Unlocked;
            save();
            EasterEggChanged?.Invoke();
        }

        private void ChangeFreddyScare(object sender, RoutedEventArgs e)
        {
            if (refreshing || !preferences.FreddyScareSeen) return;
            preferences.DisableFreddyScare = FreddyScareToggle.IsChecked != true;
            if (preferences.DisableFreddyScare)
            {
                preferences.FreddyScareTarget = null;
                preferences.FreddyScarePrimed = false;
            }
            save();
            EasterEggChanged?.Invoke();
        }

        private void ChangeTrayMemory(object sender, RoutedEventArgs e)
        {
            if (refreshing) return;
            preferences.ReducedTrayMemory = ReducedTrayMemoryToggle.IsChecked == true;
            UpdateTrayMemoryNotice();
            save();
        }

        private void UpdateTrayMemoryNotice()
        {
            TrayMemoryNotice.Visibility = preferences.ReducedTrayMemory ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ChangeLibrarySync(object sender, RoutedEventArgs e)
        {
            if (refreshing) return;
            preferences.SyncSteam = SteamSyncToggle.IsChecked == true;
            preferences.SetGlobalSteamPlaytime(SteamPlaytimeToggle.IsChecked == true);
            preferences.SyncEpic = EpicSyncToggle.IsChecked == true;
            UpdateSteamPlaytimeVisibility();
            save();
            LibrarySyncChanged?.Invoke();
        }

        private void UpdateSteamPlaytimeVisibility()
        {
            SteamPlaytimeNote.Visibility = preferences.SyncSteamPlaytime ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ChangeUiSounds(object sender, RoutedEventArgs e)
        {
            if (refreshing) return;
            preferences.UiSoundsEnabled = UiSoundsToggle.IsChecked == true;
            save();
            UiSoundsChanged?.Invoke();
        }

        private void ChangeUpdateNotifications(object sender, RoutedEventArgs e)
        {
            if (refreshing) return;
            preferences.DisableUpdateNotifications = UpdateNotificationsToggle.IsChecked != true;
            save();
            UpdateNotificationsChanged?.Invoke();
        }

        private void ChangeHoverArtwork(object sender, RoutedEventArgs e)
        {
            if (refreshing) return;
            preferences.DisableHoverArtwork = HoverArtworkToggle.IsChecked != true;
            save();
            HoverArtworkChanged?.Invoke();
        }

        internal void SetCornerArtworkOverride(bool active)
        {
            ChooseCornerArtworkButton.Content = active ? "Change image…" : "Choose image…";
            ClearCornerArtworkButton.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ChooseCornerArtwork(object sender, RoutedEventArgs e) => CornerArtworkRequested?.Invoke();

        private void ClearCornerArtwork(object sender, RoutedEventArgs e) => ClearCornerArtworkRequested?.Invoke();

        private void Cancel(object sender, RoutedEventArgs e) { if (Closed != null) Closed(); }
    }
}
