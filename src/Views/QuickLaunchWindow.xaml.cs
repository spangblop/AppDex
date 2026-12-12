using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace GameShelf
{
    public partial class QuickLaunchWindow : Window
    {
        private Game[] library = Array.Empty<Game>();
        private readonly Action<Game> launch;
        private readonly Action openAppDex;
        private readonly Action customize;
        private readonly Func<Game, Task<bool>> quit;
        private readonly bool manualOrder;
        private readonly QuickLaunchAppearance appearance;
        private Size preparedWorkArea;
        private double preparedBodySize;
        private const double EntranceTravel = 14;
        private const int EntranceDuration = 240;
        private const double EntranceOpacity = .72;
        private readonly TranslateTransform entrance = new TranslateTransform();
        private TimeSpan? firstEntranceFrame;
        private bool closing, hiding, keepWarm, resultsDirty;
        private int presentation;

        internal QuickLaunchWindow(IEnumerable<Game> library, Action<Game> launch, Action openAppDex,
            Action customize, QuickLaunchAppearance appearance, Func<Game, Task<bool>> quit)
        {
            this.appearance = appearance;
            manualOrder = appearance.UsesManualOrder;
            this.launch = launch;
            this.openAppDex = openAppDex;
            this.customize = customize;
            this.quit = quit;
            InitializeComponent();
            Launcher.DeferArtwork = true;
            ApplyLayout();
            Launcher.Query.TextChanged += Search;
            Launcher.OpenAppDexButton.Click += delegate { OpenLibrary(openAppDex); };
            Launcher.CustomizeButton.Click += delegate { OpenLibrary(customize); };
            Launcher.LaunchRequested += LaunchResult;
            Launcher.QuitRequested += QuitResult;
            Launcher.AddHandler(Mouse.PreviewMouseDownOutsideCapturedElementEvent,
                new MouseButtonEventHandler(DismissOutsideClick));
            Launcher.AddHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler(RefreshClickCapture), true);
            UpdateLibrary(library, appearance);
            if (resultsDirty || this.library.Length == 0) RefreshResults(false);
            EntranceSurface.Margin = new Thickness(0, 0, 0, EntranceTravel);
            EntranceSurface.RenderTransform = entrance;
            IsVisibleChanged += VisibilityChanged;
            Activated += RefreshClickCapture;
            Closing += delegate
            {
                closing = true;
                if (Mouse.Captured == Launcher) Launcher.ReleaseMouseCapture();
            };
            Closed += delegate { foreach (var game in this.library) game.PropertyChanged -= GameChanged; };
        }

        internal void Prepare(bool prewarm)
        {
            keepWarm = true;
            Launcher.UsePreloadedArtwork = true;
            Launcher.Resources["QuickCoverInitialTag"] = "Show artwork";
            if (!prewarm) return;
            new WindowInteropHelper(this).EnsureHandle();
            Launcher.Measure(new Size(Width, double.PositiveInfinity));
            Launcher.Arrange(new Rect(0, 0, Width, Launcher.DesiredSize.Height));
        }

        private void ApplyLayout()
        {
            var area = SystemParameters.WorkArea.Size;
            double size = Launcher.FontSize;
            if (area == preparedWorkArea && size == preparedBodySize) return;
            preparedWorkArea = area;
            preparedBodySize = size;
            Width = Math.Min(appearance.Width, area.Width);
            Launcher.ApplyLook(appearance, Math.Max(110, area.Height - 176), Width);
        }

        internal void Present()
        {
            ApplyLayout();
            if (Launcher.Query.Text.Length != 0) Launcher.Query.Clear();
            else if (resultsDirty) RefreshResults(false);
            else if (Launcher.Results.Items.Count > 0 && Launcher.Results.SelectedIndex != 0)
            {
                Launcher.Results.SelectedIndex = 0;
                Launcher.Results.ScrollIntoView(Launcher.Results.SelectedItem);
            }
            if (Launcher.Results.Template?.FindName("ResultsScroll", Launcher.Results) is ScrollViewer scroll && scroll.VerticalOffset > 0)
                scroll.ScrollToTop();
            Launcher.QuitStatus.Visibility = Visibility.Collapsed;
            Show();
            if (IsVisible) Activate();
        }

        internal void Dismiss()
        {
            if (!IsVisible || closing || hiding) return;
            if (!keepWarm) { Close(); return; }
            hiding = true;
            try { Hide(); }
            finally { hiding = false; }
        }

        internal void UpdateLibrary(IEnumerable<Game> games, QuickLaunchAppearance appearance)
        {
            var matching = appearance.VisibleGames(games);
            var next = (manualOrder ? appearance.OrderTiles(matching) : matching).ToArray();
            Launcher.NoResults.Text = appearance.SelectedGamesOnly && next.Length == 0
                ? "Choose which games to show in Customize." : "No matching apps";
            if (library.SequenceEqual(next)) return;
            foreach (var game in library) game.PropertyChanged -= GameChanged;
            library = next;
            foreach (var game in library) game.PropertyChanged += GameChanged;
            QueueResultsRefresh();
        }

        private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            int shown = ++presentation;
            ResetEntrance();
            if (!IsVisible)
            {
                if (Mouse.Captured == Launcher) Launcher.ReleaseMouseCapture();
                return;
            }
            if (UiMotion.Speed(Launcher) > 0)
            {
                entrance.Y = EntranceTravel;
                EntranceSurface.Opacity = EntranceOpacity;
                Launcher.CacheMode = new BitmapCache { SnapsToDevicePixels = false };
                Launcher.PauseCoverLoading(true);
                CompositionTarget.Rendering += StartEntranceAfterLayout;
            }
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (IsVisible && !closing && shown == presentation) Launcher.Query.Focus();
            }));
        }

        private void StartEntranceAfterLayout(object sender, EventArgs e)
        {
            var frame = ((RenderingEventArgs)e).RenderingTime;
            if (!firstEntranceFrame.HasValue)
            {
                // Present the laid-out panel at its starting position before advancing the animation clock.
                firstEntranceFrame = frame;
                return;
            }
            if (frame == firstEntranceFrame.Value) return;
            CompositionTarget.Rendering -= StartEntranceAfterLayout;

            double motion = UiMotion.Speed(Launcher);
            if (motion <= 0 || !IsVisible)
            {
                ResetEntrance();
                return;
            }
            int shown = presentation;
            var duration = TimeSpan.FromMilliseconds(EntranceDuration * motion);
            var ease = new SineEase { EasingMode = EasingMode.EaseOut };
            var slide = new DoubleAnimation(EntranceTravel, 0, duration) { EasingFunction = ease };
            var fade = new DoubleAnimation(EntranceOpacity, 1, duration) { EasingFunction = ease };
            fade.Completed += delegate
            {
                if (shown == presentation) ResetEntrance();
            };
            entrance.BeginAnimation(TranslateTransform.YProperty, slide);
            EntranceSurface.BeginAnimation(OpacityProperty, fade);
        }

        private void ResetEntrance()
        {
            CompositionTarget.Rendering -= StartEntranceAfterLayout;
            firstEntranceFrame = null;
            entrance.BeginAnimation(TranslateTransform.YProperty, null);
            EntranceSurface.BeginAnimation(OpacityProperty, null);
            entrance.Y = 0;
            EntranceSurface.Opacity = 1;
            Launcher.CacheMode = null;
            Launcher.PauseCoverLoading(false);
        }

        private void Search(object sender, TextChangedEventArgs e)
        {
            RefreshResults(false);
        }

        private void GameChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(Game.Artwork) && keepWarm) Launcher.QueueVisibleCover();
            if (e.PropertyName == nameof(Game.Name) || !manualOrder &&
                (e.PropertyName == nameof(Game.Playing) || e.PropertyName == nameof(Game.Launches)))
                QueueResultsRefresh();
        }

        private void QueueResultsRefresh()
        {
            if (resultsDirty) return;
            resultsDirty = true;
            if (!IsVisible) return;
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
            {
                if (IsVisible && resultsDirty) RefreshResults(true);
            }));
        }

        private void RefreshResults(bool keepSelection)
        {
            if (closing) return;
            resultsDirty = false;
            var selected = keepSelection ? Launcher.Results.SelectedItem as Game : null;
            string query = Launcher.Query.Text.Trim();
            string[] terms = GameSearch.Tokens(query);
            var ranked = library.Select(game => new { Game = game, Score = game.SearchScore(terms) }).Where(item => item.Score >= 0)
                .OrderByDescending(item => !manualOrder && item.Game.Playing)
                .ThenByDescending(item => string.Equals(item.Game.Name, query, StringComparison.CurrentCultureIgnoreCase))
                .ThenByDescending(item => item.Score);
            var matches = (manualOrder ? ranked : ranked.ThenByDescending(item => item.Game.Launches)
                .ThenBy(item => item.Game.Name, StringComparer.CurrentCultureIgnoreCase)).Select(item => item.Game).ToArray();
            Launcher.Results.ItemsSource = matches;
            Launcher.Results.SelectedIndex = matches.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(matches, selected));
            if (Launcher.Results.SelectedItem != null) Launcher.Results.ScrollIntoView(Launcher.Results.SelectedItem);
            Launcher.NoResults.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        }

        private void HandleKeys(object sender, KeyEventArgs e)
        {
            switch (e.Key)
            {
                case Key.Escape: Dismiss(); break;
                case Key.Enter:
                    if (Keyboard.FocusedElement is Button && !Launcher.OpenAppDexButton.IsKeyboardFocused &&
                        !Launcher.CustomizeButton.IsKeyboardFocused) return;
                    ActivateSelection();
                    break;
                case Key.Up:
                case Key.Down:
                    MoveSelection(e.Key == Key.Down ? Launcher.Columns : -Launcher.Columns);
                    break;
                case Key.Left:
                case Key.Right:
                    if (Launcher.Columns == 1 || (!Launcher.Results.IsKeyboardFocusWithin &&
                        !(Launcher.Query.IsKeyboardFocused && Launcher.Query.Text.Length == 0))) return;
                    MoveHorizontal(e.Key == Key.Right ? 1 : -1);
                    break;
                default: return;
            }
            e.Handled = true;
        }

        internal void HandleController(ControllerCommand command)
        {
            if (command == ControllerCommand.Up) MoveSelection(-Launcher.Columns);
            else if (command == ControllerCommand.Down) MoveSelection(Launcher.Columns);
            else if (command == ControllerCommand.Right)
            {
                if (Launcher.CustomizeButton.IsKeyboardFocused) Launcher.OpenAppDexButton.Focus();
                else if (!Launcher.OpenAppDexButton.IsKeyboardFocused && !MoveHorizontal(1)) Launcher.CustomizeButton.Focus();
            }
            else if (command == ControllerCommand.Left)
            {
                if (Launcher.OpenAppDexButton.IsKeyboardFocused) Launcher.CustomizeButton.Focus();
                else if (Launcher.CustomizeButton.IsKeyboardFocused) Launcher.Query.Focus();
                else MoveHorizontal(-1);
            }
            else if (command == ControllerCommand.Select) ActivateSelection();
            else if (command == ControllerCommand.Back || command == ControllerCommand.Search) Dismiss();
        }

        private bool MoveHorizontal(int step)
        {
            int index = Launcher.Results.SelectedIndex;
            int column = index % Launcher.Columns;
            if (index < 0 || column + step < 0 || column + step >= Launcher.Columns ||
                index + step >= Launcher.Results.Items.Count) return false;
            MoveSelection(step);
            return true;
        }

        private void MoveSelection(int step)
        {
            if (Launcher.OpenAppDexButton.IsKeyboardFocused || Launcher.CustomizeButton.IsKeyboardFocused) Launcher.Query.Focus();
            var results = Launcher.Results;
            if (results.Items.Count == 0) return;
            int next = Math.Max(0, Math.Min(results.SelectedIndex + step, results.Items.Count - 1));
            results.SelectedIndex = next;
            results.ScrollIntoView(results.SelectedItem);
            if (results.IsKeyboardFocusWithin && results.ItemContainerGenerator.ContainerFromIndex(next) is ListBoxItem item)
                item.Focus();
        }

        private void LaunchResult(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            LaunchGame((sender as Button)?.DataContext as Game);
        }

        private async void QuitResult(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            var button = (Button)sender;
            if (closing || quit == null || !(button.DataContext is Game game) || !game.Playing) return;
            int shown = presentation;
            button.IsEnabled = false;
            try
            {
                bool requested = await quit(game);
                if (shown == presentation)
                    ShowQuitStatus(requested ? "Asked " + game.Name + " to close." : "Couldn't find a running window for " + game.Name + ".", !requested);
            }
            catch (Exception error)
            {
                if (shown == presentation) ShowQuitStatus("Couldn't close " + game.Name + ". " + error.Message, true);
            }
            finally { if (!closing) button.IsEnabled = true; }
        }

        private void ShowQuitStatus(string message, bool error)
        {
            if (closing) return;
            Launcher.QuitStatus.SetResourceReference(TextBlock.ForegroundProperty, error ? "AppDanger" : "AppMuted");
            Launcher.QuitStatus.Text = message;
            Launcher.QuitStatus.Visibility = Visibility.Visible;
        }
        private void LaunchGame(Game game)
        {
            if (game == null || closing) return;
            Dismiss();
            launch(game);
        }

        private void ActivateSelection()
        {
            if (Launcher.CustomizeButton.IsKeyboardFocused) OpenLibrary(customize);
            else if (Launcher.OpenAppDexButton.IsKeyboardFocused) OpenLibrary(openAppDex);
            else LaunchGame(Launcher.Results.SelectedItem as Game);
        }

        private void OpenLibrary(Action show)
        {
            if (closing) return;
            Dismiss();
            show();
        }

        private void DismissOnDeactivation(object sender, EventArgs e) => Dismiss();

        private void RefreshClickCapture(object sender, EventArgs e)
        {
            if (closing) return;
            // The search box, game buttons and scrollbar can each capture the mouse temporarily.
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (IsVisible && IsActive && !closing && Mouse.Captured == null) Mouse.Capture(Launcher, CaptureMode.SubTree);
            }));
        }

        private void DismissOutsideClick(object sender, MouseButtonEventArgs e)
        {
            if (!new Rect(Launcher.RenderSize).Contains(e.GetPosition(Launcher))) Dismiss();
        }
    }
}
