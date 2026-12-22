using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private bool IsCinematic => preferences.CurrentLibraryLayout == LibraryLayout.Cinematic;
        private bool cinematicSurface;

        private static void DetachLayoutElement(FrameworkElement element)
        {
            if (element.Parent is Panel panel) panel.Children.Remove(element);
            else if (element.Parent is ContentControl content && ReferenceEquals(content.Content, element)) content.Content = null;
        }

        private static void MoveLayoutElement(FrameworkElement element, Panel destination, int index = -1)
        {
            if (ReferenceEquals(element.Parent, destination)) return;
            DetachLayoutElement(element);
            if (index < 0) destination.Children.Add(element);
            else destination.Children.Insert(Math.Min(index, destination.Children.Count), element);
        }

        private void ConfigureCinematicSurface()
        {
            if (cinematicSurface != IsCinematic)
            {
                cinematicSurface = IsCinematic;
                if (IsCinematic)
                {
                    MoveLayoutElement(PinnedArea, CinematicPinHost);
                    Pinned.Orientation = Orientation.Horizontal;
                    PinnedArea.MaxHeight = 44;
                    PinnedScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
                    PinnedScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                    LibraryScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
                    LibraryScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Disabled;
                    LibraryScroll.Margin = new Thickness(36, 0, 36, 0);
                }
                else
                {
                    MoveLayoutElement(PinnedArea, PinnedRailPanel, PinnedRailPanel.LastChildFill ? 2 : 1);
                    Pinned.Orientation = Orientation.Vertical;
                    PinnedArea.MaxHeight = double.PositiveInfinity;
                    PinnedScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                    PinnedScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                    PinnedScroll.ScrollToHorizontalOffset(0);
                    LibraryScroll.HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
                    LibraryScroll.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                    LibraryScroll.ScrollToHorizontalOffset(0);
                    LibraryScroll.Margin = new Thickness(0);
                    CinematicHero.DataContext = null;
                    CinematicQueue.Children.Clear();
                }
            }
            CinematicStage.Visibility = IsCinematic ? Visibility.Visible : Visibility.Collapsed;
            CinematicShelfPrevious.Visibility = CinematicShelfNext.Visibility = IsCinematic ? Visibility.Visible : Visibility.Collapsed;
            LibraryScrollFades.Visibility = IsCinematic ? Visibility.Collapsed : Visibility.Visible;
            if (!ExperimentalLayout)
            {
                MoveLayoutElement(ToolsButton, HeaderControls, 0);
                MoveLayoutElement(DiceButton, HeaderControls, 1);
                ToolsButton.Margin = new Thickness(0, 0, 7, 0);
                DiceButton.Margin = new Thickness(0, 0, 12, 0);
            }
            else if (IsCinematic || IsWorkshop)
            {
                MoveLayoutElement(ToolsButton, LibraryToolbar);
                MoveLayoutElement(DiceButton, LibraryToolbar);
                ToolsButton.Margin = new Thickness(9, 0, 0, 0);
                DiceButton.Margin = new Thickness(7, 0, 0, 0);
            }
            else
            {
                MoveLayoutElement(DiceButton, LibraryTitleRow, 1);
                MoveLayoutElement(ToolsButton, LibraryTitleRow, 2);
                ToolsButton.Margin = new Thickness(9, 0, 0, 0);
                DiceButton.Margin = new Thickness(7, 0, 0, 0);
            }
            if (IsCinematic || IsWorkshop) MoveLayoutElement(MassEditDone, LibraryToolbar);
            else MoveLayoutElement(MassEditDone, LibraryTitleRow, LibraryTitleRow.Children.IndexOf(CountText));
            if (HeaderBar.Child is FrameworkElement header) UpdateHeaderLayout(header.ActualWidth);
            LibraryTitleRow.Visibility = (IsCinematic || IsWorkshop) && ActiveGroup == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void ArrangeExperimentalControls(double available, double workspace)
        {
            bool wideHeader = (IsCinematic || IsPlayground) && available >= 1260 && ClientArea.ActualWidth >= 1100;
            bool editorialHeading = IsEditorial && workspace >= 800;
            HeaderSearchHost.Visibility = wideHeader ? Visibility.Visible : Visibility.Collapsed;
            if (wideHeader)
            {
                MoveLayoutElement(SearchField, HeaderSearchHost);
                SearchField.Width = Math.Min(310, Math.Max(185, available * .21));
                SearchField.Margin = new Thickness(0, 0, 0, 0);
            }
            else if (editorialHeading)
            {
                MoveLayoutElement(SearchField, LayoutHeadingActions, 0);
                SearchField.Width = Math.Min(320, Math.Max(180, workspace * .26));
                SearchField.Margin = new Thickness(0, 0, 8, 0);
            }
            else
            {
                MoveLayoutElement(SearchField, LibraryToolbar, 0);
                SearchField.Width = Math.Min(preferences.Appearance.SearchWidth, workspace);
                SearchField.Margin = new Thickness(0, 0, 7, 5);
            }
            MoveLayoutElement(AddGameButton, editorialHeading ? LayoutHeadingActions : LibraryToolbar);
            AddGameButton.Margin = editorialHeading ? new Thickness(0) : new Thickness(0, 0, 0, 5);

            if (IsCinematic && wideHeader)
            {
                if (!ReferenceEquals(LibraryToolbar.Parent, CinematicToolbarHost))
                {
                    DetachLayoutElement(LibraryToolbar);
                    CinematicToolbarHost.Content = LibraryToolbar;
                }
                LibraryToolbar.Margin = new Thickness(6, 3, 0, 0);
            }
            else if (IsPlayground && wideHeader && workspace >= 790)
            {
                MoveLayoutElement(LibraryToolbar, LayoutHeadingActions);
                LibraryToolbar.Margin = new Thickness(8, 0, 0, 0);
            }
            else
            {
                MoveLayoutElement(LibraryToolbar, ShowLibraryTitle ? (Panel)LibraryArea : LibraryTitleRow);
                LibraryToolbar.Margin = ShowLibraryTitle ? new Thickness(0, 0, 0, 8) : new Thickness(0);
                LibraryTitleRow.Margin = new Thickness(0, 0, 0, ShowLibraryTitle ? 10 : 5);
            }
            LayoutHeadingActions.Visibility = LayoutHeadingActions.Children.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            LayoutSettingsNav.Visibility = IsCinematic ? Visibility.Collapsed : Visibility.Visible;
            CinematicQuickHint.Visibility = available >= 1250 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ResizeCinematicSurface(double available)
        {
            if (!IsCinematic) return;
            bool showQueue = ClientArea.ActualWidth >= 780;
            CinematicQueueColumn.Width = new GridLength(showQueue ? Math.Min(355, available * .25) : 0);
            CinematicQueueScroll.Visibility = showQueue ? Visibility.Visible : Visibility.Collapsed;
            CinematicHero.Margin = showQueue ? new Thickness(0, 0, 9, 0) : new Thickness(0);
            double bodyHeight = Body.ActualHeight > 0 ? Body.ActualHeight : 550;
            CinematicHeroGrid.Height = Math.Max(138, Math.Min(510, bodyHeight * (ClientArea.ActualHeight < 600 ? .37 : .49)));
            double size = Math.Max(22, Math.Min(43, CinematicHeroGrid.Height * .12));
            CinematicHeroTitle.FontSize = size;
            CinematicHeroPlay.Width = ClientArea.ActualWidth < 750 ? 120 : 190;
            CinematicHeroCaption.Margin = new Thickness(ClientArea.ActualWidth >= 1000 ? 40 : 24, 0, 18, ClientArea.ActualHeight < 600 ? 10 : 20);
            foreach (Border row in CinematicQueue.Children.OfType<Border>()) row.Height = Math.Max(42, (CinematicHeroGrid.Height - 29) / 5);
        }

        private void ResizeCinematicShelf(double viewport)
        {
            var look = preferences.Appearance;
            double gap = look.Gap;
            double availableHeight = LibraryScroll.ViewportHeight > 0 ? LibraryScroll.ViewportHeight - gap - Covers.Margin.Top - Covers.Margin.Bottom - 3 : 250;
            int columns = viewport >= 1150 ? 5 : viewport >= 900 ? 4 : viewport >= 620 ? 3 : 2;
            double width = Math.Max(65, Math.Min(look.MaximumWidth, Math.Floor(viewport / columns - gap)));
            double height = Math.Max(54, Math.Min(width * look.Height / Math.Max(look.Width, 1), availableHeight));
            double shelfWidth = Math.Max(viewport, visible.Count * (width + gap) + (easterEggTile == null ? 0 : width + gap) + 1);
            if (tileDrag != null && visible.Count > 0 && (visible[0].Width != width || visible[0].Height != height)) EndTileDrag(false);
            Covers.HorizontalAlignment = HorizontalAlignment.Left;
            Covers.Width = shelfWidth;
            foreach (Button tile in visible) { tile.Width = width; tile.Height = height; }
            if (easterEggTile != null) { easterEggTile.Width = width; easterEggTile.Height = height; }
        }

        private void BuildCinematicPreview(Game selected, Game[] games)
        {
            CinematicHeroGrid.Visibility = selected == null ? Visibility.Collapsed : Visibility.Visible;
            if (selected == null) { CinematicHero.DataContext = null; CinematicQueue.Children.Clear(); return; }
            if (!ReferenceEquals(CinematicHero.DataContext, selected))
            {
                CinematicHero.DataContext = selected;
                var animation = new DoubleAnimation(.25, 1, TimeSpan.FromMilliseconds(270 * preferences.Appearance.Motion)) { EasingFunction = new QuadraticEase() };
                CinematicHeroArtwork.BeginAnimation(OpacityProperty, animation);
            }
            CinematicHeroPlay.Content = selected.Playing ? "▶  Resume" : "▶  Play";
            CinematicHeroInstances.Visibility = selected.IsWebsite ? Visibility.Collapsed : Visibility.Visible;
            CinematicQueue.Children.Clear();
            var queue = games.Take(5).ToList();
            if (!queue.Contains(selected)) { queue.Insert(0, selected); if (queue.Count > 5) queue.RemoveAt(5); }
            foreach (Game game in queue)
            {
                bool active = ReferenceEquals(game, selected);
                var image = LayoutCover(game, double.NaN);
                image.Width = 92;
                image.Margin = new Thickness(3, 3, 8, 3);
                var title = new TextBlock { Text = game.Name, FontWeight = FontWeights.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis };
                title.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
                var note = new TextBlock { Foreground = Brushes.LightSteelBlue, FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis };
                note.SetBinding(TextBlock.TextProperty, new Binding(nameof(Game.PlaytimeText)) { Source = game, StringFormat = "⌚  {0} played" });
                var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { title, note } };
                var content = new DockPanel { Children = { image, labels } };
                DockPanel.SetDock(image, Dock.Left);
                var select = SmallButton("");
                select.Background = Brushes.Transparent; select.BorderBrush = Brushes.Transparent;
                select.Padding = new Thickness(0); select.Content = content;
                select.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                select.VerticalContentAlignment = VerticalAlignment.Stretch;
                select.Click += delegate { SelectInspectorGame(game); };
                AutomationProperties.SetName(select, "Preview " + game.Name);
                var play = SmallButton("▶");
                play.Width = 32; play.Margin = new Thickness(0, 0, 5, 0); play.VerticalAlignment = VerticalAlignment.Center;
                play.Background = Brushes.Transparent; play.BorderBrush = Brushes.Transparent;
                play.SetResourceReference(ForegroundProperty, "AppAccentText");
                play.Click += delegate { SelectInspectorGame(game); Launch(game, tiles.TryGetValue(game.Id, out Button tile) ? tile : null); };
                DockPanel.SetDock(play, Dock.Right);
                var row = new Border { Height = Math.Max(42, (CinematicHeroGrid.Height - 29) / 5), CornerRadius = new CornerRadius(11),
                    BorderThickness = new Thickness(active ? 2 : 1), Margin = new Thickness(0, 0, 0, 5), Child = new DockPanel { Children = { play, select } } };
                row.SetResourceReference(Border.BackgroundProperty, active ? "AppControl" : "AppPanel");
                row.SetResourceReference(Border.BorderBrushProperty, active ? "AppAccent" : "AppPanel");
                CinematicQueue.Children.Add(row);
            }
        }

        private void CinematicHeroPlayClick(object sender, RoutedEventArgs e)
        {
            if (CinematicHero.DataContext is Game game) Launch(game, tiles.TryGetValue(game.Id, out Button tile) ? tile : null);
        }

        private void CinematicHeroInstancesClick(object sender, RoutedEventArgs e)
        {
            if (CinematicHero.DataContext is Game game && !CancelPendingLaunch(game))
                OpenInstanceChooser(game, tiles.TryGetValue(game.Id, out Button tile) ? tile : null);
        }

        private void CinematicShelfPreviousClick(object sender, RoutedEventArgs e) => LibraryScroll.ScrollByHorizontal(-LibraryScroll.ViewportWidth * .83);
        private void CinematicShelfNextClick(object sender, RoutedEventArgs e) => LibraryScroll.ScrollByHorizontal(LibraryScroll.ViewportWidth * .83);
    }
}
