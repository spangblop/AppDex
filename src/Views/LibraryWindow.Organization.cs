using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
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
        // Replace on every library change. Search and artwork callbacks can reuse this index.
        private Dictionary<string, Game> libraryById;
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
        private readonly Queue<Game> viewportArtwork = new Queue<Game>();
        private readonly Queue<(ImageSource Image, long Bytes)> recentArtwork = new Queue<(ImageSource, long)>();
        private long cachedBytes;
        private int firstTile = -1, lastTile, rowColumns, tilePixels;
        private double rowHeight;
        private readonly Queue<Game> missingSteamArtwork = new Queue<Game>();
        private readonly HashSet<uint> requestedSteamArtwork = new HashSet<uint>();
        private bool findingSteamArtwork;
        private double hiddenLibraryOffset, hiddenPinnedOffset;
        private string activeGroupId;
        private string libraryQuery = "";
        private double libraryOffset;
        private int currentLibraryPage, libraryPageCount = 1, savedLibraryPage;
        private bool switchingScope;
        private Point? lastGameHoverPosition;
        private Button artworkHoverTile;
        private Game idleArtworkGame;
        private ImageSource customCornerArtwork;
        private int backgroundArtworkRequest;
        private bool pinnedRailCompact, expandPinsInNarrowWindow;

        private AppGroup ActiveGroup { get { return preferences.Groups.FirstOrDefault(g => g.Id == activeGroupId); } }

        private void RenderLibrary()
        {
            if (tileDrag != null) EndTileDrag(false);
            activityOrderDirty = false;
            var all = libraryById = Games.ToDictionary(g => g.Id);
            preferences.Sync(all.Keys);
            if (preferences.FreddyScareTarget != null && !all.ContainsKey(preferences.FreddyScareTarget))
            {
                preferences.FreddyScareTarget = FreddyEasterEgg.MostPlayed(all.Values, trackedActivity)?.Id;
                QueuePreferences();
            }
            Action<Game> request = RequestArtwork;
            foreach (var game in all.Values)
            {
                if (keepLibraryWarm || libraryVisible) game.RequestArtwork = request;
                game.SetPreferredInstance(PreferredInstance(game)?.InstanceId);
            }
            libraryNeedsRender = true;
            if (keepLibraryWarm)
            {
                if (!libraryVisible && pendingLibraryPreload == null)
                {
                    pendingLibraryPreload = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(() =>
                    {
                        pendingLibraryPreload = null;
                        if (libraryClosed || libraryVisible || !libraryNeedsRender) return;
                        RenderLibraryContents(libraryById);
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

        private void RequestArtwork(Game game)
        {
            if (libraryClosed || !(keepLibraryWarm || libraryVisible) || !IsCurrentGame(game)) return;
            // A pin, editor or Quick Launch binding can outlive the current viewport.
            if (!queuedArtwork.Add(game)) return;
            artworkQueue.Enqueue(game);
            StartArtworkWorker();
        }

        private void StartArtworkWorker()
        {
            if (warmingArtwork || libraryClosed || (artworkQueue.Count == 0 && viewportArtwork.Count == 0)) return;
            warmingArtwork = true;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(WarmArtwork));
        }

        private void RememberArtwork(ImageSource image)
        {
            if (image == null) return;
            // Decoded pixels, not compressed file sizes. Displayed covers remain owned by WPF.
            long bytes = image is System.Windows.Media.Imaging.BitmapSource bitmap
                ? (long)bitmap.PixelWidth * bitmap.PixelHeight * Math.Max(4, (bitmap.Format.BitsPerPixel + 7) / 8)
                : 32 * 1024;
            recentArtwork.Enqueue((image, bytes));
            cachedBytes += bytes;
            while (cachedBytes > 24L * 1024 * 1024 || recentArtwork.Count > 128)
                cachedBytes -= recentArtwork.Dequeue().Bytes;
        }

        private void ClearArtworkCache()
        {
            viewportArtwork.Clear();
            artworkQueue.Clear();
            queuedArtwork.Clear();
            recentArtwork.Clear();
            cachedBytes = 0;
        }

        private int CoverBound(Game game)
        {
            double pixels = (ExperimentalLayout ? 720 : Math.Max(256, tilePixels)) * (game.ArtworkPlacement?.Zoom ?? 1);
            return pixels <= 256 ? 256 : pixels <= 384 ? 384 : pixels <= 512 ? 512 : pixels <= 768 ? 768 : 1280;
        }

        private bool IsCurrentGame(Game game) =>
            libraryById.TryGetValue(game.Id, out var current) && ReferenceEquals(game, current);

        private async void WarmArtwork()
        {
            while (!libraryClosed && (keepLibraryWarm || libraryVisible) && (viewportArtwork.Count > 0 || artworkQueue.Count > 0))
            {
                bool inView = viewportArtwork.Count > 0;
                var game = inView ? viewportArtwork.Dequeue() : artworkQueue.Dequeue();
                if (!inView) queuedArtwork.Remove(game);
                if (!IsCurrentGame(game)) continue;
                int bound = CoverBound(game);
                if (!game.NeedsArtwork(bound)) continue;
                var image = await game.LoadArtworkInBackground(bound);
                if (libraryClosed || !(keepLibraryWarm || libraryVisible)) break;
                if (!IsCurrentGame(game)) continue;
                if (image == null) { RequestArtwork(game); continue; }
                RememberArtwork(image);
                QueueMissingSteamArtwork(game);
                if (CanShowAutomaticArtwork && ReferenceEquals(artworkHoverTile?.DataContext, game))
                {
                    ShowGameBackgroundArtwork(game);
                }
                else if (ReferenceEquals(idleArtworkGame, game) && !idleArtworkTimer.IsEnabled && CanShowIdleArtwork)
                    ShowIdleArtwork(null, EventArgs.Empty);
            }
            warmingArtwork = false;
        }

        private void QueueMissingSteamArtwork(Game game)
        {
            if (!libraryVisible || libraryClosed || AppBuild.IsPreview) return;
            if (game.NeedsSteamArtwork && requestedSteamArtwork.Add(game.SteamId)) missingSteamArtwork.Enqueue(game);
            if (!findingSteamArtwork && missingSteamArtwork.Count > 0)
            {
                findingSteamArtwork = true;
                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(FindMissingSteamArtwork));
            }
        }

        private async void FindMissingSteamArtwork()
        {
            while (!libraryClosed && libraryVisible && missingSteamArtwork.Count > 0)
            {
                var game = missingSteamArtwork.Dequeue();
                if (!IsCurrentGame(game) || !game.NeedsSteamArtwork) continue;
                var image = await SteamLibrary.FindMissingArtwork(game.SteamId, catalog.ArtworkCacheDirectory);
                if (libraryClosed) break;
                if (!IsCurrentGame(game) || !game.NeedsSteamArtwork) continue;
                game.ApplyMissingSteamArtwork(image);
                RememberArtwork(image);
                if (CanShowAutomaticArtwork && ReferenceEquals(artworkHoverTile?.DataContext, game))
                    ShowGameBackgroundArtwork(game);
                else if (ReferenceEquals(idleArtworkGame, game) && !idleArtworkTimer.IsEnabled && CanShowIdleArtwork)
                    ShowIdleArtwork(null, EventArgs.Empty);
            }
            findingSteamArtwork = false;
        }

        private void RenderLibraryContents(Dictionary<string, Game> all)
        {
            libraryNeedsRender = false;
            if (activeGroupId != null && ActiveGroup == null) RestoreLibraryScope();
            RenderPins(all);
            RenderArrangement(all);
            UpdateTotalPlaytime();
            foreach (var game in all.Values) QueueMissingSteamArtwork(game);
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
                else
                {
                    RefreshIdleArtwork();
                    foreach (var game in Games) QueueMissingSteamArtwork(game);
                }
                if (IsCinematic) { LibraryScroll.ScrollToHorizontalOffset(hiddenLibraryOffset); PinnedScroll.ScrollToHorizontalOffset(hiddenPinnedOffset); }
                else { LibraryScroll.ScrollToVerticalOffset(hiddenLibraryOffset); PinnedScroll.ScrollToVerticalOffset(hiddenPinnedOffset); }
                QueueWhatsNew();
                return;
            }

            libraryWasHidden = true;
            hiddenLibraryOffset = IsCinematic ? LibraryScroll.HorizontalOffset : LibraryScroll.VerticalOffset;
            hiddenPinnedOffset = IsCinematic ? PinnedScroll.HorizontalOffset : PinnedScroll.VerticalOffset;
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
            ClearModdedInstanceTile();
            Pinned.Children.Clear();
            ClearArtworkCache();
            foreach (Game game in Games)
            {
                game.RequestArtwork = null;
                game.ReleaseArtwork();
            }
            AppAppearance.SetWallpaper(preferences.Appearance, false);
            trayArtworkCleanup.Start();
        }

        private void ClearTiles()
        {
            firstTile = -1;
            viewportArtwork.Clear();
            Covers.Children.Clear();
            tiles.Clear();
            visible.Clear();
            visibleIds.Clear();
            easterEggTile = null;
        }

        private void RenderArrangement(Dictionary<string, Game> all, bool reuseTiles = false)
        {
            string[] terms = GameSearch.Tokens(SearchBox.Text);
            string source = Sources[Math.Max(0, SourcePicker.SelectedIndex)];
            var group = ActiveGroup;
            var scope = group == null ? all.Values : group.Apps.Select(id => all[id]);
            var matching = new HashSet<string>();
            foreach (var game in scope)
                if ((source == null || game.Source == source) && (terms.Length == 0 || game.Matches(terms)))
                    matching.Add(game.Id);
            var ordered = new List<string>();
            var groups = new Dictionary<string, AppGroup>();
            int shown = matching.Count;
            if (group != null)
            {
                ordered.AddRange(group.Apps.Where(matching.Contains));
            }
            else if (preferences.Sort == 2)
            {
                shown = 0;
                groups = preferences.Groups.ToDictionary(item => item.Id);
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
                        ordered.Add(id);
                        shown += matches;
                    }
                    else if (matching.Contains(id))
                    {
                        ordered.Add(id);
                        shown++;
                    }
                }
            }
            else
            {
                var matches = matching.Count == all.Count ? Games : Games.Where(game => matching.Contains(game.Id));
                IOrderedEnumerable<Game> sorted;
                switch (preferences.Sort)
                {
                    case 4:
                        sorted = preferences.AlphabeticalSortDescending
                            ? matches.OrderByDescending(game => game.Name, StringComparer.CurrentCultureIgnoreCase)
                            : matches.OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase);
                        break;
                    case 3:
                        sorted = matches.OrderByDescending(game => game.LastPlayedTicks).ThenBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase);
                        break;
                    case 1:
                        sorted = matches.OrderByDescending(game => game.PlayTicks).ThenByDescending(game => game.Launches);
                        break;
                    default:
                        sorted = matches.OrderByDescending(game => game.Launches).ThenByDescending(game => game.PlayTicks);
                        break;
                }
                ordered.AddRange(sorted.Select(game => game.Id));
            }
            bool hasEasterEgg = preferences.EasterEgg == EasterEggState.Armed || fadingEasterEggTile != null;
            bool showEasterEgg = hasEasterEgg && group == null && source == null && terms.Length == 0;
            if (showEasterEgg) shown++;
            int totalEntries = ordered.Count + (showEasterEgg ? 1 : 0);
            int pageSize = preferences.DisableLibraryPagination ? Math.Max(1, totalEntries) : preferences.LibraryPageSize;
            libraryPageCount = totalEntries == 0 ? 1 : 1 + (totalEntries - 1) / pageSize;
            int clampedPage = Math.Min(currentLibraryPage, libraryPageCount - 1);
            if (clampedPage != currentLibraryPage)
            {
                currentLibraryPage = clampedPage;
                ResetLibraryScroll();
            }
            int first = currentLibraryPage * pageSize;
            var pageIds = ordered.Skip(first).Take(pageSize).ToArray();
            bool showPageEasterEgg = showEasterEgg && ordered.Count >= first && ordered.Count - first < pageSize;

            // Keep surviving templates during searches and activity resorts, within the current page.
            reuseTiles = reuseTiles && group == null && preferences.Sort != 2 && !ExperimentalLayout &&
                !massEditMode && Covers.Children.Count == visible.Count && easterEggTile == null;
            if (reuseTiles) RetainMatchingTiles(new HashSet<string>(pageIds));
            else ClearTiles();
            if (!ExperimentalLayout && group == null && all.Count > 0) AddModdedInstanceTile();
            else ClearModdedInstanceTile();
            foreach (string id in pageIds)
            {
                if (groups.TryGetValue(id, out var folder)) AddGroupTile(folder, all);
                else if (reuseTiles && tiles.TryGetValue(id, out var tile)) PlaceTile(id, tile);
                else AddTile(all[id]);
            }
            if (showPageEasterEgg) AddEasterEggTile();
            LibraryPagination.Visibility = libraryPageCount > 1 ? Visibility.Visible : Visibility.Collapsed;
            LibraryPageLabel.Text = "Page " + (currentLibraryPage + 1) + " of " + libraryPageCount;
            LibraryPagePrevious.IsEnabled = currentLibraryPage > 0;
            LibraryPageNext.IsEnabled = currentLibraryPage + 1 < libraryPageCount;
            bool showSyncIntro = all.Count == 0 && !hasEasterEgg && catalog.LoadError == null && !AppBuild.IsPreview;
            EmptyLibraryIntro.Visibility = showSyncIntro ? Visibility.Visible : Visibility.Collapsed;
            LibraryScroll.Visibility = showSyncIntro ? Visibility.Collapsed : Visibility.Visible;
            if (showSyncIntro) RefreshEmptyLibrarySync();
            if (shown == 0 && !showSyncIntro) Covers.Children.Add(new TextBlock {
                Text = all.Count == 0 && !hasEasterEgg ? "Add an app or import a library to get started." : "No matching apps",
                FontSize = 19, Margin = new Thickness(4, 19, 0, 0), TextWrapping = TextWrapping.Wrap });
            int count = group == null ? all.Count + (hasEasterEgg ? 1 : 0) : group.Apps.Count;
            CountText.Text = shown == count ? AppCount(count) : shown + " of " + AppCount(count);
            ViewTitle.Text = group == null ? (IsEditorial ? "Your library" : "Library") : group.Name;
            ViewTitle.Visibility = ShowLibraryTitle ? Visibility.Visible : Visibility.Collapsed;
            LibraryTitleRow.Visibility = (IsCinematic || IsWorkshop) && group == null ? Visibility.Collapsed : Visibility.Visible;
            WorkshopHeader.Visibility = IsWorkshop && shown > 0 ? Visibility.Visible : Visibility.Collapsed;
            BackToLibrary.Visibility = group == null ? Visibility.Collapsed : Visibility.Visible;
            if (catalog.LoadError != null) AppError.Write(Status, catalog.LoadError);
            else if (preferences.LoadError != null) AppError.Write(Status, preferences.LoadError);
            else Status.Text = massEditMode ? BulkRemoveHint : showSyncIntro ? "" : preferences.Sort == 2
                ? group == null ? "Drop in the center to group apps. Drop at an edge to reorder."
                    : "Drag to reorder apps in this group."
                : "Right-click an app to open its options.";
            SearchHint.Text = group == null ? "Search apps" : "Search this group";
            SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (reuseTiles) ResizeTiles();
            else ResizeLibrary();
            RefreshIdleArtwork();
            RefreshLayoutDetails(force: true);
        }

        private static string AppCount(int count) { return count + (count == 1 ? " app" : " apps"); }

        private void ResetLibraryScroll()
        {
            LibraryScroll.Stop();
            LibraryScroll.ScrollToTop();
            LibraryScroll.ScrollToHorizontalOffset(0);
        }

        private void ResetLibraryPage()
        {
            currentLibraryPage = 0;
            ResetLibraryScroll();
        }

        private void ChangeLibraryPage(int direction)
        {
            int next = Math.Max(0, Math.Min(libraryPageCount - 1, currentLibraryPage + direction));
            if (next == currentLibraryPage) return;
            if (tileDrag != null) EndTileDrag(false);
            CloseTilePlayMenu();
            CloseMenu();
            currentLibraryPage = next;
            ResetLibraryScroll();
            RenderArrangement(libraryById);
        }

        private void PreviousLibraryPage(object sender, RoutedEventArgs e) => ChangeLibraryPage(-1);
        private void NextLibraryPage(object sender, RoutedEventArgs e) => ChangeLibraryPage(1);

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
                libraryOffset = IsCinematic ? LibraryScroll.HorizontalOffset : LibraryScroll.VerticalOffset;
                savedLibraryPage = currentLibraryPage;
            }
            activeGroupId = group.Id;
            SetLibraryControls("", 0);
            ResetLibraryPage();
            RenderLibrary();
            AnimateView(12);
            BackToLibrary.Focus();
        }

        private void RestoreLibraryScope()
        {
            activeGroupId = null;
            currentLibraryPage = savedLibraryPage;
            SetLibraryControls(libraryQuery, preferences.Source);
        }

        private void NavigateToLibrary()
        {
            if (activeGroupId == null) return;
            RestoreLibraryScope();
            RenderLibrary();
            if (IsCinematic) LibraryScroll.ScrollToHorizontalOffset(libraryOffset); else LibraryScroll.ScrollToVerticalOffset(libraryOffset);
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
                if (IsCinematic) { button.Width = 43; button.Margin = new Thickness(0, 0, 7, 0); }
                if (IsEditorial) { button.Background = Brushes.Transparent; button.BorderBrush = Brushes.Transparent; }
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
                shade.SetResourceReference(VisibilityProperty, "AppPinnedLabelVisibility");
                var tint = new Border();
                tint.SetResourceReference(StyleProperty, "MissingExecutableTint");
                if (ExperimentalLayout) button.Content = ExperimentalPinFace(artwork, label, spinner, tint);
                else
                {
                    var caption = new DockPanel { Children = { spinner, label } };
                    DockPanel.SetDock(spinner, Dock.Right);
                    var face = new Grid { ClipToBounds = true, Children = { artwork, shade, caption, tint } };
                    button.Content = new Grid { Children = { face, new TileLaunchCue() } };
                }
                button.Click += delegate { Launch(app, button); };
                RegisterDragTarget(button, app.Id);
                AttachGameHover(button, app);
                AttachOptions(button, () => AppOptions(app));
                button.SetBinding(AutomationProperties.NameProperty, new System.Windows.Data.Binding(nameof(Game.AccessibleName)));
                ApplyHealthMark(button);
                Pinned.Children.Add(button);
            }
            if (preferences.Pins.Count == 0)
            {
                var hint = new TextBlock { Text = "Drag an app here or right-click it to pin it.", FontSize = 12, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(6, 1, 0, 0) };
                hint.SetResourceReference(ForegroundProperty, "AppMuted");
                if (!IsCinematic) hint.SetResourceReference(VisibilityProperty, "AppPinnedLabelVisibility");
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
            if (!massEditMode && app.Id == preferences.FreddyScareTarget)
            {
                var scare = new Button { DataContext = app, Style = (Style)FindResource("FreddyEasterEggButton"),
                    Tag = AppAppearance.LayoutTag(appearance.Layout) };
                scare.Click += TriggerFreddyScare;
                RegisterTile(app.Id, scare);
                return;
            }
            var button = new Button { DataContext = app,
                Style = (Style)FindResource(IsWorkshop ? "WorkshopRowButton" : IsCinematic ? "CinematicPosterButton" : AppAppearance.Card(appearance.Layout)), Tag = AppAppearance.LayoutTag(appearance.Layout) };
            if (IsEditorial && appearance.Layout == 1) button.Tag = "Editorial";
            else if (IsPlayground && appearance.Layout == 0) button.Tag = "Playground";
            if (IsWorkshop || IsCinematic)
            {
                button.Click += WorkshopRowClick;
                button.MouseDoubleClick += delegate(object sender, MouseButtonEventArgs e)
                {
                    if (ReferenceEquals(e.Source, button)) { e.Handled = true; Launch(app, button); }
                };
                button.GotKeyboardFocus += delegate { SelectInspectorGame(app); };
                button.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
                {
                    if (e.Key == Key.Enter && ReferenceEquals(e.OriginalSource, button)) { e.Handled = true; Launch(app, button); }
                };
            }
            else button.Click += Play;
            if (IsPlayground) button.MouseEnter += delegate { if (tileDrag == null) SelectInspectorGame(app); };
            TileHover.Attach(button, appearance);
            AttachGameHover(button, app);
            AttachOptions(button, () => AppOptions(app));
            RegisterTile(app.Id, button);
            if (massEditMode) ConfigureMassEditTile(button, app);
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
            ShowGameBackgroundArtwork(game);
        }

        private async void ShowGameBackgroundArtwork(Game game, bool idle = false)
        {
            int request = ++backgroundArtworkRequest;
            ImageSource artwork = null;
            if (catalog.HasBackgroundArtwork(game.Id))
                artwork = await Task.Run(() => catalog.ReadBackgroundArtwork(game.Id));
            if (request != backgroundArtworkRequest || libraryClosed || !CanShowAutomaticArtwork ||
                (idle ? !CanShowIdleArtwork || !ReferenceEquals(idleArtworkGame, game) : !ReferenceEquals(artworkHoverTile?.DataContext, game))) return;
            var look = preferences.Appearance;
            HoverBackdrop.ShowArtwork(artwork ?? game.Artwork, look.Motion, look.ArtworkOpacity, idle);
        }

        private void EndArtworkHover()
        {
            ++backgroundArtworkRequest;
            artworkGapTimer.Stop();
            artworkHoverTile = null;
            CancelIdleArtwork();
            if (customCornerArtwork == null) HoverBackdrop.ShowArtwork(null, preferences.Appearance.Motion, 0);
            RefreshIdleArtwork();
        }

        private void ClearArtworkHover()
        {
            ++backgroundArtworkRequest;
            artworkGapTimer.Stop();
            artworkHoverTile = null;
            CancelIdleArtwork();
            HoverBackdrop.ClearArtwork();
        }

        private bool CanShowAutomaticArtwork => libraryVisible && !ExperimentalLayout && !preferences.DisableHoverArtwork &&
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
            ShowGameBackgroundArtwork(idleArtworkGame, idle: true);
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

        private void RetainMatchingTiles(HashSet<string> matching)
        {
            firstTile = -1;
            viewportArtwork.Clear();
            // Remove runs from the end so earlier indices stay valid and surviving templates stay loaded.
            for (int i = visibleIds.Count - 1; i >= 0;)
            {
                if (matching.Contains(visibleIds[i])) { i--; continue; }
                int end = i;
                do { tiles.Remove(visibleIds[i--]); }
                while (i >= 0 && !matching.Contains(visibleIds[i]));
                Covers.Children.RemoveRange(i + 1, end - i);
            }
            visible.Clear();
            visibleIds.Clear();
        }

        private void PlaceTile(string id, Button tile)
        {
            int index = visible.Count;
            if (index == Covers.Children.Count) Covers.Children.Add(tile);
            else if (Covers.Children[index] != tile)
            {
                if (tile.Parent == Covers) Covers.Children.Remove(tile);
                Covers.Children.Insert(index, tile);
            }
            visible.Add(tile);
            visibleIds.Add(id);
        }

        private void RegisterTile(string id, Button tile)
        {
            tile.Margin = new Thickness(0, 0, IsWorkshop ? 0 : preferences.Appearance.Gap, preferences.Appearance.Gap);
            tile.RenderTransform = new TranslateTransform();
            tiles.Add(id, tile);
            PlaceTile(id, tile);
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
                    ToggleAppPin(app);
                })
            };
            items.InsertRange(1, app.Settings.LaunchProfiles.Select(profile =>
                new MenuChoice("Play " + profile.Name, () => PlayInstance(app, profile, null, rememberInstance: true))));
            if (app.Settings.LaunchProfiles.Any())
                items.Insert(1, new MenuChoice("Choose instance…", () => OpenInstanceChooser(app)));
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
                try { var removal = catalog.RemoveForUndo(app); ClosePanel(); AfterRemoval(removal); }
                catch (Exception error) { AppError.Write(question, "Couldn't remove the app. " + error.Message); }
            };
            ShowPanel("Remove app", layout);
            keep.Focus();
        }

        internal static string RemovalQuestion(Game app)
        {
            string question = "Remove " + app.Name + " from the AppDex library?";
            if (app.SteamId != 0 || app.Settings.EpicUri != null)
                question += " Turn this store's library sync off and back on to automatically add it again.";
            return question;
        }

        private void AfterRemoval(GameCatalog.Removal removal)
        {
            var app = removal.App;
            var original = preferences.Copy();
            CancelPendingLaunch(app);
            lastClick.Remove(app);
            CommitPreferences();
            Announce("Removed " + app.Name + " from the library.");
            GameShortcutsChanged?.Invoke();
            OfferUndo("Undo app removal", app.Name, () =>
            {
                catalog.RestoreRemoval(removal);
                RestoreAppPreferences(app.Id, original);
                CommitPreferences();
                RefreshActivityRequested?.Invoke();
                GameShortcutsChanged?.Invoke();
                Announce("Restored " + app.Name + ".");
            }, () => catalog.DiscardRemoval(removal));
        }

        private Action undoRemoval, expireRemoval;
        private readonly DispatcherTimer undoTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(30) };

        private void OfferUndo(string label, string name, Action undo, Action expire = null)
        {
            DiscardUndo();
            undoRemoval = undo;
            expireRemoval = expire;
            UndoRemovalButton.Content = label;
            UndoRemovalButton.ToolTip = name;
            UndoRemovalButton.Visibility = Visibility.Visible;
            undoTimer.Tick += ExpireUndo;
            undoTimer.Start();
        }

        private void ExpireUndo(object sender, EventArgs e) => DiscardUndo();

        private void DiscardUndo()
        {
            undoTimer.Stop();
            undoTimer.Tick -= ExpireUndo;
            undoRemoval = null;
            expireRemoval?.Invoke();
            expireRemoval = null;
            if (UndoRemovalButton != null) UndoRemovalButton.Visibility = Visibility.Collapsed;
        }

        private void UndoLastRemoval(object sender, RoutedEventArgs e)
        {
            if (undoRemoval == null) return;
            try { undoRemoval(); DiscardUndo(); }
            catch (Exception error) { AnnounceError("Couldn't undo the removal. " + error.Message); }
        }

        private void RestoreAppPreferences(string id, LibraryPreferences original)
        {
            var previousGroup = original.GroupOf(id);
            if (previousGroup == null)
                RestorePosition(preferences.Order, original.Order, id);
            else
            {
                var group = preferences.Groups.FirstOrDefault(item => item.Id == previousGroup.Id);
                if (group == null)
                {
                    group = new AppGroup { Id = previousGroup.Id, Name = previousGroup.Name, Open = previousGroup.Open };
                    preferences.Groups.Add(group);
                    RestorePosition(preferences.Order, original.Order, group.Id);
                }
                RestorePosition(group.Apps, previousGroup.Apps, id);
            }
            RestorePosition(preferences.Pins, original.Pins, id);
            RestorePosition(preferences.RememberInstanceWithoutPrompt, original.RememberInstanceWithoutPrompt, id);
            RestorePosition(preferences.RememberQuickLaunchInstanceWithoutPrompt, original.RememberQuickLaunchInstanceWithoutPrompt, id);
            if (original.SelectedInstances.TryGetValue(id, out string selected)) preferences.SelectedInstances[id] = selected;
            if (original.DefaultInstances.TryGetValue(id, out string preferred)) preferences.DefaultInstances[id] = preferred;
            if (original.SteamPlaytimeOverrides.TryGetValue(id, out bool linked)) preferences.SteamPlaytimeOverrides[id] = linked;
        }

        private static void RestorePosition(List<string> target, List<string> original, string id)
        {
            int index = original.IndexOf(id);
            if (index >= 0 && !target.Contains(id)) target.Insert(Math.Min(index, target.Count), id);
        }

        private void ToggleAppPin(Game app)
        {
            if (preferences.Pins.Contains(app.Id)) UnpinWithUndo(app);
            else { preferences.Pins.Add(app.Id); CommitPreferences(); }
        }

        private void UnpinWithUndo(Game app)
        {
            int index = preferences.Pins.IndexOf(app.Id);
            if (index < 0) return;
            preferences.Pins.RemoveAt(index);
            CommitPreferences();
            Announce("Removed " + app.Name + " from Pinned.");
            OfferUndo("Undo unpin", app.Name, () =>
            {
                if (!Games.Contains(app)) throw new InvalidOperationException("This app is no longer in the library.");
                if (!preferences.Pins.Contains(app.Id)) preferences.Pins.Insert(Math.Min(index, preferences.Pins.Count), app.Id);
                CommitPreferences();
                Announce("Pinned " + app.Name + ".");
            });
        }

        private void ResizeLibrary()
        {
            double available = Page.ActualWidth;
            if (available > 0)
            {
                var options = preferences.Appearance;
                bool right = !IsCinematic && options.Sidebar == 1;
                if (!NarrowPinnedRail) expandPinsInNarrowWindow = false;
                bool compact = IsCinematic || preferences.PinnedSidebarCollapsed || (NarrowPinnedRail && !expandPinsInNarrowWindow);
                UpdatePinnedRail(compact, right, options);
                double rail = IsCinematic || options.Sidebar == 2 ? 0 : compact ? (IsPlayground ? 74 : 60) :
                    Math.Min(IsPlayground ? Math.Max(155, options.SidebarWidth) : options.SidebarWidth, Math.Max(86, available * .32));
                SidebarColumn.Width = right ? new GridLength(1, GridUnitType.Star) : new GridLength(rail);
                LibraryColumn.Width = right ? new GridLength(rail) : new GridLength(1, GridUnitType.Star);
                Grid.SetColumn(PinnedRail, right ? 1 : 0);
                Grid.SetColumn(LibraryArea, right ? 0 : 1);
                Grid.SetColumn(PlaygroundLibraryBackdrop, right ? 0 : 1);
                PinnedRail.Visibility = rail == 0 ? Visibility.Collapsed : Visibility.Visible;
                PinnedRail.Margin = right ? new Thickness(0, 9, 10, 9) : new Thickness(10, 9, 0, 9);
                double inspector = ResizeLayoutInspector(available, rail);
                double workspace = Math.Max(75, available - rail - inspector - 32);
                ArrangeExperimentalControls(available, workspace);
                PlaceModdedInstanceTile(compact, rail, workspace);
                ResizeCinematicSurface(available);
                SortPicker.MinWidth = Math.Min(141, workspace);
                double titleSize = ExperimentalLayout ? Math.Min(26, options.HeadingSize - 2) : options.HeadingSize - 2;
                AppTitle.FontSize = available >= 320 ? titleSize : Math.Min(19, titleSize);
                AppMark.Visibility = available >= 265 ? Visibility.Visible : Visibility.Collapsed;
                TotalPlaytimeLabel.Text = available >= 295 ? "Total playtime" : "Playtime";
                CountText.Visibility = workspace >= 255 ? Visibility.Visible : Visibility.Collapsed;
                if (IsEditorial) ViewTitle.FontSize = workspace >= 800 ? Math.Min(62, options.HeadingSize * 1.5) : Math.Min(42, options.HeadingSize);
                ResizeDrawer(available);
            }
            ResizeTiles();
        }

        private bool NarrowPinnedRail => ClientArea.ActualWidth > 0 && ClientArea.ActualWidth < 840;
        private double PinnedTileHeight => IsCinematic ? 37 : pinnedRailCompact ? (IsPlayground ? 55 : 37) : preferences.Appearance.PinHeight;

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
            if (IsWorkshop) { ResizeWorkshopRows(width); return; }
            if (IsCinematic) { ResizeCinematicShelf(width); return; }
            if (IsEditorial && preferences.Sort != 2 && ActiveGroup == null && width >= 800 && visible.Count >= 3)
            {
                ResizeEditorialGallery(width); return;
            }
            bool automatic = appearance.Columns == 0;
            double preferred = Math.Min(appearance.TileShapeWidth, appearance.MaximumWidth) * tileScaleFactor;
            double limit = appearance.MaximumWidth * tileScaleFactor;
            // Leave one DIP per column for layout rounding on scaled displays.
            double spacing = appearance.Gap + 1;
            int columns;
            if (IsPlayground && automatic)
                columns = width >= 1360 ? 5 : width >= 760 ? 4 : width >= 550 ? 3 : width >= 330 ? 2 : 1;
            else if (!automatic)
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
            bool wideFirst = IsEditorial && preferences.Sort != 2 && ActiveGroup == null && columns >= 3 && visible.Count >= 3;
            double firstWidth = wideFirst ? tileWidth * 2 + spacing : tileWidth;
            if (firstTile >= 0 && !ExperimentalLayout && visible.Count > 0 && rowColumns == columns &&
                visible[0].Width == tileWidth && visible[0].Height == tileHeight && Covers.Width == rowWidth)
            {
                UpdateTileViewport();
                return;
            }
            if (tileDrag != null && visible.Count > 0 &&
                (visible[0].Width != firstWidth || visible[0].Height != tileHeight || Covers.Width != rowWidth)) EndTileDrag(false);
            Covers.HorizontalAlignment = HorizontalAlignment.Center;
            Covers.Width = rowWidth;
            for (int i = 0; i < visible.Count; i++)
            {
                var tile = visible[i];
                double targetWidth = i == 0 ? firstWidth : tileWidth;
                if (tile.Width != targetWidth) tile.Width = targetWidth;
                if (tile.Height != tileHeight) tile.Height = tileHeight;
            }
            if (easterEggTile != null)
            {
                easterEggTile.Width = tileWidth;
                easterEggTile.Height = tileHeight;
            }
            rowColumns = columns;
            rowHeight = tileHeight + appearance.Gap;
            UpdateTileViewport();
        }

        // Leave the buttons in the WrapPanel for focus, hit testing, drag slots and scroll extent.
        // Their expensive visual trees and artwork bindings exist only near the viewport.
        private void UpdateTileViewport()
        {
            if (ExperimentalLayout || massEditMode || rowColumns == 0 || rowHeight <= 0 || visible.Count == 0) return;
            int count = visible.Count;
            double top = Math.Max(0, LibraryScroll.VerticalOffset - Covers.Margin.Top);
            double height = LibraryScroll.ViewportHeight > 0 ? LibraryScroll.ViewportHeight : Math.Max(600, Height);
            int first = Math.Max(0, ((int)(top / rowHeight) - 1) * rowColumns);
            int end = Math.Min(count, ((int)Math.Ceiling((top + height) / rowHeight) + 1) * rowColumns);
            // After layout, use real row boundaries to avoid cumulative DPI rounding errors.
            if (Covers.IsArrangeValid && Covers.ActualHeight > 0)
            {
                first = FirstRowAfter(top - rowHeight);
                end = FirstRowAfter(top + height + 2 * rowHeight);
            }
            first = Math.Min(first, end);
            int pixels = (int)Math.Ceiling(Math.Max(visible[0].Width, visible[0].Height) *
                (interfaceScale > 0 ? interfaceScale : 1) * VisualTreeHelper.GetDpi(this).PixelsPerDip);
            if (first == firstTile && end == lastTile && pixels == tilePixels) return;
            tilePixels = pixels;
            int oldFirst = firstTile < 0 ? 0 : firstTile;
            int oldEnd = firstTile < 0 ? count : lastTile;
            for (int i = oldFirst; i < oldEnd; i++)
            {
                if (i >= first && i < end) continue;
                var tile = visible[i];
                if (tile == tileDrag?.Source || tile.Template == null) continue;
                TileHover.ReleaseVisuals(tile);
                tile.Template = null;
            }
            firstTile = first;
            lastTile = end;
            viewportArtwork.Clear();
            for (int i = first; i < end; i++)
            {
                var tile = visible[i];
                if (tile.ReadLocalValue(Control.TemplateProperty) == null) tile.ClearValue(Control.TemplateProperty);
                if (tile.DataContext is Game game && game.NeedsArtwork(CoverBound(game)))
                    viewportArtwork.Enqueue(game);
            }
            StartArtworkWorker();
        }

        private int FirstRowAfter(double y)
        {
            int low = 0, high = visible.Count;
            while (low < high)
            {
                int mid = low + (high - low) / 2;
                if (LayoutInformation.GetLayoutSlot(visible[mid]).Bottom <= y) low = mid + 1;
                else high = mid;
            }
            return low;
        }
    }
}
