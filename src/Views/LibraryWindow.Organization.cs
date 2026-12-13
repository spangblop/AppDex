using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private static readonly string[] Sources = { null, "Steam", "Windows", "Epic Games", "Web" };
        private readonly List<string> visibleIds = new List<string>();
        private readonly Dictionary<string, Button> tiles = new Dictionary<string, Button>();
        private readonly DispatcherTimer trayArtworkCleanup = new DispatcherTimer(DispatcherPriority.ContextIdle)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        private readonly DispatcherTimer idleArtworkTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(1100)
        };
        private readonly DispatcherTimer artworkGapTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(135)
        };
        private bool libraryVisible;
        private bool keepLibraryWarm, libraryNeedsRender = true, warmingArtwork, libraryClosed;
        private DispatcherOperation pendingLibraryPreload;
        private readonly Queue<Game> artworkQueue = new Queue<Game>();
        private readonly HashSet<Game> queuedArtwork = new HashSet<Game>();
        private double hiddenLibraryOffset, hiddenPinnedOffset;
        private string activeGroupId;
        private string libraryQuery = "";
        private double libraryOffset;
        private bool switchingScope;
        private Point? lastGameHoverPosition;
        private Button artworkHoverTile;
        private Game idleArtworkGame;
        private ImageSource customCornerArtwork;
        private bool pinnedRailCompact, expandPinsInNarrowWindow;

        private AppGroup ActiveGroup { get { return preferences.Groups.FirstOrDefault(g => g.Id == activeGroupId); } }

        private void RenderLibrary()
        {
            if (tileDrag != null) EndTileDrag(false);
            activityOrderDirty = false;
            var all = Games.ToDictionary(g => g.Id);
            preferences.Sync(all.Keys);
            foreach (var game in all.Values)
                game.SetPreferredInstance(preferences.SelectedInstances.TryGetValue(game.Id, out string id) ? id : null);
            libraryNeedsRender = true;
            if (keepLibraryWarm)
            {
                QueueArtwork(all);
                if (!libraryVisible && pendingLibraryPreload == null)
                {
                    pendingLibraryPreload = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                    {
                        pendingLibraryPreload = null;
                        if (libraryClosed || libraryVisible || !libraryNeedsRender) return;
                        RenderLibraryContents(Games.ToDictionary(game => game.Id));
                        if (!IsLoaded)
                        {
                            new WindowInteropHelper(this).EnsureHandle();
                            var size = new Size(Width, Height);
                            Page.Measure(size);
                            Page.Arrange(new Rect(size));
                        }
                    }));
                }
            }
            if (libraryVisible) RenderLibraryContents(all);
        }

        internal void EnableLibraryPreload()
        {
            keepLibraryWarm = true;
            RenderLibrary();
        }

        private void QueueArtwork(Dictionary<string, Game> all)
        {
            var pending = new HashSet<Game>(all.Values.Where(game => !game.HasArtwork && !queuedArtwork.Contains(game)));
            if (pending.Count == 0) return;
            var launchLook = preferences.QuickLaunchLook;
            var quickGames = launchLook.VisibleGames(all.Values).Where(pending.Contains);
            quickGames = launchLook.UsesManualOrder ? launchLook.OrderTiles(quickGames) :
                quickGames.OrderByDescending(game => game.Playing).ThenByDescending(game => game.Launches)
                    .ThenBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase);
            var firstGames = preferences.Pins.Select(id => all[id]).Concat(quickGames);
            foreach (var game in firstGames.Concat(all.Values).Where(pending.Remove))
            {
                game.UseArtworkPreload();
                queuedArtwork.Add(game);
                artworkQueue.Enqueue(game);
            }
            if (warmingArtwork || artworkQueue.Count == 0) return;
            warmingArtwork = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(WarmArtwork));
        }

        private async void WarmArtwork()
        {
            while (!libraryClosed && artworkQueue.Count > 0)
            {
                var game = artworkQueue.Dequeue();
                if (!Games.Contains(game)) { queuedArtwork.Remove(game); continue; }
                await game.LoadArtworkInBackground();
                queuedArtwork.Remove(game);
                if (libraryClosed) break;
                if (!game.HasArtwork && queuedArtwork.Add(game)) artworkQueue.Enqueue(game);
                if (CanShowAutomaticArtwork && ReferenceEquals(artworkHoverTile?.DataContext, game))
                {
                    var look = preferences.Appearance;
                    HoverBackdrop.ShowArtwork(game.Artwork, look.Motion, look.ArtworkOpacity);
                }
                else if (ReferenceEquals(idleArtworkGame, game) && !idleArtworkTimer.IsEnabled && CanShowIdleArtwork)
                    ShowIdleArtwork(null, EventArgs.Empty);
            }
            warmingArtwork = false;
        }

        private void RenderLibraryContents(Dictionary<string, Game> all)
        {
            libraryNeedsRender = false;
            if (activeGroupId != null && ActiveGroup == null) RestoreLibraryScope();
            RenderPins(all);
            RenderArrangement(all);
            UpdateTotalPlaytime();
        }

        private void SetLibraryVisible(bool shown)
        {
            if (libraryVisible == shown) return;
            libraryVisible = shown;
            if (shown)
            {
                trayArtworkCleanup.Stop();
                if (libraryWasHidden && UpdateTrayCoordinator == null)
                {
                    using (var process = System.Diagnostics.Process.GetCurrentProcess())
                        LastTrayWorkingSet = process.WorkingSet64;
                }
                AppAppearance.SetWallpaper(preferences.Appearance, true);
                if (customCornerArtwork == null) LoadCustomCornerArtwork();
                else HoverBackdrop.ShowArtwork(customCornerArtwork, 0, 1);
                if (libraryNeedsRender) RenderLibrary();
                else RefreshIdleArtwork();
                LibraryScroll.ScrollToVerticalOffset(hiddenLibraryOffset);
                PinnedScroll.ScrollToVerticalOffset(hiddenPinnedOffset);
                QueueWhatsNew();
                return;
            }

            libraryWasHidden = true;
            hiddenLibraryOffset = LibraryScroll.VerticalOffset;
            hiddenPinnedOffset = PinnedScroll.VerticalOffset;
            EndTileDrag(false);
            ClearArtworkHover();
            CloseTilePlayMenu();
            CloseMenu();
            HighlightAppearance(AppearanceTarget.None);
            panelFocus = null;
            if (keepLibraryWarm) return;

            customCornerArtwork = null;
            libraryNeedsRender = true;
            ClearTiles();
            Pinned.Children.Clear();
            foreach (Game game in Games) game.ReleaseArtwork();
            AppAppearance.SetWallpaper(preferences.Appearance, false);
            trayArtworkCleanup.Start();
        }

        private void ClearTiles()
        {
            Covers.Children.Clear();
            tiles.Clear();
            visible.Clear();
            visibleIds.Clear();
            easterEggTile = null;
        }

        private void RenderArrangement(Dictionary<string, Game> all)
        {
            string[] terms = GameSearch.Tokens(SearchBox.Text);
            string source = Sources[Math.Max(0, SourcePicker.SelectedIndex)];
            var group = ActiveGroup;
            var scope = group == null ? all.Values : group.Apps.Select(id => all[id]);
            var matching = new HashSet<string>(scope.Where(game => (source == null || game.Source == source) && game.Matches(terms))
                .Select(game => game.Id));
            ClearTiles();
            int shown = matching.Count;
            if (group != null)
            {
                foreach (string id in group.Apps.Where(matching.Contains)) AddTile(all[id]);
            }
            else if (preferences.Sort == 2)
            {
                shown = 0;
                var groups = preferences.Groups.ToDictionary(item => item.Id);
                foreach (string id in preferences.Order)
                {
                    AppGroup folder;
                    if (groups.TryGetValue(id, out folder))
                    {
                        bool titleMatch = terms.Length > 0 && terms.All(term =>
                            folder.Name.IndexOf(term, StringComparison.CurrentCultureIgnoreCase) >= 0);
                        int matches = folder.Apps.Count(app => matching.Contains(app) || titleMatch &&
                            (source == null || all[app].Source == source));
                        if (matches == 0) continue;
                        AddGroupTile(folder, all);
                        shown += matches;
                    }
                    else if (matching.Contains(id))
                    {
                        AddTile(all[id]);
                        shown++;
                    }
                }
            }
            else
            {
                var ordered = preferences.Sort == 1 ? Games.OrderByDescending(game => game.PlayTicks).ThenByDescending(game => game.Launches)
                    : Games.OrderByDescending(game => game.Launches).ThenByDescending(game => game.PlayTicks);
                foreach (var game in ordered.Where(game => matching.Contains(game.Id))) AddTile(game);
            }
            bool hasEasterEgg = preferences.EasterEgg == EasterEggState.Armed || fadingEasterEggTile != null;
            bool showEasterEgg = hasEasterEgg && group == null && source == null && terms.Length == 0;
            if (showEasterEgg)
            {
                AddEasterEggTile();
                shown++;
            }
            bool showSyncIntro = all.Count == 0 && !hasEasterEgg && catalog.LoadError == null && !AppBuild.IsPreview;
            EmptyLibraryIntro.Visibility = showSyncIntro ? Visibility.Visible : Visibility.Collapsed;
            LibraryScroll.Visibility = showSyncIntro ? Visibility.Collapsed : Visibility.Visible;
            if (showSyncIntro) RefreshEmptyLibrarySync();
            if (shown == 0 && !showSyncIntro) Covers.Children.Add(new TextBlock {
                Text = all.Count == 0 && !hasEasterEgg ? "Add an app or import a library to get started." : "No matching apps",
                FontSize = 19, Margin = new Thickness(4, 19, 0, 0), TextWrapping = TextWrapping.Wrap });
            int count = group == null ? all.Count + (hasEasterEgg ? 1 : 0) : group.Apps.Count;
            CountText.Text = shown == count ? AppCount(count) : shown + " of " + AppCount(count);
            ViewTitle.Text = group == null ? "Library" : group.Name;
            BackToLibrary.Visibility = group == null ? Visibility.Collapsed : Visibility.Visible;
            Status.Text = catalog.LoadError ?? (showSyncIntro ? "" : preferences.Sort == 2
                ? group == null ? "Drop in the center to group apps. Drop at an edge to reorder."
                    : "Drag to reorder apps in this group."
                : "Right-click an app to open its options.");
            SearchHint.Text = group == null ? "Search apps" : "Search this group";
            SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            ResizeLibrary();
            RefreshIdleArtwork();
        }

        private static string AppCount(int count) { return count + (count == 1 ? " app" : " apps"); }

        private void GoHome(object sender, RoutedEventArgs e)
        {
            if (AppBuild.IsPreview && ReferenceEquals(sender, LibraryHome)) ShowPreviewNotice(LibraryHome);
            else NavigateToLibrary();
        }

        private void ShowGroup(AppGroup group)
        {
            if (activeGroupId == null)
            {
                libraryQuery = SearchBox.Text;
                libraryOffset = LibraryScroll.VerticalOffset;
            }
            activeGroupId = group.Id;
            SetLibraryControls("", 0);
            LibraryScroll.ScrollToTop();
            RenderLibrary();
            AnimateView(12);
            BackToLibrary.Focus();
        }

        private void RestoreLibraryScope()
        {
            activeGroupId = null;
            SetLibraryControls(libraryQuery, preferences.Source);
        }

        private void NavigateToLibrary()
        {
            if (activeGroupId == null) return;
            RestoreLibraryScope();
            RenderLibrary();
            LibraryScroll.ScrollToVerticalOffset(libraryOffset);
            AnimateView(-12);
            LibraryHome.Focus();
        }

        private void SetLibraryControls(string query, int source)
        {
            switchingScope = true;
            SearchBox.Text = query;
            SourcePicker.SelectedIndex = source;
            switchingScope = false;
        }

        private void AnimateView(double offset)
        {
            var transform = new TranslateTransform();
            Covers.RenderTransform = transform;
            AnimateOffset(transform, TranslateTransform.YProperty, offset, 0, 220);
            Covers.BeginAnimation(OpacityProperty, Motion(.55, 1, 190));
        }

        private void RenderPins(Dictionary<string, Game> all)
        {
            Pinned.Children.Clear();
            foreach (string id in preferences.Pins)
            {
                Game app = all[id];
                var button = SmallButton(app.Name);
                button.DataContext = app;
                button.Margin = new Thickness(0, 0, 0, 7);
                button.Padding = new Thickness(0);
                button.SetResourceReference(HeightProperty, "AppPinnedTileHeight");
                button.RenderTransform = new TranslateTransform();
                button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.VerticalContentAlignment = VerticalAlignment.Stretch;
                var artwork = new ArtworkBorder { Fit = preferences.Appearance.Crop, ArtworkOpacity = preferences.Appearance.PinArtwork };
                artwork.SetBinding(ArtworkBorder.ArtworkProperty, new System.Windows.Data.Binding(nameof(Game.Artwork)) { Source = app });
                artwork.SetBinding(ArtworkBorder.PlacementProperty, new System.Windows.Data.Binding(nameof(Game.ArtworkPlacement)) { Source = app });
                var shade = new Border { Background = new LinearGradientBrush(
                    Color.FromArgb(238, 13, 17, 24), Color.FromArgb(40, 13, 17, 24), 344) };
                var label = new TextBlock { Text = app.Name, FontSize = 13, FontWeight = FontWeights.SemiBold,
                    Foreground = Brushes.White, TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 6, 0) };
                label.SetResourceReference(TextBlock.FontSizeProperty, "AppBodySize");
                label.SetResourceReference(VisibilityProperty, "AppPinnedLabelVisibility");
                var spinner = new LaunchSpinner {
                    Style = (Style)FindResource("TileLaunchSpinner"), Margin = new Thickness(0, 0, 5, 0)
                };
                var caption = new DockPanel { Children = { spinner, label } };
                DockPanel.SetDock(spinner, Dock.Right);
                shade.SetResourceReference(VisibilityProperty, "AppPinnedLabelVisibility");
                var tint = new Border();
                tint.SetResourceReference(StyleProperty, "MissingExecutableTint");
                var face = new Grid { ClipToBounds = true, Children = { artwork, shade, caption, tint } };
                button.Content = new Grid { Children = { face, new TileLaunchCue() } };
                button.Click += delegate { Launch(app, button); };
                RegisterDragTarget(button, app.Id);
                AttachGameHover(button, app);
                AttachOptions(button, () => AppOptions(app));
                var launchDescription = new System.Windows.Data.Binding("AccessibleName");
                button.SetBinding(ToolTipProperty, launchDescription);
                button.SetBinding(AutomationProperties.NameProperty, launchDescription);
                ApplyHealthMark(button);
                Pinned.Children.Add(button);
            }
            if (preferences.Pins.Count == 0)
            {
                var hint = new TextBlock { Text = "Drag an app here or right-click it to pin it.", FontSize = 12, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(6, 1, 0, 0) };
                hint.SetResourceReference(ForegroundProperty, "AppMuted");
                hint.SetResourceReference(VisibilityProperty, "AppPinnedLabelVisibility");
                Pinned.Children.Add(hint);
            }
        }

        private Button SmallButton(string text)
        {
            return new Button { Content = text, Style = (Style)FindResource("ActionButton"), Padding = new Thickness(8, 5, 8, 5) };
        }

        private void AddTile(Game app)
        {
            var appearance = preferences.Appearance;
            var button = new Button { DataContext = app,
                Style = (Style)FindResource(AppAppearance.Card(appearance.Layout)), Tag = AppAppearance.LayoutTag(appearance.Layout) };
            button.SetBinding(ToolTipProperty, new System.Windows.Data.Binding("AccessibleName"));
            button.Click += Play;
            TileHover.Attach(button, appearance);
            AttachGameHover(button, app);
            AttachOptions(button, () => AppOptions(app));
            RegisterTile(app.Id, button);
        }

        private void AttachGameHover(Button tile, Game game)
        {
            bool entered = false;
            tile.MouseLeave += delegate
            {
                entered = false;
                if (ReferenceEquals(artworkHoverTile, tile)) artworkGapTimer.Start();
            };
            tile.Unloaded += delegate
            {
                if (ReferenceEquals(artworkHoverTile, tile)) EndArtworkHover();
            };
            MouseEventHandler hover = delegate(object sender, MouseEventArgs e)
            {
                if (!tile.IsEnabled || !libraryVisible || tileDrag != null || IsMenuOpen ||
                    e.LeftButton == MouseButtonState.Pressed) return;
                if (!new Rect(tile.RenderSize).Contains(e.GetPosition(tile))) return;
                ShowArtworkHover(tile, game);

                Point position = e.GetPosition(Page);
                if (lastGameHoverPosition == position) return;
                lastGameHoverPosition = position;

                if (entered) return;
                entered = true;
                PlayUiSound(UiCue.Hover);
            };
            tile.MouseEnter += hover;
            tile.MouseMove += hover;
        }

        private void ShowArtworkHover(Button tile, Game game)
        {
            if (!CanShowAutomaticArtwork) return;
            artworkGapTimer.Stop();
            if (ReferenceEquals(artworkHoverTile, tile)) return;
            CancelIdleArtwork();
            artworkHoverTile = tile;
            var look = preferences.Appearance;
            HoverBackdrop.ShowArtwork(game.Artwork, look.Motion, look.ArtworkOpacity);
        }

        private void EndArtworkHover()
        {
            artworkGapTimer.Stop();
            artworkHoverTile = null;
            CancelIdleArtwork();
            if (customCornerArtwork == null) HoverBackdrop.ShowArtwork(null, preferences.Appearance.Motion, 0);
            RefreshIdleArtwork();
        }

        private void ClearArtworkHover()
        {
            artworkGapTimer.Stop();
            artworkHoverTile = null;
            CancelIdleArtwork();
            HoverBackdrop.ClearArtwork();
        }

        private bool CanShowAutomaticArtwork => libraryVisible && !preferences.DisableHoverArtwork &&
            customCornerArtwork == null && preferences.Appearance.ArtworkOpacity > 0;

        private bool CanShowIdleArtwork => CanShowAutomaticArtwork && artworkHoverTile == null && tileDrag == null &&
            Shell.IsEnabled && !IsMenuOpen && tilePlayMenuAnchor == null;

        private void RefreshIdleArtwork()
        {
            if (!CanShowIdleArtwork) return;
            var firstGame = visible.Select(tile => tile.DataContext).OfType<Game>().FirstOrDefault();
            if (ReferenceEquals(firstGame, idleArtworkGame)) return;
            idleArtworkTimer.Stop();
            idleArtworkGame = firstGame;
            if (firstGame == null) HoverBackdrop.ShowArtwork(null, preferences.Appearance.Motion, 0);
            else idleArtworkTimer.Start();
        }

        private void CancelIdleArtwork()
        {
            idleArtworkTimer.Stop();
            idleArtworkGame = null;
        }

        private void ShowIdleArtwork(object sender, EventArgs e)
        {
            idleArtworkTimer.Stop();
            if (!CanShowIdleArtwork || idleArtworkGame == null)
            {
                idleArtworkGame = null;
                return;
            }
            var look = preferences.Appearance;
            HoverBackdrop.ShowArtwork(idleArtworkGame.Artwork, look.Motion, look.ArtworkOpacity, idle: true);
        }

        private void AddGroupTile(AppGroup group, Dictionary<string, Game> all)
        {
            var button = new Button { DataContext = group, Style = (Style)FindResource("GroupCoverButton"),
                Tag = AppAppearance.LayoutTag(preferences.Appearance.Layout) };
            var gallery = new UniformGrid { Rows = 1, Columns = Math.Min(3, group.Apps.Count), ClipToBounds = true };
            foreach (string id in group.Apps.Take(3))
            {
                var picture = new ArtworkBorder { Fit = preferences.Appearance.Crop, ArtworkOpacity = preferences.Appearance.ArtworkOpacity,
                    Margin = new Thickness(0, 0, 1, 0) };
                picture.SetBinding(ArtworkBorder.ArtworkProperty, new System.Windows.Data.Binding(nameof(Game.Artwork)) { Source = all[id] });
                picture.SetBinding(ArtworkBorder.PlacementProperty, new System.Windows.Data.Binding(nameof(Game.ArtworkPlacement)) { Source = all[id] });
                gallery.Children.Add(picture);
            }
            button.Content = gallery;
            AutomationProperties.SetName(button, "Open group " + group.Name + ", " + AppCount(group.Apps.Count));
            button.ToolTip = "Open " + group.Name;
            button.Click += delegate(object sender, RoutedEventArgs e)
            {
                if (ReferenceEquals(sender, e.OriginalSource)) ShowGroup(group);
            };
            TileHover.Attach(button, preferences.Appearance);
            AttachOptions(button, () => GroupOptions(group));
            RegisterTile(group.Id, button);
        }

        private void RegisterTile(string id, Button tile)
        {
            tile.Margin = new Thickness(0, 0, preferences.Appearance.Gap, preferences.Appearance.Gap);
            tile.RenderTransform = new TranslateTransform();
            tiles.Add(id, tile);
            visible.Add(tile);
            visibleIds.Add(id);
            Covers.Children.Add(tile);
            ApplyHealthMark(tile);
            RegisterDragTarget(tile, id);
        }

        private MenuChoice[] AppOptions(Game app)
        {
            var items = new List<MenuChoice> {
                new MenuChoice(app.Playing ? "Resume app" : "Open app", () => Launch(app)),
                new MenuChoice("Edit app…", () => Edit(app)),
                new MenuChoice("Play history…", () => OpenGamePlayHistory(app)),
                new MenuChoice(preferences.Pins.Contains(app.Id) ? "Unpin app" : "Pin app", () =>
                {
                    if (!preferences.Pins.Remove(app.Id)) preferences.Pins.Add(app.Id);
                    CommitPreferences();
                })
            };
            items.InsertRange(1, app.Settings.LaunchProfiles.Select(profile =>
                new MenuChoice("Play " + profile.Name, () => PlayInstance(app, profile, null, rememberInstance: true))));
            if (preferences.Sort == 2 && preferences.GroupOf(app.Id) != null)
                items.Add(new MenuChoice("Move to library", () => { preferences.Ungroup(app.Id); CommitPreferences(); }));
            if (!app.IsWebsite) items.Add(new MenuChoice(preferences.DiceBlacklist.Contains(app.Id) ? "Include in dice rolls" : "Exclude from dice rolls",
                () => SetDiceExcluded(app, !preferences.DiceBlacklist.Contains(app.Id))));
            items.Add(new MenuChoice("Remove from AppDex…", () => RequestRemoval(app)));
            return items.ToArray();
        }

        private MenuChoice[] GroupOptions(AppGroup group)
        {
            return new[] {
                new MenuChoice("Open group", () => ShowGroup(group)),
                new MenuChoice("Rename group…", () => RenameGroup(group)),
                new MenuChoice("Dissolve group", () => { preferences.Dissolve(group); CommitPreferences(); })
            };
        }

        private void GroupMore(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            var button = (Button)sender;
            ShowMenu(button, null, GroupOptions((AppGroup)button.DataContext));
        }

        private void RenameGroup(AppGroup group)
        {
            var name = new TextBox { Text = group.Name, Margin = new Thickness(0, 6, 0, 12), Padding = new Thickness(8) };
            var save = SmallButton("Save name");
            save.IsDefault = true;
            var layout = new StackPanel { Children = { new TextBlock { Text = "Group name" }, name, save } };
            save.Click += delegate
            {
                if (string.IsNullOrWhiteSpace(name.Text)) return;
                group.Name = name.Text.Trim();
                ClosePanel();
                CommitPreferences();
            };
            ShowPanel("Rename group", layout);
            name.Focus();
            name.SelectAll();
        }

        private void RequestRemoval(Game app)
        {
            var question = new TextBlock { Text = RemovalQuestion(app), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
            var keep = SmallButton("Keep app");
            var remove = SmallButton("Remove app");
            remove.SetResourceReference(ForegroundProperty, "AppDanger");
            keep.Margin = new Thickness(0, 0, 8, 0);
            var actions = new WrapPanel { Children = { keep, remove } };
            var layout = new StackPanel { Children = { question, actions } };
            keep.Click += delegate { ClosePanel(); };
            remove.Click += delegate
            {
                try { catalog.Remove(app); ClosePanel(); AfterRemoval(app); }
                catch (Exception error) { question.Text = "Couldn't remove the app. " + error.Message; }
            };
            ShowPanel("Remove app", layout);
            keep.Focus();
        }

        internal static string RemovalQuestion(Game app) { return "Remove " + app.Name + " from the AppDex library?"; }

        private void AfterRemoval(Game app)
        {
            FinishLaunch(app);
            lastClick.Remove(app);
            CommitPreferences();
            Announce("Removed " + app.Name + " from the library.");
            GameShortcutsChanged?.Invoke();
        }

        private void ResizeLibrary()
        {
            double available = Page.ActualWidth;
            if (available > 0)
            {
                var options = preferences.Appearance;
                bool right = options.Sidebar == 1;
                if (!NarrowPinnedRail) expandPinsInNarrowWindow = false;
                bool compact = preferences.PinnedSidebarCollapsed || (NarrowPinnedRail && !expandPinsInNarrowWindow);
                UpdatePinnedRail(compact, right, options);
                double rail = options.Sidebar == 2 ? 0 : compact ? 60 : Math.Min(options.SidebarWidth, Math.Max(86, available * .32));
                SidebarColumn.Width = right ? new GridLength(1, GridUnitType.Star) : new GridLength(rail);
                LibraryColumn.Width = right ? new GridLength(rail) : new GridLength(1, GridUnitType.Star);
                Grid.SetColumn(PinnedRail, right ? 1 : 0);
                Grid.SetColumn(LibraryArea, right ? 0 : 1);
                PinnedRail.Visibility = rail == 0 ? Visibility.Collapsed : Visibility.Visible;
                PinnedRail.Margin = right ? new Thickness(0, 9, 10, 9) : new Thickness(10, 9, 0, 9);
                double workspace = Math.Max(75, available - rail - 32);
                SearchField.Width = Math.Min(options.SearchWidth, workspace);
                SortPicker.MinWidth = Math.Min(141, workspace);
                AppTitle.FontSize = available >= 320 ? options.HeadingSize - 2 : Math.Min(19, options.HeadingSize - 2);
                AppMark.Visibility = available >= 265 ? Visibility.Visible : Visibility.Collapsed;
                TotalPlaytimeLabel.Text = available >= 295 ? "Total playtime" : "Playtime";
                CountText.Visibility = workspace >= 255 ? Visibility.Visible : Visibility.Collapsed;
                ResizeDrawer(available);
            }
            ResizeTiles();
        }

        private bool NarrowPinnedRail => ClientArea.ActualWidth > 0 && ClientArea.ActualWidth < 840;
        private double PinnedTileHeight => pinnedRailCompact ? 37 : preferences.Appearance.PinHeight;

        private void TogglePinnedRail(object sender, RoutedEventArgs e)
        {
            preferences.PinnedSidebarCollapsed = !pinnedRailCompact;
            expandPinsInNarrowWindow = pinnedRailCompact && NarrowPinnedRail;
            QueuePreferences();
            ResizeLibrary();
        }

        private void UpdatePinnedRail(bool compact, bool right, AppearanceOptions options)
        {
            if (pinnedRailCompact != compact) EndTileDrag(false);
            pinnedRailCompact = compact;
            var labels = compact ? Visibility.Collapsed : Visibility.Visible;
            if (!Equals(Resources["AppPinnedLabelVisibility"], labels)) Resources["AppPinnedLabelVisibility"] = labels;
            double pinHeight = PinnedTileHeight;
            if (!Equals(Resources["AppPinnedTileHeight"], pinHeight)) Resources["AppPinnedTileHeight"] = pinHeight;
            PinnedHeading.Visibility = LibraryHomeLabel.Visibility = labels;
            LibraryHomeIcon.Margin = new Thickness(0, 0, compact ? 0 : 8, 0);
            LibraryHome.HorizontalContentAlignment = compact ? HorizontalAlignment.Center : HorizontalAlignment.Left;
            LibraryHome.Padding = compact ? new Thickness(3, 6, 3, 6) : new Thickness(7, 6, 4, 6);
            PinnedRail.Padding = compact ? new Thickness(5, 9, 5, 10) : new Thickness(10, 13, 10, 10);
            DockPanel.SetDock(PinRailToggle, compact ? Dock.Top : Dock.Right);
            PinRailToggle.Width = compact ? double.NaN : 26;
            PinRailToggle.Margin = compact ? new Thickness(0, 0, 0, 5) : new Thickness(4, 0, 0, 0);
            PinRailToggle.Content = compact == right ? "‹" : "›";
            string hint = compact ? "Expand pinned sidebar" : "Collapse pinned sidebar";
            PinRailToggle.ToolTip = hint;
            AutomationProperties.SetName(PinRailToggle, hint);
        }

        private void ResizeTiles()
        {
            double viewport = LibraryScroll.ViewportWidth > 0 ? LibraryScroll.ViewportWidth : 350;
            double width = Math.Max(40, viewport - Covers.Margin.Left - Covers.Margin.Right - 2);
            var appearance = preferences.Appearance;
            bool automatic = appearance.Columns == 0;
            double preferred = Math.Min(appearance.TileShapeWidth, appearance.MaximumWidth) * tileScaleFactor;
            double limit = appearance.MaximumWidth * tileScaleFactor;
            // Leave one DIP per column for layout rounding on scaled displays.
            double spacing = appearance.Gap + 1;
            int columns;
            if (!automatic)
            {
                columns = Math.Min(appearance.Columns, Math.Max(1, (int)(width / (90 + spacing))));
            }
            else if (preferences.DisableResponsiveScaling)
            {
                columns = Math.Max(1, (int)(width / (preferred + spacing)));
                limit = preferred;
            }
            else
            {
                // Pick a row that stays close to the preferred size without leaving room for most of another tile.
                int closest = (int)Math.Round(width / (preferred + spacing), MidpointRounding.AwayFromZero);
                int neededAtLimit = (int)Math.Ceiling(width / (limit + spacing));
                int fitsComfortably = Math.Max(1, (int)(width / (Math.Max(90, preferred * .8) + spacing)));
                columns = Math.Min(fitsComfortably, Math.Max(closest, neededAtLimit));
            }
            double tileWidth = Math.Floor(Math.Max(32, Math.Min(width / columns - spacing, limit)));
            double tileHeight = appearance.Height * tileWidth / appearance.TileShapeWidth;
            double rowWidth = Math.Min(width, columns * (tileWidth + spacing));
            if (tileDrag != null && visible.Count > 0 &&
                (visible[0].Width != tileWidth || visible[0].Height != tileHeight || Covers.Width != rowWidth)) EndTileDrag(false);
            Covers.HorizontalAlignment = HorizontalAlignment.Center;
            Covers.Width = rowWidth;
            foreach (Button tile in visible)
            {
                tile.Width = tileWidth;
                tile.Height = tileHeight;
            }
            if (easterEggTile != null)
            {
                easterEggTile.Width = tileWidth;
                easterEggTile.Height = tileHeight;
            }
        }
    }
}
