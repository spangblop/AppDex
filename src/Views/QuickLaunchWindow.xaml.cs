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
        private Game[] allGames = Array.Empty<Game>();
        private string[] pinnedIds = Array.Empty<string>();
        private readonly Action<Game, LaunchProfile> launch;
        private readonly Func<Game, bool> cancelLaunch;
        private readonly Func<Game, LaunchProfile> preferredInstance;
        private readonly Func<Game, bool> askInstance;
        private readonly Action<Game, bool> setAskInstance;
        private readonly Func<Game, string> defaultInstanceId;
        private readonly Action<Game, string> setDefaultInstance;
        private readonly Func<Game, LaunchProfile, string> instanceBadge;
        private Game instanceGame;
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

        private sealed class InstanceOption : INotifyPropertyChanged
        {
            internal LaunchProfile Profile;
            public string Name { get; set; }
            public string Provider { get; set; }
            private string badge;
            public string Badge
            {
                get => badge;
                set { if (badge != value) { badge = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Badge))); } }
            }
            public ImageSource Artwork { get; set; }
            public ImageSource ProviderLogo { get; set; }
            public event PropertyChangedEventHandler PropertyChanged;
        }

        internal QuickLaunchWindow(IEnumerable<Game> library, Action<Game, LaunchProfile> launch, Func<Game, bool> cancelLaunch,
            Func<Game, LaunchProfile> preferredInstance, Func<Game, bool> askInstance, Action<Game, bool> setAskInstance,
            Func<Game, string> defaultInstanceId, Action<Game, string> setDefaultInstance, Func<Game, LaunchProfile, string> instanceBadge, Action openAppDex,
            Action customize, QuickLaunchAppearance appearance, Func<Game, Task<bool>> quit, IEnumerable<string> pinnedIds)
        {
            this.appearance = appearance;
            manualOrder = appearance.UsesManualOrder;
            this.launch = launch;
            this.cancelLaunch = cancelLaunch;
            this.preferredInstance = preferredInstance;
            this.askInstance = askInstance;
            this.setAskInstance = setAskInstance;
            this.defaultInstanceId = defaultInstanceId;
            this.setDefaultInstance = setDefaultInstance;
            this.instanceBadge = instanceBadge;
            this.openAppDex = openAppDex;
            this.customize = customize;
            this.quit = quit;
            InitializeComponent();
            Launcher.DeferArtwork = true;
            ApplyLayout();
            Launcher.Query.TextChanged += Search;
            Launcher.OpenAppDexButton.Click += delegate { OpenLibrary(openAppDex); };
            Launcher.CustomizeButton.Click += delegate { OpenLibrary(customize); };
            Launcher.PinnedFilterButton.IsChecked = appearance.PinnedGamesOnly;
            Launcher.RecentFilterButton.IsChecked = appearance.RecentlyPlayedOnly;
            Launcher.PinnedFilterButton.Click += delegate
            {
                if (Launcher.PinnedFilterButton.IsChecked == true) Launcher.RecentFilterButton.IsChecked = false;
                ApplyGameFilter(appearance);
                if (resultsDirty) RefreshResults(true);
                Launcher.Query.Focus();
            };
            Launcher.RecentFilterButton.Click += delegate
            {
                if (Launcher.RecentFilterButton.IsChecked == true) Launcher.PinnedFilterButton.IsChecked = false;
                ApplyGameFilter(appearance);
                if (resultsDirty) RefreshResults(true);
                Launcher.Query.Focus();
            };
            Launcher.LaunchRequested += LaunchResult;
            Launcher.QuitRequested += QuitResult;
            Launcher.InstanceBack.Click += delegate { CloseInstancePicker(true); };
            Launcher.InstanceAsk.Click += delegate
            {
                if (instanceGame != null) setAskInstance(instanceGame, Launcher.InstanceAsk.IsChecked == true);
            };
            Launcher.InstanceDefaultRequested += (sender, e) =>
            {
                if (instanceGame == null || !((sender as Button)?.DataContext is InstanceOption choice)) return;
                e.Handled = true;
                setDefaultInstance(instanceGame, LibraryWindow.InstanceDefaultKey(choice.Profile));
                RefreshInstanceDefault();
            };
            Launcher.InstanceUseLast.Click += delegate
            {
                if (instanceGame == null) return;
                setDefaultInstance(instanceGame, null);
                RefreshInstanceDefault();
            };
            Launcher.InstanceResults.SelectionChanged += delegate { RefreshInstanceDefault(); };
            Launcher.InstanceResults.PreviewMouseLeftButtonUp += SelectInstanceClick;
            Launcher.Results.PreviewMouseRightButtonUp += ChooseInstanceClick;
            Launcher.AddHandler(Mouse.PreviewMouseDownOutsideCapturedElementEvent,
                new MouseButtonEventHandler(DismissOutsideClick));
            Launcher.AddHandler(Mouse.LostMouseCaptureEvent, new MouseEventHandler(RefreshClickCapture), true);
            UpdateLibrary(library, appearance, pinnedIds);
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
            Closed += delegate { foreach (var game in allGames) game.PropertyChanged -= GameChanged; };
        }

        internal void Prepare(bool prewarm)
        {
            keepWarm = true;
            Launcher.UsePreloadedArtwork = true;
            if (!appearance.HideArtwork && Launcher.Results.ItemsSource is Game[] matches)
                foreach (var game in matches.Take(Launcher.Columns * appearance.VisibleRows))
                    if (!game.HasArtwork) game.RequestArtwork?.Invoke(game);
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
            Launcher.ApplyLook(appearance, Math.Max(110, area.Height - 208), Width);
            Launcher.InstanceResults.MaxHeight = Math.Max(110, area.Height - 200);
        }

        internal void Present()
        {
            ApplyLayout();
            CloseInstancePicker(false);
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

        internal void UpdateLibrary(IEnumerable<Game> games, QuickLaunchAppearance appearance, IEnumerable<string> pins)
        {
            var nextGames = games.ToArray();
            if (!allGames.SequenceEqual(nextGames))
            {
                foreach (var game in allGames) game.PropertyChanged -= GameChanged;
                allGames = nextGames;
                foreach (var game in allGames) game.PropertyChanged += GameChanged;
            }
            pinnedIds = pins.ToArray();
            ApplyGameFilter(appearance);
        }

        private void ApplyGameFilter(QuickLaunchAppearance appearance)
        {
            bool pinnedOnly = Launcher.PinnedFilterButton.IsChecked == true;
            bool recentOnly = Launcher.RecentFilterButton.IsChecked == true;
            var matching = appearance.VisibleGames(allGames, pinnedIds, pinnedOnly, recentOnly);
            var next = (manualOrder && !recentOnly ? appearance.OrderTiles(matching) : matching).ToArray();
            Launcher.NoResults.Text = next.Length == 0 && recentOnly ? "Your recently played apps will appear here." :
                next.Length == 0 && pinnedOnly ? "Pin apps in the main window to show them here." :
                appearance.SelectedGamesOnly && next.Length == 0 ? "Choose which games to show in Customize." : "No matching apps";
            if (library.SequenceEqual(next)) return;
            library = next;
            QueueResultsRefresh();
        }

        private void VisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            int shown = ++presentation;
            ResetEntrance();
            if (!IsVisible)
            {
                if (Mouse.Captured == Launcher) Launcher.ReleaseMouseCapture();
                CloseInstancePicker(false);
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
            if (e.PropertyName == nameof(Game.LastPlayedTicks) && Launcher.RecentFilterButton.IsChecked == true)
            {
                ApplyGameFilter(appearance);
                QueueResultsRefresh();
                return;
            }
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
            bool recentOnly = Launcher.RecentFilterButton.IsChecked == true;
            Game[] matches;
            if (query.Length == 0)
            {
                matches = recentOnly ? library.OrderByDescending(game => game.LastPlayedTicks).ToArray() :
                    manualOrder ? library : library.OrderByDescending(game => game.Playing)
                    .ThenByDescending(game => game.Launches).ThenBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            }
            else
            {
                string[] terms = GameSearch.Tokens(query);
                var ranked = library.Select(game => (Game: game, Score: game.SearchScore(terms))).Where(item => item.Score >= 0)
                    .OrderByDescending(item => !manualOrder && item.Game.Playing)
                    .ThenByDescending(item => string.Equals(item.Game.Name, query, StringComparison.CurrentCultureIgnoreCase))
                    .ThenByDescending(item => item.Score);
                matches = (recentOnly ? ranked.ThenByDescending(item => item.Game.LastPlayedTicks) :
                    manualOrder ? ranked : ranked.ThenByDescending(item => item.Game.Launches)
                    .ThenBy(item => item.Game.Name, StringComparer.CurrentCultureIgnoreCase)).Select(item => item.Game).ToArray();
            }
            if (!(Launcher.Results.ItemsSource is Game[] current) || !current.SequenceEqual(matches))
                Launcher.Results.ItemsSource = matches;
            Launcher.Results.SelectedIndex = matches.Length == 0 ? -1 : Math.Max(0, Array.IndexOf(matches, selected));
            if (Launcher.Results.SelectedItem != null) Launcher.Results.ScrollIntoView(Launcher.Results.SelectedItem);
            Launcher.NoResults.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            Launcher.KeyHint.Text = (Launcher.Columns > 1 ? "↑ ↓ ← → Select" : "↑ ↓ Select") + "    Enter Launch    Esc Close" +
                (Array.Exists(matches, game => game.Settings.Profiles?.Count > 0) ? "    Right-click to choose an instance" : "");
        }

        private void HandleKeys(object sender, KeyEventArgs e)
        {
            if (instanceGame != null)
            {
                if (e.Key == Key.Escape) CloseInstancePicker(true);
                else if (e.Key == Key.Up || e.Key == Key.Down) MoveInstanceSelection(e.Key == Key.Down ? 1 : -1);
                else if (e.Key == Key.Enter && !(Keyboard.FocusedElement is Button) && !Launcher.InstanceAsk.IsKeyboardFocused) ActivateInstance();
                else return;
                e.Handled = true;
                return;
            }
            switch (e.Key)
            {
                case Key.Escape: Dismiss(); break;
                case Key.Enter:
                    if (Launcher.PinnedFilterButton.IsKeyboardFocused || Launcher.RecentFilterButton.IsKeyboardFocused) return;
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
            if (instanceGame != null)
            {
                if (command == ControllerCommand.Up || command == ControllerCommand.Left) MoveInstanceSelection(-1);
                else if (command == ControllerCommand.Down || command == ControllerCommand.Right) MoveInstanceSelection(1);
                else if (command == ControllerCommand.Select) ActivateInstance();
                else if (command == ControllerCommand.Back || command == ControllerCommand.Search) CloseInstancePicker(true);
                return;
            }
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
            if (error) AppError.Write(Launcher.QuitStatus, message);
            else Launcher.QuitStatus.Text = message;
            Launcher.QuitStatus.Visibility = Visibility.Visible;
        }
        private void LaunchGame(Game game)
        {
            if (game == null || closing) return;
            if (cancelLaunch(game)) { ShowQuitStatus("Cancelled launch of " + game.Name + ".", false); return; }
            if (!game.Playing && game.Settings.LaunchProfiles.Any() && askInstance(game))
            {
                OpenInstancePicker(game);
                return;
            }
            var profile = preferredInstance(game);
            Dismiss();
            launch(game, profile);
        }

        private void ChooseInstanceClick(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(Launcher.Results, source) is ListBoxItem item &&
                item.DataContext is Game game && !game.Playing && !game.IsOpening && game.Settings.LaunchProfiles.Any())
            {
                e.Handled = true;
                OpenInstancePicker(game);
            }
        }

        private void OpenInstancePicker(Game game)
        {
            instanceGame = game;
            var preferred = preferredInstance(game);
            var profiles = (game.HasVanillaLaunch ? new LaunchProfile[] { null } : Array.Empty<LaunchProfile>())
                .Concat(game.Settings.LaunchProfiles).ToArray();
            var choices = profiles.Select(profile => new InstanceOption {
                Profile = profile, Name = LibraryWindow.InstanceDisplayName(profile), Provider = profile?.ModProvider ?? (profile == null ? "Base game" : "Custom instance"),
                Artwork = LibraryWindow.LoadProfileIcon(CurseForgeProfiles.InstanceArtwork(profile), 80) ?? game.Artwork ?? game.DefaultArtwork,
                ProviderLogo = LibraryWindow.ModdedProviderLogo(profile?.ModProvider),
                Badge = instanceBadge(game, profile)
            }).ToArray();
            Launcher.InstanceHeading.Text = game.Name;
            Launcher.InstanceAsk.IsChecked = askInstance(game);
            Launcher.InstanceResults.ItemsSource = choices;
            Launcher.InstanceResults.SelectedIndex = Math.Max(0, Array.IndexOf(profiles, preferred));
            RefreshInstanceDefault();
            Launcher.GameResults.Visibility = Visibility.Collapsed;
            Launcher.InstancePicker.Visibility = Visibility.Visible;
            Launcher.InstanceResults.Focus();
            Launcher.InstanceResults.ScrollIntoView(Launcher.InstanceResults.SelectedItem);
        }

        private void CloseInstancePicker(bool focus)
        {
            if (instanceGame == null) return;
            instanceGame = null;
            Launcher.InstancePicker.Visibility = Visibility.Collapsed;
            Launcher.InstanceResults.ItemsSource = null;
            Launcher.GameResults.Visibility = Visibility.Visible;
            if (focus) Launcher.Query.Focus();
        }

        private void MoveInstanceSelection(int step)
        {
            var results = Launcher.InstanceResults;
            if (results.Items.Count == 0) return;
            results.SelectedIndex = Math.Max(0, Math.Min(results.Items.Count - 1, results.SelectedIndex + step));
            results.ScrollIntoView(results.SelectedItem);
            results.Focus();
        }

        private void RefreshInstanceDefault()
        {
            if (instanceGame == null) return;
            string id = defaultInstanceId(instanceGame);
            var choices = Launcher.InstanceResults.Items.Cast<InstanceOption>().ToArray();
            foreach (var choice in choices) choice.Badge = instanceBadge(instanceGame, choice.Profile);
            var selectedDefault = choices.FirstOrDefault(choice => LibraryWindow.InstanceDefaultKey(choice.Profile) == id);
            Launcher.InstanceDefaultStatus.Text = "Default launch: " + (selectedDefault?.Name ?? "Last launched");
            Launcher.InstanceUseLast.IsEnabled = id != null;
        }

        private void SelectInstanceClick(object sender, MouseButtonEventArgs e)
        {
            for (DependencyObject element = e.OriginalSource as DependencyObject; element != null && !(element is ListBoxItem);)
            {
                if (element is Button) return;
                element = element is Visual ? VisualTreeHelper.GetParent(element) : (element as FrameworkContentElement)?.Parent;
            }
            if (e.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(Launcher.InstanceResults, source) is ListBoxItem item &&
                item.DataContext is InstanceOption choice)
            {
                Launcher.InstanceResults.SelectedItem = choice;
                e.Handled = true;
                ActivateInstance();
            }
        }

        private void ActivateInstance()
        {
            var game = instanceGame;
            if (game == null || !(Launcher.InstanceResults.SelectedItem is InstanceOption option)) return;
            Dismiss();
            launch(game, option.Profile);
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
