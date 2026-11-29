using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private Button easterEggTile;
        private Button fadingEasterEggTile;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern short VkKeyScan(char character);

        private static bool MatchesKey(char character, Key key, ModifierKeys modifiers)
        {
            short mapping = VkKeyScan(character);
            if (mapping == -1 || (mapping & 0xff) != KeyInterop.VirtualKeyFromKey(key)) return false;

            // VkKeyScan puts the required Shift, Ctrl, and Alt bits in the high byte.
            var required = ModifierKeys.None;
            if ((mapping & 0x100) != 0) required |= ModifierKeys.Shift;
            if ((mapping & 0x200) != 0) required |= ModifierKeys.Control;
            if ((mapping & 0x400) != 0) required |= ModifierKeys.Alt;
            return (mapping & 0xf800) == 0 && modifiers == required;
        }

        private CheckBox CreateEasterEggDeveloperToggle(Button feedback)
        {
            bool unlocked = preferences.EasterEgg == EasterEggState.Unlocked || preferences.EasterEgg == EasterEggState.Armed;
            var enable = new CheckBox {
                Content = "Enable", IsChecked = unlocked, Margin = new Thickness(0, 10, 0, 0),
                Visibility = unlocked ? Visibility.Visible : Visibility.Collapsed
            };
            enable.SetResourceReference(ForegroundProperty, "AppText");
            RoutedEventHandler change = delegate
            {
                if (enable.Visibility != Visibility.Visible || preferences.EasterEgg == EasterEggState.Triggered) return;
                preferences.EasterEgg = enable.IsChecked == true ? EasterEggState.Unlocked : EasterEggState.Hidden;
                CommitPreferences();
            };
            enable.Checked += change;
            enable.Unchecked += change;

            int presses = 0;
            char sequence = '\0';
            KeyEventHandler handleGesture = (sender, e) =>
            {
                if (!panelOpen || QuitLayer.IsVisible || !feedback.IsMouseOver) return;
                Key key = e.Key == Key.System ? e.SystemKey : e.Key;
                var modifiers = e.KeyboardDevice.Modifiers;
                bool canReveal = preferences.EasterEgg != EasterEggState.Triggered && !enable.IsVisible;
                char gesture = MatchesKey('?', key, modifiers) ? '?' :
                    canReveal && MatchesKey('/', key, modifiers) ? '/' : '\0';
                if (gesture == '\0')
                {
                    if (key < Key.LeftShift || key > Key.RightAlt) presses = 0;
                    return;
                }

                e.Handled = true;
                if (e.IsRepeat) return;
                if (gesture != sequence)
                {
                    sequence = gesture;
                    presses = 0;
                }
                if (++presses != 3) return;
                presses = 0;

                if (gesture == '?')
                {
                    enable.Visibility = Visibility.Collapsed;
                    enable.IsChecked = false;
                    preferences.EasterEgg = EasterEggState.Hidden;
                    fadingEasterEggTile = null;
                    CommitPreferences();
                    return;
                }

                enable.Visibility = Visibility.Visible;
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                {
                    if (enable.IsVisible) enable.BringIntoView();
                }));
            };
            feedback.MouseLeave += delegate { presses = 0; };
            feedback.Loaded += delegate { AddHandler(Keyboard.PreviewKeyDownEvent, handleGesture, handledEventsToo: true); };
            feedback.Unloaded += delegate { RemoveHandler(Keyboard.PreviewKeyDownEvent, handleGesture); };
            return enable;
        }

        private void AddEasterEggTile()
        {
            easterEggTile = fadingEasterEggTile;
            if (easterEggTile == null)
            {
                easterEggTile = new Button {
                    Content = "??????", Style = (Style)FindResource("EasterEggButton"),
                    Margin = new Thickness(0, 0, preferences.Appearance.Gap, preferences.Appearance.Gap)
                };
                TileHover.Attach(easterEggTile, preferences.Appearance);
                easterEggTile.Click += TriggerEasterEgg;
            }
            Covers.Children.Add(easterEggTile);
        }

        private void TriggerEasterEgg(object sender, RoutedEventArgs e)
        {
            if (preferences.EasterEgg != EasterEggState.Armed) return;
            var tile = (Button)sender;
            preferences.EasterEgg = EasterEggState.Triggered;
            QueuePreferences();
            uiSounds.Play(UiCue.Vanish);
            fadingEasterEggTile = tile;
            tile.IsEnabled = false;
            tile.Opacity = 0;
            var fade = Motion(1, 0, 850);
            fade.Completed += delegate
            {
                if (!ReferenceEquals(fadingEasterEggTile, tile)) return;
                fadingEasterEggTile = null;
                RenderLibrary();
            };
            tile.BeginAnimation(OpacityProperty, fade);
        }
    }
}
