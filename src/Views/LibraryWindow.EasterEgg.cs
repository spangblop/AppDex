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

        private static bool IsSlashKey(Key key, ModifierKeys modifiers)
        {
            short mapping = VkKeyScan('/');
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

            int slashes = 0;
            KeyEventHandler reveal = (sender, e) =>
            {
                if (!panelOpen || QuitLayer.IsVisible || !feedback.IsMouseOver ||
                    preferences.EasterEgg == EasterEggState.Triggered || enable.IsVisible) return;
                Key key = e.Key == Key.System ? e.SystemKey : e.Key;
                if (!IsSlashKey(key, e.KeyboardDevice.Modifiers))
                {
                    if (key < Key.LeftShift || key > Key.RightAlt) slashes = 0;
                    return;
                }
                e.Handled = true;
                if (!e.IsRepeat && ++slashes == 3)
                {
                    slashes = 0;
                    enable.Visibility = Visibility.Visible;
                    Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
                    {
                        if (enable.IsVisible) enable.BringIntoView();
                    }));
                }
            };
            feedback.MouseLeave += delegate { slashes = 0; };
            feedback.Loaded += delegate { AddHandler(Keyboard.PreviewKeyDownEvent, reveal, handledEventsToo: true); };
            feedback.Unloaded += delegate { RemoveHandler(Keyboard.PreviewKeyDownEvent, reveal); };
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
