using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Diagnostics;
using Microsoft.Win32;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private const string BackupFilter = "AppDex backup (*.appdexbackup)|*.appdexbackup";
        private readonly Random dice = new Random();
        private string lastDicePick;
        private bool backupBusy;
        private Task automaticBackupTask;
        private readonly DispatcherTimer automaticBackupTimer = new DispatcherTimer(DispatcherPriority.ContextIdle) { Interval = TimeSpan.FromSeconds(20) };
        private string automaticBackupError;
        private bool healthCheckBusy;
        private readonly DispatcherTimer automaticHealthTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMinutes(2) };
        private bool massEditMode;
        private const string BulkRemoveHint = "Click × to remove an app immediately. Press Esc to finish.";
        private const string MassEditRemoveTag = "MassEditRemove";
        private Dictionary<string, string[]> missingExecutables = new Dictionary<string, string[]>();
        private string[] shortcutConflicts = Array.Empty<string>();
        public static readonly DependencyProperty HasMissingExecutableProperty = DependencyProperty.RegisterAttached(
            "HasMissingExecutable", typeof(bool), typeof(LibraryWindow), new PropertyMetadata(false));
        public static bool GetHasMissingExecutable(DependencyObject element) => (bool)element.GetValue(HasMissingExecutableProperty);
        public static void SetHasMissingExecutable(DependencyObject element, bool value) => element.SetValue(HasMissingExecutableProperty, value);
        internal bool HasBackupOperation => backupBusy;
        internal void FinishAutomaticBackup()
        {
            automaticBackupTimer.Stop();
            try { automaticBackupTask?.GetAwaiter().GetResult(); }
            catch (Exception error) { automaticBackupError = error.Message; }
        }
        private string ProfileFolder => Path.GetDirectoryName(catalog.PreferencesFile);

        internal void StartAutomaticBackups()
        {
            automaticBackupTimer.Tick += AutomaticBackupTick;
            automaticBackupTimer.Start();
            Closed += delegate { automaticBackupTimer.Stop(); };
        }

        private void AutomaticBackupTick(object sender, EventArgs e)
        {
            automaticBackupTimer.Interval = TimeSpan.FromMinutes(30);
            RunAutomaticBackup();
        }

        private async void RunAutomaticBackup()
        {
            if (backupBusy || libraryClosed || preferences.DisableAutomaticBackups || catalog.LoadError != null || preferences.LoadError != null) return;
            backupBusy = true;
            try
            {
                if (!LibraryBackup.AutomaticBackupDue(ProfileFolder, DateTime.UtcNow)) return;
                FlushPreferences();
                SaveActivityRequested?.Invoke();
                automaticBackupTask = Task.Run(() => LibraryBackup.CreateAutomaticBackup(ProfileFolder, DateTime.UtcNow));
                await automaticBackupTask;
                automaticBackupError = null;
            }
            catch (Exception error) { automaticBackupError = error.Message; }
            finally { backupBusy = false; automaticBackupTask = null; }
        }

        private string AutomaticBackupStatus()
        {
            if (automaticBackupError != null) return "Automatic backup couldn't complete. " + automaticBackupError;
            try
            {
                var last = LibraryBackup.LastAutomaticBackup(ProfileFolder);
                return last.HasValue ? "Last automatic backup " + last.Value.ToLocalTime().ToString("g") : "No automatic backup yet.";
            }
            catch (Exception error) { return "Couldn't read automatic backups. " + error.Message; }
        }

        private void OpenToolsMenu(object sender, RoutedEventArgs e)
        {
            var choices = new List<MenuChoice> {
                new MenuChoice("Backup and restore", OpenBackupPanel),
                new MenuChoice("Dice blacklist", OpenDiceBlacklist),
                new MenuChoice(massEditMode ? "Finish removing apps" : "Bulk remove…", () => SetMassEditMode(!massEditMode),
                    massEditMode, "Quickly remove apps from the library."),
                new MenuChoice("Library health check", CheckLibraryHealth, toolTip: "Checks for missing executable paths and shortcut conflicts.")
            };
            if (!LayoutHeaderNav.IsVisible && !WorkshopNavigation.IsVisible)
                choices.Insert(2, new MenuChoice("Activity", () => OpenActivity(null, null)));
            if (missingExecutables.Count != 0 && !healthCheckBusy)
                choices.Add(new MenuChoice("Review missing apps (" + missingExecutables.Count + ")", ShowMissingApps));
            if (missingExecutables.Count != 0 && !healthCheckBusy)
                choices.Add(new MenuChoice("Clear health highlights", () =>
                {
                    missingExecutables.Clear();
                    RefreshHealthMarks();
                    Announce("Library health highlights cleared.");
                }));
            if (shortcutConflicts.Length != 0) choices.Add(new MenuChoice("Review shortcut conflicts", ShowShortcutConflicts));
            ShowMenu(sender as FrameworkElement ?? ToolsButton, null, true, choices.ToArray());
        }

        private void SetMassEditMode(bool enabled)
        {
            if (massEditMode == enabled) return;
            if (enabled)
            {
                var cancel = ToolButton("Cancel", ClosePanel);
                var start = ToolButton("Start bulk removal", () => { ClosePanel(); ApplyMassEditMode(true); });
                ShowPanel("Bulk remove", new StackPanel { Children = {
                    ToolsNote("Each × immediately removes the app, its instances and custom settings from AppDex. This cannot be undone. Installed files stay on your PC."),
                    new WrapPanel { Children = { cancel, start } }
                } }, cancel, centered: true);
                return;
            }
            ApplyMassEditMode(false);
        }

        private void ApplyMassEditMode(bool enabled)
        {
            massEditMode = enabled;
            CloseTilePlayMenu();
            EndTileDrag(false);
            pressedTile = null;
            MassEditDone.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
            RenderLibrary();
            Announce(enabled ? BulkRemoveHint : "Bulk removal finished.");
        }

        private void EndMassEdit(object sender, RoutedEventArgs e) => SetMassEditMode(false);

        private void ConfigureMassEditTile(Button tile, Game game)
        {
            tile.ApplyTemplate();
            if (!(TilePart(tile, "EditButton") is Button remove)) return;
            remove.Tag = MassEditRemoveTag;
            remove.Content = new TextBlock { Text = "×", FontSize = 21, FontWeight = FontWeights.Bold,
                Foreground = Brushes.White };
            remove.Padding = new Thickness(0);
            remove.Background = new SolidColorBrush(Color.FromRgb(158, 42, 48));
            remove.BorderBrush = new SolidColorBrush(Color.FromRgb(244, 118, 118));
            remove.ToolTip = "Remove " + game.Name;
            AutomationProperties.SetName(remove, "Remove " + game.Name);
            if (TilePart(tile, "PlayButton") is Button play) play.Visibility = Visibility.Hidden;
            void Refresh()
            {
                remove.Visibility = tile.IsMouseOver || tile.IsKeyboardFocusWithin ? Visibility.Visible : Visibility.Hidden;
            }
            tile.MouseEnter += delegate { Refresh(); };
            tile.MouseLeave += delegate { Refresh(); };
            tile.IsKeyboardFocusWithinChanged += delegate { Refresh(); };
            Refresh();
        }

        private void RemoveDuringMassEdit(Game game)
        {
            if (!massEditMode || !Games.Contains(game)) return;
            try { AfterRemoval(catalog.RemoveForUndo(game)); }
            catch (Exception error) { AnnounceError("Couldn't remove the app. " + error.Message); }
        }

        private void InitializeHealthMonitoring()
        {
            automaticHealthTimer.Tick += delegate { ScanLibraryHealth(false); };
            IsVisibleChanged += delegate
            {
                if (IsVisible)
                {
                    automaticHealthTimer.Start();
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => ScanLibraryHealth(false)));
                }
                else automaticHealthTimer.Stop();
            };
            LibraryChanged += delegate
            {
                if (IsVisible && !healthCheckBusy)
                    Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => ScanLibraryHealth(false)));
            };
            Closed += delegate { automaticHealthTimer.Stop(); };
        }

        private void CheckLibraryHealth() => ScanLibraryHealth(true);

        private async void ScanLibraryHealth(bool announce)
        {
            if (healthCheckBusy || libraryClosed || (!announce && !IsVisible)) return;
            healthCheckBusy = true;
            var library = Games.Select(game => new { Game = game, Settings = game.Settings, Installed = game.IsInstalled }).ToArray();
            if (announce) Announce("Checking installed apps…");
            try
            {
                var missing = await Task.Run(() =>
                {
                    var steam = library.Any(item => item.Game.SteamId != 0) ? SteamLocation.ScanInstalled().Scan : null;
                    var installed = steam == null ? null : new HashSet<uint>(steam.Titles.Select(title => title.AppId));
                    return library.Select(item => new {
                        item.Game, item.Settings, Paths = MissingAppReasons(item.Game.IsWebsite, item.Game.SteamId,
                            item.Settings, item.Installed, installed, steam != null && steam.Unreadable == 0)
                    }).Where(item => item.Paths.Length != 0).ToArray();
                });
                if (libraryClosed) return;
                var current = new HashSet<Game>(Games);
                missingExecutables = missing.Where(item => current.Contains(item.Game) && ReferenceEquals(item.Game.Settings, item.Settings))
                    .ToDictionary(item => item.Game.Id, item => item.Paths);
                shortcutConflicts = FindShortcutConflicts();
                RefreshHealthMarks();
                if (!announce) return;
                int count = missingExecutables.Count;
                string result = count == 0 ? "Library health check found no missing apps." :
                    count == 1 ? "One app may be missing or uninstalled. Its tile is highlighted." :
                    count + " apps may be missing or uninstalled. Their tiles are highlighted.";
                if (shortcutConflicts.Length != 0) result += " Review shortcut conflicts in Tools.";
                Announce(result);
            }
            catch (Exception error) { if (!libraryClosed && announce) AnnounceError("Couldn't check the library. " + error.Message); }
            finally { healthCheckBusy = false; }
        }

        private static string[] MissingExecutablePaths(GameSettings settings) =>
            new[] { settings.Executable, settings.TrackingExecutable }.Concat(settings.LaunchProfiles.Select(profile => profile.Executable))
                .Where(path => !string.IsNullOrWhiteSpace(path) && !File.Exists(path))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

        private static string[] MissingAppReasons(bool website, uint steamId, GameSettings settings, bool? installed,
            HashSet<uint> installedSteam, bool steamScanComplete)
        {
            if (website) return Array.Empty<string>();
            var reasons = MissingExecutablePaths(settings).ToList();
            if (steamId != 0)
            {
                if (steamScanComplete && !installedSteam.Contains(steamId))
                    reasons.Add("Steam does not list this game as installed.");
                else if (!steamScanComplete && installedSteam == null && !string.IsNullOrWhiteSpace(settings.SteamInstallDirectory) &&
                    !Directory.Exists(settings.SteamInstallDirectory)) reasons.Add(settings.SteamInstallDirectory);
            }
            else if (settings.EpicUri != null && installed == false)
                reasons.Add("Epic Games does not list this game as installed.");
            return reasons.ToArray();
        }

        private void ShowMissingApps()
        {
            var rows = new StackPanel();
            foreach (var game in Games.Where(game => missingExecutables.ContainsKey(game.Id)))
            {
                var title = new TextBlock { Text = game.Name, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
                rows.Children.Add(title);
                rows.Children.Add(ToolsNote(string.Join("\n", missingExecutables[game.Id])));
                rows.Children.Add(ToolButton("Edit app", () => Edit(game)));
            }
            if (rows.Children.Count == 0) rows.Children.Add(ToolsNote("No missing apps found."));
            ShowPanel("Missing apps", new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        }

        private string[] FindShortcutConflicts()
        {
            var bindings = Games.SelectMany(game => LaunchHotkeys.Bindings(game.Settings).Select(binding =>
                (binding.Modifiers, binding.Key, Name: binding.Profile == null ? game.Name : game.Name + " (" + binding.Profile.Name + ")")));
            if (QuickLaunchKey != 0)
                bindings = bindings.Concat(new[] { (QuickLaunchModifiers, QuickLaunchKey, "Quick Launch") });
            return bindings.GroupBy(binding => (binding.Modifiers, binding.Key)).Where(group => group.Count() > 1)
                .Select(group => LaunchHotkeys.Describe(group.Key.Modifiers, group.Key.Key) + "\n" +
                    string.Join(", ", group.Select(binding => binding.Name))).ToArray();
        }

        private void ShowShortcutConflicts()
        {
            shortcutConflicts = FindShortcutConflicts();
            var rows = new StackPanel();
            if (shortcutConflicts.Length == 0) rows.Children.Add(ToolsNote("No shortcut conflicts remain."));
            foreach (string conflict in shortcutConflicts) rows.Children.Add(ToolsNote(conflict));
            rows.Children.Add(ToolButton("Open Shortcut Manager", ShowShortcutManager));
            ShowPanel("Shortcut conflicts", new ScrollViewer { Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        }

        private void RefreshHealthMarks()
        {
            foreach (var tile in visible.Concat(Pinned.Children.OfType<Button>())) ApplyHealthMark(tile);
        }

        private void ApplyHealthMark(Button tile)
        {
            var game = tile.DataContext as Game;
            var group = tile.DataContext as AppGroup;
            string[] paths = null;
            bool missing = game != null ? missingExecutables.TryGetValue(game.Id, out paths) :
                group != null && group.Apps.Any(missingExecutables.ContainsKey);
            SetHasMissingExecutable(tile, missing);
            if (game != null)
            {
                if (missing) tile.ToolTip = AppError.Message("Missing or uninstalled app\n" + string.Join("\n", paths));
                else tile.SetBinding(ToolTipProperty, new System.Windows.Data.Binding(nameof(Game.AccessibleName)));
            }
            else if (group != null) tile.ToolTip = missing ? (object)AppError.Message("An app in this group has a missing executable path.") : "Open " + group.Name;
            if (missing) AutomationProperties.SetHelpText(tile, "Missing or uninstalled app");
            else tile.ClearValue(AutomationProperties.HelpTextProperty);
        }

        private void OpenBackupPanel()
        {
            var status = ToolsNote("");
            var automatic = new CheckBox { Content = "Automatic daily backups", IsChecked = !preferences.DisableAutomaticBackups,
                Style = (Style)FindResource("SettingSwitch") };
            automatic.Checked += delegate { preferences.DisableAutomaticBackups = false; QueuePreferences(); RunAutomaticBackup(); };
            automatic.Unchecked += delegate { preferences.DisableAutomaticBackups = true; QueuePreferences(); };
            var openAutomatic = ToolButton("Open automatic backups", () =>
            {
                try
                {
                    string folder = LibraryBackup.AutomaticFolder(ProfileFolder);
                    Directory.CreateDirectory(folder);
                    using (Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })) { }
                }
                catch (Exception error) { AppError.Write(status, "Couldn't open the backup folder. " + error.Message); }
            });
            var openVersionBackups = ToolButton("Open version backups", () =>
            {
                try
                {
                    string folder = Path.Combine(ProfileFolder, "Version backups");
                    Directory.CreateDirectory(folder);
                    using (Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true })) { }
                }
                catch (Exception error) { AppError.Write(status, "Couldn't open version backups. " + error.Message); }
            });
            var export = ToolButton("Export backup");
            var restore = ToolButton("Restore backup");
            string loadError = catalog.LoadError ?? preferences.LoadError;
            if (loadError != null)
            {
                export.IsEnabled = false;
                AppError.Write(status, loadError + " Export is disabled to protect existing backups.");
            }
            export.Click += async delegate
            {
                if (backupBusy) return;
                var picker = new SaveFileDialog { Filter = BackupFilter, FileName = "AppDex backup.appdexbackup" };
                if (picker.ShowDialog(this) != true) return;
                backupBusy = true;
                export.IsEnabled = restore.IsEnabled = false;
                status.Text = "Saving backup…";
                try
                {
                    FlushPreferences();
                    SaveActivityRequested?.Invoke();
                    await Task.Run(() => LibraryBackup.Export(ProfileFolder, picker.FileName));
                    status.Text = "Backup saved.";
                    Announce(status.Text);
                }
                catch (Exception error) { AppError.Write(status, "Couldn't save the backup. " + error.Message); }
                finally { backupBusy = false; export.IsEnabled = restore.IsEnabled = true; }
            };
            restore.Click += delegate
            {
                if (backupBusy) return;
                var picker = new OpenFileDialog { Filter = BackupFilter };
                if (Directory.Exists(LibraryBackup.AutomaticFolder(ProfileFolder))) picker.InitialDirectory = LibraryBackup.AutomaticFolder(ProfileFolder);
                if (picker.ShowDialog(this) == true) ConfirmBackupRestore(picker.FileName);
            };
            ShowPanel("Backup and restore", new StackPanel { Children = {
                ToolsNote("Export your apps, artwork, settings, hotkeys, and playtime to an AppDex backup."),
                automatic, ToolsNote("Keeps the seven most recent daily backups."), ToolsNote(AutomaticBackupStatus()),
                new WrapPanel { Children = { openAutomatic, openVersionBackups } },
                new WrapPanel { Children = { export, restore } }, status
            } });
        }

        private void ConfirmBackupRestore(string file)
        {
            var status = ToolsNote("");
            var restore = ToolButton("Restore and close AppDex");
            var cancel = ToolButton("Cancel", OpenBackupPanel);
            restore.Click += async delegate
            {
                if (backupBusy) return;
                backupBusy = true;
                restore.IsEnabled = cancel.IsEnabled = false;
                status.Text = "Checking backup…";
                try
                {
                    await Task.Run(() => LibraryBackup.StageRestore(ProfileFolder, file));
                    QuitRequested?.Invoke();
                }
                catch (Exception error) { AppError.Write(status, "Couldn't restore the backup. " + error.Message); }
                finally { backupBusy = false; restore.IsEnabled = cancel.IsEnabled = true; }
            };
            ShowPanel("Restore AppDex backup", new StackPanel { Children = {
                ToolsNote("AppDex will use this backup when you reopen it. The current profile will be kept in a separate folder."),
                new WrapPanel { Children = { cancel, restore } }, status
            } }, cancel);
        }

        private async void OpenDice(object sender, RoutedEventArgs e)
        {
            var status = ToolsNote("Looking for installed games…");
            var content = new StackPanel { Children = { status } };
            ShowPanel("Pick a random game", content);
            var candidates = Games.Where(CanEnterRoll).ToArray();
            if (candidates.Length == 0) { ShowDiceResult(candidates); return; }

            try
            {
                var installed = await Task.Run(() => InstalledDiceGames(candidates));
                if (panelOpen && ReferenceEquals(DrawerContent.Content, content)) ShowDiceResult(installed);
            }
            catch (Exception error)
            {
                AppError.Write(status, "Couldn't check installed games. " + error.Message);
                content.Children.Add(ToolButton("Edit blacklist", OpenDiceBlacklist));
            }
        }

        private bool CanEnterRoll(Game game) => !game.IsWebsite && !game.Playing && !game.Launching &&
            !preferences.DiceBlacklist.Contains(game.Id);

        private static Game[] InstalledDiceGames(Game[] candidates)
        {
            var steam = candidates.Any(game => game.SteamId != 0) ? SteamLocation.ScanInstalled().Scan : null;
            var steamIds = new HashSet<uint>(steam?.Titles.Select(title => title.AppId) ?? Enumerable.Empty<uint>());
            return candidates.Where(game =>
            {
                if (game.SteamId != 0) return steamIds.Contains(game.SteamId) ||
                    (steam == null || steam.Unreadable > 0) && game.IsInstalled == true;
                if (game.Custom || game.Settings.EpicUri != null) return File.Exists(game.Settings.Executable);
                return InstallFolders.Resolve(game, game.Settings.Executable, null) != null;
            }).ToArray();
        }

        private Game RollDice(IEnumerable<Game> installed)
        {
            var choices = installed.Where(game => Games.Contains(game) && CanEnterRoll(game)).ToArray();
            if (choices.Length == 0) return null;
            if (choices.Length > 1) choices = choices.Where(game => game.Id != lastDicePick).ToArray();
            var pick = choices[dice.Next(choices.Length)];
            lastDicePick = pick.Id;
            return pick;
        }

        private void ShowDiceResult(Game[] installed)
        {
            var pick = RollDice(installed);
            var blacklist = ToolButton("Edit blacklist", OpenDiceBlacklist);
            if (pick == null)
            {
                ShowPanel("Pick a random game", new StackPanel { Children = {
                    ToolsNote("There are no eligible installed games. Check your blacklist or add a game."), blacklist
                } }, blacklist);
                return;
            }
            var play = ToolButton("Play " + pick.Name, () =>
            {
                if (!Games.Contains(pick) || !CanEnterRoll(pick)) { ShowDiceResult(installed); return; }
                if (pick.IsInstalled == false) pick.SetInstallation(true);
                ClosePanel();
                Launch(pick);
            });
            play.SetResourceReference(BackgroundProperty, "AppAccent");
            play.SetResourceReference(ForegroundProperty, "AppAccentInk");
            var cover = new Image { Source = pick.Artwork, Height = 172, Stretch = Stretch.UniformToFill };
            var options = new WrapPanel { Children = {
                play, ToolButton("Roll again", () => ShowDiceResult(installed)),
                ToolButton("Exclude this game", () => { SetDiceExcluded(pick, true); ShowDiceResult(installed); }),
                blacklist
            } };
            ShowPanel("Pick a random game", new StackPanel { Children = {
                cover,
                new TextBlock { Text = pick.Name, FontSize = 23, FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 3) },
                ToolsNote(pick.Source + " · " + pick.Statistics), options
            } }, play);
        }

        private void OpenDiceBlacklist()
        {
            var search = new TextBox { MinHeight = 32, Padding = new Thickness(7), Margin = new Thickness(0, 0, 0, 9) };
            search.SetResourceReference(BackgroundProperty, "AppControl");
            search.SetResourceReference(ForegroundProperty, "AppText");
            System.Windows.Automation.AutomationProperties.SetName(search, "Search apps");
            var list = new StackPanel();
            void Refresh()
            {
                list.Children.Clear();
                string[] terms = GameSearch.Tokens(search.Text);
                foreach (var game in Games.Where(game => !game.IsWebsite && game.Matches(terms))
                    .OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    var check = new CheckBox { Content = game.Name + " · " + game.Source,
                        IsChecked = preferences.DiceBlacklist.Contains(game.Id), Margin = new Thickness(0, 0, 0, 9) };
                    check.SetResourceReference(ForegroundProperty, "AppText");
                    check.Checked += delegate { SetDiceExcluded(game, true); };
                    check.Unchecked += delegate { SetDiceExcluded(game, false); };
                    list.Children.Add(check);
                }
                if (list.Children.Count == 0) list.Children.Add(ToolsNote("No matching apps."));
            }
            Refresh();
            search.TextChanged += delegate { Refresh(); };
            var heading = new StackPanel { Children = { ToolsNote("Checked apps are excluded from random picks."), search } };
            DockPanel.SetDock(heading, Dock.Top);
            ShowPanel("Dice blacklist", new DockPanel { Children = { heading, ToolsScroll(list) } }, search);
        }

        private void SetDiceExcluded(Game game, bool excluded)
        {
            if (excluded)
            {
                if (preferences.DiceBlacklist.Contains(game.Id)) return;
                preferences.DiceBlacklist.Add(game.Id);
            }
            else if (!preferences.DiceBlacklist.Remove(game.Id)) return;
            QueuePreferences();
            Announce(game.Name + (excluded ? " excluded from dice rolls." : " included in dice rolls."));
        }

        private Button ToolButton(string text, Action action = null)
        {
            var button = SmallButton(text);
            button.HorizontalAlignment = HorizontalAlignment.Left;
            button.Margin = new Thickness(0, 4, 7, 4);
            button.Padding = new Thickness(10, 6, 10, 6);
            if (action != null) button.Click += delegate { action(); };
            return button;
        }

        private static TextBlock ToolsNote(string message)
        {
            var note = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 8) };
            note.SetResourceReference(ForegroundProperty, "AppMuted");
            return note;
        }

        private static ScrollViewer ToolsScroll(UIElement content) => new ScrollViewer {
            Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
    }
}
