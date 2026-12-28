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
            var features = new UniformGrid { Columns = 1 };
            foreach (var feature in WhatsNew.Features)
                features.Children.Add(WhatsNewCard(feature.Preview, feature.Heading,
                    feature.Description, feature.ActionLabel, WhatsNewAction(feature.Feature)));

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
                case WhatsNewFeature.ShortcutDrop:
                    return () => { ClosePanel(); Announce("Drag a desktop shortcut into the library to add it."); };
                case WhatsNewFeature.Artwork:
                    return () =>
                    {
                        ShowSettings();
                        if (DrawerContent.Content is SettingsPane settings)
                            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(settings.FocusBackgroundArtwork));
                    };
                default:
                    throw new ArgumentOutOfRangeException(nameof(feature));
            }
        }

        private FrameworkElement WhatsNewCard(string previewFile, string title, string description, string actionLabel, Action open)
        {
            var image = new Image {
                Source = new BitmapImage(new Uri("pack://application:,,,/AppDex;component/Assets/WhatsNew/" + previewFile)),
                Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
            AutomationProperties.SetName(image, title + " preview");
            var preview = new Border { Width = 176, Height = 92, Margin = new Thickness(0, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Center, Padding = new Thickness(2), Child = image };
            preview.SetResourceReference(BackgroundProperty, "AppPanel");
            preview.SetResourceReference(Border.CornerRadiusProperty, "AppControlCorner");
            DockPanel.SetDock(preview, Dock.Left);

            var heading = new TextBlock { Text = title, FontSize = 15, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var detail = new TextBlock { Text = description, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 5, 0, 0) };
            detail.SetResourceReference(ForegroundProperty, "AppMuted");
            var action = new TextBlock { Text = actionLabel + "  ›", FontSize = 12, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 7, 0, 0) };
            action.SetResourceReference(ForegroundProperty, "AppAccentText");
            var copy = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Children = { heading, detail, action } };
            var content = new DockPanel { Children = { preview, copy } };
            var button = new Button { Style = (Style)FindResource("WhatsNewCardButton"), Content = content,
                Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(4, 0, 4, 8),
                Cursor = System.Windows.Input.Cursors.Hand };
            AutomationProperties.SetName(button, title);
            AutomationProperties.SetHelpText(button, actionLabel);
            button.Click += delegate { open(); };
            return button;
        }
    }
}
