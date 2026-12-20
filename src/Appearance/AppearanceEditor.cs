using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace GameShelf
{
    internal sealed class AppearanceEditor : DockPanel
    {
        private enum Section { Tiles, Text, Colors, Layout, Effects, Presets }
        private enum TileSection { Shape, Artwork, Details }

        private static readonly string[] Sections = { "Tiles", "Text", "Colors", "Layout", "Effects", "Presets" };
        private static readonly string[] FontsOnPc = Fonts.SystemFontFamilies.Select(font => font.Source).Concat(new[] { "Papyrus" })
            .Distinct(StringComparer.CurrentCultureIgnoreCase)
            .OrderBy(name => name, StringComparer.CurrentCultureIgnoreCase).ToArray();

        private readonly LibraryPreferences preferences;
        private readonly string dataDirectory;
        private readonly Action apply, resizeTiles, save;
        private readonly DispatcherTimer delay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        private readonly StackPanel fields = new StackPanel();
        private readonly TileAppearancePreview preview = new TileAppearancePreview();
        private readonly UniformGrid navigation = new UniformGrid { Rows = 1, Columns = 6 };
        private readonly UniformGrid tileNavigation = new UniformGrid { Rows = 1, Columns = 3 };
        private readonly RadioButton[] sectionButtons, tileButtons;
        private readonly Border tileNavigationFrame;
        private readonly List<Action> numberReadouts = new List<Action>();
        private readonly ScrollViewer scroll;
        private readonly Button undo;
        private readonly Slider uiScale = new Slider {
            Minimum = 75, Maximum = 150, SmallChange = 5, LargeChange = 10,
            TickFrequency = 5, IsSnapToTickEnabled = true
        };
        private Section section;
        private TileSection tileSection;
        private AppearanceTarget highlightedTarget;
        private ComboBox builtInPicker;
        private AppearancePreset previousAppearance;
        private FrameworkElement highlightedRow;
        private readonly VisualBrush sampleBrush = new VisualBrush { Stretch = Stretch.Uniform };
        private readonly Grid sample = new Grid { Width = 86, Height = 42, Visibility = Visibility.Hidden, IsHitTestVisible = false };
        private readonly AppearanceHighlight sampleHighlight = new AppearanceHighlight();
        private bool dirty, tileSizeDirty;
        internal event Action<AppearanceTarget> HighlightChanged;

        internal AppearanceEditor(LibraryPreferences preferences, Action apply, Action resizeTiles, Action save, string dataDirectory)
        {
            this.preferences = preferences;
            this.dataDirectory = dataDirectory;
            this.apply = apply;
            this.resizeTiles = resizeTiles;
            this.save = save;
            undo = ActionButton("Undo", delegate
            {
                if (previousAppearance == null) return;
                var previous = previousAppearance;
                previousAppearance = null;
                undo.IsEnabled = false;
                ApplyAppearance(previous);
            });
            undo.ToolTip = "Restore the appearance before the last preset or reset.";
            undo.IsEnabled = false;
            var actions = new WrapPanel { Children = {
                ActionButton("Reset appearance", () => StartFrom(AppAppearance.BuiltInPreset(0))), undo
            } };
            sample.Children.Add(new Border { Background = sampleBrush, Margin = new Thickness(4) });
            sample.Children.Add(sampleHighlight);
            SetDock(sample, Dock.Right);
            var footer = new DockPanel { Margin = new Thickness(0, 8, 0, 0), Children = { sample, actions } };
            SetDock(footer, Dock.Bottom);
            Children.Add(footer);

            sectionButtons = AddNavigation(navigation, Sections, index =>
            {
                section = (Section)index;
                LoadSection();
            });
            tileButtons = AddNavigation(tileNavigation, new[] { "Shape", "Artwork", "Details" }, index =>
            {
                tileSection = (TileSection)index;
                LoadSection();
            });
            tileNavigationFrame = NavigationFrame(tileNavigation);
            var content = new StackPanel
            {
                Children = { CreateScaleSlider(), preview, NavigationFrame(navigation), tileNavigationFrame, fields }
            };
            scroll = new ScrollViewer { Content = content, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            var fades = new ScrollEdgeFades { Viewer = scroll };
            fades.SetResourceReference(ScrollEdgeFades.TintProperty, "AppPanel");
            Children.Add(new Grid { Children = { scroll, fades }, ClipToBounds = true });

            preview.PartSelected += OpenPreviewPart;
            preview.Resized += ResizeTile;
            preview.ResizePreviewChanged += RefreshNumbers;
            preview.ResizeFinished += Commit;
            SizeChanged += delegate
            {
                navigation.Rows = ActualWidth < 365 ? 2 : 1;
                navigation.Columns = navigation.Rows == 2 ? 3 : 6;
                preview.SetAvailableHeight(ActualHeight);
            };
            delay.Tick += delegate { Commit(); };
            Unloaded += delegate { ClearHighlight(); Commit(); };
            preview.Reflect(preferences.Appearance);
            LoadSection();
        }

        private DockPanel CreateScaleSlider()
        {
            const string label = "UI scale";
            uiScale.Value = preferences.Scale * 100;
            uiScale.SetResourceReference(StyleProperty, "SettingSlider");
            AutomationProperties.SetName(uiScale, label);
            uiScale.ToolTip = "Sets the base size of the interface. Changes apply when you release the slider.";
            var caption = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            var value = new TextBlock { Text = Percentage(preferences.Scale), Width = 43, TextAlignment = TextAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            value.SetResourceReference(TextBlock.ForegroundProperty, "AppAccentText");
            SetDock(value, Dock.Right);
            var row = new DockPanel { Margin = new Thickness(2, 0, 2, 8), Background = Brushes.Transparent,
                Children = { value, caption, uiScale } };
            Track(row, AppearanceTarget.Scale);

            bool usingPointer = false;
            void ApplyScale()
            {
                double scale = uiScale.Value / 100;
                if (Math.Abs(preferences.Scale - scale) < .0001) return;
                preferences.Scale = scale;
                Changed();
            }
            row.AddHandler(PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler((sender, e) =>
            {
                if (uiScale.IsMouseOver) usingPointer = true;
            }), true);
            row.AddHandler(PreviewMouseLeftButtonUpEvent, new MouseButtonEventHandler((sender, e) =>
            {
                if (!usingPointer) return;
                usingPointer = false;
                ApplyScale();
            }), true);
            uiScale.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((sender, e) => usingPointer = true), true);
            uiScale.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((sender, e) =>
            {
                usingPointer = false;
                if (e.Canceled) uiScale.Value = preferences.Scale * 100;
                else ApplyScale();
            }), true);
            uiScale.ValueChanged += (sender, e) =>
            {
                value.Text = Percentage(e.NewValue / 100);
                if (!usingPointer && !uiScale.IsMouseCaptureWithin) ApplyScale();
            };
            return row;
        }

        private static Border NavigationFrame(UniformGrid choices)
        {
            var frame = new Border { Child = choices, Padding = new Thickness(2),
                BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 9) };
            frame.SetResourceReference(Border.BackgroundProperty, "AppBackground");
            frame.SetResourceReference(Border.BorderBrushProperty, "AppEdge");
            frame.SetResourceReference(Border.CornerRadiusProperty, "AppControlCorner");
            return frame;
        }

        private static RadioButton[] AddNavigation(UniformGrid panel, string[] labels, Action<int> select)
        {
            var buttons = new RadioButton[labels.Length];
            for (int i = 0; i < labels.Length; i++)
            {
                int index = i;
                var button = new RadioButton { Content = labels[i], IsChecked = i == 0 };
                button.SetResourceReference(StyleProperty, "AppearanceChoice");
                button.Checked += delegate { select(index); };
                buttons[i] = button;
                panel.Children.Add(button);
            }
            return buttons;
        }

        private void LoadSection()
        {
            ClearHighlight();
            numberReadouts.Clear();
            fields.Children.Clear();
            tileNavigationFrame.Visibility = section == Section.Tiles ? Visibility.Visible : Visibility.Collapsed;
            var options = preferences.Appearance;
            switch (section)
            {
                case Section.Tiles: TileFields(options); break;
                case Section.Text: TypographyFields(options); break;
                case Section.Colors: ColorFields(options); break;
                case Section.Layout: LayoutFields(options); break;
                case Section.Effects: MotionFields(options); break;
                case Section.Presets: PresetFields(); break;
            }
        }

        private void OpenPreviewPart(TilePreviewPart part)
        {
            if (part == TilePreviewPart.Text)
            {
                sectionButtons[(int)Section.Text].IsChecked = true;
            }
            else
            {
                sectionButtons[(int)Section.Tiles].IsChecked = true;
                tileButtons[part == TilePreviewPart.Artwork ? (int)TileSection.Artwork :
                    part == TilePreviewPart.Details ? (int)TileSection.Details : (int)TileSection.Shape].IsChecked = true;
            }
            var firstCard = (FrameworkElement)fields.Children[0];
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (!firstCard.IsVisible) return;
                double height = Math.Min(firstCard.ActualHeight, scroll.ViewportHeight);
                firstCard.BringIntoView(new Rect(0, 0, 1, height));
            }));
        }

        private void ResizeTile(double width, double height)
        {
            var options = preferences.Appearance;
            var size = options.SnapTileSize(width, height);
            if (size.Width == options.TileShapeWidth && size.Height == options.Height) return;
            if (options.Columns == 0) options.Width = size.Width;
            else options.MaximumWidth = size.Width;
            options.Height = size.Height;
            Changed(tileSizeOnly: true);
        }

        internal void ShowAppearanceSample(FrameworkElement source, HighlightPart part, double radius)
        {
            if (preview.IsVisible)
            {
                double top = preview.TranslatePoint(new Point(), scroll).Y;
                bool inView = top >= 0 && top + preview.ActualHeight <= scroll.ViewportHeight;
                if (preview.ShowHighlight(inView ? highlightedTarget : AppearanceTarget.None)) source = null;
            }
            if (!ReferenceEquals(sampleBrush.Visual, source)) sampleBrush.Visual = source;
            sample.Visibility = source == null ? Visibility.Hidden : Visibility.Visible;
            if (source == null)
            {
                sampleHighlight.Show(Array.Empty<HighlightBox>(), false);
                return;
            }
            double scale = Math.Min((sample.Width - 8) / source.ActualWidth, (sample.Height - 8) / source.ActualHeight);
            double width = source.ActualWidth * scale, height = source.ActualHeight * scale;
            var bounds = new Rect((sample.Width - width) / 2, (sample.Height - height) / 2, width, height);
            sampleHighlight.Show(new[] { new HighlightBox(bounds, part, radius * scale, Rect.Empty) },
                preferences.Appearance.Motion > 0);
        }

        private void ClearHighlight()
        {
            if (highlightedRow == null) return;
            highlightedRow = null;
            highlightedTarget = AppearanceTarget.None;
            preview.ShowHighlight(AppearanceTarget.None);
            HighlightChanged?.Invoke(AppearanceTarget.None);
        }

        private StackPanel Card(string heading)
        {
            var panel = new StackPanel();
            if (heading != null)
            {
                var label = new TextBlock { Text = heading };
                label.SetResourceReference(StyleProperty, "SettingsHeading");
                panel.Children.Add(label);
            }
            var border = new Border { Child = panel };
            border.SetResourceReference(StyleProperty, "SettingsCard");
            fields.Children.Add(border);
            return panel;
        }

        private void PresetFields()
        {
            var builtIns = Card("Built-in presets");
            var choices = AppBuild.IsPreview ? AppAppearance.PresetNames.Take(1).ToArray() : AppAppearance.PresetNames;
            builtInPicker = Picker("Built-in preset", new[] { "Choose a preset" }.Concat(choices).ToArray(), 0);
            builtIns.Children.Add(builtInPicker);
            var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 6) };
            message.SetResourceReference(TextBlock.ForegroundProperty, "AppMuted");
            AutomationProperties.SetLiveSetting(message, AutomationLiveSetting.Polite);
            builtInPicker.SelectionChanged += delegate
            {
                if (builtInPicker.SelectedIndex <= 0) return;
                StartFrom(AppAppearance.BuiltInPreset(builtInPicker.SelectedIndex - 1), true);
                message.Text = "";
            };

            var personal = Card("My presets");
            var saved = new ComboBox { Height = 32, MaxDropDownHeight = 240 };
            AutomationProperties.SetName(saved, "Saved preset");
            var empty = new TextBlock { Text = "No saved presets yet.", Margin = new Thickness(0, 2, 0, 4) };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "AppMuted");
            personal.Children.Add(saved);
            personal.Children.Add(empty);

            var actions = new WrapPanel();
            var confirmation = new WrapPanel { Visibility = Visibility.Collapsed };
            Action dismissConfirmation = delegate
            {
                confirmation.Visibility = Visibility.Collapsed;
                actions.Visibility = saved.SelectedItem == null ? Visibility.Collapsed : Visibility.Visible;
            };
            Action<AppearancePreset> refresh = selected =>
            {
                var ordered = preferences.Presets.OrderBy(preset => preset.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
                saved.ItemsSource = ordered;
                saved.SelectedItem = selected ?? ordered.FirstOrDefault();
                saved.Visibility = ordered.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                empty.Visibility = ordered.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                dismissConfirmation();
            };
            saved.SelectionChanged += delegate { dismissConfirmation(); message.Text = ""; };
            actions.Children.Add(ActionButton("Apply saved preset", delegate
            {
                if (!(saved.SelectedItem is AppearancePreset preset)) return;
                StartFrom(preset);
                message.Text = "Applied " + preset.Name + ".";
            }));
            actions.Children.Add(ActionButton("Update from current", delegate
            {
                if (!(saved.SelectedItem is AppearancePreset preset)) return;
                var updated = AppearancePreset.Capture(preferences, preset.Name);
                preferences.Presets[preferences.Presets.IndexOf(preset)] = updated;
                save();
                refresh(updated);
                message.Text = "Updated " + updated.Name + ".";
            }));
            actions.Children.Add(ActionButton("Delete…", delegate
            {
                if (!(saved.SelectedItem is AppearancePreset preset)) return;
                actions.Visibility = Visibility.Collapsed;
                confirmation.Visibility = Visibility.Visible;
                message.Text = "Delete " + preset.Name + "?";
                ((Button)confirmation.Children[0]).Focus();
            }));
            confirmation.Children.Add(ActionButton("Cancel", delegate
            {
                dismissConfirmation();
                message.Text = "";
                saved.Focus();
            }));
            confirmation.Children.Add(ActionButton("Confirm delete", delegate
            {
                if (!(saved.SelectedItem is AppearancePreset preset)) return;
                preferences.Presets.Remove(preset);
                save();
                refresh(null);
                message.Text = "Deleted " + preset.Name + ".";
            }));
            personal.Children.Add(actions);
            personal.Children.Add(confirmation);

            var name = new TextBox { MaxLength = AppearancePreset.NameLimit, MinHeight = 32, Padding = new Thickness(6, 4, 6, 4) };
            name.SetResourceReference(Control.BackgroundProperty, "AppControl");
            name.SetResourceReference(Control.ForegroundProperty, "AppText");
            name.SetResourceReference(Control.BorderBrushProperty, "AppEdge");
            name.SetResourceReference(TextBox.CaretBrushProperty, "AppText");
            AutomationProperties.SetName(name, "Preset name");
            LabelField(personal, "Preset name", name, name);
            personal.Children.Add(ActionButton("Save current appearance", delegate
            {
                string title = name.Text.Trim();
                if (title.Length == 0)
                {
                    AppError.Write(message, "Enter a preset name.");
                    name.Focus();
                    return;
                }
                if (PresetNameExists(title))
                {
                    AppError.Write(message, "A preset with that name already exists.");
                    name.Focus();
                    return;
                }
                var preset = AppearancePreset.Capture(preferences, title);
                preferences.Presets.Add(preset);
                save();
                refresh(preset);
                name.Clear();
                message.Text = "Saved " + preset.Name + ".";
            }));
            SharingFields(saved, refresh, message);
            fields.Children.Add(message);
            refresh(null);
        }

        private void SharingFields(ComboBox saved, Action<AppearancePreset> refresh, TextBlock message)
        {
            var panel = Card("Share presets");
            var includeImage = new CheckBox { Content = "Include background image", IsChecked = true, Margin = new Thickness(0, 4, 0, 0),
                ToolTip = "Including the image makes the code longer." };
            includeImage.SetResourceReference(StyleProperty, "SettingSwitch");
            panel.Children.Add(includeImage);
            Button copy = null;
            bool copying = false;
            Action refreshCopy = delegate
            {
                var preset = saved.SelectedItem as AppearancePreset;
                copy.IsEnabled = preset != null && !copying;
                includeImage.Visibility = string.IsNullOrWhiteSpace(preset?.Appearance.BackgroundImage)
                    ? Visibility.Collapsed : Visibility.Visible;
            };
            copy = ActionButton("Copy share code", async delegate
            {
                if (copying || !(saved.SelectedItem is AppearancePreset source)) return;
                var snapshot = source.Copy();
                bool withImage = includeImage.IsChecked == true;
                copying = true;
                refreshCopy();
                message.Text = "Creating share code…";
                try
                {
                    string code = await Task.Run(() => PresetShareCode.Export(snapshot, withImage));
                    if (!copy.IsLoaded) return;
                    Clipboard.SetText(code);
                    message.Text = "Copied the share code for " + snapshot.Name + ".";
                }
                catch (Exception error) { if (copy.IsLoaded) AppError.Write(message, "Couldn't copy the share code. " + error.Message); }
                finally { copying = false; refreshCopy(); }
            });
            panel.Children.Add(copy);
            saved.SelectionChanged += delegate { refreshCopy(); };
            refreshCopy();

            var codeBox = new TextBox { MaxLength = PresetShareCode.MaxCodeLength, MinHeight = 32, Padding = new Thickness(6, 4, 6, 4) };
            codeBox.SetResourceReference(Control.BackgroundProperty, "AppControl");
            codeBox.SetResourceReference(Control.ForegroundProperty, "AppText");
            codeBox.SetResourceReference(Control.BorderBrushProperty, "AppEdge");
            codeBox.SetResourceReference(TextBox.CaretBrushProperty, "AppText");
            AutomationProperties.SetName(codeBox, "Preset share code");
            LabelField(panel, "Import from code", codeBox, codeBox);
            var actions = new WrapPanel();
            bool importing = false;
            async Task Import(bool fromClipboard)
            {
                if (importing) return;
                importing = true;
                actions.IsEnabled = false;
                message.Text = "Reading share code…";
                try
                {
                    string code = fromClipboard ? Clipboard.GetText() : codeBox.Text;
                    var preset = await Task.Run(() => PresetShareCode.Import(code, dataDirectory));
                    if (!codeBox.IsLoaded) return;
                    preset.Name = AvailablePresetName(preset.Name);
                    preferences.Presets.Add(preset);
                    refresh(preset);
                    StartFrom(preset);
                    codeBox.Clear();
                    message.Text = "Imported and applied " + preset.Name + ".";
                }
                catch (Exception error) { if (codeBox.IsLoaded) AppError.Write(message, "Couldn't import the preset. " + error.Message); }
                finally { importing = false; actions.IsEnabled = true; }
            }
            actions.Children.Add(ActionButton("Import and apply", async () => await Import(false)));
            actions.Children.Add(ActionButton("Paste and apply", async () => await Import(true)));
            panel.Children.Add(actions);
        }

        private bool PresetNameExists(string name) =>
            preferences.Presets.Any(preset => string.Equals(preset.Name, name, StringComparison.OrdinalIgnoreCase));

        private string AvailablePresetName(string name)
        {
            string candidate = name;
            for (int number = 2; PresetNameExists(candidate); number++)
            {
                string suffix = " (" + number + ")";
                candidate = name.Substring(0, Math.Min(name.Length, AppearancePreset.NameLimit - suffix.Length)).TrimEnd() + suffix;
            }
            return candidate;
        }

        private static Button ActionButton(string label, Action action)
        {
            var button = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 6, 6, 0) };
            button.SetResourceReference(StyleProperty, "ActionButton");
            button.Click += delegate { action(); };
            return button;
        }

        private void StartFrom(AppearancePreset preset, bool keepBuiltInSelection = false)
        {
            previousAppearance = AppearancePreset.Capture(preferences);
            undo.IsEnabled = true;
            ApplyAppearance(preset, keepBuiltInSelection);
        }

        private void ApplyAppearance(AppearancePreset preset, bool keepBuiltInSelection = false)
        {
            preset.ApplyTo(preferences);
            uiScale.Value = preferences.Scale * 100;
            preview.Reflect(preferences.Appearance);
            if (section != Section.Presets) LoadSection();
            else if (!keepBuiltInSelection) builtInPicker.SelectedIndex = 0;
            Changed();
            Commit();
        }

        private void TileFields(AppearanceOptions options)
        {
            switch (tileSection)
            {
                case TileSection.Artwork:
                    TileArtworkFields(options);
                    return;
                case TileSection.Details:
                    var details = Card("On each tile");
                    Toggle(details, "Source badge", options.ShowSource, value => options.ShowSource = value);
                    Toggle(details, "Launch count and playtime", options.ShowStats, value => options.ShowStats = value);
                    Toggle(details, "Play button", options.ShowPlay, value => options.ShowPlay = value);
                    Toggle(details, "Edit button", options.ShowEdit, value => options.ShowEdit = value);
                    return;
            }

            var frame = Card(null);
            var width = new StackPanel { Margin = new Thickness(0, 0, 7, 0) };
            var height = new StackPanel();
            var dimensions = new UniformGrid { Columns = 2, Children = { width, height } };
            dimensions.SizeChanged += delegate
            {
                dimensions.Columns = dimensions.ActualWidth >= 340 ? 2 : 1;
                width.Margin = dimensions.Columns == 2 ? new Thickness(0, 0, 7, 0) : new Thickness(0);
            };
            frame.Children.Add(dimensions);
            Number(width, AppearanceTarget.TileWidth, preview.WidthLabel, 100, options.TileShapeWidthLimit, 1,
                () => preview.EditableWidth, value => ResizeTile(value, options.Height), trackChanges: false).ToolTip = options.Columns == 0
                    ? "Target width for automatic columns. Tiles can adjust to fill the row." : "Maximum width when using a fixed number of columns.";
            Number(height, AppearanceTarget.TileHeight, "Height", 64, 480, 1,
                () => preview.EditableHeight, value => ResizeTile(preview.EditableWidth, value), trackChanges: false).ToolTip =
                    "Sets the tile proportions with the width. Both dimensions scale together to fit the grid.";
            Choice(frame, "Artwork layout", AppAppearance.LayoutNames, options.Layout,
                value => options.Layout = value, AppearanceTarget.Artwork);
            var fine = new StackPanel();
            var tune = Advanced("Exact shape values", fine);
            double[] radii = { 0, 12, 24 };
            string[] shapes = { "Square", "Soft", "Rounded", "Custom" };
            var corners = Picker("Corners", shapes, Array.IndexOf(radii, options.TileCorner));
            corners.SelectedIndex = corners.SelectedIndex < 0 ? 3 : corners.SelectedIndex;
            bool reflecting = false;
            Action reflectCorners = () =>
            {
                reflecting = true;
                int value = Array.IndexOf(radii, options.TileCorner);
                corners.SelectedIndex = value < 0 ? 3 : value;
                reflecting = false;
            };
            numberReadouts.Add(reflectCorners);
            corners.SelectionChanged += delegate
            {
                if (reflecting || corners.SelectedIndex < 0) return;
                if (corners.SelectedIndex == 3)
                {
                    tune.IsExpanded = true;
                    reflectCorners();
                    return;
                }
                options.TileCorner = radii[corners.SelectedIndex];
                Changed();
            };
            LabelField(frame, "Corners", corners, corners);
            Track(corners, AppearanceTarget.TileCorners);
            frame.Children.Add(tune);
            Number(fine, AppearanceTarget.TileGap, "Gap between tiles", 0, 32, 1, () => options.Gap, value => options.Gap = value);
            Number(fine, AppearanceTarget.TileCorners, "Corner radius", 0, 48, 1, () => options.TileCorner, value => options.TileCorner = value);
            Number(fine, AppearanceTarget.TileOutline, "Border thickness", 0, 6, .5, () => options.TileOutline, value => options.TileOutline = value);
            if (options.Columns == 0)
                Number(fine, AppearanceTarget.TileWidth, "Width limit", 100, 720, 1, () => options.MaximumWidth, value => options.MaximumWidth = value);
            else
                Number(fine, AppearanceTarget.TileWidth, "Width for automatic columns", 100, 520, 1, () => options.Width, value => options.Width = value);
        }

        private void TileArtworkFields(AppearanceOptions options)
        {
            var art = Card(null);
            var crops = new[] { Stretch.UniformToFill, Stretch.Uniform, Stretch.Fill };
            Choice(art, "Fit", new[] { "Crop to fill", "Show full image", "Stretch to fit" },
                Array.IndexOf(crops, options.Crop), value => options.Crop = crops[value], AppearanceTarget.Artwork);
            Number(art, AppearanceTarget.Artwork, "Opacity", 0, 1, .01, () => options.ArtworkOpacity, value => options.ArtworkOpacity = value, Percentage);
            if (options.Layout == 0)
                Number(art, AppearanceTarget.Caption, "Shade behind text", 0, 1, .01, () => options.CoverShade,
                    value => options.CoverShade = value, Percentage);
            else
                Number(art, AppearanceTarget.ArtworkCorners, "Artwork corner radius", 0, 40, 1,
                    () => options.ArtworkCorner, value => options.ArtworkCorner = value);
            if (options.Layout == 2 || options.Layout == 5)
                Number(art, AppearanceTarget.SideArtwork, "Artwork width limit", 42, 175, 1,
                    () => options.SideArtworkWidth, value => options.SideArtworkWidth = value);
        }

        private void TypographyFields(AppearanceOptions options)
        {
            var gameText = Card("Game tiles");
            Font(gameText, "Tile font", options.TileFont, value => options.TileFont = value);
            Number(gameText, AppearanceTarget.TileTitles, "Title size", 10, 32, 1, () => options.TileTitleSize, value => options.TileTitleSize = value);
            Number(gameText, AppearanceTarget.TileDetails, "Playtime and launch count size", 8, 22, 1, () => options.TileDetailSize, value => options.TileDetailSize = value);
            var interfaceText = Card("Interface");
            Font(interfaceText, "Interface font", options.BodyFont, value => options.BodyFont = value);
            Number(interfaceText, AppearanceTarget.InterfaceText, "Text size", 10, 22, 1, () => options.BodySize, value => options.BodySize = value);
            var headings = Card("Headings");
            Font(headings, "Heading font", options.HeadingFont, value => options.HeadingFont = value);
            Number(headings, AppearanceTarget.Headings, "Text size", 16, 40, 1, () => options.HeadingSize, value => options.HeadingSize = value);
        }

        private void Font(StackPanel panel, string label, string current, Action<string> set)
        {
            var choices = new[] { current }.Concat(FontsOnPc).Distinct(StringComparer.CurrentCultureIgnoreCase).ToArray();
            var sample = new FrameworkElementFactory(typeof(TextBlock));
            sample.SetBinding(TextBlock.TextProperty, new Binding("Name"));
            sample.SetBinding(TextBlock.FontFamilyProperty, new Binding("Family"));
            var picker = new ComboBox { ItemsSource = choices.Select(name => new { Name = name, Family = new FontFamily(name) }).ToArray(),
                SelectedIndex = 0, Height = 32, MaxDropDownHeight = 250 };
            picker.ItemTemplate = new DataTemplate { VisualTree = sample };
            TextSearch.SetTextPath(picker, "Name");
            AutomationProperties.SetName(picker, label);
            LabelField(panel, label, picker, picker);
            picker.SelectionChanged += delegate
            {
                if (picker.SelectedIndex < 0) return;
                set(choices[picker.SelectedIndex]);
                Changed();
            };
        }

        private void ColorFields(AppearanceOptions options)
        {
            var panel = Card("Palette");
            var paletteHighlights = new[] { AppearanceTarget.Accent, AppearanceTarget.Background, AppearanceTarget.Panels,
                AppearanceTarget.Controls, AppearanceTarget.Edges, AppearanceTarget.MutedText, AppearanceTarget.InterfaceText,
                AppearanceTarget.Warnings, AppearanceTarget.Background, AppearanceTarget.TileOutline, AppearanceTarget.ArtworkText };
            var target = Picker("Color to edit", new[] { "Accent" }.Concat(AppAppearance.ColorNames).ToArray(), 0);
            panel.Children.Add(target);
            var wheel = new ColorWheel { Width = 145, Height = 145 };
            AutomationProperties.SetName(wheel, "Color wheel");
            var hex = new TextBox { MaxLength = 7, MinHeight = 30 };
            AutomationProperties.SetName(hex, "Hex color");
            hex.SetResourceReference(BackgroundProperty, "AppControl");
            hex.SetResourceReference(Control.ForegroundProperty, "AppText");
            hex.SetResourceReference(TextBox.CaretBrushProperty, "AppText");
            hex.SetResourceReference(Control.BorderBrushProperty, "AppEdge");
            var swatch = new Border { BorderThickness = new Thickness(1) };
            var colorHighlight = new AppearanceHighlight();
            var colorSample = new Grid { Width = 28, Height = 28, Margin = new Thickness(0, 0, 7, 0),
                Children = { swatch, colorHighlight } };
            swatch.SetResourceReference(Border.BorderBrushProperty, "AppEdge");
            swatch.SetResourceReference(Border.CornerRadiusProperty, "AppControlCorner");
            var hexRow = new DockPanel();
            hexRow.Children.Add(colorSample);
            hexRow.Children.Add(hex);
            var tools = new StackPanel { Width = 220, Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            panel.Children.Add(new WrapPanel { Margin = new Thickness(0, 8, 0, 0), Children = { wheel, tools } });
            bool reflecting = false;
            var brightnessRow = Number(tools, AppearanceTarget.Accent, "Brightness", 0, 1, .01, () => wheel.Brightness,
                value => { if (!reflecting) wheel.Brightness = value; }, Percentage, false,
                () => paletteHighlights[Math.Max(0, target.SelectedIndex)]);
            brightnessRow.MouseEnter += delegate {
                colorHighlight.Show(new[] { new HighlightBox(new Rect(1, 1, 26, 26), HighlightPart.Frame,
                    options.ControlCorner, Rect.Empty) }, options.Motion > 0);
            };
            brightnessRow.MouseLeave += delegate { colorHighlight.Show(Array.Empty<HighlightBox>(), false); };
            brightnessRow.Unloaded += delegate { colorHighlight.Show(Array.Empty<HighlightBox>(), false); };
            LabelField(tools, "Hex color", hex, hexRow);

            Action reflect = delegate
            {
                reflecting = true;
                wheel.SelectColor(AppAppearance.ReadColor(target.SelectedIndex == 0 ? preferences.Accent : options.Colors[target.SelectedIndex - 1]));
                RefreshNumbers();
                hex.Text = AppAppearance.Hex(wheel.Color);
                swatch.Background = new SolidColorBrush(wheel.Color);
                reflecting = false;
            };
            wheel.Changed += color =>
            {
                if (reflecting) return;
                reflecting = true;
                if (!hex.IsKeyboardFocused) hex.Text = AppAppearance.Hex(color);
                swatch.Background = new SolidColorBrush(color);
                if (target.SelectedIndex == 0) preferences.Accent = AppAppearance.Hex(color);
                else options.Colors[target.SelectedIndex - 1] = AppAppearance.Hex(color);
                AppAppearance.ApplyColors(preferences);
                reflecting = false;
                Changed();
            };
            hex.TextChanged += delegate
            {
                if (!reflecting && AppAppearance.TryReadColor(hex.Text, out Color color)) wheel.SelectColor(color);
            };
            hex.LostKeyboardFocus += delegate { hex.Text = AppAppearance.Hex(wheel.Color); };
            target.SelectionChanged += delegate { reflect(); };
            reflect();

            var backdrop = Card("Background");
            Toggle(backdrop, "Use a gradient", options.Gradient, value => options.Gradient = value);
            Number(backdrop, AppearanceTarget.Background, "Gradient angle", 0, 360, 1, () => options.GradientAngle, value => options.GradientAngle = value);
            Choice(backdrop, "Background texture", new[] { "None", "Grid", "Dots", "Fine grid" },
                options.Texture, value => options.Texture = value);
            Number(backdrop, AppearanceTarget.Background, "Texture opacity", 0, 1, .01, () => options.TextureOpacity, value => options.TextureOpacity = value, Percentage);

            var wallpaper = Card("Background image");
            var file = new TextBlock { Text = FileLabel(options.BackgroundImage), TextWrapping = TextWrapping.Wrap };
            var browse = new Button { Content = "Choose image…", Margin = new Thickness(0, 0, 6, 4) };
            var clear = new Button { Content = "Remove", IsEnabled = !string.IsNullOrWhiteSpace(options.BackgroundImage) };
            browse.SetResourceReference(StyleProperty, "ActionButton");
            clear.SetResourceReference(StyleProperty, "ActionButton");
            wallpaper.Children.Add(file);
            wallpaper.Children.Add(new WrapPanel { Margin = new Thickness(0, 6, 0, 3), Children = { browse, clear } });
            browse.Click += delegate
            {
                var picker = new OpenFileDialog { Title = "Choose a background image", Filter = "Image files|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff" };
                if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
                try
                {
                    AppAppearance.LoadWallpaper(picker.FileName);
                    options.BackgroundImage = picker.FileName;
                    file.Text = FileLabel(options.BackgroundImage);
                    clear.IsEnabled = true;
                    Changed();
                }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException ||
                    error is ArgumentException || error is NotSupportedException || error is FileFormatException)
                {
                    AppError.Write(file, "Couldn’t open that image.");
                }
            };
            clear.Click += delegate
            {
                options.BackgroundImage = null;
                file.Text = FileLabel(null);
                clear.IsEnabled = false;
                Changed();
            };
            var fits = new[] { Stretch.UniformToFill, Stretch.Uniform, Stretch.Fill };
            Choice(wallpaper, "Background image fit", new[] { "Crop to fill", "Show full image", "Stretch to fit" },
                Array.IndexOf(fits, options.BackgroundImageFit), value => options.BackgroundImageFit = fits[value]);
            Number(wallpaper, AppearanceTarget.Background, "Background image opacity", 0, 1, .01, () => options.BackgroundImageOpacity,
                value => options.BackgroundImageOpacity = value, Percentage);
        }

        private static string FileLabel(string path) => string.IsNullOrWhiteSpace(path) ? "No image selected" : Path.GetFileName(path);

        private void LayoutFields(AppearanceOptions options)
        {
            var layout = Card("Library");
            Choice(layout, "Grid columns", new[] { "Automatic", "1", "2", "3", "4", "5", "6", "7", "8" },
                options.Columns, value => options.Columns = value, AppearanceTarget.TileWidth);
            Toggle(layout, "Show total playtime in header", options.ShowPlaytime, value => options.ShowPlaytime = value);

            var details = new StackPanel();
            layout.Children.Add(Advanced("Control sizes", details));
            Number(details, AppearanceTarget.SearchWidth, "Search box width", 100, 360, 1, () => options.SearchWidth, value => options.SearchWidth = value);
            Number(details, AppearanceTarget.ControlCorners, "Control corner radius", 0, 24, 1, () => options.ControlCorner, value => options.ControlCorner = value);

            var pins = Card("Pinned apps");
            Choice(pins, "Sidebar position", new[] { "Left", "Right", "Hidden" }, options.Sidebar, value => options.Sidebar = value,
                AppearanceTarget.SidebarWidth);
            var pinSizes = new StackPanel();
            pins.Children.Add(Advanced("Pinned tile sizes", pinSizes));
            Number(pinSizes, AppearanceTarget.SidebarWidth, "Sidebar width", 90, 320, 1, () => options.SidebarWidth, value => options.SidebarWidth = value);
            Number(pinSizes, AppearanceTarget.PinHeight, "Pinned tile height", 32, 118, 1, () => options.PinHeight, value => options.PinHeight = value);
            Number(pinSizes, AppearanceTarget.PinArtwork, "Pinned artwork opacity", 0, 1, .01, () => options.PinArtwork,
                value => options.PinArtwork = value, Percentage);
        }

        private void MotionFields(AppearanceOptions options)
        {
            var launch = Card("On launch");
            Choice(launch, "Launch animation", new[] { "Accent ripple", "Accent pulse", "Light streak", "Off" },
                (int)options.LaunchCue, value => options.LaunchCue = (LaunchAnimation)value);
            launch.Children.Add(ActionButton("Preview animation", () =>
            {
                preview.BringIntoView();
                preview.PreviewLaunch();
            }));

            var hover = Card("On hover");
            Toggle(hover, "Light sweep across artwork", options.Sweep, value => options.Sweep = value);
            var hoverDetails = new StackPanel();
            hover.Children.Add(Advanced("Fine-tune hover effects", hoverDetails));
            Number(hoverDetails, AppearanceTarget.HoverShift, "Panel shift", 0, 10, .5, () => options.HoverShift, value => options.HoverShift = value);
            Number(hoverDetails, AppearanceTarget.HoverGlow, "Glow intensity", 0, 1, .01, () => options.HoverGlow,
                value => options.HoverGlow = value, Percentage);
            Number(hoverDetails, AppearanceTarget.HoverGlow, "Glow softness", 0, 26, 1, () => options.GlowBlur, value => options.GlowBlur = value);

            var transitions = Card("Transitions");
            Number(transitions, AppearanceTarget.Transitions, "Animation duration", 0, 2, .05, () => options.Motion, value => options.Motion = value,
                value => value == 0 ? "Off" : Percentage(value));
        }

        private static Expander Advanced(string header, FrameworkElement content)
        {
            var control = new Expander { Header = header, Content = content, Margin = new Thickness(0, 8, 0, 1) };
            control.SetResourceReference(Control.ForegroundProperty, "AppText");
            return control;
        }

        private static string Percentage(double value) => value.ToString("P0", CultureInfo.CurrentCulture);

        private static ComboBox Picker(string label, string[] choices, int selected)
        {
            var picker = new ComboBox { ItemsSource = choices, SelectedIndex = selected, Height = 32, MaxDropDownHeight = 250 };
            AutomationProperties.SetName(picker, label);
            return picker;
        }

        private void Choice(StackPanel panel, string label, string[] choices, int selected, Action<int> set,
            AppearanceTarget target = AppearanceTarget.None)
        {
            var picker = Picker(label, choices, selected);
            LabelField(panel, label, picker, picker);
            if (target != AppearanceTarget.None) Track(picker, target);
            picker.SelectionChanged += delegate
            {
                if (picker.SelectedIndex < 0) return;
                set(picker.SelectedIndex);
                Changed();
            };
        }

        private void Toggle(StackPanel panel, string label, bool value, Action<bool> set)
        {
            var toggle = new CheckBox { Content = label, IsChecked = value };
            toggle.SetResourceReference(StyleProperty, "SettingSwitch");
            panel.Children.Add(toggle);
            RoutedEventHandler change = delegate { set(toggle.IsChecked == true); Changed(); };
            toggle.Checked += change;
            toggle.Unchecked += change;
        }

        private FrameworkElement Number(StackPanel panel, AppearanceTarget target, string label, double min, double max,
            double tick, Func<double> get, Action<double> set, Func<double, string> format = null, bool trackChanges = true,
            Func<AppearanceTarget> targetProvider = null)
        {
            bool percentage = format != null;
            if (format == null) format = value => value.ToString("0.##", CultureInfo.CurrentCulture);
            var readout = new TextBox { Width = 56, MaxLength = 12, Height = 28, Margin = new Thickness(3, 0, 3, 0) };
            readout.SetResourceReference(StyleProperty, "AppearanceNumberBox");
            AutomationProperties.SetName(readout, label + " value");
            var less = StepButton("−", "Decrease " + label);
            var more = StepButton("+", "Increase " + label);
            var controls = new StackPanel { Orientation = Orientation.Horizontal, Children = { less, readout, more } };
            var caption = new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            SetDock(controls, Dock.Right);
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0), Background = Brushes.Transparent,
                Children = { controls, caption } };
            panel.Children.Add(row);
            Track(row, target, targetProvider);
            Action refresh = delegate
            {
                double current = get();
                readout.Text = format(current);
                less.IsEnabled = current > min + .0001;
                more.IsEnabled = current < max - .0001;
            };
            numberReadouts.Add(refresh);
            refresh();

            void Change(double input)
            {
                double value = Snap(input, min, max, tick);
                if (Math.Abs(value - get()) > .0001)
                {
                    set(value);
                    if (trackChanges) Changed();
                }
                refresh();
            }

            void CommitText()
            {
                if (TryReadNumber(readout.Text, percentage, out double value)) Change(value);
                else refresh();
            }

            less.Click += delegate { Change(get() - tick); };
            more.Click += delegate { Change(get() + tick); };
            readout.GotKeyboardFocus += delegate { readout.SelectAll(); };
            readout.LostKeyboardFocus += delegate { CommitText(); };
            readout.PreviewKeyDown += (sender, e) =>
            {
                if (e.Key == Key.Enter) { CommitText(); readout.SelectAll(); e.Handled = true; }
                else if (e.Key == Key.Escape) { refresh(); readout.SelectAll(); e.Handled = true; }
                else if (e.Key == Key.Up || e.Key == Key.Down)
                {
                    double increment = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? tick * 10 : tick;
                    Change(get() + (e.Key == Key.Up ? increment : -increment));
                    readout.SelectAll();
                    e.Handled = true;
                }
            };
            return row;
        }

        private static Button StepButton(string glyph, string name)
        {
            var button = new Button { Content = glyph, Height = 28, Width = 28, Padding = new Thickness(1), ToolTip = name };
            button.SetResourceReference(StyleProperty, "ActionButton");
            AutomationProperties.SetName(button, name);
            return button;
        }

        private void Track(FrameworkElement row, AppearanceTarget target, Func<AppearanceTarget> targetProvider = null)
        {
            void Show()
            {
                highlightedRow = row;
                highlightedTarget = targetProvider == null ? target : targetProvider();
                preview.ShowHighlight(highlightedTarget);
                HighlightChanged?.Invoke(highlightedTarget);
            }
            row.MouseEnter += delegate { Show(); };
            row.MouseLeave += delegate { if (ReferenceEquals(highlightedRow, row) && !row.IsKeyboardFocusWithin) ClearHighlight(); };
            row.GotKeyboardFocus += delegate { Show(); };
            row.LostKeyboardFocus += delegate { if (ReferenceEquals(highlightedRow, row) && !row.IsMouseOver) ClearHighlight(); };
        }

        private void RefreshNumbers()
        {
            foreach (var refresh in numberReadouts) refresh();
        }

        private static double Snap(double value, double min, double max, double tick)
        {
            double clamped = Math.Max(min, Math.Min(max, value));
            return Math.Max(min, Math.Min(max, min + Math.Round((clamped - min) / tick, MidpointRounding.AwayFromZero) * tick));
        }

        private static bool TryReadNumber(string text, bool percentage, out double value)
        {
            text = text.Trim();
            if (percentage)
            {
                string symbol = CultureInfo.CurrentCulture.NumberFormat.PercentSymbol;
                if (text.EndsWith(symbol, StringComparison.Ordinal)) text = text.Substring(0, text.Length - symbol.Length).TrimEnd();
                else if (text.EndsWith("%", StringComparison.Ordinal)) text = text.Substring(0, text.Length - 1).TrimEnd();
            }
            if ((!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value) &&
                !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) ||
                double.IsNaN(value) || double.IsInfinity(value)) return false;
            if (percentage) value /= 100;
            return true;
        }

        private static void LabelField(StackPanel panel, string label, Control control, UIElement field)
        {
            var caption = new Label { Content = label, Target = control, Padding = new Thickness(0, 6, 0, 4) };
            caption.SetResourceReference(Control.ForegroundProperty, "AppText");
            panel.Children.Add(caption);
            panel.Children.Add(field);
        }

        private void Changed(bool tileSizeOnly = false)
        {
            preview.Reflect(preferences.Appearance);
            RefreshNumbers();
            if (tileSizeOnly) tileSizeDirty = true;
            else dirty = true;
            delay.Stop();
            delay.Start();
        }

        internal void Commit()
        {
            delay.Stop();
            if (!dirty && !tileSizeDirty) return;
            bool applyAppearance = dirty;
            dirty = tileSizeDirty = false;
            if (applyAppearance) apply();
            else resizeTiles();
            save();
        }
    }
}
