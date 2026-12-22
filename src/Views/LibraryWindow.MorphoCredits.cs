using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Forms = System.Windows.Forms;

namespace GameShelf
{
    public partial class LibraryWindow
    {
        private static BitmapImage MorphoArtwork(string filename)
        {
            var image = new BitmapImage(new Uri("pack://application:,,,/AppDex;component/Assets/" + filename));
            image.Freeze();
            return image;
        }

        private FrameworkElement CreateMorphoCreditsRow(TextBlock name, Grid layout, Grid effects,
            Func<bool> canActivate, Action<bool> setActive)
        {
            var particles = new Canvas { IsHitTestVisible = false };
            effects.Children.Add(particles);
            var portraitLayer = new Canvas { ClipToBounds = true };
            var preview = new Image { Width = 116, Height = 84, Stretch = Stretch.Uniform,
                Visibility = Visibility.Collapsed, Focusable = true, Cursor = Cursors.Hand };
            portraitLayer.Children.Add(preview);
            name.Cursor = Cursors.Hand;
            name.Focusable = true;
            name.VerticalAlignment = VerticalAlignment.Top;
            var emitter = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(430) };
            var attraction = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(33) };
            var random = new Random();
            BitmapImage particleArtwork = null;
            DateTime revealedAt = DateTime.MinValue;
            bool flashPlaying = false;

            void Emit(int count)
            {
                if (!canActivate() || flashPlaying || !name.IsVisible || !IsActive || !name.IsMouseOver) return;
                particleArtwork = particleArtwork ?? MorphoArtwork("MorphoParticle.jpg");
                Point origin = name.TranslatePoint(new Point(name.ActualWidth / 2, name.ActualHeight / 2), effects);
                for (int i = 0; i < count && particles.Children.Count < 16; i++)
                {
                    double size = random.Next(16, 30);
                    double dx = random.Next(28, 140) * (random.Next(2) == 0 ? -1 : 1);
                    double rise = random.Next(24, 94);
                    var duration = TimeSpan.FromMilliseconds(random.Next(650, 1150));
                    var translate = new TranslateTransform();
                    var rotate = new RotateTransform(random.Next(-22, 23));
                    var transforms = new TransformGroup { Children = { rotate, translate } };
                    var particle = new Image { Source = particleArtwork, Width = size, Height = size,
                        IsHitTestVisible = false, RenderTransform = transforms, RenderTransformOrigin = new Point(.5, .5) };
                    Canvas.SetLeft(particle, origin.X - size / 2);
                    Canvas.SetTop(particle, origin.Y - size / 2);
                    particles.Children.Add(particle);
                    translate.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, dx, duration));
                    var arc = new DoubleAnimationUsingKeyFrames { Duration = duration };
                    arc.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(0)));
                    arc.KeyFrames.Add(new EasingDoubleKeyFrame(-rise, KeyTime.FromPercent(.35), new QuadraticEase { EasingMode = EasingMode.EaseOut }));
                    arc.KeyFrames.Add(new EasingDoubleKeyFrame(32, KeyTime.FromPercent(1), new QuadraticEase { EasingMode = EasingMode.EaseIn }));
                    translate.BeginAnimation(TranslateTransform.YProperty, arc);
                    rotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(rotate.Angle, random.Next(-85, 86), duration));
                    var fade = new DoubleAnimationUsingKeyFrames { Duration = duration };
                    fade.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromPercent(.18)));
                    fade.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromPercent(1)));
                    fade.Completed += delegate { particles.Children.Remove(particle); };
                    particle.BeginAnimation(OpacityProperty, fade);
                }
            }

            void Reset()
            {
                emitter.Stop();
                attraction.Stop();
                particles.Children.Clear();
                preview.BeginAnimation(OpacityProperty, null);
                preview.Visibility = Visibility.Collapsed;
                PanelLayer.Children.Remove(portraitLayer);
                if (!flashPlaying)
                {
                    setActive(false);
                    name.ClearValue(TextBlock.ForegroundProperty);
                }
            }

            void Reveal()
            {
                if (!canActivate() || flashPlaying || preview.IsVisible) return;
                setActive(true);
                name.Foreground = new SolidColorBrush(Color.FromRgb(176, 108, 245));
                preview.Source = preview.Source ?? MorphoArtwork("MorphoPortrait.jpg");
                const double margin = 16;
                Canvas.SetLeft(preview, margin + random.NextDouble() * Math.Max(0, PanelLayer.ActualWidth - preview.Width - margin * 2));
                Canvas.SetTop(preview, margin + random.NextDouble() * Math.Max(0, PanelLayer.ActualHeight - preview.Height - margin * 2));
                PanelLayer.Children.Add(portraitLayer);
                preview.Visibility = Visibility.Visible;
                preview.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(1000)));
                uiSounds.Prepare(UiCue.MorphoFlash);
                revealedAt = DateTime.UtcNow;
                attraction.Start();
            }

            void Flash()
            {
                if (!preview.IsVisible || flashPlaying) return;
                flashPlaying = true;
                Reset();
                ShowMorphoFlash(() => { flashPlaying = false; Reset(); });
            }

            name.MouseEnter += delegate
            {
                if (!canActivate() || flashPlaying) return;
                Emit(4);
                emitter.Start();
            };
            name.MouseLeave += delegate { emitter.Stop(); };
            name.MouseLeftButtonUp += delegate { Reveal(); };
            name.KeyDown += (sender, args) =>
            {
                if (args.Key != Key.Enter && args.Key != Key.Space) return;
                Reveal();
                args.Handled = true;
            };
            preview.MouseLeftButtonUp += delegate { Flash(); };
            preview.KeyDown += (sender, args) =>
            {
                if (args.Key != Key.Enter && args.Key != Key.Space) return;
                Flash();
                args.Handled = true;
            };
            emitter.Tick += delegate
            {
                if (!canActivate() || flashPlaying || !IsActive || !name.IsMouseOver) { emitter.Stop(); return; }
                Emit(random.Next(2, 4));
            };

            attraction.Tick += delegate
            {
                if (!IsActive || !panelOpen || !layout.IsVisible || !preview.IsVisible) { Reset(); return; }
                if (!IsMouseOver || WindowState == WindowState.Minimized || preview.ActualWidth == 0 ||
                    Mouse.LeftButton != MouseButtonState.Released || Mouse.RightButton != MouseButtonState.Released ||
                    Mouse.MiddleButton != MouseButtonState.Released) return;

                var cursor = Forms.Cursor.Position;
                var location = PointFromScreen(new Point(cursor.X, cursor.Y));
                if (location.X < 0 || location.Y < 0 || location.X >= ActualWidth || location.Y >= ActualHeight) return;
                Point target = preview.PointToScreen(new Point(preview.ActualWidth / 2, preview.ActualHeight / 2));
                var displacement = target - new Point(cursor.X, cursor.Y);
                double distance = displacement.Length;
                if (distance < 5) return;
                double ramp = Math.Min(1, (DateTime.UtcNow - revealedAt).TotalMilliseconds / 1000);
                double step = Math.Min(4, distance * .04) * ramp;
                displacement *= step / distance;
                Forms.Cursor.Position = new System.Drawing.Point(cursor.X + (int)Math.Round(displacement.X),
                    cursor.Y + (int)Math.Round(displacement.Y));
            };

            EventHandler deactivate = delegate { Reset(); };
            KeyEventHandler escape = (sender, args) =>
            {
                if (args.Key != Key.Escape || !preview.IsVisible) return;
                Reset();
                args.Handled = true;
            };
            Deactivated += deactivate;
            PreviewKeyDown += escape;
            SizeChangedEventHandler reposition = delegate
            {
                if (!preview.IsVisible) return;
                Canvas.SetLeft(preview, Math.Max(0, Math.Min(Canvas.GetLeft(preview), PanelLayer.ActualWidth - preview.Width)));
                Canvas.SetTop(preview, Math.Max(0, Math.Min(Canvas.GetTop(preview), PanelLayer.ActualHeight - preview.Height)));
            };
            PanelLayer.SizeChanged += reposition;
            layout.IsVisibleChanged += delegate { if (!layout.IsVisible) Reset(); };
            layout.Unloaded += delegate
            {
                Reset();
                Deactivated -= deactivate;
                PreviewKeyDown -= escape;
                PanelLayer.SizeChanged -= reposition;
            };
            return name;
        }

        private void ShowMorphoFlash(Action completed)
        {
            var image = new Image { Source = MorphoArtwork("MorphoReveal.jpg"), Stretch = Stretch.Fill };
            var white = new Border { Background = Brushes.White, IsHitTestVisible = false };
            var content = new Grid { Children = { image, white } };
            var monitor = Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle).Bounds;
            var transform = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
            Point location = transform.Transform(new Point(monitor.Left, monitor.Top));
            Vector size = transform.Transform(new Vector(monitor.Width, monitor.Height));
            var flash = new Window { Owner = this, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                WindowStartupLocation = WindowStartupLocation.Manual, Left = location.X, Top = location.Y,
                Width = size.X, Height = size.Y, Topmost = true, ShowInTaskbar = false,
                Background = Brushes.White, Content = content };
            var dismiss = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
            bool rendered = false;
            bool closing = false;
            void CloseFlash()
            {
                if (closing) return;
                closing = true;
                dismiss.Stop();
                flash.Close();
            }
            dismiss.Tick += delegate { CloseFlash(); };
            void CoverMonitor() => SetWindowPos(new WindowInteropHelper(flash).Handle, new IntPtr(-1), monitor.Left,
                monitor.Top, monitor.Width, monitor.Height, 0x0010);
            flash.SourceInitialized += delegate { CoverMonitor(); };
            flash.ContentRendered += delegate
            {
                if (rendered) return;
                rendered = true;
                CoverMonitor();
                uiSounds.Play(UiCue.MorphoFlash);
                var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(800));
                fade.Completed += delegate
                {
                    if (closing) return;
                    dismiss.Stop();
                    dismiss.Interval = TimeSpan.FromSeconds(1);
                    dismiss.Start();
                };
                white.BeginAnimation(OpacityProperty, fade);
            };
            flash.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.Escape) { args.Handled = true; CloseFlash(); }
            };
            flash.Deactivated += delegate { if (rendered) CloseFlash(); };
            flash.Closing += delegate { closing = true; dismiss.Stop(); };
            flash.Closed += delegate
            {
                closing = true;
                dismiss.Stop();
                white.BeginAnimation(OpacityProperty, null);
                uiSounds.Stop(UiCue.MorphoFlash);
                image.Source = null;
                completed();
            };
            try { dismiss.Start(); flash.Show(); }
            catch (InvalidOperationException error)
            {
                dismiss.Stop();
                completed();
                AnnounceError("Couldn't show the Easter egg. " + error.Message);
            }
        }
    }
}
