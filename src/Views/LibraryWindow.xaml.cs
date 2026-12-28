using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

[assembly: AssemblyTitle("AppDex")]
[assembly: AssemblyProduct("AppDex")]
[assembly: AssemblyInformationalVersion(GameShelf.AppBuild.VersionLabel)]
[assembly: AssemblyVersion(GameShelf.AppBuild.VersionNumber + ".0")]
[assembly: AssemblyFileVersion(GameShelf.AppBuild.VersionNumber + ".0")]

namespace GameShelf
{
    public partial class LibraryWindow : Window
    {
        private readonly GameCatalog catalog;
        private readonly PreferenceWriter preferenceWriter;
        private readonly UiSounds uiSounds = new UiSounds();
        private LibraryPreferences preferences;
        private StartupRegistration startup;
        private StartupMode? startupSelection;
        private bool refreshingStartup;
        internal Process UpdateTrayCoordinator;
        internal IEnumerable<Game> Games { get { return catalog.Games; } }
        internal bool QuitOnWindowClose => preferences.QuitOnWindowClose;
        internal bool StartupInTray => preferences.StartupInTray;
        internal bool HasPendingLaunch => pending.Keys.Any(game => game.Launching);
        internal event Action QuitRequested;
        internal event Action<Game> ResetActivityRequested;
        internal event Action<Game> WebsiteOpened;
        internal event Action SaveActivityRequested;
        internal event Action RefreshActivityRequested;
        internal event Action GameShortcutsChanged;
        internal event Action QuickLaunchLookChanged;
        internal event Action LibraryChanged;
        internal event Action<string> HiddenLaunchError;
        internal Func<Game, int, int, string> ValidateGameShortcut;
        internal Func<Game, GameSettings, string> ValidateGameShortcuts;
        internal Action<Game, LaunchProfile, CancellationToken, Action<LaunchStage>> LaunchGameProfile = Game.LaunchUsingProfile;
        internal Func<Game, Task<bool>> ResumeGame;
        internal Func<int, int, string> RegisterQuickShortcut;
        internal int QuickLaunchModifiers => preferences.QuickLaunchModifiers ?? LaunchHotkeys.DefaultModifiers;
        internal int QuickLaunchKey => preferences.QuickLaunchKey ?? LaunchHotkeys.DefaultKey;
        internal QuickLaunchAppearance QuickLaunchLook => preferences.QuickLaunchLook;
        internal IEnumerable<string> PinnedGameIds => preferences.Pins;

        internal void OpenQuickLaunchCustomization()
        {
            if (DrawerContent.Content is SettingsPane settings) settings.CommitAppearance();
            var editor = new QuickLaunchSettingsPane(QuickLaunchLook, Games, PinnedGameIds);
            editor.Saved += look =>
            {
                preferences.QuickLaunchLook = look;
                QuickLaunchLookChanged?.Invoke();
                QueuePreferences();
                ClosePanel();
            };
            ShowPanel("Customize Quick Launch", editor);
        }

        internal void SetQuickLaunchHint(string shortcut)
        {
            QuickLaunchHint.Visibility = shortcut == null ? Visibility.Collapsed : Visibility.Visible;
            QuickLaunchHint.Text = shortcut == null ? "" : "Quick launch · " + shortcut;
            QuickLaunchHint.ToolTip = shortcut == null ? null :
                "Press " + shortcut + " to open Quick Launch from anywhere while AppDex is running.";
        }

        private readonly Action<Game> launch;
        private const long LaunchTimeoutMilliseconds = 15000;
        private const long MinecraftModpackTimeoutMilliseconds = 300000;
        private readonly Dictionary<Game, PendingLaunch> pending = new Dictionary<Game, PendingLaunch>();
        private readonly ObservableCollection<Game> moddedLaunches = new ObservableCollection<Game>();
        private readonly DispatcherTimer launchWatch = new DispatcherTimer(DispatcherPriority.Background);
        private readonly Dictionary<Game, long> lastClick = new Dictionary<Game, long>();
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private readonly List<Button> visible = new List<Button>();
        private int latestRequest;
        private bool fullscreen;
        private bool activityOrderDirty;
        private WindowState previousState;
        private double interfaceScale;
        private double tileScaleFactor = 1;

        private sealed class PendingLaunch
        {
            internal readonly CancellationTokenSource Cancellation = new CancellationTokenSource();
            internal int Number;
            internal long Deadline;
            internal bool RequestSent;
            internal bool ShowProgress;
            internal LaunchProfile Profile;
        }

        internal LibraryWindow(LibraryPreferences startupPreferences)
            : this(Game.Launch, new GameCatalog(AppBuild.DataDirectory, startupPreferences), startupPreferences)
        {
            try
            {
                InitializeStartupPicker(new StartupRegistration(Environment.GetFolderPath(Environment.SpecialFolder.Startup),
                    typeof(DesktopHost).Assembly.Location));
            }
            catch (Exception error)
            {
                StartupPicker.ToolTip = AppError.Message("Couldn't read startup settings. " + error.Message);
            }
        }

        internal LibraryWindow(Action<Game> launchGame, GameCatalog catalog)
            : this(launchGame, catalog, LibraryPreferences.Load(catalog.PreferencesFile)) { }

        private LibraryWindow(Action<Game> launchGame, GameCatalog catalog, LibraryPreferences startupPreferences)
        {
            this.catalog = catalog;
            launch = launchGame;
            preferences = startupPreferences;
            preferenceWriter = new PreferenceWriter(catalog.PreferencesFile, error =>
            {
                if (!Dispatcher.HasShutdownStarted)
                    Dispatcher.BeginInvoke(DispatcherPriority.Background,
                        new Action(() => AnnounceError("Couldn't save settings. " + error.Message)));
            });
            AppAppearance.Apply(preferences, showWallpaper: false);
            InitializeComponent();
            ConfigureBackgroundArtwork();
            ModdedLaunchProgress.ItemsSource = moddedLaunches;
            ApplyLayoutChrome();
            HoverBackdrop.TrackChrome(HeaderBar, PinnedRail, FooterBar);
            tilePlayMenuTimer.Tick += UpdateTilePlayMenu;
            idleArtworkTimer.Tick += ShowIdleArtwork;
            artworkGapTimer.Tick += delegate { EndArtworkHover(); };
            headerDropdowns = new Control[] { StartupPicker, SortPicker, SourcePicker, PreviewSortButton, PreviewSourceButton,
                ImportButton, AddGameButton, ToolsButton, DiceButton };
            Title = AppBuild.Name;
            BuildNumber.Content = "Build " + AppBuild.VersionLabel + " · Credits";
            WhatsNewButton.Visibility = WhatsNew.IsAvailable ? Visibility.Visible : Visibility.Collapsed;
#if !APPDEX_MANUAL_DOWNLOAD
            UpdateAvailableButton.Click += OpenAvailableUpdate;
#endif
            if (AppBuild.IsPreview)
            {
                SortPicker.Visibility = SourcePicker.Visibility = Visibility.Collapsed;
                PreviewSortButton.Visibility = PreviewSourceButton.Visibility = Visibility.Visible;
            }
            Width = Math.Min(Width, SystemParameters.WorkArea.Width);
            Height = Math.Min(Height, SystemParameters.WorkArea.Height);
            SortPicker.SelectedIndex = preferences.Sort;
            RefreshAlphabeticalSort();
            SourcePicker.SelectedIndex = preferences.Source;
            SearchBox.TextChanged += delegate
            {
                if (switchingScope) return;
                ResetLibraryPage();
                if (!libraryVisible || libraryNeedsRender || tileDrag != null) RenderLibrary();
                else RenderArrangement(libraryById, reuseTiles: true);
            };
            SortPicker.SelectionChanged += delegate
            {
                preferences.Sort = SortPicker.SelectedIndex;
                RefreshAlphabeticalSort();
                if (activeGroupId != null && preferences.Sort != 2) RestoreLibraryScope();
                ResetLibraryPage();
                CommitPreferences();
            };
            SourcePicker.SelectionChanged += delegate
            {
                if (switchingScope) return;
                ResetLibraryPage();
                if (activeGroupId != null) RenderLibrary();
                else
                {
                    preferences.Source = SourcePicker.SelectedIndex;
                    CommitPreferences();
                }
            };
            PreviewKeyDown += SearchKeys;
            PreviewMouseDown += SwitchDropdownOnMouseDown;
            PreviewMouseDown += DismissTilePlayMenuOnClick;
            Body.SizeChanged += delegate { ResizeLibrary(); };
            LibraryScroll.SizeChanged += delegate { ResizeTiles(); };
            Covers.SizeChanged += delegate { UpdateTileViewport(); };
            PreviewMouseMove += MoveTilePointer;
            PreviewMouseLeftButtonUp += ReleaseTilePointer;
            LostMouseCapture += TileCaptureLost;
            InitializeShortcutDragHint();
            InitializeHealthMonitoring();
            Deactivated += delegate
            {
                EndTileDrag(false);
                if (artworkHoverTile != null) EndArtworkHover();
                CloseTilePlayMenu();
            };
            LibraryScroll.ScrollChanged += delegate(object sender, ScrollChangedEventArgs e)
            {
                if (e.ViewportWidthChange != 0 || IsCinematic && e.ViewportHeightChange != 0) ResizeTiles();
                else UpdateTileViewport();
            };
            SourceInitialized += delegate { ApplyWindowChrome(); };
            IsVisibleChanged += delegate { SetLibraryVisible(IsVisible); };
            trayArtworkCleanup.Tick += delegate
            {
                trayArtworkCleanup.Stop();
                // WPF's decoded bitmaps hold native memory until the abandoned image objects are collected.
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);
            };
            launchWatch.Tick += delegate { ExpireLaunches(clock.ElapsedMilliseconds); };
            Closed += delegate
            {
                libraryClosed = true;
                DiscardUndo();
                pendingLibraryPreload?.Abort();
                ClearArtworkCache();
                CloseTilePlayMenu();
                ClearArtworkHover();
                trayArtworkCleanup.Stop();
                launchWatch.Stop();
                uiSounds.Dispose();
            };
            RenderLibrary();
            InitializeLibrarySync();
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, uint attribute, ref int value, int size);

        private void ApplyWindowChrome()
        {
            IntPtr handle = new WindowInteropHelper(this).Handle;
            if (handle == IntPtr.Zero) return;
            int dark = AppAppearance.DarkTitleBar(preferences) ? 1 : 0;
            DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
        }

        private void OpenSettings(object sender, RoutedEventArgs e) => ShowSettings();

        private void ShowSettings(bool focusSteamPlaytime = false, Action back = null, bool focusUpdateNotifications = false,
            bool focusEpicSync = false)
        {
            try
            {
                var settings = new SettingsPane(preferences, QueuePreferences, delegate
                {
                    AppAppearance.Apply(preferences, showWallpaper: IsVisible || keepLibraryWarm);
                    ApplyResponsiveSizing(ClientArea.RenderSize);
                    ApplyLayoutChrome();
#if !APPDEX_MANUAL_DOWNLOAD
                    RefreshUpdatePulse();
#endif
                    ApplyWindowChrome();
                    RenderLibrary();
                }, ResizeTiles, Path.GetDirectoryName(catalog.PreferencesFile));
                settings.Closed += back == null ? (Action)ClosePanel : () => { settings.CommitAppearance(); back(); };
                settings.HighlightChanged += HighlightAppearance;
                settings.LibrarySyncChanged += UpdateLibrarySync;
                settings.LibraryPaginationChanged += delegate { savedLibraryPage = 0; ResetLibraryPage(); RenderLibrary(); };
                settings.ResetAppDataRequested += () => ConfirmResetAppData(() => ShowSettings());
                settings.RemoveAppDexRequested += () => ConfirmRemoveAppDex(() => ShowSettings());
                settings.ResponsiveScalingChanged += () => ApplyResponsiveSizing(ClientArea.RenderSize);
                settings.EasterEggChanged += RenderLibrary;
                settings.RegisterQuickShortcut = RegisterQuickShortcut;
                settings.ShortcutManagerRequested += ShowShortcutManager;
                settings.UiSoundsChanged += delegate
                {
                    if (!preferences.UiSoundsEnabled) uiSounds.Stop();
                };
#if !APPDEX_MANUAL_DOWNLOAD
                settings.UpdateNotificationsChanged += delegate
                {
                    UpdateNotificationPreferenceChanged?.Invoke(UpdateNotificationsEnabled);
                    if (UpdateNotificationsEnabled && availableUpdate != null) UpdateFound?.Invoke(availableUpdate);
                };
#endif
                settings.HoverArtworkChanged += delegate
                {
                    ConfigureBackgroundArtwork();
                    if (preferences.DisableHoverArtwork && customCornerArtwork == null) ClearArtworkHover();
                };
                settings.SetArtworkPreview(customCornerArtwork ?? Games.Select(game => game.Artwork).FirstOrDefault(artwork => artwork != null));
                settings.SetCornerArtworkOverride(File.Exists(catalog.CornerArtworkFile));
                settings.CornerArtworkRequested += () => ChooseCustomCornerArtwork(settings);
                settings.ClearCornerArtworkRequested += () => RemoveCustomCornerArtwork(settings);
                ShowPanel("Settings", settings);
                if (focusSteamPlaytime) Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(settings.FocusSteamPlaytime));
                if (focusUpdateNotifications) Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(settings.FocusUpdateNotifications));
                if (focusEpicSync) Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(settings.FocusEpicSync));
            }
            catch (Exception error) { AnnounceError("Couldn't open settings. " + error.Message); }
        }

        private int cornerRevision;

        private async void LoadCustomCornerArtwork()
        {
            int revision = ++cornerRevision;
            string path = catalog.CornerArtworkFile;
            try
            {
                var image = await Task.Run(() => File.Exists(path) ? GameCatalog.ReadSizedPicture(path, 1920) : null);
                if (image != null && revision == cornerRevision && libraryVisible && !libraryClosed)
                    SetCustomCornerArtwork(image);
            }
            catch (Exception error)
            {
                if (revision == cornerRevision && libraryVisible && !libraryClosed)
                    AnnounceError("Couldn't load the custom corner artwork. " + error.Message);
            }
        }

        private void ChooseCustomCornerArtwork(SettingsPane settings)
        {
            var picker = new OpenFileDialog {
                Title = "Choose custom background artwork",
                Filter = "Pictures (*.png;*.jpg;*.jpeg;*.bmp;*.gif)|*.png;*.jpg;*.jpeg;*.bmp;*.gif",
                CheckFileExists = true
            };
            if (picker.ShowDialog(this) != true) return;
            try
            {
                SetCustomCornerArtwork(catalog.SaveCornerArtwork(picker.FileName));
                settings.SetCornerArtworkOverride(true);
                settings.SetArtworkPreview(customCornerArtwork);
            }
            catch (Exception error) { AnnounceError("Couldn't set the custom corner artwork. " + error.Message); }
        }

        private void RemoveCustomCornerArtwork(SettingsPane settings)
        {
            try
            {
                File.Delete(catalog.CornerArtworkFile);
                SetCustomCornerArtwork(null);
                settings.SetCornerArtworkOverride(false);
                settings.SetArtworkPreview(Games.Select(game => game.Artwork).FirstOrDefault(artwork => artwork != null));
            }
            catch (Exception error) { AnnounceError("Couldn't remove the custom corner artwork. " + error.Message); }
        }

        private void SetCustomCornerArtwork(System.Windows.Media.ImageSource artwork)
        {
            cornerRevision++;
            customCornerArtwork = artwork;
            ClearArtworkHover();
            if (artwork != null) HoverBackdrop.ShowArtwork(artwork, 0, 1);
            else RefreshIdleArtwork();
        }

        private void ConfigureBackgroundArtwork() => HoverBackdrop.Configure(preferences.ArtworkBackgroundLayout,
            preferences.ArtworkBackgroundPosition, preferences.ArtworkBackgroundAnimation);

        private void ResizeHeader(object sender, SizeChangedEventArgs e)
        {
            UpdateHeaderLayout(e.NewSize.Width);
        }

        private void UpdateHeaderLayout(double width)
        {
            if (HeaderControls == null) return;
            bool narrow = width < (ExperimentalLayout ? 650 : 820);
            Grid.SetRow(HeaderControls, narrow ? 1 : 0);
            Grid.SetColumn(HeaderControls, narrow ? 0 : 1);
            Grid.SetColumnSpan(HeaderControls, narrow ? 2 : 1);
            HeaderControls.Margin = narrow ? new Thickness(0, 7, 0, 0) : new Thickness(10, 0, 0, 0);
        }

        private void ResizeInterface(object sender, SizeChangedEventArgs e) => ApplyResponsiveSizing(e.NewSize);

        private void ApplyResponsiveSizing(Size client)
        {
            if (WindowState == WindowState.Minimized || client.Width <= 0 || client.Height <= 0) return;
            // Measure the unscaled client area so the next layout cannot feed back into the scale calculation.
            double room = preferences.DisableResponsiveScaling ? 1 : Math.Min(1, Math.Min(client.Width / 1440, client.Height / 900));
            double fit = Math.Max(.78, 1 - (1 - room) * .55);
            double scale = room == 1 ? preferences.Scale : Math.Max(.75, Math.Round(preferences.Scale * fit, 2));
            double tileFactor = Math.Max(.94, Math.Round(1 - (1 - room) * .13, 2));
            bool scaleChanged = interfaceScale != scale;
            bool tileScaleChanged = tileScaleFactor != tileFactor;
            if (!scaleChanged && !tileScaleChanged) return;
            EndTileDrag(false);
            CloseTilePlayMenu();
            CloseMenu();
            if (scaleChanged)
            {
                interfaceScale = scale;
                var transform = new ScaleTransform(scale, scale);
                transform.Freeze();
                Resources["AppScale"] = transform;
            }
            if (tileScaleChanged)
            {
                tileScaleFactor = tileFactor;
                ResizeTiles();
            }
        }

        private void InitializeStartupPicker(StartupRegistration registration)
        {
            startup = registration;
            bool registered = startup.IsRegistered();
            var current = registered ? (preferences.StartupInTray ? StartupMode.LaunchInTray : StartupMode.LaunchApp) : StartupMode.None;
            RefreshStartupPicker(current);
            StartupPicker.IsEnabled = true;
            // Use the original first-run default without recreating a startup shortcut a user has disabled or removed.
            if (!registered && !preferences.StartupChoice.HasValue && !AppBuild.IsPreview && preferences.LoadError == null)
            {
                try
                {
                    startup.SetRegistered(true);
                    current = StartupMode.LaunchApp;
                }
                catch (Exception error)
                {
                    StartupPicker.ToolTip = AppError.Message("Couldn't set startup mode. " + error.Message);
                    return;
                }
            }
            SaveStartupChoice(current);
        }

        private void SaveStartupChoice(StartupMode selection)
        {
            bool inTray = selection == StartupMode.LaunchInTray;
            bool acknowledged = selection == StartupMode.None && preferences.StartupWarningAcknowledged;
            bool changed = preferences.StartupChoice != selection || preferences.StartupInTray != inTray
                || preferences.StartupWarningAcknowledged != acknowledged;
            preferences.StartupChoice = selection;
            preferences.StartupInTray = inTray;
            preferences.StartupWarningAcknowledged = acknowledged;
            RefreshStartupPicker(selection);
            if (changed) QueuePreferences();
        }

        private void RefreshStartupPicker(StartupMode selection)
        {
            refreshingStartup = true;
            startupSelection = selection;
            StartupPicker.SelectedIndex = (int)selection;
            StartupWarningRow.Visibility = selection == StartupMode.None && !preferences.StartupWarningAcknowledged
                ? Visibility.Visible : Visibility.Collapsed;
            refreshingStartup = false;
        }

        private void AcknowledgeStartupWarning(object sender, RoutedEventArgs e)
        {
            preferences.StartupWarningAcknowledged = true;
            StartupWarningRow.Visibility = Visibility.Collapsed;
            StartupPicker.Focus();
            QueuePreferences();
        }

        private void ChangeStartup(object sender, SelectionChangedEventArgs e)
        {
            if (refreshingStartup || startup == null || !startupSelection.HasValue || StartupPicker.SelectedIndex < 0) return;
            var selected = (StartupMode)StartupPicker.SelectedIndex;
            if (selected == startupSelection.Value) return;
            try
            {
                startup.SetRegistered(selected != StartupMode.None);
                SaveStartupChoice(selected);
                StartupPicker.ToolTip = null;
            }
            catch (Exception error)
            {
                RefreshStartupPicker(startupSelection.Value);
                AnnounceError("Couldn't update startup. " + error.Message);
            }
        }

        private void RefreshAlphabeticalSort()
        {
            AlphabeticalSortItem.Content = preferences.AlphabeticalSortDescending ? "Z to A" : "A to Z";
            ReverseAlphabeticalSortButton.Visibility = preferences.Sort == 4 && !AppBuild.IsPreview ? Visibility.Visible : Visibility.Collapsed;
            ReverseAlphabeticalSortButton.ToolTip = preferences.AlphabeticalSortDescending ? "Switch to A to Z" : "Switch to Z to A";
        }

        private void ReverseAlphabeticalSort(object sender, RoutedEventArgs e)
        {
            preferences.AlphabeticalSortDescending = !preferences.AlphabeticalSortDescending;
            RefreshAlphabeticalSort();
            ResetLibraryPage();
            CommitPreferences();
        }

        private void FullscreenClick(object sender, RoutedEventArgs e) { ToggleFullscreen(); }

        private void ToggleFullscreen()
        {
            if (AppBuild.IsPreview)
            {
                ShowPreviewNotice(FullscreenButton);
                return;
            }
            EndTileDrag(false);
            if (!fullscreen) previousState = WindowState;
            WindowState = WindowState.Normal;
            fullscreen = !fullscreen;
            WindowStyle = fullscreen ? WindowStyle.None : WindowStyle.SingleBorderWindow;
            ResizeMode = fullscreen ? ResizeMode.NoResize : ResizeMode.CanResize;
            WindowState = fullscreen ? WindowState.Maximized : previousState;
        }

        private void OpenImport(string source)
        {
            if (catalog.LoadError != null) { AnnounceError(catalog.LoadError); return; }
            var import = new ImportPane(catalog, source);
            import.Closed += ClosePanel;
            import.Completed += delegate
            {
                ClosePanel();
                if (activeGroupId != null) RestoreLibraryScope();
                CommitPreferences();
                Announce("Imported " + AppCount(import.Added.Count) + ".");
            };
            ShowPanel(source == "Steam" ? "Import Steam library" : source == "Epic" ? "Import Epic Games library" : "Scan open apps", import);
        }

        private void EditCover(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            var button = (Button)sender;
            var game = (Game)button.DataContext;
            if (massEditMode && Equals(button.Tag, MassEditRemoveTag)) RemoveDuringMassEdit(game);
            else Edit(game);
        }

        private void Edit(Game game) => EditProfile(game, null, false);

        private void EditProfile(Game game, LaunchProfile profile, bool focusShortcut, bool addWebsite = false, bool addInstance = false)
        {
            if (catalog.LoadError != null) { AnnounceError(catalog.LoadError); return; }
            var editor = new AppEditorPane(catalog, game, addWebsite);
            if (game != null && tiles.TryGetValue(game.Id, out var tile) && TilePart(tile, "ArtworkSurface") is ArtworkBorder artwork)
                editor.SetArtworkPreviewFrame(artwork.RenderSize, artwork.Fit);
            else editor.SetArtworkPreviewFrame(new Size(preferences.Appearance.Width, preferences.Appearance.Height), preferences.Appearance.Crop);
            editor.ValidateShortcut = ValidateGameShortcut;
            editor.ValidateShortcuts = ValidateGameShortcuts;
            editor.Closed += focusShortcut ? (Action)ShowShortcutManager : ClosePanel;
            if (game != null) editor.ResetActivity += () => ResetActivityRequested?.Invoke(game);
            editor.Completed += delegate
            {
                ClosePanel();
                if (editor.Removed)
                {
                    AfterRemoval(editor.RemovedApp);
                    if (focusShortcut) ShowShortcutManager();
                    return;
                }
                if (game == null)
                {
                    if (activeGroupId != null) preferences.Move(editor.Result.Id, activeGroupId, true, false);
                    SearchBox.Clear();
                }
                CommitPreferences();
                if (game != null && missingExecutables.ContainsKey(game.Id)) CheckLibraryHealth();
                Announce((game == null ? "Added " : "Saved changes to ") + editor.Result.Name + ".");
                GameShortcutsChanged?.Invoke();
                if (focusShortcut) ShowShortcutManager();
            };
            bool website = game?.IsWebsite ?? addWebsite;
            string title = game == null ? (website ? "Add website" : "Add app") : (website ? "Edit website" : "Edit app");
            if (addInstance) title = "Add new instance";
            else if (profile != null && !focusShortcut) title = "Edit instances";
            if (game != null && game.SteamId != 0 && !AppBuild.IsPreview)
            {
                editor.SetSteamPlaytimeLinked(preferences.SteamPlaytimeLinked(game.Id));
                editor.SteamPlaytimeLinkChanged += linked => SetGameSteamPlaytime(game, linked);
                editor.GlobalSteamPlaytimeRequested += () => ShowSettings(focusSteamPlaytime: true, back: () =>
                {
                    editor.SetSteamPlaytimeLinked(preferences.SteamPlaytimeLinked(game.Id));
                    ShowPanel(title, editor);
                });
            }
            ShowPanel(title, editor);
            if (focusShortcut) Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => editor.FocusShortcut(profile)));
            else if (addInstance) Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(editor.PrepareNewInstance));
            else if (profile != null) Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => editor.FocusInstance(profile)));
        }

        private void SearchKeys(object sender, KeyEventArgs e)
        {
            if (QuitLayer.Visibility == Visibility.Visible)
            {
                if (e.Key == Key.Escape) { DismissQuit(); e.Handled = true; }
                return;
            }
            if (panelOpen && DrawerContent.Content is AppEditorPane editor && editor.HandleShortcutKey(e)) return;
            if (panelOpen && DrawerContent.Content is SettingsPane settings && settings.HandleShortcutKey(e)) return;
            if (e.Key == Key.Escape && PanelLayer.Visibility == Visibility.Visible) ClosePanel();
            else if (e.Key == Key.Escape && IsMenuOpen) CloseMenu();
            else if (e.Key == Key.Escape && tilePlayMenuAnchor != null) CloseTilePlayMenu(restoreFocus: true);
            else if (PanelLayer.Visibility == Visibility.Visible || IsMenuOpen) return;
            else if (e.Key == Key.Escape && tileDrag != null) EndTileDrag(false);
            else if (e.Key == Key.Escape && massEditMode) SetMassEditMode(false);
            else if (e.Key == Key.F11 || (e.Key == Key.Escape && fullscreen)) ToggleFullscreen();
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            {
                SearchBox.Focus();
                SearchBox.SelectAll();
            }
            else if (e.Key == Key.Escape && SearchBox.Text.Length > 0) SearchBox.Clear();
            else if (e.Key == Key.Escape && activeGroupId != null) NavigateToLibrary();
            else if (SearchBox.IsKeyboardFocused && visible.Count > 0 && e.Key == Key.Down) visible[0].Focus();
            else if (SearchBox.IsKeyboardFocused && visible.Count > 0 && e.Key == Key.Enter)
            {
                if ((IsCinematic || IsWorkshop) && visible[0].DataContext is Game game) Launch(game, visible[0]);
                else visible[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent, visible[0]));
            }
            else return;
            e.Handled = true;
        }

        internal bool CaptureRegisteredShortcut(int modifiers, int key)
        {
            if (!IsActive || !panelOpen) return false;
            if (DrawerContent.Content is AppEditorPane editor) return editor.CaptureRegisteredShortcut(modifiers, key);
            return DrawerContent.Content is SettingsPane settings && settings.CaptureRegisteredShortcut(modifiers, key);
        }

        internal void ShowActivity(ActivityBook book)
        {
            bool layoutChanged = trackedActivity != book;
            trackedActivity = book;
            bool resort = false;
            bool playtimeChanged = false;
            foreach (Game game in Games)
            {
                book.Games.TryGetValue(game.Id, out GameActivity activity);
                long launches = activity?.Launches ?? 0;
                long ticks = activity?.PlayTicks ?? 0;
                if (game.SteamId != 0 && preferences.SteamPlaytimeLinked(game.Id) && steamPlaytimes != null &&
                    steamPlaytimes.TryGetValue(game.SteamId, out long steamTicks))
                    ticks = steamTicks;
                resort |= (preferences.Sort == 0 && game.Launches != launches) ||
                    (preferences.Sort == 1 && game.PlayTicks / TimeSpan.TicksPerMinute != ticks / TimeSpan.TicksPerMinute) ||
                    (preferences.Sort == 3 && game.LastPlayedTicks != (activity?.LastPlayed ?? 0));
                playtimeChanged |= game.PlayTicks != ticks;
                bool active = activity?.Active.Length > 0;
                layoutChanged |= game.Playing != active || game.Launches != launches;
                game.UpdateStatistics(launches, ticks, active);
                game.UpdatePlaySession(activity);
            }
            var newLaunches = book.TakeNewLaunches();
            if (catalog.LoadError == null && FreddyEasterEgg.TryArm(preferences, book, Games, newLaunches))
            {
                SaveFreddyScareState();
                activityOrderDirty = true;
            }
            if (resort && libraryVisible && !activityOrderDirty && !libraryNeedsRender && tileDrag == null &&
                !ExperimentalLayout && !massEditMode && libraryById.Count == catalog.Games.Count)
                RenderArrangement(libraryById, reuseTiles: true);
            else activityOrderDirty |= resort;
            if (activityOrderDirty && tileDrag == null) RenderLibrary();
            else
            {
                if (playtimeChanged) UpdateTotalPlaytime();
                if (libraryVisible && (layoutChanged || playtimeChanged)) RefreshLayoutDetails();
            }
            if (pending.Count == 0) return;
            foreach (var entry in pending.Where(entry => entry.Key.Launching && entry.Key.Playing).ToArray())
                FinishLaunch(entry.Key, entry.Key.Name + " is running.", keepDispatch: true);
        }

        private void UpdateTotalPlaytime()
        {
            TotalPlaytime.Text = Game.FormatPlaytime(Games.Sum(game => (decimal)game.PlayTicks));
        }

        private void CommitPreferences()
        {
            RenderLibrary();
            QueuePreferences();
            LibraryChanged?.Invoke();
        }

        private void QueuePreferences()
        {
            // A partial catalog has already had missing IDs filtered out of its in-memory order.
            if (catalog.LoadError == null && preferences.LoadError == null) preferenceWriter.Queue(preferences);
        }

        internal void FlushPreferences()
        {
            SaveFeedbackDraft();
            var settings = DrawerContent.Content as SettingsPane;
            if (settings != null) settings.CommitAppearance();
            preferenceWriter.Flush();
        }

        private void Play(object sender, RoutedEventArgs e)
        {
            if (massEditMode || !ReferenceEquals(sender, e.OriginalSource)) return;
            var tile = (Button)sender;
            Launch((Game)tile.DataContext, tile);
        }

        internal bool ShortcutNeedsLibrary(Game game, LaunchProfile profile)
        {
            if (game.IsOpening || pending.ContainsKey(game)) return false;
            return preferences.ConfirmLaunch || (profile?.Executable != null
                ? !System.IO.File.Exists(profile.Executable)
                : game.IsInstalled == false && !game.Playing);
        }

        internal void LaunchFromShortcutProfile(Game game, LaunchProfile profile)
        {
            if (QuitLayer.Visibility == Visibility.Visible || !Games.Contains(game)) return;
            if (CancelPendingLaunch(game)) return;
            if (!game.Playing && preferences.ConfirmLaunch && panelOpen)
            {
                AnnounceError("Close the current panel before launching with a shortcut.");
                return;
            }
            if (profile == null && !game.HasVanillaLaunch) profile = PreferredInstance(game);
            if (profile == null) LaunchChoice(game, null, rememberInstance: true);
            else PlayInstance(game, profile, null, rememberInstance: true);
        }

        private void Launch(Game game, Button tile = null)
        {
            if (massEditMode && tile != null && visible.Contains(tile)) return;
            if (CancelPendingLaunch(game)) return;
            if (!game.Playing && game.Settings.LaunchProfiles.Any() &&
                !preferences.RememberInstanceWithoutPrompt.Contains(game.Id))
            {
                OpenInstanceChooser(game, tile);
                return;
            }
            var instance = PreferredInstance(game);
            if (instance == null) LaunchChoice(game, null, tile, rememberInstance: true);
            else PlayInstance(game, instance, tile, rememberInstance: true);
        }

        private async void LaunchChoice(Game game, LaunchProfile profile, Button tile = null, bool rememberInstance = false)
        {
            if (CancelPendingLaunch(game)) return;
            if (game.Playing && ResumeGame != null)
            {
                try
                {
                    if (await ResumeGame(game)) Announce("Resumed " + game.Name + ".");
                    else AnnounceLaunchError("Couldn't bring " + game.Name + " to the front.");
                }
                catch (Exception error) { AnnounceLaunchError("Couldn't resume " + game.Name + ". " + error.Message); }
                return;
            }
            if (!preferences.ConfirmLaunch)
            {
                LaunchNow(game, profile, tile, rememberInstance);
                return;
            }
            if (!CanLaunchInstalledGame(game, profile)) return;

            TileLaunchCue.Play(tile, preferences.Appearance);
            var question = new TextBlock { Text = "Launch " + game.Name + (profile == null ? "" : " (" + profile.Name + ")") + "?", TextWrapping = TextWrapping.Wrap,
                FontSize = 18, Margin = new Thickness(0, 0, 0, 14) };
            var cancel = SmallButton("Cancel");
            cancel.Margin = new Thickness(0, 0, 8, 0);
            var confirm = SmallButton("Launch");
            confirm.SetResourceReference(BackgroundProperty, "AppAccent");
            confirm.SetResourceReference(ForegroundProperty, "AppAccentInk");
            confirm.SetResourceReference(BorderBrushProperty, "AppAccentText");
            var actions = new WrapPanel { Children = { cancel, confirm } };
            var content = new StackPanel { Children = { question, actions } };
            cancel.Click += delegate { ClosePanel(); };
            confirm.Click += delegate
            {
                if (!panelOpen || !ReferenceEquals(DrawerContent.Content, content)) return;
                ClosePanel();
                LaunchNow(game, profile, rememberInstance: rememberInstance);
            };
            ShowPanel("Confirm launch", content, cancel);
        }

        private void LaunchNow(Game game, LaunchProfile profile, Button tile = null, bool rememberInstance = false)
        {
            if (!CanLaunchInstalledGame(game, profile)) return;
            long previous;
            long now = clock.ElapsedMilliseconds;
            if (pending.ContainsKey(game) || (lastClick.TryGetValue(game, out previous) && now - previous < 2000))
                return;
            lastClick[game] = now;
            if (!game.IsWebsite) game.ExpectSession(profile);
            bool minecraftModpack = IsMinecraftProviderProfile(profile);
            bool modded = minecraftModpack || profile?.ThunderstoreProfileDirectory != null || profile?.ModProvider != null;
            var attempt = new PendingLaunch { Number = ++latestRequest, Profile = profile,
                ShowProgress = modded, Deadline = now + (modded ? MinecraftModpackTimeoutMilliseconds : LaunchTimeoutMilliseconds) };
            pending.Add(game, attempt);
            game.SetLaunching(true, profile);
            if (modded) moddedLaunches.Add(game);
            UpdateLaunchWatch();
            UiMotion.SettleLaunch(tile);
            TileLaunchCue.Play(tile, preferences.Appearance);
            Announce(minecraftModpack ? "Opening " + profile.Name + " via " + profile.ModProvider + "… Modpacks may take a few minutes." :
                "Opening " + game.Name + "\u2026");
            PlayUiSound(UiCue.Launch);
            CancellationToken cancellation = attempt.Cancellation.Token;
            Action<LaunchStage> report = modded ? new Action<LaunchStage>(stage => Dispatcher.BeginInvoke(
                DispatcherPriority.Normal, new Action(() =>
                {
                    if (pending.TryGetValue(game, out var current) && ReferenceEquals(current, attempt)) game.SetLaunchStage(stage);
                }))) : null;

            // A storefront may take time to start. Keep input responsive while Windows handles the request.
            var thread = new Thread(delegate()
            {
                Exception failure = null;
                try
                {
                    cancellation.ThrowIfCancellationRequested();
                    if (profile == null) launch(game);
                    else LaunchGameProfile(game, profile, cancellation, report);
                }
                catch (Exception error)
                {
                    failure = error;
                }
                Dispatcher.BeginInvoke(DispatcherPriority.Normal, new Action(delegate
                {
                    if (!pending.TryGetValue(game, out PendingLaunch current) || !ReferenceEquals(current, attempt)) return;
                    if (failure != null)
                    {
                        game.ClearExpectedSession();
                        string message = LaunchFailureMessage(game, profile, failure);
                        if (profile != null && (failure is ModdedSetupException || profile.ModProvider != null || profile.ThunderstoreProfileDirectory != null) && attempt.Number == latestRequest)
                        {
                            FinishLaunch(game, message);
                            if (!IsVisible) Show();
                            if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                            Activate();
                            ShowModdedSetupHelp(game, profile, tile, failure);
                        }
                        else FinishLaunch(game, message, error: true);
                        return;
                    }
                    attempt.RequestSent = true;
                    if (attempt.ShowProgress && game.Launching && !game.Playing)
                    {
                        game.ExpectSession(profile);
                        attempt.Deadline = clock.ElapsedMilliseconds + MinecraftModpackTimeoutMilliseconds;
                        UpdateLaunchWatch();
                    }
                    if (rememberInstance) RememberInstance(game, profile);
                    if (game.IsWebsite)
                    {
                        FinishLaunch(game, "Opened " + game.Name + ".");
                        WebsiteOpened?.Invoke(game);
                    }
                    else if (game.Playing) FinishLaunch(game, game.Name + " is running.");
                    else if (!game.Launching) FinishLaunch(game);
                    if (!attempt.ShowProgress) ApplyAfterLaunchBehavior();
                }));
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
        }

        private void ApplyAfterLaunchBehavior()
        {
            if (preferences.QuitAfterLaunch) QuitRequested?.Invoke();
            else if (preferences.MinimizeAfterLaunch)
            {
                if (QuitLayer.Visibility == Visibility.Visible) DismissQuit();
                Hide();
            }
        }

        private void CancelModdedLaunchClick(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.DataContext is Game game) CancelPendingLaunch(game);
        }

        private static string LaunchFailureMessage(Game game, LaunchProfile profile, Exception error)
        {
            if (game.IsWebsite || !Game.IsMissingLaunchTarget(error)) return "Couldn't open " + game.Name + ". " + error.Message;
            string target = profile == null ? game.Name : game.Name + " (" + profile.Name + ")";
            string path = (error as FileNotFoundException)?.FileName;
            return "Couldn't find the launch executable for " + target + ". (APPDEX-101)\n" +
                (string.IsNullOrWhiteSpace(path) ? error.Message : path);
        }

        private bool CanLaunchInstalledGame(Game game, LaunchProfile profile)
        {
            if (profile?.Executable != null || game.IsInstalled != false || game.Playing) return true;
            AnnounceError(game.Name + " isn't installed. Install it through " + game.Source + " to play.");
            return false;
        }

        private void ExpireLaunches(long now)
        {
            PollingDiagnostics.Record(PollSource.LaunchTimeout);
            var expired = pending.Where(entry => entry.Key.Launching && now >= entry.Value.Deadline).ToArray();
            if (expired.Length != 0) RefreshActivityRequested?.Invoke();
            foreach (var entry in expired.Where(entry => entry.Key.Launching))
            {
                var game = entry.Key;
                string tracking = game.Settings.TrackingExecutable;
                string message = entry.Value.Profile?.CurseForgeProfileDirectory != null
                    ? "Minecraft hasn't opened yet. In CurseForge, select Use CurseForge launcher, sign in, and check the launch progress."
                    : IsMinecraftProviderProfile(entry.Value.Profile)
                    ? "Minecraft hasn't opened a game window yet. Check " + entry.Value.Profile.ModProvider + " for launch progress or errors."
                    : tracking == null
                    ? "Couldn't detect " + game.Name + " running. Choose a tracking executable in Edit App if this keeps happening."
                    : "Couldn't detect " + game.Name + " running. Verify that " + Path.GetFileName(tracking) + " starts with the game.";
                entry.Value.Cancellation.Cancel();
                game.CancelOpening();
                lastClick.Remove(game);
                FinishLaunch(game, message, error: true);
                if (entry.Value.Profile?.CurseForgeProfileDirectory != null && entry.Value.Number == latestRequest && IsVisible && WindowState != WindowState.Minimized)
                    ShowModdedSetupHelp(game, entry.Value.Profile, null, new ModdedSetupException(message));
            }
            UpdateLaunchWatch();
        }

        private void UpdateLaunchWatch()
        {
            launchWatch.Stop();
            long next = pending.Where(entry => entry.Key.Launching).Select(entry => entry.Value.Deadline)
                .DefaultIfEmpty(long.MaxValue).Min();
            if (next == long.MaxValue) return;
            launchWatch.Interval = TimeSpan.FromMilliseconds(Math.Max(1, next - clock.ElapsedMilliseconds));
            launchWatch.Start();
        }

        private void FinishLaunch(Game game, string message = null, bool error = false, bool keepDispatch = false)
        {
            if (!pending.TryGetValue(game, out PendingLaunch attempt)) return;
            bool finishedModpack = attempt.ShowProgress && attempt.RequestSent && game.Playing && !attempt.Cancellation.IsCancellationRequested;
            if (!keepDispatch || attempt.RequestSent)
            {
                pending.Remove(game);
                attempt.Cancellation.Dispose();
            }
            game.SetLaunching(false);
            if (attempt.ShowProgress) moddedLaunches.Remove(game);
            UpdateLaunchWatch();
            if (message != null && attempt.Number == latestRequest) SetStatus(message, error);
            if (error)
            {
                if (!IsVisible || WindowState == WindowState.Minimized) HiddenLaunchError?.Invoke(message);
                ShowErrorToast(message);
            }
            else if (finishedModpack) ApplyAfterLaunchBehavior();
        }

        internal bool CancelPendingLaunch(Game game)
        {
            if (!pending.TryGetValue(game, out PendingLaunch attempt) && !game.IsOpening) return false;
            attempt?.Cancellation.Cancel();
            game.CancelOpening();
            FinishLaunch(game);
            lastClick.Remove(game);
            Announce("Cancelled launch of " + game.Name + ".");
            return true;
        }

        internal void Announce(string message)
        {
            SetStatus(message, false);
        }

        private void SetStatus(string message, bool error)
        {
            if (!Dispatcher.CheckAccess())
            {
                if (!Dispatcher.HasShutdownStarted)
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => SetStatus(message, error)));
                return;
            }
            if (libraryClosed) return;
            if (error) AppError.Write(Status, message);
            else Status.Text = message;
            var peer = UIElementAutomationPeer.FromElement(Status);
            if (peer != null) peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        internal void AnnounceError(string message)
        {
            if (!Dispatcher.CheckAccess())
            {
                if (!Dispatcher.HasShutdownStarted)
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => AnnounceError(message)));
                return;
            }
            if (libraryClosed) return;
            SetStatus(message, true);
            ShowErrorToast(message);
        }

        private void AnnounceLaunchError(string message)
        {
            if (!IsVisible || WindowState == WindowState.Minimized) HiddenLaunchError?.Invoke(message);
            AnnounceError(message);
        }

        private void PlayUiSound(UiCue cue)
        {
            if (!preferences.UiSoundsEnabled || !IsActive) return;
            var priority = cue == UiCue.Hover ? DispatcherPriority.Input : DispatcherPriority.Background;
            Dispatcher.BeginInvoke(priority, new Action(() =>
            {
                if (preferences.UiSoundsEnabled && IsActive) uiSounds.Play(cue);
            }));
        }
    }
}
