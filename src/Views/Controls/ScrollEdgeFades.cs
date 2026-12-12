using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GameShelf
{
    public sealed class ScrollEdgeFades : FrameworkElement
    {
        public static readonly DependencyProperty ViewerProperty = DependencyProperty.Register(
            nameof(Viewer), typeof(ScrollViewer), typeof(ScrollEdgeFades),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, ViewerChanged));
        public static readonly DependencyProperty TintProperty = DependencyProperty.Register(
            nameof(Tint), typeof(SolidColorBrush), typeof(ScrollEdgeFades),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

        private Color shade;
        private LinearGradientBrush topFade, bottomFade;

        public ScrollEdgeFades() { IsHitTestVisible = false; }

        public ScrollViewer Viewer { get => (ScrollViewer)GetValue(ViewerProperty); set => SetValue(ViewerProperty, value); }
        public SolidColorBrush Tint { get => (SolidColorBrush)GetValue(TintProperty); set => SetValue(TintProperty, value); }

        private static void ViewerChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            var fades = (ScrollEdgeFades)sender;
            if (e.OldValue is ScrollViewer previous) previous.ScrollChanged -= fades.OnScrollChanged;
            if (e.NewValue is ScrollViewer current) current.ScrollChanged += fades.OnScrollChanged;
        }

        private void OnScrollChanged(object sender, ScrollChangedEventArgs e)
        {
            if (ReferenceEquals(e.OriginalSource, Viewer)) InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawingContext)
        {
            var viewer = Viewer;
            if (Tint == null || viewer == null || viewer.ScrollableHeight <= .01) return;
            var viewport = viewer.Template?.FindName("PART_ScrollContentPresenter", viewer) as FrameworkElement;
            double width = Math.Min(RenderSize.Width, viewport?.ActualWidth ?? RenderSize.Width);
            double height = Math.Min(19, RenderSize.Height * .24);
            if (width <= 0 || height <= 0) return;

            var color = Tint.Color;
            if (topFade == null || color != shade)
            {
                shade = color;
                var near = Color.FromArgb(218, color.R, color.G, color.B);
                var far = Color.FromArgb(0, color.R, color.G, color.B);
                topFade = new LinearGradientBrush(near, far, 90);
                bottomFade = new LinearGradientBrush(far, near, 90);
                topFade.Freeze();
                bottomFade.Freeze();
            }
            if (viewer.VerticalOffset > .01)
                drawingContext.DrawRectangle(topFade, null, new Rect(0, 0, width, height));
            if (viewer.ScrollableHeight - viewer.VerticalOffset > .01)
                drawingContext.DrawRectangle(bottomFade, null, new Rect(0, RenderSize.Height - height, width, height));
        }
    }
}
