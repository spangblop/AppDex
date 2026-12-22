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
                features.Children.Add(WhatsNewCard(feature.Feature, feature.Preview, feature.Heading, WhatsNewAction(feature.Feature)));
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
                case WhatsNewFeature.SteamPlaytime:
                    return () => ShowSettings(focusSteamPlaytime: true);
                case WhatsNewFeature.UpdateNotifications:
                    return () => ShowSettings(focusUpdateNotifications: true);
                case WhatsNewFeature.Credits:
                    return () => OpenCredits(null, null);
                default:
                    return null;
            }
        }

        private FrameworkElement WhatsNewCard(WhatsNewFeature feature, string previewFile, string title, Action open)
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
                case WhatsNewFeature.SteamPlaytime:
                    preview.Children.Add(Label("Library sync", 13));
                    var sync = new CheckBox { Content = "Sync Steam playtime", IsChecked = true,
                        Style = (Style)FindResource("SettingSwitch"), Focusable = false };
                    preview.Children.Add(sync);
                    break;
                case WhatsNewFeature.UpdateDetection:
                    preview.Children.Add(Label("↻  Checking for updates", 13));
                    var available = new Border { Padding = new Thickness(6), CornerRadius = new CornerRadius(5) };
                    available.SetResourceReference(BackgroundProperty, "AppAccent");
                    var update = Label("Update available", 15);
                    update.SetResourceReference(ForegroundProperty, "AppAccentInk");
                    available.Child = update;
                    preview.Children.Add(available);
                    break;
                case WhatsNewFeature.UpdateNotifications:
                    var notice = new Border { Padding = new Thickness(8), BorderThickness = new Thickness(1),
                        CornerRadius = new CornerRadius(6) };
                    notice.SetResourceReference(BackgroundProperty, "AppControl");
                    notice.SetResourceReference(Border.BorderBrushProperty, "AppEdge");
                    notice.Child = new StackPanel { Children = { Label("Update available", 15, true),
                        Label("A new version is ready.", 12) } };
                    preview.Children.Add(notice);
                    break;
                case WhatsNewFeature.Credits:
                    preview.Children.Add(Label("Credits", 17));
                    preview.Children.Add(Label("Developer · Spangblop", 12));
                    preview.Children.Add(Label("Early testers / adopters", 12));
                    break;
                case WhatsNewFeature.StartupFix:
                    preview.Children.Add(Label("Steam library sync", 15));
                    preview.Children.Add(Label("✓  Startup fixed", 15, true));
                    break;
                case WhatsNewFeature.SmallerApp:
                    preview.Children.Add(Label("2.52 MB → 1.49 MB", 14));
                    preview.Children.Add(Label("−41%", 27, true));
                    break;
            }
            return new Viewbox { Stretch = Stretch.Uniform, Child = preview, IsHitTestVisible = false };
        }
    }
}
