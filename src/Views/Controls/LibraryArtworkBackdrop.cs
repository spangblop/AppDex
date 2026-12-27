using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace GameShelf
{
    public sealed class LibraryArtworkBackdrop : Grid
    {
        public static readonly DependencyProperty ChromeBrushProperty = DependencyProperty.Register(
            nameof(ChromeBrush), typeof(Brush), typeof(LibraryArtworkBackdrop),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        private static readonly Lazy<ImageBrush>[] CornerMasks = MakeCornerMasks(1);
        private static readonly Lazy<ImageBrush>[] LargeCornerMasks = MakeCornerMasks(2);
        private static readonly Lazy<Brush> CenterMask = new Lazy<Brush>(() =>
        {
            var mask = new RadialGradientBrush(Colors.White, Colors.Transparent);
            mask.GradientStops.Insert(1, new GradientStop(Colors.White, .25));
            mask.Freeze();
            return mask;
        });
        private readonly ArtworkLayer[] layers = { new ArtworkLayer(), new ArtworkLayer() };
        private Border[] chrome = Array.Empty<Border>();
        private Rect[] chromeBounds = Array.Empty<Rect>();
        private double[] chromeRadii = Array.Empty<double>();
        private ImageSource activeArtwork;
        private double activeOpacity;
        private BackgroundArtworkLayout layout;
        private BackgroundArtworkPosition position;
        private BackgroundArtworkAnimation animation;

        public Brush ChromeBrush
        {
            get => (Brush)GetValue(ChromeBrushProperty);
            set => SetValue(ChromeBrushProperty, value);
        }

        public LibraryArtworkBackdrop()
        {
            IsHitTestVisible = false;
            ClipToBounds = true;
            foreach (var layer in layers) Children.Add(layer.Surface);
            foreach (var layer in layers) layer.Configure(layout, position, animation, RenderSize);
        }

        internal void TrackChrome(params Border[] surfaces)
        {
            chrome = surfaces;
            chromeBounds = new Rect[chrome.Length];
            chromeRadii = new double[chrome.Length];
            LayoutUpdated += RefreshChrome;
        }

        private void RefreshChrome(object sender, EventArgs e)
        {
            if (!IsVisible) return;
            bool changed = false;
            for (int i = 0; i < chrome.Length; i++)
            {
                var surface = chrome[i];
                Rect bounds = surface.IsVisible ? new Rect(surface.TranslatePoint(new Point(), this), surface.RenderSize) : Rect.Empty;
                double radius = surface.CornerRadius.TopLeft;
                if (bounds == chromeBounds[i] && radius == chromeRadii[i]) continue;
                chromeBounds[i] = bounds;
                chromeRadii[i] = radius;
                changed = true;
            }
            if (changed) InvalidateVisual();
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            for (int i = 0; i < chromeBounds.Length; i++)
                if (!chromeBounds[i].IsEmpty)
                    dc.DrawRoundedRectangle(ChromeBrush, null, chromeBounds[i], chromeRadii[i], chromeRadii[i]);
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            foreach (var layer in layers) layer.Resize(RenderSize);
        }

        internal void Configure(BackgroundArtworkLayout newLayout, BackgroundArtworkPosition newPosition,
            BackgroundArtworkAnimation newAnimation)
        {
            if (layout == newLayout && position == newPosition && animation == newAnimation) return;
            layout = newLayout;
            position = newPosition;
            animation = newAnimation;
            foreach (var layer in layers) layer.Configure(layout, position, animation, RenderSize);
        }

        internal void ShowArtwork(ImageSource artwork, double motion, double strength, bool idle = false)
        {
            if (animation == BackgroundArtworkAnimation.Instant) motion = 0;
            if (strength <= 0) artwork = null;
            double opacity = artwork == null ? 0 : strength * (idle ? .25 : .36);
            if (ReferenceEquals(activeArtwork, artwork) && activeOpacity == opacity) return;
            activeArtwork = artwork;
            activeOpacity = opacity;

            ArtworkLayer incoming = null;
            if (artwork != null)
            {
                incoming = Array.Find(layers, layer => ReferenceEquals(layer.Artwork, artwork));
                if (incoming == null)
                {
                    incoming = layers[0].Surface.Opacity <= layers[1].Surface.Opacity ? layers[0] : layers[1];
                    incoming.SetArtwork(artwork, idle ? 0 : motion);
                }
            }
            int fadeTime = idle ? 1750 : 420;
            foreach (var layer in layers)
            {
                bool isIncoming = ReferenceEquals(layer, incoming);
                SetZIndex(layer.Surface, isIncoming ? 1 : 0);
                layer.FadeTo(isIncoming ? opacity : 0, motion * (isIncoming ? fadeTime : 270), idle && isIncoming);
            }
        }

        internal void ClearArtwork()
        {
            activeArtwork = null;
            activeOpacity = 0;
            foreach (var layer in layers) layer.SetArtwork(null, 0);
        }

        private static Lazy<ImageBrush>[] MakeCornerMasks(int scale) => new[]
        {
            new Lazy<ImageBrush>(() => CreateMask(true, true, scale)),
            new Lazy<ImageBrush>(() => CreateMask(false, true, scale)),
            new Lazy<ImageBrush>(() => CreateMask(true, false, scale)),
            new Lazy<ImageBrush>(() => CreateMask(false, false, scale))
        };

        private static ImageBrush CreateMask(bool right, bool top, int scale)
        {
            const int levels = 10;
            int width = 192 * scale, height = 144 * scale;
            int[] bayer = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                double v = (double)(top ? y : height - y - 1) / (height - 1);
                for (int x = 0; x < width; x++)
                {
                    double u = (double)(right ? width - x - 1 : x) / (width - 1);
                    double edge = Math.Max(0, Math.Min(1, (Math.Sqrt(u * u + v * v) - .08) / .89));
                    double fade = 1 - edge * edge * (3 - 2 * edge);
                    double threshold = (bayer[(y % 4) * 4 + x % 4] + .5) / 16;
                    byte alpha = (byte)(Math.Floor(fade * levels + threshold) * 255 / levels);
                    int offset = (y * width + x) * 4;
                    pixels[offset] = pixels[offset + 1] = pixels[offset + 2] = pixels[offset + 3] = alpha;
                }
            }
            var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Pbgra32, null, pixels, width * 4);
            bitmap.Freeze();
            var mask = new ImageBrush(bitmap) { Stretch = Stretch.Fill };
            mask.Freeze();
            return mask;
        }

        private sealed class ArtworkLayer
        {
            internal readonly Canvas Surface = new Canvas { Opacity = 0 };
            private readonly Border[] panels = { new Border(), new Border() };
            private readonly TranslateTransform[] slides = { new TranslateTransform(), new TranslateTransform() };
            private readonly ScaleTransform[] zooms = { new ScaleTransform(1, 1), new ScaleTransform(1, 1) };
            private readonly BackgroundArtworkPosition[] positions = new BackgroundArtworkPosition[2];
            private BackgroundArtworkLayout layout;
            private BackgroundArtworkAnimation animation;
            private int revision;
            private bool usesLargeMask;
            internal ImageSource Artwork { get; private set; }

            internal ArtworkLayer()
            {
                for (int i = 0; i < panels.Length; i++)
                {
                    var transform = new TransformGroup();
                    transform.Children.Add(zooms[i]);
                    transform.Children.Add(slides[i]);
                    panels[i].RenderTransform = transform;
                    panels[i].RenderTransformOrigin = new Point(.5, .5);
                    Surface.Children.Add(panels[i]);
                }
            }

            internal void Configure(BackgroundArtworkLayout newLayout, BackgroundArtworkPosition position,
                BackgroundArtworkAnimation newAnimation, Size size)
            {
                layout = newLayout;
                animation = newAnimation;
                positions[0] = position;
                if (layout == BackgroundArtworkLayout.Corners)
                {
                    positions[0] = position == BackgroundArtworkPosition.TopLeft || position == BackgroundArtworkPosition.BottomRight
                        ? BackgroundArtworkPosition.TopLeft : BackgroundArtworkPosition.TopRight;
                    positions[1] = positions[0] == BackgroundArtworkPosition.TopLeft
                        ? BackgroundArtworkPosition.BottomRight : BackgroundArtworkPosition.BottomLeft;
                }
                panels[1].Visibility = layout == BackgroundArtworkLayout.Corners ? Visibility.Visible : Visibility.Collapsed;
                Resize(size);
                ResetMotion();
                UpdateArtwork();
            }

            internal void Resize(Size size)
            {
                double width = layout == BackgroundArtworkLayout.Full ? size.Width : size.Width * .61;
                double height = layout == BackgroundArtworkLayout.Full ? size.Height : size.Height * .66;
                for (int i = 0; i < panels.Length; i++)
                {
                    var panel = panels[i];
                    var position = positions[i];
                    bool center = layout == BackgroundArtworkLayout.Full || position == BackgroundArtworkPosition.Center;
                    panel.Width = center && layout != BackgroundArtworkLayout.Full ? size.Width * .82 : width;
                    panel.Height = center && layout != BackgroundArtworkLayout.Full ? size.Height * .82 : height;
                    Canvas.SetLeft(panel, center ? (size.Width - panel.Width) / 2 : IsRight(position) ? size.Width - panel.Width : 0);
                    Canvas.SetTop(panel, center ? (size.Height - panel.Height) / 2 : IsTop(position) ? 0 : size.Height - panel.Height);
                }
                bool needsLargeMask = width >= 960 || height >= 640;
                if (needsLargeMask == usesLargeMask) return;
                usesLargeMask = needsLargeMask;
                if (Artwork != null) UpdateArtwork();
            }

            private static bool IsRight(BackgroundArtworkPosition position) =>
                position == BackgroundArtworkPosition.TopRight || position == BackgroundArtworkPosition.BottomRight;

            private static bool IsTop(BackgroundArtworkPosition position) =>
                position == BackgroundArtworkPosition.TopRight || position == BackgroundArtworkPosition.TopLeft;

            private void UpdateArtwork()
            {
                for (int i = 0; i < panels.Length; i++)
                {
                    var panel = panels[i];
                    var position = positions[i];
                    if (Artwork == null || panel.Visibility == Visibility.Collapsed)
                    {
                        panel.Background = null;
                        panel.OpacityMask = null;
                        continue;
                    }
                    panel.OpacityMask = layout == BackgroundArtworkLayout.Full ? null :
                        position == BackgroundArtworkPosition.Center ? CenterMask.Value :
                        (usesLargeMask ? LargeCornerMasks : CornerMasks)[(int)position].Value;
                    panel.Background = new ImageBrush(Artwork) {
                        Stretch = Stretch.UniformToFill,
                        AlignmentX = position == BackgroundArtworkPosition.Center ? AlignmentX.Center : IsRight(position) ? AlignmentX.Right : AlignmentX.Left,
                        AlignmentY = position == BackgroundArtworkPosition.Center ? AlignmentY.Center : IsTop(position) ? AlignmentY.Top : AlignmentY.Bottom
                    };
                }
            }

            internal void SetArtwork(ImageSource artwork, double motion)
            {
                revision++;
                Surface.BeginAnimation(OpacityProperty, null);
                Surface.Opacity = 0;
                Artwork = artwork;
                UpdateArtwork();
                ResetMotion();
                if (artwork == null || motion <= 0) return;

                for (int i = 0; i < panels.Length; i++)
                {
                    if (panels[i].Visibility == Visibility.Collapsed) continue;
                    if (animation == BackgroundArtworkAnimation.Slide)
                    {
                        double distance = panels[i].Width * .18;
                        if (positions[i] == BackgroundArtworkPosition.Center)
                            slides[i].BeginAnimation(TranslateTransform.YProperty, Transition(panels[i].Height * .12, 0, 520 * motion));
                        else slides[i].BeginAnimation(TranslateTransform.XProperty, Transition(IsRight(positions[i]) ? distance : -distance, 0, 520 * motion));
                    }
                    else if (animation == BackgroundArtworkAnimation.Zoom)
                    {
                        zooms[i].BeginAnimation(ScaleTransform.ScaleXProperty, Transition(1.12, 1, 520 * motion));
                        zooms[i].BeginAnimation(ScaleTransform.ScaleYProperty, Transition(1.12, 1, 520 * motion));
                    }
                }
            }

            private void ResetMotion()
            {
                for (int i = 0; i < panels.Length; i++)
                {
                    slides[i].BeginAnimation(TranslateTransform.XProperty, null);
                    slides[i].BeginAnimation(TranslateTransform.YProperty, null);
                    zooms[i].BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    zooms[i].BeginAnimation(ScaleTransform.ScaleYProperty, null);
                }
            }

            internal void FadeTo(double target, double milliseconds, bool easeIn)
            {
                if (Artwork == null) return;
                int version = ++revision;
                double from = Surface.Opacity;
                Surface.BeginAnimation(OpacityProperty, null);
                Surface.Opacity = target;
                if (milliseconds <= 0 || Math.Abs(from - target) < .004)
                {
                    if (target == 0) SetArtwork(null, 0);
                    return;
                }
                var fade = Transition(from, target, milliseconds);
                if (easeIn) fade.EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut };
                if (target == 0) fade.Completed += delegate { if (version == revision) SetArtwork(null, 0); };
                Surface.BeginAnimation(OpacityProperty, fade);
            }

            private static DoubleAnimation Transition(double from, double to, double milliseconds) =>
                new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds)) {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
                };
        }
    }
}
