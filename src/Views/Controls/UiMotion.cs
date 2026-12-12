using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace GameShelf
{
    public static class UiMotion
    {
        internal const int OpenMilliseconds = 185;
        internal const int CloseMilliseconds = 130;

        public static readonly DependencyProperty PressedProperty = DependencyProperty.RegisterAttached(
            "Pressed", typeof(bool), typeof(UiMotion), new PropertyMetadata(false, PressedChanged));

        public static bool GetPressed(DependencyObject element) => (bool)element.GetValue(PressedProperty);
        public static void SetPressed(DependencyObject element, bool value) => element.SetValue(PressedProperty, value);

        internal static double Speed(FrameworkElement element) =>
            element.TryFindResource("AppMotion") is double speed ? speed : 1;

        internal static DoubleAnimation Ease(double from, double to, int milliseconds, double speed) =>
            new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds * speed)) {
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop
            };

        internal static void Reveal(FrameworkElement element, TranslateTransform slide, double offset)
        {
            double speed = Speed(element);
            element.BeginAnimation(UIElement.OpacityProperty, null);
            slide.BeginAnimation(TranslateTransform.YProperty, null);
            element.Opacity = 1;
            slide.Y = 0;
            if (speed <= 0) return;
            element.BeginAnimation(UIElement.OpacityProperty, Ease(.55, 1, OpenMilliseconds, speed));
            slide.BeginAnimation(TranslateTransform.YProperty, Ease(offset, 0, OpenMilliseconds, speed));
        }

        internal static void Dismiss(FrameworkElement element, TranslateTransform slide, double offset, Action finished)
        {
            double speed = Speed(element);
            double opacity = element.Opacity;
            double start = slide.Y;
            element.BeginAnimation(UIElement.OpacityProperty, null);
            slide.BeginAnimation(TranslateTransform.YProperty, null);
            element.Opacity = 0;
            slide.Y = offset;
            if (speed <= 0 || opacity <= 0)
            {
                finished();
                return;
            }
            var fade = Ease(opacity, 0, CloseMilliseconds, speed);
            fade.Completed += delegate { finished(); };
            element.BeginAnimation(UIElement.OpacityProperty, fade);
            slide.BeginAnimation(TranslateTransform.YProperty, Ease(start, offset, CloseMilliseconds, speed));
        }

        internal static void SettleLaunch(Button tile)
        {
            var surface = tile?.Template?.FindName("TilePressSurface", tile) as FrameworkElement;
            if (surface == null || Speed(surface) <= 0) return;
            var scale = PressScale(surface);
            AnimateScale(scale, Math.Min(scale.ScaleX, .982), 1, 155, Speed(surface));
        }

        private static ScaleTransform PressScale(FrameworkElement element)
        {
            if (element.RenderTransform is ScaleTransform existing) return existing;
            var scale = new ScaleTransform();
            element.RenderTransformOrigin = new Point(.5, .5);
            element.RenderTransform = scale;
            return scale;
        }

        private static void PressedChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            var element = (FrameworkElement)sender;
            var scale = PressScale(element);
            bool pressed = (bool)e.NewValue;
            AnimateScale(scale, scale.ScaleX, pressed ? .974 : 1, pressed ? 75 : 150, Speed(element));
        }

        private static void AnimateScale(ScaleTransform scale, double start, double target, int milliseconds, double speed)
        {
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
            scale.ScaleX = scale.ScaleY = speed > 0 ? target : 1;
            if (speed <= 0) return;
            var animation = Ease(start, target, milliseconds, speed);
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, animation);
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, animation);
        }
    }
}
