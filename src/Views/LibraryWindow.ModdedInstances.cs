using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private static readonly string[] ModdedProviders = { "Thunderstore", "Modrinth", "CurseForge" };
        private static readonly Lazy<Dictionary<string, ImageSource>> ModdedProviderArtwork =
            new Lazy<Dictionary<string, ImageSource>>(() => ModdedProviders.ToDictionary(name => name, LoadModdedProviderArtwork));
        internal static ImageSource ModdedProviderLogo(string provider) => provider != null &&
            ModdedProviderArtwork.Value.TryGetValue(provider, out var artwork) ? artwork : null;
        private readonly List<ModdedProviderCard> moddedProviderCards = new List<ModdedProviderCard>();
        private Border moddedInstanceTile;
        private Button moddedInstanceAddButton;
        private Viewbox moddedInstanceFan;
        private string selectedModdedProvider;

        private sealed class ModdedProviderCard
        {
            internal string Provider;
            internal Button Button;
            internal Border Surface, SelectionBadge;
            internal RadialGradientBrush Halo, Sheen;
            internal DropShadowEffect Shadow;
            internal RotateTransform Angle;
            internal ScaleTransform Scale;
            internal SkewTransform Perspective;
            internal TranslateTransform Lift;
        }

        private static ImageSource LoadModdedProviderArtwork(string provider)
        {
            var artwork = new BitmapImage();
            artwork.BeginInit();
            artwork.CacheOption = BitmapCacheOption.OnLoad;
            artwork.DecodePixelWidth = 160;
            artwork.UriSource = new Uri("pack://application:,,,/AppDex;component/Assets/ModProviders/" + provider + ".png");
            artwork.EndInit();
            artwork.Freeze();
            return artwork;
        }

        private void AddModdedInstanceTile()
        {
            if (moddedInstanceTile != null) return;
            var fan = new Canvas { Width = 230, Height = 144 };
            var plus = new TextBlock { Text = "+", FontSize = 19, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };
            plus.SetResourceReference(TextBlock.ForegroundProperty, "AppAccentText");
            var title = new TextBlock { Text = "Add modded instance", FontSize = 13, FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center };
            title.SetResourceReference(TextBlock.ForegroundProperty, "AppText");
            title.SetResourceReference(TextBlock.FontFamilyProperty, "AppTileFont");
            moddedInstanceAddButton = SmallButton("");
            moddedInstanceAddButton.MinHeight = 34;
            moddedInstanceAddButton.Padding = new Thickness(6, 5, 6, 5);
            moddedInstanceAddButton.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            DockPanel.SetDock(plus, Dock.Left);
            moddedInstanceAddButton.Content = new DockPanel { Children = { plus, title } };
            AutomationProperties.SetName(moddedInstanceAddButton, "Add modded instance");

            for (int index = 0; index < ModdedProviders.Length; index++)
            {
                ModdedProviderCard card = CreateModdedProviderCard(ModdedProviders[index], index - 1);
                Canvas.SetLeft(card.Button, 21 + 57 * index);
                Canvas.SetTop(card.Button, index == 1 ? 4 : 15);
                fan.Children.Add(card.Button);
                moddedProviderCards.Add(card);
            }

            moddedInstanceFan = new Viewbox { Stretch = Stretch.Uniform, Child = fan };
            DockPanel.SetDock(moddedInstanceFan, Dock.Top);
            moddedInstanceTile = new Border { Background = Brushes.Transparent, Padding = new Thickness(2),
                Child = new DockPanel { Children = { moddedInstanceFan, moddedInstanceAddButton } } };
            moddedInstanceAddButton.Click += delegate { OpenModdedProviderPicker(); };
            moddedInstanceTile.MouseEnter += delegate { UpdateModdedProviderFan(); };
            moddedInstanceTile.MouseLeave += delegate { UpdateModdedProviderFan(); };
            moddedInstanceTile.IsKeyboardFocusWithinChanged += delegate { UpdateModdedProviderFan(); };
            UpdateModdedProviderFan(animate: false);
        }

        private void ClearModdedInstanceTile()
        {
            PinnedModdedHost.Content = HeaderModdedHost.Content = null;
            PinnedModdedHost.Visibility = HeaderModdedHost.Visibility = Visibility.Collapsed;
            LibraryTitleRow.Margin = new Thickness(0, 0, 0, ShowLibraryTitle ? 10 : 5);
            moddedInstanceTile = null;
            moddedInstanceFan = null;
            moddedInstanceAddButton = null;
            moddedProviderCards.Clear();
            selectedModdedProvider = null;
        }

        private void PlaceModdedInstanceTile(bool compact, double rail, double workspace)
        {
            if (moddedInstanceTile == null) return;
            bool sidebar = !compact && rail >= 128;
            var host = sidebar ? PinnedModdedHost : HeaderModdedHost;
            if (!ReferenceEquals(host.Content, moddedInstanceTile))
            {
                PinnedModdedHost.Content = HeaderModdedHost.Content = null;
                host.Content = moddedInstanceTile;
            }
            PinnedModdedHost.Visibility = sidebar ? Visibility.Visible : Visibility.Collapsed;
            HeaderModdedHost.Visibility = sidebar ? Visibility.Collapsed : Visibility.Visible;
            if (!sidebar)
            {
                // On larger windows the cards share both heading rows. Reserving their own
                // column keeps the title and filters compact without covering either one.
                double filterWidth = SearchField.Width + Math.Max(141, SortPicker.DesiredSize.Width) +
                    (ReverseAlphabeticalSortButton.Visibility == Visibility.Visible ? ReverseAlphabeticalSortButton.Width : 0) +
                    Math.Max(99, SourcePicker.DesiredSize.Width) +
                    (ImportButton.Visibility == Visibility.Visible ? Math.Max(118, ImportButton.DesiredSize.Width) : 0) +
                    Math.Max(94, AddGameButton.DesiredSize.Width) + 28;
                bool spanHeading = workspace >= filterWidth + 276;
                bool inline = workspace < 490 || !ShowLibraryTitle && !spanHeading;
                Panel destination = spanHeading ? (Panel)LibraryArea : inline ? (Panel)LibraryToolbar : LibraryTitleRow;
                MoveLayoutElement(HeaderModdedHost, destination, !spanHeading && !inline ? 1 : -1);
                LibraryTitleRow.Margin = new Thickness(0, 0, 0, 5);
                LibraryToolbar.Margin = new Thickness(0, 0, 0, 4);
                HeaderModdedHost.Margin = inline ? new Thickness(0, 0, 7, 4) : new Thickness(8, 0, 0, 0);
                double headerWidth = Math.Min(spanHeading ? 268 : 228, workspace);
                HeaderModdedHost.MaxWidth = headerWidth;
                moddedInstanceFan.Width = Math.Min(132, Math.Max(76, headerWidth * .51));
                moddedInstanceFan.Height = spanHeading ? 68 : inline ? 48 : 52;
                moddedInstanceFan.MaxHeight = moddedInstanceFan.Height;
                moddedInstanceAddButton.Width = Math.Min(128, Math.Max(82, headerWidth - moddedInstanceFan.Width - 8));
                moddedInstanceAddButton.VerticalAlignment = VerticalAlignment.Center;
                DockPanel.SetDock(moddedInstanceFan, Dock.Left);
            }
            else
            {
                LibraryTitleRow.Margin = new Thickness(0, 0, 0, ShowLibraryTitle ? 10 : 5);
                moddedInstanceFan.Width = moddedInstanceFan.Height = double.NaN;
                moddedInstanceFan.MaxHeight = Math.Max(72, Math.Min(148, Body.ActualHeight > 0 ? Body.ActualHeight * .31 : 148));
                moddedInstanceAddButton.Width = double.NaN;
                moddedInstanceAddButton.VerticalAlignment = VerticalAlignment.Stretch;
                DockPanel.SetDock(moddedInstanceFan, Dock.Top);
            }
        }

        private ModdedProviderCard CreateModdedProviderCard(string provider, int direction)
        {
            Color tint = provider == "Thunderstore" ? Color.FromRgb(35, 255, 176) :
                provider == "Modrinth" ? Color.FromRgb(27, 217, 106) : Color.FromRgb(241, 100, 54);
            var halo = new RadialGradientBrush {
                Center = new Point(.5, .49), GradientOrigin = new Point(.5, .49), RadiusX = .76, RadiusY = .60,
                GradientStops = new GradientStopCollection {
                    new GradientStop(Color.FromArgb(85, tint.R, tint.G, tint.B), 0),
                    new GradientStop(Color.FromArgb(26, tint.R, tint.G, tint.B), .46),
                    new GradientStop(Colors.Transparent, 1)
                }
            };
            var sheen = new RadialGradientBrush {
                Center = new Point(.20, .08), GradientOrigin = new Point(.20, .08), RadiusX = .95, RadiusY = .74,
                GradientStops = new GradientStopCollection {
                    new GradientStop(Color.FromArgb(88, 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb(22, 255, 255, 255), .42),
                    new GradientStop(Colors.Transparent, 1)
                }
            };
            var shading = new LinearGradientBrush {
                StartPoint = new Point(0, 0), EndPoint = new Point(.8, 1),
                GradientStops = new GradientStopCollection {
                    new GradientStop(Color.FromArgb(40, 255, 255, 255), 0),
                    new GradientStop(Colors.Transparent, .43),
                    new GradientStop(Color.FromArgb(80, 0, 0, 0), 1)
                }
            };
            var rim = new LinearGradientBrush {
                StartPoint = new Point(0, 0), EndPoint = new Point(1, 1),
                GradientStops = new GradientStopCollection {
                    new GradientStop(Color.FromArgb(115, 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb(12, 255, 255, 255), .54),
                    new GradientStop(Color.FromArgb(106, 0, 0, 0), 1)
                }
            };
            var logo = new Image { Source = ModdedProviderArtwork.Value[provider], Stretch = Stretch.Uniform,
                Width = 54, Height = 54, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(Math.Max(0, direction) * 10, 0, Math.Max(0, -direction) * 10, 0),
                HorizontalAlignment = HorizontalAlignment.Center,
                Effect = new DropShadowEffect { Color = tint, ShadowDepth = 0, BlurRadius = 9, Opacity = .28 } };
            RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
            var check = new TextBlock { Text = "✓", FontSize = 10, FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            check.SetResourceReference(TextBlock.ForegroundProperty, "AppAccentInk");
            var badge = new Border { Width = 16, Height = 16, CornerRadius = new CornerRadius(8), Margin = new Thickness(3),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Visibility = Visibility.Collapsed, Child = check };
            badge.SetResourceReference(Border.BackgroundProperty, "AppAccent");

            var face = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 0, 4),
                Child = new Grid { Children = {
                    new Border { CornerRadius = new CornerRadius(9), Background = shading },
                    new Border { CornerRadius = new CornerRadius(9), Background = halo },
                    new Border { CornerRadius = new CornerRadius(9), Background = sheen },
                    logo,
                    new Border { CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1), BorderBrush = rim },
                    badge } } };
            face.SetResourceReference(Border.BackgroundProperty, "AppControl");
            face.SetResourceReference(Border.BorderBrushProperty, "AppEdge");
            var thickness = new Border { CornerRadius = new CornerRadius(10), Margin = new Thickness(1, 4, 1, 0),
                Background = new LinearGradientBrush(Color.FromRgb(50, 57, 54), Color.FromRgb(12, 16, 15), 90) };
            var shadow = new DropShadowEffect { Color = Colors.Black, BlurRadius = 15, ShadowDepth = 5,
                Direction = 270, Opacity = .55 };
            var body = new Grid { Effect = shadow, Children = { thickness, face } };

            var surface = new FrameworkElementFactory(typeof(Border));
            surface.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
            surface.AppendChild(presenter);
            var button = new Button { Width = 74, Height = 112, Cursor = Cursors.Hand, Padding = new Thickness(0),
                Template = new ControlTemplate(typeof(Button)) { VisualTree = surface },
                Content = body,
                ToolTip = provider, RenderTransformOrigin = new Point(.5, .5) };
            AutomationProperties.SetName(button, provider);
            var angle = new RotateTransform();
            var scale = new ScaleTransform(1, 1);
            var perspective = new SkewTransform();
            var lift = new TranslateTransform();
            button.RenderTransform = new TransformGroup { Children = { scale, perspective, angle, lift } };
            var result = new ModdedProviderCard { Provider = provider, Button = button, Surface = face,
                SelectionBadge = badge, Halo = halo, Sheen = sheen, Shadow = shadow,
                Angle = angle, Scale = scale, Perspective = perspective, Lift = lift };
            button.MouseEnter += delegate { UpdateModdedProviderFan(); };
            button.MouseMove += delegate(object sender, MouseEventArgs e)
            {
                if (preferences.Appearance.Motion <= 0) return;
                Point position = e.GetPosition(button);
                sheen.Center = sheen.GradientOrigin = new Point(
                    Math.Max(0, Math.Min(1, position.X / button.Width)),
                    Math.Max(0, Math.Min(1, position.Y / button.Height)));
            };
            button.MouseLeave += delegate
            {
                sheen.Center = sheen.GradientOrigin = new Point(.20, .08);
                UpdateModdedProviderFan();
            };
            button.IsKeyboardFocusWithinChanged += delegate { UpdateModdedProviderFan(); };
            button.Click += delegate
            {
                selectedModdedProvider = provider;
                UpdateModdedProviderFan();
                OpenModdedProvider(provider);
                panelFocus = button;
            };
            return result;
        }

        private void UpdateModdedProviderFan(bool animate = true)
        {
            if (moddedInstanceTile == null) return;
            bool spread = moddedInstanceTile.IsMouseOver || moddedInstanceTile.IsKeyboardFocusWithin;
            for (int index = 0; index < moddedProviderCards.Count; index++)
            {
                ModdedProviderCard card = moddedProviderCards[index];
                bool active = card.Button.IsMouseOver || card.Button.IsKeyboardFocusWithin;
                bool selected = selectedModdedProvider == card.Provider;
                int direction = index - 1;
                card.Surface.SetResourceReference(Border.BorderBrushProperty, active || selected ? "AppAccentText" : "AppEdge");
                card.SelectionBadge.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
                Panel.SetZIndex(card.Button, active ? 4 : selected ? 3 : index == 1 ? 2 : 1);
                double scale = active ? 1.10 : 1;
                AnimateProviderProperty(card.Angle, RotateTransform.AngleProperty, direction * (active ? 4 : 16), animate, 200);
                AnimateProviderProperty(card.Scale, ScaleTransform.ScaleXProperty, active ? scale : direction == 0 ? 1 : .95, animate, 200);
                AnimateProviderProperty(card.Scale, ScaleTransform.ScaleYProperty, scale, animate, 200);
                AnimateProviderProperty(card.Perspective, SkewTransform.AngleYProperty, active ? 0 : direction * 4, animate, 200);
                AnimateProviderProperty(card.Lift, TranslateTransform.XProperty, spread ? direction * 7 : 0, animate, 200);
                AnimateProviderProperty(card.Lift, TranslateTransform.YProperty, active ? -9 : 0, animate, 200);
                AnimateProviderProperty(card.Shadow, DropShadowEffect.ShadowDepthProperty, active ? 9 : 5, animate, 200);
                AnimateProviderProperty(card.Shadow, DropShadowEffect.BlurRadiusProperty, active ? 22 : 15, animate, 200);
                AnimateProviderProperty(card.Halo, Brush.OpacityProperty, active || selected ? 1 : .62, animate, 200);
                AnimateProviderProperty(card.Sheen, Brush.OpacityProperty, active ? 1 : .55, animate, 200);
            }
        }

        private void ClearModdedProviderSelection()
        {
            if (selectedModdedProvider == null) return;
            selectedModdedProvider = null;
            UpdateModdedProviderFan();
        }

        private void AnimateProviderProperty(Animatable transform, DependencyProperty property, double target, bool animate, int duration)
        {
            if (animate && Equals(transform.GetAnimationBaseValue(property), target)) return;
            double start = (double)transform.GetValue(property);
            transform.BeginAnimation(property, null);
            transform.SetValue(property, target);
            if (animate && preferences.Appearance.Motion > 0 && Math.Abs(target - start) > .1)
                transform.BeginAnimation(property, UiMotion.Ease(start, target, duration, preferences.Appearance.Motion));
        }

    }
}
