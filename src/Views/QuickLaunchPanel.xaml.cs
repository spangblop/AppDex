using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace GameShelf
{
    public partial class QuickLaunchPanel : UserControl
    {
        private static readonly string[] PaletteKeys = {
            "AppPanel", "AppControl", "AppEdge", "AppText", "AppMuted", "AppAccent", "AppAccentText", "AppAccentInk", "AppDanger", "AppBackground"
        };
        private static readonly string[] Slate = {
            "#171F2B", "#263344", "#46566B", "#F0F5FC", "#B5C4D7", "#B1CEFF", "#B1CEFF", "#12223A", "#FFABA6", "#101823"
        };
        private static readonly string[] Light = {
            "#F7F9FC", "#E7EDF5", "#B8C6D7", "#142237", "#425471", "#2750A0", "#2750A0", "#FFFFFF", "#9D2736", "#EDF1F8"
        };
        private QuickLaunchTheme appliedTheme;
        private readonly HashSet<ContentControl> waitingCovers = new HashSet<ContentControl>();
        private readonly HashSet<ContentControl> displayedCovers = new HashSet<ContentControl>();
        private DispatcherOperation queuedCover;
        private bool coverLoadingPaused;
        internal bool DeferArtwork { get; set; }
        internal bool UsePreloadedArtwork { get; set; }
        internal int Columns { get; private set; } = 1;
        internal event RoutedEventHandler LaunchRequested;
        internal event RoutedEventHandler QuitRequested;
        internal event RoutedEventHandler InstanceDefaultRequested;

        public QuickLaunchPanel()
        {
            InitializeComponent();
            Resources["QuickCanQuit"] = true;
            Resources["QuickGameCursor"] = Cursors.Hand;
            Results.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((sender, e) => QueueVisibleCover()));
            Unloaded += delegate { queuedCover?.Abort(); queuedCover = null; waitingCovers.Clear(); displayedCovers.Clear(); };
            ApplyLook(new QuickLaunchAppearance());
        }

        internal void ApplyLook(QuickLaunchAppearance look, double maxResultsHeight = double.PositiveInfinity, double? availableWidth = null)
        {
            bool tiled = look.Layout == QuickLaunchLayout.Tiles;
            double rowHeight = look.Density == QuickLaunchDensity.Compact ? 38 : look.Density == QuickLaunchDensity.Spacious ? 56 : 46;
            if (TryFindResource("AppBodySize") is double size) rowHeight = Math.Max(rowHeight, size * 1.3 + 21);
            double gridWidth = (availableWidth ?? look.Width) - 44;
            int autoColumns = Math.Max(2, Math.Min(4, (int)(gridWidth / 130)));
            Columns = tiled ? (look.TileColumns == 0 ? autoColumns : look.TileColumns) : 1;
            double tileArtHeight = 35 + rowHeight * .55;
            double resultHeight = tiled ? rowHeight + (look.HideArtwork ? 20 : tileArtHeight + 3) : rowHeight;
            int gap = tiled ? 7 : 3;

            Resources["QuickShellCorner"] = new CornerRadius(look.CornerRadius);
            Resources["AppControlCorner"] = new CornerRadius(Math.Max(5, look.CornerRadius - 6));
            Resources["QuickTileMode"] = tiled ? "Tiles" : "List";
            Resources["QuickTileColumns"] = Columns;
            Resources["QuickRowHeight"] = resultHeight;
            Resources["QuickResultMargin"] = tiled ? new Thickness(0, 0, gap, gap) : new Thickness(0, 0, 0, gap);
            Resources["QuickResultPadding"] = tiled ? new Thickness(5) : new Thickness(7, 3, 7, 3);
            Resources["QuickQuitAlignment"] = tiled ? VerticalAlignment.Top : VerticalAlignment.Center;
            Resources["QuickArtWidth"] = look.Density == QuickLaunchDensity.Compact ? 42d : look.Density == QuickLaunchDensity.Spacious ? 68d : 53d;
            Resources["QuickListArtHeight"] = rowHeight - 14;
            Resources["QuickTileArtHeight"] = tileArtHeight;
            Resources["QuickArtworkVisibility"] = look.HideArtwork ? Visibility.Collapsed : Visibility.Visible;
            Results.ItemsPanel = (ItemsPanelTemplate)Resources[tiled ? "QuickTilePanel" : "QuickListPanel"];
            Results.ItemTemplate = (DataTemplate)Resources[tiled ? "QuickTileGame" : "QuickListGame"];
            Results.MaxHeight = Math.Min(look.VisibleRows * (resultHeight + gap), maxResultsHeight);
            KeyHint.Text = tiled ? "↑ ↓ ← → Select    Enter Launch    Esc Close" : "↑ ↓ Select    Enter Launch    Esc Close";

            if (appliedTheme == look.Theme) return;
            appliedTheme = look.Theme;
            var colors = look.Theme == QuickLaunchTheme.Slate ? Slate : look.Theme == QuickLaunchTheme.Light ? Light : null;
            for (int i = 0; i < PaletteKeys.Length; i++)
            {
                if (colors == null) Resources.Remove(PaletteKeys[i]);
                else
                {
                    var brush = new SolidColorBrush(AppAppearance.ReadColor(colors[i]));
                    brush.Freeze();
                    Resources[PaletteKeys[i]] = brush;
                }
            }
        }

        private void CoverLoaded(object sender, RoutedEventArgs e)
        {
            var cover = (ContentControl)sender;
            if (!DeferArtwork)
            {
                cover.Tag = "Show artwork";
                return;
            }
            cover.DataContextChanged += CoverDataChanged;
            RequestCover(cover);
        }

        private void CoverUnloaded(object sender, RoutedEventArgs e)
        {
            var cover = (ContentControl)sender;
            cover.DataContextChanged -= CoverDataChanged;
            waitingCovers.Remove(cover);
            displayedCovers.Remove(cover);
        }

        private void CoverDataChanged(object sender, DependencyPropertyChangedEventArgs e) => RequestCover((ContentControl)sender);

        private void RequestCover(ContentControl cover)
        {
            if (cover.Template?.FindName("CoverImage", cover) is Border image)
                image.BeginAnimation(OpacityProperty, null);
            displayedCovers.Remove(cover);
            if (UsePreloadedArtwork && cover.DataContext is Game game && (Columns == 1 ? game.HasArtwork :
                Results.IsAncestorOf(cover) && cover.RenderSize.Height > 0 &&
                new Rect(Results.RenderSize).IntersectsWith(cover.TransformToAncestor(Results).TransformBounds(new Rect(cover.RenderSize)))))
            {
                waitingCovers.Remove(cover);
                if (Columns > 1) displayedCovers.Add(cover);
                cover.Tag = "Show artwork";
                return;
            }
            cover.Tag = null;
            waitingCovers.Add(cover);
            QueueVisibleCover();
        }

        internal void PauseCoverLoading(bool paused)
        {
            coverLoadingPaused = paused;
            if (!paused) QueueVisibleCover();
        }

        internal void QueueVisibleCover()
        {
            if (coverLoadingPaused || !IsVisible || queuedCover != null || waitingCovers.Count + displayedCovers.Count == 0) return;
            queuedCover = Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(LoadVisibleCover));
        }

        private void LoadVisibleCover()
        {
            queuedCover = null;
            if (coverLoadingPaused || !IsVisible || !(Results.Template.FindName("ResultsScroll", Results) is ScrollViewer scroll) ||
                !(scroll.Template.FindName("PART_ScrollContentPresenter", scroll) is FrameworkElement viewport)) return;
            var bounds = new Rect(viewport.RenderSize);
            bool InView(ContentControl item) => item.IsVisible && viewport.IsAncestorOf(item) &&
                bounds.IntersectsWith(item.TransformToAncestor(viewport).TransformBounds(new Rect(item.RenderSize)));
            // The tiled UniformGrid retains its children while scrolling. Release their image bindings.
            displayedCovers.RemoveWhere(item =>
            {
                if (InView(item)) return false;
                item.Tag = null;
                waitingCovers.Add(item);
                return true;
            });
            var cover = waitingCovers.FirstOrDefault(InView);
            if (cover == null) return;
            waitingCovers.Remove(cover);
            if (Columns > 1) displayedCovers.Add(cover);
            double motion = UiMotion.Speed(cover);
            if (motion > 0 && !(UsePreloadedArtwork && cover.DataContext is Game game && game.HasArtwork) &&
                cover.Template.FindName("CoverImage", cover) is Border image)
                image.BeginAnimation(OpacityProperty, UiMotion.Ease(.05, 1, 210, motion));
            cover.Tag = "Show artwork";
            QueueVisibleCover();
        }

        private void LaunchGameClick(object sender, RoutedEventArgs e) => LaunchRequested?.Invoke(sender, e);

        private void QuitGameClick(object sender, RoutedEventArgs e) => QuitRequested?.Invoke(sender, e);
        private void InstanceDefaultClick(object sender, RoutedEventArgs e) => InstanceDefaultRequested?.Invoke(sender, e);
    }
}
