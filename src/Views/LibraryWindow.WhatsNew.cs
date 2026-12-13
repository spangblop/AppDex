using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private bool whatsNewQueued;

        private void OpenWhatsNewFromFooter(object sender, RoutedEventArgs e) => OpenWhatsNew();

        private void QueueWhatsNew()
        {
            if (whatsNewQueued || !IsVisible || !WhatsNew.ShouldShow(preferences)) return;
            whatsNewQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(delegate
            {
                whatsNewQueued = false;
                if (!IsVisible || panelOpen || IsMenuOpen || tilePlayMenuAnchor != null ||
                    tileDrag != null || QuitLayer.IsVisible || !WhatsNew.ShouldShow(preferences)) return;
                OpenWhatsNew();
            }));
        }

        private void OpenWhatsNew()
        {
            var features = new UniformGrid { Columns = 2 };
            foreach (var feature in WhatsNew.Features)
                features.Children.Add(WhatsNewCard(feature.Preview, feature.Heading, WhatsNewAction(feature.Feature)));
            features.SizeChanged += delegate
            {
                int columns = features.ActualWidth >= 560 ? 2 : 1;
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
            var content = new DockPanel { Children = { done, ToolsScroll(features) } };

            ShowPanel(WhatsNew.Title, content, done, centered: true);
            if (preferences.LastSeenWhatsNewVersion == WhatsNew.Version) return;
            preferences.LastSeenWhatsNewVersion = WhatsNew.Version;
            QueuePreferences();
        }

        private Action WhatsNewAction(WhatsNewFeature feature)
        {
            switch (feature)
            {
                case WhatsNewFeature.TilePreview:
                    return () => ShowSettings(settings => settings.SelectAppearanceTab());
                case WhatsNewFeature.WindowScaling:
                    return () => ShowSettings(settings => settings.WindowScalingControl);
                case WhatsNewFeature.Artwork:
                    return Games.Any() ? (Action)(() => ChooseWhatsNewGame(false)) : null;
                case WhatsNewFeature.LaunchDetection:
                    return Games.Any(game => !game.IsWebsite) ? (Action)(() => ChooseWhatsNewGame(true)) : null;
                case WhatsNewFeature.Pins:
                    return PinRailToggle.IsVisible ? (Action)(() =>
                    {
                        panelFocus = PinRailToggle;
                        ClosePanel();
                    }) : null;
                case WhatsNewFeature.LibraryHealth:
                    return () => { ClosePanel(); CheckLibraryHealth(); };
                default:
                    return null;
            }
        }

        private void ChooseWhatsNewGame(bool tracking)
        {
            var games = Games.Where(game => !tracking || !game.IsWebsite)
                .OrderBy(game => game.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
            if (games.Length == 0) return;
            UIElement Setting(AppEditorPane editor) => tracking ? editor.TrackingControl : editor.ShowArtworkPosition();
            void EditGame(Game game)
            {
                if (Games.Contains(game)) EditProfile(game, null, false, selectSetting: Setting);
            }
            if (games.Length == 1)
            {
                EditGame(games[0]);
                return;
            }

            var picker = new ComboBox { ItemsSource = games, DisplayMemberPath = nameof(Game.Name), SelectedIndex = 0, MinHeight = 32 };
            AutomationProperties.SetName(picker, "Choose an app");
            var open = ToolButton(tracking ? "Open launch detection" : "Open artwork positioning", () => EditGame((Game)picker.SelectedItem));
            open.HorizontalAlignment = HorizontalAlignment.Right;
            open.IsDefault = true;
            ShowPanel("Choose an app", new StackPanel { Children = { picker, open } }, picker);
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
