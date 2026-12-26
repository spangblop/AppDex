using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private ThunderstoreGame[] thunderstoreGames = Array.Empty<ThunderstoreGame>();
        private string thunderstoreSteamRoot;

        private void ShowModdedSetupHelp(Game game, LaunchProfile profile, Button tile, Exception error)
        {
            var face = new ArtworkBorder { Width = 246, Height = 246, CornerRadius = new CornerRadius(14),
                HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 15),
                Artwork = AppError.Artwork,
                Fit = Stretch.Uniform };
            string provider = profile.ModProvider ?? "Thunderstore";
            bool thunderstore = provider == "Thunderstore";
            var heading = PickerHeading(thunderstore && error is ThunderstoreSetupRequiredException ? "Thunderstore needs to set up the mod loader" : provider + " needs your attention");
            heading.TextAlignment = TextAlignment.Center;
            heading.Margin = new Thickness(0, 0, 0, 8);
            var explanation = ToolsNote(thunderstore && error is ThunderstoreSetupRequiredException ? "Open " + game.Name + " in Thunderstore, select " + InstanceDisplayName(profile) +
                ", and click Start modded once. Close the game, then try again here. You should only need to do this once for this mod loader." : error.Message);
            explanation.TextAlignment = TextAlignment.Center;
            explanation.FontSize = 15;
            explanation.Margin = new Thickness(10, 0, 10, 12);
            var close = ToolButton("Got it", ClosePanel);
            var retry = ToolButton("Try again", () =>
            {
                ClosePanel();
                if (!Games.Contains(game)) return;
                var instance = game.Settings.LaunchProfiles.FirstOrDefault(item => item.InstanceId == profile?.InstanceId);
                if (instance != null) PlayInstance(game, instance, tile, rememberInstance: true);
            });
            retry.SetResourceReference(BackgroundProperty, "AppAccent");
            retry.SetResourceReference(ForegroundProperty, "AppAccentInk");
            retry.SetResourceReference(BorderBrushProperty, "AppAccent");
            var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Children = { close, retry } };
            actions.Children.Insert(1, ToolButton("Open " + provider, () => OpenModManager(provider)));
            if (profile.CurseForgeProfileDirectory != null)
                actions.Children.Insert(1, ToolButton("Link shortcut", () =>
            {
                string shortcut = PickCurseForgeShortcut(profile.Name);
                if (shortcut == null || !Games.Contains(game)) return;
                try
                {
                    var draft = game.Settings.Copy();
                    var instance = draft.LaunchProfiles.First(item => item.InstanceId == profile.InstanceId);
                    instance.CurseForgeShortcut = shortcut;
                    catalog.Save(draft, null);
                    GameShortcutsChanged?.Invoke();
                    explanation.Text = "Shortcut linked. Click Try again to launch the modpack.";
                }
                catch (Exception failure) { AppError.Write(explanation, failure.Message); }
            }));
            ShowPanel("Couldn't open " + game.Name, ToolsScroll(new StackPanel {
                Margin = new Thickness(8), Children = { face, heading, explanation, actions } }), close, centered: true);
            PlayUiSound(UiCue.Notice);
        }

        private Button ProviderOption(string provider, string description, Action select)
        {
            var logo = new Image { Source = ModdedProviderArtwork.Value[provider], Width = 44, Height = 44,
                Margin = new Thickness(0, 0, 12, 0), Stretch = Stretch.Uniform };
            DockPanel.SetDock(logo, Dock.Left);
            var heading = new TextBlock { Text = provider, FontSize = 15, FontWeight = FontWeights.SemiBold };
            var details = ToolsNote(description);
            details.Margin = new Thickness(0, 3, 0, 0);
            var row = new DockPanel { Children = { logo, new StackPanel { VerticalAlignment = VerticalAlignment.Center,
                Children = { heading, details } } } };
            var button = SmallButton("");
            button.Content = row;
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Margin = new Thickness(0, 4, 0, 4);
            button.Padding = new Thickness(12);
            AutomationProperties.SetName(button, provider);
            button.Click += delegate { select(); };
            return button;
        }

        private void OpenModdedProviderPicker()
        {
            ClearModdedProviderSelection();
            var providers = new StackPanel();
            foreach (string provider in ModdedProviders)
                providers.Children.Add(ProviderOption(provider, provider == "Thunderstore" ?
                    "Import profiles from your installed games" : provider == "CurseForge" ?
                    "Import installed Minecraft modpacks" : "Import installed Minecraft instances", () => OpenModdedProvider(provider)));
            ShowPanel("Add modded instance", providers, providers.Children[0] as UIElement, centered: true);
        }

        private void OpenModdedProvider(string provider)
        {
            if (provider == "Thunderstore") OpenThunderstoreProfiles();
            else if (provider == "CurseForge") OpenCurseForgeProfiles(null);
            else if (provider == "Modrinth") OpenModrinthProfiles(null);
        }

        private void OpenThunderstoreProfiles() => ScanThunderstoreProfiles(null);

        private async void ScanThunderstoreProfiles(Game target)
        {
            string root = preferences.ThunderstoreDataFolder ?? ThunderstoreProfiles.DefaultDirectory;
            var status = ToolsNote("Looking for installed games and profiles…");
            var browse = ToolButton("Change data folder", () => ChooseThunderstoreFolder(target));
            var host = new ContentControl { Content = new StackPanel { Children = { status, browse } } };
            ShowPanel("Thunderstore profiles", host, browse, centered: true);
            try
            {
                var results = await Task.Run(() => DiscoverThunderstore(root));
                if (!panelOpen || !ReferenceEquals(DrawerContent.Content, host)) return;
                thunderstoreGames = results.Games;
                thunderstoreSteamRoot = results.SteamRoot;
                if (target == null) host.Content = ThunderstoreGamePicker();
                else
                {
                    if (!Games.Contains(target)) { ClosePanel(); return; }
                    var matches = results.Games.Where(group => ReferenceEquals(MatchThunderstoreGame(group), target)).ToArray();
                    if (matches.Length == 1) ShowThunderstoreGame(matches[0], thunderstoreSteamRoot, target);
                    else if (matches.Length > 1) host.Content = ThunderstoreGamePicker(target, matches);
                    else host.Content = new StackPanel { Children = {
                        ToolsNote("No Thunderstore profiles were found for " + target.Name + "."),
                        ToolButton("Change data folder", () => ChooseThunderstoreFolder(target)),
                        ToolButton("Add instance manually", () => EditProfile(target, null, false, addInstance: true)),
                        ToolButton("Back to instances", () => OpenInstanceChooser(target)) } };
                }
            }
            catch (Exception error)
            {
                if (panelOpen && ReferenceEquals(DrawerContent.Content, host)) AppError.Write(status, "Couldn't scan for profiles. " + error.Message);
            }
        }

        private static (ThunderstoreGame[] Games, string SteamRoot) DiscoverThunderstore(string root)
        {
            var location = SteamLocation.Read(SteamLocation.PreferencesFile);
            string client = location.FindClient();
            SteamScan installed = new SteamScan();
            try
            {
                if (client != null || location.LibraryFolder != null)
                    installed = SteamLibrary.ScanInstalled(client, location.LibraryFolder);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            var epic = AppDiscovery.ScanInstalledEpic().Apps;
            return (ThunderstoreProfiles.ScanAutomatic(root, installed.Titles, epic), client ?? location.LibraryFolder);
        }

        private FrameworkElement ThunderstoreGamePicker(Game target = null, ThunderstoreGame[] choices = null, ModImportResult bulk = null)
        {
            var availableGames = choices ?? thunderstoreGames;
            int total = availableGames.Sum(game => game.Profiles.Length);
            var logo = new Image { Source = ModdedProviderArtwork.Value["Thunderstore"], Width = 36, Height = 36,
                Margin = new Thickness(0, 0, 12, 0) };
            DockPanel.SetDock(logo, Dock.Left);
            var counts = ToolsNote(availableGames.Length + " games · " + total + (total == 1 ? " profile detected" : " profiles detected"));
            counts.Margin = new Thickness(0, 2, 0, 0);
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12), Children = { logo,
                new StackPanel { Children = { PickerHeading("Choose a game"), counts } } } };
            var grid = new UniformGrid { Columns = 3 };
            AnimateThunderstoreList(grid);
            grid.SizeChanged += delegate
            {
                int columns = grid.ActualWidth >= 650 ? 3 : grid.ActualWidth >= 420 ? 2 : 1;
                if (grid.Columns != columns) grid.Columns = columns;
            };
            var cards = new List<(Button Button, string Name)>();
            var games = availableGames.Select(item =>
            {
                var match = MatchThunderstoreGame(item);
                return (Group: item, Game: match, Found: File.Exists(item.Executable ?? match?.Settings.Executable));
            });
            foreach (var item in games.OrderByDescending(entry => entry.Found))
            {
                var group = item.Group;
                var game = item.Game;
                string name = game?.Name ?? group.Name;
                bool found = item.Found;
                var artwork = GetThunderstoreArtwork(group, game);
                var cover = ProviderArtwork(artwork, 98);
                cover.Margin = new Thickness(0, 0, 0, 8);
                var heading = PickerHeading(name);
                heading.FontSize = 16;
                heading.TextTrimming = TextTrimming.CharacterEllipsis;
                var count = ToolsNote(group.Profiles.Length + (group.Profiles.Length == 1 ? " profile" : " profiles"));
                count.Margin = new Thickness(0, 3, 0, 0);
                var install = ToolsNote(found ? "Game found" : "Game location unavailable");
                if (!found) AppError.Write(install, "Game location unavailable");
                install.Margin = new Thickness(0, 4, 0, 0);
                install.SetResourceReference(ForegroundProperty, found ? "AppAccentText" : "AppMuted");
                var card = new Button { Style = (Style)FindResource("WhatsNewCardButton"), Padding = new Thickness(8),
                    Margin = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Stretch,
                    Content = new StackPanel { Children = { cover, heading, count, install } } };
                AutomationProperties.SetName(card, name + " · " + group.Profiles.Length +
                    (group.Profiles.Length == 1 ? " profile" : " profiles"));
                card.Click += delegate { ShowThunderstoreGame(group, thunderstoreSteamRoot, target); };
                cards.Add((card, name));
                grid.Children.Add(card);
            }
            var top = new StackPanel { Children = { header } };
            if (bulk != null) top.Children.Add(ToolsNote(bulk.Message));
            AddImportDetails(top, bulk);
            if (cards.Count != 0)
                top.Children.Add(ProviderSearch("Search games", query =>
                {
                    foreach (var card in cards) card.Button.Visibility =
                        card.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ? Visibility.Visible : Visibility.Collapsed;
                }));
            var footer = new WrapPanel { Margin = new Thickness(0, 10, 0, 0), Children = {
                ToolButton(target == null ? "‹ Providers" : "‹ Instances", () =>
                { if (target == null) OpenModdedProviderPicker(); else OpenInstanceChooser(target); }),
                ToolButton("Rescan", () => ScanThunderstoreProfiles(target)),
                ToolButton("Change data folder", () => ChooseThunderstoreFolder(target)) } };
            var addAll = ToolButton("Import ready instances", () =>
            {
                var result = RunBulkImport(batch => AddReadyThunderstoreProfiles(availableGames, thunderstoreSteamRoot, target, batch));
                ShowPanel("Thunderstore profiles", ThunderstoreGamePicker(target, choices, result), centered: true);
            });
            addAll.ToolTip = "Adds only instances marked Ready to launch.";
            addAll.IsEnabled = HasReadyThunderstoreProfiles(availableGames, target);
            footer.Children.Add(addAll);
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(footer, Dock.Bottom);
            UIElement content = cards.Count == 0 ? (UIElement)ToolsNote(
                "No profiles found. Choose the data folder shown in Thunderstore's location settings.") : ToolsScroll(grid);
            return new DockPanel { Children = { top, footer, content } };
        }

        private ImageSource GetThunderstoreArtwork(ThunderstoreGame group, Game game)
        {
            if (game != null && game.Artwork != null) return game.Artwork;
            return group.Steam == null ? null : SteamLibrary.Artwork(thunderstoreSteamRoot, group.Steam.AppId);
        }

        private Border ProviderArtwork(ImageSource artwork, double height, string provider = "Thunderstore")
        {
            var cover = new ArtworkBorder { Height = height, CornerRadius = new CornerRadius(7), Artwork = artwork };
            if (artwork == null)
            {
                cover.SetResourceReference(BackgroundProperty, "AppControl");
                cover.Child = new Image { Source = ModdedProviderArtwork.Value[provider],
                    Width = 42, Height = 42, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            }
            return cover;
        }

        private static TextBlock PickerHeading(string title) => new TextBlock {
            Text = title, FontSize = 20, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };

        private FrameworkElement ProviderSearch(string hint, Action<string> changed)
        {
            var search = new TextBox { MinHeight = 30, Padding = new Thickness(0, 3, 5, 3),
                Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                VerticalContentAlignment = VerticalAlignment.Center };
            search.SetResourceReference(ForegroundProperty, "AppText");
            search.SetResourceReference(TextBox.CaretBrushProperty, "AppText");
            AutomationProperties.SetName(search, hint);
            var placeholder = new TextBlock { Text = hint, VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false };
            placeholder.SetResourceReference(ForegroundProperty, "AppMuted");
            var magnifier = new TextBlock { Text = "\uE721", FontFamily = new FontFamily("Segoe MDL2 Assets"),
                FontSize = 13, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            magnifier.SetResourceReference(ForegroundProperty, "AppMuted");
            DockPanel.SetDock(magnifier, Dock.Left);
            search.TextChanged += delegate
            {
                placeholder.Visibility = search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                changed(search.Text.Trim());
            };
            var field = new Border { Height = 34, Padding = new Thickness(9, 0, 8, 0), BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 8),
                Child = new DockPanel { Children = { magnifier, new Grid { Children = { search, placeholder } } } } };
            field.SetResourceReference(BackgroundProperty, "AppPanel");
            field.SetResourceReference(BorderBrushProperty, "AppEdge");
            field.SetResourceReference(Border.CornerRadiusProperty, "AppControlCorner");
            return field;
        }

        private void AnimateThunderstoreList(FrameworkElement list)
        {
            var translation = new TranslateTransform();
            list.RenderTransform = translation;
            RoutedEventHandler loaded = null;
            loaded = delegate
            {
                list.Loaded -= loaded;
                UiMotion.Reveal(list, translation, 9);
            };
            list.Loaded += loaded;
        }

        private void ChooseThunderstoreFolder(Game target)
        {
            using (var picker = new System.Windows.Forms.FolderBrowserDialog {
                Description = "Choose Thunderstore's DataFolder", ShowNewFolderButton = false,
                SelectedPath = preferences.ThunderstoreDataFolder ?? ThunderstoreProfiles.DefaultDirectory })
            {
                if (picker.ShowDialog() != System.Windows.Forms.DialogResult.OK) return;
                string path = picker.SelectedPath;
                string data = Path.Combine(path, "DataFolder");
                preferences.ThunderstoreDataFolder = Directory.Exists(data) ? data : path;
                QueuePreferences();
            }
            ScanThunderstoreProfiles(target);
        }

        private Game MatchThunderstoreGame(ThunderstoreGame group)
        {
            var apps = Games.Where(game => !game.IsWebsite);
            if (group.Steam != null)
            {
                var steam = apps.FirstOrDefault(game => game.SteamId == group.Steam.AppId);
                if (steam != null) return steam;
            }
            if (group.Epic != null)
            {
                var epic = apps.FirstOrDefault(game => string.Equals(game.Settings.EpicUri, group.Epic.Uri, StringComparison.OrdinalIgnoreCase));
                if (epic != null) return epic;
            }
            if (group.Executable != null)
            {
                var exact = apps.FirstOrDefault(game => string.Equals(game.Settings.Executable,
                    group.Executable, StringComparison.OrdinalIgnoreCase));
                if (exact != null) return exact;
            }
            string key = ThunderstoreProfiles.NameKey(group.Key);
            var matches = apps.Where(game => ThunderstoreProfiles.NameKey(game.Name) == key ||
                ThunderstoreProfiles.NameKey(Path.GetFileNameWithoutExtension(game.Settings.Executable)) == key).Take(2).ToArray();
            return matches.Length == 1 ? matches[0] : null;
        }

        private void ShowThunderstoreGame(ThunderstoreGame group, string steamRoot, Game target = null, ModImportResult bulk = null)
        {
            var game = target ?? MatchThunderstoreGame(group);
            string executable = group.Executable ?? game?.Settings.Executable;
            bool found = File.Exists(executable);
            string name = game?.Name ?? group.Name;
            var cover = ProviderArtwork(GetThunderstoreArtwork(group, game), 76);
            cover.Width = 126;
            cover.Margin = new Thickness(0, 0, 14, 0);
            DockPanel.SetDock(cover, Dock.Left);
            var heading = PickerHeading(name);
            var description = ToolsNote(group.Profiles.Length + (group.Profiles.Length == 1 ? " profile" : " profiles") +
                (found ? " · Game found" : " · Game location unavailable"));
            description.Margin = new Thickness(0, 3, 0, 0);
            var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12), Children = { cover,
                new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { heading, description } } } };
            var top = new StackPanel { Children = { header } };
            if (!found)
            {
                var missing = ToolsNote("");
                AppError.Write(missing, "Couldn't locate the installed game automatically.");
                top.Children.Add(missing);
                top.Children.Add(ToolButton("Choose game executable", () =>
                {
                    var picker = new OpenFileDialog { Filter = "Windows executables (*.exe)|*.exe",
                        Title = "Choose " + name + " executable", CheckFileExists = true };
                    if (picker.ShowDialog(this) != true) return;
                    group.Executable = picker.FileName;
                    ShowThunderstoreGame(group, steamRoot, target);
                }));
            }
            var rows = new StackPanel();
            AnimateThunderstoreList(rows);
            var profileButtons = new List<(Button Button, string Name)>();
            var notice = ToolsNote(bulk?.Message ?? "Add a profile, then click the game tile or its Play button to launch it.");
            notice.Margin = new Thickness(0, 4, 0, 8);
            top.Children.Add(notice);
            AddImportDetails(top, bulk);
            int loader = ThunderstoreProfiles.GameLoaderVersion(executable);
            var addedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (game != null)
                foreach (var instance in game.Settings.LaunchProfiles)
                    if (instance.ThunderstoreProfileDirectory != null) addedPaths.Add(instance.ThunderstoreProfileDirectory);
            var sortedProfiles = group.Profiles.Select(profile =>
                (Profile: profile, Ready: ThunderstoreProfiles.ReadyForLoader(profile.Directory, loader)))
                .OrderByDescending(item => item.Ready).ThenByDescending(item => item.Profile.Supported).ToArray();
            if (sortedProfiles.Any(item => item.Profile.Supported && !item.Ready))
                top.Children.Add(ToolsNote("Keep AppDex open during the setup launch to track playtime."));
            foreach (var item in sortedProfiles)
            {
                var profile = item.Profile;
                bool alreadyAdded = addedPaths.Contains(profile.Directory);
                var button = ThunderstoreProfileCard(profile, alreadyAdded, item.Ready, found, action =>
                {
                    if (!ImportThunderstoreInstance(group, profile, executable, steamRoot, target)) return;
                    notice.Text = "Added " + profile.Name + ". " + (target == null ?
                        "Click Done, then use " + name + "'s Play button to choose an instance." : "Click Done to return to your instances.");
                    action.Text = "✓ Added";
                });
                rows.Children.Add(button);
                profileButtons.Add((button, profile.Name));
            }
            if (profileButtons.Count > 3)
                top.Children.Add(ProviderSearch("Search profiles", query =>
                {
                    foreach (var item in profileButtons) item.Button.Visibility =
                        item.Name.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0 ? Visibility.Visible : Visibility.Collapsed;
                }));
            var back = ToolButton(target == null ? "‹ Back to games" : "‹ Back to instances", () =>
            {
                if (target == null) ShowPanel("Thunderstore profiles", ThunderstoreGamePicker(), centered: true);
                else OpenInstanceChooser(target);
            });
            var done = ToolButton("Done", () => { if (target == null) ClosePanel(); else OpenInstanceChooser(target); });
            done.SetResourceReference(BackgroundProperty, "AppAccent");
            done.SetResourceReference(ForegroundProperty, "AppAccentInk");
            done.SetResourceReference(BorderBrushProperty, "AppAccent");
            DockPanel.SetDock(done, Dock.Right);
            var footer = new DockPanel { Margin = new Thickness(0, 10, 0, 0), Children = { done, back } };
            var addAll = ToolButton("Import ready instances", () =>
            {
                var result = RunBulkImport(batch => AddReadyThunderstoreProfiles(new[] { group }, steamRoot, target, batch));
                ShowThunderstoreGame(group, steamRoot, target, result);
            });
            addAll.ToolTip = "Adds only instances marked Ready to launch.";
            addAll.IsEnabled = sortedProfiles.Any(item => item.Ready);
            footer.Children.Add(addAll);
            if (target != null)
                footer.Children.Add(ToolButton("Add manually", () => EditProfile(target, null, false, addInstance: true)));
            DockPanel.SetDock(top, Dock.Top);
            DockPanel.SetDock(footer, Dock.Bottom);
            ShowPanel("Thunderstore · Choose profile", new DockPanel { Children = { top, footer, ToolsScroll(rows) } }, centered: true);
        }

        private Button ThunderstoreProfileCard(ThunderstoreProfile profile, bool added, bool ready, bool hasExecutable, Action<TextBlock> select)
        {
            string state = !hasExecutable ? "Game location required" : !profile.Supported ? "Mod loader unavailable" :
                ready ? "Ready to launch" : "Start modded once in Thunderstore to prepare its loader";
            string mods = profile.ModCount.HasValue ? profile.ModCount + (profile.ModCount == 1 ? " mod · " : " mods · ") : "";
            return ModdedProfileCard("Thunderstore", profile.Name, mods + state, added, ready, profile.Supported && hasExecutable, select);
        }

        private Button ModdedProfileCard(string provider, string name, string state, bool added, bool ready, bool enabled, Action<TextBlock> select, ImageSource artwork = null)
        {
            var emblem = new Image { Source = ModdedProviderArtwork.Value[provider], Width = 30, Height = 30 };
            var icon = new Border { Width = 42, Height = 42, CornerRadius = new CornerRadius(9), Child = emblem,
                Margin = new Thickness(0, 0, 12, 0) };
            icon.SetResourceReference(BackgroundProperty, "AppControl");
            if (artwork != null)
            {
                icon.Child = null;
                var picture = new ArtworkBorder { Artwork = artwork, CornerRadius = new CornerRadius(8), Fit = Stretch.UniformToFill };
                emblem.Width = emblem.Height = 14;
                var badgeIcon = new Border { Child = emblem, Background = Brushes.Black, CornerRadius = new CornerRadius(4),
                    Padding = new Thickness(2), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
                icon.Child = new Grid { Children = { picture, badgeIcon } };
            }
            DockPanel.SetDock(icon, Dock.Left);
            var heading = PickerHeading(name);
            heading.FontSize = 16;
            var details = ToolsNote(state);
            details.Margin = new Thickness(0, 3, 0, 0);
            details.SetResourceReference(ForegroundProperty, ready ? "AppAccentText" : "AppMuted");
            var action = new TextBlock { Text = added ? "✓ Added" : enabled ? "+ Add" : "Unavailable", FontWeight = FontWeights.SemiBold };
            var badge = new Border { Padding = new Thickness(12, 6, 12, 6), CornerRadius = new CornerRadius(7),
                Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, Child = action };
            badge.SetResourceReference(BackgroundProperty, enabled && !added ? "AppAccent" : "AppControl");
            action.SetResourceReference(ForegroundProperty, enabled && !added ? "AppAccentInk" : "AppText");
            DockPanel.SetDock(badge, Dock.Right);
            var body = new DockPanel { Children = { icon, badge, new StackPanel { VerticalAlignment = VerticalAlignment.Center,
                Children = { heading, details } } } };
            var button = new Button { Content = body, Style = (Style)FindResource("WhatsNewCardButton"),
                Padding = new Thickness(9), Margin = new Thickness(0, 0, 0, 6), IsEnabled = enabled,
                Opacity = enabled ? 1 : .65, ToolTip = state };
            AutomationProperties.SetName(button, (added ? "Refresh " : "Add ") + name);
            button.Click += delegate
            {
                select(action);
                if (action.Text == "✓ Added")
                {
                    badge.SetResourceReference(BackgroundProperty, "AppControl");
                    action.SetResourceReference(ForegroundProperty, "AppAccentText");
                    AutomationProperties.SetName(button, "Refresh " + name);
                }
            };
            return button;
        }

        private bool ImportThunderstoreInstance(ThunderstoreGame group, ThunderstoreProfile profile, string executable, string steamRoot, Game target = null, ModImportResult batch = null)
        {
            try
            {
                var instance = ThunderstoreProfiles.CreateInstance(profile, executable);
                var game = target ?? MatchThunderstoreGame(group);
                if (game == null && group.Steam != null)
                    game = catalog.ImportSteamWithInstance(group.Steam, steamRoot, instance);
                else if (game == null && group.Epic != null)
                    game = catalog.ImportAppWithInstance(group.Epic, instance);
                else if (game == null)
                    game = catalog.Save(new GameSettings { Name = group.Name, Executable = executable,
                        Profiles = new List<LaunchProfile> { instance } }, null);
                else
                {
                    var draft = game.Settings.Copy();
                    if (draft.Profiles == null) draft.Profiles = new List<LaunchProfile>();
                    var saved = draft.Profiles.FirstOrDefault(item => string.Equals(item.ThunderstoreProfileDirectory,
                        profile.Directory, StringComparison.OrdinalIgnoreCase));
                    if (saved == null)
                    {
                        string name = instance.Name;
                        for (int suffix = 2; draft.Profiles.Any(item => item.Name.Equals(instance.Name, StringComparison.CurrentCultureIgnoreCase)); suffix++)
                            instance.Name = name + " (" + suffix + ")";
                        draft.Profiles.Add(instance);
                    }
                    else
                    {
                        saved.Executable = instance.Executable;
                        saved.Arguments = instance.Arguments;
                        saved.ModProvider = instance.ModProvider;
                        instance = saved;
                    }
                    game = catalog.Save(draft, null);
                }
                if (batch == null)
                {
                    CommitPreferences();
                    GameShortcutsChanged?.Invoke();
                    ShowImportedInstanceHint(game, instance.Name);
                }
                return true;
            }
            catch (Exception error)
            {
                if (batch == null) AnnounceError("Couldn't add the Thunderstore profile. " + error.Message);
                else batch.Details.Add(group.Name + " · " + profile.Name + " — " + error.Message);
                return false;
            }
        }
    }
}
