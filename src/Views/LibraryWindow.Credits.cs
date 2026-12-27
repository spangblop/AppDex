using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private const int CreditsLaserTravelMilliseconds = 25;
        private const int CreditsLaserEraseMilliseconds = 65;

        private void OpenCredits(object sender, RoutedEventArgs e)
        {
            var credits = new StackPanel();
            var lasers = new Grid { IsHitTestVisible = false, ClipToBounds = true };
            var layout = new Grid { Children = { credits, lasers } };
            var portrait = new Image { Width = 86, Height = 153, Stretch = Stretch.Uniform,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(22, 0, 0, 0), Visibility = Visibility.Hidden, IsHitTestVisible = false };
            var cat = new Image { Width = 32, Height = 35, Stretch = Stretch.Uniform,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0),
                Visibility = Visibility.Hidden, IsHitTestVisible = false };
            RenderOptions.SetBitmapScalingMode(cat, BitmapScalingMode.NearestNeighbor);
            bool taytoAwakened = false;
            bool morphoAwakened = false;
            Canvas clash = null;

            void AwakenTayto(TextBlock taytoName)
            {
                if (taytoAwakened || morphoAwakened) return;
                portrait.Source = new BitmapImage(new Uri("pack://application:,,,/AppDex;component/Assets/LordTayto.jpg"));
                portrait.Visibility = Visibility.Visible;
                portrait.BeginAnimation(OpacityProperty, Motion(0, 1, 180));
                uiSounds.Prepare(UiCue.Laser);
                uiSounds.Prepare(UiCue.LaserClash);
                taytoName.Foreground = new SolidColorBrush(Color.FromRgb(21, 178, 231));
                taytoAwakened = true;
            }

            void EndClash()
            {
                if (clash != null)
                {
                    uiSounds.Stop(UiCue.LaserClash);
                    clash.BeginAnimation(OpacityProperty, null);
                    lasers.Children.Remove(clash);
                    clash = null;
                }
                cat.Visibility = Visibility.Hidden;
            }

            void StartClash()
            {
                if (!taytoAwakened || clash != null || !portrait.IsVisible) return;
                if (cat.Source == null)
                    cat.Source = new BitmapImage(new Uri("pack://application:,,,/AppDex;component/Assets/CreditsCat.png"));
                cat.Visibility = Visibility.Visible;
                clash = new Canvas { IsHitTestVisible = false };
                lasers.Children.Add(clash);

                var tayto = TaytoEyes(portrait, lasers);
                Point catLeft = CreditsEye(cat, lasers, .38, .42);
                Point catRight = CreditsEye(cat, lasers, .72, .41);
                Point impact = new Point((tayto.Left.X + tayto.Right.X + catLeft.X + catRight.X) / 4,
                    (tayto.Left.Y + tayto.Right.Y + catLeft.Y + catRight.Y) / 4);
                DrawCreditsLaser(clash, tayto.Left, impact);
                DrawCreditsLaser(clash, tayto.Right, impact);
                DrawCreditsLaser(clash, catLeft, impact, defending: true);
                DrawCreditsLaser(clash, catRight, impact, defending: true);
                var spark = new Ellipse { Width = 18, Height = 18, Fill = new RadialGradientBrush(
                    Colors.White, Color.FromArgb(0, 255, 210, 150)) };
                Canvas.SetLeft(spark, impact.X - 9);
                Canvas.SetTop(spark, impact.Y - 9);
                clash.Children.Add(spark);
                uiSounds.Play(UiCue.LaserClash);

                if (preferences.Appearance.Motion > 0)
                    clash.BeginAnimation(OpacityProperty, new DoubleAnimation(.76, 1, TimeSpan.FromMilliseconds(180))
                    { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
            }

            EventHandler deactivated = delegate { EndClash(); };
            Deactivated += deactivated;
            layout.IsVisibleChanged += delegate { if (!layout.IsVisible) EndClash(); };
            layout.Unloaded += delegate { EndClash(); Deactivated -= deactivated; };

            TextBlock Name(string name, double size, double bottomMargin)
            {
                var text = new TextBlock { Text = name, FontSize = size, Margin = new Thickness(0, 0, 0, bottomMargin),
                    HorizontalAlignment = HorizontalAlignment.Left };
                var scale = new ScaleTransform(1, 1);
                text.RenderTransformOrigin = new Point(0, 0.5);
                text.RenderTransform = scale;
                void ScaleTo(double value)
                {
                    double start = scale.ScaleX;
                    scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    scale.ScaleX = scale.ScaleY = value;
                    if (preferences.Appearance.Motion > 0)
                    {
                        scale.BeginAnimation(ScaleTransform.ScaleXProperty, Motion(start, value, 130));
                        scale.BeginAnimation(ScaleTransform.ScaleYProperty, Motion(start, value, 130));
                    }
                }
                text.MouseEnter += delegate { ScaleTo(1.07); };
                text.MouseLeave += delegate { ScaleTo(1); };
                if (name == "Lord Tayto")
                {
                    text.Cursor = Cursors.Hand;
                    text.Focusable = true;
                    text.MouseLeftButtonUp += delegate { AwakenTayto(text); };
                    text.KeyDown += (source, args) =>
                    {
                        if (args.Key != Key.Enter && args.Key != Key.Space) return;
                        AwakenTayto(text);
                        args.Handled = true;
                    };
                }
                else if (name == "Spangblop")
                {
                    text.MouseEnter += delegate { StartClash(); };
                    text.MouseLeave += delegate { EndClash(); };
                }
                else text.MouseEnter += delegate
                {
                    if (taytoAwakened) EraseCreditsName(text, portrait, lasers);
                };
                return text;
            }

            credits.Children.Add(new TextBlock { Text = "Developer", FontSize = 17, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 8) });
            var developerName = Name("Spangblop", 15, 0);
            developerName.VerticalAlignment = VerticalAlignment.Center;
            credits.Children.Add(new StackPanel { Orientation = Orientation.Horizontal,
                Margin = new Thickness(0, 0, 0, 8), Children = { developerName, cat } });
            credits.Children.Add(new TextBlock { Text = "Early testers / adopters", FontSize = 17, FontWeight = FontWeights.SemiBold,
                Margin = new Thickness(0, 0, 0, 8) });

            var testers = new StackPanel();
            foreach (string name in new[] { "Brandon Pearce", "Nfcrafty", "Vector Farr", "Lord Tayto", "Logan Rall", "Snorlord", "Morpho" })
            {
                var text = Name(name, 14, 6);
                testers.Children.Add(name == "Morpho" ? CreateMorphoCreditsRow(text, layout, lasers,
                    () => !taytoAwakened, active => morphoAwakened = active) : text);
            }
            var testersLayout = new Grid {
                ColumnDefinitions = { new ColumnDefinition { Width = GridLength.Auto, MinWidth = 204 },
                    new ColumnDefinition { Width = GridLength.Auto } },
                Children = { testers, portrait }
            };
            Grid.SetColumn(portrait, 1);
            credits.Children.Add(testersLayout);
            ShowPanel("Credits", ToolsScroll(layout), centered: true);
        }

        private void EraseCreditsName(TextBlock name, Image portrait, Grid lasers)
        {
            if (!name.IsHitTestVisible || !name.IsVisible || !portrait.IsVisible || portrait.ActualWidth <= 0) return;
            name.IsHitTestVisible = false;
            name.Focusable = false;

            // The eye coordinates are relative to the original portrait, so they scale with the image.
            var eyes = TaytoEyes(portrait, lasers);
            Point target = name.TranslatePoint(new Point(name.ActualWidth / 2, name.ActualHeight / 2), lasers);
            var burst = new Canvas { IsHitTestVisible = false };
            lasers.Children.Add(burst);
            uiSounds.Play(UiCue.Laser);
            DrawCreditsLaser(burst, eyes.Left, target);
            DrawCreditsLaser(burst, eyes.Right, target);

            var disappear = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(CreditsLaserEraseMilliseconds))
            { BeginTime = TimeSpan.FromMilliseconds(CreditsLaserTravelMilliseconds) };
            disappear.Completed += delegate
            {
                // Preserve the row's space so another name cannot move under the stationary pointer.
                name.Visibility = Visibility.Hidden;
                name.BeginAnimation(OpacityProperty, null);
            };
            name.BeginAnimation(OpacityProperty, disappear);

            var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(85))
            { BeginTime = TimeSpan.FromMilliseconds(CreditsLaserTravelMilliseconds + 10) };
            fade.Completed += delegate { lasers.Children.Remove(burst); };
            burst.BeginAnimation(OpacityProperty, fade);
        }

        private static Point CreditsEye(Image portrait, Grid lasers, double x, double y) =>
            portrait.TranslatePoint(new Point(portrait.ActualWidth * x, portrait.ActualHeight * y), lasers);

        private static (Point Left, Point Right) TaytoEyes(Image portrait, Grid lasers) =>
            (CreditsEye(portrait, lasers, .409, .491), CreditsEye(portrait, lasers, .585, .494));

        private static void DrawCreditsLaser(Canvas burst, Point eye, Point target, bool defending = false)
        {
            var colors = defending
                ? new[] { (Color.FromArgb(100, 0, 185, 255), 6.0), (Color.FromRgb(29, 193, 255), 2.4), (Color.FromRgb(216, 248, 255), .8) }
                : new[] { (Color.FromArgb(100, 255, 0, 0), 6.0), (Color.FromRgb(255, 49, 49), 2.4), (Color.FromRgb(255, 230, 210), .8) };
            foreach (var (color, thickness) in colors)
            {
                var beam = new Line { X1 = eye.X, Y1 = eye.Y, X2 = target.X, Y2 = target.Y,
                    Stroke = new SolidColorBrush(color), StrokeThickness = thickness,
                    StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
                burst.Children.Add(beam);
                beam.BeginAnimation(Line.X2Property, new DoubleAnimation(eye.X, target.X, TimeSpan.FromMilliseconds(CreditsLaserTravelMilliseconds)));
                beam.BeginAnimation(Line.Y2Property, new DoubleAnimation(eye.Y, target.Y, TimeSpan.FromMilliseconds(CreditsLaserTravelMilliseconds)));
            }
            var glow = new Ellipse { Width = 5, Height = 5, Fill = defending ? Brushes.DeepSkyBlue : Brushes.OrangeRed };
            Canvas.SetLeft(glow, eye.X - 2.5);
            Canvas.SetTop(glow, eye.Y - 2.5);
            burst.Children.Add(glow);
        }
    }
}
