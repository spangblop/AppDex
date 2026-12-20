using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
            if (button.DataContext is Game opening && Shell.IsEnabled && !massEditMode && CancelPendingLaunch(opening))
            {
                CloseTilePlayMenu();
                return;
            }
            if (button.DataContext is Game game && game.IsWebsite)
                Launch(game, button.TemplatedParent as Button);
            else if (button.DataContext is Game withInstances && withInstances.Settings.LaunchProfiles.Any() &&
                Shell.IsEnabled && !massEditMode)
                OpenInstanceChooser(withInstances, button.TemplatedParent as Button);
            else if (CanShowTilePlayMenu(button))
                ShowTilePlayMenu(button, focus: true);
        }

        private bool CanShowTilePlayMenu(Button button) => button.IsVisible && button.IsEnabled &&
            !massEditMode && Shell.IsEnabled && !IsMenuOpen && tileDrag == null &&
            button.DataContext is Game game && !game.IsOpening && !pending.ContainsKey(game) && !game.IsWebsite && !game.Settings.LaunchProfiles.Any();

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
            if (game.HasVanillaLaunch) yield return new MenuChoice("Play vanilla", () => LaunchChoice(game, null, tile, rememberInstance: true), selected == null);
            foreach (var profile in game.Settings.LaunchProfiles)
                yield return new MenuChoice("Play " + profile.Name, () => PlayInstance(game, profile, tile, rememberInstance: true),
                    ReferenceEquals(profile, selected));
            yield return new MenuChoice("Add new instance", () => EditProfile(game, null, false, addInstance: true));
            var first = game.Settings.LaunchProfiles.FirstOrDefault();
            if (first != null) yield return new MenuChoice("Edit instances…", () => EditProfile(game, first, false));
        }

        private const string VanillaDefault = "vanilla";

        internal static string InstanceDefaultKey(LaunchProfile profile) => profile?.InstanceId ?? VanillaDefault;

        internal string DefaultInstanceId(Game game)
        {
            if (!preferences.DefaultInstances.TryGetValue(game.Id, out string id)) return null;
            return id == VanillaDefault && game.HasVanillaLaunch || game.Settings.LaunchProfiles.Any(item => item.InstanceId == id) ? id : null;
        }

        internal void SetDefaultInstance(Game game, string id)
        {
            if (id == null) preferences.DefaultInstances.Remove(game.Id);
            else if (id == VanillaDefault && game.HasVanillaLaunch || game.Settings.LaunchProfiles.Any(item => item.InstanceId == id))
                preferences.DefaultInstances[game.Id] = id;
            game.SetPreferredInstance(PreferredInstance(game)?.InstanceId);
            QueuePreferences();
        }

        private LaunchProfile LastLaunchedInstance(Game game) => preferences.SelectedInstances.TryGetValue(game.Id, out string id)
            ? game.Settings.LaunchProfiles.FirstOrDefault(item => item.InstanceId == id) : null;

        internal string InstanceBadgeLabel(Game game, LaunchProfile profile)
        {
            if (DefaultInstanceId(game) == InstanceDefaultKey(profile)) return "Default";
            if (profile != null ? ReferenceEquals(LastLaunchedInstance(game), profile) : game.Launches > 0 && LastLaunchedInstance(game) == null)
                return "Last used";
            return "";
        }

        internal LaunchProfile PreferredInstance(Game game)
        {
            string defaultId = DefaultInstanceId(game);
            if (defaultId == VanillaDefault) return null;
            var instance = defaultId == null ? LastLaunchedInstance(game) :
                game.Settings.LaunchProfiles.FirstOrDefault(item => item.InstanceId == defaultId);
            return instance ?? (game.HasVanillaLaunch ? null : game.Settings.LaunchProfiles.FirstOrDefault());
        }

        private void RememberInstance(Game game, LaunchProfile profile)
        {
            if (profile == null)
            {
                if (preferences.SelectedInstances.Remove(game.Id))
                {
                    game.SetPreferredInstance(PreferredInstance(game)?.InstanceId);
                    QueuePreferences();
                }
            }
            else if ((!preferences.SelectedInstances.TryGetValue(game.Id, out string id) || id != profile.InstanceId) &&
                game.Settings.LaunchProfiles.Any(instance => instance.InstanceId == profile.InstanceId))
            {
                preferences.SelectedInstances[game.Id] = profile.InstanceId;
                game.SetPreferredInstance(PreferredInstance(game)?.InstanceId);
                QueuePreferences();
            }
        }

        private void PlayInstance(Game game, LaunchProfile profile, Button tile, bool rememberInstance = false)
        {
            if (CancelPendingLaunch(game)) return;
            if (game.Playing || IsMinecraftProviderProfile(profile) || profile.ThunderstoreProfileDirectory != null || string.IsNullOrWhiteSpace(profile.Executable) || File.Exists(profile.Executable))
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
