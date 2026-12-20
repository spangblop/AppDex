using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        internal void HandleController(ControllerCommand command)
        {
            if (command == ControllerCommand.Back)
            {
                if (QuitLayer.IsVisible) DismissQuit();
                else if (panelOpen) ClosePanel();
                else if (IsMenuOpen) CloseMenu();
                else if (tilePlayMenuAnchor != null) CloseTilePlayMenu(restoreFocus: true);
                else if (massEditMode) SetMassEditMode(false);
                else if (activeGroupId != null) NavigateToLibrary();
                return;
            }

            var focused = Keyboard.FocusedElement as FrameworkElement;
            if (command == ControllerCommand.Options)
            {
                if (!Shell.IsEnabled || IsMenuOpen || focused == null) return;
                if (focused.DataContext is Game game) ShowMenu(focused, null, AppOptions(game));
                else if (focused.DataContext is AppGroup group) ShowMenu(focused, null, GroupOptions(group));
                return;
            }
            if (command == ControllerCommand.Select)
            {
                if (focused is CheckBox toggle && toggle.IsEnabled) toggle.IsChecked = toggle.IsChecked != true;
                else if (focused is ButtonBase button && button.IsEnabled)
                {
                    if ((IsCinematic || IsWorkshop) && button is Button card && visible.Contains(card) && card.DataContext is Game game)
                        Launch(game, card);
                    else button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
                }
                else if (focused is ComboBox picker && picker.IsEnabled) picker.IsDropDownOpen = !picker.IsDropDownOpen;
                else if (Shell.IsEnabled && !IsMenuOpen) (visible.FirstOrDefault() ?? moddedInstanceAddButton ?? easterEggTile)?.Focus();
                return;
            }

            FocusNavigationDirection direction;
            switch (command)
            {
                case ControllerCommand.Up: direction = FocusNavigationDirection.Up; break;
                case ControllerCommand.Down: direction = FocusNavigationDirection.Down; break;
                case ControllerCommand.Left: direction = FocusNavigationDirection.Left; break;
                case ControllerCommand.Right: direction = FocusNavigationDirection.Right; break;
                default: return;
            }
            if (Shell.IsEnabled && !IsMenuOpen && MoveBetweenCards(direction)) return;
            if (focused != null && focused.MoveFocus(new TraversalRequest(direction)))
            {
                (Keyboard.FocusedElement as FrameworkElement)?.BringIntoView();
                return;
            }
            if (Shell.IsEnabled && !IsMenuOpen && !Covers.Children.OfType<Button>().Any(tile => tile.IsKeyboardFocusWithin) &&
                moddedInstanceTile?.IsKeyboardFocusWithin != true)
                (visible.FirstOrDefault() ?? moddedInstanceAddButton ?? easterEggTile)?.Focus();
        }

        private bool MoveBetweenCards(FocusNavigationDirection direction)
        {
            var cards = new[] { moddedInstanceAddButton }.Concat(moddedProviderCards.Select(card => card.Button)).Concat(Covers.Children.OfType<Button>()).Concat(Pinned.Children.OfType<Button>())
                .Where(button => button != null && button.IsVisible && button.IsEnabled && button.IsHitTestVisible).ToArray();
            var current = cards.FirstOrDefault(button => button.IsKeyboardFocusWithin);
            if (current == null) return false;
            bool horizontal = direction == FocusNavigationDirection.Left || direction == FocusNavigationDirection.Right;
            int sign = direction == FocusNavigationDirection.Left || direction == FocusNavigationDirection.Up ? -1 : 1;
            Point origin = CardCenter(current);
            var next = cards.Where(button => button != current).Select(button =>
            {
                Vector offset = CardCenter(button) - origin;
                return new { Card = button, Along = sign * (horizontal ? offset.X : offset.Y),
                    Across = Math.Abs(horizontal ? offset.Y : offset.X) };
            }).Where(candidate => candidate.Along > 8)
              .OrderBy(candidate => candidate.Along + candidate.Across * 2)
              .FirstOrDefault();
            if (next == null) return false;
            next.Card.Focus();
            next.Card.BringIntoView();
            return true;
        }

        private Point CardCenter(Button card) => card.TranslatePoint(new Point(card.ActualWidth / 2, card.ActualHeight / 2), Page);
    }
}
