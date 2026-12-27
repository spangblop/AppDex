using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace GameShelf
{
    public partial class QuickLaunchSettingsPane : UserControl
    {
        private const string TileDataFormat = "AppDex.QuickLaunch.Tile";

        private sealed class GameChoice
        {
            public Game Game { get; }
            public bool Included { get; set; }
            internal GameChoice(Game game) { Game = game; }
        }

        private readonly Game[] games;
        private readonly string[] pinnedIds;
        private readonly GameChoice[] choices;
        private HashSet<string> selectedIds;
        private List<string> tileOrder;
        private Game pressedTile;
        private Point pressPoint;
        private bool loading = true;
        internal event Action<QuickLaunchAppearance> Saved;

        internal QuickLaunchSettingsPane(QuickLaunchAppearance look, IEnumerable<Game> games, IEnumerable<string> pinnedIds)
        {
            this.games = games.ToArray();
            this.pinnedIds = pinnedIds.ToArray();
            choices = this.games.OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(game => new GameChoice(game)).ToArray();
            InitializeComponent();
            PopupWidth.Minimum = QuickLaunchAppearance.MinWidth;
            PopupWidth.Maximum = QuickLaunchAppearance.MaxWidth;
            VisibleRows.Minimum = QuickLaunchAppearance.MinRows;
            VisibleRows.Maximum = QuickLaunchAppearance.MaxRows;
            Radius.Minimum = QuickLaunchAppearance.MinRadius;
            Radius.Maximum = QuickLaunchAppearance.MaxRadius;

            PreviewPanel.Resources["QuickCanQuit"] = false;
            PreviewPanel.PinnedFilterButton.IsHitTestVisible = false;
            PreviewPanel.PinnedFilterButton.Focusable = false;
            PreviewPanel.RecentFilterButton.IsHitTestVisible = false;
            PreviewPanel.RecentFilterButton.Focusable = false;
            PreviewPanel.LaunchRequested += SelectPreviewTile;
            PreviewPanel.Results.PreviewMouseLeftButtonDown += ArmTileDrag;
            PreviewPanel.Results.PreviewMouseMove += BeginTileDrag;
            PreviewPanel.Results.PreviewDragOver += PreviewTileDrop;
            PreviewPanel.Results.PreviewDrop += DropTile;
            PreviewPanel.Results.PreviewKeyDown += ReorderFromKeyboard;
            SizeChanged += delegate { PreviewFrame.MaxHeight = Math.Min(220, Math.Max(42, ActualHeight * .44 - 30)); };
            LoadControls(look);
        }

        private void LoadControls(QuickLaunchAppearance look)
        {
            loading = true;
            PopupWidth.Value = look.Width;
            VisibleRows.Value = look.VisibleRows;
            Radius.Value = look.CornerRadius;
            DensityPicker.SelectedIndex = (int)look.Density;
            ThemePicker.SelectedIndex = (int)look.Theme;
            LayoutPicker.SelectedIndex = (int)look.Layout;
            TileColumnsPicker.SelectedIndex = look.TileColumns == 0 ? 0 : look.TileColumns - 1;
            ManualOrderPicker.SelectedIndex = look.ManualTileOrder ? 1 : 0;
            tileOrder = new List<string>(look.TileOrder);
            GameModePicker.SelectedIndex = look.RecentlyPlayedOnly ? 3 : look.PinnedGamesOnly ? 2 : look.SelectedGamesOnly ? 1 : 0;
            selectedIds = new HashSet<string>(look.SelectedGameIds, StringComparer.Ordinal);
            foreach (var choice in choices) choice.Included = selectedIds.Contains(choice.Game.Id);
            ArtworkToggle.IsChecked = !look.HideArtwork;
            loading = false;
            UpdatePreview(this, null);
            FilterGamePicker(this, null);
            UpdateGames(this, null);
        }

        private QuickLaunchAppearance ReadControls() => new QuickLaunchAppearance
        {
            Width = (int)PopupWidth.Value,
            VisibleRows = (int)VisibleRows.Value,
            CornerRadius = (int)Radius.Value,
            Density = (QuickLaunchDensity)DensityPicker.SelectedIndex,
            Theme = (QuickLaunchTheme)ThemePicker.SelectedIndex,
            Layout = (QuickLaunchLayout)LayoutPicker.SelectedIndex,
            TileColumns = TileColumnsPicker.SelectedIndex <= 0 ? 0 : TileColumnsPicker.SelectedIndex + 1,
            ManualTileOrder = ManualOrderPicker.SelectedIndex == 1,
            TileOrder = new List<string>(tileOrder),
            SelectedGamesOnly = GameModePicker.SelectedIndex == 1,
            PinnedGamesOnly = GameModePicker.SelectedIndex == 2,
            RecentlyPlayedOnly = GameModePicker.SelectedIndex == 3,
            SelectedGameIds = selectedIds.OrderBy(id => id, StringComparer.Ordinal).ToList(),
            HideArtwork = ArtworkToggle.IsChecked != true
        };

        private void UpdatePreview(object sender, RoutedEventArgs e)
        {
            if (loading) return;
            var look = ReadControls();
            PreviewPanel.Width = look.Width;
            PreviewPanel.ApplyLook(look, look.UsesManualOrder ? 230 : double.PositiveInfinity);
            bool arranging = look.UsesManualOrder;
            ManualOrderPicker.IsEnabled = !look.RecentlyPlayedOnly;
            ArrangeHint.Visibility = arranging ? Visibility.Visible : Visibility.Collapsed;
            PreviewFrame.IsHitTestVisible = arranging;
            KeyboardNavigation.SetTabNavigation(PreviewFrame, arranging ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);
            PreviewPanel.Results.AllowDrop = arranging;
            PreviewPanel.Resources["QuickGameCursor"] = arranging ? Cursors.SizeAll : Cursors.Hand;
            PreviewPanel.Query.IsEnabled = PreviewPanel.OpenAppDexButton.IsEnabled = PreviewPanel.CustomizeButton.IsEnabled = !arranging;
            if (arranging) PreviewPanel.KeyHint.Text = "Ctrl + arrow keys to move the selected tile";
        }

        private void UpdateLayout(object sender, RoutedEventArgs e)
        {
            UpdatePreview(sender, e);
            UpdateGames(sender, e);
        }

        private void FilterGamePicker(object sender, TextChangedEventArgs e)
        {
            if (loading) return;
            string[] terms = GameSearch.Tokens(GamePickerQuery.Text);
            var matchingChoices = choices.Where(choice => choice.Game.SearchScore(terms) >= 0).ToArray();
            GamePicker.ItemsSource = matchingChoices;
            PickerBorder.Visibility = matchingChoices.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            GamePickerEmpty.Text = choices.Length == 0 ? "Your library is empty" : "No matching games";
            GamePickerEmpty.Visibility = matchingChoices.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ToggleGame(object sender, RoutedEventArgs e)
        {
            var toggle = (CheckBox)sender;
            if (!(toggle.DataContext is GameChoice choice)) return;
            choice.Included = toggle.IsChecked == true;
            if (choice.Included) selectedIds.Add(choice.Game.Id);
            else selectedIds.Remove(choice.Game.Id);
            UpdateGames(sender, e);
        }

        private void UpdateGames(object sender, RoutedEventArgs e)
        {
            if (loading) return;
            var look = ReadControls();
            if (ReferenceEquals(sender, GameModePicker)) UpdatePreview(sender, e);
            if (look.UsesManualOrder && tileOrder.Count == 0)
            {
                tileOrder.AddRange(AutomaticOrder(games).Select(game => game.Id));
                look.TileOrder = tileOrder;
            }
            PreviewPanel.PinnedFilterButton.IsChecked = look.PinnedGamesOnly;
            PreviewPanel.RecentFilterButton.IsChecked = look.RecentlyPlayedOnly;
            var visible = look.VisibleGames(games, pinnedIds);
            var examples = look.RecentlyPlayedOnly ? visible.Take(QuickLaunchAppearance.MaxRows).ToArray() :
                look.UsesManualOrder ? look.OrderTiles(visible).ToArray() :
                AutomaticOrder(visible).Take(QuickLaunchAppearance.MaxRows).ToArray();
            if (games.Length == 0 && !look.SelectedGamesOnly && !look.PinnedGamesOnly && !look.RecentlyPlayedOnly)
            {
                var artwork = Game.CustomBackdrop();
                PreviewPanel.Results.ItemsSource = new[]
                {
                    new { Name = "Sample game", SourceStatus = "Steam", Artwork = artwork, ArtworkPlacement = (ArtworkPlacement?)null, Playing = false, LiveSession = "" },
                    new { Name = "Another app", SourceStatus = "Windows", Artwork = artwork, ArtworkPlacement = (ArtworkPlacement?)null, Playing = false, LiveSession = "" }
                };
            }
            else PreviewPanel.Results.ItemsSource = examples;
            bool empty = PreviewPanel.Results.Items.Count == 0;
            PreviewPanel.Results.SelectedIndex = empty ? -1 : 0;
            PreviewPanel.NoResults.Text = look.RecentlyPlayedOnly ? "Recently played apps will appear here." :
                look.PinnedGamesOnly ? "Pin apps from the library to show them here." : "Choose games to show in Quick Launch.";
            PreviewPanel.NoResults.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            SelectedCount.Text = choices.Count(choice => choice.Included) + " selected";
        }

        private static IOrderedEnumerable<Game> AutomaticOrder(IEnumerable<Game> items) =>
            items.OrderByDescending(game => game.Playing).ThenByDescending(game => game.Launches)
                .ThenBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase);

        private void SelectPreviewTile(object sender, RoutedEventArgs e)
        {
            var tile = (Button)sender;
            if (tile.DataContext is Game game) PreviewPanel.Results.SelectedItem = game;
        }

        private Game TileAt(DependencyObject element)
        {
            var results = PreviewPanel.Results;
            return element == null ? null : (ItemsControl.ContainerFromElement(results, element) as ListBoxItem)?.Content as Game;
        }

        private void ArmTileDrag(object sender, MouseButtonEventArgs e)
        {
            if (!PreviewPanel.Results.AllowDrop) return;
            pressedTile = TileAt(e.OriginalSource as DependencyObject);
            pressPoint = e.GetPosition(this);
        }

        private void BeginTileDrag(object sender, MouseEventArgs e)
        {
            if (e.LeftButton != MouseButtonState.Pressed) { pressedTile = null; return; }
            if (pressedTile == null) return;
            Vector moved = e.GetPosition(this) - pressPoint;
            if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
            var game = pressedTile;
            pressedTile = null;
            var results = PreviewPanel.Results;
            DragDrop.DoDragDrop(results, new DataObject(TileDataFormat, game.Id), DragDropEffects.Move);
            e.Handled = true;
            results.SelectedItem = game;
            results.ScrollIntoView(game);
        }

        private void PreviewTileDrop(object sender, DragEventArgs e)
        {
            if (!e.Data.GetDataPresent(TileDataFormat)) return;
            var results = PreviewPanel.Results;
            var target = TileAt(e.OriginalSource as DependencyObject);
            e.Effects = target == null ? DragDropEffects.None : DragDropEffects.Move;
            e.Handled = true;
            if (target != null) results.SelectedItem = target;
            double y = e.GetPosition(results).Y;
            if (!(results.Template.FindName("ResultsScroll", results) is ScrollViewer scroll)) return;
            if (y <= 16) scroll.LineUp();
            else if (y >= results.ActualHeight - 16) scroll.LineDown();
        }

        private void DropTile(object sender, DragEventArgs e)
        {
            if (!(e.Data.GetData(TileDataFormat) is string id)) return;
            var target = TileAt(e.OriginalSource as DependencyObject);
            e.Effects = target != null && MoveTile(id, target.Id) ? DragDropEffects.Move : DragDropEffects.None;
            e.Handled = true;
        }

        private bool MoveTile(string id, string targetId)
        {
            if (!PreviewPanel.Results.AllowDrop || id == targetId) return false;
            var order = ReadControls().OrderTiles(games).Select(game => game.Id).ToList();
            int from = order.IndexOf(id);
            int to = order.IndexOf(targetId);
            if (from < 0 || to < 0) return false;
            order.RemoveAt(from);
            order.Insert(to, id);
            tileOrder = order.Concat(tileOrder.Except(order, StringComparer.Ordinal)).ToList();
            UpdateGames(this, null);
            var results = PreviewPanel.Results;
            results.SelectedItem = games.First(game => game.Id == id);
            results.ScrollIntoView(results.SelectedItem);
            return true;
        }

        private void ReorderFromKeyboard(object sender, KeyEventArgs e)
        {
            var results = PreviewPanel.Results;
            if (!results.AllowDrop || Keyboard.Modifiers != ModifierKeys.Control) return;
            var game = TileAt(e.OriginalSource as DependencyObject) ?? results.SelectedItem as Game;
            if (game == null) return;
            int step;
            switch (e.Key)
            {
                case Key.Left: step = -1; break;
                case Key.Right: step = 1; break;
                case Key.Up: step = -PreviewPanel.Columns; break;
                case Key.Down: step = PreviewPanel.Columns; break;
                default: return;
            }
            int destination = results.Items.IndexOf(game) + step;
            if (destination < 0 || destination >= results.Items.Count) return;
            e.Handled = MoveTile(game.Id, ((Game)results.Items[destination]).Id);
            if (e.Handled)
            {
                results.UpdateLayout();
                (results.ItemContainerGenerator.ContainerFromItem(game) as ListBoxItem)?.Focus();
            }
        }

        private void Reset(object sender, RoutedEventArgs e) => LoadControls(new QuickLaunchAppearance());

        private void Save(object sender, RoutedEventArgs e) => Saved?.Invoke(ReadControls());
    }
}
