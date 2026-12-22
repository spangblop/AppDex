using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private string inspectedGameId, layoutDetailsKey;
        private bool IsEditorial => preferences.CurrentLibraryLayout == LibraryLayout.Editorial;
        private bool IsWorkshop => preferences.CurrentLibraryLayout == LibraryLayout.Workshop;
        private bool IsPlayground => preferences.CurrentLibraryLayout == LibraryLayout.Playground;
        private bool ExperimentalLayout => preferences.CurrentLibraryLayout != LibraryLayout.Standard;
        private bool ShowLibraryTitle => ExperimentalLayout || ActiveGroup != null;

        private void ChangeLibraryLayout(LibraryLayout layout)
        {
            if (preferences.CurrentLibraryLayout == layout) return;
            EndTileDrag(false);
            CloseTilePlayMenu();
            ClearArtworkHover();
            preferences.SelectLibraryLayout(layout);
            layoutDetailsKey = null;
            inspectedGameId = null;
            LayoutSidebarExtras.Children.Clear();
            LayoutInspectorContent.Children.Clear();
            AppAppearance.Apply(preferences, showWallpaper: IsVisible || keepLibraryWarm);
            interfaceScale = 0;
            ApplyResponsiveSizing(ClientArea.RenderSize);
            ApplyLayoutChrome();
            ApplyWindowChrome();
#if !APPDEX_MANUAL_DOWNLOAD
            RefreshUpdatePulse();
#endif
            RenderLibrary();
            QueuePreferences();
        }

        private void ApplyLayoutChrome()
        {
            bool flat = IsEditorial || IsWorkshop || IsCinematic;
            ConfigureCinematicSurface();
            int navIndex = ExperimentalLayout ? 2 : 1;
            if (HeaderIdentity.Children.IndexOf(LayoutHeaderNav) != navIndex)
            {
                HeaderIdentity.Children.Remove(LayoutHeaderNav);
                HeaderIdentity.Children.Insert(navIndex, LayoutHeaderNav);
            }
            if (ExperimentalLayout) DockPanel.SetDock(BrandDetails, Dock.Left);
            else BrandDetails.ClearValue(DockPanel.DockProperty);
            LayoutHeaderNav.HorizontalAlignment = ExperimentalLayout ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
            HeaderBar.Margin = flat ? new Thickness(0) : new Thickness(10, 9, 10, 0);
            HeaderBar.BorderThickness = flat ? new Thickness(0, 0, 0, 1) : new Thickness(1);
            if (flat) HeaderBar.CornerRadius = new CornerRadius(0);
            else HeaderBar.SetResourceReference(Border.CornerRadiusProperty, "AppChromeCorner");
            HeaderAccent.Visibility = flat ? Visibility.Collapsed : Visibility.Visible;
            HeaderBar.Padding = flat ? new Thickness(18, 10, 15, 10) : new Thickness(14, 10, 14, 10);
            PinnedRail.BorderThickness = IsEditorial ? new Thickness(1, 0, 0, 0) : new Thickness(1);
            if (IsEditorial) PinnedRail.CornerRadius = new CornerRadius(0);
            else PinnedRail.SetResourceReference(Border.CornerRadiusProperty, "AppChromeCorner");
            PinnedRail.Background = Brushes.Transparent;
            if (IsPlayground) PinnedRail.SetResourceReference(Border.BackgroundProperty, "AppPanel");
            LibraryArea.Margin = IsCinematic ? new Thickness(0, 0, 0, 0) : IsEditorial ? new Thickness(20, 17, 16, 0) : new Thickness(19, 13, 13, 0);
            if (!IsEditorial) ViewTitle.SetResourceReference(TextBlock.FontSizeProperty, "AppHeadingSize");
            PlaygroundLibraryBackdrop.Visibility = IsPlayground ? Visibility.Visible : Visibility.Collapsed;
            HoverBackdrop.Visibility = ExperimentalLayout ? Visibility.Collapsed : Visibility.Visible;
            WorkshopHeader.Visibility = IsWorkshop ? Visibility.Visible : Visibility.Collapsed;
            if (PinnedRailPanel.LastChildFill == flat)
            {
                PinnedRailPanel.Children.Remove(LayoutSidebarExtras);
                PinnedRailPanel.LastChildFill = !flat;
                if (flat)
                {
                    DockPanel.SetDock(PinnedArea, Dock.Top);
                    DockPanel.SetDock(LayoutSidebarExtras, Dock.Top);
                    PinnedRailPanel.Children.Add(LayoutSidebarExtras);
                }
                else
                {
                    DockPanel.SetDock(LayoutSidebarExtras, Dock.Bottom);
                    PinnedRailPanel.Children.Insert(1, LayoutSidebarExtras);
                    PinnedArea.MaxHeight = double.PositiveInfinity;
                }
            }
            if (IsPlayground || IsCinematic)
            {
                LayoutHomeNav.SetResourceReference(BackgroundProperty, "AppAccent");
                LayoutHomeNav.SetResourceReference(ForegroundProperty, "AppAccentInk");
            }
            else
            {
                LayoutHomeNav.Background = Brushes.Transparent;
                LayoutHomeNav.SetResourceReference(ForegroundProperty, "AppAccentText");
            }
            if (!ExperimentalLayout)
            {
                InspectorColumn.Width = new GridLength(0);
                LayoutInspector.Visibility = LayoutSidebarExtras.Visibility = Visibility.Collapsed;
                LayoutInspectorContent.Children.Clear();
                LayoutSidebarExtras.Children.Clear();
                if (customCornerArtwork != null) HoverBackdrop.ShowArtwork(customCornerArtwork, 0, 1);
            }
        }

        private double ResizeLayoutInspector(double available, double rail)
        {
            bool show = (IsWorkshop || IsPlayground) && ClientArea.ActualWidth >= 980 && available - rail >= (IsWorkshop ? 785 : 735);
            double width = show ? Math.Min(IsWorkshop ? 282 : 250, available * .245) : 0;
            if (InspectorColumn.Width.Value != width) InspectorColumn.Width = new GridLength(width);
            var visibility = show ? Visibility.Visible : Visibility.Collapsed;
            if (LayoutInspector.Visibility != visibility)
            {
                LayoutInspector.Visibility = visibility;
                if (show) RefreshLayoutDetails(force: true);
            }
            LayoutSidebarExtras.Visibility = !pinnedRailCompact && Body.ActualHeight >= 350 && (IsEditorial || IsWorkshop)
                ? Visibility.Visible : Visibility.Collapsed;
            LayoutHeaderNav.Visibility = (IsEditorial || IsPlayground || IsCinematic) && available >= (IsCinematic ? 1030 : 1250) ? Visibility.Visible : Visibility.Collapsed;
            WorkshopNavigation.Visibility = IsWorkshop && !pinnedRailCompact && Body.ActualHeight >= 420 ? Visibility.Visible : Visibility.Collapsed;
            if (IsEditorial || IsWorkshop) PinnedArea.MaxHeight = Math.Max(64, Body.ActualHeight * .5);
            return width;
        }

        private void ResizeWorkshopRows(double width)
        {
            double rowWidth = Math.Max(32, Math.Floor(width - 1));
            WorkshopHeader.Width = rowWidth;
            double height = Math.Max(52, preferences.Appearance.Height);
            SetLayoutResource("AppWorkshopSourceWidth", width >= 425 ? new GridLength(1, GridUnitType.Star) : new GridLength(0));
            SetLayoutResource("AppWorkshopDateWidth", width >= 620 ? new GridLength(1, GridUnitType.Star) : new GridLength(0));
            SetLayoutResource("AppWorkshopLaunchWidth", width >= 505 ? new GridLength(.6, GridUnitType.Star) : new GridLength(0));
            SetLayoutResource("AppWorkshopArtworkWidth", new GridLength(width >= 700 ? 124 : width >= 425 ? 86 : 52));
            if (tileDrag != null && visible.Count != 0 && (visible[0].Width != rowWidth || visible[0].Height != height)) EndTileDrag(false);
            Covers.HorizontalAlignment = HorizontalAlignment.Left;
            Covers.Width = width;
            foreach (Button tile in visible)
            {
                tile.Width = rowWidth;
                tile.Height = height;
            }
            if (easterEggTile != null) { easterEggTile.Width = rowWidth; easterEggTile.Height = height; }
        }

        private void ResizeEditorialGallery(double width)
        {
            double gap = preferences.Appearance.Gap;
            double quarter = Math.Floor(width / 4 - gap - 1);
            double third = Math.Floor(width / 3 - gap - 1);
            double firstHeight = Math.Min(330, Math.Max(200, width * .29));
            double followingHeight = Math.Min(290, Math.Max(180, width * .25));
            double heroWidth = quarter * 2 + gap;
            if (tileDrag != null && (visible[0].Width != heroWidth || visible[0].Height != firstHeight)) EndTileDrag(false);
            Covers.HorizontalAlignment = HorizontalAlignment.Left;
            Covers.Width = width;
            for (int i = 0; i < visible.Count; i++)
            {
                visible[i].Width = i == 0 ? heroWidth : i < 3 ? quarter : third;
                visible[i].Height = i < 3 ? firstHeight : followingHeight;
            }
            if (easterEggTile != null) { easterEggTile.Width = third; easterEggTile.Height = followingHeight; }
        }

        private void SetLayoutResource(string key, GridLength value)
        {
            if (!Equals(Resources[key], value)) Resources[key] = value;
        }

        private void WorkshopPlayClick(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            var button = (Button)sender;
            if (!(button.DataContext is Game game)) return;
            SelectInspectorGame(game);
            CloseTilePlayMenu();
            if (!massEditMode && CancelPendingLaunch(game)) return;
            if (!massEditMode && game.Settings.LaunchProfiles.Any())
                OpenInstanceChooser(game, button.TemplatedParent as Button);
            else Launch(game, button.TemplatedParent as Button);
        }

        private void SelectInspectorGame(Game game)
        {
            if (inspectedGameId == game.Id) return;
            inspectedGameId = game.Id;
            RefreshLayoutDetails(force: true);
        }

        private void WorkshopRowClick(object sender, RoutedEventArgs e)
        {
            if (ReferenceEquals(sender, e.OriginalSource) && ((Button)sender).DataContext is Game game)
                SelectInspectorGame(game);
        }

        private object ExperimentalPinFace(ArtworkBorder artwork, TextBlock label, LaunchSpinner spinner, Border tint)
        {
            artwork.CornerRadius = new CornerRadius(preferences.Appearance.ArtworkCorner);
            label.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
            label.FontWeight = IsEditorial ? FontWeights.Bold : FontWeights.SemiBold;
            if (IsCinematic) return new Grid { ClipToBounds = true, Children = { artwork, spinner, tint, new TileLaunchCue() } };
            if (IsPlayground)
            {
                var caption = new Border { VerticalAlignment = VerticalAlignment.Bottom, Padding = new Thickness(2, 3, 2, 3), Child = label };
                caption.SetResourceReference(Border.BackgroundProperty, "AppPanel");
                caption.SetResourceReference(VisibilityProperty, "AppPinnedLabelVisibility");
                label.Margin = new Thickness(2, 0, 2, 0);
                label.HorizontalAlignment = HorizontalAlignment.Center;
                return new Grid { ClipToBounds = true, Children = { artwork, caption, spinner, tint, new TileLaunchCue() } };
            }
            artwork.Width = 44;
            artwork.Margin = new Thickness(4, 4, 0, 4);
            artwork.HorizontalAlignment = HorizontalAlignment.Left;
            var body = new DockPanel();
            DockPanel.SetDock(artwork, Dock.Left);
            DockPanel.SetDock(spinner, Dock.Right);
            body.Children.Add(artwork);
            body.Children.Add(spinner);
            body.Children.Add(label);
            return new Grid { ClipToBounds = true, Children = { body, tint, new TileLaunchCue() } };
        }

        private GameActivity LayoutActivity(Game game)
        {
            return trackedActivity != null && trackedActivity.Games.TryGetValue(game.Id, out GameActivity stats) ? stats : null;
        }

        private void RefreshLayoutDetails(bool force = false)
        {
            if (!ExperimentalLayout || Covers == null) return;
            var games = visible.Select(tile => tile.DataContext).OfType<Game>().ToArray();
            var selected = games.FirstOrDefault(game => game.Id == inspectedGameId) ?? games.FirstOrDefault();
            inspectedGameId = selected?.Id;
            if (IsWorkshop || IsCinematic)
            {
                foreach (Button row in visible.Where(tile => tile.DataContext is Game))
                {
                    string tag = ((Game)row.DataContext).Id == inspectedGameId ? "Selected" : null;
                    if (!Equals(row.Tag, tag)) row.Tag = tag;
                }
            }

            if (IsCinematic)
            {
                if (force || !ReferenceEquals(CinematicHero.DataContext, selected)) BuildCinematicPreview(selected, games);
                else if (selected != null) CinematicHeroPlay.Content = selected.Playing ? "▶  Resume" : "▶  Play";
                return;
            }

            var recent = Games.Select(game => (Game: game, Stats: LayoutActivity(game)))
                .Where(entry => entry.Stats?.LastPlayed > 0).OrderByDescending(entry => entry.Stats.LastPlayed)
                .Take(4).ToArray();
            var selectedStats = selected == null ? null : LayoutActivity(selected);
            string key = preferences.CurrentLibraryLayout + "|" + selected?.Id + "|" + selectedStats?.Sessions?.Count + "|" +
                selectedStats?.LastPlayed + "|" + string.Join("|", recent.Select(entry => entry.Game.Id + "/" + entry.Stats.LastPlayed)) + "|" +
                string.Join("|", preferences.Groups.Select(group => group.Id + "/" + group.Name + "/" + group.Apps.Count));
            if (!force && key == layoutDetailsKey) return;
            layoutDetailsKey = key;
            LayoutSidebarExtras.Children.Clear();
            LayoutInspectorContent.Children.Clear();
            if (IsEditorial && recent.Length > 0)
            {
                LayoutSidebarExtras.Children.Add(LayoutSectionHeading("Recent sessions"));
                foreach (var entry in recent)
                {
                    var session = entry.Stats.Current ?? entry.Stats.Sessions?.LastOrDefault();
                    string description = entry.Game.LastPlayedText + (session == null ? "" : " · " + Game.FormatPlaytime(session.Duration));
                    LayoutSidebarExtras.Children.Add(LayoutRecentButton(entry.Game, description));
                }
            }
            else if (IsWorkshop && preferences.Groups.Count > 0)
            {
                LayoutSidebarExtras.Children.Add(LayoutSectionHeading("Groups"));
                foreach (var group in preferences.Groups.Take(5))
                {
                    var item = SmallButton(group.Name + "  ·  " + group.Apps.Count);
                    item.HorizontalContentAlignment = HorizontalAlignment.Left;
                    item.Margin = new Thickness(0, 0, 0, 4);
                    item.Click += delegate { ShowGroup(group); };
                    LayoutSidebarExtras.Children.Add(item);
                }
            }
            if ((IsWorkshop || IsPlayground) && selected != null)
                BuildLayoutInspector(selected, selectedStats, recent.Select(entry => entry.Game));
            else if (IsWorkshop || IsPlayground)
                LayoutInspectorContent.Children.Add(LayoutSectionHeading(IsWorkshop ? "Select an app" : "Up next"));
        }

        private TextBlock LayoutSectionHeading(string text)
        {
            var heading = new TextBlock { Text = text, FontSize = IsEditorial ? 18 : 16, FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 8, 0, 8), TextWrapping = TextWrapping.Wrap };
            heading.SetResourceReference(TextBlock.FontFamilyProperty, "AppDisplayFont");
            return heading;
        }

        private Button LayoutRecentButton(Game game, string detail)
        {
            var cover = LayoutCover(game, 32);
            cover.Width = 50;
            cover.Margin = new Thickness(0, 0, 8, 0);
            var title = new TextBlock { Text = game.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            var note = new TextBlock { Text = detail, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
            note.SetResourceReference(TextBlock.ForegroundProperty, "AppMuted");
            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, note } };
            var row = new DockPanel { Children = { cover, labels } };
            DockPanel.SetDock(cover, Dock.Left);
            var button = SmallButton("");
            button.Content = row;
            button.Padding = new Thickness(4);
            button.Margin = new Thickness(0, 0, 0, 4);
            button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            button.Click += delegate { Launch(game); };
            AutomationProperties.SetName(button, "Play " + game.Name);
            return button;
        }

        private ArtworkBorder LayoutCover(Game game, double height)
        {
            var picture = new ArtworkBorder { Height = height, CornerRadius = new CornerRadius(preferences.Appearance.ArtworkCorner),
                Fit = preferences.Appearance.Crop, ArtworkOpacity = preferences.Appearance.ArtworkOpacity };
            picture.SetBinding(ArtworkBorder.ArtworkProperty, new Binding(nameof(Game.Artwork)) { Source = game });
            picture.SetBinding(ArtworkBorder.PlacementProperty, new Binding(nameof(Game.ArtworkPlacement)) { Source = game });
            return picture;
        }

        private void BuildLayoutInspector(Game game, GameActivity stats, IEnumerable<Game> recent)
        {
            var content = LayoutInspectorContent.Children;
            if (IsPlayground)
            {
                BuildPlaygroundInspector(game, recent);
                return;
            }
            content.Add(LayoutCover(game, IsPlayground ? 194 : 122));
            var title = LayoutSectionHeading(game.Name);
            title.FontSize = IsPlayground ? 23 : 21;
            content.Add(title);
            var detail = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 9) };
            detail.SetResourceReference(TextBlock.ForegroundProperty, "AppMuted");
            detail.SetBinding(TextBlock.TextProperty, new Binding(nameof(Game.Statistics)) { Source = game });
            content.Add(detail);
            var play = SmallButton(game.Playing ? "Resume" : "▶  Play");
            play.SetResourceReference(BackgroundProperty, "AppAccent");
            play.SetResourceReference(BorderBrushProperty, "AppAccent");
            play.SetResourceReference(ForegroundProperty, "AppAccentInk");
            if (IsPlayground) { play.Background = new SolidColorBrush(Color.FromRgb(255, 147, 76)); play.Foreground = Brushes.Black; }
            play.Height = 38;
            play.Margin = new Thickness(0, 0, 0, 8);
            play.Click += delegate { Launch(game, tiles.TryGetValue(game.Id, out Button tile) ? tile : null); };
            content.Add(play);
            var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
            var edit = SmallButton("Edit");
            edit.Click += delegate { Edit(game); };
            var pin = SmallButton(preferences.Pins.Contains(game.Id) ? "Unpin" : "Pin");
            pin.Click += delegate { if (!preferences.Pins.Remove(game.Id)) preferences.Pins.Add(game.Id); CommitPreferences(); };
            pin.Margin = new Thickness(0, 0, 5, 5); edit.Margin = new Thickness(0, 0, 5, 5);
            actions.Children.Add(pin); actions.Children.Add(edit);
            if (!game.IsWebsite)
            {
                var instances = SmallButton("Instances ▾");
                instances.Margin = new Thickness(0, 0, 5, 5);
                instances.Click += delegate { ShowMenu(instances, null, TilePlayOptions(game, tiles.TryGetValue(game.Id, out Button tile) ? tile : null).ToArray()); };
                actions.Children.Add(instances);
            }
            content.Add(actions);
            if (IsWorkshop)
            {
                content.Add(LayoutSectionHeading("Session history"));
                var sessions = stats?.Sessions?.OrderByDescending(session => session.Start).Take(5).ToArray();
                if (sessions == null || sessions.Length == 0) content.Add(DeveloperNote("No recorded sessions yet."));
                else foreach (var session in sessions)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 3, 0, 5) };
                    var duration = new TextBlock { Text = Game.FormatPlaytime(session.Duration), FontWeight = FontWeights.Medium };
                    duration.SetResourceReference(TextBlock.ForegroundProperty, "AppAccentText");
                    DockPanel.SetDock(duration, Dock.Right);
                    row.Children.Add(duration);
                    row.Children.Add(new TextBlock { Text = new DateTime(session.Start, DateTimeKind.Utc).ToLocalTime().ToString("MMM d, yyyy"), TextTrimming = TextTrimming.CharacterEllipsis });
                    content.Add(row);
                }
                var history = SmallButton("View play history");
                history.Margin = new Thickness(0, 10, 0, 0);
                history.Click += delegate { OpenGamePlayHistory(game); };
                content.Add(history);
            }
            else
            {
                content.Add(LayoutSectionHeading("Recent"));
                foreach (Game item in recent.Take(3)) content.Add(LayoutRecentButton(item, item.PlaytimeText));
            }
        }

        private void BuildPlaygroundInspector(Game game, IEnumerable<Game> recent)
        {
            var content = LayoutInspectorContent.Children;
            content.Add(LayoutSectionHeading("Up next"));
            var picture = LayoutCover(game, 280);
            picture.CornerRadius = new CornerRadius(20);
            var gradient = new Border { CornerRadius = new CornerRadius(20), IsHitTestVisible = false,
                Background = new LinearGradientBrush(Color.FromArgb(0, 35, 21, 60), Color.FromArgb(245, 35, 21, 60), 90) };
            var title = new TextBlock { Text = game.Name, Foreground = Brushes.White, FontSize = 24, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap };
            var detail = new TextBlock { Foreground = Brushes.WhiteSmoke, FontSize = 12, Margin = new Thickness(0, 5, 0, 9) };
            detail.SetBinding(TextBlock.TextProperty, new Binding(nameof(Game.PlaytimeText)) { Source = game, StringFormat = "Continue · {0}" });
            var play = SmallButton(game.Playing ? "▶  Resume" : "▶  Play");
            play.Background = new SolidColorBrush(Color.FromRgb(255, 125, 50));
            play.Foreground = Brushes.White; play.BorderBrush = Brushes.Transparent; play.FontWeight = FontWeights.Bold; play.Height = 40;
            play.Click += delegate { Launch(game, tiles.TryGetValue(game.Id, out Button tile) ? tile : null); };
            var caption = new StackPanel { Margin = new Thickness(13), VerticalAlignment = VerticalAlignment.Bottom, Children = { title, detail, play } };
            content.Add(new Grid { Children = { picture, gradient, caption } });
            var actions = new WrapPanel { Margin = new Thickness(0, 6, 0, 6) };
            var pin = SmallButton(preferences.Pins.Contains(game.Id) ? "Unpin" : "Pin");
            pin.Click += delegate { if (!preferences.Pins.Remove(game.Id)) preferences.Pins.Add(game.Id); CommitPreferences(); };
            var edit = SmallButton("Edit"); edit.Click += delegate { Edit(game); };
            var instances = SmallButton("Instances ▾");
            instances.Visibility = game.IsWebsite ? Visibility.Collapsed : Visibility.Visible;
            instances.Click += delegate { ShowMenu(instances, null, TilePlayOptions(game, tiles.TryGetValue(game.Id, out Button tile) ? tile : null).ToArray()); };
            foreach (Button button in new[] { pin, edit, instances }) { button.Margin = new Thickness(0, 0, 4, 4); actions.Children.Add(button); }
            content.Add(actions);
            content.Add(LayoutSectionHeading("Recent"));
            var mini = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
            foreach (Game item in recent.Take(3))
            {
                var button = SmallButton(""); button.Padding = new Thickness(0); button.Margin = new Thickness(0, 0, 5, 0);
                button.Content = LayoutCover(item, 65); button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                button.ToolTip = item.Name; AutomationProperties.SetName(button, "Play " + item.Name);
                button.Click += delegate { Launch(item); }; mini.Children.Add(button);
            }
            content.Add(mini);
        }
    }
}
