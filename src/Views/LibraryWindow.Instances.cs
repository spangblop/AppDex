using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private void OpenInstanceChooser(Game game, Button tile = null)
        {
            if (!Games.Contains(game)) return;
            if (tile == null) tiles.TryGetValue(game.Id, out tile);
            var instances = new UniformGrid { Columns = 3 };
            instances.SizeChanged += delegate
            {
                int columns = instances.ActualWidth >= 650 ? 3 : instances.ActualWidth >= 410 ? 2 : 1;
                if (instances.Columns != columns) instances.Columns = columns;
            };

            var profiles = (game.HasVanillaLaunch ? new LaunchProfile[] { null } : Array.Empty<LaunchProfile>())
                .Concat(game.Settings.LaunchProfiles).ToArray();
            var refreshBadges = new List<Action>();
            foreach (var profile in profiles)
            {
                instances.Children.Add(InstanceChoiceCard(game, profile, tile, out Action refreshBadge));
                refreshBadges.Add(refreshBadge);
            }
            var plus = new TextBlock { Text = "+", FontSize = 50, FontWeight = FontWeights.Light,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            plus.SetResourceReference(ForegroundProperty, "AppAccentText");
            var addSurface = new Border { Height = 100, CornerRadius = new CornerRadius(8), Child = plus };
            addSurface.SetResourceReference(BackgroundProperty, "AppControl");
            var add = InstanceCard(addSurface, "Add instance", () =>
            {
                if (IsMinecraftJava(game)) OpenMinecraftProviderPicker(game);
                else ScanThunderstoreProfiles(game);
            });
            AutomationProperties.SetName(add, "Add instance");
            instances.Children.Add(add);

            var ask = new CheckBox { Content = "Ask when launching from the library", IsChecked = !preferences.RememberInstanceWithoutPrompt.Contains(game.Id),
                Style = (Style)FindResource("SettingSwitch") };
            var defaultPicker = new ComboBox { ItemsSource = new[] { "Last launched" }.Concat(profiles.Select(InstanceDisplayName)).ToArray(),
                SelectedIndex = Array.FindIndex(profiles, profile => InstanceDefaultKey(profile) == DefaultInstanceId(game)) + 1,
                Height = 32, Margin = new Thickness(0, 3, 0, 7) };
            AutomationProperties.SetName(defaultPicker, "Default launch instance");
            defaultPicker.SelectionChanged += delegate
            {
                if (defaultPicker.SelectedIndex < 0) return;
                SetDefaultInstance(game, defaultPicker.SelectedIndex == 0 ? null : InstanceDefaultKey(profiles[defaultPicker.SelectedIndex - 1]));
                foreach (var refresh in refreshBadges) refresh();
            };
            var hint = ToolsNote("When prompts are off, the default above is launched. Use the Play button to choose another instance.");
            ask.Click += delegate
            {
                if (ask.IsChecked == true) preferences.RememberInstanceWithoutPrompt.Remove(game.Id);
                else if (!preferences.RememberInstanceWithoutPrompt.Contains(game.Id)) preferences.RememberInstanceWithoutPrompt.Add(game.Id);
                QueuePreferences();
            };
            var quickAsk = new CheckBox { Content = "Ask when launching from Quick Launch", IsChecked = ShouldAskQuickLaunchInstance(game),
                Style = (Style)FindResource("SettingSwitch") };
            quickAsk.Click += delegate { SetAskQuickLaunchInstance(game, quickAsk.IsChecked == true); };
            var footer = new StackPanel { Margin = new Thickness(3, 10, 3, 0), Children = {
                ToolsNote("Default launch instance"), defaultPicker, ask, quickAsk, hint } };
            DockPanel.SetDock(footer, Dock.Bottom);
            ShowPanel("Choose instance · " + game.Name, new DockPanel { Children = { footer, ToolsScroll(instances) } },
                instances.Children[0] as UIElement, centered: true);
        }

        internal bool ShouldAskQuickLaunchInstance(Game game) => !preferences.RememberQuickLaunchInstanceWithoutPrompt.Contains(game.Id);

        internal void SetAskQuickLaunchInstance(Game game, bool ask)
        {
            var remembered = preferences.RememberQuickLaunchInstanceWithoutPrompt;
            if (ask) remembered.Remove(game.Id);
            else if (!remembered.Contains(game.Id)) remembered.Add(game.Id);
            QueuePreferences();
        }

        internal static string InstanceDisplayName(LaunchProfile profile)
        {
            if (profile == null) return "Vanilla";
            if (profile.ThunderstoreProfileDirectory != null &&
                string.Equals(profile.Name, "Thunderstore · " + Path.GetFileName(profile.ThunderstoreProfileDirectory), StringComparison.Ordinal))
                return Path.GetFileName(profile.ThunderstoreProfileDirectory);
            return profile.Name;
        }

        private Button InstanceChoiceCard(Game game, LaunchProfile profile, Button tile, out Action refreshBadge)
        {
            var picture = new ArtworkBorder { Height = 100, CornerRadius = new CornerRadius(8),
                Artwork = LoadProfileIcon(CurseForgeProfiles.InstanceArtwork(profile), 320) ?? game.Artwork ?? game.DefaultArtwork, Fit = Stretch.UniformToFill };
            var art = new Grid { Children = { picture } };
            string provider = profile?.ModProvider ?? (profile?.ThunderstoreProfileDirectory != null ? "Thunderstore" : null);
            if (provider != null && ModdedProviderArtwork.Value.TryGetValue(provider, out var providerArtwork))
            {
                var logo = new Image { Source = providerArtwork, Width = 24, Height = 24 };
                art.Children.Add(new Border { Background = new SolidColorBrush(Color.FromArgb(230, 17, 24, 23)),
                    CornerRadius = new CornerRadius(6), Padding = new Thickness(4), Margin = new Thickness(6),
                    HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, Child = logo });
            }
            var label = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold };
            label.SetResourceReference(ForegroundProperty, "AppAccentInk");
            var badge = new Border { CornerRadius = new CornerRadius(5), Padding = new Thickness(5, 3, 5, 3),
                Margin = new Thickness(6), HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top, Child = label };
            badge.SetResourceReference(BackgroundProperty, "AppAccent");
            art.Children.Add(badge);
            refreshBadge = () =>
            {
                label.Text = InstanceBadgeLabel(game, profile);
                badge.Visibility = label.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            };
            refreshBadge();
            string name = InstanceDisplayName(profile);
            var card = InstanceCard(art, name, () =>
            {
                ClosePanel();
                if (profile == null) LaunchChoice(game, null, tile, rememberInstance: true);
                else PlayInstance(game, profile, tile, rememberInstance: true);
            });
            AutomationProperties.SetName(card, "Play " + name);
            if (profile?.ThunderstoreProfileDirectory != null && !ThunderstoreProfiles.Ready(profile.ThunderstoreProfileDirectory, profile.Executable))
                card.ToolTip = "Start this profile in Thunderstore once to prepare its mod loader.";
            return card;
        }

        private Button InstanceCard(FrameworkElement art, string title, Action select)
        {
            var heading = new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap, Margin = new Thickness(3, 8, 0, 2) };
            var card = new Button { Style = (Style)FindResource("WhatsNewCardButton"),
                Padding = new Thickness(7), Margin = new Thickness(4),
                Content = new StackPanel { Children = { art, heading } } };
            card.Click += delegate { select(); };
            return card;
        }
    }
}
