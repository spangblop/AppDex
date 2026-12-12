using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private readonly DispatcherTimer tilePlayMenuTimer = new DispatcherTimer(DispatcherPriority.Input)
        {
            Interval = TimeSpan.FromMilliseconds(180)
        };
        private Button pendingTilePlayMenu;
        private Button tilePlayMenuAnchor;
        private double tilePlayMenuOffset;
        private int tilePlayMenuTransition;

        private void ShowVersionOneIntro()
        {
            if (preferences.SawVersionOneIntro || !IsVisible || panelOpen ||
                IsMenuOpen || tilePlayMenuAnchor != null || QuitLayer.IsVisible) return;

            var instances = IntroFeature("You can now add several instances per game for mods.",
                "InstancePreview.png", "Play menu highlighting Add new instance",
                "Hover over the Play button and choose Add new instance.", 156);
            var customization = IntroFeature("Customize Quick Launch",
                "QuickLaunchPreview.png", "Quick Launch with its Customize button highlighted",
                "Choose a list or tiles, pick which games appear, and adjust the look.", 145);
            var customize = SmallButton("Open Quick Launch settings");
            customize.HorizontalAlignment = HorizontalAlignment.Left;
            customize.Margin = new Thickness(0, 9, 0, 0);
            customize.Click += delegate { OpenQuickLaunchCustomization(); };
            ((StackPanel)customization.Child).Children.Add(customize);

            var done = SmallButton("Got it");
            done.HorizontalAlignment = HorizontalAlignment.Right;
            done.Margin = new Thickness(0, 12, 0, 0);
            done.Click += delegate { ClosePanel(); };
            DockPanel.SetDock(done, Dock.Bottom);
            var content = new DockPanel { Children = { done, ToolsScroll(new StackPanel { Children = { instances, customization } }) } };
            ShowPanel("New", content, done);
            RevealIntroCard(instances, 5, 260);
            RevealIntroCard(customization, 9, 365);
            preferences.SawVersionOneIntro = true;
            QueuePreferences();
        }

        private Border IntroFeature(string title, string imageFile, string imageDescription, string description, double imageHeight)
        {
            var heading = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, FontSize = 16, FontWeight = FontWeights.SemiBold };
            var preview = new Image {
                Source = new BitmapImage(new Uri("pack://application:,,,/AppDex;component/Assets/" + imageFile)),
                Stretch = Stretch.Uniform, MaxHeight = imageHeight, Margin = new Thickness(0, 9, 0, 8)
            };
            System.Windows.Automation.AutomationProperties.SetName(preview, imageDescription);
            var detail = new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap };
            detail.SetResourceReference(ForegroundProperty, "AppMuted");
            return new Border {
                Style = (Style)FindResource("SettingsCard"),
                Child = new StackPanel { Children = { heading, preview, detail } }
            };
        }

        private void RevealIntroCard(Border card, double offset, int milliseconds)
        {
            if (preferences.Appearance.Motion <= 0) return;
            var slide = new TranslateTransform();
            card.RenderTransform = slide;
            AnimateOffset(slide, TranslateTransform.YProperty, offset, 0, milliseconds);
            card.BeginAnimation(OpacityProperty, Motion(.55, 1, milliseconds));
        }

        private void TilePlayMouseEnter(object sender, MouseEventArgs e)
        {
            var button = (Button)sender;
            if (ReferenceEquals(button, tilePlayMenuAnchor))
            {
                tilePlayMenuTimer.Stop();
                pendingTilePlayMenu = null;
            }
            else if (IsActive && CanShowTilePlayMenu(button)) ScheduleTilePlayMenu(button);
        }

        private void TilePlayMouseLeave(object sender, MouseEventArgs e)
        {
            if (ReferenceEquals(sender, pendingTilePlayMenu) || ReferenceEquals(sender, tilePlayMenuAnchor))
                ScheduleTilePlayMenu(null);
        }

        private void TilePlayMenuMouseEnter(object sender, MouseEventArgs e)
        {
            tilePlayMenuTimer.Stop();
            pendingTilePlayMenu = null;
        }

        private void TilePlayMenuMouseLeave(object sender, MouseEventArgs e)
        {
            if (tilePlayMenuAnchor != null) ScheduleTilePlayMenu(null);
        }

        private void ScheduleTilePlayMenu(Button button)
        {
            pendingTilePlayMenu = button;
            tilePlayMenuTimer.Stop();
            tilePlayMenuTimer.Start();
        }

        private void UpdateTilePlayMenu(object sender, EventArgs e)
        {
            tilePlayMenuTimer.Stop();
            var next = pendingTilePlayMenu;
            pendingTilePlayMenu = null;
            if (next != null && next.IsMouseOver && CanShowTilePlayMenu(next))
                ShowTilePlayMenu(next, focus: false);
            else if (tilePlayMenuAnchor?.IsMouseOver != true && !TilePlayMenu.IsMouseOver)
                CloseTilePlayMenu();
        }

        private void TilePlayClick(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            var button = (Button)sender;
            if (button.DataContext is Game game && game.IsWebsite)
                Launch(game, button.TemplatedParent as Button);
            else if (CanShowTilePlayMenu(button))
                ShowTilePlayMenu(button, focus: true);
        }

        private bool CanShowTilePlayMenu(Button button) => button.IsVisible && button.IsEnabled &&
            Shell.IsEnabled && !IsMenuOpen && tileDrag == null &&
            button.DataContext is Game game && !game.IsWebsite;

        private void ShowTilePlayMenu(Button anchor, bool focus)
        {
            tilePlayMenuTimer.Stop();
            pendingTilePlayMenu = null;
            if (!ReferenceEquals(tilePlayMenuAnchor, anchor))
            {
                CloseTilePlayMenu();
                tilePlayMenuTransition++;
                TilePlayChoices.Children.Clear();
                tilePlayMenuAnchor = anchor;
                anchor.Unloaded += TilePlayAnchorUnloaded;
                var tile = anchor.TemplatedParent as Button;
                var game = (Game)anchor.DataContext;
                foreach (var choice in TilePlayOptions(game, tile))
                {
                    var option = new Button {
                        Content = new TextBlock {
                            Text = choice.Selected ? "✓  " + choice.Label : choice.Label, TextTrimming = TextTrimming.CharacterEllipsis
                        },
                        Style = (Style)FindResource("DropdownMenuOption")
                    };
                    System.Windows.Automation.AutomationProperties.SetName(option, choice.Selected ? choice.Label + ", selected" : choice.Label);
                    option.Click += delegate
                    {
                        CloseTilePlayMenu(restoreFocus: true);
                        choice.Select();
                    };
                    TilePlayChoices.Children.Add(option);
                }
                TilePlayMenuLayer.IsHitTestVisible = true;
                TilePlayMenuLayer.Visibility = Visibility.Visible;
                tilePlayMenuOffset = PositionTilePlayMenu(anchor);
                UiMotion.Reveal(TilePlayMenu, TilePlayMenuMotion, tilePlayMenuOffset);
            }
            if (focus) TilePlayChoices.Children.OfType<Button>().FirstOrDefault()?.Focus();
        }

        private double PositionTilePlayMenu(Button anchor)
        {
            const double gap = 5;
            var top = anchor.TranslatePoint(new Point(), Page);
            var bottom = anchor.TranslatePoint(new Point(anchor.ActualWidth, anchor.ActualHeight), Page);
            double above = top.Y - gap * 2;
            double below = Page.ActualHeight - bottom.Y - gap * 2;
            TilePlayMenu.MaxWidth = Math.Max(TilePlayMenu.MinWidth, Math.Min(285, Page.ActualWidth - gap * 2));
            TilePlayMenu.MaxHeight = Math.Max(40, Math.Min(280, Math.Max(above, below)));
            TilePlayMenu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = TilePlayMenu.DesiredSize;
            double x = Math.Max(gap, Math.Min(bottom.X - size.Width, Page.ActualWidth - size.Width - gap));
            bool opensBelow = size.Height <= below;
            double y = opensBelow ? bottom.Y + gap : Math.Max(gap, top.Y - size.Height - gap);
            Canvas.SetLeft(TilePlayMenu, x);
            Canvas.SetTop(TilePlayMenu, y);
            return opensBelow ? -6 : 6;
        }

        private void DismissTilePlayMenuOnClick(object sender, MouseButtonEventArgs e)
        {
            if (tilePlayMenuAnchor != null && !tilePlayMenuAnchor.IsMouseOver && !TilePlayMenu.IsMouseOver)
                CloseTilePlayMenu();
        }

        private void TilePlayAnchorUnloaded(object sender, RoutedEventArgs e) => CloseTilePlayMenu();

        private void CloseTilePlayMenu(bool restoreFocus = false)
        {
            tilePlayMenuTimer.Stop();
            pendingTilePlayMenu = null;
            var anchor = tilePlayMenuAnchor;
            if (anchor == null) return;
            tilePlayMenuAnchor = null;
            anchor.Unloaded -= TilePlayAnchorUnloaded;
            TilePlayMenuLayer.IsHitTestVisible = false;
            int transition = ++tilePlayMenuTransition;
            UiMotion.Dismiss(TilePlayMenu, TilePlayMenuMotion, tilePlayMenuOffset, delegate
            {
                if (transition != tilePlayMenuTransition) return;
                TilePlayMenuLayer.Visibility = Visibility.Collapsed;
                TilePlayChoices.Children.Clear();
            });
            if (restoreFocus && anchor.IsVisible && anchor.IsEnabled) anchor.Focus();
            RefreshIdleArtwork();
        }

        private IEnumerable<MenuChoice> TilePlayOptions(Game game, Button tile)
        {
            var selected = PreferredInstance(game);
            yield return new MenuChoice("Play vanilla", () => LaunchChoice(game, null, tile, rememberInstance: true), selected == null);
            foreach (var profile in game.Settings.LaunchProfiles)
                yield return new MenuChoice("Play " + profile.Name, () => PlayInstance(game, profile, tile, rememberInstance: true),
                    ReferenceEquals(profile, selected));
            yield return new MenuChoice("Add new instance", () => EditProfile(game, null, false, addInstance: true));
            var first = game.Settings.LaunchProfiles.FirstOrDefault();
            if (first != null) yield return new MenuChoice("Edit instances…", () => EditProfile(game, first, false));
        }

        internal LaunchProfile PreferredInstance(Game game) =>
            preferences.SelectedInstances.TryGetValue(game.Id, out string id)
                ? game.Settings.LaunchProfiles.FirstOrDefault(instance => instance.InstanceId == id) : null;

        private void RememberInstance(Game game, LaunchProfile profile)
        {
            if (profile == null)
            {
                if (preferences.SelectedInstances.Remove(game.Id))
                {
                    game.SetPreferredInstance(null);
                    QueuePreferences();
                }
            }
            else if ((!preferences.SelectedInstances.TryGetValue(game.Id, out string id) || id != profile.InstanceId) &&
                game.Settings.LaunchProfiles.Any(instance => instance.InstanceId == profile.InstanceId))
            {
                preferences.SelectedInstances[game.Id] = profile.InstanceId;
                game.SetPreferredInstance(profile.InstanceId);
                QueuePreferences();
            }
        }

        private void PlayInstance(Game game, LaunchProfile profile, Button tile, bool rememberInstance = false)
        {
            if (pending.ContainsKey(game)) return;
            if (game.Playing || string.IsNullOrWhiteSpace(profile.Executable) || File.Exists(profile.Executable))
                LaunchChoice(game, profile, tile, rememberInstance);
            else
                LocateInstanceExecutable(game, profile, tile, rememberInstance);
        }

        private void LocateInstanceExecutable(Game game, LaunchProfile profile, Button tile, bool rememberInstance)
        {
            if (catalog.LoadError != null) { AnnounceError(catalog.LoadError); return; }
            var picker = new OpenFileDialog {
                Title = "Locate the executable for " + profile.Name,
                Filter = "Windows executables (*.exe)|*.exe",
                CheckFileExists = true
            };
            if (picker.ShowDialog(this) != true) return;
            try
            {
                if (!Games.Contains(game)) throw new InvalidOperationException("The game is no longer available.");
                var draft = game.Settings.Copy();
                var instance = draft.LaunchProfiles.FirstOrDefault(candidate => candidate.InstanceId == profile.InstanceId);
                if (instance == null) throw new InvalidOperationException("The instance is no longer available.");
                instance.Executable = picker.FileName;
                var saved = catalog.Save(draft, null);
                GameShortcutsChanged?.Invoke();
                LaunchChoice(game, saved.Settings.LaunchProfiles.First(candidate => candidate.InstanceId == instance.InstanceId), tile, rememberInstance);
            }
            catch (Exception error) { AnnounceError("Couldn't update the instance. " + error.Message); }
        }
    }
}
