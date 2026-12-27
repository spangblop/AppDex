using System;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace GameShelf
{
    public sealed class LibraryScrollViewer : ScrollViewer
    {
        private bool scrolling;
        private bool horizontal;
        private double target;
        private TimeSpan? lastFrame;

        protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
        {
            base.OnPreviewMouseWheel(e);
            bool across = ScrollableHeight <= 0 && ScrollableWidth > 0;
            if (ScrollableHeight <= 0 && !across) return;
            StartScroll(-e.Delta * 0.73, across);
            e.Handled = true;
        }

        internal void ScrollByHorizontal(double distance) => StartScroll(distance, true);

        private void StartScroll(double distance, bool across)
        {
            if (scrolling && horizontal != across) Stop();
            horizontal = across;
            double extent = across ? ScrollableWidth : ScrollableHeight;
            double offset = across ? HorizontalOffset : VerticalOffset;
            // A change in wheel direction should respond immediately, even during a glide.
            bool continuing = scrolling && (target - offset) * distance >= 0;
            target = Math.Max(0, Math.Min(extent, (continuing ? target : offset) + distance));
            if (!scrolling)
            {
                scrolling = true;
                lastFrame = null;
                CompositionTarget.Rendering += Animate;
                Unloaded += StopOnUnload;
            }
        }

        protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
        {
            Stop();
            base.OnPreviewMouseDown(e);
        }

        private void Animate(object sender, EventArgs e)
        {
            var frame = ((RenderingEventArgs)e).RenderingTime;
            if (lastFrame == frame) return;
            double elapsed = lastFrame.HasValue ? (frame - lastFrame.Value).TotalMilliseconds : 1000.0 / 60;
            lastFrame = frame;
            target = Math.Min(target, horizontal ? ScrollableWidth : ScrollableHeight);
            double offset = horizontal ? HorizontalOffset : VerticalOffset;
            double difference = target - offset;
            if (Math.Abs(difference) < 1)
            {
                ScrollToOffset(target);
                Stop();
            }
            else
            {
                // Use elapsed time so the glide is consistent across display refresh rates.
                double fraction = 1 - Math.Exp(-Math.Max(0, Math.Min(elapsed, 50)) / 70);
                ScrollToOffset(offset + difference * fraction);
            }
        }

        private void ScrollToOffset(double offset)
        {
            if (horizontal) ScrollToHorizontalOffset(offset);
            else ScrollToVerticalOffset(offset);
        }

        private void StopOnUnload(object sender, System.Windows.RoutedEventArgs e) { Stop(); }

        internal void Stop()
        {
            if (!scrolling) return;
            scrolling = false;
            CompositionTarget.Rendering -= Animate;
            Unloaded -= StopOnUnload;
        }
    }
}
