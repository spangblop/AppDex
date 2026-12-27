using System;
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
            if (whatsNewQueued || !IsVisible || !ShouldShowFirstOpen()) return;
            whatsNewQueued = true;
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(delegate
            {
                whatsNewQueued = false;
                if (!IsVisible || panelOpen || IsMenuOpen || tilePlayMenuAnchor != null ||
                    tileDrag != null || QuitLayer.IsVisible || !ShouldShowFirstOpen()) return;
                OpenWhatsNew();
            }));
        }

        private bool ShouldShowFirstOpen() => catalog.LoadError == null && preferences.LoadError == null && WhatsNew.ShouldShow(preferences);

        private void OpenWhatsNew()
        {
            var features = new UniformGrid { Columns = Math.Min(2, WhatsNew.Features.Length) };
            foreach (var feature in WhatsNew.Features)
                features.Children.Add(WhatsNewCard(feature.Feature, feature.Preview, feature.Heading,
                    feature.Description, WhatsNewAction(feature.Feature)));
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
                case WhatsNewFeature.Backups:
                    return OpenBackupPanel;
                default:
                    return null;
            }
        }

        private FrameworkElement WhatsNewCard(WhatsNewFeature feature, string previewFile, string title, string description, Action open)
        {
            FrameworkElement image = previewFile == null
                ? WhatsNewPreview(feature)
                : (FrameworkElement)new Image {
                    Source = new BitmapImage(new Uri("pack://application:,,,/AppDex;component/Assets/WhatsNew/" + previewFile)),
                    Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(image, title + " preview");
            var preview = new Border { Width = 128, Height = 78, Margin = new Thickness(0, 0, 11, 0),
                VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(2), Child = image };
            preview.SetResourceReference(BackgroundProperty, "AppPanel");
            preview.SetResourceReference(Border.CornerRadiusProperty, "AppControlCorner");
            DockPanel.SetDock(preview, Dock.Left);

            var heading = new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var detail = new TextBlock { Text = description, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 5, 0, 0) };
            detail.SetResourceReference(ForegroundProperty, "AppMuted");
            var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { heading, detail } };
            var content = new DockPanel { Children = { preview, copy } };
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

        private FrameworkElement WhatsNewPreview(WhatsNewFeature feature)
        {
            var preview = new StackPanel { Width = 180, Margin = new Thickness(5) };
            TextBlock Label(string text, double size, bool accent = false)
            {
                var label = new TextBlock { Text = text, FontSize = size, TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 2, 0, 2) };
                label.SetResourceReference(ForegroundProperty, accent ? "AppAccentText" : "AppText");
                return label;
            }
            switch (feature)
            {
                case WhatsNewFeature.ShortcutDrop:
                    var plus = Label("+", 38, true);
                    plus.TextAlignment = TextAlignment.Center;
                    var dropLabel = Label("Drop to add", 15, true);
                    dropLabel.TextAlignment = TextAlignment.Center;
                    var drop = new Border { Padding = new Thickness(10, 3, 10, 8),
                        BorderThickness = new Thickness(2), CornerRadius = new CornerRadius(8),
                        Child = new StackPanel { Children = { plus, dropLabel } } };
                    drop.SetResourceReference(Border.BorderBrushProperty, "AppAccent");
                    drop.SetResourceReference(BackgroundProperty, "AppControl");
                    preview.Children.Add(drop);
                    break;
                case WhatsNewFeature.QuickLaunch:
                    preview.Children.Add(Label("Quick Launch", 18, true));
                    preview.Children.Add(Label("Pinned games", 15));
                    preview.Children.Add(Label("Recently played", 15));
                    break;
                case WhatsNewFeature.Artwork:
                    preview.Children.Add(Label("Cover artwork", 18, true));
                    preview.Children.Add(Label("Search Steam artwork", 15));
                    preview.Children.Add(Label("Customize background", 15));
                    break;
                case WhatsNewFeature.Library:
                    preview.Children.Add(Label("Library", 18, true));
                    preview.Children.Add(Label("Undo removal", 15));
                    preview.Children.Add(Label("‹   Page 1 of 2   ›", 15));
                    break;
                case WhatsNewFeature.Backups:
                    preview.Children.Add(Label("Backup and restore", 18, true));
                    preview.Children.Add(Label("✓  Daily backups", 15));
                    preview.Children.Add(Label("Restore backup", 15));
                    break;
            }
            return new Viewbox { Stretch = Stretch.Uniform, Child = preview, IsHitTestVisible = false };
        }
    }
}
