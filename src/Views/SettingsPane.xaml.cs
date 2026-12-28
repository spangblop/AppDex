using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GameShelf
{
    public partial class SettingsPane : UserControl
    {
        private readonly LibraryPreferences preferences;
        private readonly Action save;
        private readonly AppearanceEditor editor;
        private bool refreshing;
        private bool recordingQuickShortcut;
        private int quickModifiers, quickKey;
        private ImageSource artworkPreviewImage;
        internal event Action Closed;
        internal event Action<AppearanceTarget> HighlightChanged;
        internal event Action LibrarySyncChanged;
        internal event Action LibraryPaginationChanged;
        internal event Action ResetAppDataRequested;
        internal event Action RemoveAppDexRequested;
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
            quickModifiers = preferences.QuickLaunchModifiers ?? LaunchHotkeys.DefaultModifiers;
            quickKey = preferences.QuickLaunchKey ?? LaunchHotkeys.DefaultKey;
            UpdateQuickShortcutLabel();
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
            ArtworkLayoutPicker.SelectedIndex = (int)preferences.ArtworkBackgroundLayout;
            ArtworkAnimationPicker.SelectedIndex = (int)preferences.ArtworkBackgroundAnimation;
            UpdateArtworkPositions(preferences.ArtworkBackgroundPosition);
            LibraryPaginationToggle.IsChecked = !preferences.DisableLibraryPagination;
            LibraryPageSizeInput.Text = preferences.LibraryPageSize.ToString();
            LibraryPageSizePanel.IsEnabled = !preferences.DisableLibraryPagination;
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

        internal void CommitAppearance() { CommitLibraryPageSize(); editor.Commit(); }

        private void ResetAppDexData(object sender, RoutedEventArgs e) => ResetAppDataRequested?.Invoke();

        private void RemoveAppDex(object sender, RoutedEventArgs e) => RemoveAppDexRequested?.Invoke();

        internal void FocusQuickShortcut()
        {
            QuickShortcutButton.BringIntoView();
            QuickShortcutButton.Focus();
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

        internal void FocusBackgroundArtwork()
        {
            SettingsTabs.SelectedIndex = 0;
            if (ArtworkSettingsPanel.Visibility != Visibility.Visible) ToggleArtworkSettings(null, null);
            ArtworkSettingsPanel.BringIntoView();
            ArtworkSettingsButton.Focus();
        }

        private void OpenShortcutManager(object sender, RoutedEventArgs e)
        {
            editor.Commit();
            ShortcutManagerRequested?.Invoke();
        }

        private void UpdateQuickShortcutLabel()
        {
            QuickShortcutButton.Content = recordingQuickShortcut ? "Press your shortcut…" :
                quickKey == 0 ? "Record shortcut…" : LaunchHotkeys.Describe(quickModifiers, quickKey);
            ClearQuickShortcutButton.IsEnabled = quickKey != 0;
        }

        private void BeginQuickShortcutCapture(object sender, RoutedEventArgs e)
        {
            QuickShortcutButton.Focus();
            recordingQuickShortcut = true;
            UpdateQuickShortcutLabel();
            SetQuickShortcutStatus("Press a key combination or a function key. Esc cancels.");
        }

        private void CancelQuickShortcutCapture(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (!recordingQuickShortcut) return;
            recordingQuickShortcut = false;
            UpdateQuickShortcutLabel();
            QuickShortcutStatus.Visibility = Visibility.Collapsed;
        }

        private void ClearQuickShortcut(object sender, RoutedEventArgs e)
        {
            recordingQuickShortcut = false;
            quickModifiers = quickKey = 0;
            UpdateQuickShortcutLabel();
            SetQuickShortcutStatus("Save shortcut to turn off Quick Launch's hotkey.");
        }

        internal bool HandleShortcutKey(KeyEventArgs e)
        {
            if (!recordingQuickShortcut || !QuickShortcutButton.IsKeyboardFocused) return false;
            e.Handled = true;
            if (e.IsRepeat) return true;
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            int modifiers = (int)Keyboard.Modifiers;
            if (key == Key.Escape && modifiers == 0)
            {
                CancelQuickShortcutCapture(null, null);
                return true;
            }
            if (key == Key.LeftAlt || key == Key.RightAlt || key == Key.LeftCtrl || key == Key.RightCtrl ||
                key == Key.LeftShift || key == Key.RightShift || key == Key.LWin || key == Key.RWin) return true;
            return RecordQuickShortcut(modifiers, KeyInterop.VirtualKeyFromKey(key));
        }

        internal bool CaptureRegisteredShortcut(int modifiers, int key) =>
            recordingQuickShortcut && QuickShortcutButton.IsKeyboardFocused && RecordQuickShortcut(modifiers, key);

        private bool RecordQuickShortcut(int modifiers, int key)
        {
            if (!LaunchHotkeys.IsAssignable(modifiers, key))
            {
                SetQuickShortcutStatus(key == 0x7b ? "Windows reserves F12. Choose another key." :
                    "Use a modifier with this key, or choose a function key.");
                return true;
            }
            quickModifiers = modifiers;
            quickKey = key;
            recordingQuickShortcut = false;
            UpdateQuickShortcutLabel();
            SetQuickShortcutStatus("Press Save shortcut to apply.");
            return true;
        }

        private void SetQuickShortcutStatus(string message)
        {
            QuickShortcutStatus.SetResourceReference(TextBlock.ForegroundProperty, "AppMuted");
            QuickShortcutStatus.Text = message;
            QuickShortcutStatus.Visibility = Visibility.Visible;
        }

        private void SaveQuickShortcut(object sender, RoutedEventArgs e)
        {
            string error = RegisterQuickShortcut?.Invoke(quickModifiers, quickKey);
            QuickShortcutStatus.SetResourceReference(TextBlock.ForegroundProperty, error == null ? "AppMuted" : "AppDanger");
            if (error != null) AppError.Write(QuickShortcutStatus, error);
            else QuickShortcutStatus.Text = quickKey == 0 ? "Quick Launch shortcut turned off." : "Shortcut saved.";
            QuickShortcutStatus.Visibility = Visibility.Visible;
            if (error != null) return;
            preferences.QuickLaunchModifiers = quickModifiers;
            preferences.QuickLaunchKey = quickKey;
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

        private void ChangeLibraryPagination(object sender, RoutedEventArgs e)
        {
            if (refreshing) return;
            preferences.DisableLibraryPagination = LibraryPaginationToggle.IsChecked != true;
            LibraryPageSizePanel.IsEnabled = !preferences.DisableLibraryPagination;
            LibraryPageSizeInput.Text = preferences.LibraryPageSize.ToString();
            LibraryPageSizeError.Visibility = Visibility.Collapsed;
            save();
            LibraryPaginationChanged?.Invoke();
        }

        private void CommitLibraryPageSize()
        {
            if (refreshing || preferences.DisableLibraryPagination) return;
            if (!int.TryParse(LibraryPageSizeInput.Text, out int size) || size <= 0)
            {
                LibraryPageSizeError.Visibility = Visibility.Visible;
                return;
            }
            LibraryPageSizeError.Visibility = Visibility.Collapsed;
            if (preferences.LibraryPageSize == size) return;
            preferences.LibraryPageLimit = size;
            save();
            LibraryPaginationChanged?.Invoke();
        }

        private void SaveLibraryPageSize(object sender, KeyboardFocusChangedEventArgs e) => CommitLibraryPageSize();

        private void LibraryPageSizeKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Enter) return;
            CommitLibraryPageSize();
            e.Handled = true;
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

        internal void SetArtworkPreview(ImageSource artwork)
        {
            artworkPreviewImage = artwork ?? new DrawingImage(new GeometryDrawing(
                new LinearGradientBrush(Color.FromRgb(65, 173, 168), Color.FromRgb(196, 130, 79), 35), null,
                new RectangleGeometry(new Rect(0, 0, 320, 180))));
            if (ArtworkSettingsPanel.Visibility == Visibility.Visible) RefreshArtworkPreview();
        }

        private void ToggleArtworkSettings(object sender, RoutedEventArgs e)
        {
            bool opening = ArtworkSettingsPanel.Visibility != Visibility.Visible;
            ArtworkSettingsPanel.Visibility = opening ? Visibility.Visible : Visibility.Collapsed;
            ArtworkSettingsButton.Content = opening ? "Hide settings" : "Customize…";
            if (opening)
            {
                ArtworkSettingsPanel.BringIntoView();
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(RefreshArtworkPreview));
            }
            else ArtworkPreview.ClearArtwork();
        }

        private void UpdateArtworkPositions(BackgroundArtworkPosition selected)
        {
            bool corners = ArtworkLayoutPicker.SelectedIndex == (int)BackgroundArtworkLayout.Corners;
            ArtworkPositionLabel.Content = ArtworkLayoutPicker.SelectedIndex == (int)BackgroundArtworkLayout.Full ? "Image focus" : "Position";
            ArtworkPositionPicker.ItemsSource = corners
                ? new[] { "Top right + bottom left", "Top left + bottom right" }
                : new[] { "Top right", "Top left", "Bottom right", "Bottom left", "Center" };
            int index = (int)selected;
            if (corners) index = selected == BackgroundArtworkPosition.TopLeft || selected == BackgroundArtworkPosition.BottomRight ? 1 : 0;
            ArtworkPositionPicker.SelectedIndex = index;
        }

        private void ChangeArtworkLayout(object sender, SelectionChangedEventArgs e)
        {
            if (refreshing || ArtworkLayoutPicker.SelectedIndex < 0) return;
            refreshing = true;
            UpdateArtworkPositions(ArtworkLayoutPicker.SelectedIndex == (int)BackgroundArtworkLayout.Full
                ? BackgroundArtworkPosition.Center : preferences.ArtworkBackgroundPosition);
            refreshing = false;
            ChangeArtworkOptions(sender, e);
        }

        private void ChangeArtworkOptions(object sender, SelectionChangedEventArgs e)
        {
            if (refreshing || ArtworkLayoutPicker.SelectedIndex < 0 || ArtworkPositionPicker.SelectedIndex < 0 || ArtworkAnimationPicker.SelectedIndex < 0) return;
            preferences.ArtworkBackgroundLayout = (BackgroundArtworkLayout)ArtworkLayoutPicker.SelectedIndex;
            preferences.ArtworkBackgroundPosition = (BackgroundArtworkPosition)ArtworkPositionPicker.SelectedIndex;
            preferences.ArtworkBackgroundAnimation = (BackgroundArtworkAnimation)ArtworkAnimationPicker.SelectedIndex;
            save();
            HoverArtworkChanged?.Invoke();
            RefreshArtworkPreview();
        }

        private void RefreshArtworkPreview()
        {
            if (ArtworkSettingsPanel.Visibility != Visibility.Visible) return;
            ArtworkPreview.Configure(preferences.ArtworkBackgroundLayout, preferences.ArtworkBackgroundPosition, preferences.ArtworkBackgroundAnimation);
            ArtworkPreview.ClearArtwork();
            ArtworkPreview.ShowArtwork(artworkPreviewImage, preferences.Appearance.Motion, 1);
        }

        private void ReplayArtworkPreview(object sender, RoutedEventArgs e) => RefreshArtworkPreview();

        private void ResetArtworkSettings(object sender, RoutedEventArgs e)
        {
            refreshing = true;
            ArtworkLayoutPicker.SelectedIndex = (int)BackgroundArtworkLayout.Corners;
            ArtworkAnimationPicker.SelectedIndex = (int)BackgroundArtworkAnimation.Slide;
            UpdateArtworkPositions(BackgroundArtworkPosition.TopRight);
            refreshing = false;
            ChangeArtworkOptions(sender, null);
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
