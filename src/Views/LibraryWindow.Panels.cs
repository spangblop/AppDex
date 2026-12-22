using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private sealed class MenuChoice
        {
            internal readonly string Label;
            internal readonly Action Select;
            internal readonly bool Selected;
            internal readonly string ToolTip;
            internal MenuChoice(string label, Action select, bool selected = false, string toolTip = null)
            { Label = label; Select = select; Selected = selected; ToolTip = toolTip; }
        }

        private IInputElement panelFocus;
        private IInputElement menuFocus;
        private readonly Control[] headerDropdowns;
        private ToggleButton openDropdown;
        private IInputElement quitFocus;
        private int panelTransition;
        private int launchNoticeVersion;
        private bool panelOpen;
        private bool IsMenuOpen => MenuLayer.IsVisible && MenuLayer.IsHitTestVisible;

        private DoubleAnimation Motion(double from, double to, int milliseconds) =>
            UiMotion.Ease(from, to, milliseconds, preferences.Appearance.Motion);

        private void ShowErrorToast(string message) => ShowToast(message, error: true);

        private void ShowInfoToast(string message) => ShowToast(message, error: false);

        private void ShowToast(string message, bool error)
        {
            int version = ++launchNoticeVersion;
            LaunchNotice.BeginAnimation(OpacityProperty, null);
            LaunchNotice.SetResourceReference(Border.BorderBrushProperty, error ? "AppDanger" : "AppAccent");
            LaunchNoticeErrorArtwork.Visibility = error ? Visibility.Visible : Visibility.Collapsed;
            LaunchNoticeSuccess.Visibility = error ? Visibility.Collapsed : Visibility.Visible;
            LaunchNoticeText.Text = message;
            LaunchNotice.Opacity = 1;
            LaunchNotice.Visibility = Visibility.Visible;
            var fade = Motion(1, 0, 420);
            fade.BeginTime = TimeSpan.FromSeconds(error ? 4 : 6);
            fade.Completed += delegate
            {
                if (version != launchNoticeVersion) return;
                LaunchNotice.Visibility = Visibility.Collapsed;
                LaunchNoticeText.Text = "";
            };
            LaunchNotice.BeginAnimation(OpacityProperty, fade);
            PlayUiSound(UiCue.Notice);
        }

        private void AnimateOffset(TranslateTransform transform, DependencyProperty property, double from, double to, int milliseconds)
        {
            transform.BeginAnimation(property, null);
            transform.SetValue(property, to);
            if (preferences.Appearance.Motion > 0 && Math.Abs(from - to) > .25)
                transform.BeginAnimation(property, Motion(from, to, milliseconds));
        }

        private void ShowPanel(string title, FrameworkElement content, UIElement initialFocus = null, bool centered = false)
        {
            HighlightAppearance(AppearanceTarget.None);
            CloseTilePlayMenu();
            CloseMenu();
            EndTileDrag(false);
            if (!panelOpen) panelFocus = Keyboard.FocusedElement;
            panelTransition++;
            panelOpen = true;
            Drawer.HorizontalAlignment = centered ? HorizontalAlignment.Center : HorizontalAlignment.Right;
            Drawer.VerticalAlignment = centered ? VerticalAlignment.Center : VerticalAlignment.Stretch;
            ResizeDrawer(Page.ActualWidth);
            DrawerTitle.Text = title;
            DrawerContent.Content = content;
            PanelLayer.Visibility = Visibility.Visible;
            UpdateInputAvailability();
            double scrim = centered ? .75 : (content is SettingsPane || content is QuickLaunchSettingsPane ? .42 : 1);
            PanelScrim.Opacity = scrim;
            PanelScrim.BeginAnimation(OpacityProperty, Motion(0, scrim, UiMotion.OpenMilliseconds));
            AnimateOffset(DrawerMotion, TranslateTransform.XProperty, centered ? 0 : 26, 0, UiMotion.OpenMilliseconds);
            Drawer.Opacity = 1;
            Drawer.BeginAnimation(OpacityProperty, Motion(.55, 1, UiMotion.OpenMilliseconds));
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(delegate
            {
                if (!panelOpen || !ReferenceEquals(DrawerContent.Content, content)) return;
                if (initialFocus is FrameworkElement target) target.BringIntoView();
                (initialFocus ?? CloseDrawerButton).Focus();
            }));
        }

        private void ResizeDrawer(double available)
        {
            if (available <= 0) return;
            double maxWidth = Drawer.HorizontalAlignment == HorizontalAlignment.Center ? 830 : 490;
            Drawer.Width = Math.Min(maxWidth, Math.Max(0, available - Drawer.Margin.Left - Drawer.Margin.Right));
        }

        private void ClosePanel()
        {
            if (!panelOpen) return;
            SaveFeedbackDraft();
            ClearModdedProviderSelection();
            HighlightAppearance(AppearanceTarget.None);
            var settings = DrawerContent.Content as SettingsPane;
            if (settings != null) settings.CommitAppearance();
            panelOpen = false;
            int transition = ++panelTransition;
            double scrim = PanelScrim.Opacity;
            PanelScrim.Opacity = 0;
            PanelScrim.BeginAnimation(OpacityProperty, Motion(scrim, 0, UiMotion.CloseMilliseconds));
            double from = DrawerMotion.X;
            DrawerMotion.BeginAnimation(TranslateTransform.XProperty, null);
            var motion = Motion(from, Drawer.HorizontalAlignment == HorizontalAlignment.Center ? 0 : 20, UiMotion.CloseMilliseconds);
            motion.Completed += delegate
            {
                if (transition != panelTransition) return;
                PanelLayer.Visibility = Visibility.Collapsed;
                DrawerContent.Content = null;
                DrawerMotion.X = 0;
                UpdateInputAvailability();
                if (!QuitLayer.IsVisible) RestoreFocus(panelFocus);
                panelFocus = null;
                QueueWhatsNew();
            };
            DrawerMotion.BeginAnimation(TranslateTransform.XProperty, motion);
            double opacity = Drawer.Opacity;
            Drawer.Opacity = 0;
            Drawer.BeginAnimation(OpacityProperty, Motion(opacity, 0, UiMotion.CloseMilliseconds));
        }

        private void RestoreFocus(IInputElement target)
        {
            var element = target as FrameworkElement;
            if (element == null || !element.IsVisible || !element.IsEnabled || !element.Focus()) SearchBox.Focus();
        }

        private void CloseDrawer(object sender, RoutedEventArgs e) { ClosePanel(); }

        private void UpdateInputAvailability()
        {
            bool quitOpen = QuitLayer.Visibility == Visibility.Visible;
            Shell.IsEnabled = !quitOpen && PanelLayer.Visibility != Visibility.Visible;
            if (!Shell.IsEnabled) EndArtworkHover();
            else RefreshIdleArtwork();
            PanelLayer.IsEnabled = !quitOpen;
        }

        internal void ConfirmQuit()
        {
            if (preferences.SkipQuitConfirmation)
            {
                QuitRequested?.Invoke();
                return;
            }
            if (QuitLayer.Visibility == Visibility.Visible) return;
            CloseTilePlayMenu();
            HighlightAppearance(AppearanceTarget.None);
            CloseMenu();
            EndTileDrag(false);
            quitFocus = Keyboard.FocusedElement;
            QuitLayer.Visibility = Visibility.Visible;
            UpdateInputAvailability();
            KeepOpenButton.Focus();
        }

        private void DismissQuit()
        {
            QuitLayer.Visibility = Visibility.Collapsed;
            UpdateInputAvailability();
            RestoreFocus(quitFocus);
            quitFocus = null;
            QueueWhatsNew();
        }

        private void KeepOpen(object sender, RoutedEventArgs e) { DismissQuit(); }

        private void AcceptQuit(object sender, RoutedEventArgs e)
        {
            if (QuitLayer.Visibility == Visibility.Visible) QuitRequested?.Invoke();
        }

        private void DismissPanelOnBackdrop(object sender, MouseButtonEventArgs e)
        {
            ClosePanel();
            e.Handled = true;
        }

        private void AttachOptions(Button button, Func<MenuChoice[]> choices)
        {
            button.PreviewMouseRightButtonUp += delegate(object sender, MouseButtonEventArgs e)
            {
                ShowMenu(button, e.GetPosition(Page), choices());
                e.Handled = true;
            };
            button.PreviewKeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Key != Key.Apps && (e.Key != Key.F10 || Keyboard.Modifiers != ModifierKeys.Shift)) return;
                ShowMenu(button, null, choices());
                e.Handled = true;
            };
        }

        private void ShowMenu(FrameworkElement anchor, Point? cursor, params MenuChoice[] choices)
        {
            ShowMenu(anchor, cursor, false, choices);
        }

        private void ShowMenu(FrameworkElement anchor, Point? cursor, bool dropdown, params MenuChoice[] choices)
        {
            var options = new StackPanel();
            foreach (var choice in choices)
            {
                var line = dropdown
                    ? new Button { Content = choice.Label, Style = (Style)FindResource("DropdownMenuOption") }
                    : SmallButton(choice.Label);
                line.HorizontalContentAlignment = HorizontalAlignment.Left;
                line.ToolTip = choice.ToolTip;
                if (!dropdown) line.Margin = new Thickness(0, 0, 0, 3);
                line.Click += delegate { CloseMenu(); choice.Select(); };
                options.Children.Add(line);
            }
            ShowPopover(anchor, cursor, options, options.Children.Count == 0 ? null : options.Children[0], dropdown);
        }

        private void PreviewPickerClick(object sender, RoutedEventArgs e) { ShowPreviewNotice((Button)sender); }

        private void ShowPreviewNotice(Button anchor)
        {
            var message = new TextBlock { Text = "This don't work yet", Margin = new Thickness(8, 6, 8, 9),
                TextWrapping = TextWrapping.Wrap, MaxWidth = 190 };
            var ok = SmallButton("OK");
            ok.HorizontalAlignment = HorizontalAlignment.Right;
            ok.Click += delegate { CloseMenu(); };
            ShowPopover(anchor, null, new StackPanel { Children = { message, ok } }, ok);
        }

        private void ShowPopover(FrameworkElement anchor, Point? cursor, FrameworkElement content, UIElement initialFocus, bool dropdown = false)
        {
            CloseTilePlayMenu();
            CloseMenu();
            MenuLayer.Children.Clear();
            menuFocus = Keyboard.FocusedElement;
            var menu = new Border { CornerRadius = new CornerRadius(preferences.Appearance.ControlCorner), Padding = new Thickness(dropdown ? 0 : 5),
                BorderThickness = new Thickness(1), Child = content, MinWidth = dropdown ? anchor.ActualWidth : 174 };
            menu.SetResourceReference(Border.BackgroundProperty, "AppPanel");
            menu.SetResourceReference(Border.BorderBrushProperty, "AppEdge");
            menu.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Point location = cursor ?? anchor.TranslatePoint(new Point(0, anchor.ActualHeight + (dropdown ? 0 : 5)), Page);
            Canvas.SetLeft(menu, Math.Max(2, Math.Min(location.X, Page.ActualWidth - menu.DesiredSize.Width - 5)));
            Canvas.SetTop(menu, Math.Max(2, Math.Min(location.Y, Page.ActualHeight - menu.DesiredSize.Height - 5)));
            MenuLayer.Children.Add(menu);
            openDropdown = dropdown ? anchor as ToggleButton : null;
            if (openDropdown != null) openDropdown.IsChecked = true;
            MenuLayer.IsHitTestVisible = true;
            MenuLayer.Visibility = Visibility.Visible;
            EndArtworkHover();
            var slide = new TranslateTransform();
            menu.RenderTransform = slide;
            UiMotion.Reveal(menu, slide, -6);
            initialFocus?.Focus();
        }

        private void CloseMenu()
        {
            if (!IsMenuOpen) return;
            MenuLayer.IsHitTestVisible = false;
            if (openDropdown != null) openDropdown.IsChecked = false;
            openDropdown = null;
            var menu = (Border)MenuLayer.Children[0];
            UiMotion.Dismiss(menu, (TranslateTransform)menu.RenderTransform, -5, delegate
            {
                if (IsMenuOpen || !MenuLayer.Children.Contains(menu)) return;
                MenuLayer.Children.Clear();
                MenuLayer.Visibility = Visibility.Collapsed;
            });
            RestoreFocus(menuFocus);
            menuFocus = null;
            RefreshIdleArtwork();
            QueueWhatsNew();
        }

        private void SwitchDropdownOnMouseDown(object sender, MouseButtonEventArgs e)
        {
            bool backdrop = ReferenceEquals(e.OriginalSource, MenuLayer);
            var capturedPicker = Mouse.Captured as ComboBox;
            // A ComboBox sends outside clicks to itself while its dropdown has mouse capture.
            bool outsidePicker = capturedPicker?.IsDropDownOpen == true && ReferenceEquals(e.OriginalSource, capturedPicker)
                && Array.IndexOf(headerDropdowns, capturedPicker) >= 0;
            if (!backdrop && !outsidePicker) return;

            var hit = (outsidePicker || openDropdown != null) && e.ChangedButton == MouseButton.Left
                ? Shell.InputHitTest(e.GetPosition(Shell)) as Visual : null;
            var next = hit == null ? null : Array.Find(headerDropdowns,
                dropdown => dropdown.IsEnabled && (ReferenceEquals(dropdown, hit) || dropdown.IsAncestorOf(hit)));
            if (backdrop)
            {
                if (next == openDropdown) next = null;
                e.Handled = true;
                CloseMenu();
            }

            if (next == null || next == capturedPicker) return;
            e.Handled = true;
            if (outsidePicker) capturedPicker.IsDropDownOpen = false;
            next.Focus();
            if (next is ComboBox picker) picker.IsDropDownOpen = true;
            else if (next is ButtonBase button) button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
        }

        private void ShowImportMenu(object sender, RoutedEventArgs e)
        {
            var choices = new System.Collections.Generic.List<MenuChoice>();
            if (!preferences.SyncSteam) choices.Add(new MenuChoice("Import Steam library", () => OpenImport("Steam")));
            if (!preferences.SyncEpic) choices.Add(new MenuChoice("Import Epic Games library", () => OpenImport("Epic")));
            if (choices.Count != 0) ShowMenu((FrameworkElement)sender, null, true, choices.ToArray());
        }

        private void ShowAddMenu(object sender, RoutedEventArgs e)
        {
            ShowMenu((FrameworkElement)sender, null, true,
                new MenuChoice("Add app manually", () => Edit(null)),
                new MenuChoice("Add modded instance", OpenModdedProviderPicker),
                new MenuChoice("Add website", () => EditProfile(null, null, false, addWebsite: true)),
                new MenuChoice("Scan open apps", () => OpenImport("Running")));
        }
    }
}
