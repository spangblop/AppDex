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

        private static readonly Lazy<ImageBrush> TopRightMask = new Lazy<ImageBrush>(() => CreateMask(topRight: true));
        private static readonly Lazy<ImageBrush> BottomLeftMask = new Lazy<ImageBrush>(() => CreateMask(topRight: false));
        private static readonly Lazy<ImageBrush> LargeTopRightMask = new Lazy<ImageBrush>(() => CreateMask(topRight: true, scale: 2));
        private static readonly Lazy<ImageBrush> LargeBottomLeftMask = new Lazy<ImageBrush>(() => CreateMask(topRight: false, scale: 2));
        private readonly ArtworkLayer[] layers = { new ArtworkLayer(), new ArtworkLayer() };
        private Border[] chrome = Array.Empty<Border>();
        private Rect[] chromeBounds = Array.Empty<Rect>();
        private double[] chromeRadii = Array.Empty<double>();
        private ImageSource activeArtwork;
        private double activeOpacity;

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
            double width = RenderSize.Width * .61;
            double height = RenderSize.Height * .66;
            foreach (var layer in layers) layer.Resize(width, height);
        }

        internal void ShowArtwork(ImageSource artwork, double motion, double strength, bool idle = false)
        {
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

        private static ImageBrush CreateMask(bool topRight, int scale = 1)
        {
            const int levels = 10;
            int width = 192 * scale, height = 144 * scale;
            int[] bayer = { 0, 8, 2, 10, 12, 4, 14, 6, 3, 11, 1, 9, 15, 7, 13, 5 };
            var pixels = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                double v = (double)(topRight ? y : height - y - 1) / (height - 1);
                for (int x = 0; x < width; x++)
                {
                    double u = (double)(topRight ? width - x - 1 : x) / (width - 1);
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
            private readonly Border topRight = new Border();
            private readonly Border bottomLeft = new Border();
            private readonly TranslateTransform rightSlide = new TranslateTransform();
            private readonly TranslateTransform leftSlide = new TranslateTransform();
            private int revision;
            private bool usesLargeMask;
            internal ImageSource Artwork { get; private set; }

            internal ArtworkLayer()
            {
                Canvas.SetTop(topRight, 0);
                Canvas.SetRight(topRight, 0);
                Canvas.SetLeft(bottomLeft, 0);
                Canvas.SetBottom(bottomLeft, 0);
                topRight.RenderTransform = rightSlide;
                bottomLeft.RenderTransform = leftSlide;
                Surface.Children.Add(topRight);
                Surface.Children.Add(bottomLeft);
            }

            internal void Resize(double width, double height)
            {
                topRight.Width = bottomLeft.Width = width;
                topRight.Height = bottomLeft.Height = height;
                bool needsLargeMask = width >= 960 || height >= 640;
                if (needsLargeMask == usesLargeMask) return;
                usesLargeMask = needsLargeMask;
                if (Artwork != null) ApplyMasks();
            }

            private void ApplyMasks()
            {
                topRight.OpacityMask = (usesLargeMask ? LargeTopRightMask : TopRightMask).Value;
                bottomLeft.OpacityMask = (usesLargeMask ? LargeBottomLeftMask : BottomLeftMask).Value;
            }

            internal void SetArtwork(ImageSource artwork, double motion)
            {
                revision++;
                Surface.BeginAnimation(OpacityProperty, null);
                Surface.Opacity = 0;
                Artwork = artwork;
                if (artwork != null) ApplyMasks();
                topRight.Background = artwork == null ? null : ArtworkBrush(artwork, top: true);
                bottomLeft.Background = artwork == null ? null : ArtworkBrush(artwork, top: false);
                rightSlide.BeginAnimation(TranslateTransform.XProperty, null);
                leftSlide.BeginAnimation(TranslateTransform.XProperty, null);
                if (artwork == null || motion <= 0) return;

                double distance = topRight.ActualWidth * .18;
                rightSlide.BeginAnimation(TranslateTransform.XProperty, Transition(distance, 0, 520 * motion));
                leftSlide.BeginAnimation(TranslateTransform.XProperty, Transition(-distance, 0, 520 * motion));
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

            private static ImageBrush ArtworkBrush(ImageSource artwork, bool top) =>
                new ImageBrush(artwork) {
                    Stretch = Stretch.UniformToFill,
                    AlignmentX = top ? AlignmentX.Right : AlignmentX.Left,
                    AlignmentY = top ? AlignmentY.Top : AlignmentY.Bottom
                };

            private static DoubleAnimation Transition(double from, double to, double milliseconds) =>
                new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds)) {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
                };
        }
    }
}
