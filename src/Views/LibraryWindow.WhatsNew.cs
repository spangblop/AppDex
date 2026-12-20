using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private bool whatsNewQueued;

        private void OpenWhatsNewFromFooter(object sender, RoutedEventArgs e) => OpenWhatsNew();

        private void QueueWhatsNew()
        {
            if (whatsNewQueued || !IsVisible || !ShouldShowFirstOpen()) return;
            whatsNewQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(delegate
            {
                whatsNewQueued = false;
                if (!IsVisible || panelOpen || IsMenuOpen || tilePlayMenuAnchor != null ||
                    tileDrag != null || QuitLayer.IsVisible || !ShouldShowFirstOpen()) return;
                OpenModdedIntro();
            }));
        }

        private bool ShouldShowFirstOpen() => WhatsNew.IsAvailable && catalog.LoadError == null && preferences.LoadError == null &&
            (!preferences.SeenModdedIntro || WhatsNew.ShouldShow(preferences));

        private void OpenModdedIntro()
        {
            var heading = new TextBlock { Text = "Mod launcher is here!", FontSize = 34, FontWeight = FontWeights.Bold,
                TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 4) };
            var detail = ToolsNote("Launch instances from these platforms without having to open the launchers yourself.");
            detail.TextAlignment = TextAlignment.Center;
            detail.FontSize = 15;
            detail.Margin = new Thickness(0, 0, 0, 5);
            var curseNote = ToolsNote("CurseForge may still open briefly to start the game.");
            curseNote.TextAlignment = TextAlignment.Center;
            curseNote.Margin = new Thickness(0, 0, 0, 12);
            var celebration = new Grid { ClipToBounds = true };
            celebration.Children.Add(new Border { CornerRadius = new CornerRadius(24),
                Background = new RadialGradientBrush(Color.FromArgb(47, 113, 244, 160), Colors.Transparent) {
                    Center = new Point(.5, .1), GradientOrigin = new Point(.5, .1), RadiusX = .75, RadiusY = 1 } });
            foreach (var bubble in new[] { (Size: 86d, Left: true, Offset: 12d, Top: 14d, Color: Color.FromRgb(35, 255, 176)),
                (Size: 39d, Left: true, Offset: 88d, Top: 2d, Color: Color.FromRgb(27, 217, 106)),
                (Size: 70d, Left: false, Offset: 15d, Top: 12d, Color: Color.FromRgb(241, 100, 54)),
                (Size: 23d, Left: false, Offset: 88d, Top: 70d, Color: Color.FromRgb(241, 100, 54)) })
            {
                celebration.Children.Add(new Ellipse { Width = bubble.Size, Height = bubble.Size, StrokeThickness = 1.5,
                    Stroke = new SolidColorBrush(Color.FromArgb(90, bubble.Color.R, bubble.Color.G, bubble.Color.B)),
                    Fill = new SolidColorBrush(Color.FromArgb(14, bubble.Color.R, bubble.Color.G, bubble.Color.B)),
                    HorizontalAlignment = bubble.Left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false,
                    Margin = bubble.Left ? new Thickness(bubble.Offset, bubble.Top, 0, 0) : new Thickness(0, bubble.Top, bubble.Offset, 0) });
            }
            celebration.Children.Add(new StackPanel { Margin = new Thickness(26, 13, 26, 8), Children = { heading, detail, curseNote } });
            AnimateThunderstoreList(celebration);
            var cards = new UniformGrid { Columns = 3 };
            cards.SizeChanged += delegate
            {
                int columns = cards.ActualWidth >= 470 ? 3 : 1;
                if (cards.Columns != columns) cards.Columns = columns;
            };
            foreach (string provider in ModdedProviders)
            {
                Color color = provider == "Thunderstore" ? Color.FromRgb(35, 255, 176) :
                    provider == "Modrinth" ? Color.FromRgb(27, 217, 106) : Color.FromRgb(241, 100, 54);
                var logo = new Image { Source = ModdedProviderArtwork.Value[provider], Width = 72, Height = 72,
                    HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 14, 0, 16) };
                var title = new TextBlock { Text = provider, FontSize = 19, FontWeight = FontWeights.SemiBold,
                    TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
                var state = new TextBlock { Text = provider == "Thunderstore" ? "Game profiles" : "Minecraft profiles", FontSize = 12,
                    TextAlignment = TextAlignment.Center, Margin = new Thickness(0, 6, 0, 9), TextWrapping = TextWrapping.Wrap };
                state.SetResourceReference(ForegroundProperty, "AppAccentText");
                var backdrop = new RadialGradientBrush {
                    Center = new Point(.5, .30), GradientOrigin = new Point(.5, .30), RadiusX = .9, RadiusY = .75,
                    GradientStops = new GradientStopCollection {
                        new GradientStop(Color.FromArgb(47, color.R, color.G, color.B), 0),
                        new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1)
                    }
                };
                var contents = new Grid { Children = {
                    new Border { Background = backdrop, CornerRadius = new CornerRadius(20),
                        BorderBrush = new SolidColorBrush(Color.FromArgb(70, color.R, color.G, color.B)), BorderThickness = new Thickness(1) },
                    new StackPanel { Margin = new Thickness(9), Children = { logo, title, state } }
                } };
                var card = new Button { Style = (Style)FindResource("WhatsNewCardButton"), Margin = new Thickness(5), Padding = new Thickness(0), Content = contents };
                AutomationProperties.SetName(card, "Browse " + provider + " profiles");
                card.Click += delegate { OpenModdedProvider(provider); };
                cards.Children.Add(card);
            }
            AnimateThunderstoreList(cards);
            var start = ToolButton("Import all ready instances…", ConfirmModdedBulkImport);
            var browse = ToolButton("Browse modded instances", OpenModdedProviderPicker);
            browse.SetResourceReference(BackgroundProperty, "AppAccent");
            browse.SetResourceReference(ForegroundProperty, "AppAccentInk");
            browse.SetResourceReference(BorderBrushProperty, "AppAccent");
            var done = ToolButton("Got it", ClosePanel);
            var actions = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 12, 0, 0) };
            actions.Children.Add(browse);
            if (Games.Any()) actions.Children.Add(start);
            actions.Children.Add(done);
            DockPanel.SetDock(actions, Dock.Bottom);
            var hero = new StackPanel { Children = { celebration, cards } };
            ShowPanel("New in 1.2.0", new DockPanel { Children = { actions, ToolsScroll(hero) } }, done, centered: true);
            preferences.SeenModdedIntro = true;
            preferences.SeenBulkModdedIntro = true;
            preferences.LastSeenWhatsNewVersion = WhatsNew.Version;
            QueuePreferences();
        }

        private void OpenWhatsNew()
        {
            var features = new UniformGrid { Columns = Math.Min(2, WhatsNew.Features.Length) };
            foreach (var feature in WhatsNew.Features)
                features.Children.Add(WhatsNewCard(feature.Preview, feature.Heading, WhatsNewAction(feature.Feature)));
            features.SizeChanged += delegate
            {
                int columns = features.ActualWidth >= 560 ? Math.Min(2, WhatsNew.Features.Length) : 1;
                if (features.Columns != columns) features.Columns = columns;
            };

            var done = SmallButton("Got it");
            done.HorizontalAlignment = HorizontalAlignment.Right;
            done.Padding = new Thickness(15, 6, 15, 6);
            done.Margin = new Thickness(0, 12, 4, 0);
            done.FontWeight = FontWeights.SemiBold;
            done.IsDefault = true;
            done.SetResourceReference(BackgroundProperty, "AppAccent");
            done.SetResourceReference(BorderBrushProperty, "AppAccent");
            done.SetResourceReference(ForegroundProperty, "AppAccentInk");
            done.Click += delegate { ClosePanel(); };
            DockPanel.SetDock(done, Dock.Bottom);
            var note = ToolsNote("Import installed profiles from Thunderstore, CurseForge and Modrinth.");
            DockPanel.SetDock(note, Dock.Top);
            var content = new DockPanel { Children = { done, note, ToolsScroll(features) } };

            ShowPanel(WhatsNew.Title, content, done, centered: true);
            if (preferences.LastSeenWhatsNewVersion == WhatsNew.Version) return;
            preferences.LastSeenWhatsNewVersion = WhatsNew.Version;
            QueuePreferences();
        }

        private Action WhatsNewAction(WhatsNewFeature feature)
        {
            switch (feature)
            {
                case WhatsNewFeature.ModdedInstances:
                    return OpenModdedProviderPicker;
                case WhatsNewFeature.MassEdit:
                    return () => { ClosePanel(); SetMassEditMode(true); };
                default:
                    return null;
            }
        }

        private FrameworkElement WhatsNewCard(string previewFile, string title, Action open)
        {
            var image = new Image
            {
                Source = new BitmapImage(new Uri("pack://application:,,,/AppDex;component/Assets/WhatsNew/" + previewFile)),
                Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(image, title + " screenshot");
            var preview = new Border { Width = 128, Height = 78, Margin = new Thickness(0, 0, 11, 0),
                VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(2), Child = image };
            preview.SetResourceReference(BackgroundProperty, "AppPanel");
            preview.SetResourceReference(Border.CornerRadiusProperty, "AppControlCorner");
            DockPanel.SetDock(preview, Dock.Left);

            var heading = new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var content = new DockPanel { Children = { preview, heading } };
            var padding = new Thickness(12, 10, 12, 12);
            var margin = new Thickness(4, 0, 4, 8);
            if (open != null)
            {
                var button = new Button { Style = (Style)FindResource("WhatsNewCardButton"), Content = content,
                    Padding = padding, Margin = margin };
                AutomationProperties.SetName(button, title);
                button.Click += delegate { open(); };
                return button;
            }
            return new Border {
                Style = (Style)FindResource("SettingsCard"), Padding = padding, Margin = margin, Child = content
            };
        }
    }
}
