using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GameShelf
{
    public sealed class ArtworkBorder : Border
    {
        public static readonly DependencyProperty ArtworkProperty = DependencyProperty.Register(nameof(Artwork),
            typeof(ImageSource), typeof(ArtworkBorder), new PropertyMetadata(null, UpdateBrush));
        public static readonly DependencyProperty PlacementProperty = DependencyProperty.Register(nameof(Placement),
            typeof(ArtworkPlacement?), typeof(ArtworkBorder), new PropertyMetadata(null, UpdateBrush));
        public static readonly DependencyProperty FitProperty = DependencyProperty.Register(nameof(Fit),
            typeof(Stretch), typeof(ArtworkBorder), new PropertyMetadata(Stretch.UniformToFill, UpdateBrush));
        public static readonly DependencyProperty ArtworkOpacityProperty = DependencyProperty.Register(nameof(ArtworkOpacity),
            typeof(double), typeof(ArtworkBorder), new PropertyMetadata(1d, UpdateBrush));

        private ImageBrush brush;

        public ImageSource Artwork { get => (ImageSource)GetValue(ArtworkProperty); set => SetValue(ArtworkProperty, value); }
        public ArtworkPlacement? Placement { get => (ArtworkPlacement?)GetValue(PlacementProperty); set => SetValue(PlacementProperty, value); }
        public Stretch Fit { get => (Stretch)GetValue(FitProperty); set => SetValue(FitProperty, value); }
        public double ArtworkOpacity { get => (double)GetValue(ArtworkOpacityProperty); set => SetValue(ArtworkOpacityProperty, value); }

        internal Rect SourceFrame => Placement.HasValue && Artwork != null
            ? Placement.Value.Frame(new Size(Artwork.Width, Artwork.Height), RenderSize, Fit)
            : new Rect(0, 0, 1, 1);

        private static void UpdateBrush(DependencyObject sender, DependencyPropertyChangedEventArgs e) =>
            ((ArtworkBorder)sender).UpdateBrush();

        private void UpdateBrush()
        {
            if (Artwork == null)
            {
                if (brush != null) { Background = null; brush = null; }
                return;
            }
            if (brush == null)
            {
                brush = new ImageBrush();
                Background = brush;
            }
            if (brush.ImageSource != Artwork) brush.ImageSource = Artwork;
            brush.Stretch = Fit;
            brush.Opacity = ArtworkOpacity;
            brush.Viewbox = SourceFrame;
        }

        protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
        {
            base.OnRenderSizeChanged(sizeInfo);
            if (brush != null && Placement.HasValue) brush.Viewbox = SourceFrame;
        }
    }
}
