using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private const int CreditsLaserTravelMilliseconds = 25;
        private const int CreditsLaserEraseMilliseconds = 65;
        private Action resetCraftyEffect;

        private sealed class CraftyFallenControl
        {
            internal FrameworkElement Control;
            internal Image Image;
            internal Point Position;
            internal Vector Velocity;
            internal double Angle;
            internal double AngularVelocity;
            internal double Opacity;
            internal bool HitTestVisible;
            internal double InverseMass => 1 / Math.Max(1, Image.Width * Image.Height / 1000);
            internal double InverseInertia => 12 * InverseMass / (Image.Width * Image.Width + Image.Height * Image.Height);
            internal Point Center => Position + new Vector(Image.Width / 2, Image.Height / 2);
            internal Vector AxisX => new Vector(Math.Cos(Angle), Math.Sin(Angle));
            internal Vector AxisY => new Vector(-Math.Sin(Angle), Math.Cos(Angle));
            internal double Radius(Vector axis) => Math.Abs(Vector.Multiply(axis, AxisX)) * Image.Width / 2 +
                Math.Abs(Vector.Multiply(axis, AxisY)) * Image.Height / 2;
            internal Rect Bounds
            {
                get
                {
                    double x = Radius(new Vector(1, 0)), y = Radius(new Vector(0, 1));
                    return new Rect(Center.X - x, Center.Y - y, x * 2, y * 2);
                }
            }

            internal Point[] Corners()
            {
                Vector x = AxisX * (Image.Width / 2), y = AxisY * (Image.Height / 2);
                Point center = Center;
                return new[] { center - x - y, center + x - y, center + x + y, center - x + y };
            }

            internal double TopAt(double x)
            {
                var corners = Corners();
                double top = double.PositiveInfinity;
                for (int i = 0; i < corners.Length; i++)
                {
                    Point a = corners[i], b = corners[(i + 1) % corners.Length];
                    if (x < Math.Min(a.X, b.X) || x > Math.Max(a.X, b.X)) continue;
                    double y = Math.Abs(a.X - b.X) < .001 ? Math.Min(a.Y, b.Y) :
                        a.Y + (b.Y - a.Y) * (x - a.X) / (b.X - a.X);
                    top = Math.Min(top, y);
                }
                return double.IsInfinity(top) ? Bounds.Top : top;
            }
        }

        private const double CraftyGravity = 1450;

        private static void StepCraftyPhysics(List<CraftyFallenControl> bodies, double width, double height, double delta)
        {
            // Small fixed steps keep narrow labels from tunnelling through larger tiles.
            int steps = Math.Max(1, (int)Math.Ceiling(delta * 120));
            double step = delta / steps;
            for (int frame = 0; frame < steps; frame++)
            {
                foreach (var body in bodies)
                {
                    body.Velocity.Y += CraftyGravity * step;
                    body.Position += body.Velocity * step;
                    body.AngularVelocity = Math.Max(-12, Math.Min(12, body.AngularVelocity));
                    body.Angle += body.AngularVelocity * step;
                    body.AngularVelocity *= Math.Pow(.994, step * 60);
                    KeepCraftyBodyInWindow(body, width, height);
                }

                for (int iteration = 0; iteration < 6; iteration++)
                {
                    for (int i = 0; i < bodies.Count; i++)
                        for (int j = i + 1; j < bodies.Count; j++)
                            ResolveCraftyContact(bodies[i], bodies[j]);
                    foreach (var body in bodies) KeepCraftyBodyInWindow(body, width, height);
                }
            }
        }

        private static double Cross(Vector a, Vector b) => a.X * b.Y - a.Y * b.X;

        private static Vector Perpendicular(Vector vector) => new Vector(-vector.Y, vector.X);

        private static double Projection(Point point, Vector axis) => Vector.Multiply((Vector)point, axis);

        private static void SupportInterval(CraftyFallenControl body, Vector normal, Vector tangent,
            out double edge, out double minimum, out double maximum)
        {
            edge = Projection(body.Center, normal) + body.Radius(normal);
            minimum = double.PositiveInfinity;
            maximum = double.NegativeInfinity;
            foreach (Point corner in body.Corners())
            {
                if (edge - Projection(corner, normal) > .55) continue;
                double along = Projection(corner, tangent);
                minimum = Math.Min(minimum, along);
                maximum = Math.Max(maximum, along);
            }
        }

        private static void KeepCraftyBodyInWindow(CraftyFallenControl body, double width, double height)
        {
            var bounds = body.Bounds;
            ResolveCraftyWall(body, new Vector(-1, 0), -bounds.Left);
            ResolveCraftyWall(body, new Vector(1, 0), body.Bounds.Right - width);
            ResolveCraftyWall(body, new Vector(0, -1), -body.Bounds.Top);
            ResolveCraftyWall(body, new Vector(0, 1), body.Bounds.Bottom - Math.Max(0, height - 6));
        }

        private static void ResolveCraftyWall(CraftyFallenControl body, Vector normal, double penetration)
        {
            if (penetration <= 0) return;
            body.Position -= normal * penetration;
            Vector tangent = Perpendicular(normal);
            SupportInterval(body, normal, tangent, out double edge, out double min, out double max);
            var contact = (Point)(normal * edge + tangent * ((min + max) / 2));
            CraftyImpulse(body, null, normal, contact);
        }

        private static void ResolveCraftyContact(CraftyFallenControl a, CraftyFallenControl b)
        {
            if (!a.Bounds.IntersectsWith(b.Bounds)) return;
            Vector separation = b.Center - a.Center;
            Vector normal = new Vector();
            double penetration = double.PositiveInfinity;
            foreach (Vector axis in new[] { a.AxisX, a.AxisY, b.AxisX, b.AxisY })
            {
                double separationOnAxis = Vector.Multiply(separation, axis);
                double depth = a.Radius(axis) + b.Radius(axis) - Math.Abs(separationOnAxis);
                if (depth <= 0) return;
                if (depth >= penetration) continue;
                normal = separationOnAxis >= 0 ? axis : -axis;
                penetration = depth;
            }
            double massA = a.InverseMass, massB = b.InverseMass;
            double total = massA + massB;
            // Keep a tiny contact overlap so resting stacks do not jitter between separation and collision.
            double correction = Math.Max(0, penetration - .05) * .85;
            a.Position -= normal * (correction * massA / total);
            b.Position += normal * (correction * massB / total);
            Vector tangent = Perpendicular(normal);
            SupportInterval(a, normal, tangent, out double edgeA, out double minA, out double maxA);
            SupportInterval(b, -normal, tangent, out double edgeB, out double minB, out double maxB);
            double along = (Math.Max(minA, minB) + Math.Min(maxA, maxB)) / 2;
            Point contact = (Point)(normal * ((edgeA - edgeB) / 2) + tangent * along);
            CraftyImpulse(a, b, normal, contact);
        }

        private static void CraftyImpulse(CraftyFallenControl a, CraftyFallenControl b, Vector normal, Point contact)
        {
            Vector ra = contact - a.Center, rb = b == null ? new Vector() : contact - b.Center;
            Vector Relative() => (b == null ? new Vector() : b.Velocity + Perpendicular(rb) * b.AngularVelocity) -
                (a.Velocity + Perpendicular(ra) * a.AngularVelocity);
            double EffectiveMass(Vector axis)
            {
                double armA = Cross(ra, axis), armB = Cross(rb, axis);
                return a.InverseMass + armA * armA * a.InverseInertia +
                    (b == null ? 0 : b.InverseMass + armB * armB * b.InverseInertia);
            }
            void Apply(Vector appliedImpulse)
            {
                a.Velocity -= appliedImpulse * a.InverseMass;
                a.AngularVelocity -= Cross(ra, appliedImpulse) * a.InverseInertia;
                if (b != null)
                {
                    b.Velocity += appliedImpulse * b.InverseMass;
                    b.AngularVelocity += Cross(rb, appliedImpulse) * b.InverseInertia;
                }
            }
            Vector relative = Relative();
            double closing = Vector.Multiply(relative, normal);
            if (closing >= 0) return;
            double bounce = closing < -120 ? .24 : 0;
            double impulse = -(1 + bounce) * closing / EffectiveMass(normal);
            Apply(normal * impulse);
            Vector tangent = Perpendicular(normal);
            double friction = -Vector.Multiply(Relative(), tangent) / EffectiveMass(tangent);
            friction = Math.Max(-impulse * .48, Math.Min(impulse * .48, friction));
            Apply(tangent * friction);
        }

        private void OpenCredits(object sender, RoutedEventArgs e)
        {
            resetCraftyEffect?.Invoke();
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
                if (name == "Nfcrafty") AttachCraftyCredits(text, layout);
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

        private void AttachCraftyCredits(TextBlock name, Grid layout)
        {
            const double size = 46;
            var layer = new Canvas { IsHitTestVisible = false, ClipToBounds = true };
            Panel.SetZIndex(layer, 7);
            var kick = new Button { Content = "Kick Crafty", HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 10, 12, 0),
                Padding = new Thickness(13, 8, 13, 8), FontWeight = FontWeights.SemiBold,
                Style = (Style)FindResource("ActionButton") };
            kick.Background = new SolidColorBrush(Color.FromRgb(194, 38, 55));
            kick.Foreground = Brushes.White;
            kick.BorderBrush = new SolidColorBrush(Color.FromRgb(255, 113, 124));
            Panel.SetZIndex(kick, 8);
            var box = new Border { Width = size, Height = size, Background = Brushes.Black,
                BorderBrush = new SolidColorBrush(Color.FromRgb(70, 70, 70)), BorderThickness = new Thickness(1),
                Visibility = Visibility.Collapsed };
            Canvas.SetZIndex(box, 1);
            layer.Children.Add(box);
            var random = new Random();
            var emitter = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(520) };
            var motion = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(16) };
            var clock = new Stopwatch();
            var fallen = new List<CraftyFallenControl>();
            FrameworkElement landingControl = null;
            CraftyFallenControl standingOn = null;
            double elapsed = 0, flightTime = 0;
            Point position = new Point(), start = new Point(), target = new Point();
            Vector launchVelocity = new Vector();
            bool jumping = false, escaped = false, creditsUnloaded = false, firstJump = true;
            EventHandler deactivate = null;
            MouseWheelEventHandler blockWheel = (sender, args) => args.Handled = true;
            bool IsScrollbarInput(object source)
            {
                for (var element = source as Visual; element != null && element != Shell;
                    element = VisualTreeHelper.GetParent(element) as Visual)
                    if (element is ScrollBar) return true;
                return false;
            }
            MouseButtonEventHandler blockScrollbar = (sender, args) =>
            {
                if (IsScrollbarInput(args.OriginalSource)) args.Handled = true;
            };
            KeyEventHandler blockScrollbarKeys = (sender, args) =>
            {
                if (IsScrollbarInput(args.OriginalSource)) args.Handled = true;
            };

            double MaxX() => Math.Max(0, layer.ActualWidth - size);
            double Floor() => Math.Max(0, layer.ActualHeight - size - 6);
            Point Clamp(Point point) => new Point(Math.Max(0, Math.Min(MaxX(), point.X)),
                Math.Min(Floor(), point.Y));

            void AttachLayer()
            {
                if (layer.Parent == null) Page.Children.Add(layer);
                layer.UpdateLayout();
            }

            void Place(Point point)
            {
                position = Clamp(point);
                Canvas.SetLeft(box, position.X);
                Canvas.SetTop(box, position.Y);
            }

            Rect Bounds(FrameworkElement element) => element.TransformToVisual(layer)
                .TransformBounds(new Rect(new Point(), element.RenderSize));

            IEnumerable<FrameworkElement> FindControls(DependencyObject root)
            {
                if (root is FrameworkElement element)
                {
                    if (!element.IsVisible || element.Opacity < .99) yield break;
                    bool selectable = element is ButtonBase || element is TextBox || element is ComboBox ||
                        element is Slider || element is ProgressBar || element is ScrollBar ||
                        element is TextBlock text && !string.IsNullOrWhiteSpace(text.Text) ||
                        element is Image image && image.Source != null;
                    if (selectable)
                    {
                        if (element != name && element.ActualWidth >= 9 && element.ActualHeight >= 9)
                            yield return element;
                        yield break;
                    }
                }
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                    foreach (var child in FindControls(VisualTreeHelper.GetChild(root, i)))
                        yield return child;
            }

            IEnumerable<FrameworkElement> LandingTargets(FrameworkElement root, bool inDrawer)
            {
                var drawer = PanelLayer.IsVisible ? Bounds(Drawer) : Rect.Empty;
                var window = new Rect(0, 0, layer.ActualWidth, layer.ActualHeight);
                foreach (var control in FindControls(root))
                {
                    var bounds = Bounds(control);
                    var visible = window;
                    for (DependencyObject ancestor = VisualTreeHelper.GetParent(control); ancestor != null && ancestor != root;
                        ancestor = VisualTreeHelper.GetParent(ancestor))
                        if (ancestor is ScrollViewer scroll) visible.Intersect(Bounds(scroll));
                    if (bounds.Top < 0 || !visible.Contains(bounds) ||
                        (!inDrawer && !drawer.IsEmpty && drawer.IntersectsWith(bounds)) ||
                        fallen.Any(item => item.Control == control)) continue;
                    yield return control;
                }
            }

            void EscapeCredits()
            {
                if (escaped) { ClosePanel(); return; }
                escaped = true;
                emitter.Stop();
                LibraryScroll.Stop();
                PinnedScroll.Stop();
                Shell.AddHandler(Mouse.PreviewMouseWheelEvent, blockWheel);
                Shell.AddHandler(Mouse.PreviewMouseDownEvent, blockScrollbar);
                Shell.AddHandler(Keyboard.PreviewKeyDownEvent, blockScrollbarKeys);
                if (kick.Parent == null) Page.Children.Add(kick);
                ClosePanel();
            }

            void DropControl()
            {
                var control = landingControl;
                landingControl = null;
                if (control == null || !control.IsVisible || control.Opacity < .99 ||
                    PresentationSource.FromVisual(control) == null) return;
                var bounds = Bounds(control);
                if (bounds.Width <= 0 || bounds.Height <= 0 || bounds.Top >= layer.ActualHeight - bounds.Height) return;
                if (!new Rect(position, new Size(size, size)).IntersectsWith(bounds)) return;

                // Capture the existing visual so its original layout and bindings survive the fall.
                var drawing = new DrawingVisual();
                using (var context = drawing.RenderOpen())
                    context.DrawRectangle(new VisualBrush(control), null, new Rect(new Point(), bounds.Size));
                double dpi = VisualTreeHelper.GetDpi(layer).DpiScaleX;
                var bitmap = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(bounds.Width * dpi)),
                    Math.Max(1, (int)Math.Ceiling(bounds.Height * dpi)), 96 * dpi, 96 * dpi, PixelFormats.Pbgra32);
                bitmap.Render(drawing);
                bitmap.Freeze();
                var image = new Image { Source = bitmap, Width = bounds.Width, Height = bounds.Height,
                    IsHitTestVisible = false, RenderTransformOrigin = new Point(.5, .5),
                    RenderTransform = new RotateTransform() };
                Canvas.SetLeft(image, bounds.Left);
                Canvas.SetTop(image, bounds.Top);
                var item = new CraftyFallenControl { Control = control, Image = image,
                    Position = bounds.TopLeft, Velocity = new Vector(random.Next(-60, 61), 45),
                    AngularVelocity = (1.4 + random.NextDouble() * 1.8) * (random.Next(2) == 0 ? -1 : 1),
                    HitTestVisible = control.IsHitTestVisible, Opacity = control.Opacity };
                fallen.Add(item);
                standingOn = item;
                layer.Children.Add(image);
                if (control == CloseDrawerButton)
                    EscapeCredits();
                else
                {
                    control.SetCurrentValue(OpacityProperty, 0d);
                    control.SetCurrentValue(IsHitTestVisibleProperty, false);
                }
            }

            void AdvanceFallingControls(double step)
            {
                StepCraftyPhysics(fallen, layer.ActualWidth, layer.ActualHeight, step);
                foreach (var item in fallen)
                {
                    Canvas.SetLeft(item.Image, item.Position.X);
                    Canvas.SetTop(item.Image, item.Position.Y);
                    ((RotateTransform)item.Image.RenderTransform).Angle = item.Angle * 180 / Math.PI;
                }
            }

            void EmitCoins()
            {
                if (!name.IsVisible || !name.IsMouseOver || layer.Children.Count - fallen.Count > 24) return;
                AttachLayer();
                Point origin = name.TranslatePoint(new Point(name.ActualWidth / 2, name.ActualHeight / 2), layer);
                for (int i = 0; i < 5; i++)
                {
                    double diameter = random.Next(10, 17);
                    var coin = new Ellipse { Width = diameter, Height = diameter,
                        Stroke = Brushes.DarkGoldenrod, StrokeThickness = 1.5,
                        Fill = new LinearGradientBrush(Color.FromRgb(255, 240, 140),
                            Color.FromRgb(232, 150, 18), 45), IsHitTestVisible = false };
                    var shift = new TranslateTransform();
                    coin.RenderTransform = shift;
                    Canvas.SetLeft(coin, origin.X - diameter / 2);
                    Canvas.SetTop(coin, origin.Y - diameter / 2);
                    layer.Children.Add(coin);
                    var duration = TimeSpan.FromMilliseconds(random.Next(650, 950));
                    shift.BeginAnimation(TranslateTransform.XProperty,
                        new DoubleAnimation(0, random.Next(-80, 81), duration));
                    var arc = new DoubleAnimationUsingKeyFrames { Duration = duration };
                    arc.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
                    arc.KeyFrames.Add(new EasingDoubleKeyFrame(-random.Next(30, 85), KeyTime.FromPercent(.38),
                        new QuadraticEase { EasingMode = EasingMode.EaseOut }));
                    arc.KeyFrames.Add(new EasingDoubleKeyFrame(random.Next(30, 90), KeyTime.FromPercent(1),
                        new QuadraticEase { EasingMode = EasingMode.EaseIn }));
                    shift.BeginAnimation(TranslateTransform.YProperty, arc);
                    var fade = new DoubleAnimationUsingKeyFrames { Duration = duration };
                    fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(.45)));
                    fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
                    fade.Completed += delegate { layer.Children.Remove(coin); };
                    coin.BeginAnimation(OpacityProperty, fade);
                }
            }

            void BeginJump()
            {
                start = position;
                standingOn = null;
                var targets = LandingTargets(Shell, false);
                if (panelOpen && PanelLayer.IsVisible)
                    targets = targets.Concat(LandingTargets(Drawer, true));
                var choices = targets.ToArray();
                landingControl = firstJump && CloseDrawerButton.IsVisible ? CloseDrawerButton :
                    choices.Length > 0 ? choices[random.Next(choices.Length)] : null;
                firstJump = false;
                if (landingControl != null)
                {
                    var bounds = Bounds(landingControl);
                    target = Clamp(new Point(bounds.Left + (bounds.Width - size) / 2, bounds.Top - size + 2));
                }
                else target = Clamp(new Point(random.NextDouble() * MaxX(), Floor()));
                Vector displacement = target - start;
                flightTime = Math.Max(.72, Math.Sqrt(2 * Math.Abs(displacement.Y) / CraftyGravity) + .27);
                flightTime = Math.Max(flightTime, Math.Abs(displacement.X) / 850);
                launchVelocity = new Vector(displacement.X / flightTime,
                    displacement.Y / flightTime - CraftyGravity * flightTime / 2);
                elapsed = 0;
                jumping = true;
            }

            void Reset()
            {
                emitter.Stop();
                motion.Stop();
                clock.Reset();
                foreach (var item in fallen)
                {
                    item.Control.SetCurrentValue(OpacityProperty, item.Opacity);
                    item.Control.SetCurrentValue(IsHitTestVisibleProperty, item.HitTestVisible);
                }
                fallen.Clear();
                landingControl = null;
                standingOn = null;
                box.Visibility = Visibility.Collapsed;
                layer.Children.Clear();
                layer.Children.Add(box);
                Page.Children.Remove(layer);
                Page.Children.Remove(kick);
                Shell.RemoveHandler(Mouse.PreviewMouseWheelEvent, blockWheel);
                Shell.RemoveHandler(Mouse.PreviewMouseDownEvent, blockScrollbar);
                Shell.RemoveHandler(Keyboard.PreviewKeyDownEvent, blockScrollbarKeys);
                if (resetCraftyEffect == (Action)Reset) resetCraftyEffect = null;
                escaped = false;
                if (creditsUnloaded) Deactivated -= deactivate;
            }

            void Reveal()
            {
                if (box.Visibility == Visibility.Visible) return;
                AttachLayer();
                var origin = name.TranslatePoint(new Point(name.ActualWidth + 12, 0), layer);
                Place(origin);
                box.Visibility = Visibility.Visible;
                resetCraftyEffect = Reset;
                elapsed = 0;
                firstJump = true;
                jumping = false;
                clock.Restart();
                motion.Start();
            }

            emitter.Tick += delegate
            {
                if (!name.IsMouseOver || !layout.IsVisible) { emitter.Stop(); return; }
                EmitCoins();
            };
            motion.Tick += delegate
            {
                if (!escaped && (!layout.IsVisible || !panelOpen)) { Reset(); return; }
                double step = Math.Min(.05, clock.Elapsed.TotalSeconds);
                clock.Restart();
                elapsed += step;
                AdvanceFallingControls(step);
                if (jumping)
                {
                    double t = Math.Min(flightTime, elapsed);
                    Point next = Clamp(start + launchVelocity * t + new Vector(0, CraftyGravity * t * t / 2));
                    bool descending = launchVelocity.Y + CraftyGravity * t > 0;
                    if (descending)
                    {
                        // Land on the highest fallen platform crossed during this step.
                        double center = next.X + size / 2;
                        standingOn = fallen.Where(item => center >= item.Bounds.Left && center <= item.Bounds.Right &&
                            position.Y + size <= item.TopAt(center) + 2 && next.Y + size >= item.TopAt(center))
                            .OrderBy(item => item.TopAt(center)).FirstOrDefault();
                    }
                    if (standingOn != null)
                    {
                        Place(new Point(next.X, standingOn.TopAt(next.X + size / 2) - size));
                        landingControl = null;
                        jumping = false;
                        elapsed = 0;
                    }
                    else if (t >= flightTime)
                    {
                        Place(target);
                        jumping = false;
                        elapsed = 0;
                        DropControl();
                    }
                    else Place(next);
                }
                else
                {
                    if (standingOn != null)
                        Place(new Point(standingOn.Center.X - size / 2,
                            standingOn.TopAt(standingOn.Center.X) - size));
                    else Place(position);
                    if (elapsed >= .22) BeginJump();
                }
            };

            name.Cursor = Cursors.Hand;
            name.Focusable = true;
            name.MouseEnter += delegate { EmitCoins(); emitter.Start(); };
            name.MouseLeave += delegate { emitter.Stop(); };
            name.MouseLeftButtonUp += delegate { Reveal(); };
            name.KeyDown += (sender, args) =>
            {
                if (args.Key != Key.Enter && args.Key != Key.Space) return;
                Reveal();
                args.Handled = true;
            };
            kick.Click += delegate { Reset(); };
            layout.IsVisibleChanged += delegate { if (!layout.IsVisible && !escaped) Reset(); };
            deactivate = delegate { Reset(); };
            Deactivated += deactivate;
            layout.Unloaded += delegate
            {
                creditsUnloaded = true;
                if (!escaped) Reset();
            };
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
